using System.Diagnostics;
using System.Text.Json;
using Ariadne.OptFlow;
using Ariadne.OptFlow.Presentation;
using Dominatus.Core;
using Dominatus.Core.Blackboard;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.Llm.OptFlow;
using Dominatus.OptFlow;

internal static class InteractionDemo
{
    public static async Task RunAsync()
    {
        var human = new HumanInteraction();
        await using (var host = new ActuatorHost())
        {
            human.RegisterDialogueHandlers(host);
            var handler = new ReadHandler();
            host.Register<Read>(handler);
            host.AddPolicy(new FixturePolicy());
            var world = new AiWorld(host);
            int heartbeat = 0;
            bool answered = false;
            var name = new BbKey<string>("name");
            IEnumerator<AiStep> Dialogue(AiCtx ctx)
            {
                yield return Diag.Ask(new DiagOperationId("name"), "Your name?", name);
                answered = ctx.Bb.GetOrDefault(name, "") == "Ada";
                yield return Ai.Steady();
            }
            IEnumerator<AiStep> Heartbeat(AiCtx ctx)
            { while (true) { heartbeat++; yield return Ai.Until(_ => true); } }
            world.Add(Agent(Dialogue)); world.Add(Agent(Heartbeat));
            var fixture = new Fixture(Call(("denied", 1), ("approved", 2), ("policy", 3)),
                Done("Steered"), Done("Follow-up"), Done("never committed")) { GateFirst = true, GateLast = true };
            var conversation = new ConversationAgent(fixture, "openai", "fixture", "Only simulated reads.", [Tool()]);
            var agent = conversation.CreateAgent(host); world.Add(agent);
            var interaction = new ConversationInteraction(conversation, agent, human, confirmation: command =>
                command is Read read ? $"Confirm simulated read of {read.Value}" : throw new InvalidOperationException());
            var presentation = new List<InteractionPresentationEvent>();
            void Tick()
            {
                interaction.Pump(); world.Tick(.01f); presentation.AddRange(interaction.Poll());
                human.DrainChanges(); Thread.Sleep(1);
            }
            void Until(Func<bool> ready) => Wait(ready, Tick);
            Until(() => human.Pending.Any(r => r.Kind == HumanRequestKind.Text));
            var question = human.Pending.Single();
            int previous = heartbeat;
            for (int i = 0; i < 5; i++) Tick();
            Require(heartbeat > previous && !answered, "unrelated progress");
            Require(human.Respond(question.Id, "Ada"), "response");
            Until(() => answered);
            Console.WriteLine("A: conventional dialogue resumed; unrelated agent kept ticking.");
            interaction.Inputs.Submit("Read simulated values");
            Until(() => presentation.OfType<AssistantPresentation>().Any(e => e.Phase == AssistantPresentationPhase.Provisional));
            Require(conversation.Transcript.Count == 1 && handler.Invocations.Count == 0, "partial state");
            Console.WriteLine("B: provisional assistant text observed before authoritative commit.");
            var steering = interaction.Inputs.Submit("Revise after current results", steering: true);
            interaction.Inputs.Submit("Follow up");
            Require(interaction.Inputs.Pending.Any(i => i.Id == steering), "pending steer");
            fixture.First.SetResult();
            Until(() => human.Pending.Any(r => r.Correlation == "denied"));
            var denied = human.Pending.Single();
            Require(human.Respond(denied.Id, "deny"), "denial");
            Until(() => human.Pending.Any(r => r.Correlation == "approved"));
            Require(!human.Respond(denied.Id, "approve"), "stale reply");
            Require(human.Respond(human.Pending.Single().Id, "approve"), "approval");
            Until(() => human.Pending.Any(r => r.Correlation == "policy"));
            Require(human.Respond(human.Pending.Single().Id, "approve"), "policy test");
            Until(() => fixture.Requests.Count == 3 && conversation.State == ConversationExecutionState.Completed);
            Require(handler.Invocations.SequenceEqual(new[] { 2 }), "authority");
            Require(presentation.OfType<AssistantPresentation>().Any(e => e.Phase == AssistantPresentationPhase.Committed), "committed presentation");
            Console.WriteLine("C: denied and core-policy-denied operations did not execute; approved read executed once.");
            Require(fixture.Requests[1].Input[^2].GetProperty("type").GetString() == "function_call_output"
                && fixture.Requests[1].Input[^1].GetProperty("content").GetString() == "Revise after current results"
                && presentation.OfType<InputApplied>().Any(e => e.Id == steering), "steering boundary");
            Console.WriteLine("D: steering applied after complete tool group; follow-up completed.");
            interaction.Inputs.Submit("Cancel this response");
            Until(() => fixture.Requests.Count == 4 && presentation.OfType<AssistantPresentation>().Count(e => e.Phase == AssistantPresentationPhase.Provisional) >= 4);
            previous = heartbeat;
            interaction.Cancel();
            Until(() => conversation.State == ConversationExecutionState.Interrupted);
            Require(heartbeat > previous && handler.Invocations.Count == 1 && conversation.Transcript[^1].GetProperty("role").GetString() == "user"
                && presentation.OfType<AssistantPresentation>().Any(e => e.Phase == AssistantPresentationPhase.Cancelled), "cancel");
            Console.WriteLine("E: interrupted provisional stream; no new actuation; unrelated agent still ticking.");
        }
        var directory = Path.Combine(Path.GetTempPath(), "m5-demo-" + Guid.NewGuid().ToString("N"));
        try
        {
            string id;
            using (var session = ConversationSession.Create(directory, "fixture-workspace", "openai", "fixture", ""))
            {
                id = session.Info.Id;
                await using var host = new ActuatorHost();
                var handler = new ReadHandler(wait: true); host.Register<Read>(handler);
                var world = new AiWorld(host);
                var agent = new ConversationAgent(new Fixture(Call(("uncertain", 2))), session, [Tool()]);
                var runtime = agent.CreateAgent(host); world.Add(runtime);
                var interaction = new ConversationInteraction(agent, runtime, human);
                interaction.Inputs.Submit("Read simulated value");
                void Tick() { interaction.Pump(); world.Tick(.01f); interaction.Poll(); Thread.Sleep(1); }
                Wait(() => handler.Invocations.Count == 1, Tick);
                interaction.Cancel(); Wait(() => agent.State == ConversationExecutionState.Interrupted, Tick);
            }
            using var reopened = ConversationSession.Open(directory, id, "fixture-workspace", "openai", "fixture");
            long revision = reopened.Info.Revision;
            var status = ConversationInteraction.Recovery(reopened);
            Require(status.UncertainCallIds.SequenceEqual(new[] { "uncertain" }) && reopened.Info.Revision == revision, "recovery");
            Console.WriteLine("F: reopened uncertain operation visible; no reconciliation or redispatch from presentation.");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static AiAgent Agent(AiNode run)
    { var graph = new HfsmGraph { Root = StateId.Of("root") }; graph.Add(graph.Root, run); return new(new HfsmInstance(graph)); }
    private static void Wait(Func<bool> ready, Action tick)
    { var timer = Stopwatch.StartNew(); while (!ready()) { if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException(); tick(); } }
    private static void Require(bool value, string label) { if (!value) throw new InvalidOperationException(label); }
    private sealed record Read(int Value) : IActuationCommand;
    private sealed class ReadHandler(bool wait = false) : AsyncActuationHandler<Read>
    {
        public List<int> Invocations { get; } = [];
        public override async ValueTask<ActuatorHost.HandlerResult> HandleAsync(AsyncActuationContext ctx, Read command, CancellationToken ct)
        { Invocations.Add(command.Value); if (wait) await Task.Delay(Timeout.Infinite, ct); return ActuatorHost.HandlerResult.CompletedWithPayload(command.Value); }
    }
    private sealed class FixturePolicy : IActuationPolicy
    { public ActuationPolicyDecision Evaluate(AiCtx ctx, IActuationCommand command) => command is Read { Value: 3 } ? ActuationPolicyDecision.Deny() : ActuationPolicyDecision.Allow(); }
    private static ConversationTool Tool()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"value":{"type":"integer"}},"required":["value"],"additionalProperties":false}""");
        return ConversationTool.Create<Read, int>("read", "Read simulated value", schema.RootElement,
            args => new(args.GetProperty("value").GetInt32()), cmd => cmd.Value is >= 1 and <= 3, value => JsonSerializer.SerializeToElement(value));
    }
    private static LlmConversationTurn Call(params (string Id, int Value)[] calls) => new("tool",
        calls.Select(c => JsonSerializer.SerializeToElement(new { type = "function_call", call_id = c.Id, name = "read",
            arguments = JsonSerializer.Serialize(new { value = c.Value }) })).ToArray(), "",
        calls.Select(c => new LlmFunctionCall(c.Id, "read", JsonSerializer.Serialize(new { value = c.Value }))).ToArray(), 1, 1);
    private static LlmConversationTurn Done(string text) => new("done",
        [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } })],
        text, [], 1, 1);
    private sealed class Fixture(params LlmConversationTurn[] turns) : ILlmStreamingConversationClient
    {
        private readonly Queue<LlmConversationTurn> _turns = new(turns);
        public List<LlmConversationRequest> Requests { get; } = [];
        public TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool GateFirst { get; init; }
        public bool GateLast { get; init; }
        public bool CanStream => true;
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct) => throw new NotSupportedException();
        public async Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request, Action<LlmStreamDelta> text, CancellationToken ct)
        {
            Requests.Add(request); text(new("Provisional"));
            if (GateFirst && Requests.Count == 1) await First.Task.WaitAsync(ct);
            if (GateLast && Requests.Count == 4) await Task.Delay(Timeout.Infinite, ct);
            return _turns.Dequeue();
        }
    }
}
