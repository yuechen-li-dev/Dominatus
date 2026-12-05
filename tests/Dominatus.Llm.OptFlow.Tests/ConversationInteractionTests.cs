using Dominatus.Core;
using System.Diagnostics;
using System.Text.Json;
using Ariadne.OptFlow;
using Ariadne.OptFlow.Commands;
using Ariadne.OptFlow.Presentation;
using Dominatus.Core.Blackboard;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.OptFlow;

namespace Dominatus.Llm.OptFlow.Tests;

public sealed class ConversationInteractionTests
{
    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();
    private static readonly JsonElement Schema = J("""{"type":"object","properties":{"n":{"type":"integer"}},"required":["n"],"additionalProperties":false}""");
    private sealed record Read(int N) : IActuationCommand;
    private sealed class ReadHandler(bool wait = false) : AsyncActuationHandler<Read>
    {
        public List<int> Invocations { get; } = [];
        public CancellationToken Token;
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<ActuatorHost.HandlerResult> HandleAsync(AsyncActuationContext context, Read command, CancellationToken ct)
        {
            Invocations.Add(command.N); Token = ct;
            if (wait) await Gate.Task.WaitAsync(ct);
            return ActuatorHost.HandlerResult.CompletedWithPayload(command.N);
        }
    }
    private sealed class Policy : IActuationPolicy
    {
        public ActuationPolicyDecision Evaluate(AiCtx ctx, IActuationCommand command) =>
            command is Read { N: 3 } ? ActuationPolicyDecision.Deny("fixture") : ActuationPolicyDecision.Allow();
    }
    private static LlmConversationTurn Turn(string text, params (string Id, int N)[] calls) => new("fixture",
        calls.Length == 0
            ? [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } })]
            : calls.Select(c => JsonSerializer.SerializeToElement(new { type = "function_call", call_id = c.Id,
                name = "read", arguments = JsonSerializer.Serialize(new { n = c.N }) })).ToArray(),
        text, calls.Select(c => new LlmFunctionCall(c.Id, "read", JsonSerializer.Serialize(new { n = c.N }))).ToArray(), 2, 3);
    private sealed class Fixture(params LlmConversationTurn[] turns) : ILlmStreamingConversationClient
    {
        private readonly Queue<LlmConversationTurn> _turns = new(turns);
        public bool CanStream { get; init; } = true;
        public readonly List<LlmConversationRequest> Requests = [];
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WaitFirst { get; init; }
        public bool Fail { get; init; }
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
        { Requests.Add(request); return Task.FromResult(_turns.Dequeue()); }
        public async Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request, Action<LlmStreamDelta> onText, CancellationToken ct)
        {
            Requests.Add(request); onText(new("pending text"));
            if (WaitFirst && Requests.Count == 1) await Gate.Task.WaitAsync(ct);
            if (Fail) throw new LlmConversationStreamException("fixture");
            return _turns.Dequeue();
        }
    }
    private sealed class WorldHarness : IAsyncDisposable
    {
        public ActuatorHost Host { get; } = new();
        public AiWorld World { get; }
        public HumanInteraction Human { get; } = new();
        public ConversationAgent Conversation { get; }
        public ConversationInteraction Interaction { get; }
        public ReadHandler Handler { get; }
        public int Ticks { get; private set; }
        public List<InteractionPresentationEvent> Events { get; } = [];
        public bool Allow = true;
        public WorldHarness(Fixture client, bool confirmation = false, bool wait = false, ConversationSession? session = null)
        {
            Handler = new(wait);
            Host.Register<Read>(Handler);
            Host.AddPolicy(new Policy());
            Human.RegisterDialogueHandlers(Host);
            var tool = ConversationTool.Create<Read, int>("read", "Simulated read", Schema, a =>
                new(a.GetProperty("n").GetInt32()), _ => Allow, n => JsonSerializer.SerializeToElement(n));
            Conversation = session is null ? new(client, "openai", "fixture", "", [tool]) : new(client, session, [tool]);
            World = new(Host);
            var agent = Conversation.CreateAgent(Host); World.Add(agent);
            Interaction = new(Conversation, agent, Human, capacity: 3,
                confirmation: confirmation ? cmd => cmd is Read r ? $"Simulated read {r.N}" : throw new InvalidOperationException() : null);
            World.Add(Agent(Heartbeat));
        }
        public static AiAgent Agent(Func<AiCtx, IEnumerator<AiStep>> run)
        {
            var graph = new HfsmGraph { Root = StateId.Of("root") }; graph.Add(graph.Root, ctx => run(ctx));
            return new(new HfsmInstance(graph));
        }
        private IEnumerator<AiStep> Heartbeat(AiCtx _) { while (true) { Ticks++; yield return Ai.Until(_ => true); } }
        public void Tick() { Interaction.Pump(); World.Tick(.01f); Events.AddRange(Interaction.Poll()); Thread.Sleep(1); }
        public void Until(Func<bool> predicate)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate()) { if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException($"{Conversation.State} {Conversation.Reason}"); Tick(); }
        }
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    [Fact]
    public async Task Conventional_dialogue_line_question_choice_and_foreign_replies()
    {
        await using var h = new WorldHarness(new Fixture());
        var answer = new BbKey<string>("answer"); var choice = new BbKey<string>("choice");
        bool done = false;
        IEnumerator<AiStep> Dialogue(AiCtx ctx)
        {
            yield return Diag.Line(new DiagOperationId("line"), "Hello");
            yield return Diag.Ask(new DiagOperationId("ask"), "Name?", answer);
            yield return Diag.Choose(new DiagOperationId("choose"), "Select", [Diag.Option("yes", "Yes")], choice);
            done = true; yield return Ai.Steady();
        }
        var agent = WorldHarness.Agent(Dialogue); h.World.Add(agent);
        h.Until(() => h.Human.Pending.Count == 1);
        var line = h.Human.Pending.Single();
        Assert.Equal(HumanRequestKind.Advance, line.Kind);
        Assert.Equal("line", line.Operation!.Value.Value);
        Assert.Equal(agent.Id, line.Agent);
        var before = h.Ticks; for (int i = 0; i < 8; i++) h.Tick();
        Assert.True(h.Ticks > before); Assert.False(done);
        Assert.False(new HumanInteraction().Respond(line.Id, ""));
        Assert.False(h.Human.Respond(Guid.NewGuid(), ""));
        Assert.False(h.Human.Respond(line.Id, "wrong"));
        Assert.True(await Task.Run(() => h.Human.Respond(line.Id, "")));
        Assert.False(h.Human.Respond(line.Id, ""));
        h.Until(() => h.Human.Pending.Any(r => r.Kind == HumanRequestKind.Text));
        var ask = h.Human.Pending.Single();
        Assert.False(h.Human.Respond(line.Id, "foreign"));
        Assert.True(h.Human.Respond(ask.Id, "Ada"));
        h.Until(() => h.Human.Pending.Any(r => r.Kind == HumanRequestKind.Choice));
        var select = h.Human.Pending.Single();
        Assert.False(h.Human.Respond(select.Id, "unknown"));
        Assert.True(h.Human.Respond(select.Id, "yes"));
        h.Until(() => done);
        Assert.Equal("Ada", agent.Bb.GetOrDefault(answer, ""));
        Assert.Equal("yes", agent.Bb.GetOrDefault(choice, ""));
        Assert.Equal(3, h.Human.DrainChanges().Count(e => e.State == HumanRequestState.Completed));
    }

    [Fact]
    public async Task Removed_conventional_agent_cancels_request_and_frontend_remains_usable()
    {
        await using var h = new WorldHarness(new Fixture());
        IEnumerator<AiStep> Dialogue(AiCtx ctx)
        { yield return Diag.Ask(new DiagOperationId("ask"), "Pending", new BbKey<string>("answer")); yield return Ai.Steady(); }
        var agent = WorldHarness.Agent(Dialogue); h.World.Add(agent);
        h.Until(() => h.Human.Pending.Count > 0);
        var id = h.Human.Pending.Single().Id;
        int before = h.Ticks;
        h.World.Remove(agent);
        h.Until(() => h.Human.Pending.Count == 0);
        Assert.False(h.Human.Respond(id, "late"));
        Assert.Contains(h.Human.DrainChanges(), e => e.Request.Id == id && e.State == HumanRequestState.Cancelled);
        Assert.True(h.Ticks > before);
        h.World.Add(WorldHarness.Agent(Dialogue));
        h.Until(() => h.Human.Pending.Count > 0);
        Assert.NotEqual(id, h.Human.Pending.Single().Id);
        Assert.True(h.Human.Respond(h.Human.Pending.Single().Id, "new"));
    }

    [Fact]
    public async Task Explicit_dialogue_cancel_completes_failed_through_runtime_and_shared_policy()
    {
        await using var h = new WorldHarness(new Fixture());
        bool cancelled = false, denied = false;
        IEnumerator<AiStep> Dialogue(AiCtx ctx)
        {
            var blocked = ctx.Act.Dispatch(ctx, new Read(3));
            denied = !blocked.Accepted;
            var cursor = ctx.Events.TailCursor<ActuationCompleted<string>>();
            var dispatched = ctx.Act.Dispatch(ctx, new DiagAskCommand("Pending"));
            yield return Ai.Until(c =>
            {
                if (!c.Events.TryConsume<ActuationCompleted<string>>(ref cursor, e => e.Id == dispatched.Id, out var completed))
                    return false;
                cancelled = !completed.Ok && completed.Error == "interaction_cancelled";
                return true;
            });
            yield return Ai.Steady();
        }
        h.World.Add(WorldHarness.Agent(Dialogue));
        h.Until(() => h.Human.Pending.Count > 0);
        var id = h.Human.Pending.Single().Id;
        int before = h.Ticks;
        Assert.True(h.Human.Cancel(id));
        h.Until(() => cancelled);
        Assert.True(denied);
        Assert.Empty(h.Handler.Invocations);
        Assert.True(h.Ticks > before);
        Assert.False(h.Human.Respond(id, "late"));
        Assert.Contains(h.Human.DrainChanges(), e => e.Request.Id == id && e.State == HumanRequestState.Cancelled);
    }

    [Fact]
    public async Task Cancel_before_admission_suspends_queued_input_until_explicit_resume()
    {
        var client = new Fixture(Turn("done"));
        await using var h = new WorldHarness(client);
        h.Interaction.Inputs.Submit("Queued");
        h.Interaction.Cancel();
        for (int i = 0; i < 5; i++) h.Tick();
        Assert.Empty(client.Requests);
        Assert.True(h.Interaction.InputSuspended);
        Assert.Single(h.Interaction.Inputs.Pending);
        h.Interaction.ResumeInputs();
        h.Until(() => h.Conversation.State == ConversationExecutionState.Completed);
        Assert.Single(client.Requests);
    }

    [Fact]
    public async Task Nonstreaming_presentation_still_commits()
    {
        var client = new Fixture(Turn("committed")) { CanStream = false };
        await using var h = new WorldHarness(client);
        h.Interaction.Inputs.Submit("Read");
        h.Until(() => h.Conversation.State == ConversationExecutionState.Completed);
        Assert.Contains(h.Events.OfType<AssistantPresentation>(), e => e.Phase == AssistantPresentationPhase.Committed && e.Text == "committed");
        Assert.DoesNotContain(h.Events.OfType<AssistantPresentation>(), e => e.Phase == AssistantPresentationPhase.Provisional);
    }

    [Fact]
    public async Task Approval_cancellation_preserves_previous_durable_result()
    {
        var directory = Path.Combine(Path.GetTempPath(), "m5-approval-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var s = ConversationSession.Create(directory, "workspace", "openai", "fixture", "");
            await using var h = new WorldHarness(new Fixture(Turn("calls", ("first", 1), ("second", 2))), confirmation: true, session: s);
            h.Interaction.Inputs.Submit("Read");
            h.Until(() => h.Human.Pending.Any(r => r.Correlation == "first"));
            Assert.True(h.Human.Respond(h.Human.Pending.Single().Id, "approve"));
            h.Until(() => h.Human.Pending.Any(r => r.Correlation == "second"));
            var second = h.Human.Pending.Single().Id;
            h.Interaction.Cancel();
            h.Until(() => h.Conversation.State == ConversationExecutionState.Interrupted);
            Assert.False(h.Human.Respond(second, "approve"));
            Assert.Equal(new[] { 1 }, h.Handler.Invocations);
            Assert.Contains(s.CallEvents, e => e.CallId == "first" && e.Stage == ConversationCallStage.ResultAvailable);
            Assert.DoesNotContain(s.CallEvents, e => e.CallId == "second" && e.Stage == ConversationCallStage.DispatchIntent);
            Assert.Empty(s.UncertainOperations);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Approval_exact_request_denial_and_core_policy()
    {
        var client = new Fixture(Turn("requests", ("one", 1), ("two", 2), ("three", 3)), Turn("done"));
        await using var h = new WorldHarness(client, confirmation: true);
        h.Interaction.Inputs.Submit("Request simulated reads");
        h.Until(() => h.Human.Pending.Count == 1);
        var first = h.Human.Pending.Single();
        Assert.Equal(HumanRequestKind.Approval, first.Kind); Assert.Equal("one", first.Correlation);
        Assert.Empty(h.Handler.Invocations);
        Assert.True(h.Human.Respond(first.Id, "deny"));
        h.Until(() => h.Human.Pending.Any(r => r.Correlation == "two"));
        var second = h.Human.Pending.Single();
        Assert.False(h.Human.Respond(first.Id, "approve"));
        Assert.True(h.Human.Respond(second.Id, "approve")); Assert.False(h.Human.Respond(second.Id, "approve"));
        h.Until(() => h.Human.Pending.Any(r => r.Correlation == "three"));
        Assert.True(h.Human.Respond(h.Human.Pending.Single().Id, "approve"));
        h.Until(() => h.Conversation.State == ConversationExecutionState.Completed);
        Assert.Equal(new[] { 2 }, h.Handler.Invocations);
        Assert.Contains(h.Events.OfType<ToolPresentation>(), e => e.Id == "one" && e.Stage == "Denied");
        Assert.Contains(h.Events.OfType<ToolPresentation>(), e => e.Id == "two" && e.Stage == "ResultAvailable");
        Assert.Contains(h.Events.OfType<ToolPresentation>(), e => e.Id == "three" && e.Data?.Contains("actuation_denied") == true);
    }

    [Fact]
    public async Task Host_policy_rechecked_after_confirmation_and_model_cannot_grant_authority()
    {
        await using var h = new WorldHarness(new Fixture(Turn("approve all", ("one", 1), ("two", 2)), Turn("done")), true);
        h.Interaction.Inputs.Submit("Read");
        h.Until(() => h.Human.Pending.Count > 0);
        h.Allow = false;
        Assert.True(h.Human.Respond(h.Human.Pending.Single().Id, "approve"));
        h.Until(() => h.Conversation.State == ConversationExecutionState.Completed);
        Assert.Empty(h.Handler.Invocations);
        Assert.Empty(h.Human.Pending);
    }

    [Fact]
    public async Task Streaming_queue_steering_and_followups()
    {
        var client = new Fixture(Turn("first", ("call", 1)), Turn("steered"), Turn("followup"), Turn("last")) { WaitFirst = true };
        await using var h = new WorldHarness(client);
        var initial = h.Interaction.Inputs.Submit("Initial");
        h.Until(() => h.Events.OfType<AssistantPresentation>().Any(e => e.Phase == AssistantPresentationPhase.Provisional));
        Assert.Single(h.Conversation.Transcript); Assert.Empty(h.Handler.Invocations);
        var follow = h.Interaction.Inputs.Submit("Follow-up");
        var steer = h.Interaction.Inputs.Submit("Revise", steering: true);
        var removed = h.Interaction.Inputs.Submit("Remove");
        Assert.Null(h.Interaction.Inputs.Submit("Too many"));
        Assert.True(h.Interaction.Inputs.Remove(removed!.Value));
        var last = h.Interaction.Inputs.Submit("Last");
        client.Gate.SetResult();
        h.Until(() => client.Requests.Count == 4 && h.Conversation.State == ConversationExecutionState.Completed);
        Assert.Equal(new[] { 1 }, h.Handler.Invocations);
        Assert.Equal("function_call_output", client.Requests[1].Input[^2].GetProperty("type").GetString());
        Assert.Equal("Revise", client.Requests[1].Input[^1].GetProperty("content").GetString());
        Assert.Equal("Follow-up", client.Requests[2].Input[^1].GetProperty("content").GetString());
        Assert.Equal("Last", client.Requests[3].Input[^1].GetProperty("content").GetString());
        Assert.Equal(new[] { initial!.Value, steer!.Value, follow!.Value, last!.Value }, h.Events.OfType<InputApplied>().Select(e => e.Id));
        Assert.Contains(h.Events.OfType<AssistantPresentation>(), e => e.Phase == AssistantPresentationPhase.Committed && e.InputTokens == 2);
    }

    [Fact]
    public async Task Steering_during_pending_actuator_waits_for_complete_result_group()
    {
        var client = new Fixture(Turn("calls", ("a", 1), ("b", 2)), Turn("done"));
        await using var h = new WorldHarness(client, wait: true);
        h.Interaction.Inputs.Submit("Read");
        h.Until(() => h.Handler.Invocations.Count == 1);
        var steering = h.Interaction.Inputs.Submit("Revise while waiting", steering: true);
        for (int i = 0; i < 5; i++) h.Tick();
        Assert.Contains(h.Interaction.Inputs.Pending, i => i.Id == steering);
        Assert.DoesNotContain(h.Events.OfType<InputApplied>(), e => e.Id == steering);
        h.Handler.Gate.SetResult();
        h.Until(() => h.Conversation.State == ConversationExecutionState.Completed);
        Assert.Equal(new[] { 1, 2 }, h.Handler.Invocations);
        Assert.Equal(new[] { "a", "b" }, client.Requests[1].Input.SkipLast(1)
            .Where(i => i.TryGetProperty("type", out var type) && type.GetString() == "function_call_output")
            .Select(i => i.GetProperty("call_id").GetString()));
        Assert.Equal("Revise while waiting", client.Requests[1].Input[^1].GetProperty("content").GetString());
        Assert.Equal(2, h.Conversation.ModelTurns);
    }

    [Fact]
    public async Task Steering_after_no_tool_response_does_not_reset_objective_counters()
    {
        var client = new Fixture(Turn("first"), Turn("second")) { WaitFirst = true };
        await using var h = new WorldHarness(client);
        h.Interaction.Inputs.Submit("Initial");
        h.Until(() => h.Events.OfType<AssistantPresentation>().Any(e => e.Phase == AssistantPresentationPhase.Provisional));
        var id = h.Interaction.Inputs.Submit("Revise", steering: true);
        client.Gate.SetResult();
        h.Until(() => client.Requests.Count == 2 && h.Conversation.State == ConversationExecutionState.Completed);
        Assert.Equal(2, h.Conversation.ModelTurns);
        Assert.Equal(10, h.Conversation.Tokens);
        Assert.Contains(h.Events.OfType<InputApplied>(), e => e.Id == id && e.Steering);
    }

    [Fact]
    public async Task Context_compaction_progress_is_observable_without_transcript_copy()
    {
        var directory = Path.Combine(Path.GetTempPath(), "m5-context-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var s = ConversationSession.Create(directory, "workspace", "openai", "fixture", "", budget: new(2200, 200));
            var client = new Fixture(Turn(new string('x', 1500)), Turn("second"));
            await using var h = new WorldHarness(client, session: s);
            h.Interaction.Inputs.Submit("First");
            h.Until(() => h.Conversation.State == ConversationExecutionState.Completed);
            h.Interaction.Inputs.Submit(new string('y', 350));
            h.Until(() => client.Requests.Count == 2 && h.Conversation.State == ConversationExecutionState.Completed);
            Assert.Equal(4, s.Transcript.Count);
            Assert.Contains(h.Events.OfType<InteractionProgress>(), e => e.CompactedItems == 2 && e.ContextFits == true);
            Assert.Equal(2, h.Interaction.Status.Context!.CompactedItems);
            Assert.Equal(4, h.Interaction.Status.InputTokens);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_or_failure_presentation_does_not_commit_provisional_text(bool fail)
    {
        var client = new Fixture(Turn("never", ("call", 1))) { WaitFirst = true, Fail = fail };
        await using var h = new WorldHarness(client);
        h.Interaction.Inputs.Submit("Initial");
        h.Until(() => h.Events.OfType<AssistantPresentation>().Any(e => e.Phase == AssistantPresentationPhase.Provisional));
        int before = h.Ticks;
        if (fail) client.Gate.SetResult(); else h.Interaction.Cancel();
        h.Until(() => h.Conversation.State == (fail ? ConversationExecutionState.Failed : ConversationExecutionState.Interrupted));
        Assert.Contains(h.Events.OfType<AssistantPresentation>(), e => e.Phase == (fail ? AssistantPresentationPhase.Failed : AssistantPresentationPhase.Cancelled));
        Assert.Single(h.Conversation.Transcript); Assert.Empty(h.Handler.Invocations); Assert.True(h.Ticks > before);
        // The same frontend remains usable for independent human requests.
        using var token = new CancellationTokenSource();
        var confirmation = h.Human.ConfirmAsync("host", "Read simulated value", token.Token);
        var id = h.Human.Pending.Single().Id;
        Assert.True(h.Human.Cancel(id)); Assert.False(await confirmation);
        Assert.Contains(h.Human.DrainChanges(), e => e.Request.Id == id && e.State == HumanRequestState.Cancelled);
    }

    [Fact]
    public async Task Durable_cancelled_operation_recovery_is_projection_only()
    {
        var directory = Path.Combine(Path.GetTempPath(), "m5-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string id;
            using (var s = ConversationSession.Create(directory, "workspace", "openai", "fixture", "", budget: new(3000, 200)))
            {
                id = s.Info.Id;
                await using var h = new WorldHarness(new Fixture(Turn("call", ("uncertain", 1))), wait: true, session: s);
                h.Interaction.Inputs.Submit("Read");
                h.Until(() => h.Handler.Invocations.Count == 1);
                h.Interaction.Cancel();
                h.Until(() => h.Conversation.State == ConversationExecutionState.Interrupted);
                Assert.True(h.Handler.Token.IsCancellationRequested);
                Assert.Contains(s.CallEvents, e => e.Stage == ConversationCallStage.OutcomeUncertain);
                Assert.NotNull(h.Interaction.Status.Context);
            }
            using var reopened = ConversationSession.Open(directory, id, "workspace", "openai", "fixture");
            var revision = reopened.Info.Revision;
            var projection = ConversationInteraction.Recovery(reopened);
            Assert.Equal(id, projection.SessionId);
            Assert.Equal(new[] { "uncertain" }, projection.UncertainCallIds);
            Assert.Single(reopened.UncertainOperations);
            Assert.Equal(revision, reopened.Info.Revision);
        }
        finally { Directory.Delete(directory, true); }
    }
}
