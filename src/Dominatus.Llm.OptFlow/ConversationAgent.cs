using System.Diagnostics;
using Ariadne.OptFlow.Presentation;
using System.Text.Json;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.OptFlow;

namespace Dominatus.Llm.OptFlow;

public enum ConversationExecutionState
{
    AwaitingObjective, AwaitingModelResponse, ExecutingTools, Completed, Interrupted, Failed, ResourceLimitReached
}

public enum ConversationCallStage
{
    Admitted, Denied, DispatchInitiated, DispatchAccepted, Completed, ResultAvailable, ResultConsumed, OutcomeUncertain, Received, Reconciled, DispatchIntent, Validated
}

/// <summary>Recorded on the world owner tick. A dispatch identity is not proof of an external effect.</summary>
public sealed record ConversationCallEvent(string CallId, string Name, ConversationCallStage Stage,
    ActuationId? ActuationId = null, JsonElement? Result = null);

public sealed record ConversationLimits(int MaxModelTurns = 12, int MaxToolInvocations = 24,
    int MaxTokens = 32768, TimeSpan? MaxElapsed = null)
{
    public TimeSpan ElapsedLimit => MaxElapsed ?? TimeSpan.FromMinutes(2);
}

public sealed record ConversationToolProposed(string CallId, string Name, string Arguments);

public sealed record ConversationStateChanged(ConversationExecutionState State, string? Reason);

/// <summary>Host-owned conversation and ordinary OptFlow behavior. Optional local persistence
/// records outcomes, not exactly-once effects. Public operations and ticks share the owner thread.</summary>
public sealed class ConversationAgent
{
    private readonly ILlmConversationClient _client;
    private readonly Dictionary<string, ConversationTool> _tools;
    private readonly ConversationLimits _limits;
    private readonly string _instructions;
    private string _reasoningEffort = "medium";
    private int _maxOutputTokens = 8192;
    private string? _resourceContext;

    /// <summary>Trusted host request preferences and untrusted contextual packet.
    /// Apply only between objectives or before explicit recovery continuation.</summary>
    public void ConfigureRequest(string reasoningEffort, int maxOutputTokens, Dominatus.Llm.Context.LlmContextPacket? resources = null)
    {
        if (_active is not null || _objective is not null || _resumeRequested)
            throw new InvalidOperationException("Configure request only at an idle boundary.");
        if (reasoningEffort is not ("low" or "medium" or "high") || maxOutputTokens is < 1 or > 8192)
            throw new ArgumentException("Invalid request preferences.");
        _reasoningEffort = reasoningEffort;
        _maxOutputTokens = maxOutputTokens;
        _resourceContext = resources?.Text;
    }
    private readonly List<JsonElement> _transcript = [];
    private readonly List<ConversationCallEvent> _callEvents = [];
    private readonly HashSet<string> _seenCalls = new(StringComparer.Ordinal);
    private readonly List<(LlmFunctionCall Call, ActuationId? Id)> _unconsumed = [];
    private string? _objective;
    private ConversationSession? _session;
    private readonly List<LlmFunctionCall> _pendingCalls = [];
    private DateTimeOffset? _objectiveStarted;
    private bool _resumeRequested, _canResume, _persistenceFailed;
    private ConversationCompaction? _compaction;
    private long? _reportedInput, _reportedOutput;
    private long _committedModelTurns;
    public ConversationContextStatus? ContextStatus { get; private set; }
    public ConversationSessionInfo? SessionInfo => _session?.Info;
    internal AiAgent? RuntimeAgent { get; private set; }
    internal Func<HumanInput?>? TakeSteering { get; set; }
    internal Func<LlmFunctionCall, IActuationCommand, CancellationToken, Task<bool>>? Confirm { get; set; }
    public bool CanSubmitObjective => _objective is null && _active is null && !_resumeRequested &&
        State is ConversationExecutionState.AwaitingObjective or ConversationExecutionState.Completed;

