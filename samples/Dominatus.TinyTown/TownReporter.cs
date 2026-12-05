using System.Text.Json;
using Ariadne.OptFlow;
using Ariadne.OptFlow.Presentation;
using Dominatus.Core;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.Llm.OptFlow;
using Dominatus.OptFlow;

namespace Dominatus.TinyTown;

public sealed record TownReportEvidence(string Observation, string Notice, string Assistant,
    int TownActionsWhileModelPending, int TownActionsWhileHumanPending, int Published, int Rejected,
    int Approved, int CoreDenied, int ModelCalls, bool Correlated, bool Completed);

/// <summary>Sample-only town crier: reads a conventional observation, suggests a public
/// notice, and sends it to a conventional clerk through typed actuation and mailbox.</summary>
internal sealed class TownReporter
{
    private sealed record Observation(string Id, TownieSnapshot State);
    private sealed record Notice(string ObservationId, string Text);
    private sealed record PublishNotice(string ObservationId, string Topic) : IActuationCommand;
    private readonly HumanInteraction _human = new();
    private readonly ConversationInteraction _interaction;
    private readonly ConversationAgent _conversation;
    private readonly Fixture _fixture;
    private readonly AiWorld _world;
    private readonly AiAgent _clerk;
    private Observation? _observed;
    private Notice? _received;
    private bool _sent, _submitted;
    private int _modelWait, _humanWait, _approved, _rejected, _published, _coreDenied, _modelActions, _humanActions;

