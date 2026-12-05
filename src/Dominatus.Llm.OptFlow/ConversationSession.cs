using System.Security.Cryptography;
using System.Text.Json;
using Dominatus.Core.Runtime;

namespace Dominatus.Llm.OptFlow;

/// <summary>Local session identity. No credentials, tool grants or serialized runtime stacks.</summary>
public sealed record ConversationSessionInfo(string Id, int FormatVersion, string Workspace,
    string Provider, string Model, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, long Revision,
    ConversationExecutionState State, string? Reason, long Tokens,
    long? TotalReportedInputTokens = null, long? TotalReportedOutputTokens = null, long CommittedModelTurns = 0);

internal sealed record SessionSnapshot(ConversationSessionInfo Info, ConversationLimits Limits,
    string Instructions, JsonElement[] Transcript, ConversationCallEvent[] Events,
    LlmFunctionCall[] Pending, DateTimeOffset? ObjectiveStartedUtc, int ModelTurns, int ToolInvocations,
    string Text, ConversationCompaction? Compaction, ConversationContextBudget? Budget, ConversationContextStatus? ContextStatus = null);

/// <summary>One owner at a time. Store in a trusted, private local directory outside model-accessible roots.
/// Dispose only after stopping the attached agent. Open never starts execution.</summary>
public sealed class ConversationSession : IDisposable
{
    public const int FormatVersion = 1;
    private readonly string _path;
    private readonly FileStream _lease;
    private bool _attached, _disposed, _faulted;
    internal SessionSnapshot Snapshot { get; private set; }

    private ConversationSession(string path, FileStream lease, SessionSnapshot snapshot)
    { _path = path; _lease = lease; Snapshot = snapshot; }

    public ConversationSessionInfo Info => Snapshot.Info;
    public ConversationLimits Limits => Snapshot.Limits;
    public IReadOnlyList<JsonElement> Transcript => Array.AsReadOnly(Snapshot.Transcript);
    public IReadOnlyList<ConversationCallEvent> CallEvents => Array.AsReadOnly(Snapshot.Events);
    public ConversationCompaction? Compaction => Snapshot.Compaction;
    public ConversationContextBudget? ContextBudget => Snapshot.Budget;
    public ConversationContextStatus? ContextStatus => Snapshot.ContextStatus;
    public IReadOnlyList<LlmFunctionCall> UncertainOperations => Snapshot.Pending.Where(IsUncertain).ToArray();

    public static ConversationSession Create(string directory, string workspace, string provider, string model,
        string instructions, ConversationLimits? limits = null, ConversationContextBudget? budget = null)
    {
        foreach (var value in new[] { workspace, provider, model }) ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentNullException.ThrowIfNull(instructions);
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        var info = new ConversationSessionInfo(id, FormatVersion, workspace, provider, model, now, now, 0,
            ConversationExecutionState.AwaitingObjective, null, 0);
        var snapshot = new SessionSnapshot(info, limits ?? new(), instructions, [], [], [], null, 0, 0, "", null, budget);
        var path = PathFor(directory, id);
        var session = new ConversationSession(path, Lease(path), snapshot);
        try { Validate(snapshot, id); session.Write(snapshot, create: true); return session; }
        catch { session.Dispose(); throw; }
    }