    /// <summary>Explicitly attach a local session to a newly constructed behavior.
    /// The current application's catalog and authorization policies are supplied independently.</summary>
    public ConversationAgent(ILlmConversationClient client, ConversationSession session, IEnumerable<ConversationTool> tools)
        : this(client, session.Info.Provider, session.Info.Model, session.Snapshot.Instructions, tools, session.Snapshot.Limits)
    {
        if (client is LlmHttpTextClientBase native && native.Identity != (session.Info.Provider, session.Info.Model))
            throw new InvalidOperationException("Injected native conversation client does not match session identity.");
        session.Attach();
        _session = session;
        var snapshot = session.Snapshot;
        State = snapshot.Info.State;
        _canResume = State == ConversationExecutionState.Interrupted;
        Reason = snapshot.Info.Reason;
        Text = snapshot.Text;
        ModelTurns = snapshot.ModelTurns;
        ToolInvocations = snapshot.ToolInvocations;
        Tokens = snapshot.Info.Tokens;
        _objectiveStarted = snapshot.ObjectiveStartedUtc;
        _compaction = snapshot.Compaction;
        ContextStatus = snapshot.ContextStatus;
        _reportedInput = snapshot.Info.TotalReportedInputTokens;
        _reportedOutput = snapshot.Info.TotalReportedOutputTokens;
        _committedModelTurns = snapshot.Info.CommittedModelTurns;
        _transcript.AddRange(snapshot.Transcript);
        _callEvents.AddRange(snapshot.Events);
        _pendingCalls.AddRange(snapshot.Pending);
        foreach (var e in _callEvents) _seenCalls.Add(e.CallId);
        foreach (var group in _callEvents.GroupBy(e => e.CallId))
        {
            var last = group.Last();
            if (last.Stage == ConversationCallStage.ResultAvailable && !_pendingCalls.Any(c => c.CallId == last.CallId))
                _unconsumed.Add((new(last.CallId, last.Name, "{}"), last.ActuationId));
        }
    }

    /// <summary>Explicitly continue an interrupted committed history, never redispatching
    /// a historical call. Reconciliation must have happened before attachment.</summary>
    public void Resume()
    {
        if (!_canResume || _session is null || _active is not null || State != ConversationExecutionState.Interrupted || _resumeRequested || _objectiveStarted is null)
            throw new InvalidOperationException("Session cannot be resumed.");
        _canResume = false;
        _resumeRequested = true;
        _cancelRequested = false;
    }
    private CancellationTokenSource? _active;
    private bool _cancelRequested;
    private bool _attached;

    public ConversationAgent(ILlmConversationClient client, string provider, string model,
        string instructions, IEnumerable<ConversationTool> tools, ConversationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(instructions);
        ArgumentNullException.ThrowIfNull(tools);
        _client = client;
        Provider = provider;
        Model = model;
        _instructions = instructions;
        _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        _limits = limits ?? new();
        if (_limits.MaxModelTurns < 1 || _limits.MaxToolInvocations < 0 || _limits.MaxTokens < 1
            || _limits.ElapsedLimit <= TimeSpan.Zero || _limits.ElapsedLimit.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(limits));
    }

    public string Provider { get; }
    public string Model { get; }
    public ConversationExecutionState State { get; private set; } = ConversationExecutionState.AwaitingObjective;
    public string? Reason { get; private set; }
    public string Text { get; private set; } = "";
    public int ModelTurns { get; private set; }
    public int ToolInvocations { get; private set; }
    public long Tokens { get; private set; }
    public IReadOnlyList<JsonElement> Transcript => _transcript.AsReadOnly();
    public IReadOnlyList<ConversationCallEvent> CallEvents => _callEvents.AsReadOnly();