    public TownReporter(AiWorld world, ActuatorHost host, bool confirm)
    {
        _world = world;
        IEnumerator<AiStep> Clerk(AiCtx ctx)
        {
            EventCursor cursor = default;
            yield return Ai.Until(c => c.Events.TryConsume<Observation>(ref cursor, null, out _observed));
            EventCursor notices = default;
            yield return Ai.Until(c => c.Events.TryConsume<Notice>(ref notices, n => n.ObservationId == _observed!.Id, out _received));
            yield return Ai.Steady("town notice received");
        }
        var graph = new HfsmGraph { Root = StateId.Of("clerk") };
        graph.Add(graph.Root, Clerk);
        _clerk = new(new HfsmInstance(graph)); world.Add(_clerk);
        host.Register<PublishNotice>(new Handler(this));
        host.AddPolicy(new NoticePolicy(this));
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"observation_id":{"type":"string"},"topic":{"type":"string"}},"required":["observation_id","topic"],"additionalProperties":false}""");
        var tool = ConversationTool.Create<PublishNotice, string>("publish_notice", "Publish an activity notice for the observed townie",
            schema.RootElement, a => new(a.GetProperty("observation_id").GetString()!, a.GetProperty("topic").GetString()!),
            cmd => _observed is not null && cmd.ObservationId == _observed.Id, s => JsonSerializer.SerializeToElement(s));
        _fixture = new(confirm);
        _conversation = new(_fixture, "fixture", "town-reporter", "Report the observed activity only; no changes to town state.", [tool]);
        var agent = _conversation.CreateAgent(host); world.Add(agent);
        _interaction = new(_conversation, agent, _human, confirmation: confirm ? _ => "Publish bounded town activity notice?" : null);
    }

    public void AfterTick(TownieSnapshot snapshot, int actions)
    {
        if (!_sent)
        {
            _sent = true;
            _world.Mail.Send(_clerk.Id, new Observation("town-observation-1", snapshot));
        }
        if (_observed is not null && !_submitted)
        {
            _submitted = true;
            _interaction.Inputs.Submit(JsonSerializer.Serialize(_observed));
        }
        if (_fixture.Waiting && !_fixture.Gate.Task.IsCompleted)
        {
            _modelActions += actions;
            if (++_modelWait == 3) _fixture.Gate.SetResult();
        }
        if (_human.Pending.FirstOrDefault() is { } request)
        {
            _humanActions += actions;
            if (++_humanWait == 3)
            {
                _humanWait = 0;
                bool approve = request.Correlation != "decline";
                if (!_human.Respond(request.Id, approve ? "approve" : "deny")) throw new InvalidOperationException("Stale fixture approval.");
                if (approve) _approved++; else _rejected++;
            }
        }
        _human.DrainChanges();
        _interaction.Pump();
        _interaction.Poll();
        Thread.Sleep(1); // allow deterministic async fixture continuation, not a second scheduler
    }

    public TownReportEvidence Evidence() => new(
        _observed is null ? "" : Summary(_observed), _received?.Text ?? "", _conversation.Text,
        _modelActions, _humanActions, _published, _rejected, _approved, _coreDenied, _fixture.Calls,
        _fixture.Correlated && _received?.ObservationId == _observed?.Id,
        _conversation.State == ConversationExecutionState.Completed);

    private static string Summary(Observation observation) =>
        $"{observation.State.Name} at {observation.State.Location}: {observation.State.CurrentAction}";

    private sealed class Handler(TownReporter owner) : IActuationHandler<PublishNotice>
    {
        public ActuatorHost.HandlerResult Handle(ActuatorHost host, AiCtx ctx, ActuationId id, PublishNotice command)
        {
            string notice = Summary(owner._observed!);
            owner._published++;
            ctx.Mail.Send(owner._clerk.Id, new Notice(command.ObservationId, notice));
            return ActuatorHost.HandlerResult.CompletedWithPayload(notice);
        }
    }
    private sealed class NoticePolicy(TownReporter owner) : IActuationPolicy
    {
        public ActuationPolicyDecision Evaluate(AiCtx ctx, IActuationCommand command)
        {
            if (command is PublishNotice p && (p.Topic != "activity" || p.ObservationId != owner._observed?.Id))
            { owner._coreDenied++; return ActuationPolicyDecision.Deny("Only activity notices for the admitted observation."); }
            return ActuationPolicyDecision.Allow();
        }
    }

    private sealed class Fixture(bool confirm) : ILlmConversationClient
    {
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Waiting { get; private set; }
        public int Calls { get; private set; }
        public bool Correlated { get; private set; }
        public async Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
        {
            Calls++;
            var observation = JsonSerializer.Deserialize<Observation>(request.Input.First(i => i.TryGetProperty("role", out var r) && r.GetString() == "user").GetProperty("content").GetString()!)!;
            var results = request.Input.Where(i => i.TryGetProperty("type", out var t) && t.GetString() == "function_call_output").ToArray();
            if (results.Length == 0)
            {
                Waiting = true; await Gate.Task.WaitAsync(ct);
                LlmFunctionCall Call(string id, string topic) => new(id, "publish_notice", JsonSerializer.Serialize(new { observation_id = observation.Id, topic }));
                var calls = confirm ? new[] { Call("decline","activity"), Call("publish","activity"), Call("blocked","other") }
                    : new[] { Call("publish","activity"), Call("blocked","other") };
                return new("report", calls.Select(c => JsonSerializer.SerializeToElement(new { type = "function_call", call_id = c.CallId, name = c.Name, arguments = c.Arguments })).ToArray(),
                    "", calls, 1, 1);
            }
            var expected = confirm ? new[] { "decline", "publish", "blocked" } : new[] { "publish", "blocked" };
            Correlated = results.Select(r => r.GetProperty("call_id").GetString()).SequenceEqual(expected);
            foreach (var result in results)
            {
                using var value = JsonDocument.Parse(result.GetProperty("output").GetString()!);
                bool publish = result.GetProperty("call_id").GetString() == "publish";
                Correlated &= value.RootElement.GetProperty("ok").GetBoolean() == publish;
                if (publish) Correlated &= value.RootElement.GetProperty("result").GetString() == Summary(observation);
            }
            string text = "Observed activity: " + Summary(observation);
            return new("done", [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } })], text, [], 1, 1);
        }
    }
}
