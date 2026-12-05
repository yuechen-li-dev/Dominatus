using System.Text.Json;

namespace Dominatus.Cli;

// Strict, finite local preferences. Only trusted user/command-line sources can
// select roots, endpoint, profile or capability paths.
internal static class Configuration
{
    private static readonly HashSet<string> Trusted = new("provider model endpoint reasoning max-output context reserve turns tools tokens seconds workspace session-dir file profile agents skill-root skill".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> Project = new("model reasoning max-output context reserve turns tools tokens seconds agents".Split(' '), StringComparer.Ordinal);
    private static readonly Dictionary<string, int> Defaults = new()
    { ["max-output"]=8192, ["context"]=32000, ["reserve"]=1024, ["turns"]=12, ["tools"]=24, ["tokens"]=32768, ["seconds"]=120 };

    public static (Dictionary<string,string> Values, string[] Sources) Merge(Dictionary<string,string> cli)
    {
        var values = new Dictionary<string,string>(StringComparer.Ordinal);
        var sources = new List<string>();
        var userRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(userRoot))
            userRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        string? path = cli.TryGetValue("--config", out var explicitPath) ? Path.GetFullPath(explicitPath) :
            Path.IsPathFullyQualified(userRoot) ? Path.Combine(userRoot, "dominatus", "config.json") : null;
        if (path is not null && (ResourceFiles.Exists(path) || cli.ContainsKey("--config")))
        {
            Load(path, Trusted, values, project: false);
            if (values.TryGetValue("--endpoint", out var endpoint))
            {
                if (!values.TryGetValue("--provider", out var endpointProvider) || !values.TryGetValue("--model", out var endpointModel))
                    throw new CliError("Trusted endpoint requires provider and model in the same configuration.");
                Endpoint(endpointProvider, endpointModel, endpoint);
            }
            sources.Add(path);
        }
        var workspace = Path.GetFullPath(cli.GetValueOrDefault("--workspace") ?? values.GetValueOrDefault("--workspace") ?? Environment.CurrentDirectory);
        if (sources.Count != 0 && Inside(workspace, path!)) throw new CliError("Trusted configuration must be outside the workspace.");
        var local = Path.Combine(workspace, ".dominatus.json");
        if (ResourceFiles.Exists(local))
        {
            Load(local, Project, values, project: true);
            sources.Add(local);
        }
        // A provider override must not accidentally inherit another provider's model/endpoint.
        if (cli.ContainsKey("--fixture") || cli.TryGetValue("--provider", out var provider) && provider != values.GetValueOrDefault("--provider"))
        {
            values.Remove("--model"); values.Remove("--endpoint");
            if (cli.ContainsKey("--fixture")) values.Remove("--provider");
        }
        foreach (var pair in cli) values[pair.Key] = pair.Value;
        return (values, sources.ToArray());
    }

    private static bool Inside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void Load(string path, HashSet<string> allowed, Dictionary<string,string> values, bool project)
    {
        try
        {
            using var doc = JsonDocument.Parse(ResourceFiles.Read(path, 16384));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new CliError("Configuration must be an object.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (!allowed.Contains(property.Name) || !seen.Add(property.Name)) throw new CliError(project ? "Unsupported or duplicate workspace preference." : "Unsupported or duplicate trusted preference.");
                string value;
                if (Defaults.TryGetValue(property.Name, out int fallback))
                {
                    if (!property.Value.TryGetInt32(out int n) || n < (property.Name == "tools" ? 0 : 1) ||
                        n > (property.Name == "max-output" ? 8192 : 1_000_000))
                        throw new CliError("Invalid configuration limit.");
                    if (project && n > int.Parse(values.GetValueOrDefault("--" + property.Name) ?? fallback.ToString()))
                        throw new CliError("Workspace configuration cannot increase trusted limits.");
                    value = n.ToString();
                }
                else if (property.Name == "agents")
                {
                    if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new CliError("agents must be boolean.");
                    value = property.Value.GetBoolean() ? "on" : "off";
                    if (project && value == "on" && values.GetValueOrDefault("--agents") == "off") throw new CliError("Workspace cannot enable disabled instruction discovery.");
                }
                else
                {
                    if (property.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(property.Value.GetString())) throw new CliError("Configuration preference must be nonblank text.");
                    value = property.Value.GetString()!;
                    if (property.Name == "reasoning" && value is not ("low" or "medium" or "high") ||
                        property.Name == "provider" && value is not ("fixture" or "openai" or "anthropic" or "gemini") ||
                        property.Name == "profile" && value is not ("read-only" or "confirm-read" or "fixture-coding"))
                        throw new CliError("Unsupported configuration preference.");
                    if (property.Name is "workspace" or "session-dir" or "skill-root") value = Path.GetFullPath(value, Path.GetDirectoryName(path)!);
                }
                values["--" + property.Name] = value;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
        { throw new CliError("Malformed or unreadable configuration."); }
    }

    public static Uri Endpoint(string provider, string model, string? configured)
    {
        var standard = provider switch
        {
            "openai" => "https://api.openai.com/v1/responses",
            "anthropic" => "https://api.anthropic.com/v1/messages",
            "gemini" => $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent",
            _ => throw new CliError("Fixture has no provider endpoint.")
        };
        var expected = new Uri(standard);
        if (configured is null) return expected;
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != expected.Host ||
            !uri.IsDefaultPort || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || provider == "gemini" && uri.AbsolutePath != expected.AbsolutePath)
            throw new CliError("Endpoint must use the selected provider's official HTTPS origin without credentials, query or fragment.");
        return uri;
    }
}
