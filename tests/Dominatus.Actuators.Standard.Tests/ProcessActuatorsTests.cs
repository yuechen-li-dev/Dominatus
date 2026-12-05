using Dominatus.Actuators.Standard.ProcessTestTool;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Nodes.Steps;
using Dominatus.Core.Runtime;
using Dominatus.OptFlow;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Dominatus.Actuators.Standard.Tests;

public sealed class ProcessActuatorsTests
{
    [Fact]
    public void ProcessOptions_RejectsNoProcesses()
    {
        using var dir = new TempDir();
        var ex = Assert.Throws<ArgumentException>(() => NewResolver(new ProcessActuatorOptions
        {
            Processes = [],
            WorkingDirectoryRoots = [new("workspace", dir.Path)]
        }));

        Assert.Contains("At least one allowed process", ex.Message);
    }

    [Fact]
    public void ProcessOptions_RejectsDuplicateProcessNames()
    {
        using var dir = new TempDir();
        var ex = Assert.Throws<ArgumentException>(() => NewResolver(new ProcessActuatorOptions
        {
            Processes = [new AllowedProcess("tool", ToolHostPath()), new AllowedProcess("TOOL", ToolHostPath())],
            WorkingDirectoryRoots = [new("workspace", dir.Path)]
        }));

        Assert.Contains("Duplicate allowed process name", ex.Message);
    }

    [Fact]
    public void ProcessOptions_RejectsNoWorkingDirectoryRoots()
    {
        var ex = Assert.Throws<ArgumentException>(() => NewResolver(new ProcessActuatorOptions
        {
            Processes = [new AllowedProcess("tool", ToolHostPath())],
            WorkingDirectoryRoots = []
        }));

        Assert.Contains("At least one process working-directory root", ex.Message);
    }

    [Fact]
    public void ProcessOptions_RejectsDangerousWorkingDirectoryRoot()
    {
        var root = OperatingSystem.IsWindows() ? "C:/" : "/";
        var ex = Assert.Throws<ArgumentException>(() => NewResolver(new ProcessActuatorOptions
        {
            Processes = [new AllowedProcess("tool", ToolHostPath())],
            WorkingDirectoryRoots = [new("danger", root)]
        }));

        Assert.Contains("dangerous broad directory", ex.Message);
    }

    [Fact]
    public void ProcessOptions_RejectsInvalidTimeouts()
    {
        using var dir = new TempDir();
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => NewResolver(BaseOptions(dir.Path) with
        {
            DefaultTimeout = TimeSpan.Zero
        }));

        Assert.Contains("DefaultTimeout", ex.Message);

        var ex2 = Assert.Throws<ArgumentOutOfRangeException>(() => NewResolver(BaseOptions(dir.Path) with
        {
            DefaultTimeout = TimeSpan.FromSeconds(2),
            MaxTimeout = TimeSpan.FromSeconds(1)
        }));

