namespace Ariadne.OptFlow.Presentation;

public enum AssistantPresentationPhase { Pending, Provisional, Committed, Failed, Cancelled }
public abstract record InteractionPresentationEvent;
public sealed record AssistantPresentation(string Id, AssistantPresentationPhase Phase, string? Text = null,
    int? InputTokens = null, int? OutputTokens = null, string? Reason = null) : InteractionPresentationEvent;
public sealed record ToolPresentation(string Id, string Name, string Stage, string? Data = null) : InteractionPresentationEvent;
public sealed record InteractionProgress(string State, string? Reason, long Tokens, int? CompactedItems, bool? ContextFits) : InteractionPresentationEvent;
public sealed record InputApplied(Guid Id, bool Steering) : InteractionPresentationEvent;

/// <summary>Bounded, renderer-owned pending input. Follow-ups and steering are distinct FIFO
/// lanes: steering revises the active objective; follow-ups wait for its completion.</summary>
public sealed record HumanInput(Guid Id, string Text, bool Steering);
public sealed class HumanInputQueue(int capacity = 16)
{
    private readonly object _gate = new();
    private readonly List<HumanInput> _pending = [];
    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));
    public IReadOnlyList<HumanInput> Pending { get { lock (_gate) return _pending.ToArray(); } }
    public Guid? Submit(string text, bool steering = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 65536) throw new ArgumentOutOfRangeException(nameof(text));
        lock (_gate)
        {
            if (_pending.Count >= Capacity) return null;
            var input = new HumanInput(Guid.NewGuid(), text, steering);
            _pending.Add(input);
            return input.Id;
        }
    }
    public bool Remove(Guid id) { lock (_gate) return _pending.RemoveAll(i => i.Id == id) != 0; }
    public HumanInput? Take(bool steering)
    {
        lock (_gate)
        {
            int index = _pending.FindIndex(i => i.Steering == steering);
            if (index < 0) return null;
            var item = _pending[index];
            _pending.RemoveAt(index);
            return item;
        }
    }
}
