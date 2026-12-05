using Ariadne.OptFlow.Commands;
using Ariadne.OptFlow.Dialogue;
using Dominatus.Core.Runtime;

namespace Ariadne.OptFlow;

/// <summary>Each occurrence gets a fresh response identity, independent of authored operation identity.</summary>
public enum HumanRequestKind { Advance, Text, Choice, Approval }
public enum HumanRequestState { Pending, Completed, Cancelled }
public sealed record HumanRequest(Guid Id, HumanRequestKind Kind, string Text, AgentId? Agent = null,
    ActuationId? Actuation = null, DiagOperationId? Operation = null, string? Speaker = null,
    IReadOnlyList<DiagChoice>? Choices = null, string? Correlation = null,
    DialogueId? Dialogue = null, DialogueLineId? Line = null, DialogueChoiceId? Choice = null, DialogueContentId? Content = null);
public sealed record HumanRequestChanged(HumanRequest Request, HumanRequestState State);

/// <summary>Thread-safe rendezvous for a trusted frontend. No world or conversation mutation
/// occurs on the responding thread. Pending requests are not durable permission records.</summary>
public sealed class HumanInteraction
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, (HumanRequest Request, TaskCompletionSource<string?> Reply)> _pending = [];
    private readonly Queue<HumanRequestChanged> _changes = new();
    public IReadOnlyList<HumanRequestChanged> DrainChanges()
    {
        lock (_gate) { var result = _changes.ToArray(); _changes.Clear(); return result; }
    }
    private void Changed(HumanRequest request, HumanRequestState state) => _changes.Enqueue(new(request, state));
    public IReadOnlyList<HumanRequest> Pending { get { lock (_gate) return _pending.Values.Select(x => x.Request).ToArray(); } }

    public bool Respond(Guid id, string value)
    {
        lock (_gate)
        {
            if (!_pending.TryGetValue(id, out var entry) || value is null || value.Length > 65536) return false;
            bool valid = entry.Request.Kind switch
            {
                HumanRequestKind.Advance => value == "",
                HumanRequestKind.Text => true,
                HumanRequestKind.Choice => entry.Request.Choices!.Any(c => c.Key == value),
                HumanRequestKind.Approval => value is "approve" or "deny",
                _ => false
            };
            if (!valid) return false;
            _pending.Remove(id);
            Changed(entry.Request, HumanRequestState.Completed);
            return entry.Reply.TrySetResult(value);
        }
    }

    public bool Cancel(Guid id)
    {
        lock (_gate)
        {
            if (!_pending.Remove(id, out var entry)) return false;
            Changed(entry.Request, HumanRequestState.Cancelled);
            return entry.Reply.TrySetResult(null);
        }
    }

    /// <summary>Trusted host creates approval requests; dialogue messages cannot create them.
    /// An answer is only a confirmation, never an actuation grant.</summary>
    public async Task<bool> ConfirmAsync(string correlation, string description, CancellationToken ct, AgentId? agent = null) =>
        await RequestAsync(new(Guid.NewGuid(), HumanRequestKind.Approval, description, Agent: agent, Correlation: correlation), ct)
            .ConfigureAwait(false) == "approve";

    internal async Task<string?> RequestAsync(HumanRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_changes.Count + _pending.Count + 2 > 4096)
                throw new InvalidOperationException("Interaction presentation backlog full; drain changes before requesting input.");
            _pending.Add(request.Id, (request, reply)); Changed(request, HumanRequestState.Pending);
        }
        using var registration = ct.Register(() => Cancel(request.Id));
        try
        {
            var value = await reply.Task.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return value;
        }
        finally
        {
            Cancel(request.Id);
        }
    }

    /// <summary>Register additive nonblocking implementations instead of synchronous handlers.</summary>
    public void RegisterDialogueHandlers(ActuatorHost host)
    {
        host.Register<DiagLineCommand>(new Handler<DiagLineCommand>(this, (id, c) =>
            new(Guid.NewGuid(), HumanRequestKind.Advance, c.Text, id.AgentId, id.ActuationId, c.SemanticOperationId, c.Speaker,
                Dialogue: c.DialogueId, Line: c.LineId, Content: c.ContentId)));
        host.Register<DiagAskCommand>(new Handler<DiagAskCommand>(this, (id, c) =>
            new(Guid.NewGuid(), HumanRequestKind.Text, c.Prompt, id.AgentId, id.ActuationId, c.SemanticOperationId)));
        host.Register<DiagChooseCommand>(new Handler<DiagChooseCommand>(this, (id, c) =>
            new(Guid.NewGuid(), HumanRequestKind.Choice, c.Prompt, id.AgentId, id.ActuationId, c.SemanticOperationId,
                Choices: Array.AsReadOnly(c.Options.ToArray()), Dialogue: c.DialogueId, Choice: c.ChoiceId)));
    }

    private sealed class Handler<T>(HumanInteraction interaction, Func<AsyncActuationContext, T, HumanRequest> describe)
        : AsyncActuationHandler<T> where T : IActuationCommand
    {
        public override async ValueTask<ActuatorHost.HandlerResult> HandleAsync(AsyncActuationContext context, T command, CancellationToken ct)
        {
            var request = describe(context, command);
            var response = await interaction.RequestAsync(request, ct).ConfigureAwait(false);
            return response is null ? ActuatorHost.HandlerResult.CompletedWithPayload("", false, "interaction_cancelled")
                : ActuatorHost.HandlerResult.CompletedWithPayload(response);
        }
    }
}
