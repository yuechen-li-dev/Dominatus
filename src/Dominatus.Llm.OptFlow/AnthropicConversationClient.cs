using System.Text.Json;

namespace Dominatus.Llm.OptFlow;

/// <summary>Claude Messages tool turns, with complete native thinking/signature preservation.</summary>
public sealed partial class AnthropicConversationClient(LlmHttpProviderOptions options, ILlmHttpTransport transport)
    : LlmHttpTextClientBase(options, transport), ILlmStreamingConversationClient
{
    public async Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken cancellationToken)
    {
        ConversationProtocol.Validate(request);
        var body = Body(request, stream: false);
        using var parsed = await ConversationProtocol.Send(Options, Transport, body,
            new() { ["x-api-key"] = Options.ApiKey, ["anthropic-version"] = "2023-06-01" }, cancellationToken).ConfigureAwait(false);
        return ParseTurn(request, parsed.RootElement);
    }

    private object Body(LlmConversationRequest request, bool stream) => new { model = Options.Model, system = request.Instructions, max_tokens = request.MaxOutputTokens,
            thinking = new { type = "adaptive" }, output_config = new { effort = request.ReasoningEffort }, stream,
            messages = ConversationProtocol.History("anthropic", Options.Model, request.Input),
            tools = request.Tools.Select(t => new { name = t.GetProperty("name"), description = t.TryGetProperty("description", out var d) ? d.GetString() : "",
                input_schema = t.GetProperty("parameters") }).ToArray() };

    private LlmConversationTurn ParseTurn(LlmConversationRequest request, JsonElement root)
    {
        var stop = root.GetProperty("stop_reason").GetString();
        if (stop is not ("end_turn" or "tool_use"))
            throw new InvalidOperationException("Claude did not complete its turn. No tool actions were accepted.");
        var content = root.GetProperty("content");
        var calls = new List<LlmFunctionCall>(); var text = new List<string>();
        foreach (var part in content.EnumerateArray())
        {
            switch (part.GetProperty("type").GetString())
            {
                case "text": text.Add(part.GetProperty("text").GetString()!); break;
                case "tool_use": ConversationProtocol.AddCall(calls, request, part.GetProperty("id").GetString()!, part.GetProperty("name").GetString()!, part.GetProperty("input")); break;
                case "thinking": case "redacted_thinking": break;
                default: throw new InvalidOperationException("Unsupported Claude conversation content.");
            }
        }
        if ((stop == "tool_use") != (calls.Count > 0) || text.Count == 0 && calls.Count == 0)
            throw new InvalidOperationException("Claude returned an inconsistent or empty turn.");
        var message = JsonSerializer.SerializeToElement(new { role = "assistant", content });
        var usage = root.TryGetProperty("usage", out var u) ? u : default;
        int Tokens(string name)
        {
            if (usage.ValueKind != JsonValueKind.Object || !usage.TryGetProperty(name, out var n) || n.ValueKind == JsonValueKind.Null) return 0;
            int count = n.GetInt32();
            if (count < 0) throw new InvalidOperationException("Invalid provider usage.");
            return count;
        }
        return new(root.GetProperty("id").GetString()!, [ConversationProtocol.Envelope("anthropic", Options.Model, message, calls)],
            string.Join("\n", text), calls, checked(Tokens("input_tokens") + Tokens("cache_creation_input_tokens") + Tokens("cache_read_input_tokens")), Tokens("output_tokens"))
        {
            ReportedInputTokens = Has("input_tokens") || Has("cache_creation_input_tokens") || Has("cache_read_input_tokens")
                ? checked(Tokens("input_tokens") + Tokens("cache_creation_input_tokens") + Tokens("cache_read_input_tokens")) : null,
            ReportedOutputTokens = Has("output_tokens") ? Tokens("output_tokens") : null
        };
        bool Has(string name) => usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty(name, out var count) && count.ValueKind == JsonValueKind.Number;
    }
}