    /// <summary>One session belongs to exactly one agent. Register the internal model
    /// actuator with the supplied host; all other tool handlers are independently host registered.</summary>
    public AiAgent CreateAgent(ActuatorHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_attached) throw new InvalidOperationException("Session already attached.");
        host.Register(new ConversationTurnHandler());
        _attached = true;
        var root = Flow.State("conversation", Run);
        return RuntimeAgent = new AiAgent(Flow.Define("conversation", root, [root], new HfsmOptions { KeepRootFrame = true }).CreateBrain());
    }

    /// <summary>Start the first objective or continue after a completed, protocol-valid turn.
    /// Use an explicitly reopened durable session and Resume for interrupted objectives.</summary>
    public void SubmitObjective(string objective)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objective);
        if (!CanSubmitObjective)
            throw new InvalidOperationException("Session is not ready for a new objective.");
        _objective = objective;
        _cancelRequested = false;
    }

    /// <summary>Request termination, not rollback. The next owner tick observes it.</summary>
    public void Cancel()
    {
        if (_objective is null && _active is null && !_resumeRequested) return;
        _cancelRequested = true;
        _active?.Cancel();
    }

    private IEnumerator<AiStep> Run(AiCtx context)
    {
        while (true)
        {
            yield return Ai.Until(_ => _objective is not null || _resumeRequested);
            if (_objective is null && !_resumeRequested) continue;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.Cancel);
            _active = cancel;
            bool resuming = _resumeRequested;
            _resumeRequested = false;
            var remaining = resuming ? _limits.ElapsedLimit - (DateTimeOffset.UtcNow - _objectiveStarted!.Value) : _limits.ElapsedLimit;
            if (remaining > _limits.ElapsedLimit) remaining = TimeSpan.Zero;
            if (remaining <= TimeSpan.Zero) cancel.Cancel();
            else cancel.CancelAfter(remaining);
            var elapsed = Stopwatch.StartNew();
            var objective = _objective;
            _objective = null;
            if (!resuming)
            {
                ModelTurns = ToolInvocations = 0;
                Tokens = 0;
                Text = "";
                Reason = null;
                _objectiveStarted = DateTimeOffset.UtcNow;
                _transcript.Add(JsonSerializer.SerializeToElement(new { role = "user", content = objective }));
            }
            LlmFunctionCall? pending = null;
            ActuationId? pendingId = null;
            string? activeResponse = null;
            bool steeringBoundary = resuming;
            try
            {
                if (resuming && !StopIfNecessary(context, elapsed))
                {
                    // No historical operation ever enters admission or dispatch. An intent
                    // without a durable result must have been reconciled before attachment.
                    foreach (var call in _pendingCalls.ToArray())
                    {
                        var available = _callEvents.LastOrDefault(e => e.CallId == call.CallId && e.Stage == ConversationCallStage.ResultAvailable);
                        var result = available?.Result ?? ConversationTool.Error("not_dispatched_before_interruption");
                        if (available is null) Record(context, call, ConversationCallStage.ResultAvailable, result: result);
                        CommitResult(call, available?.ActuationId, result);
                    }
                }
                while (!StopIfNecessary(context, elapsed))
                {
                    if (ModelTurns >= _limits.MaxModelTurns)
                    {
                        Set(context, ConversationExecutionState.ResourceLimitReached, "model_turns");
                        break;
                    }
                    if (steeringBoundary) ApplySteering();
                    steeringBoundary = false;
                    Set(context, ConversationExecutionState.AwaitingModelResponse);
                    var schemas = _tools.Values.Select(t => t.Schema).ToArray();
                    var input = ConversationHistory.ModelInput(_transcript, _compaction, _resourceContext);
                    int maxOutput = (int)Math.Min(_maxOutputTokens, _limits.MaxTokens - Tokens);
                    if (_session?.Snapshot.Budget is { } budget)
                    {
                        long estimate = ConversationHistory.Estimate(_instructions, schemas, input);
                        if (estimate + budget.ReservedOutputTokens > budget.MaxTokens)
                        {
                            ConversationCompaction? candidate;
                            try { candidate = ConversationHistory.Compact(_transcript, _instructions, schemas, budget, _compaction, _resourceContext); }
                            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException)
                            {
                                Set(context, ConversationExecutionState.Failed, "context_compaction_failed");
                                break;
                            }
                            if (candidate is not null)
                            {
                                _compaction = candidate;
                                input = ConversationHistory.ModelInput(_transcript, candidate, _resourceContext);
                                estimate = ConversationHistory.Estimate(_instructions, schemas, input);
                            }
                        }
                        ContextStatus = new(estimate, budget.ReservedOutputTokens,
                            estimate + budget.ReservedOutputTokens <= budget.MaxTokens, _compaction?.Boundary ?? 0);
                        if (!ContextStatus.Fits)
                        {
                            Set(context, ConversationExecutionState.ResourceLimitReached, "context_budget");
                            break;
                        }
                        maxOutput = Math.Min(maxOutput, budget.ReservedOutputTokens);
                    }
                    var request = new LlmConversationRequest(_instructions, input, schemas, _reasoningEffort, maxOutput);
                    ModelTurns++;
                    Persist();
                    if (StopIfNecessary(context, elapsed)) break;
                    bool stream = _client is ILlmStreamingConversationClient { CanStream: true };
                    activeResponse = Guid.NewGuid().ToString("N");
                    context.Events.Publish(new LlmConversationResponseEvent(activeResponse,
                        stream ? LlmStreamStatus.Streaming : LlmStreamStatus.Pending));
                    var cursor = context.Events.TailCursor<ActuationCompleted>();
                    var issued = TryDispatch(context, cancel.Token, new ConversationTurnCommand(_client, request, activeResponse, stream));
                    if (issued is not { } dispatch)
                    {
                        Set(context, ConversationExecutionState.Failed, "model_dispatch_failed");
                        FinishResponse(LlmStreamStatus.Failed, Reason);
                        break;
                    }
                    ActuationCompleted? completed = Immediate(dispatch);
                    if (completed is null)
                        yield return Ai.Until(c => Observe(c, dispatch.Id, ref cursor, ref completed) || Stopping(elapsed));
                    if (StopIfNecessary(context, elapsed))
                    {
                        FinishResponse(LlmStreamStatus.Cancelled, Reason);
                        break;
                    }
                    if (completed is not { Ok: true, Payload: LlmConversationTurn turn }
                        || !ValidateTurn(turn))
                    {
                        Set(context, ConversationExecutionState.Failed, "invalid_or_failed_model_turn");
                        FinishResponse(LlmStreamStatus.Failed, completed?.Payload is ConversationTurnFailure failure ? failure.Code : Reason);
                        break;
                    }
                    int committedEventStart = _callEvents.Count;
                    foreach (var prior in _unconsumed) Record(context, prior.Call, ConversationCallStage.ResultConsumed, prior.Id, persist: false);
                    _unconsumed.Clear();
                    Tokens += (long)turn.InputTokens + turn.OutputTokens;
                    if (_session is not null)
                    {
                        _committedModelTurns++;
                        var inputReported = turn.ReportedInputTokens ?? (turn.InputTokens > 0 ? turn.InputTokens : null);
                        var outputReported = turn.ReportedOutputTokens ?? (turn.OutputTokens > 0 ? turn.OutputTokens : null);
                        if (inputReported is { } i) _reportedInput = checked((_reportedInput ?? 0) + i);
                        if (outputReported is { } o) _reportedOutput = checked((_reportedOutput ?? 0) + o);
                    }
                    _transcript.AddRange(turn.Output.Select(item => item.Clone()));
                    Text = turn.Text;
                    if (_session is not null)
                    {
                        _pendingCalls.AddRange(turn.Calls);
                        foreach (var call in turn.Calls)
                        {
                            _seenCalls.Add(call.CallId);
                            Record(context, call, ConversationCallStage.Received, persist: false);
                        }
                        // Commit a validated terminal response as one revision. A crash
                        // before this write leaves only the preceding committed history.
                        bool terminal = turn.Calls.Count == 0 && Tokens < _limits.MaxTokens;
                        if (terminal) { State = ConversationExecutionState.Completed; Reason = null; }
                        Persist();
                        // Observers see authoritative lifecycle events only after the
                        // native turn and its correlations have been committed together.
                        for (int i = committedEventStart; i < _callEvents.Count; i++)
                            context.Events.Publish(_callEvents[i]);
                        if (terminal) context.Events.Publish(new ConversationStateChanged(State, Reason));
                    }
                    FinishResponse(LlmStreamStatus.Completed, null, turn);
                    // A visible completed streamed response gets a separate owner tick before
                    // its first proposed tool can be admitted.
                    if (stream && turn.Calls.Count > 0) yield return Ai.Until(_ => true);
                    if (StopIfNecessary(context, elapsed)) break;
                    if (turn.Calls.Count == 0)
                    {
                        if (ModelTurns < _limits.MaxModelTurns && ApplySteering()) continue;
                        if (State != ConversationExecutionState.Completed) Set(context, ConversationExecutionState.Completed);
                        break;
                    }
                    if (ModelTurns >= _limits.MaxModelTurns)
                    {
                        Set(context, ConversationExecutionState.ResourceLimitReached, "model_turns");
                        break;
                    }
                    if (turn.Calls.Count > _limits.MaxToolInvocations - ToolInvocations)
                    {
                        Set(context, ConversationExecutionState.ResourceLimitReached, "tool_invocations");
                        break;
                    }
                    Set(context, ConversationExecutionState.ExecutingTools);
                    foreach (var call in turn.Calls)
                    {
                        if (StopIfNecessary(context, elapsed)) break;
                        ToolInvocations++;
                        _seenCalls.Add(call.CallId);
                        if (TakeSteering is not null)
                            context.Events.Publish(new ConversationToolProposed(call.CallId, call.Name, call.Arguments));
                        var tool = _tools.GetValueOrDefault(call.Name);
                        var admission = tool is null ? (Command: (IActuationCommand?)null, Error: "unknown_tool") : tool.Admit(call.Arguments, _session is null ? null :
                            () => Record(context, call, ConversationCallStage.Validated));
                        // Confirmation is an additional veto after the existing typed host grant.
                        // No intent or dispatch yet, and the original policy is rechecked after waiting.
                        if (admission.Command is { } proposed && Confirm is { } confirm)
                        {
                            Task<bool> answer = confirm(call, proposed, cancel.Token);
                            if (!answer.IsCompleted)
                                yield return Ai.Until(_ => answer.IsCompleted || Stopping(elapsed));
                            if (StopIfNecessary(context, elapsed)) break;
                            if (!answer.IsCompletedSuccessfully || !answer.Result || !tool!.Authorize(proposed))
                                admission = (null, "confirmation_denied");
                        }
                        JsonElement result;
                        if (admission.Command is null)
                        {
                            Record(context, call, ConversationCallStage.Denied);
                            result = ConversationTool.Error(admission.Error ?? "denied");
                        }
                        else
                        {
                            Record(context, call, ConversationCallStage.Admitted);
                            if (StopIfNecessary(context, elapsed)) break;
                            pending = call;
                            if (_session is not null)
                                Record(context, call, ConversationCallStage.DispatchIntent);
                            if (StopIfNecessary(context, elapsed)) break;
                            Record(context, call, ConversationCallStage.DispatchInitiated);
                            if (StopIfNecessary(context, elapsed)) break;
                            cursor = context.Events.TailCursor<ActuationCompleted>();
                            var issuedTool = TryDispatch(context, cancel.Token, admission.Command);
                            if (issuedTool is not { } toolDispatch)
                            {
                                Set(context, ConversationExecutionState.Failed, "tool_dispatch_failed");
                                break;
                            }
                            pendingId = toolDispatch.Id;
                            if (toolDispatch.Accepted) Record(context, call, ConversationCallStage.DispatchAccepted, pendingId);
                            completed = Immediate(toolDispatch);
                            if (completed is null)
                                yield return Ai.Until(c => Observe(c, toolDispatch.Id, ref cursor, ref completed) || Stopping(elapsed));
                            if (StopIfNecessary(context, elapsed)) break;
                            if (completed is null)
                            {
                                Set(context, ConversationExecutionState.Failed, "missing_tool_completion");
                                break;
                            }
                            Record(context, call, ConversationCallStage.Completed, pendingId);
                            result = toolDispatch.Accepted ? tool!.Result(completed.Value) : ConversationTool.Error("actuation_denied");
                            pending = null;
                        }
                        Record(context, call, ConversationCallStage.ResultAvailable, pendingId, result);
                        var resultId = pendingId;
                        pendingId = null;
                        CommitResult(call, resultId, result);
                        // Give the host an owner-tick boundary before any subsequent dispatch.
                        yield return Ai.Until(_ => true);
                    }
                    if (State != ConversationExecutionState.ExecutingTools) break;
                    steeringBoundary = true;
                }
            }
            finally
            {
                try
                {
                    if (activeResponse is not null) FinishResponse(LlmStreamStatus.Cancelled, "behavior_exited");
                    if (pending is not null && !_persistenceFailed) Record(context, pending, ConversationCallStage.OutcomeUncertain, pendingId);
                    if (State is ConversationExecutionState.AwaitingModelResponse or ConversationExecutionState.ExecutingTools)
                        Set(context, ConversationExecutionState.Interrupted, "behavior_exited");
                    if (!_persistenceFailed) Persist();
                }
                finally
                {
                    cancel.Cancel();
                    _active = null;
                }
            }
            if (State != ConversationExecutionState.Completed) { yield return Ai.Steady(Reason); yield break; }

            bool ApplySteering()
            {
                if (TakeSteering?.Invoke() is not { } input) return false;
                // Only here: a completed response or all results of a preceding tool group.
                _transcript.Add(JsonSerializer.SerializeToElement(new { role = "user", content = input.Text }));
                Set(context, ConversationExecutionState.AwaitingModelResponse);
                Persist();
                context.Events.Publish(new InputApplied(input.Id, true));
                return true;
            }

            void FinishResponse(LlmStreamStatus status, string? reason, LlmConversationTurn? turn = null)
            {
                if (activeResponse is null) return;
                context.Events.Publish(new LlmConversationResponseEvent(activeResponse, status, turn?.Text,
                    turn?.ReportedInputTokens ?? (turn?.InputTokens > 0 ? turn.InputTokens : null),
                    turn?.ReportedOutputTokens ?? (turn?.OutputTokens > 0 ? turn.OutputTokens : null), reason));
                activeResponse = null;
            }
        }
    }

    private bool ValidateTurn(LlmConversationTurn turn)
    {
        if (turn.Output is null || turn.Calls is null || turn.Text is null || turn.InputTokens < 0 || turn.OutputTokens < 0
            || turn.ReportedInputTokens < 0 || turn.ReportedOutputTokens < 0
            || turn.Output.Count == 0 || (turn.Calls.Count == 0 && string.IsNullOrWhiteSpace(turn.Text))) return false;
        if (turn.Output.Any(item => item.ValueKind != JsonValueKind.Object)) return false;
        foreach (var item in turn.Output)
        {
            if (item.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
                type.GetString() == "provider_message" &&
                (!item.TryGetProperty("provider", out var provider) || provider.ValueKind != JsonValueKind.String || provider.GetString() != Provider ||
                 !item.TryGetProperty("model", out var model) || model.ValueKind != JsonValueKind.String || model.GetString() != Model))
                return false;
        }
        if (_session is not null)
        {
            try
            {
                if (!ConversationHistory.SameCalls(turn.Output.SelectMany(item => ConversationHistory.Calls(item, Provider, Model)), turn.Calls))
                    return false;
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or KeyNotFoundException or JsonException)
            { return false; }
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        return turn.Calls.All(c => c is not null && !string.IsNullOrWhiteSpace(c.CallId)
            && !string.IsNullOrWhiteSpace(c.Name) && c.Arguments is not null
            && ids.Add(c.CallId) && !_seenCalls.Contains(c.CallId));
    }

    private bool Stopping(Stopwatch elapsed) => _cancelRequested || _active!.IsCancellationRequested || elapsed.Elapsed >= _limits.ElapsedLimit;
    private bool StopIfNecessary(AiCtx ctx, Stopwatch elapsed)
    {
        if (_cancelRequested || ctx.Cancel.IsCancellationRequested)
            Set(ctx, ConversationExecutionState.Interrupted, "cancelled");
        else if (elapsed.Elapsed >= _limits.ElapsedLimit || _active!.IsCancellationRequested)
            Set(ctx, ConversationExecutionState.ResourceLimitReached, "elapsed_time");
        else if (Tokens >= _limits.MaxTokens)
            Set(ctx, ConversationExecutionState.ResourceLimitReached, "tokens");
        else return false;
        return true;
    }

    private void Set(AiCtx ctx, ConversationExecutionState state, string? reason = null)
    {
        State = state;
        Reason = reason;
        ctx.Events.Publish(new ConversationStateChanged(state, reason));
    }

    private void Record(AiCtx ctx, LlmFunctionCall call, ConversationCallStage stage, ActuationId? id = null, JsonElement? result = null, bool persist = true)
    {
        var item = new ConversationCallEvent(call.CallId, call.Name, stage, id, result);
        _callEvents.Add(item);
        if (persist) Persist();
        if (persist || _session is null) ctx.Events.Publish(item);
    }

    private void CommitResult(LlmFunctionCall call, ActuationId? id, JsonElement result)
    {
        _transcript.Add(ConversationHistory.ResultItem(call.CallId, result));
        _pendingCalls.Remove(call);
        _unconsumed.Add((call, id));
        Persist();
    }

    private void Persist()
    {
        if (_session is null) return;
        try
        {
            var old = _session.Snapshot;
            _session.Save(old with { Info = old.Info with { State = State, Reason = Reason, Tokens = Tokens,
                    TotalReportedInputTokens = _reportedInput, TotalReportedOutputTokens = _reportedOutput, CommittedModelTurns = _committedModelTurns },
                Transcript = _transcript.ToArray(), Events = _callEvents.ToArray(), Pending = _pendingCalls.ToArray(),
                ModelTurns = ModelTurns, ToolInvocations = ToolInvocations, Text = Text,
                ObjectiveStartedUtc = _objectiveStarted, Compaction = _compaction, ContextStatus = ContextStatus });
        }
        catch
        {
            _persistenceFailed = true;
            State = ConversationExecutionState.Failed;
            Reason = "session_persistence_failed";
            throw;
        }
    }

    private static ActuationDispatchResult? TryDispatch(AiCtx ctx, CancellationToken ct, IActuationCommand command)
    {
        // Reuse the same owner-thread surfaces, with the objective's linked cancellation.
        var invocation = new AiCtx(ctx.World, ctx.Agent, ctx.Events, ct, ctx.View, ctx.Mail, ctx.Act, ctx.WorldBb);
        try { return ctx.Act.Dispatch(invocation, command); }
        catch (Exception) { return null; }
    }

    private static ActuationCompleted? Immediate(ActuationDispatchResult dispatch) =>
        dispatch.Completed || !dispatch.Accepted ? new(dispatch.Id, dispatch.Accepted && dispatch.Ok, dispatch.Error, dispatch.Payload) : null;

    private static bool Observe(AiCtx ctx, ActuationId id, ref EventCursor cursor, ref ActuationCompleted? completion)
    {
        if (!ctx.Events.TryConsume<ActuationCompleted>(ref cursor, e => e.Id.Equals(id), out var result)) return false;
        completion = result;
        return true;
    }

    private sealed record ConversationTurnCommand(ILlmConversationClient Client, LlmConversationRequest Request,
        string StreamId, bool Stream) : IActuationCommand;
    private sealed record ConversationTurnFailure(string Code);
    private sealed class ConversationTurnHandler : AsyncActuationHandler<ConversationTurnCommand>
    {
        public override async ValueTask<ActuatorHost.HandlerResult> HandleAsync(AsyncActuationContext context,
            ConversationTurnCommand command, CancellationToken cancellationToken)
        {
            try
            {
                LlmConversationTurn turn;
                if (command.Stream && command.Client is ILlmStreamingConversationClient streaming)
                {
                    int index = 0;
                    long chars = 0;
                    turn = await streaming.RespondStreamingAsync(command.Request, delta =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (delta.Text.Length == 0) return;
                        chars += delta.Text.Length;
                        if (chars > NativeConversationStreaming.MaxStreamBytes || index >= 16384)
                            throw NativeConversationStreaming.Invalid("stream_limit");
                        context.Report(new LlmStreamChunkAvailable(command.StreamId, index++, delta.Text, false, null));
                    }, cancellationToken).ConfigureAwait(false);
                }
                else turn = await command.Client.RespondAsync(command.Request, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return ActuatorHost.HandlerResult.CompletedWithPayload(turn);
            }
            catch (LlmConversationStreamException failure)
            {
                return ActuatorHost.HandlerResult.CompletedWithPayload(new ConversationTurnFailure(failure.Code), false, "Conversation stream failed.");
            }
        }
    }
}