    public static IReadOnlyList<ConversationSessionInfo> List(string directory)
    {
        directory = DirectoryFor(directory);
        return Directory.EnumerateFiles(directory, "*.session").OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => Read(p, Path.GetFileNameWithoutExtension(p)).Info).ToArray();
    }

    public static ConversationSession Open(string directory, string id, string workspace, string provider, string model)
    {
        var path = PathFor(directory, id);
        var lease = Lease(path);
        try
        {
            var snapshot = Read(path, id);
            if (snapshot.Info.Workspace != workspace || snapshot.Info.Provider != provider || snapshot.Info.Model != model)
                throw new InvalidOperationException("Session workspace, provider or model does not match.");
            var session = new ConversationSession(path, lease, snapshot);
            if (snapshot.Info.State is ConversationExecutionState.AwaitingModelResponse or ConversationExecutionState.ExecutingTools
                || session.UncertainOperations.Any(c => !snapshot.Events.Any(e => e.CallId == c.CallId && e.Stage == ConversationCallStage.OutcomeUncertain)))
            {
                var uncertain = session.UncertainOperations.Where(c => !snapshot.Events.Any(e =>
                    e.CallId == c.CallId && e.Stage == ConversationCallStage.OutcomeUncertain))
                    .Select(c => new ConversationCallEvent(c.CallId, c.Name, ConversationCallStage.OutcomeUncertain));
                session.Save(snapshot with { Info = snapshot.Info with { State = ConversationExecutionState.Interrupted,
                    Reason = "reopened_interrupted" }, Events = [.. snapshot.Events, .. uncertain] });
            }
            return session;
        }
        catch { lease.Dispose(); throw; }
    }

    /// <summary>Trusted host attestation of an observed outcome, not a permission or request to execute.
    /// A failed result can explicitly abandon an uncertain operation. Uncertainty remains in history.</summary>
    public void Reconcile(string callId, JsonElement verifiedResult)
    {
        EnsureUsable();
        if (_attached) throw new InvalidOperationException("Reconcile before attaching an agent.");
        var call = UncertainOperations.SingleOrDefault(c => c.CallId == callId)
            ?? throw new InvalidOperationException("No unresolved uncertain operation with that identity.");
        ValidateResult(verifiedResult);
        Save(Snapshot with { Info = Snapshot.Info with { State = ConversationExecutionState.Interrupted, Reason = "reconciled" },
            Events = [.. Snapshot.Events,
            new(call.CallId, call.Name, ConversationCallStage.Reconciled, Result: verifiedResult.Clone()),
            new(call.CallId, call.Name, ConversationCallStage.ResultAvailable, Result: verifiedResult.Clone())] });
    }

    /// <summary>End an uncertain call without claiming that its external effect did not occur.</summary>
    public void AbandonOperation(string callId) => Reconcile(callId, ConversationTool.Error("operation_abandoned_outcome_uncertain"));

    internal void Attach()
    {
        EnsureUsable();
        if (_attached || UncertainOperations.Count != 0)
            throw new InvalidOperationException("Session already attached or requires trusted reconciliation.");
        _attached = true;
    }

    private bool IsUncertain(LlmFunctionCall call) =>
        Snapshot.Events.Any(e => e.CallId == call.CallId && e.Stage is ConversationCallStage.DispatchIntent or ConversationCallStage.DispatchInitiated)
        && !Snapshot.Events.Any(e => e.CallId == call.CallId && e.Stage == ConversationCallStage.ResultAvailable);

    internal void Save(SessionSnapshot snapshot)
    {
        EnsureUsable();
        try
        {
            var next = snapshot with { Info = snapshot.Info with { Revision = checked(Snapshot.Info.Revision + 1),
                UpdatedUtc = DateTimeOffset.UtcNow } };
            Validate(next, Info.Id);
            if (Read(_path, Info.Id).Info.Revision != Info.Revision)
                throw new InvalidOperationException("Session revision conflict.");
            Write(next, create: false);
            Snapshot = next;
        }
        catch { _faulted = true; throw; }
    }

    private void EnsureUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted) throw new InvalidOperationException("Session persistence failed; reopen before continuing.");
    }

    private static string DirectoryFor(string directory)
    {
        var path = Path.GetFullPath(directory);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RejectLink(path);
        return path;
    }

    private static string PathFor(string directory, string id)
    {
        ValidateId(id);
        return Path.Combine(DirectoryFor(directory), id + ".session");
    }

    private static void ValidateId(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed.ToString("N") != id)
            throw new ArgumentException("Invalid session identifier.");
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Session storage cannot be a symbolic link.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static FileStream PrivateFile(string path, FileMode mode, FileShare share)
    {
        RejectLink(path);
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = share };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static FileStream Lease(string path) => PrivateFile(path + ".lock", FileMode.OpenOrCreate, FileShare.None);
    private sealed record Envelope(byte[] Payload, string Sha256);

    private void Write(SessionSnapshot snapshot, bool create)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        if (payload.Length > 32 * 1024 * 1024) throw new IOException("Session storage limit exceeded.");
        var envelope = new Envelope(payload, Convert.ToHexString(SHA256.HashData(payload)));
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = PrivateFile(temporary, FileMode.CreateNew, FileShare.None))
            {
                JsonSerializer.Serialize(stream, envelope);
                stream.Flush(flushToDisk: true);
            }
            RejectLink(_path);
            File.Move(temporary, _path, overwrite: !create);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static SessionSnapshot Read(string path, string id)
    {
        ValidateId(id);
        RejectLink(path);
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 48 * 1024 * 1024) throw new InvalidDataException("Session storage limit exceeded.");
            var envelope = JsonSerializer.Deserialize<Envelope>(stream) ?? throw new InvalidDataException();
            if (envelope.Payload is null || envelope.Sha256 != Convert.ToHexString(SHA256.HashData(envelope.Payload)))
                throw new InvalidDataException("Session checksum mismatch.");
            var snapshot = JsonSerializer.Deserialize<SessionSnapshot>(envelope.Payload) ?? throw new InvalidDataException();
            Validate(snapshot, id);
            return snapshot;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or NullReferenceException)
        { throw new InvalidDataException("Invalid session record."); }
    }

    internal static void ValidateResult(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("ok", out var ok)
            || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !result.TryGetProperty(ok.GetBoolean() ? "result" : "error", out _)
            || result.EnumerateObject().Select(p => p.Name).Distinct().Count() != result.EnumerateObject().Count())
            throw new InvalidDataException("Invalid correlated tool result.");
    }

    private static void Validate(SessionSnapshot s, string id)
    {
        if (s.Info.Id != id || s.Info.FormatVersion != FormatVersion || s.Info.Revision < 0
            || string.IsNullOrWhiteSpace(s.Info.Workspace) || string.IsNullOrWhiteSpace(s.Info.Provider)
            || string.IsNullOrWhiteSpace(s.Info.Model) || s.Info.CreatedUtc == default || s.Info.UpdatedUtc < s.Info.CreatedUtc
            || !Enum.IsDefined(s.Info.State) || s.Info.Tokens < 0 || s.ModelTurns < 0 || s.ToolInvocations < 0
            || s.Info.TotalReportedInputTokens < 0 || s.Info.TotalReportedOutputTokens < 0 || s.Info.CommittedModelTurns < 0
            || s.Instructions is null || s.Text is null || s.Limits.MaxModelTurns < 1 || s.Limits.MaxToolInvocations < 0
            || s.Limits.MaxTokens < 1 || s.Limits.ElapsedLimit <= TimeSpan.Zero
            || s.Limits.ElapsedLimit.TotalMilliseconds > uint.MaxValue - 1)
            throw new InvalidDataException("Invalid or unsupported session metadata.");
        s.Budget?.Validate();
        if (s.ContextStatus is { } usage && (s.Budget is not { } budget ||
            usage.ReservedOutputTokens != budget.ReservedOutputTokens || usage.EstimatedInputTokens < 0 ||
            usage.CompactedItems != (s.Compaction?.Boundary ?? 0) ||
            usage.Fits != (usage.EstimatedInputTokens + budget.ReservedOutputTokens <= budget.MaxTokens)))
            throw new InvalidDataException("Invalid context status.");
        if (s.Transcript.Length == 0 ? s.ObjectiveStartedUtc is not null :
            s.ObjectiveStartedUtc is null || !ConversationHistory.IsUser(s.Transcript[0]))
            throw new InvalidDataException("Invalid objective state.");
        if (s.Compaction is { } compact && (compact.Boundary <= 0 || compact.Boundary >= s.Transcript.Length
            || !ConversationHistory.IsUser(s.Transcript[compact.Boundary]) || string.IsNullOrWhiteSpace(compact.Summary)))
            throw new InvalidDataException("Invalid compaction boundary.");
        ConversationHistory.Validate(s);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lease.Dispose();
    }
}
