using System.Text.Json;
using Dominatus.Core.Runtime;

namespace Dominatus.Llm.OptFlow;

/// <summary>Host-authored binding for a bounded, explicitly authorized capability.
/// Registration advertises a schema; the host must separately authorize each validated command.
/// Delegates must be fast, nonblocking, and side-effect free.</summary>
public sealed class ConversationTool
{
    private readonly JsonElement _parameters;
    private readonly Func<JsonElement, IActuationCommand?> _bind;
    private readonly Func<IActuationCommand, bool> _authorize;
    private readonly Func<object?, JsonElement> _project;
    private readonly Func<ActuationCompleted, JsonElement>? _projectFailure;

    private ConversationTool(string name, string description, JsonElement parameters,
        Func<JsonElement, IActuationCommand?> bind, Func<IActuationCommand, bool> authorize,
        Func<object?, JsonElement> project, Func<ActuationCompleted, JsonElement>? projectFailure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (name.Length > 64 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
            throw new ArgumentException("Invalid function name.", nameof(name));
        ValidateSchema(parameters);
        Name = name;
        _parameters = parameters.Clone();
        Schema = JsonSerializer.SerializeToElement(new { type = "function", name, description, parameters = _parameters });
        _bind = bind;
        _authorize = authorize;
        _project = project;
        _projectFailure = projectFailure;
    }

    public string Name { get; }
    public JsonElement Schema { get; }

    /// <summary>Only trusted application code registers tools. Use the binder to enforce
    /// capability-specific constraints (null rejects); authorization must independently admit
    /// the resulting typed command. Side-effecting capabilities require reviewed host policy.</summary>
    public static ConversationTool Create<TCommand, TResult>(string name, string description,
        JsonElement parameters, Func<JsonElement, TCommand?> bind,
        Func<TCommand, bool> authorize, Func<TResult, JsonElement> project)
        where TCommand : class, IActuationCommand
        => Create(name, description, parameters, bind, authorize, project, projectFailure: null);

    /// <summary>Optional trusted projection of a typed failure. The outer envelope remains failed;
    /// only sanitized, application-defined failure details should be returned.</summary>
    public static ConversationTool Create<TCommand, TResult>(string name, string description,
        JsonElement parameters, Func<JsonElement, TCommand?> bind,
        Func<TCommand, bool> authorize, Func<TResult, JsonElement> project,
        Func<ActuationCompleted, JsonElement>? projectFailure)
        where TCommand : class, IActuationCommand
    {
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentNullException.ThrowIfNull(authorize);
        ArgumentNullException.ThrowIfNull(project);
        return new(name, description, parameters, args => bind(args), cmd => authorize((TCommand)cmd),
            payload => payload is TResult typed ? project(typed) : throw new InvalidOperationException("Unexpected result type."), projectFailure);
    }

    internal (IActuationCommand? Command, string? Error) Admit(string arguments, Action? validated = null)
    {
        IActuationCommand? cmd;
        try
        {
            using var parsed = JsonDocument.Parse(arguments);
            if (!Matches(parsed.RootElement, _parameters)) return (null, "invalid_arguments");
            cmd = _bind(parsed.RootElement);
            if (cmd is null) return (null, "invalid_arguments");
        }
        catch (Exception) { return (null, "invalid_arguments"); }
        // Optional durable observation after validation, before host authority. A persistence
        // failure must propagate, not be confused with a malformed model argument.
        validated?.Invoke();
        return Authorize(cmd) ? (cmd, null) : (null, "denied");
    }

    internal bool Authorize(IActuationCommand command)
    {
        try { return _authorize(command); }
        catch (Exception) { return false; }
    }

    internal JsonElement Result(ActuationCompleted completion)
    {
        if (!completion.Ok)
        {
            if (_projectFailure is null) return Error("actuation_failed");
            try { return JsonSerializer.SerializeToElement(new { ok = false, error = _projectFailure(completion) }); }
            catch (Exception) { return Error("actuation_failed"); }
        }
        try { return JsonSerializer.SerializeToElement(new { ok = true, result = _project(completion.Payload) }); }
        catch (Exception) { return Error("invalid_result"); }
    }

    internal static JsonElement Error(string code) => JsonSerializer.SerializeToElement(new { ok = false, error = code });

    // Deliberately narrow, honest JSON Schema subset. Fail closed on unsupported
    // keywords instead of advertising constraints that the binder does not enforce.
    private static void ValidateSchema(JsonElement schema)
    {
        static void Invalid() => throw new ArgumentException("Expected a closed, flat object schema with primitive property types.");
        if (schema.ValueKind != JsonValueKind.Object) { Invalid(); return; }
        if (schema.EnumerateObject().Select(x => x.Name).Distinct().Count() != schema.EnumerateObject().Count()
            || schema.EnumerateObject().Any(x => x.Name is not ("type" or "properties" or "required" or "additionalProperties" or "description"))
            || !schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "object"
            || !schema.TryGetProperty("additionalProperties", out var extra) || extra.ValueKind != JsonValueKind.False
            || !schema.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object
            || !schema.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array
            || (schema.TryGetProperty("description", out var description) && description.ValueKind != JsonValueKind.String))
        { Invalid(); return; }
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in props.EnumerateObject())
        {
            if (!keys.Add(prop.Name) || prop.Value.ValueKind != JsonValueKind.Object
                || prop.Value.EnumerateObject().Select(x => x.Name).Distinct().Count() != prop.Value.EnumerateObject().Count()
                || prop.Value.EnumerateObject().Any(x => x.Name is not ("type" or "description"))
                || !prop.Value.TryGetProperty("type", out var kind) || kind.ValueKind != JsonValueKind.String
                || kind.GetString() is not ("string" or "integer" or "number" or "boolean")
                || (prop.Value.TryGetProperty("description", out var d) && d.ValueKind != JsonValueKind.String))
                Invalid();
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in required.EnumerateArray())
            if (item.ValueKind != JsonValueKind.String || !keys.Contains(item.GetString()!) || !seen.Add(item.GetString()!))
                Invalid();
    }

    private static bool Matches(JsonElement arguments, JsonElement schema)
    {
        if (arguments.ValueKind != JsonValueKind.Object) return false;
        var properties = schema.GetProperty("properties");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arg in arguments.EnumerateObject())
        {
            if (!seen.Add(arg.Name) || !properties.TryGetProperty(arg.Name, out var property)) return false;
            var valid = property.GetProperty("type").GetString() switch
            {
                "string" => arg.Value.ValueKind == JsonValueKind.String,
                "boolean" => arg.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "number" => arg.Value.ValueKind == JsonValueKind.Number && arg.Value.TryGetDouble(out var n) && double.IsFinite(n),
                "integer" => arg.Value.ValueKind == JsonValueKind.Number && arg.Value.TryGetInt64(out _),
                _ => false
            };
            if (!valid) return false;
        }
        return schema.GetProperty("required").EnumerateArray().All(x => seen.Contains(x.GetString()!));
    }
}
