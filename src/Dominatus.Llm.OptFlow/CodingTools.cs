using System.Collections.ObjectModel;
using System.Text.Json;
using Dominatus.Actuators.Standard;
using Dominatus.Core.Runtime;

namespace Dominatus.Llm.OptFlow;

[Flags]
public enum CodingToolKinds { Read = 1, Write = 2, Edit = 4, Shell = 8 }

/// <summary>Host composition only. No command parsing, executable lookup, model-defined
/// environment, or model-defined process arguments. Shell selects a fixed, reviewed operation
/// by name and is denied unless the host separately authorizes that exact invocation.</summary>
public static class CodingTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<ConversationTool> Create(string workspaceRoot,
        Func<IActuationCommand, bool> authorize, CodingToolKinds enabled = CodingToolKinds.Read,
        IReadOnlyDictionary<string, RunProcessCommand>? approvedOperations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentNullException.ThrowIfNull(authorize);
        if ((enabled & ~(CodingToolKinds.Read | CodingToolKinds.Write | CodingToolKinds.Edit | CodingToolKinds.Shell)) != 0)
            throw new ArgumentOutOfRangeException(nameof(enabled));

        var catalog = new List<ConversationTool>();
        if (enabled.HasFlag(CodingToolKinds.Read))
            catalog.Add(ConversationTool.Create<ReadTextFileRangeCommand, FileReadRangeResult>(
                "read", "Read bounded text from the configured workspace, using one-based lines.",
                Schema("""{"path":{"type":"string"},"start_line":{"type":"integer"},"max_lines":{"type":"integer"}}""", "path"),
                args => new(workspaceRoot, Text(args, "path"), Int(args, "start_line") ?? 1, Int(args, "max_lines")),
                cmd => authorize(cmd), Project, FileError));
        if (enabled.HasFlag(CodingToolKinds.Write))
            catalog.Add(ConversationTool.Create<WriteTextFileCommand, FileWriteResult>(
                "write", "Create or replace UTF-8 text in the configured workspace. Overwrite must be explicit.",
                Schema("""{"path":{"type":"string"},"text":{"type":"string"},"overwrite":{"type":"boolean"}}""", "path", "text", "overwrite"),
                args => new(workspaceRoot, Text(args, "path"), Text(args, "text"), args.GetProperty("overwrite").GetBoolean()),
                cmd => authorize(cmd), Project, FileError));
        if (enabled.HasFlag(CodingToolKinds.Edit))
            catalog.Add(ConversationTool.Create<EditTextFileCommand, FileEditResult>(
                "edit", "Replace exactly one literal fragment in the workspace. Supply the read revision to reject stale content.",
                Schema("""{"path":{"type":"string"},"original":{"type":"string"},"replacement":{"type":"string"},"expected_revision":{"type":"string"}}""",
                    "path", "original", "replacement"),
                args => new(workspaceRoot, Text(args, "path"), Text(args, "original"), Text(args, "replacement"),
                    args.TryGetProperty("expected_revision", out var rev) ? rev.GetString() : null),
                cmd => authorize(cmd), Project, FileError));
        if (enabled.HasFlag(CodingToolKinds.Shell))
        {
            if (approvedOperations is null || approvedOperations.Count == 0)
                throw new ArgumentException("Shell requires host-defined fixed operations.", nameof(approvedOperations));
            var operations = approvedOperations.ToDictionary(pair => pair.Key, pair => Freeze(pair.Value), StringComparer.Ordinal);
            if (operations.Keys.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Operation names must not be blank.", nameof(approvedOperations));
            catalog.Add(ConversationTool.Create<RunProcessCommand, ProcessResult>(
                "shell", "Request a fixed host-approved development operation by name; no shell text or arguments. Available: "
                    + string.Join(", ", operations.Keys.Order(StringComparer.Ordinal)),
                Schema("""{"operation":{"type":"string"}}""", "operation"),
                args => operations.GetValueOrDefault(Text(args, "operation")),
                cmd => authorize(cmd),
                result => Project(new { status = result.TimedOut ? "timeout" : result.ExitCode == 0 ? "success" : "process_failed",
                    result.ExitCode, result.TimedOut, result.Stdout, result.Stderr }), ProcessError));
        }
        return catalog.AsReadOnly();
    }

    private static RunProcessCommand Freeze(RunProcessCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command with
        {
            Arguments = Array.AsReadOnly(command.Arguments.ToArray()),
            Environment = command.Environment is null ? null : new ReadOnlyDictionary<string, string>(
                command.Environment.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase))
        };
    }

    private static string Text(JsonElement args, string name) => args.GetProperty(name).GetString()!;
    private static int? Int(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) ? value.GetInt32() : null;
    private static JsonElement Schema(string properties, params string[] required)
    {
        using var doc = JsonDocument.Parse(properties);
        return Project(new { type = "object", properties = doc.RootElement, required, additionalProperties = false });
    }
    private static JsonElement Project<T>(T value) => JsonSerializer.SerializeToElement(value, Json);
    private static JsonElement FileError(ActuationCompleted completion) =>
        Project(completion.Payload as FileOperationFailure ?? new("file_io_failed"));
    private static JsonElement ProcessError(ActuationCompleted completion) =>
        Project(completion.Payload as ProcessFailure ?? new("process_failed"));
}
