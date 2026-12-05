namespace Dominatus.Actuators.Standard;

public sealed record ProcessResult(
    int ExitCode,
    bool TimedOut,
    string Stdout,
    string Stderr);

/// <summary>Failure detail for bounded execution. On overflow, only the capped prefix of the
/// stream that exceeded its limit is retained; the process is stopped, not allowed to run on.</summary>
public sealed record ProcessFailure(string Code, string? Stream = null, string? Prefix = null, bool Truncated = false);
