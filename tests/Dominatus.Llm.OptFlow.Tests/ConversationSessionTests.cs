using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dominatus.Core.Runtime;

namespace Dominatus.Llm.OptFlow.Tests;

public sealed class ConversationSessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dominatus-session-" + Guid.NewGuid().ToString("N"));
    private string Workspace => "fixture-workspace";
    private ConversationSession Create(ConversationContextBudget? budget = null, ConversationLimits? limits = null) =>
        ConversationSession.Create(_dir, Workspace, "openai", "fixture", "Only simulated reads", limits, budget);
    private ConversationSession Open(string id) => ConversationSession.Open(_dir, id, Workspace, "openai", "fixture");
    private string PathFor(string id) => Path.Combine(_dir, id + ".session");
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static LlmConversationTurn Done(string text = "Done") => new("done",
        [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } })],
        text, [], 2, 3);
    private static LlmConversationTurn Propose(string id = "read-1") => new("call",
        [J("""{"type":"reasoning","encrypted_content":"opaque"}"""),
        JsonSerializer.SerializeToElement(new { type = "function_call", call_id = id, name = "read_clock", arguments = "{}" })],
        "", [new(id, "read_clock", "{}")], 2, 3);
    private sealed class Fixture(params LlmConversationTurn[] turns) : ILlmConversationClient
    {
        private readonly Queue<LlmConversationTurn> _turns = new(turns);
        public List<LlmConversationRequest> Requests { get; } = [];
        public Action<LlmConversationRequest>? BeforeResponse { get; init; }
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
        { Requests.Add(request); BeforeResponse?.Invoke(request); return Task.FromResult(_turns.Dequeue()); }
    }
    private sealed class StreamingFixture : ILlmStreamingConversationClient
    {
        public bool CanStream => true;
        public bool Started { get; private set; }
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct) => throw new NotSupportedException();
        public async Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request, Action<LlmStreamDelta> onDelta, CancellationToken ct)
        {
            onDelta(new("Provisional"));
            Started = true;
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }
    private sealed record ClockCommand : IActuationCommand;
    private sealed class ClockHandler(Action? onEffect, bool fail = false) : IActuationHandler<ClockCommand>
    {
        public int Effects { get; private set; }
        public ActuatorHost.HandlerResult Handle(ActuatorHost host, AiCtx ctx, ActuationId id, ClockCommand command)
        {
            Effects++;
            onEffect?.Invoke();
            return fail ? ActuatorHost.HandlerResult.CompletedFailure("fixture") : ActuatorHost.HandlerResult.CompletedWithPayload(42);
        }
    }
    private sealed class Harness : IDisposable
    {
        private readonly ActuatorHost _host = new();
        private readonly AiWorld _world;
        public ConversationAgent Agent { get; }
        public ClockHandler Handler { get; }
        public Harness(ConversationSession session, ILlmConversationClient client, bool allow = true, Action? onEffect = null, bool fail = false, Action? onAuthorize = null)
        {
            Handler = new(onEffect, fail);
            _host.Register<ClockCommand>(Handler);
            var tool = ConversationTool.Create<ClockCommand, int>("read_clock", "Read the simulated clock",
                J("""{"type":"object","properties":{},"required":[],"additionalProperties":false}"""), _ => new(), _ => { onAuthorize?.Invoke(); return allow; },
                x => JsonSerializer.SerializeToElement(x));
            Agent = new(client, session, [tool]);
            _world = new(_host);
            _world.Add(Agent.CreateAgent(_host));
        }
        public void TickUntil(Func<bool> predicate)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate())
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException($"{Agent.State} {Agent.Reason}");
                _world.Tick(.01f);
                Thread.Sleep(1);
            }
        }
        public void Finish() => TickUntil(() => Agent.State is ConversationExecutionState.Completed or ConversationExecutionState.Failed
            or ConversationExecutionState.Interrupted or ConversationExecutionState.ResourceLimitReached);
        public void Run(string objective = "Read") { Agent.SubmitObjective(objective); _world.Tick(.01f); _world.Tick(.01f); Finish(); }
        public void Dispose() => _host.Dispose();
    }

    [Fact]
    public void Create_list_reopen_and_continue_with_current_authorization()
    {
        string id;
        JsonElement[] history;
        using (var session = Create())
        {
            id = session.Info.Id;
            Assert.Equal(id, Assert.Single(ConversationSession.List(_dir)).Id);
            using var h = new Harness(session, new Fixture(Propose(), Done()), onEffect: () =>
                Assert.Contains(session.CallEvents, e => e.Stage == ConversationCallStage.DispatchInitiated));
            h.Run();
            Assert.Equal(ConversationExecutionState.Completed, h.Agent.State);
            Assert.Equal(1, h.Handler.Effects);
            Assert.Equal(10, session.Info.Tokens);
            history = session.Transcript.ToArray();
        }
        using var opened = Open(id);
        Assert.Equal(history.Select(x => x.GetRawText()), opened.Transcript.Select(x => x.GetRawText()));
        var client = new Fixture(Propose("read-2"), Done("Continued"));
        using var continued = new Harness(opened, client, allow: false);
        continued.Run("Follow up");
        Assert.Equal(0, continued.Handler.Effects);
        Assert.Equal("Continued", continued.Agent.Text);
        Assert.Contains(opened.CallEvents, e => e.CallId == "read-2" && e.Stage == ConversationCallStage.Denied);
        Assert.Equal("opaque", client.Requests[0].Input[1].GetProperty("encrypted_content").GetString());
    }

    [Fact]
    public void Exclusive_lease_and_identity_checks()
    {
        string id;
        using (var s = Create())
        {
            id = s.Info.Id;
            Assert.ThrowsAny<IOException>(() => Open(id));
        }
        Assert.Throws<InvalidOperationException>(() => ConversationSession.Open(_dir, id, "other", "openai", "fixture"));
        Assert.Throws<InvalidOperationException>(() => ConversationSession.Open(_dir, id, Workspace, "anthropic", "fixture"));
        Assert.Throws<InvalidOperationException>(() => ConversationSession.Open(_dir, id, Workspace, "openai", "other"));
        Assert.Throws<ArgumentException>(() => Open("../escape"));
        Assert.Throws<ArgumentException>(() => Open(Path.GetFullPath(id)));
    }

    // Capture the actual committed pre-effect snapshot from inside a simulated operation.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Interrupted_intent_requires_reconciliation_without_redispatch(bool abandon)
    {
        string id;
        byte[]? intent = null;
        using (var session = Create())
        {
            id = session.Info.Id;
            using var h = new Harness(session, new Fixture(Propose(), Done()), onEffect: () =>
            {
                Assert.Contains(session.CallEvents, e => e.Stage == ConversationCallStage.DispatchInitiated);
                intent = File.ReadAllBytes(PathFor(id));
            });
            h.Run();
            Assert.Equal(1, h.Handler.Effects);
        }
        File.WriteAllBytes(PathFor(id), Assert.IsType<byte[]>(intent));
        using var reopened = Open(id);
        Assert.Equal(ConversationExecutionState.Interrupted, reopened.Info.State);
        Assert.Equal("read-1", Assert.Single(reopened.UncertainOperations).CallId);
        Assert.Throws<InvalidOperationException>(() => new ConversationAgent(new Fixture(), reopened, []));
        Assert.Throws<InvalidDataException>(() => reopened.Reconcile("read-1", J("""{"result":42}""")));
        if (abandon) reopened.AbandonOperation("read-1");
        else reopened.Reconcile("read-1", J("""{"ok":true,"result":42}"""));
        Assert.Empty(reopened.UncertainOperations);
        using var h2 = new Harness(reopened, new Fixture(Done("Reconciled")));
        h2.Agent.Resume();
        h2.TickUntil(() => h2.Agent.State == ConversationExecutionState.Completed);
        Assert.Equal(0, h2.Handler.Effects);
        Assert.Contains(reopened.CallEvents, e => e.Stage == ConversationCallStage.OutcomeUncertain);
        Assert.Contains(reopened.CallEvents, e => e.Stage == ConversationCallStage.Reconciled &&
            e.Result!.Value.GetProperty("ok").GetBoolean() == !abandon);
        Assert.Contains(reopened.CallEvents, e => e.Stage == ConversationCallStage.ResultConsumed);
    }

    // Simulate the precise atomic snapshot immediately after ResultAvailable and before
    // transcript consumption, using the lifecycle and native data written by the real agent.
    [Fact]
    public void Durable_result_before_transcript_append_is_recovered()
    {
        string id;
        byte[]? beforeModel = null;
        using (var session = Create())
        {
            id = session.Info.Id;
            var client = new Fixture(Propose(), Done()) { BeforeResponse = r =>
            {
                if (r.Input.Count > 3) beforeModel = File.ReadAllBytes(PathFor(id));
            }};
            using var h = new Harness(session, client);
            h.Run();
            Assert.Equal(1, h.Handler.Effects);
        }
        File.WriteAllBytes(PathFor(id), Assert.IsType<byte[]>(beforeModel));
        Rewrite(id, s =>
        {
            var transcript = s["Transcript"]!.AsArray();
            transcript.RemoveAt(transcript.Count - 1);
            s["Pending"] = JsonSerializer.SerializeToNode(Propose().Calls);
            s["ModelTurns"] = 1;
        });
        using var reopened = Open(id);
        Assert.Empty(reopened.UncertainOperations);
        var client2 = new Fixture(Done());
        using var h2 = new Harness(reopened, client2);
        h2.Agent.Resume();
        h2.TickUntil(() => h2.Agent.State == ConversationExecutionState.Completed);
        Assert.Equal(0, h2.Handler.Effects);
        var result = client2.Requests.Single().Input.Last();
        Assert.Equal("read-1", result.GetProperty("call_id").GetString());
        Assert.Equal(42, J(result.GetProperty("output").GetString()!).GetProperty("result").GetInt32());
    }

    [Fact]
    public void Interrupted_stream_does_not_commit_provisional_text()
    {
        string id;
        var stream = new StreamingFixture();
        using (var session = Create())
        {
            id = session.Info.Id;
            using var h = new Harness(session, stream);
            h.Agent.SubmitObjective("Read");
            h.TickUntil(() => stream.Started);
            h.Agent.Cancel();
            h.TickUntil(() => h.Agent.State == ConversationExecutionState.Interrupted);
        }
        using var reopened = Open(id);
        Assert.Single(reopened.Transcript);
        Assert.Empty(reopened.CallEvents);
        Assert.Empty(reopened.UncertainOperations);
        using var h2 = new Harness(reopened, new Fixture(Done()));
        h2.Agent.Resume();
        h2.TickUntil(() => h2.Agent.State == ConversationExecutionState.Completed);
        Assert.Equal(2, h2.Agent.ModelTurns);
    }

    [Fact]
    public void Interrupted_model_attempt_counts_against_reopened_limits()
    {
        string id;
        var stream = new StreamingFixture();
        using (var session = Create(limits: new(MaxModelTurns: 1)))
        {
            id = session.Info.Id;
            using var h = new Harness(session, stream);
            h.Agent.SubmitObjective("Read");
            h.TickUntil(() => stream.Started);
            h.Agent.Cancel();
            h.TickUntil(() => h.Agent.State == ConversationExecutionState.Interrupted);
        }
        using var reopened = Open(id);
        var client = new Fixture();
        using var h2 = new Harness(reopened, client);
        h2.Agent.Resume();
        h2.TickUntil(() => h2.Agent.State == ConversationExecutionState.ResourceLimitReached);
        Assert.Equal("model_turns", h2.Agent.Reason);
        Assert.Empty(client.Requests);
        Assert.Equal(0, h2.Handler.Effects);
    }

    [Fact]
    public void Compaction_does_not_restore_prior_tool_authority()
    {
        string id;
        using (var session = Create(new(2200, 200)))
        {
            id = session.Info.Id;
            using var h = new Harness(session, new Fixture(Done(new string('x', 1500))));
            h.Run("First");
        }
        using var reopened = Open(id);
        var model = new Fixture(Propose(), Done("Denied"));
        using var h2 = new Harness(reopened, model, allow: false);
        h2.Run(new string('y', 350));
        Assert.Equal(ConversationExecutionState.Completed, h2.Agent.State);
        Assert.NotNull(reopened.Compaction);
        Assert.Contains(reopened.CallEvents, e => e.Stage == ConversationCallStage.Denied);
        Assert.Equal(0, h2.Handler.Effects);
        Assert.True(reopened.ContextStatus!.Fits);
    }

    [Fact]
    public void Context_budget_compacts_prior_objectives_without_changing_history()
    {
        using var session = Create(new(2200, 200));
        var client = new Fixture(Done(new string('x', 1500)), Done("Second"));
        using var h = new Harness(session, client);
        h.Run("First");
        // Run follows an owner-tick completion boundary.
        h.Run(new string('y', 350));
        Assert.Equal(ConversationExecutionState.Completed, h.Agent.State);
        Assert.NotNull(session.Compaction);
        Assert.Equal(2, session.Compaction!.Boundary);
        Assert.Equal(4, session.Transcript.Count);
        Assert.Equal(1500, session.Transcript[1].GetProperty("content")[0].GetProperty("text").GetString()!.Length);
        Assert.Contains(new string('y', 350), client.Requests[1].Input[0].GetProperty("content").GetString());
        Assert.Equal(200, client.Requests[1].MaxOutputTokens);
        Assert.True(h.Agent.ContextStatus!.Fits);
    }

    [Fact]
    public void Cannot_compact_current_objective_reports_resource_limit()
    {
        using var session = Create(new(300, 100));
        var client = new Fixture();
        using var h = new Harness(session, client);
        h.Run(new string('x', 1000));
        Assert.Equal(ConversationExecutionState.ResourceLimitReached, h.Agent.State);
        Assert.Equal("context_budget", h.Agent.Reason);
        Assert.Empty(client.Requests);
        Assert.Single(session.Transcript);
    }

    [Fact]
    public void Corrupt_version_and_interrupted_temp_file()
    {
        string id;
        using (var s = Create()) id = s.Info.Id;
        File.WriteAllText(PathFor(id) + ".abandoned.tmp", "{");
        using (var opened = Open(id)) Assert.Equal(id, opened.Info.Id);
        Rewrite(id, s => s["Info"]!["FormatVersion"] = 99);
        Assert.Throws<InvalidDataException>(() => Open(id));
        File.WriteAllText(PathFor(id), "{");
        Assert.Throws<InvalidDataException>(() => Open(id));
    }

    [Fact]
    public void Failed_actuation_is_recorded_before_next_model()
    {
        using var session = Create();
        var client = new Fixture(Propose(), Done()) { BeforeResponse = r =>
        {
            if (r.Input.Count > 3)
            {
                var result = Assert.Single(session.CallEvents.Where(e => e.Stage == ConversationCallStage.ResultAvailable));
                Assert.False(result.Result!.Value.GetProperty("ok").GetBoolean());
                Assert.Equal("function_call_output", session.Transcript.Last().GetProperty("type").GetString());
            }
        }};
        using var h = new Harness(session, client, fail: true);
        h.Run();
        Assert.Equal(1, h.Handler.Effects);
        Assert.Equal(ConversationExecutionState.Completed, h.Agent.State);
    }

    [Fact]
    public void Conflicting_revision_prevents_dispatch_and_overwrite()
    {
        using var session = Create();
        long changedRevision = 0;
        using var h = new Harness(session, new Fixture(Propose()), onAuthorize: () =>
        {
            changedRevision = session.Info.Revision + 1;
            Rewrite(session.Info.Id, s => s["Info"]!["Revision"] = changedRevision);
        });
        // Runtime may surface a persistence fault through the owner tick.
        try { h.Run(); } catch (InvalidOperationException) { }
        Assert.Equal(0, h.Handler.Effects);
        Assert.Equal("session_persistence_failed", h.Agent.Reason);
        Assert.Equal(changedRevision, ConversationSession.List(_dir).Single().Revision);
    }

    [Fact]
    public void Inconsistent_lifecycle_is_rejected_even_with_valid_checksum()
    {
        string id;
        using (var session = Create())
        {
            id = session.Info.Id;
            using var h = new Harness(session, new Fixture(Propose(), Done()));
            h.Run();
        }
        Rewrite(id, s => s["Events"]!.AsArray().RemoveAt(0));
        Assert.Throws<InvalidDataException>(() => Open(id));
    }

    [Fact]
    public void Duplicate_completed_identity_after_reopening_is_rejected()
    {
        string id;
        using (var session = Create())
        {
            id = session.Info.Id;
            using var h = new Harness(session, new Fixture(Propose(), Done()));
            h.Run();
        }
        using var reopened = Open(id);
        using var resumed = new Harness(reopened, new Fixture(Propose()));
        resumed.Run("Try duplicate");
        Assert.Equal(ConversationExecutionState.Failed, resumed.Agent.State);
        Assert.Equal(0, resumed.Handler.Effects);
    }

    [Fact]
    public void Compaction_preserves_complete_recent_tool_group_and_current_objective()
    {
        using var session = Create(new(2800, 200));
        var client = new Fixture(Done(new string('x', 1700)), Propose(), Done("Read"), Done("Third"));
        using var h = new Harness(session, client);
        h.Run("First");
        h.Run("Second");
        h.Run(new string('y', 450));
        Assert.Equal(ConversationExecutionState.Completed, h.Agent.State);
        Assert.NotNull(session.Compaction);
        Assert.Equal(1, h.Handler.Effects);
        Assert.Contains(client.Requests.Last().Input, i => i.TryGetProperty("type", out var t) &&
            t.GetString() == "function_call_output");
        Assert.Contains(client.Requests.Last().Input, i => i.TryGetProperty("type", out var t) &&
            t.GetString() == "function_call");
    }

    private void Rewrite(string id, Action<JsonNode> edit)
    {
        var envelope = JsonNode.Parse(File.ReadAllText(PathFor(id)))!;
        var snapshot = JsonNode.Parse(Convert.FromBase64String(envelope["Payload"]!.GetValue<string>()))!;
        edit(snapshot);
        var payload = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        envelope["Payload"] = Convert.ToBase64String(payload);
        envelope["Sha256"] = Convert.ToHexString(SHA256.HashData(payload));
        File.WriteAllText(PathFor(id), envelope.ToJsonString());
    }
}
