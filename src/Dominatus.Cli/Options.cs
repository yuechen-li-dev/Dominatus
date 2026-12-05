using Dominatus.Llm.OptFlow;

namespace Dominatus.Cli;

internal sealed record Options(string Command, string Workspace, string Directory, string Provider, string Model,
    string? File, string Profile, string? Prompt, string? Resume, bool Json, ConversationLimits Limits, ConversationContextBudget Budget, string Reasoning, int MaxOutput,
    string? Endpoint, bool Agents, string? SkillRoot, string? Skill, IReadOnlyList<string> ConfigurationSources)
{
    public bool Interactive => Command == "agent" && Prompt is null && !Json;
    public static Options Parse(string[] args)
    {
        var command = args.FirstOrDefault() ?? "--help";
        if (command is not ("agent" or "sessions" or "models" or "--help" or "--version" or "config" or "skills" or "resources"))
            throw new CliError("Unknown command. Use --help.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            var key = args[i];
            if (key is "--json" or "--fixture") { if (!values.TryAdd(key, "true")) throw new CliError("Duplicate flag."); continue; }
            if (key is not ("--workspace" or "--session-dir" or "--provider" or "--model" or "--file" or "--profile" or "--prompt" or "--resume" or "--turns" or "--tools" or "--tokens" or "--seconds" or "--context" or "--reserve" or "--config" or "--endpoint" or "--reasoning" or "--max-output" or "--agents" or "--skill-root" or "--skill")
                || i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal) || !values.TryAdd(key, args[++i])) throw new CliError("Invalid or duplicate option.");
        }
        string[] sources = [];
        if (command is "agent" or "sessions" or "config" or "skills" or "resources")
            (values, sources) = Configuration.Merge(values);
        string? Get(string key) => values.GetValueOrDefault(key);
        int Number(string key, int fallback, int min = 1) => Get(key) is { } v
            ? int.TryParse(v, out var n) && n >= min && n <= 1_000_000 ? n : throw new CliError($"Invalid {key}.") : fallback;
        var fixture = values.ContainsKey("--fixture");
        var provider = fixture ? "fixture" : Get("--provider") ?? "";
        if (fixture && Get("--provider") is not null) throw new CliError("Choose --fixture or --provider.");
        var model = Get("--model") ?? (provider == "fixture" ? "scripted-v1" : "");
        if ((command == "agent" || provider != "") && (provider is not ("fixture" or "openai" or "anthropic" or "gemini") || string.IsNullOrWhiteSpace(model)))
            throw new CliError("Select --fixture or --provider and --model.");
        if (provider == "fixture" && model != "scripted-v1") throw new CliError("Fixture model is scripted-v1.");
        var profile = Get("--profile") ?? "read-only";
        if (profile is not ("read-only" or "confirm-read" or "fixture-coding")) throw new CliError("Unknown capability profile.");
        if (profile == "fixture-coding" && (provider != "fixture" || Get("--file") is not null))
            throw new CliError("fixture-coding is restricted to the fixed credential-free fixture paths.");
        var json = values.ContainsKey("--json");
        if (command != "agent" && (Get("--prompt") is not null || Get("--resume") is not null || json)) throw new CliError("Agent options require agent command.");
        if (command == "agent" && json && Get("--prompt") is null && Get("--resume") is null) throw new CliError("JSON requires --prompt or --resume.");
        var workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Get("--workspace") ?? Environment.CurrentDirectory));
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Get("--session-dir") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dominatus", "sessions")));
        var reserve = Number("--reserve", 1024);
        var budget = Number("--context", 32000);
        if (budget <= reserve) throw new CliError("Context must exceed output reserve.");
        var reasoning = Get("--reasoning") ?? "medium";
        int maxOutput = Number("--max-output", 8192);
        if (reasoning is not ("low" or "medium" or "high") || maxOutput > 8192) throw new CliError("Invalid reasoning or output-token limit.");
        var agents = Get("--agents") ?? "on";
        if (agents is not ("on" or "off")) throw new CliError("--agents must be on or off.");
        string? endpoint = null;
        if (provider is "openai" or "anthropic" or "gemini") endpoint = Configuration.Endpoint(provider, model, Get("--endpoint")).AbsoluteUri;
        else if (Get("--endpoint") is not null) throw new CliError("Endpoint requires a native provider.");
        var skillRoot = Get("--skill-root") is { } root ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) : null;
        if (Get("--skill") is not null && skillRoot is null) throw new CliError("Selecting a skill requires an explicit skill root.");
        return new(command, workspace, directory, provider, model, Get("--file") ?? (provider == "fixture" ? "Fixture.txt" : null),
            profile, Get("--prompt"), Get("--resume"), json,
            new(Number("--turns", 12), Number("--tools", 24, 0), Number("--tokens", 32768), TimeSpan.FromSeconds(Number("--seconds", 120))),
            new(budget, reserve), reasoning, maxOutput, endpoint, agents == "on", skillRoot, Get("--skill"), sources);
    }

    // Reject aliases through existing linked ancestors; also reject session/workspace overlap.
    public void CheckPaths()
    {
        if (!System.IO.Directory.Exists(Workspace)) throw new CliError("Workspace does not exist.");
        static void Check(string path)
        {
            for (var current = new DirectoryInfo(path); current is not null; current = current.Parent)
                if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new CliError("Workspace and session directory must not cross links.");
        }
        Check(Workspace); Check(Directory);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        static string Slash(string p) => Path.EndsInDirectorySeparator(p) ? p : p + Path.DirectorySeparatorChar;
        if (Slash(Directory).StartsWith(Slash(Workspace), comparison) || Slash(Workspace).StartsWith(Slash(Directory), comparison))
            throw new CliError("Session directory must be separate from workspace.");
        if (SkillRoot is { } root && (Slash(root).StartsWith(Slash(Directory), comparison) || Slash(Directory).StartsWith(Slash(root), comparison)))
            throw new CliError("Skill root must be separate from session storage.");
        if (File is { } file && (Path.IsPathRooted(file) || file.Split('/', '\\').Any(p => p is ".." or "." or "") || file.Contains(':')))
            throw new CliError("--file must be one exact workspace-relative path.");
    }
}
internal sealed class CliError(string message) : Exception(message);
