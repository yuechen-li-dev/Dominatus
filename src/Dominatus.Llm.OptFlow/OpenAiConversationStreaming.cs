using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Dominatus.Llm.OptFlow.NativeConversationStreaming;

namespace Dominatus.Llm.OptFlow;

public sealed partial class OpenAiConversationClient
{
    public bool CanStream => Transport is ILlmHttpStreamingTransport;

    public Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request,
        Action<LlmStreamDelta> onText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onText);
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxOutputTokens < 1) throw new ArgumentOutOfRangeException(nameof(request.MaxOutputTokens));
        return Run(Options, Transport, Options.Endpoint, Body(request, stream: true),
            new() { ["Authorization"] = "Bearer " + Options.ApiKey },
            events => Reconstruct(request, events, onText), cancellationToken);
    }

    private sealed class Item(JsonElement added)
    {
        internal string Id { get; } = String(added, "id");
        internal string Type { get; } = String(added, "type");
        internal JsonElement Added { get; } = added;
        internal StringBuilder Args { get; } = new(added.TryGetProperty("arguments", out var a) ? a.GetString() : "");
        internal bool HasArgDelta;
        internal bool ArgsDone;
        internal JsonElement? Done;
        internal Dictionary<int, StringBuilder> TextParts { get; } = [];
    }

    private static async Task<LlmConversationTurn> Reconstruct(LlmConversationRequest request,
        IAsyncEnumerable<SseEvent> events, Action<LlmStreamDelta> report)
    {
        string? responseId = null;
        var items = new List<Item>();
        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        int sequence = -1;
        await foreach (var frame in events.ConfigureAwait(false))
        {
            if (frame.Data == "[DONE]") throw Invalid("incomplete_stream");
            var e = frame.Json();
            string type = frame.Type(e);
            if (e.TryGetProperty("sequence_number", out var seq))
            {
                int next = seq.GetInt32(); Require(next > sequence); sequence = next;
            }
            if (type == "response.incomplete") throw Invalid("provider_incomplete");
            if (type is "response.failed" or "error") throw Invalid("provider_failed");
            if (type == "response.created")
            {
                Require(responseId is null);
                responseId = String(e.GetProperty("response"), "id");
                Require(responseId.Length != 0);
                continue;
            }
            Require(responseId is not null);
            if (type == "response.in_progress")
            {
                Require(String(e.GetProperty("response"), "id") == responseId);
                continue;
            }
            if (type == "response.output_item.added")
            {
                Require(e.GetProperty("output_index").GetInt32() == items.Count);
                var item = new Item(e.GetProperty("item"));
                Require(item.Type is "message" or "function_call" or "reasoning");
                Require(item.Id.Length > 0 && itemIds.Add(item.Id));
                items.Add(item);
                continue;
            }
            if (type == "response.completed")
            {
                var response = e.GetProperty("response");
                Require(String(response, "id") == responseId && String(response, "status") == "completed");
                var output = response.GetProperty("output");
                Require(output.GetArrayLength() == items.Count && items.Count > 0);
                var native = new JsonArray();
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Done is not { } done) throw Invalid("incomplete_stream");
                    Require(String(output[i], "id") == items[i].Id && String(output[i], "type") == items[i].Type);
                    // Reasoning encrypted content is authoritative on output_item.done.
                    // Cross-check messages and calls; retain the whole final item unchanged.
                    if (items[i].Type != "reasoning")
                        Require(JsonNode.DeepEquals(Object(output[i]), Object(done)));
                    native.Add(Object(done));
                }
                var root = Object(response);
                root["output"] = native;
                return ParseTurn(request, JsonSerializer.SerializeToElement(root));
            }

            if (type is "response.output_item.done" or "response.function_call_arguments.delta"
                or "response.function_call_arguments.done" or "response.output_text.delta" or "response.output_text.done"
                or "response.refusal.delta" or "response.refusal.done" or "response.content_part.added" or "response.content_part.done")
            {
                int index = e.GetProperty("output_index").GetInt32();
                Require(index >= 0 && index < items.Count);
                var item = items[index];
                Require(item.Done is null);
                if (e.TryGetProperty("item_id", out var id)) Require(id.GetString() == item.Id);
                if (type == "response.output_item.done")
                {
                    var done = e.GetProperty("item");
                    Require(String(done, "id") == item.Id && String(done, "type") == item.Type);
                    if (done.TryGetProperty("status", out var status)) Require(status.GetString() == "completed");
                    if (item.Type == "function_call")
                    {
                        Require(String(done, "call_id") == String(item.Added, "call_id")
                            && String(done, "name") == String(item.Added, "name")
                            && item.ArgsDone && String(done, "arguments") == item.Args.ToString());
                    }
                    if (item.Type == "message")
                        foreach (var (partIndex, buffer) in item.TextParts)
                        {
                            var parts = done.GetProperty("content");
                            Require(partIndex >= 0 && partIndex < parts.GetArrayLength());
                            var part = parts[partIndex];
                            Require(String(part, String(part, "type") == "refusal" ? "refusal" : "text") == buffer.ToString());
                        }
                    item.Done = done.Clone();
                }
                else if (type.StartsWith("response.function_call_arguments.", StringComparison.Ordinal))
                {
                    Require(item.Type == "function_call" && !item.ArgsDone);
                    if (type.EndsWith(".delta", StringComparison.Ordinal))
                    { item.Args.Append(String(e, "delta")); item.HasArgDelta = true; }
                    else
                    {
                        if (e.TryGetProperty("name", out var toolName)) Require(toolName.GetString() == String(item.Added, "name"));
                        var final = String(e, "arguments");
                        if (item.HasArgDelta || item.Args.Length != 0) Require(final == item.Args.ToString());
                        else item.Args.Append(final);
                        item.ArgsDone = true;
                    }
                }
                else if (type is "response.output_text.delta" or "response.refusal.delta" or "response.content_part.added")
                {
                    // Reasoning content is never a presentation delta.
                    if (item.Type == "reasoning") continue;
                    Require(item.Type == "message");
                    int partIndex = e.GetProperty("content_index").GetInt32(); Require(partIndex >= 0);
                    string delta;
                    if (type == "response.content_part.added")
                    {
                        var part = e.GetProperty("part");
                        var partType = String(part, "type");
                        Require(partType is "output_text" or "refusal");
                        delta = String(part, partType == "refusal" ? "refusal" : "text");
                    }
                    else delta = String(e, "delta");
                    if (!item.TextParts.TryGetValue(partIndex, out var buffer))
                        item.TextParts.Add(partIndex, buffer = new StringBuilder());
                    buffer.Append(delta);
                    Text(report, delta);
                }
                else if (item.Type == "message" && type is "response.output_text.done" or "response.refusal.done" or "response.content_part.done")
                {
                    int partIndex = e.GetProperty("content_index").GetInt32();
                    Require(partIndex >= 0);
                    if (item.TextParts.TryGetValue(partIndex, out var buffer))
                    {
                        var value = type == "response.content_part.done" ? e.GetProperty("part") : e;
                        var key = type == "response.refusal.done" || (type == "response.content_part.done" && String(value, "type") == "refusal") ? "refusal" : "text";
                        Require(String(value, key) == buffer.ToString());
                    }
                }
                // Text/content-part done are subordinate to the authoritative item.done.
                continue;
            }
            // Known presentation-only reasoning/annotation events are not executable
            // and are not exposed as assistant text. Unknown protocol events fail closed.
            if (type.StartsWith("response.reasoning_", StringComparison.Ordinal)
                || type == "response.output_text.annotation.added") continue;
            throw Invalid();
        }
        throw Invalid("incomplete_stream");
    }
}
