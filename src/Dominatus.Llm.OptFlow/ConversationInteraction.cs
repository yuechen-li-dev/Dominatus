using Ariadne.OptFlow;
using Ariadne.OptFlow.Presentation;
using Dominatus.Core.Runtime;

namespace Dominatus.Llm.OptFlow;

/// <summary>Read-only renderer facts, not a session or policy handle.</summary>
public sealed record ConversationInteractionStatus(string? SessionId, string Provider, string Model,
    ConversationExecutionState State, string? Reason, long Tokens, long? InputTokens, long? OutputTokens,
    ConversationContextStatus? Context, IReadOnlyList<string> UncertainCallIds);

/// <summary>Optional bridge to Ariadne. Pump and Poll on the world owner thread; submit/remove
/// inputs, reply to human requests, and request cancellation from frontend threads.
/// One event reader per agent, consistent with AiEventBus cursor semantics.</summary>
public sealed class ConversationInteraction
{
    private readonly ConversationAgent _conversation;
    private readonly AiAgent _agent;
    private EventCursor _chunks, _responses, _calls, _proposals, _applied, _states;
    private InteractionProgress? _lastProgress;
    private int _cancel, _resumeInput;
    public bool InputSuspended { get; private set; }
    public HumanInputQueue Inputs { get; }
    public HumanInteraction Human { get; }

    public ConversationInteraction(ConversationAgent conversation, AiAgent agent, HumanInteraction human,
        int capacity = 16, Func<IActuationCommand, string?>? confirmation = null)
    {
        if (!ReferenceEquals(conversation.RuntimeAgent, agent)) throw new ArgumentException("Agent does not own this conversation.");
        _conversation = conversation;
        _agent = agent;
        Human = human;
        Inputs = new(capacity);
        if (conversation.TakeSteering is not null) throw new InvalidOperationException("Interaction already attached.");
        conversation.TakeSteering = () => Inputs.Take(steering: true);
        if (confirmation is not null)
            conversation.Confirm = async (call, command, ct) =>
            {
                // Only trusted host code selects which already authorized typed commands
                // require confirmation and provides their display description.
                try
                {
                    string? label = confirmation(command);
                    return label is null || await Human.ConfirmAsync(call.CallId, $"{call.Name}: {label}", ct, _agent.Id).ConfigureAwait(false);
                }
                catch (Exception) { return false; }
            };
    }

    public void Cancel() => Interlocked.Exchange(ref _cancel, 1);

    /// <summary>Allow queued objectives to be submitted again when the conversation is ready.
    /// This does not resume an interrupted durable session or restore any authority.</summary>
    public void ResumeInputs() => Interlocked.Exchange(ref _resumeInput, 1);

    /// <summary>Call before world.Tick. No transcript is changed from a frontend thread.</summary>
    public void Pump()
    {
        if (Interlocked.Exchange(ref _cancel, 0) != 0)
        {
            InputSuspended = true;
            Interlocked.Exchange(ref _resumeInput, 0);
            _conversation.Cancel();
            return;
        }
        if (Interlocked.Exchange(ref _resumeInput, 0) != 0) InputSuspended = false;
        if (!InputSuspended && _conversation.CanSubmitObjective && Inputs.Take(steering: false) is { } next)
        {
            _conversation.SubmitObjective(next.Text);
            _agent.Events.Publish(new InputApplied(next.Id, false));
        }
    }

    public ConversationInteractionStatus Status => new(_conversation.SessionInfo?.Id, _conversation.Provider,
        _conversation.Model, _conversation.State, _conversation.Reason, _conversation.Tokens,
        _conversation.SessionInfo?.TotalReportedInputTokens, _conversation.SessionInfo?.TotalReportedOutputTokens,
        _conversation.ContextStatus, _conversation.CallEvents.GroupBy(e => e.CallId)
            .Where(g => g.Last().Stage == ConversationCallStage.OutcomeUncertain).Select(g => g.Key).ToArray());

    // Recovery presentation is intentionally possible before attaching a session to an agent.
    public static ConversationInteractionStatus Recovery(ConversationSession session) =>
        new(session.Info.Id, session.Info.Provider, session.Info.Model, session.Info.State, session.Info.Reason,
            session.Info.Tokens, session.Info.TotalReportedInputTokens, session.Info.TotalReportedOutputTokens,
            session.ContextStatus, session.UncertainOperations.Select(c => c.CallId).ToArray());

    public IReadOnlyList<InteractionPresentationEvent> Poll()
    {
        var output = new List<InteractionPresentationEvent>();
        var bus = _agent.Events;
        var responses = new List<LlmConversationResponseEvent>();
        while (bus.TryConsume<LlmConversationResponseEvent>(ref _responses, null, out var response))
            responses.Add(response);
        foreach (var response in responses.Where(r => r.Status is LlmStreamStatus.Pending or LlmStreamStatus.Streaming))
            output.Add(new AssistantPresentation(response.StreamId, AssistantPresentationPhase.Pending));
        while (bus.TryConsume<ConversationToolProposed>(ref _proposals, null, out var proposal))
            output.Add(new ToolPresentation(proposal.CallId, proposal.Name, "Proposed", proposal.Arguments));
        while (bus.TryConsume<LlmStreamChunkAvailable>(ref _chunks, null, out var chunk))
            output.Add(new AssistantPresentation(chunk.StreamId, AssistantPresentationPhase.Provisional, chunk.Text));
        foreach (var response in responses.Where(r => r.Status is not (LlmStreamStatus.Pending or LlmStreamStatus.Streaming)))
            output.Add(new AssistantPresentation(response.StreamId, response.Status switch
            {
                LlmStreamStatus.Completed => AssistantPresentationPhase.Committed,
                LlmStreamStatus.Failed => AssistantPresentationPhase.Failed,
                LlmStreamStatus.Cancelled => AssistantPresentationPhase.Cancelled,
                _ => AssistantPresentationPhase.Pending
            }, response.Text, response.InputTokens, response.OutputTokens, response.Reason));
        while (bus.TryConsume<ConversationCallEvent>(ref _calls, null, out var call))
            output.Add(new ToolPresentation(call.CallId, call.Name, call.Stage.ToString(), call.Result?.GetRawText()));
        while (bus.TryConsume<InputApplied>(ref _applied, null, out var input)) output.Add(input);
        // The snapshot is authoritative for status; event cursor is drained to bound its bucket.
        while (bus.TryConsume<ConversationStateChanged>(ref _states, null, out _)) { }
        var progress = new InteractionProgress(_conversation.State.ToString(), _conversation.Reason,
            _conversation.Tokens, _conversation.ContextStatus?.CompactedItems, _conversation.ContextStatus?.Fits);
        if (progress != _lastProgress) { output.Add(progress); _lastProgress = progress; }
        return output;
    }
}
