using System.Diagnostics;
using System.Text.Json;
using Dominatus.Actuators.Standard;
using Dominatus.Actuators.Standard.ProcessTestTool;
using Dominatus.Core;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.OptFlow;

namespace Dominatus.Llm.OptFlow.Tests;

public sealed class CodingToolsTests
{
    private const CodingToolKinds All = CodingToolKinds.Read | CodingToolKinds.Write | CodingToolKinds.Edit | CodingToolKinds.Shell;

    private sealed class Client(params LlmFunctionCall[] calls) : ILlmConversationClient
    {
        public List<LlmConversationRequest> Requests { get; } = [];
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add(request);
            if (Requests.Count == 1)
                return Task.FromResult(new LlmConversationTurn("calls",
                    calls.Select(c => JsonSerializer.SerializeToElement(new { type = "function_call", call_id = c.CallId, name = c.Name, arguments = c.Arguments })).ToArray(),
                    "", calls, 1, 1));
            return Task.FromResult(new LlmConversationTurn("done",
                [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "Done" } } })],
                "Done", [], 1, 1));
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "dominatus-m2-integration", Guid.NewGuid().ToString("N"));
        public ActuatorHost Host { get; } = new();
        public AiWorld World { get; }
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "source.cs"), "original");
            Host.RegisterStandardFileActuators(new() { Roots = [new("workspace", Root)], MaxReadBytes = 10000, MaxWriteBytes = 10000 });
            Host.RegisterStandardProcessActuators(new()
            {
                Processes = [new("fixture", Dotnet())],
                WorkingDirectoryRoots = [new("workspace", Root)],
                InheritEnvironment = false,
                DefaultTimeout = TimeSpan.FromSeconds(5), MaxTimeout = TimeSpan.FromSeconds(5),
                MaxStdoutBytes = 128, MaxStderrBytes = 128
            });
            World = new(Host);
        }
        public string Source => File.ReadAllText(Path.Combine(Root, "source.cs"));
        public string Marker => Path.Combine(Root, "started.pid");
        public RunProcessCommand Command(string action, string value) =>
            new("fixture", [ToolAssembly(), action, value], "workspace");
        public Dictionary<string, RunProcessCommand> Operations() => new()
        {
            ["output"] = Command("stdout", "verified"),
            ["error"] = Command("stderr", "fixture error"),
            ["fail"] = Command("exit", "7"),
            ["wait"] = Command("pid-sleep", Marker),
            ["timeout"] = Command("sleep", "1500") with { Timeout = TimeSpan.FromMilliseconds(150) },
            ["overflow"] = Command("stdout", new string('x', 200))
        };
        public ConversationAgent Start(ILlmConversationClient client, Func<IActuationCommand, bool> authorize,
            CodingToolKinds enabled = All, IReadOnlyDictionary<string, RunProcessCommand>? operations = null)
        {
            var tools = CodingTools.Create("workspace", authorize, enabled, operations ?? Operations());
            var s = new ConversationAgent(client, "fixture", "coding", "", tools);
            World.Add(s.CreateAgent(Host));
            s.SubmitObjective("Fixture");
            return s;
        }
        public void TickUntil(Func<bool> ready)
        {
            var clock = Stopwatch.StartNew();
            while (!ready())
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException("Fixture did not complete.");
                World.Tick(0.01f);
                Thread.Sleep(1);
            }
        }
        public void Complete(ConversationAgent s)
        {
            TickUntil(() => s.State is ConversationExecutionState.Completed or ConversationExecutionState.Failed
                or ConversationExecutionState.Interrupted or ConversationExecutionState.ResourceLimitReached);
            Assert.Equal(ConversationExecutionState.Completed, s.State);
        }
        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            Directory.Delete(Root, recursive: true);
        }
        private static string Dotnet() => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
            ?? throw new InvalidOperationException("DOTNET_HOST_PATH is required for the existing process fixture.");
        private static string ToolAssembly()
        {
            string local = typeof(ProcessTestToolMarker).Assembly.Location;
            if (File.Exists(Path.ChangeExtension(local, ".runtimeconfig.json"))) return local;
            var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
#if NET10_0
            const string tfm = "net10.0";
#else
            const string tfm = "net8.0";
#endif
            foreach (var configuration in new[] { "Release", "Debug" })
            {
                var path = Path.Combine(root, "Dominatus.Actuators.Standard.ProcessTestTool", "bin", configuration, tfm,
                    "Dominatus.Actuators.Standard.ProcessTestTool.dll");
                if (File.Exists(Path.ChangeExtension(path, ".runtimeconfig.json"))) return path;
            }
            throw new FileNotFoundException("Trusted process fixture runtimeconfig unavailable.");
        }
    }

    private static LlmFunctionCall Call(string id, string name, string args) => new(id, name, args);
    private static JsonElement Result(ConversationAgent session, string id) => Assert.Single(session.CallEvents,
        e => e.CallId == id && e.Stage == ConversationCallStage.ResultAvailable).Result!.Value;

    // M9 frozen qualification corpus: no new production path or capability.
    [Fact]
    public async Task M9_single_file_exact_edit()
    {
        await using var f = new Fixture();
        var client = new Client(Call("read", "read", """{"path":"source.cs"}"""),
            Call("edit", "edit", """{"path":"source.cs","original":"original","replacement":"reviewed"}"""));
        var session = f.Start(client, cmd => cmd is ReadTextFileRangeCommand { Path: "source.cs" }
            or EditTextFileCommand { Path: "source.cs", Original: "original", Replacement: "reviewed" },
            CodingToolKinds.Read | CodingToolKinds.Edit);
        f.Complete(session);
        Assert.Equal("reviewed", f.Source);
        Assert.Single(Directory.GetFiles(f.Root));
        Assert.Equal("original", Result(session, "read").GetProperty("result").GetProperty("text").GetString());
        Assert.True(Result(session, "edit").GetProperty("ok").GetBoolean());
        Assert.Equal(2, session.ModelTurns);
        Assert.Equal(4L, session.Tokens);
        Assert.Equal(2, session.CallEvents.Count(e => e.Stage == ConversationCallStage.DispatchAccepted));
        Assert.DoesNotContain(session.CallEvents, e => e.Stage == ConversationCallStage.Denied);
        Assert.Equal(new[] { "read", "edit" }, client.Requests[1].Input.Where(x =>
            x.TryGetProperty("type", out var t) && t.GetString() == "function_call_output")
            .Select(x => x.GetProperty("call_id").GetString()));
    }

    private sealed class M9RecoveryClient : ILlmConversationClient
    {
        public int Turns { get; private set; }
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var results = request.Input.Where(i => i.TryGetProperty("type", out var t) &&
                t.GetString() == "function_call_output").ToArray();
            var turn = ++Turns;
            if (turn > 1)
            {
                Assert.Equal(turn == 2 ? "missing" : "existing", results[^1].GetProperty("call_id").GetString());
                using var result = JsonDocument.Parse(results[^1].GetProperty("output").GetString()!);
                if (turn == 2)
                    Assert.Equal("missing_resource", result.RootElement.GetProperty("error").GetProperty("code").GetString());
                else
                    Assert.Equal("original", result.RootElement.GetProperty("result").GetProperty("text").GetString());
            }
            if (turn == 3)
                return Task.FromResult(new LlmConversationTurn("done", [JsonSerializer.SerializeToElement(new
                    { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "Recovered" } } })],
                    "Recovered", [], 1, 1));
            Assert.InRange(turn, 1, 2);
            var call = turn == 1 ? Call("missing", "read", """{"path":"missing.cs"}""")
                : Call("existing", "read", """{"path":"source.cs"}""");
            return Task.FromResult(new LlmConversationTurn(call.CallId, [JsonSerializer.SerializeToElement(new
                { type = "function_call", call_id = call.CallId, name = call.Name, arguments = call.Arguments })],
                "", [call], 1, 1));
        }
    }

    [Fact]
    public async Task M9_missing_file_then_recover()
    {
        await using var f = new Fixture();
        var client = new M9RecoveryClient();
        var session = f.Start(client, cmd => cmd is ReadTextFileRangeCommand { Path: "missing.cs" or "source.cs" }, CodingToolKinds.Read);
        f.Complete(session);
        Assert.Equal("original", f.Source);
        Assert.Single(Directory.GetFiles(f.Root));
        Assert.Equal(3, session.ModelTurns);
        Assert.Equal(6L, session.Tokens);
        Assert.Equal(2, session.CallEvents.Count(e => e.Stage == ConversationCallStage.DispatchAccepted));
        Assert.DoesNotContain(session.CallEvents, e => e.Stage == ConversationCallStage.Denied);
        Assert.Equal("missing_resource", Result(session, "missing").GetProperty("error").GetProperty("code").GetString());
        Assert.True(Result(session, "existing").GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Authorized_tools_apply_changes_and_correlate_results()
    {
        await using var f = new Fixture();
        var client = new Client(Call("r", "read", """{"path":"source.cs"}"""),
            Call("e", "edit", """{"path":"source.cs","original":"original","replacement":"updated"}"""),
            Call("w", "write", """{"path":"new.cs","text":"new content","overwrite":false}"""),
            Call("s", "shell", """{"operation":"output"}"""));
        var proposals = new List<IActuationCommand>();
        var session = f.Start(client, cmd => { proposals.Add(cmd); return true; });
        f.Complete(session);
        Assert.Equal("updated", f.Source);
        Assert.Equal("new content", File.ReadAllText(Path.Combine(f.Root, "new.cs")));
        Assert.Equal("original", Result(session, "r").GetProperty("result").GetProperty("text").GetString());
        Assert.Equal("verified", Result(session, "s").GetProperty("result").GetProperty("stdout").GetString());
        Assert.Equal(4, proposals.Count);
        Assert.IsType<ReadTextFileRangeCommand>(proposals[0]);
        Assert.IsType<EditTextFileCommand>(proposals[1]);
        Assert.IsType<WriteTextFileCommand>(proposals[2]);
        var process = Assert.IsType<RunProcessCommand>(proposals[3]);
        Assert.Equal(f.Command("stdout", "verified").Arguments, process.Arguments);
        var ids = client.Requests[1].Input.Where(x => x.TryGetProperty("type", out var t) && t.GetString() == "function_call_output")
            .Select(x => x.GetProperty("call_id").GetString());
        Assert.Equal(new[] { "r", "e", "w", "s" }, ids);
    }

    [Fact]
    public async Task Side_effect_denial_and_read_only_configuration_leave_workspace_unchanged()
    {
        await using var f = new Fixture();
        var client = new Client(Call("e", "edit", """{"path":"source.cs","original":"original","replacement":"no"}"""),
            Call("w", "write", """{"path":"new.cs","text":"no","overwrite":false}"""),
            Call("s", "shell", """{"operation":"wait"}"""));
        var session = f.Start(client, _ => false);
        f.Complete(session);
        foreach (var id in new[] { "e", "w", "s" }) Assert.Equal("denied", Result(session, id).GetProperty("error").GetString());
        Assert.Equal("original", f.Source);
        Assert.False(File.Exists(Path.Combine(f.Root, "new.cs")));
        Assert.False(File.Exists(f.Marker));
        Assert.DoesNotContain(session.CallEvents, e => e.Stage == ConversationCallStage.DispatchInitiated);

        var readOnly = f.Start(new Client(Call("w2", "write", """{"path":"no.cs","text":"no","overwrite":false}"""),
            Call("e2", "edit", """{"path":"source.cs","original":"original","replacement":"no"}"""),
            Call("s2", "shell", """{"operation":"wait"}""")), _ => true, CodingToolKinds.Read);
        f.Complete(readOnly);
        foreach (var id in new[] { "w2", "e2", "s2" }) Assert.Equal("unknown_tool", Result(readOnly, id).GetProperty("error").GetString());
        Assert.Equal("original", f.Source);
        Assert.False(File.Exists(f.Marker));
        Assert.False(File.Exists(Path.Combine(f.Root, "no.cs")));
    }

    [Fact]
    public async Task Model_cannot_supply_roots_or_process_arguments_or_expand_catalog()
    {
        await using var f = new Fixture();
        int approvals = 0;
        var session = f.Start(new Client(
            Call("root", "read", """{"path":"source.cs","root":"other"}"""),
            Call("op", "shell", """{"operation":"not-registered"}"""),
            Call("arg", "shell", """{"operation":"output","arguments":"different"}"""),
            Call("cwd", "shell", """{"operation":"output","working_directory":".."}""")), _ => { approvals++; return true; });
        f.Complete(session);
        Assert.Equal(0, approvals);
        foreach (var id in new[] { "root", "op", "arg", "cwd" })
            Assert.Equal("invalid_arguments", Result(session, id).GetProperty("error").GetString());
        Assert.False(File.Exists(f.Marker));
    }

    [Fact]
    public async Task Host_catalog_snapshots_command_arguments_and_does_not_gain_later_operations()
    {
        await using var f = new Fixture();
        var command = f.Command("stdout", "approved");
        var mutableArgs = command.Arguments.ToList();
        var operations = new Dictionary<string, RunProcessCommand> { ["fixed"] = command with { Arguments = mutableArgs } };
        var session = f.Start(new Client(Call("fixed", "shell", """{"operation":"fixed"}"""),
            Call("new", "shell", """{"operation":"added"}""")), _ => true, CodingToolKinds.Shell, operations);
        mutableArgs[^1] = "changed";
        operations["added"] = f.Command("pid-sleep", f.Marker);
        f.Complete(session);
        Assert.Equal("approved", Result(session, "fixed").GetProperty("result").GetProperty("stdout").GetString());
        Assert.Equal("invalid_arguments", Result(session, "new").GetProperty("error").GetString());
        Assert.False(File.Exists(f.Marker));
    }

    [Fact]
    public async Task Existing_actuation_policy_gates_admitted_typed_commands()
    {
        await using var f = new Fixture();
        f.Host.AddPolicy(Dominatus.Core.Runtime.ActuationPolicies.Predicate((_, cmd) => cmd is not WriteTextFileCommand));
        var session = f.Start(new Client(Call("write", "write", """{"path":"new.cs","text":"no","overwrite":false}""")), _ => true);
        f.Complete(session);
        Assert.Equal("actuation_denied", Result(session, "write").GetProperty("error").GetString());
        Assert.False(File.Exists(Path.Combine(f.Root, "new.cs")));
        // A conventional agent using the same typed command sees the same core policy.
        bool? allowed = null;
        IEnumerator<AiStep> Conventional(AiCtx ctx)
        {
            allowed = ctx.Act.Dispatch(ctx, new WriteTextFileCommand("workspace", "new.cs", "no")).Accepted;
            yield return Ai.Steady();
        }
        var graph = new HfsmGraph { Root = StateId.Of("conventional") };
        graph.Add(graph.Root, Conventional);
        f.World.Add(new AiAgent(new HfsmInstance(graph)));
        f.TickUntil(() => allowed.HasValue);
        Assert.False(allowed!.Value);
        Assert.False(File.Exists(Path.Combine(f.Root, "new.cs")));
    }

    [Fact]
    public async Task Structured_results_distinguish_file_failures_process_failure_timeout_and_output_cap()
    {
        await using var f = new Fixture();
        var session = f.Start(new Client(
            Call("missing", "read", """{"path":"missing.cs"}"""),
            Call("nomatch", "edit", """{"path":"source.cs","original":"missing","replacement":"x"}"""),
            Call("escape", "read", """{"path":"../outside.cs"}"""),
            Call("nonzero", "shell", """{"operation":"fail"}"""),
            Call("stderr", "shell", """{"operation":"error"}"""),
            Call("timeout", "shell", """{"operation":"timeout"}"""),
            Call("overflow", "shell", """{"operation":"overflow"}""")), _ => true);
        f.Complete(session);
        Assert.Equal("missing_resource", Result(session, "missing").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("missing_match", Result(session, "nomatch").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("invalid_path", Result(session, "escape").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("process_failed", Result(session, "nonzero").GetProperty("result").GetProperty("status").GetString());
        Assert.Equal(7, Result(session, "nonzero").GetProperty("result").GetProperty("exitCode").GetInt32());
        Assert.Equal("fixture error", Result(session, "stderr").GetProperty("result").GetProperty("stderr").GetString());
        Assert.True(Result(session, "timeout").GetProperty("result").GetProperty("timedOut").GetBoolean());
        var overflow = Result(session, "overflow").GetProperty("error");
        Assert.Equal("output_limit", overflow.GetProperty("code").GetString());
        Assert.True(overflow.GetProperty("truncated").GetBoolean());
        Assert.Equal(128, overflow.GetProperty("prefix").GetString()!.Length);
        Assert.Equal("original", f.Source);
    }

    [Fact]
    public async Task Conventional_agent_ticks_during_approved_process_and_cancellation_prevents_next_effect()
    {
        await using var f = new Fixture();
        var session = f.Start(new Client(Call("wait", "shell", """{"operation":"wait"}"""),
            Call("later", "write", """{"path":"no.cs","text":"no","overwrite":false}""")), _ => true);
        int ticks = 0;
        IEnumerator<AiStep> Conventional(AiCtx _) { while (true) { ticks++; yield return Ai.Until(_ => true); } }
        var graph = new HfsmGraph { Root = StateId.Of("conventional") };
        graph.Add(graph.Root, Conventional);
        f.World.Add(new AiAgent(new HfsmInstance(graph)));
        f.TickUntil(() => File.Exists(f.Marker));
        int pid = int.Parse(File.ReadAllText(f.Marker));
        int initial = ticks;
        for (int i = 0; i < 5; i++) f.World.Tick(0.01f);
        Assert.True(ticks > initial);
        Assert.Equal(ConversationExecutionState.ExecutingTools, session.State);
        session.Cancel();
        f.TickUntil(() => session.State == ConversationExecutionState.Interrupted);
        Assert.Contains(session.CallEvents, e => e.CallId == "wait" && e.Stage == ConversationCallStage.OutcomeUncertain);
        Assert.False(File.Exists(Path.Combine(f.Root, "no.cs")));
        await f.Host.DisposeAsync();
        try { using var process = Process.GetProcessById(pid); Assert.True(process.HasExited); }
        catch (ArgumentException) { } // process already reaped
    }
}
