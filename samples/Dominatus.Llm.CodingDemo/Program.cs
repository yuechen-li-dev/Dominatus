using System.Diagnostics;
using Ariadne.OptFlow;
using Ariadne.OptFlow.Presentation;
using System.Reflection;
using System.Text.Json;
using Dominatus.Actuators.Standard;
using Dominatus.Core.Runtime;
using Dominatus.Llm.OptFlow;

if (args is ["--verify"])
{
    // Trusted verifier outside the edited workspace. It inspects fixed source
    // files as data; it never executes model-authored source or build scripts.
    return Fixture.Verify(Directory.GetCurrentDirectory());
}

var root = Path.Combine(Path.GetTempPath(), "dominatus-m2-demo", Guid.NewGuid().ToString("N"));
var workspace = Path.Combine(root, "workspace");
var store = Path.Combine(root, "sessions");
Directory.CreateDirectory(workspace);
try
{
    File.WriteAllText(Path.Combine(workspace, "Widget.cs"), Fixture.Initial);
    var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? throw new InvalidOperationException(
        "Set DOTNET_HOST_PATH to the absolute trusted dotnet executable before running this fixture.");
    var operation = new RunProcessCommand("verify", [Assembly.GetExecutingAssembly().Location, "--verify"], "workspace");
    var granted = new List<string>();
    bool Approve(IActuationCommand command)
    {
        bool allowed = command switch
        {
            ReadTextFileRangeCommand { Path: "Widget.cs" } => true,
            WriteTextFileCommand { Path: "WidgetTests.cs", Text: Fixture.TestSource, Overwrite: false } => true,
            EditTextFileCommand { Path: "Widget.cs", Original: "return 3;", Replacement: "return 4;" } => true,
            EditTextFileCommand { Path: "Widget.cs", Original: "return 4;", Replacement: "return 5;" } => true,
            RunProcessCommand p => p.Process == operation.Process && p.Arguments.SequenceEqual(operation.Arguments)
                && p.WorkingDirectoryRoot == "workspace" && p.WorkingDirectory == "" && p.Environment is null,
            _ => false
        };
        if (allowed) granted.Add(command.GetType().Name);
        return allowed;
    }
    ActuatorHost CreateHost()
    {
        var host = new ActuatorHost();
        host.RegisterStandardFileActuators(new() { Roots = [new("workspace", workspace)], MaxReadBytes = 8192, MaxWriteBytes = 8192 });
        host.RegisterStandardProcessActuators(new()
        {
            Processes = [new("verify", dotnet)], WorkingDirectoryRoots = [new("workspace", workspace)],
            InheritEnvironment = false, DefaultTimeout = TimeSpan.FromSeconds(5), MaxTimeout = TimeSpan.FromSeconds(5),
            MaxStdoutBytes = 4096, MaxStderrBytes = 4096
        });
        return host;
    }
    ConversationAgent Run(ConversationSession session, ActuatorHost host, string objective)
    {
        var tools = CodingTools.Create("workspace", Approve, CodingToolKinds.Read | CodingToolKinds.Write | CodingToolKinds.Edit | CodingToolKinds.Shell,
            new Dictionary<string, RunProcessCommand> { ["verify"] = operation });
        var agent = new ConversationAgent(new Fixture(), session, tools);
        var world = new AiWorld(host);
        var runtime = agent.CreateAgent(host); world.Add(runtime);
        var interaction = new ConversationInteraction(agent, runtime, new HumanInteraction());
        interaction.Inputs.Submit(objective);
        var timer = Stopwatch.StartNew();
        bool started = false;
        int initialCount = session.Transcript.Count;
        do
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException();
            interaction.Pump(); world.Tick(.01f);
            foreach (var e in interaction.Poll())
            {
                if (e is AssistantPresentation { Phase: AssistantPresentationPhase.Provisional } text) Console.WriteLine($"Provisional: {text.Text}");
                if (e is ToolPresentation { Stage: "ResultAvailable" } tool) Console.WriteLine($"{tool.Name} ({tool.Id}): {tool.Data}");
                if (e is InteractionProgress progress) Console.WriteLine($"State: {progress.State}");
            }
            started |= session.Transcript.Count > initialCount;
            Thread.Sleep(1);
        } while (!started || agent.State is ConversationExecutionState.AwaitingObjective or ConversationExecutionState.AwaitingModelResponse or ConversationExecutionState.ExecutingTools || interaction.Inputs.Pending.Count > 0);
        return agent;
    }
    string id;
    int events;
    using (var session = ConversationSession.Create(store, workspace, "fixture", "coding", "Use the scoped source-text tools."))
    {
        id = session.Info.Id;
        await using var host = CreateHost();
        var agent = Run(session, host, "Correct the fixture's return value and verify it.");
        var processResults = agent.CallEvents.Where(e => e.Name == "shell" && e.Stage == ConversationCallStage.ResultAvailable)
            .Select(e => e.Result!.Value.GetProperty("result").GetProperty("exitCode").GetInt32()).ToArray();
        if (agent.State != ConversationExecutionState.Completed || !processResults.SequenceEqual(new[] { 1, 0 })
            || granted.Count != 6 || agent.ModelTurns != 7 || Fixture.Verify(workspace) != 0)
            throw new InvalidOperationException("Coding fixture verification failed.");
        events = session.CallEvents.Count;
        Console.WriteLine($"Completed: {agent.Text}; {granted.Count} explicit fixture grants; {agent.ModelTurns} model turns; session {id}");
    }
    using (var reopened = ConversationSession.Open(store, id, workspace, "fixture", "coding"))
    {
        await using var host = CreateHost();
        var followup = Run(reopened, host, "Report persisted verification outcome.");
        if (followup.State != ConversationExecutionState.Completed || granted.Count != 6 || reopened.CallEvents.Count != events
            || followup.ModelTurns != 1 || Fixture.Verify(workspace) != 0)
            throw new InvalidOperationException("Continuation redispatched or lost the verified result.");
        Console.WriteLine("Reopened session: verification retained; zero repeated operations.");
    }
    return 0;
}
finally { Directory.Delete(root, recursive: true); }

