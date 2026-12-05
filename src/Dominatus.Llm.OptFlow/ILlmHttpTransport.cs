namespace Dominatus.Llm.OptFlow;

public interface ILlmHttpTransport
{
    Task<LlmHttpResponse> SendAsync(
        LlmHttpRequest request,
        CancellationToken cancellationToken);
}

public sealed record LlmHttpRequest(
    HttpMethod Method,
    Uri Uri,
    IReadOnlyDictionary<string, string> Headers,
    string Body);

public sealed record LlmHttpResponse(
    int StatusCode,
    string Body,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>Optional incremental HTTP transport. The caller owns and disposes the response.</summary>
public interface ILlmHttpStreamingTransport : ILlmHttpTransport
{
    Task<LlmHttpStreamResponse> SendStreamingAsync(LlmHttpRequest request, CancellationToken cancellationToken);
}

public sealed class LlmHttpStreamResponse(int statusCode, Stream body, IDisposable? owner = null,
    string? mediaType = null) : IAsyncDisposable
{
    public int StatusCode { get; } = statusCode;
    public Stream Body { get; } = body ?? throw new ArgumentNullException(nameof(body));
    public string? MediaType { get; } = mediaType;
    public async ValueTask DisposeAsync()
    {
        try { await Body.DisposeAsync().ConfigureAwait(false); }
        finally { owner?.Dispose(); }
    }
}
