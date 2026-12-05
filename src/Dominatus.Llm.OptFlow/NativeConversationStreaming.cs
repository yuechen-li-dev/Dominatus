using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dominatus.Llm.OptFlow;

/// <summary>Text increments are provisional. Only a successfully returned, validated
/// native turn is authoritative; tool discovery/argument reconstruction stays inside adapters.</summary>
public interface ILlmStreamingConversationClient : ILlmConversationClient
{
    bool CanStream { get; }
    Task<LlmConversationTurn> RespondStreamingAsync(LlmConversationRequest request,
        Action<LlmStreamDelta> onText, CancellationToken cancellationToken);
}

public sealed class LlmConversationStreamException(string code) : InvalidOperationException($"Conversation stream failed: {code}.")
{
    public string Code { get; } = code;
}

/// <summary>Owner-tick lifecycle events. Text chunks use the existing LlmStreamChunkAvailable.
/// Completed carries committed text and provider usage when reported.</summary>
public sealed record LlmConversationResponseEvent(string StreamId, LlmStreamStatus Status,
    string? Text = null, int? InputTokens = null, int? OutputTokens = null, string? Reason = null);

internal static class NativeConversationStreaming
{
    internal const int MaxStreamBytes = 8 * 1024 * 1024;
    internal const int MaxEventBytes = 1024 * 1024;
    private const int MaxEvents = 16384;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static LlmConversationStreamException Invalid(string code = "invalid_stream") => new(code);
    internal static void Require(bool valid) { if (!valid) throw Invalid(); }
    internal static string String(JsonElement value, string key) => value.GetProperty(key).GetString() ?? throw Invalid();
    internal static JsonObject Object(JsonElement value) => JsonNode.Parse(value.GetRawText())!.AsObject();
    internal static void Text(Action<LlmStreamDelta> report, string text)
    { if (text.Length != 0) report(new LlmStreamDelta(text)); }

    internal static async Task<LlmConversationTurn> Run(LlmHttpProviderOptions options, ILlmHttpTransport transport,
        Uri endpoint, string body, Dictionary<string, string> headers,
        Func<IAsyncEnumerable<SseEvent>, Task<LlmConversationTurn>> reconstruct, CancellationToken ct)
    {
        if (transport is not ILlmHttpStreamingTransport streaming) throw new NotSupportedException("The transport does not support streaming.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (options.Timeout is { } timeout) limit.CancelAfter(timeout);
        try
        {
            headers["Content-Type"] = "application/json";
            headers["Accept"] = "text/event-stream";
            await using var response = await streaming.SendStreamingAsync(new(HttpMethod.Post, endpoint, headers, body), limit.Token).ConfigureAwait(false);
            if (response.StatusCode is < 200 or >= 300) throw Invalid($"http_{response.StatusCode}");
            if (response.MediaType is not null && !response.MediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase))
                throw Invalid("unexpected_content_type");
            var turn = await reconstruct(Events(response.Body, limit.Token)).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            Require(turn.InputTokens >= 0 && turn.OutputTokens >= 0);
            return turn;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (limit.IsCancellationRequested) { throw Invalid("timeout"); }
        catch (LlmConversationStreamException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        { throw Invalid("transport_failed"); }
        catch (Exception) { throw Invalid(); } // never expose raw provider bodies/credentials
    }

    internal sealed record SseEvent(string? Name, string Data)
    {
        internal JsonElement Json()
        {
            using var d = JsonDocument.Parse(Data);
            Require(d.RootElement.ValueKind == JsonValueKind.Object);
            return d.RootElement.Clone();
        }
        internal string Type(JsonElement data)
        {
            var type = String(data, "type");
            Require(Name is null or "message" || Name == type);
            return type;
        }
    }

    // Byte-bounded SSE framing: decode whole lines strictly, independent of read boundaries.
    // EOF is not a delimiter; a pending event at EOF is an incomplete frame.
    internal static async IAsyncEnumerable<SseEvent> Events(Stream stream,
        [EnumeratorCancellation] CancellationToken ct)
    {
        byte[] chunk = new byte[8192];
        using var line = new MemoryStream();
        var data = new StringBuilder();
        string? name = null;
        int total = 0, events = 0, eventBytes = 0;
        bool hadData = false, cr = false, firstLine = true;
        while (true)
        {
            int count = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (count == 0) break;
            total += count;
            if (total > MaxStreamBytes) throw Invalid("stream_limit");
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                byte b = chunk[i];
                if (cr) { cr = false; if (b == 10) continue; }
                if (b != 10 && b != 13)
                {
                    if (line.Length >= MaxEventBytes) throw Invalid("stream_limit");
                    line.WriteByte(b);
                    continue;
                }
                cr = b == 13;
                eventBytes += (int)line.Length + 1;
                if (eventBytes > MaxEventBytes) throw Invalid("stream_limit");
                var value = Utf8.GetString(line.GetBuffer(), 0, (int)line.Length);
                line.SetLength(0);
                if (firstLine) { value = value.TrimStart('\uFEFF'); firstLine = false; }
                if (value.Length == 0)
                {
                    if (hadData)
                    {
                        if (++events > MaxEvents) throw Invalid("stream_limit");
                        yield return new SseEvent(name, data.ToString());
                    }
                    data.Clear(); name = null; hadData = false; eventBytes = 0;
                }
                else if (value[0] != ':')
                {
                    int colon = value.IndexOf(':');
                    var field = colon < 0 ? value : value[..colon];
                    var content = colon < 0 ? "" : value[(colon + 1)..];
                    if (content.StartsWith(' ')) content = content[1..];
                    if (field == "data")
                    {
                        if (hadData) data.Append('\n');
                        data.Append(content); hadData = true;
                    }
                    else if (field == "event") name = content;
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        if (line.Length != 0 || hadData) throw Invalid("incomplete_stream");
    }
}