sealed class Fixture : ILlmStreamingConversationClient
{
    public const string Initial = "public static class Widget { public static int Value() { return 3; } }\n";
    public const string Final = "public static class Widget { public static int Value() { return 5; } }\n";
    public const string TestSource = "// Fixture assertion: Widget.Value() must equal 5.\n";
    public static int Verify(string workspace)
    {
        var actual = File.ReadAllText(Path.Combine(workspace, "Widget.cs"));
        var tests = File.ReadAllText(Path.Combine(workspace, "WidgetTests.cs"));
        if (actual != Final || tests != TestSource)
        {
            Console.Error.WriteLine("Fixture expected return 5.");
            return 1;
        }
        Console.WriteLine("Source-text verification passed.");
        return 0;
    }

    public bool CanStream => true;
    public async Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request, Action<LlmStreamDelta> onText, CancellationToken ct)
    {
        var turn = await RespondAsync(request, ct);
        onText(new(turn.Text));
        await Task.Delay(20, ct);
        return turn;
    }

    public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var results = request.Input.Where(i => i.TryGetProperty("type", out var t) && t.GetString() == "function_call_output").Select(i =>
        {
            using var doc = JsonDocument.Parse(i.GetProperty("output").GetString()!);
            if (!doc.RootElement.GetProperty("ok").GetBoolean()) throw new InvalidOperationException("Unexpected tool failure.");
            return doc.RootElement.GetProperty("result").Clone();
        }).ToArray();
        var call = results.Length switch
        {
            0 => Call("read", new { path = "Widget.cs" }),
            1 when results[0].GetProperty("text").GetString() == Initial => Call("edit",
                new { path = "Widget.cs", original = "return 3;", replacement = "return 4;", expected_revision = results[0].GetProperty("revision").GetString() }),
            2 => Call("write", new { path = "WidgetTests.cs", text = TestSource, overwrite = false }),
            3 => Call("shell", new { operation = "verify" }),
            4 when results[3].GetProperty("exitCode").GetInt32() == 1 => Call("edit",
                new { path = "Widget.cs", original = "return 4;", replacement = "return 5;", expected_revision = results[1].GetProperty("revision").GetString() }),
            5 => Call("shell", new { operation = "verify" }),
            6 when results[5].GetProperty("exitCode").GetInt32() == 0 => null,
            _ => throw new InvalidOperationException("Unexpected fixture result.")
        };
        if (call is null)
            return Task.FromResult(new LlmConversationTurn("final",
                [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "Verified." } } })],
                "Verified.", [], 10, 5));
        string text = "Reviewed fixture step: " + call.Name;
        return Task.FromResult(new LlmConversationTurn($"turn-{results.Length}",
            [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } }),
             JsonSerializer.SerializeToElement(new { type = "function_call", call_id = call.CallId, name = call.Name, arguments = call.Arguments })],
            text, [call], 10, 5));

        LlmFunctionCall Call(string name, object arguments) => new($"call-{results.Length}", name, JsonSerializer.Serialize(arguments));
    }
}
