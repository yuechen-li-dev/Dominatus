using System.Diagnostics;
using Ariadne.OptFlow;
using Ariadne.OptFlow.Presentation;
using System.Reflection;
using System.Text.Json;
using Dominatus.Core.Runtime;
using Dominatus.Llm.OptFlow;

internal static class SessionDemo
{
    private const string Workspace = "simulated-clock";
    private static ConversationSession Create(string path, ConversationContextBudget? budget = null) =>
        ConversationSession.Create(path, Workspace, "openai", "fixture", "Only simulated clock reads.", budget: budget);
    private static ConversationSession Open(string path, string id) => ConversationSession.Open(path, id, Workspace, "openai", "fixture");

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "dominatus-session-demo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string id;
            using (var s = Create(root))
            {
                id = s.Info.Id;
                using var h = new Host(s, new Fixture(Call(), Done("Clock read")));
                h.Start("Read clock");
                h.Finish();
                Require(h.Effects == 1 && s.Info.State == ConversationExecutionState.Completed, "initial result");
            }
            using (var s = Open(root, id))
            {
                var client = new Fixture(Done("Continuation"));
                using var h = new Host(s, client);
                h.Start("Continue");
                h.Finish();
                Require(h.Effects == 0 && client.LastInput.Any(IsResult) && s.Info.State == ConversationExecutionState.Completed && h.CommittedText == "Continuation",
                    "normal continuation");
                Console.WriteLine("A: reopened completed session; original correlated result retained.");
                Console.WriteLine("Embedding: committed Ariadne presentation observed without CLI dependency.");
            }

            using (var s = Create(root))
            {
                id = s.Info.Id;
                using var h = new Host(s, new Fixture(Call()));
                h.Start("Read clock");
                h.TickUntil(() => s.CallEvents.Any(e => e.Stage == ConversationCallStage.ResultAvailable));
                h.Agent.Cancel();
                h.Finish();
                Require(h.Effects == 1 && !s.CallEvents.Any(e => e.Stage == ConversationCallStage.ResultConsumed), "unconsumed result");
            }
            using (var s = Open(root, id))
            {
                var client = new Fixture(Done("Recorded result"));
                using var h = new Host(s, client);
                h.Agent.Resume();
                h.TickUntil(() => h.Agent.State == ConversationExecutionState.Completed);
                Require(h.Effects == 0 && client.LastInput.Any(IsResult) && s.Info.State == ConversationExecutionState.Completed,
                    "recovered result");
                Console.WriteLine("B: durable unconsumed result observed; zero repeated operations.");
            }

            // Abruptly exit a separate instance of this fixture inside the simulated handler.
            // This is a fixed demo subprocess, not an agent-accessible process capability.
            var crashDirectory = Path.Combine(root, "crash");
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
                start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            start.ArgumentList.Add("--session-crash");
            start.ArgumentList.Add(crashDirectory);
            using (var child = Process.Start(start) ?? throw new InvalidOperationException("Fixture child not started"))
            {
                if (!child.WaitForExit(15000)) { child.Kill(entireProcessTree: true); throw new TimeoutException("Fixture child"); }
                Require(child.ExitCode == 73, "abrupt fixture exit");
            }
            id = ConversationSession.List(crashDirectory).Single().Id;
            using (var s = Open(crashDirectory, id))
            {
                Require(s.UncertainOperations.Count == 1, "uncertain operation detected");
                // The fixture is a simulated clock read with a known deterministic value.
                s.Reconcile(s.UncertainOperations.Single().CallId, JsonSerializer.SerializeToElement(new { ok = true, result = 42 }));
                using var h = new Host(s, new Fixture(Done("Reconciled")));
                h.Agent.Resume();
                h.TickUntil(() => h.Agent.State == ConversationExecutionState.Completed);
                Require(h.Effects == 0 && s.CallEvents.Any(e => e.Stage == ConversationCallStage.OutcomeUncertain)
                    && s.Info.State == ConversationExecutionState.Completed, "reconciliation");
                Console.WriteLine("C: abrupt child exit; uncertain intent required host reconciliation; zero repeated operations.");
            }
            using (var s = Create(root, new(2200, 200)))
            {
                var client = new Fixture(Done(new string('x', 1500)), Done("Compacted"));
                using var h = new Host(s, client);
                h.Start("First long objective");
                h.Finish();
                h.Start(new string('y', 350));
                h.Finish();
                Require(s.Compaction is not null && s.Transcript.Count == 4 && h.Agent.ContextStatus?.Fits == true
                    && s.Info.State == ConversationExecutionState.Completed, "compaction");
                Console.WriteLine($"D: compacted {s.Compaction!.Boundary} native items; original {s.Transcript.Count} items retained.");
            }

