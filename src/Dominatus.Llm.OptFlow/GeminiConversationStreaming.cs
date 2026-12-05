using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Dominatus.Llm.OptFlow.NativeConversationStreaming;

namespace Dominatus.Llm.OptFlow;

public sealed partial class GeminiConversationClient
{
    public bool CanStream => Transport is ILlmHttpStreamingTransport &&
        Options.Endpoint.AbsolutePath.EndsWith(":generateContent", StringComparison.Ordinal);

    public Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request,
        Action<LlmStreamDelta> onText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onText);
        ConversationProtocol.Validate(request);
        if (!CanStream) throw new NotSupportedException("Gemini streaming requires a generateContent endpoint and streaming transport.");
        var uri = new UriBuilder(Options.Endpoint);
        uri.Path = uri.Path[..^":generateContent".Length] + ":streamGenerateContent";
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(q => !q.StartsWith("alt=", StringComparison.OrdinalIgnoreCase));
        uri.Query = string.Join("&", query.Append("alt=sse"));
        return Run(Options, Transport, uri.Uri, JsonSerializer.Serialize(Body(request)),
            new() { ["x-goog-api-key"] = Options.ApiKey }, events => Reconstruct(request, events, onText), cancellationToken);
    }

    private async Task<LlmConversationTurn> Reconstruct(LlmConversationRequest request,
        IAsyncEnumerable<SseEvent> events, Action<LlmStreamDelta> report)
    {
        string? responseId = null;
        var parts = new JsonArray();
        var usage = new JsonObject();
        var visible = new StringBuilder();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var idless = new List<JsonObject>();
        bool finished = false;
        await foreach (var frame in events.ConfigureAwait(false))
        {
            var e = frame.Json();
            if (e.TryGetProperty("error", out _) ||
                (e.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out _)))
                throw Invalid("provider_failed");
            if (e.TryGetProperty("responseId", out var id))
            {
                var current = id.GetString(); Require(!string.IsNullOrEmpty(current));
                Require(responseId is null || responseId == current); responseId = current;
            }
            if (e.TryGetProperty("usageMetadata", out var counts))
                foreach (var field in Object(counts)) usage[field.Key] = field.Value?.DeepClone();
            if (!e.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0) continue;
            Require(!finished && candidates.GetArrayLength() == 1);
            var candidate = candidates[0];
            if (candidate.TryGetProperty("index", out var index)) Require(index.GetInt32() == 0);
            if (candidate.TryGetProperty("content", out var content))
            {
                if (content.TryGetProperty("role", out var role)) Require(role.GetString() == "model");
                if (content.TryGetProperty("parts", out var chunk))
                    foreach (var part in chunk.EnumerateArray())
                    {
                        if (part.TryGetProperty("functionCall", out var call))
                        {
                            // streamGenerateContent supplies whole calls (unlike Interactions).
                            // Reject incremental/ambiguous repeats rather than rewrite signed parts.
                            Require(!call.TryGetProperty("partialArgs", out _) && !call.TryGetProperty("willContinue", out _)
                                && call.GetProperty("args").ValueKind == JsonValueKind.Object);
                            Require(ids.Count + idless.Count < 256);
                            if (call.TryGetProperty("id", out var nativeId))
                                Require(!string.IsNullOrWhiteSpace(nativeId.GetString()) && ids.Add(nativeId.GetString()!));
                            else
                            {
                                var native = Object(call);
                                Require(!idless.Any(prior => JsonNode.DeepEquals(prior, native)));
                                idless.Add(native);
                            }
                        }
                        else if (part.TryGetProperty("text", out var text))
                        {
                            if (!part.TryGetProperty("thought", out var thought) || !thought.GetBoolean())
                            {
                                var value = text.GetString() ?? throw Invalid();
                                visible.Append(value); Text(report, value);
                            }
                        }
                        else throw Invalid();
                        parts.Add(Object(part)); // preserve signatures and original part boundaries
                    }
            }
            if (candidate.TryGetProperty("finishReason", out var finish))
            {
                var reason = finish.GetString();
                if (reason is not (null or "" or "FINISH_REASON_UNSPECIFIED"))
                {
                    if (reason == "MAX_TOKENS") throw Invalid("provider_incomplete");
                    if (reason != "STOP") throw Invalid("provider_failed");
                    finished = true;
                }
            }
        }
        if (!finished) throw Invalid("incomplete_stream");
        var root = new JsonObject
        {
            ["responseId"] = responseId ?? "",
            ["usageMetadata"] = usage,
            ["candidates"] = new JsonArray(new JsonObject
            {
                ["finishReason"] = "STOP",
                ["content"] = new JsonObject { ["role"] = "model", ["parts"] = parts }
            })
        };
        return ParseTurn(request, JsonSerializer.SerializeToElement(root)) with { Text = visible.ToString() };
    }
}
