using System.Runtime.InteropServices;
using Ariadne.OptFlow;
using Dominatus.Cli;
using Dominatus.Llm.OptFlow;

if (args is ["--fixture-verify"]) return ReviewedFixture.Verify();

const string help = """
Dominatus 0.2.1-preview
dominatus agent --fixture|--provider openai|anthropic|gemini --model MODEL [--prompt TEXT] [--json] [--resume ID]
  --workspace PATH --session-dir PATH --file RELATIVE_PATH --profile read-only|confirm-read|fixture-coding
  --turns N --tools N --tokens N --seconds N --context N --reserve N
  --config PATH --endpoint HTTPS_URL --reasoning low|medium|high --max-output N
  --agents on|off --skill-root PATH --skill NAME
dominatus config | skills | resources [configuration options]
dominatus sessions [--workspace PATH] [--session-dir PATH]
dominatus models | --help | --version
Fixture defaults to Fixture.txt; live reads require exact --file. No live write or process grants.
fixture-coding: fixed text-only M2-style qualification with precompiled verifier, not arbitrary commands.
Interactive: /help /new /sessions /resume ID /model /steer TEXT /followup TEXT
  /config /resources /skills /skill NAME /multi (finish with /end) /approve ID /deny ID /drop ID /cancel /exit
""";