            using (var s = Create(root))
            {
                id = s.Info.Id;
                var stream = new PartialFixture();
                using var h = new Host(s, stream);
                h.Start("Interrupted stream");
                h.TickUntil(() => stream.Started && h.VisibleText == "Provisional clock text");
                Console.WriteLine("Provisional: " + h.VisibleText);
                h.Agent.Cancel();
                h.Finish();
            }
            using (var s = Open(root, id))
            {
                Require(s.Transcript.Count == 1 && s.CallEvents.Count == 0 && s.Info.State == ConversationExecutionState.Interrupted,
                    "provisional text not committed");
                Console.WriteLine("E: interrupted stream reopened with only committed user item; zero admitted calls.");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    public static void CrashFixture(string directory, string? cliWorkspace = null)
    {
        using var s = cliWorkspace is null ? Create(directory) :
            ConversationSession.Create(directory, cliWorkspace, "fixture", "scripted-v1", "Only simulated clock reads.");
        using var h = new Host(s, new Fixture(Call()), () => Environment.Exit(73));
        h.Start("Simulated clock");
        h.Finish();
        throw new InvalidOperationException("Expected abrupt interruption");
    }

    private static void Require(bool ok, string label) { if (!ok) throw new InvalidOperationException("Fixture failed: " + label); }
    private static bool IsResult(JsonElement item) => item.TryGetProperty("type", out var t) && t.GetString() == "function_call_output";
    private static LlmConversationTurn Call() => new("call",
        [JsonSerializer.SerializeToElement(new { type = "function_call", call_id = "clock-1", name = "clock", arguments = "{}" })],
        "", [new("clock-1", "clock", "{}")], 2, 1);
    private static LlmConversationTurn Done(string text) => new("done",
        [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } })],
        text, [], 2, 1);
    private sealed class Fixture(params LlmConversationTurn[] turns) : ILlmConversationClient
    {
        private readonly Queue<LlmConversationTurn> _turns = new(turns);
        public IReadOnlyList<JsonElement> LastInput { get; private set; } = [];
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
        { LastInput = request.Input; return Task.FromResult(_turns.Dequeue()); }
    }

    private sealed class PartialFixture : ILlmStreamingConversationClient
    {
        public bool Started { get; private set; }
        public bool CanStream => true;
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct) => throw new NotSupportedException();
        public async Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request, Action<LlmStreamDelta> onDelta, CancellationToken ct)
        {
            onDelta(new("Provisional clock text"));
            Started = true;
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }
    private sealed record Clock : IActuationCommand;
    private sealed class Host : IDisposable
    {
        private readonly ActuatorHost _host = new();
        private readonly AiWorld _world;
        private readonly AiAgent _agent;
        private readonly ConversationInteraction _interaction;
        public string? CommittedText { get; private set; }
        public string VisibleText { get; private set; } = "";
        public int Effects { get; private set; }
        public ConversationAgent Agent { get; }
        public Host(ConversationSession session, ILlmConversationClient client, Action? atEffect = null)
        {
            using var schema = JsonDocument.Parse("""{"type":"object","properties":{},"required":[],"additionalProperties":false}""");
            _host.Register<Clock>(new Handler(() => { Effects++; atEffect?.Invoke(); }));
            Agent = new(client, session, [ConversationTool.Create<Clock, int>("clock", "Read simulated clock",
                schema.RootElement, _ => new(), _ => true, value => JsonSerializer.SerializeToElement(value))]);
            _world = new(_host);
            _agent = Agent.CreateAgent(_host);
            _world.Add(_agent);
            _interaction = new(Agent, _agent, new HumanInteraction());
        }
        public void Start(string objective)
        {
            if (_interaction.Inputs.Submit(objective) is null) throw new InvalidOperationException("Embedding input queue full");
            Tick(); Tick();
        }
        private void Tick()
        {
            _interaction.Pump();
            _world.Tick(.01f);
            foreach (var e in _interaction.Poll().OfType<AssistantPresentation>())
            {
                if (e.Phase == AssistantPresentationPhase.Provisional) VisibleText += e.Text;
                if (e.Phase == AssistantPresentationPhase.Committed) CommittedText = e.Text;
            }
        }
        public void Finish() => TickUntil(() => Agent.State is ConversationExecutionState.Completed or ConversationExecutionState.Interrupted
            or ConversationExecutionState.ResourceLimitReached or ConversationExecutionState.Failed);
        public void TickUntil(Func<bool> predicate)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate())
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("Fixture did not finish");
                Tick();
                Thread.Sleep(1);
            }
        }
        public void Dispose() => _host.Dispose();

        private sealed class Handler(Action action) : IActuationHandler<Clock>
        {
            public ActuatorHost.HandlerResult Handle(ActuatorHost host, AiCtx ctx, ActuationId id, Clock command)
            { action(); return ActuatorHost.HandlerResult.CompletedWithPayload(42); }
        }
    }
}