        Assert.Contains("MaxTimeout", ex2.Message);
    }

    [Fact]
    public void ProcessOptions_RejectsNonPositiveOutputCaps()
    {
        using var dir = new TempDir();
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => NewResolver(BaseOptions(dir.Path) with { MaxStdoutBytes = 0 }));
        Assert.Contains("MaxStdoutBytes", ex.Message);

        var ex2 = Assert.Throws<ArgumentOutOfRangeException>(() => NewResolver(BaseOptions(dir.Path) with { MaxStderrBytes = 0 }));
        Assert.Contains("MaxStderrBytes", ex2.Message);
    }

    [Fact]
    public void ProcessOptions_RejectsSensitiveEnvironmentAllowlist()
    {
        using var dir = new TempDir();
        var ex = Assert.Throws<ArgumentException>(() => NewResolver(BaseOptions(dir.Path) with
        {
            AllowedEnvironmentVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "GITHUB_TOKEN" }
        }));

        Assert.Contains("Sensitive environment variable", ex.Message);
    }

    [Fact]
    public void ProcessResolver_RejectsUnknownProcess()
    {
        using var dir = new TempDir();
        var resolver = NewResolver(BaseOptions(dir.Path));
        Assert.Throws<InvalidOperationException>(() => resolver.Resolve(new RunProcessCommand("missing", [])));
    }

    [Fact]
    public void ProcessResolver_RejectsAbsoluteWorkingDirectory()
    {
        using var dir = new TempDir();
        var resolver = NewResolver(BaseOptions(dir.Path));
        var absolute = OperatingSystem.IsWindows() ? "C:/temp" : "/tmp";
        Assert.Throws<InvalidOperationException>(() => resolver.Resolve(new RunProcessCommand("tool", [], "workspace", absolute)));
    }

    [Fact]
    public void ProcessResolver_RejectsWorkingDirectoryTraversal()
    {
        using var dir = new TempDir();
        var resolver = NewResolver(BaseOptions(dir.Path));
        Assert.Throws<InvalidOperationException>(() => resolver.Resolve(new RunProcessCommand("tool", [], "workspace", "../escape")));
    }

    [Fact]
    public void ProcessResolver_AllowsNestedWorkingDirectory()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "nested", "a"));
        var resolver = NewResolver(BaseOptions(dir.Path));
        var resolved = resolver.Resolve(new RunProcessCommand("tool", [], "workspace", "nested/a"));
        Assert.EndsWith(Path.Combine("nested", "a"), resolved.WorkingDirectory);
    }

    [Fact]
    public void ProcessResolver_RejectsEnvironmentVariableNotAllowlisted()
    {
        using var dir = new TempDir();
        var resolver = NewResolver(BaseOptions(dir.Path));
        Assert.Throws<InvalidOperationException>(() => resolver.Resolve(new RunProcessCommand("tool", [], Environment: new Dictionary<string, string> { ["NOPE"] = "1" })));
    }

    [Fact]
    public void ProcessResolver_AllowsAllowlistedEnvironmentVariable()
    {
        using var dir = new TempDir();
        var options = BaseOptions(dir.Path) with
        {
            AllowedEnvironmentVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "MY_VAR" }
        };

        var resolver = NewResolver(options);
        var resolved = resolver.Resolve(new RunProcessCommand("tool", [], Environment: new Dictionary<string, string> { ["MY_VAR"] = "ok" }));

        Assert.Equal("ok", resolved.Environment["MY_VAR"]);
    }

    [Fact]
    public void ProcessResolver_RejectsTimeoutAboveMax()
    {
        using var dir = new TempDir();
        var resolver = NewResolver(BaseOptions(dir.Path));
        Assert.Throws<InvalidOperationException>(() => resolver.Resolve(new RunProcessCommand("tool", [], Timeout: TimeSpan.FromMinutes(10))));
    }

    [Fact]
    public async Task ProcessTestTool_CanRunStdoutSmoke()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path));

        var result = await handler.HandleAsync(default, ToolCommand("stdout", "smoke"), CancellationToken.None);
        var payload = AssertProcessOk(result, "smoke");
        Assert.Equal(0, payload.ExitCode);
        Assert.Equal("smoke", payload.Stdout);
        Assert.Equal(string.Empty, payload.Stderr);
    }

    [Fact]
    public async Task RunProcess_ReturnsExitCodeStdoutAndStderr()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path));

        var result = await handler.HandleAsync(default, ToolCommand("stdout", "hello"), CancellationToken.None);
        var payload = AssertProcessOk(result, "hello");
        Assert.Equal(0, payload.ExitCode);
        Assert.Equal("hello", payload.Stdout);
        Assert.Equal(string.Empty, payload.Stderr);
    }

    [Fact]
    public async Task RunProcess_NonZeroExitCodeReturnsProcessResult()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path));

        var result = await handler.HandleAsync(default, ToolCommand("exit", "7"), CancellationToken.None);
        var payload = AssertProcessOk(result, "7");
        Assert.Equal(7, payload.ExitCode);
        Assert.False(payload.TimedOut);
    }

    [Fact]
    public async Task RunProcess_UnknownProcessFails()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path));

        var result = await handler.HandleAsync(default, new RunProcessCommand("missing", []), CancellationToken.None);
        Assert.False(result.Ok);
    }

    [Fact]
    public async Task RunProcess_MissingExecutableFails()
    {
        using var dir = new TempDir();
        var options = BaseOptions(dir.Path) with
        {
            Processes = [new AllowedProcess("tool", Path.Combine(dir.Path, "not-there.exe"))]
        };
        var handler = NewHandler(options);

        var result = await handler.HandleAsync(default, new RunProcessCommand("tool", []), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Contains("Executable not found", result.Error);
    }

    [Fact]
    public async Task RunProcess_UsesWorkingDirectory()
    {
        using var dir = new TempDir();
        var nested = Path.Combine(dir.Path, "nested");
        Directory.CreateDirectory(nested);
        var handler = NewHandler(BaseOptions(dir.Path));

        var result = await handler.HandleAsync(default, ToolCommand("cwd", WorkingDirectory: "nested"), CancellationToken.None);
        var payload = AssertProcessOk(result, "nested");
        Assert.Equal(Path.GetFullPath(nested), payload.Stdout);
    }

    [Fact]
    public async Task RunProcess_PassesArgumentsWithoutShell()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path));

        var result = await handler.HandleAsync(default, ToolCommand("stdout", "a && b | c"), CancellationToken.None);
        var payload = AssertProcessOk(result, "a && b | c");
        Assert.Equal("a && b | c", payload.Stdout);
    }

    [Fact]
    public async Task RunProcess_RejectsStdoutOverCap()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path) with { MaxStdoutBytes = 3 });

        var result = await handler.HandleAsync(default, ToolCommand("stdout", "hello"), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Contains("stdout", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunProcess_RejectsStderrOverCap()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path) with { MaxStderrBytes = 3 });

        var result = await handler.HandleAsync(default, ToolCommand("stderr", "hello"), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Contains("stderr", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunProcess_TimeoutReturnsTimedOutResultOrFailure_AsDocumented()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path) with
        {
            DefaultTimeout = TimeSpan.FromMilliseconds(100),
            MaxTimeout = TimeSpan.FromSeconds(1)
        });

        var result = await handler.HandleAsync(default, ToolCommand("sleep", "1000"), CancellationToken.None);
        var payload = AssertProcessOk(result, "timeout");
        Assert.True(payload.TimedOut);
        Assert.Equal(-1, payload.ExitCode);
    }

    [Fact]
    public async Task RunProcess_CancellationHandledConsistently()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var handler = NewHandler(BaseOptions(dir.Path));
        var result = await handler.HandleAsync(default, ToolCommand("sleep", "1000"), cts.Token);
        Assert.False(result.Ok);
    }

    [Fact]
    public async Task ActuatorHost_RunProcess_CompletesWithProcessResult()
    {
        using var dir = new TempDir();
        var host = new ActuatorHost();
        host.RegisterStandardProcessActuators(BaseOptions(dir.Path));

        await using var owned = host;
        var ctx = NewCtx(host);
        var dispatch = host.Dispatch(ctx, ToolCommand("stdout", "ok"));
        Assert.True(dispatch.Accepted);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (ctx.Agent.InFlightActuations.Count > 0)
        {
            timeout.Token.ThrowIfCancellationRequested(); host.Tick(ctx.World); await Task.Yield();
        }
        EventCursor cursor = default;
        Assert.True(ctx.Agent.Events.TryConsume<ActuationCompleted<ProcessResult>>(ref cursor, null, out var completion));
        Assert.True(completion.Ok); Assert.Equal("ok", completion.Payload!.Stdout);
    }

    [Fact]
    public void ActuatorHost_RunProcessPolicyViolation_CompletesFailure()
    {
        using var dir = new TempDir();
        var host = new ActuatorHost();
        host.RegisterStandardProcessActuators(BaseOptions(dir.Path));

        var dispatch = host.Dispatch(NewCtx(host), new RunProcessCommand("tool", [], WorkingDirectoryRoot: "workspace", WorkingDirectory: "../oops"));
        Assert.False(dispatch.Ok);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("dispose")]
    [InlineData("output-limit")]
    public async Task Pending_processes_are_reaped_on_cancellation_disposal_and_output_limit(string action)
    {
        using var dir = new TempDir();
        await using var host = new ActuatorHost();
        host.RegisterStandardProcessActuators(BaseOptions(dir.Path) with { MaxStdoutBytes = 32 });
        using var cancellation = new CancellationTokenSource();
        var ctx = NewCtx(host, cancellation.Token);
        var pidFile = Path.Combine(dir.Path, "child.pid");
        var command = ToolCommand(action == "output-limit" ? "flood-sleep" : "pid-sleep", pidFile);
        Assert.False(host.Dispatch(ctx, command).Completed);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!File.Exists(pidFile) || new FileInfo(pidFile).Length == 0)
            await Task.Delay(5, deadline.Token);
        var pid = int.Parse(await File.ReadAllTextAsync(pidFile, deadline.Token));
        if (action == "dispose") await host.DisposeAsync();
        else
        {
            if (action == "cancel") cancellation.Cancel();
            while (ctx.Agent.InFlightActuations.Count > 0)
            { deadline.Token.ThrowIfCancellationRequested(); host.Tick(ctx.World); await Task.Yield(); }
            EventCursor cursor = default;
            Assert.True(ctx.Events.TryConsume<ActuationCompleted>(ref cursor, null, out var result));
            Assert.False(result.Ok);
        }
        try { using var child = Process.GetProcessById(pid); Assert.True(child.HasExited); }
        catch (ArgumentException) { /* Reaped before lookup. */ }
    }

    [UnixLinkFact]
    public void Process_working_directory_rejects_links()
    {
        using var dir = new TempDir();
        using var outside = new TempDir();
        Directory.CreateSymbolicLink(Path.Combine(dir.Path, "linked"), outside.Path);
        var resolver = NewResolver(BaseOptions(dir.Path));
        Assert.Throws<UnauthorizedAccessException>(() =>
            resolver.Resolve(ToolCommand("cwd", WorkingDirectory: "linked")));
    }

    [Fact]
    public async Task Output_limit_returns_bounded_prefix_and_explicit_truncation()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path) with { MaxStdoutBytes = 3 });
        var result = await handler.HandleAsync(default, ToolCommand("stdout", "hello"), CancellationToken.None);
        Assert.False(result.Ok);
        var failure = Assert.IsType<ProcessFailure>(result.Payload);
        Assert.Equal("output_limit", failure.Code);
        Assert.Equal("stdout", failure.Stream);
        Assert.Equal("hel", failure.Prefix);
        Assert.True(failure.Truncated);
    }

    [Fact]
    public async Task Host_can_prevent_environment_inheritance()
    {
        using var dir = new TempDir();
        var handler = NewHandler(BaseOptions(dir.Path) with { InheritEnvironment = false });
        var result = await handler.HandleAsync(default, ToolCommand("env", "PATH"), CancellationToken.None);
        Assert.Equal("", AssertProcessOk(result, "environment isolation").Stdout);
    }

    private static ProcessActuationHandler NewHandler(ProcessActuatorOptions options)
        => new(options);

    private static ProcessRequestResolver NewResolver(ProcessActuatorOptions options)
        => new(options);

    private static ProcessActuatorOptions BaseOptions(string rootPath)
        => new()
        {
            Processes = [new AllowedProcess("tool", ToolHostPath())],
            WorkingDirectoryRoots = [new ProcessWorkingDirectoryRoot("workspace", rootPath)]
        };

    private static RunProcessCommand ToolCommand(string action, string? value = null, string? WorkingDirectory = null)
    {
        var args = new List<string> { ToolAssemblyPath(), action };
        if (value is not null)
            args.Add(value);

        return new RunProcessCommand(
            Process: "tool",
            Arguments: args,
            WorkingDirectoryRoot: "workspace",
            WorkingDirectory: WorkingDirectory ?? string.Empty);
    }

    private static string ToolHostPath()
    {
        var hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (IsUsableDotnetHost(hostPath))
            return Path.GetFullPath(hostPath!);

        var fromPath = FindDotnetOnPath();
        if (fromPath is not null)
            return fromPath;

        if (IsUsableDotnetHost(Environment.ProcessPath))
            return Path.GetFullPath(Environment.ProcessPath!);

        throw new InvalidOperationException(
            $"Could not resolve a dotnet host executable path for process tests. DOTNET_HOST_PATH='{hostPath}', Environment.ProcessPath='{Environment.ProcessPath}'.");
    }

    private static string ToolAssemblyPath()
    {
        var location = typeof(ProcessTestToolMarker).Assembly.Location;
        if (!string.IsNullOrWhiteSpace(location) && File.Exists(location) && HasRuntimeConfig(location))
            return location;

        var candidate = FindToolAssemblyInProjectOutput();
        if (candidate is not null)
            return candidate;

        throw new InvalidOperationException(
            $"Process test tool assembly path is unavailable or missing runtimeconfig. Assembly.Location='{location}'.");
    }

    private static string? FindDotnetOnPath()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var fileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "dotnet.exe" : "dotnet";
        foreach (var segment in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(segment, fileName);
            if (IsUsableDotnetHost(candidate))
                return Path.GetFullPath(candidate);
        }

        return null;
    }

    private static bool IsUsableDotnetHost(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        var fileName = Path.GetFileName(path);
        var isDotnetName = string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase);
        if (!isDotnetName)
            return false;

        // Do not probe by spawning `dotnet --info`: this helper is called by many
        // process tests and a host startup issue turned each assertion into a 20 s
        // delay on GitHub-hosted Windows. The tests themselves exercise the host.
        return true;
    }

    private static string? FindToolAssemblyInProjectOutput()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var tfm = CurrentTfm();
        var projectOutput = Path.Combine(repoRoot, "tests", "Dominatus.Actuators.Standard.ProcessTestTool", "bin", "Debug", tfm);
        var assemblyPath = Path.Combine(projectOutput, "Dominatus.Actuators.Standard.ProcessTestTool.dll");
        if (!File.Exists(assemblyPath) || !HasRuntimeConfig(assemblyPath))
            return null;

        return assemblyPath;
    }

    private static bool HasRuntimeConfig(string assemblyPath)
        => File.Exists(Path.ChangeExtension(assemblyPath, ".runtimeconfig.json"));

    private static string CurrentTfm()
    {
#if NET10_0
        return "net10.0";
#elif NET8_0
        return "net8.0";
#else
        throw new InvalidOperationException("Unsupported test target framework for process tests.");
#endif
    }

    private static ProcessResult AssertProcessOk(ActuatorHost.HandlerResult result, string scenario)
    {
        if (result.Ok && result.Payload is ProcessResult payload)
            return payload;

        var hostPath = ToolHostPath();
        var toolAssemblyPath = ToolAssemblyPath();
        var args = $"{toolAssemblyPath} stdout {scenario}";
        var message = $"Process invocation failed. Executable='{hostPath}', helperAssembly='{toolAssemblyPath}', arguments='{args}', workingDirectory='{Environment.CurrentDirectory}', ok='{result.Ok}', error='{result.Error}', payload='{result.Payload?.GetType().Name ?? "null"}'.";
        throw new Xunit.Sdk.XunitException(message);
    }

    private static AiCtx NewCtx(CancellationToken cancellationToken = default)
    {
        var host = new ActuatorHost();
        return NewCtx(host, cancellationToken);
    }

    private static AiCtx NewCtx(ActuatorHost host, CancellationToken cancellationToken = default)
    {
        var world = new AiWorld(host);
        var graph = new HfsmGraph { Root = "Root" };
        graph.Add(new HfsmStateDef { Id = "Root", Node = static _ => Idle() });

        var agent = new AiAgent(new HfsmInstance(graph));
        world.Add(agent);
        return new AiCtx(world, agent, agent.Events, cancellationToken, world.View, world.Mail, world.Actuator, new LiveWorldBb(world.Bb));

        static IEnumerator<AiStep> Idle()
        {
            while (true) yield return Ai.Wait(999f);
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dom-process-tests", Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