Options? options = null;
Presentation? view = null;
Application? app = null;
Terminal? terminal = null;
int signal = 0, resumeTicks = 0;
bool resumeStarting = false;
ConsoleCancelEventHandler interrupt = (_, e) => { e.Cancel = true; Interlocked.Increment(ref signal); };
Console.CancelKeyPress += interrupt;
using var termination = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; Interlocked.Add(ref signal, 2); });
try
{
    options = Options.Parse(args);
    if (options.Command == "--help") { Console.WriteLine(help); return 0; }
    if (options.Command == "--version") { Console.WriteLine("Dominatus 0.2.1-preview"); return 0; }
    if (options.Command == "models") { Console.WriteLine("fixture/scripted-v1\nopenai/<configured model>\nanthropic/<configured model>\ngemini/<configured model>"); return 0; }
    if (options.Command is "config" or "skills" or "resources")
    {
        options.CheckPaths();
        if (options.Command == "config") Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(Effective()));
        else
        {
            var resources = new ProjectResources(options);
            var list = options.Command == "skills" ? resources.Skills : resources.Instructions;
            foreach (var d in list) Console.WriteLine(Presentation.Safe($"{d.Id} | {d.Source} | {d.Scope} | {d.Description}"));
        }
        return 0;
    }
    if (options.Command == "sessions") { options.CheckPaths(); ListSessions(); return 0; }
    if (options.Interactive) terminal = new Terminal();
    view = new Presentation(options.Json, terminal);
    app = new(options, options.Resume);
    view.Session(app.Session, options); ShowResources();
    if (app.Agent is null && !options.Interactive) return Finish(5, "recovery_required");
    if (options.Resume is not null && app.Agent?.State == ConversationExecutionState.Interrupted)
    {
        if (options.Prompt is not null) throw new CliError("Resume interrupted objective without --prompt.");
        app.Agent.Resume(); resumeStarting = true; resumeTicks = 0;
    }
    else if (options.Prompt is not null)
        Submit(options.Prompt, false);
    else if (!options.Interactive && app.Agent?.State is ConversationExecutionState.Completed or ConversationExecutionState.AwaitingObjective)
        throw new CliError("Ready session requires --prompt for headless continuation.");

    bool exiting = false, confirmationDenied = false, cancelled = false;
    
    List<string>? multiline = null;
    while (true)
    {
        int signals = Interlocked.Exchange(ref signal, 0);
        if (signals != 0)
        {
            if (cancelled || signals > 1 || !options.Interactive || !Active()) exiting = true;
            cancelled = true;
            app.Interaction?.Cancel();
        }
        if (terminal is not null && !exiting)
        {
            // Bound input processing per tick; terminal editing is handled by Readline.
            for (int i = 0; i < 64 && terminal.TryRead(out var line); i++)
            {
                if (line is null) { exiting = true; app.Interaction?.Cancel(); break; }
                try { Handle(line); }
                catch (CliError error) { Info(error.Message); }
                catch (InvalidOperationException) { Info("Operation rejected: session or input state is not compatible."); }
                catch (IOException) { Info("Session or file operation failed."); }
                catch (ArgumentException) { Info("Invalid input or session identity."); }
                catch (UnauthorizedAccessException) { Info("Session access denied."); }
                if (exiting) break;
            }
        }
        if (app.Agent is not null)
        {
            app.Tick();
            if (resumeStarting && ++resumeTicks >= 2) resumeStarting = false;
            foreach (var e in app.Interaction!.Poll()) view.Show(e, app.Interaction.Status.Context);
            foreach (var change in app.Human.DrainChanges())
            {
                view.Request(change);
                if (!options.Interactive && change.State == HumanRequestState.Pending && change.Request.Kind == HumanRequestKind.Approval)
                {
                    confirmationDenied = true;
                    app.Human.Respond(change.Request.Id, "deny");
                }
            }
        }
        if (exiting && !Active())
        {
            var pending = app.Interaction?.Inputs.Pending.Count ?? 0;
            if (pending > 0) Info($"Exiting with {pending} uncommitted input(s); not persisted.");
            bool interrupted = cancelled || app.Agent?.State == ConversationExecutionState.Interrupted;
            if (interrupted) return Finish(130, "interrupted");
            if (app.Agent is null) return Finish(5, "recovery_required");
            if (app.Agent.State == ConversationExecutionState.Failed) return Finish(3, "failed");
            if (app.Agent.State == ConversationExecutionState.ResourceLimitReached) return Finish(4, "resource_limit");
            return Finish(0, "exit");
        }
        if (!options.Interactive)
        {
            if (Active()) { Thread.Sleep(10); continue; }
            var state = app.Agent?.State;
            if (state is ConversationExecutionState.Completed or ConversationExecutionState.Failed or ConversationExecutionState.ResourceLimitReached or ConversationExecutionState.Interrupted)
            {
                // Resume and objective submission are asynchronous owner-loop admissions; allow first tick before checking.
                if (state == ConversationExecutionState.Completed && app.Interaction!.Inputs.Pending.Count > 0) { Thread.Sleep(10); continue; }
                return state switch
                {
                    ConversationExecutionState.Completed => confirmationDenied ? Finish(6, "confirmation_required") : Finish(0, "completed"),
                    ConversationExecutionState.ResourceLimitReached => Finish(4, "resource_limit"),
                    ConversationExecutionState.Interrupted => Finish(130, "interrupted"),
                    _ => Finish(3, "failed")
                };
            }
        }
        Thread.Sleep(10);
    }

    bool Active() => app?.Agent is { } a && (!a.CanSubmitObjective &&
        (resumeStarting || a.State is not (ConversationExecutionState.Failed or ConversationExecutionState.Interrupted or ConversationExecutionState.ResourceLimitReached)));
    object Effective() => new { options!.Workspace, options.Directory, options.Provider, options.Model, options.Endpoint,
        options.Profile, options.File, options.Reasoning, options.MaxOutput, Limits = app?.Session.Limits ?? options.Limits, Budget = app?.Session.ContextBudget ?? options.Budget, options.Agents,
        options.SkillRoot, skill = app?.ActiveSkill ?? options.Skill, options.ConfigurationSources };
    void ShowResources()
    {
        view!.Event("configuration", null, Effective(), Presentation.Safe($"[configuration reasoning={options!.Reasoning} max-output={options.MaxOutput}]"));
        if (app!.Packet is { } packet)
            view.Event("resources", null, new { manifest = packet.ToManifest(),
                sources = app.Resources.Instructions.Concat(app.Resources.Skills.Where(d => d.Id == app.ActiveSkill).Select(d => d with { Id = "skill:" + d.Id }))
                    .Select(d => new { d.Id, d.Source, d.Scope }) }, Presentation.Safe($"[resources included={string.Join(",", packet.IncludedChunkIds)} omitted={string.Join(",", packet.OmittedChunkIds)}]"));
    }
    void Info(string text) => view!.Event("notice", null, new { text }, Presentation.Safe(text));
    void Submit(string text, bool steer)
    {
        if (app!.Interaction is not { } interaction) throw new CliError("Recovery required; cannot submit.");
        if (!Active() && !app.Agent!.CanSubmitObjective) throw new CliError("Session is terminal. Use /new or explicit /resume.");
        if (steer && !Active()) throw new CliError("Steering requires an active objective.");
        if (string.IsNullOrWhiteSpace(text) || text.Length > 65536) throw new CliError("Input must be nonblank and at most 65536 characters.");
        interaction.ResumeInputs();
        var id = interaction.Inputs.Submit(text, steer);
        if (id is null) throw new CliError("Input queue full.");
        view!.Event("input_queued", id.Value.ToString(), new { steering = steer }, $"user ({(steer ? "steering" : "queued")} {id}): {Presentation.Safe(text)}");
    }
    void ListSessions()
    {
        foreach (var session in ConversationSession.List(options!.Directory))
        {
            var text = $"{session.Id} | {session.Provider}/{session.Model} | {session.State} | {session.Workspace}";
            if (view is null) Console.WriteLine(Presentation.Safe(text)); else Info(text);
        }
    }
    void Switch(string? id)
    {
        if (Active() || app!.Interaction?.Inputs.Pending.Count > 0 || app.Human.Pending.Count > 0)
            throw new CliError("Cannot change session with active execution or queued input; cancel/drop first.");
        if (id == app.Session.Info.Id) throw new CliError("Select a different session, or reopen after exiting.");
        var replacement = new Application(options!, id);
        if (app.Session.UncertainOperations.Count > 0) Info("Previous unresolved operations remain stored in the previous session.");
        app.Dispose(); app = replacement; view!.Session(app.Session, options!); ShowResources();
        cancelled = false; confirmationDenied = false;
        if (id is not null && app.Agent?.State == ConversationExecutionState.Interrupted) { app.Agent.Resume(); resumeStarting = true; resumeTicks = 0; }
    }
    void Handle(string line)
    {
        if (multiline is not null)
        {
            if (line == "/end")
            {
                var text = string.Join("\n", multiline); multiline = null; Submit(text, false);
            }
            else if (line == "/cancel") { multiline = null; Info("Multiline input cancelled."); }
            else if (multiline.Sum(x => x.Length + 1) + line.Length <= 65536) multiline.Add(line);
            else { multiline = null; throw new CliError("Multiline input exceeded limit; discarded."); }
            return;
        }
        if (string.IsNullOrWhiteSpace(line)) return;
        if (!line.StartsWith('/')) { Submit(line, false); return; }
        var parts = line.Split(' ', 2); var arg = parts.Length > 1 ? parts[1].Trim() : "";
        switch (parts[0])
        {
            case "/help": terminal!.Write(help); break;
            case "/config": Info(System.Text.Json.JsonSerializer.Serialize(Effective())); break;
            case "/resources":
                foreach (var d in app!.Resources.Instructions) Info($"{d.Id} | {d.Source} | scope {d.Scope}");
                ShowResources(); break;
            case "/skills":
                foreach (var d in app!.Resources.Skills) Info($"{d.Id} | {d.Source} | {d.Description}");
                break;
            case "/skill": app!.SelectSkill(arg); ShowResources(); break;
            case "/new": Switch(null); break;
            case "/sessions": ListSessions(); break;
            case "/resume": Switch(arg); break;
            case "/model": Info($"{options!.Provider}/{options.Model}; select another configured model by restarting with --model."); break;
            case "/steer": Submit(arg, true); break;
            case "/followup": Submit(arg, false); break;
            case "/multi": multiline = []; Info("Enter lines; /end submits, /cancel discards."); break;
            case "/approve":
            case "/deny":
                if (!Guid.TryParse(arg, out var request) || !app!.Human.Pending.Any(r => r.Id == request && r.Kind == HumanRequestKind.Approval)
                    || !app.Human.Respond(request, parts[0] == "/approve" ? "approve" : "deny"))
                    throw new CliError("No matching pending host approval.");
                break;
            case "/drop":
                if (!Guid.TryParse(arg, out var input) || app!.Interaction?.Inputs.Remove(input) != true) throw new CliError("No matching queued input.");
                Info("Queued input removed."); break;
            case "/cancel": cancelled = true; app!.Interaction?.Cancel(); break;
            case "/exit": exiting = true; if (Active()) cancelled = true; app!.Interaction?.Cancel(); break;
            default: throw new CliError("Unknown command. Use /help.");
        }
    }
    int Finish(int code, string outcome)
    {
        // Shut down the owner host and close the session before reporting success.
        var state = app?.Session.Info.State.ToString();
        var uncertain = app?.Session.UncertainOperations.Select(c => c.CallId).ToArray() ?? [];
        if (uncertain.Length > 0 && outcome != "recovery_required")
            view!.Event("recovery_required", app!.Session.Info.Id, new { callIds = uncertain },
                $"[recovery required] {string.Join(", ", uncertain.Select(x => Presentation.Safe(x)))}. Use trusted M4 reconciliation.");
        var closing = app; app = null; closing?.Dispose();
        view!.Event("terminal", null, new { outcome, exitCode = code, state, uncertainCallIds = uncertain }, $"[terminal {outcome}; exit={code}]");
        return code;
    }
}
catch (Exception error)
{
    int code = error is CliError or ArgumentException ? 2 : 3;
    string message = error is CliError expected ? expected.Message : "Operation failed; inspect session status and trusted host diagnostics.";
    try { var closing = app; app = null; closing?.Dispose(); }
    catch { code = 3; message = "Session shutdown failed; inspect persisted recovery state."; }
    Console.Error.WriteLine(Presentation.Safe(message));
    if (options?.Json == true || args.Contains("--json"))
        try { (view ?? new Presentation(true, null)).Event("terminal", null, new { outcome = "error", exitCode = code }, ""); } catch { }
    return code;
}
finally
{
    try { app?.Dispose(); }
    finally { terminal?.Dispose(); Console.CancelKeyPress -= interrupt; }
}
