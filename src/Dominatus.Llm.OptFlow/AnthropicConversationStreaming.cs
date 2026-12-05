using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Dominatus.Llm.OptFlow.NativeConversationStreaming;

namespace Dominatus.Llm.OptFlow;

public sealed partial class AnthropicConversationClient
{
    public bool CanStream => Transport is ILlmHttpStreamingTransport;

    public Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request,
        Action<LlmStreamDelta> onText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onText);
        ConversationProtocol.Validate(request);
        return Run(Options, Transport, Options.Endpoint, JsonSerializer.Serialize(Body(request, stream: true)),
            new() { ["x-api-key"] = Options.ApiKey, ["anthropic-version"] = "2023-06-01" },
            events => Reconstruct(request, events, onText), cancellationToken);
    }

    private sealed class Block(JsonElement value)
    {
        internal JsonObject Native { get; } = Object(value);
        internal string Type { get; } = String(value, "type");
        internal StringBuilder Input { get; } = new();
        internal Dictionary<string, StringBuilder> Fields { get; } = [];
        internal bool Closed;
    }

    private async Task<LlmConversationTurn> Reconstruct(LlmConversationRequest request,
        IAsyncEnumerable<SseEvent> events, Action<LlmStreamDelta> report)
    {
        JsonObject? message = null;
        var blocks = new List<Block>();
        bool finalDelta = false;
        await foreach (var frame in events.ConfigureAwait(false))
        {
            var e = frame.Json(); var type = frame.Type(e);
            if (type == "error") throw Invalid("provider_failed");
            if (type == "ping") continue;
            if (type == "message_start")
            {
                Require(message is null);
                var m = e.GetProperty("message");
                Require(String(m, "role") == "assistant" && m.GetProperty("content").GetArrayLength() == 0);
                message = Object(m);
                continue;
            }
            if (message is null) throw Invalid();
            if (type == "message_stop")
            {
                if (!finalDelta || blocks.Any(b => !b.Closed)) throw Invalid("incomplete_stream");
                if (message["stop_reason"]?.GetValue<string>() is "max_tokens" or "pause_turn" or "model_context_window_exceeded")
                    throw Invalid("provider_incomplete");
                message["content"] = new JsonArray(blocks.Select(b => b.Native).ToArray());
                return ParseTurn(request, JsonSerializer.SerializeToElement(message));
            }
            if (type == "message_delta")
            {
                Require(blocks.All(b => b.Closed));
                foreach (var field in Object(e.GetProperty("delta")))
                {
                    Require(field.Key is "stop_reason" or "stop_sequence" or "stop_details" or "container");
                    if (field.Key == "stop_reason" && message["stop_reason"] is not null && field.Value is not null)
                        Require(JsonNode.DeepEquals(message["stop_reason"], field.Value));
                    if (field.Key != "stop_reason" || field.Value is not null)
                        message[field.Key] = field.Value?.DeepClone();
                }
                if (e.TryGetProperty("usage", out var usage))
                {
                    if (message["usage"] is null) message["usage"] = new JsonObject();
                    var cumulative = message["usage"]!.AsObject();
                    foreach (var field in Object(usage)) cumulative[field.Key] = field.Value?.DeepClone();
                }
                finalDelta = true;
                continue;
            }
            Require(!finalDelta);
            int index = e.GetProperty("index").GetInt32();
            if (type == "content_block_start")
            {
                Require(index == blocks.Count && blocks.All(b => b.Closed));
                var block = new Block(e.GetProperty("content_block"));
                Require(block.Type is "text" or "tool_use" or "thinking" or "redacted_thinking");
                if (block.Type == "text") Text(report, block.Native["text"]!.GetValue<string>());
                blocks.Add(block);
                continue;
            }
            Require(index >= 0 && index < blocks.Count);
            var active = blocks[index];
            Require(!active.Closed);
            if (type == "content_block_stop")
            {
                foreach (var (key, value) in active.Fields) active.Native[key] = value.ToString();
                if (active.Type == "tool_use")
                {
                    if (active.Input.Length > 0)
                    {
                        // Anthropic sends an empty input object at start followed by JSON fragments.
                        Require(active.Native["input"] is JsonObject initial && initial.Count == 0);
                        active.Native["input"] = JsonNode.Parse(active.Input.ToString()) as JsonObject ?? throw Invalid();
                    }
                    Require(active.Native["input"] is JsonObject);
                }
                if (active.Type == "thinking")
                    Require(active.Native["signature"] is JsonValue s && !string.IsNullOrEmpty(s.GetValue<string>()));
                active.Closed = true;
                continue;
            }
            Require(type == "content_block_delta");
            var delta = e.GetProperty("delta");
            switch (String(delta, "type"))
            {
                case "text_delta" when active.Type == "text":
                    var text = String(delta, "text");
                    Append(active, "text", text); Text(report, text); break;
                case "input_json_delta" when active.Type == "tool_use":
                    active.Input.Append(String(delta, "partial_json")); break;
                case "thinking_delta" when active.Type == "thinking":
                    Append(active, "thinking", String(delta, "thinking")); break;
                case "signature_delta" when active.Type == "thinking":
                    Append(active, "signature", String(delta, "signature")); break;
                case "citations_delta" when active.Type == "text":
                    if (active.Native["citations"] is null) active.Native["citations"] = new JsonArray();
                    active.Native["citations"]!.AsArray().Add(Object(delta.GetProperty("citation"))); break;
                default: throw Invalid();
            }
        }
        throw Invalid("incomplete_stream");
    }

    private static void Append(Block block, string field, string value)
    {
        if (!block.Fields.TryGetValue(field, out var buffer))
            block.Fields.Add(field, buffer = new StringBuilder(block.Native[field]?.GetValue<string>() ?? ""));
        buffer.Append(value);
    }
}
