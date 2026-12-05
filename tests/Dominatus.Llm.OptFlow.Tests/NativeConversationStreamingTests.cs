using Ariadne.OptFlow;
using Ariadne.OptFlow.Presentation;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dominatus.Core;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.OptFlow;

namespace Dominatus.Llm.OptFlow.Tests;

public sealed class NativeConversationStreamingTests
{
    // Framing is deliberately independent of JSON/event boundaries and may split UTF-8.
    private sealed class Chunks(string data, int chunkSize = 7, int? gateAt = null) : MemoryStream(Encoding.UTF8.GetBytes(data))
    {
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public bool Waiting { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (gateAt is { } gate && Position >= gate && !Gate.Task.IsCompleted)
            {
                Waiting = true;
                await Gate.Task.WaitAsync(ct);
            }
            int n = Math.Min(buffer.Length, chunkSize);
            if (gateAt is { } at && Position < at) n = (int)Math.Min(n, at - Position);
            return await base.ReadAsync(buffer[..n], ct);
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
    private sealed class Transport(params Chunks[] streams) : ILlmHttpStreamingTransport
    {
        private readonly Queue<Chunks> _streams = new(streams);
        public List<LlmHttpRequest> Requests { get; } = [];
        public Task<LlmHttpResponse> SendAsync(LlmHttpRequest request, CancellationToken ct) => throw new InvalidOperationException("Unexpected nonstreaming request.");
        public Task<LlmHttpStreamResponse> SendStreamingAsync(LlmHttpRequest request, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); Requests.Add(request); return Task.FromResult(new LlmHttpStreamResponse(200, _streams.Dequeue(), mediaType: "text/event-stream")); }
    }

    private static JsonElement J(string text) { using var doc = JsonDocument.Parse(text); return doc.RootElement.Clone(); }
    private static readonly JsonElement Schema = J("""{"type":"object","properties":{"value":{"type":"integer"}},"required":["value"],"additionalProperties":false}""");
    private static LlmConversationRequest Request() => new("Fixture", [J("""{"role":"user","content":"Compute"}""")],
        [JsonSerializer.SerializeToElement(new { type = "function", name = "compute", description = "Compute", parameters = Schema })]);
    private static ILlmStreamingConversationClient Client(string provider, ILlmHttpTransport transport) => provider switch
    {
        "openai" => new OpenAiConversationClient(new("openai", "fixture", new("https://example.test/v1/responses"), "fixture-key"), transport),
        "anthropic" => new AnthropicConversationClient(new("anthropic", "fixture", new("https://example.test/v1/messages"), "fixture-key"), transport),
        _ => new GeminiConversationClient(new("gemini", "fixture", new("https://example.test/v1beta/models/fixture:generateContent?custom=1"), "fixture-key"), transport)
    };
    private static string Frame(object value) => "data: " + JsonSerializer.Serialize(value).Replace("\\uD83C\\uDF31", "🌱", StringComparison.Ordinal) + "\r\n\r\n";
    private static string Raw(string value) => "data: " + value + "\n\n";

    private static (string Prefix, string Tail) OpenAi(bool tools = true, string secondId = "c2", string name = "compute", string args = """{"value":2}""")
    {
        var frames = new StringBuilder();
        void Add(object o) => frames.Append(Frame(o));
        Add(new { type = "response.created", response = new { id = "r1" } });
        var reasoning = new { type = "reasoning", id = "rs", encrypted_content = "opaque-openai", summary = Array.Empty<object>() };
        Add(new { type = "response.output_item.added", output_index = 0, item = new { type = "reasoning", id = "rs" } });
        Add(new { type = "response.reasoning_summary_text.delta", output_index = 0, item_id = "rs", delta = "private" });
        Add(new { type = "response.output_item.done", output_index = 0, item = reasoning });
        Add(new { type = "response.output_item.added", output_index = 1, item = new { type = "message", id = "m" } });
        Add(new { type = "response.content_part.added", output_index = 1, item_id = "m", content_index = 0, part = new { type = "output_text", text = "" } });
        Add(new { type = "response.output_text.delta", output_index = 1, item_id = "m", content_index = 0, delta = "Hi " });
        Add(new { type = "response.output_text.delta", output_index = 1, item_id = "m", content_index = 0, delta = "🌱" });
        var message = new { type = "message", id = "m", role = "assistant", status = "completed",
            content = new[] { new { type = "output_text", text = "Hi 🌱" } } };
        Add(new { type = "response.output_text.done", output_index = 1, item_id = "m", content_index = 0, text = "Hi 🌱" });
        Add(new { type = "response.content_part.done", output_index = 1, item_id = "m", content_index = 0, part = message.content[0] });
        Add(new { type = "response.output_item.done", output_index = 1, item = message });
        var output = new List<object> { new { type = "reasoning", id = "rs", summary = Array.Empty<object>() }, message };
        string prefix = frames.ToString();
        frames.Clear();
        if (tools)
        {
            for (int i = 0; i < 2; i++)
            {
                string callId = i == 0 ? "c1" : secondId;
                string itemId = $"fc{i}";
                string argument = i == 0 ? args : """{"value":3}""";
                var item = new { type = "function_call", id = itemId, call_id = callId, name, arguments = argument, status = "completed" };
                Add(new { type = "response.output_item.added", output_index = i + 2, item = new { type = "function_call", id = itemId, call_id = callId, name, arguments = "" } });
                int split = argument.Length / 2;
                Add(new { type = "response.function_call_arguments.delta", output_index = i + 2, item_id = itemId, delta = argument[..split] });
                if (i == 0) { prefix += frames.ToString(); frames.Clear(); }
                Add(new { type = "response.function_call_arguments.delta", output_index = i + 2, item_id = itemId, delta = argument[split..] });
                Add(new { type = "response.function_call_arguments.done", output_index = i + 2, item_id = itemId, arguments = argument });
                Add(new { type = "response.output_item.done", output_index = i + 2, item });
                output.Add(item);
            }
        }
        Add(new { type = "response.completed", response = new { id = "r1", status = "completed", output, usage = new { input_tokens = 13, output_tokens = 7 } } });
        return (prefix, frames.ToString());
    }

    private static (string Prefix, string Tail) Claude(bool tools = true, string secondId = "c2", string name = "compute", string args = """{"value":2}""")
    {
        var frames = new StringBuilder();
        void Add(object o) => frames.Append(Frame(o));
        Add(new { type = "message_start", message = new { id = "r1", role = "assistant", content = Array.Empty<object>(), usage = new { input_tokens = 10, cache_read_input_tokens = 3, output_tokens = 1 } } });
        Add(new { type = "content_block_start", index = 0, content_block = new { type = "thinking", thinking = "", signature = "" } });
        Add(new { type = "content_block_delta", index = 0, delta = new { type = "thinking_delta", thinking = "hidden" } });
        Add(new { type = "content_block_delta", index = 0, delta = new { type = "signature_delta", signature = "opaque-claude" } });
        Add(new { type = "content_block_stop", index = 0 });
        Add(new { type = "content_block_start", index = 1, content_block = new { type = "redacted_thinking", data = "opaque-redacted" } });
        Add(new { type = "content_block_stop", index = 1 });
        Add(new { type = "content_block_start", index = 2, content_block = new { type = "text", text = "" } });
        Add(new { type = "content_block_delta", index = 2, delta = new { type = "text_delta", text = "Hi " } });
        Add(new { type = "content_block_delta", index = 2, delta = new { type = "text_delta", text = "🌱" } });
        Add(new { type = "content_block_stop", index = 2 });
        string prefix = frames.ToString(); frames.Clear();
        if (tools)
        {
            for (int i = 0; i < 2; i++)
            {
                var argument = i == 0 ? args : """{"value":3}""";
                Add(new { type = "content_block_start", index = i + 3, content_block = new { type = "tool_use", id = i == 0 ? "c1" : secondId, name, input = new { } } });
                int split = argument.Length / 2;
                Add(new { type = "content_block_delta", index = i + 3, delta = new { type = "input_json_delta", partial_json = argument[..split] } });
                if (i == 0) { prefix += frames.ToString(); frames.Clear(); }
                Add(new { type = "content_block_delta", index = i + 3, delta = new { type = "input_json_delta", partial_json = argument[split..] } });
                Add(new { type = "content_block_stop", index = i + 3 });
            }
        }
        Add(new { type = "message_delta", delta = new { stop_reason = tools ? "tool_use" : "end_turn" }, usage = new { output_tokens = 4 } });
        Add(new { type = "message_delta", delta = new { }, usage = new { output_tokens = 7 } });
        Add(new { type = "message_stop" });
        return (prefix, frames.ToString());
    }

    private static (string Prefix, string Tail) Gemini(bool tools = true, string? secondId = null, string name = "compute", string args = """{"value":2}""")
    {
        string Candidate(object part) => Frame(new { responseId = "r1", candidates = new[] { new { index = 0, content = new { role = "model", parts = new[] { part } } } } });
        string prefix = Candidate(new { text = "hidden", thought = true, thoughtSignature = "opaque-thought" })
            + Candidate(new { text = "Hi " }) + Candidate(new { text = "🌱" });
        string tail = "";
        if (tools)
        {
            prefix += Candidate(new { functionCall = new { id = "c1", name, args = J(args) }, thoughtSignature = "opaque-gemini" });
            tail += secondId is null
                ? Candidate(new { functionCall = new { name, args = new { value = 3 } } })
                : Candidate(new { functionCall = new { id = secondId, name, args = new { value = 3 } } });
        }
        tail += Frame(new { responseId = "r1", candidates = new[] { new { index = 0, finishReason = "STOP" } }, usageMetadata = new { promptTokenCount = 13, candidatesTokenCount = 4 } });
        tail += Frame(new { responseId = "r1", usageMetadata = new { promptTokenCount = 13, candidatesTokenCount = 4, thoughtsTokenCount = 3 } });
        return (prefix, tail);
    }

    private static (string Prefix, string Tail) Turn(string provider, bool tools = true, string? secondId = null,
        string name = "compute", string args = """{"value":2}""") => provider switch
    {
        "openai" => OpenAi(tools, secondId ?? "c2", name, args),
        "anthropic" => Claude(tools, secondId ?? "c2", name, args),
        _ => Gemini(tools, secondId, name, args)
    };

    [Theory]
    [InlineData("openai", 1)]
    [InlineData("anthropic", 7)]
    [InlineData("gemini", 8192)]
    public async Task Native_stream_preserves_turns_signatures_usage_and_correlation(string provider, int chunk)
    {
        var (prefix, rest) = Turn(provider);
        // Exercise comments, named SSE events and multiline JSON fields.
        var first = new Chunks(": hello\r\n\r\n" + prefix + rest, chunk);
        var (finalPrefix, finalRest) = Turn(provider, tools: false);
        var second = new Chunks(finalPrefix + finalRest);
        var transport = new Transport(first, second);
        var client = Client(provider, transport);
        Assert.True(client.CanStream);
        var text = new List<string>();
        var request = Request();
        var result = await client.RespondStreamingAsync(request, d => text.Add(d.Text), default);
        Assert.Equal("Hi 🌱", string.Concat(text));
        Assert.Equal("Hi 🌱", result.Text);
        Assert.Equal(13, result.InputTokens); Assert.Equal(7, result.OutputTokens);
        Assert.Equal(13, result.ReportedInputTokens); Assert.Equal(7, result.ReportedOutputTokens);
        Assert.Equal(2, result.Calls.Count);
        Assert.Equal("c1", result.Calls[0].CallId); Assert.NotEqual(result.Calls[0].CallId, result.Calls[1].CallId);
        Assert.Equal(2, J(result.Calls[0].Arguments).GetProperty("value").GetInt32());
        Assert.Equal(3, J(result.Calls[1].Arguments).GetProperty("value").GetInt32());
        var next = request with { Input = request.Input.Concat(result.Output).Concat(result.Calls.Select(c =>
            JsonSerializer.SerializeToElement(new { type = "function_call_output", call_id = c.CallId, output = """{"ok":true}""" }))).ToArray() };
        var final = await client.RespondStreamingAsync(next, _ => { }, default);
        Assert.Empty(final.Calls);
        Assert.True(first.Disposed && second.Disposed);
        Assert.Equal(2, transport.Requests.Count);
        var body = J(transport.Requests[1].Body);
        if (provider == "openai")
        {
            Assert.True(body.GetProperty("stream").GetBoolean());
            var input = body.GetProperty("input");
            Assert.Equal("opaque-openai", input[1].GetProperty("encrypted_content").GetString());
            Assert.Equal("c1", input[5].GetProperty("call_id").GetString());
            Assert.Equal(result.Calls[1].CallId, input[6].GetProperty("call_id").GetString());
        }
        else
        {
            var history = body.GetProperty(provider == "gemini" ? "contents" : "messages");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(result.Output[0].GetProperty("message").GetRawText()), JsonNode.Parse(history[1].GetRawText())));
            if (provider == "gemini")
            {
                Assert.Contains("streamGenerateContent", transport.Requests[0].Uri.AbsolutePath);
                Assert.Contains("alt=sse", transport.Requests[0].Uri.Query); Assert.Contains("custom=1", transport.Requests[0].Uri.Query);
                var parts = history[1].GetProperty("parts");
                Assert.Equal("opaque-gemini", parts[3].GetProperty("thoughtSignature").GetString());
                var response = history[2].GetProperty("parts");
                Assert.Equal("c1", response[0].GetProperty("functionResponse").GetProperty("id").GetString());
                Assert.False(response[1].GetProperty("functionResponse").TryGetProperty("id", out _));
            }
            else
            {
                Assert.True(body.GetProperty("stream").GetBoolean());
                Assert.Equal("opaque-claude", history[1].GetProperty("content")[0].GetProperty("signature").GetString());
                Assert.Equal("opaque-redacted", history[1].GetProperty("content")[1].GetProperty("data").GetString());
                var response = history[2].GetProperty("content");
                Assert.Equal("c1", response[0].GetProperty("tool_use_id").GetString());
                Assert.Equal("c2", response[1].GetProperty("tool_use_id").GetString());
            }
        }
    }

    [Theory]
    [InlineData("openai", "eof")]
    [InlineData("anthropic", "eof")]
    [InlineData("gemini", "eof")]
    [InlineData("openai", "failure")]
    [InlineData("anthropic", "failure")]
    [InlineData("gemini", "failure")]
    [InlineData("openai", "duplicate")]
    [InlineData("anthropic", "duplicate")]
    [InlineData("gemini", "duplicate")]
    [InlineData("openai", "unknown")]
    [InlineData("anthropic", "unknown")]
    [InlineData("gemini", "unknown")]
    [InlineData("openai", "bad_args")]
    [InlineData("anthropic", "bad_args")]
    [InlineData("gemini", "bad_args")]
    [InlineData("openai", "malformed")]
    [InlineData("anthropic", "malformed")]
    [InlineData("gemini", "malformed")]
    public async Task Invalid_or_incomplete_provider_streams_never_return_a_turn(string provider, string defect)
    {
        var (prefix, rest) = Turn(provider, secondId: defect == "duplicate" ? "c1" : null,
            name: defect == "unknown" ? "unregistered" : "compute", args: defect == "bad_args" ? "[]" : """{"value":2}""");
        var data = defect switch
        {
            "eof" => prefix,
            "failure" => prefix + Raw(provider switch
            {
                "openai" => """{"type":"response.failed","response":{"id":"r1"}}""",
                "anthropic" => """{"type":"error","error":{"message":"fixture-key"}}""",
                _ => """{"candidates":[{"finishReason":"SAFETY"}]}"""
            }),
            "malformed" => prefix + Raw("{"),
            _ => prefix + rest
        };
        var stream = new Chunks(data);
        var error = await Assert.ThrowsAsync<LlmConversationStreamException>(() => Client(provider, new Transport(stream)).RespondStreamingAsync(Request(), _ => { }, default));
        Assert.DoesNotContain("fixture-key", error.Message);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Cancellation_while_reading_partial_turn_disposes_response(string provider)
    {
        var (prefix, rest) = Turn(provider);
        var stream = new Chunks(prefix + rest, 8, Encoding.UTF8.GetByteCount(prefix));
        using var cts = new CancellationTokenSource();
        var task = Client(provider, new Transport(stream)).RespondStreamingAsync(Request(), _ => { }, cts.Token);
        await WaitUntil(() => stream.Waiting);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("data: {")]
    public async Task Empty_or_unframed_stream_is_rejected(string data)
    {
        var stream = new Chunks(data);
        await Assert.ThrowsAsync<LlmConversationStreamException>(() => Client("openai", new Transport(stream)).RespondStreamingAsync(Request(), _ => { }, default));
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task Bounded_event_buffer_rejects_oversize_before_json_parsing()
    {
        var stream = new Chunks("data: " + new string('x', 1024 * 1024 + 2), 8192);
        var error = await Assert.ThrowsAsync<LlmConversationStreamException>(() => Client("openai", new Transport(stream)).RespondStreamingAsync(Request(), _ => { }, default));
        Assert.Equal("stream_limit", error.Code);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task Real_http_transport_is_incremental_and_correctly_frames_multiline_data()
    {
        var (prefix, rest) = Claude(tools: false);
        prefix = prefix.Replace("data: {\"type\":\"message_start\",", "event: message_start\r\ndata: {\"type\":\"message_start\",\r\ndata: ");
        var stream = new Chunks(prefix + rest, 9, Encoding.UTF8.GetByteCount(prefix));
        using var http = new HttpClient(new Handler(stream));
        var text = new List<string>();
        var task = Client("anthropic", new HttpClientLlmTransport(http)).RespondStreamingAsync(Request(), d => text.Add(d.Text), default);
        await WaitUntil(() => stream.Waiting || task.IsCompleted);
        Assert.False(task.IsCompleted);
        Assert.Equal("Hi 🌱", string.Concat(text));
        stream.Gate.SetResult();
        var result = await task;
        Assert.Equal("Hi 🌱", result.Text);
        Assert.True(stream.Disposed);
    }

    private sealed class Handler(Chunks stream) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            Assert.Contains(request.Headers.Accept, a => a.MediaType == "text/event-stream");
            var content = new StreamContent(stream);
            content.Headers.ContentType = new("text/event-stream");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private static async Task WaitUntil(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready()) { if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException(); await Task.Delay(1); }
    }

    private sealed record Compute(int Value) : IActuationCommand;
    private sealed class ComputeHandler : IActuationHandler<Compute>
    {
        public List<int> Invocations { get; } = [];
        public ActuatorHost.HandlerResult Handle(ActuatorHost host, AiCtx ctx, ActuationId id, Compute cmd)
        { Invocations.Add(cmd.Value); return ActuatorHost.HandlerResult.CompletedWithPayload(cmd.Value * 2); }
    }
    private static ConversationTool Tool(Func<Compute, bool> authorize) => ConversationTool.Create<Compute, int>(
        "compute", "Compute", Schema, a => new(a.GetProperty("value").GetInt32()), authorize, n => JsonSerializer.SerializeToElement(n));

    private sealed class WorldFixture : IAsyncDisposable
    {
        public ActuatorHost Host { get; } = new();
        public AiWorld World { get; }
        public ConversationAgent Session { get; }
        public AiAgent Agent { get; }
        public ComputeHandler Handler { get; } = new();
        public int ConventionalTicks { get; private set; }
        public WorldFixture(string provider, Transport transport, Func<Compute, bool>? authorize = null, ConversationLimits? limits = null,
            ConversationSession? durable = null)
        {
            Host.Register<Compute>(Handler);
            Session = durable is null
                ? new ConversationAgent(Client(provider, transport), provider, "fixture", "", [Tool(authorize ?? (_ => true))], limits)
                : new ConversationAgent(Client(provider, transport), durable, [Tool(authorize ?? (_ => true))]);
            World = new(Host);
            Agent = Session.CreateAgent(Host); World.Add(Agent);
            var graph = new HfsmGraph { Root = StateId.Of("conventional") };
            graph.Add(graph.Root, Conventional); World.Add(new AiAgent(new HfsmInstance(graph)));
        }
        private IEnumerator<AiStep> Conventional(AiCtx _) { while (true) { ConventionalTicks++; yield return Ai.Until(_ => true); } }
        public void Until(Func<bool> ready)
        {
            var timer = Stopwatch.StartNew();
            while (!ready()) { if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException($"State: {Session.State}"); World.Tick(.01f); Thread.Sleep(1); }
        }
        public bool Terminal => Session.State is ConversationExecutionState.Completed or ConversationExecutionState.Interrupted or ConversationExecutionState.Failed or ConversationExecutionState.ResourceLimitReached;
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Durable_native_stream_turns_reopen_with_unchanged_call_groups(string provider)
    {
        var directory = Path.Combine(Path.GetTempPath(), "dominatus-native-session-" + Guid.NewGuid().ToString("N"));
        try
        {
            string id;
            JsonElement[] original;
            var (prefix, tail) = Turn(provider);
            var (endPrefix, endTail) = Turn(provider, tools: false);
            using (var durable = ConversationSession.Create(directory, "fixture-workspace", provider, "fixture", ""))
            {
                id = durable.Info.Id;
                await using var world = new WorldFixture(provider, new Transport(new Chunks(prefix + tail),
                    new Chunks(endPrefix + endTail)), durable: durable);
                world.Session.SubmitObjective("Compute");
                world.Until(() => world.Terminal);
                Assert.Equal(ConversationExecutionState.Completed, world.Session.State);
                Assert.Equal(new[] { 2, 3 }, world.Handler.Invocations);
                Assert.Equal(40, durable.Info.Tokens);
                Assert.Equal(26, durable.Info.TotalReportedInputTokens);
                Assert.Equal(14, durable.Info.TotalReportedOutputTokens);
                original = durable.Transcript.ToArray();
            }
            using var reopened = ConversationSession.Open(directory, id, "fixture-workspace", provider, "fixture");
            Assert.Equal(original.Select(x => JsonNode.Parse(x.GetRawText())!.ToJsonString()),
                reopened.Transcript.Select(x => JsonNode.Parse(x.GetRawText())!.ToJsonString()));
            var transport = new Transport(new Chunks(endPrefix + endTail));
            await using var resumed = new WorldFixture(provider, transport, authorize: _ => false, durable: reopened);
            resumed.Session.SubmitObjective("Follow up");
            resumed.Until(() => resumed.Terminal && transport.Requests.Count > 0);
            Assert.Equal(ConversationExecutionState.Completed, resumed.Session.State);
            Assert.Empty(resumed.Handler.Invocations);
            Assert.Contains("opaque-", transport.Requests.Single().Body);
            Assert.Equal(39, reopened.Info.TotalReportedInputTokens);
            Assert.Equal(3, reopened.Info.CommittedModelTurns);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Durable_cancelled_native_partial_turn_has_no_historical_operations(string provider)
    {
        var directory = Path.Combine(Path.GetTempPath(), "dominatus-cancel-session-" + Guid.NewGuid().ToString("N"));
        try
        {
            string id;
            var (prefix, tail) = Turn(provider);
            var stream = new Chunks(prefix + tail, 7, Encoding.UTF8.GetByteCount(prefix));
            using (var durable = ConversationSession.Create(directory, "workspace", provider, "fixture", ""))
            {
                id = durable.Info.Id;
                await using var world = new WorldFixture(provider, new Transport(stream), durable: durable);
                world.Session.SubmitObjective("Compute");
                world.Until(() => stream.Waiting);
                world.Session.Cancel();
                world.Until(() => world.Terminal);
                Assert.Equal(ConversationExecutionState.Interrupted, world.Session.State);
                Assert.Empty(world.Handler.Invocations);
                Assert.Empty(durable.CallEvents);
            }
            using var reopened = ConversationSession.Open(directory, id, "workspace", provider, "fixture");
            Assert.Single(reopened.Transcript);
            Assert.Empty(reopened.UncertainOperations);
            Assert.Empty(reopened.CallEvents);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Compacted_native_context_starts_with_valid_user_item_and_preserves_history(string provider)
    {
        var directory = Path.Combine(Path.GetTempPath(), "dominatus-compact-session-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (prefix, tail) = Turn(provider, tools: false);
            var transport = new Transport(new Chunks(prefix + tail), new Chunks(prefix + tail));
            using var durable = ConversationSession.Create(directory, "workspace", provider, "fixture", "",
                budget: new(2400, 200));
            await using var world = new WorldFixture(provider, transport, durable: durable);
            world.Session.SubmitObjective(new string('x', 1700));
            world.Until(() => world.Terminal);
            Assert.Equal(ConversationExecutionState.Completed, world.Session.State);
            world.Session.SubmitObjective(new string('y', 500));
            world.Until(() => world.Terminal && (transport.Requests.Count > 1 || world.Session.State != ConversationExecutionState.Completed));
            Assert.Equal(ConversationExecutionState.Completed, world.Session.State);
            Assert.NotNull(durable.Compaction);
            var body = J(transport.Requests[1].Body);
            var history = body.GetProperty(provider == "openai" ? "input" : provider == "gemini" ? "contents" : "messages");
            Assert.Equal("user", history[0].GetProperty("role").GetString());
            Assert.Contains(new string('y', 500), history[0].GetRawText());
            Assert.Equal(4 + (provider == "openai" ? 2 : 0), durable.Transcript.Count);
            Assert.Contains(durable.Transcript, i => i.GetRawText().Contains("opaque-"));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Native_client_identity_is_checked_before_attachment()
    {
        var directory = Path.Combine(Path.GetTempPath(), "dominatus-identity-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var durable = ConversationSession.Create(directory, "workspace", "openai", "fixture", "");
            Assert.Throws<InvalidOperationException>(() => new ConversationAgent(Client("anthropic", new Transport()), durable, []));
            var wrongModel = new OpenAiConversationClient(new("openai", "different", new("https://example.test"), "fixture-key"), new Transport());
            Assert.Throws<InvalidOperationException>(() => new ConversationAgent(wrongModel, durable, []));
            var envelope = J(File.ReadAllText(Directory.GetFiles(directory, "*.session").Single()));
            Assert.DoesNotContain("fixture-key", Encoding.UTF8.GetString(envelope.GetProperty("Payload").GetBytesFromBase64()));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Configured_resource_packet_preserves_native_tool_history(string provider)
    {
        var directory = Path.Combine(Path.GetTempPath(), "m7-resource-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (prefix, tail) = Turn(provider);
            var (endPrefix, endTail) = Turn(provider, tools: false);
            var stream = new Chunks(prefix + tail, 7, Encoding.UTF8.GetByteCount(prefix));
            var transport = new Transport(stream, new Chunks(endPrefix + endTail));
            using var durable = ConversationSession.Create(directory, "workspace", provider, "fixture", "trusted host restriction",
                budget: new(12000, 200));
            await using var world = new WorldFixture(provider, transport, durable: durable);
            var packet = new Dominatus.Llm.Context.LlmContextPacket("fixture", "query", "RESOURCE_MARKER", ["resource"], [], 15);
            world.Session.ConfigureRequest("low", 128, packet);
            world.Session.SubmitObjective("Compute");
            world.Until(() => stream.Waiting);
            Assert.Throws<InvalidOperationException>(() => world.Session.ConfigureRequest("high", 256));
            stream.Gate.SetResult();
            world.Until(() => world.Terminal);
            Assert.Equal(ConversationExecutionState.Completed, world.Session.State);
            Assert.Equal(new[] { 2, 3 }, world.Handler.Invocations);
            Assert.Equal("Compute", durable.Transcript[0].GetProperty("content").GetString());
            Assert.DoesNotContain(durable.Transcript, item => item.GetRawText().Contains("RESOURCE_MARKER"));
            Assert.Equal(2, transport.Requests.Count);
            foreach (var request in transport.Requests)
            {
                Assert.Contains("RESOURCE_MARKER", request.Body);
                Assert.Contains("trusted host restriction", request.Body);
                Assert.Contains("\"low\"", request.Body);
                var body = J(request.Body);
                int output = provider == "openai" ? body.GetProperty("max_output_tokens").GetInt32() :
                    provider == "anthropic" ? body.GetProperty("max_tokens").GetInt32() :
                    body.GetProperty("generationConfig").GetProperty("maxOutputTokens").GetInt32();
                Assert.Equal(128, output);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Ariadne_steering_preserves_native_tool_groups_and_durable_history(string provider)
    {
        var directory = Path.Combine(Path.GetTempPath(), "m5-native-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (prefix, tail) = Turn(provider);
            var (endPrefix, endTail) = Turn(provider, tools: false);
            var stream = new Chunks(prefix + tail, 7, Encoding.UTF8.GetByteCount(prefix));
            var transport = new Transport(stream, new Chunks(endPrefix + endTail));
            using var durable = ConversationSession.Create(directory, "workspace", provider, "fixture", "");
            await using var world = new WorldFixture(provider, transport, durable: durable);
            var interaction = new ConversationInteraction(world.Session, world.Agent, new HumanInteraction());
            interaction.Inputs.Submit("Compute");
            interaction.Pump();
            world.Until(() => stream.Waiting);
            var steer = interaction.Inputs.Submit("Revise safely", steering: true);
            stream.Gate.SetResult();
            world.Until(() => world.Terminal);
            Assert.Equal(ConversationExecutionState.Completed, world.Session.State);
            Assert.Equal(new[] { 2, 3 }, world.Handler.Invocations);
            Assert.Contains(interaction.Poll().OfType<InputApplied>(), e => e.Id == steer && e.Steering);
            var body = J(transport.Requests[1].Body);
            var history = body.GetProperty(provider == "gemini" ? "contents" : provider == "anthropic" ? "messages" : "input");
            if (provider == "openai")
            {
                Assert.Equal("function_call_output", history[history.GetArrayLength()-2].GetProperty("type").GetString());
                Assert.Equal("Revise safely", history[history.GetArrayLength()-1].GetProperty("content").GetString());
            }
            else
            {
                var user = history[history.GetArrayLength()-1];
                var parts = user.GetProperty(provider == "gemini" ? "parts" : "content");
                Assert.Equal(3, parts.GetArrayLength());
                Assert.Equal("Revise safely", parts[2].GetProperty("text").GetString());
                Assert.True(provider == "gemini" ? parts[0].TryGetProperty("functionResponse", out _)
                    : parts[0].GetProperty("type").GetString() == "tool_result");
            }
            Assert.Equal(world.Session.Transcript.Count, durable.Transcript.Count);
            Assert.Equal(2, world.Session.ModelTurns);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Stream_progress_is_provisional_owner_tick_data_and_completed_tools_are_authorized()
    {
        var (prefix, rest) = Claude();
        var stream = new Chunks(prefix + rest, 8, Encoding.UTF8.GetByteCount(prefix));
        var (finalPrefix, finalRest) = Claude(tools: false);
        var transport = new Transport(stream, new Chunks(finalPrefix + finalRest), new Chunks(finalPrefix + finalRest));
        int approvals = 0;
        await using var f = new WorldFixture("anthropic", transport, cmd => { approvals++; return cmd.Value == 2; });
        f.Session.SubmitObjective("compute");
        EventCursor chunks = default;
        var visible = new StringBuilder();
        f.Until(() =>
        {
            while (f.Agent.Events.TryConsume<LlmStreamChunkAvailable>(ref chunks, null, out var chunk)) visible.Append(chunk.Text);
            return visible.ToString() == "Hi 🌱";
        });
        Assert.Equal(ConversationExecutionState.AwaitingModelResponse, f.Session.State);
        Assert.Single(f.Session.Transcript);
        Assert.Empty(f.Handler.Invocations); Assert.Equal(0, approvals);
        int before = f.ConventionalTicks;
        for (int i = 0; i < 5; i++) f.World.Tick(.01f);
        Assert.True(f.ConventionalTicks > before);
        stream.Gate.SetResult();
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.Completed, f.Session.State);
        Assert.Equal(new[] { 2 }, f.Handler.Invocations); Assert.Equal(2, approvals);
        Assert.Contains(f.Session.CallEvents, e => e.CallId == "c2" && e.Stage == ConversationCallStage.Denied);
        Assert.Equal(40, f.Session.Tokens);
        EventCursor responses = default;
        var states = new List<LlmConversationResponseEvent>();
        while (f.Agent.Events.TryConsume<LlmConversationResponseEvent>(ref responses, null, out var e)) states.Add(e);
        Assert.Equal(new[] { LlmStreamStatus.Streaming, LlmStreamStatus.Completed, LlmStreamStatus.Streaming, LlmStreamStatus.Completed }, states.Select(s => s.Status));
        Assert.Equal(states[0].StreamId, states[1].StreamId);
        Assert.Equal(13, states[1].InputTokens); Assert.Equal(7, states[1].OutputTokens);
        f.Session.SubmitObjective("followup");
        f.Until(() => transport.Requests.Count == 3);
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.Completed, f.Session.State);
        Assert.Contains(f.Session.Transcript, i => i.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && content.GetString() == "followup");
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Interrupted_partial_turn_cannot_dispatch_and_does_not_commit(string provider)
    {
        var (prefix, rest) = Turn(provider);
        var stream = new Chunks(prefix + rest, 7, Encoding.UTF8.GetByteCount(prefix));
        await using var f = new WorldFixture(provider, new Transport(stream));
        f.Session.SubmitObjective("compute");
        f.Until(() => f.Agent.Events.CountForType<LlmStreamChunkAvailable>() > 0 && stream.Waiting);
        f.Session.Cancel();
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.Interrupted, f.Session.State);
        Assert.Empty(f.Handler.Invocations); Assert.Empty(f.Session.CallEvents);
        Assert.Single(f.Session.Transcript);
        EventCursor cursor = default;
        Assert.True(f.Agent.Events.TryConsume<LlmConversationResponseEvent>(ref cursor, e => e.Status == LlmStreamStatus.Cancelled, out _));
        f.Until(() => stream.Disposed);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Failed_stream_cannot_dispatch_and_is_not_retried(string provider)
    {
        var (prefix, _) = Turn(provider);
        var transport = new Transport(new Chunks(prefix));
        await using var f = new WorldFixture(provider, transport);
        f.Session.SubmitObjective("compute");
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.Failed, f.Session.State);
        Assert.Empty(f.Handler.Invocations); Assert.Single(transport.Requests); Assert.Single(f.Session.Transcript);
        EventCursor cursor = default;
        Assert.True(f.Agent.Events.TryConsume<LlmConversationResponseEvent>(ref cursor, e => e.Status == LlmStreamStatus.Failed, out var failed));
        Assert.Equal("incomplete_stream", failed.Reason);
    }

    [Fact]
    public async Task Completed_stream_has_cancellable_boundary_before_first_tool_admission()
    {
        var (prefix, rest) = OpenAi();
        var transport = new Transport(new Chunks(prefix + rest));
        await using var f = new WorldFixture("openai", transport);
        f.Session.SubmitObjective("compute");
        EventCursor cursor = default;
        f.Until(() => f.Agent.Events.TryConsume<LlmConversationResponseEvent>(ref cursor, e => e.Status == LlmStreamStatus.Completed, out _));
        Assert.Empty(f.Handler.Invocations);
        f.Session.Cancel();
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.Interrupted, f.Session.State);
        Assert.Empty(f.Handler.Invocations); Assert.Empty(f.Session.CallEvents);
    }

    [Fact]
    public async Task Provider_reported_budget_exhaustion_prevents_streamed_effects()
    {
        var (prefix, rest) = OpenAi();
        await using var f = new WorldFixture("openai", new Transport(new Chunks(prefix + rest)), limits: new ConversationLimits(MaxTokens: 10));
        f.Session.SubmitObjective("compute");
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.ResourceLimitReached, f.Session.State);
        Assert.Equal("tokens", f.Session.Reason);
        Assert.Equal(20, f.Session.Tokens);
        Assert.Empty(f.Handler.Invocations);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Duplicate_streamed_call_identity_fails_before_any_effect(string provider)
    {
        var (prefix, tail) = Turn(provider, secondId: "c1");
        await using var f = new WorldFixture(provider, new Transport(new Chunks(prefix + tail)));
        f.Session.SubmitObjective("compute");
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.Failed, f.Session.State);
        Assert.Empty(f.Handler.Invocations);
        Assert.Empty(f.Session.CallEvents);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Missing_usage_is_not_reported_as_zero_usage(string provider)
    {
        var (prefix, tail) = Turn(provider, tools: false);
        string data = (prefix + tail).Replace("\"input_tokens\":13,\"output_tokens\":7", "")
            .Replace("\"input_tokens\":10,\"cache_read_input_tokens\":3,\"output_tokens\":1", "")
            .Replace("\"output_tokens\":4", "").Replace("\"output_tokens\":7", "")
            .Replace("\"promptTokenCount\":13,\"candidatesTokenCount\":4,\"thoughtsTokenCount\":3", "")
            .Replace("\"promptTokenCount\":13,\"candidatesTokenCount\":4", "");
        var result = await Client(provider, new Transport(new Chunks(data))).RespondStreamingAsync(Request(), _ => { }, default);
        Assert.Null(result.ReportedInputTokens); Assert.Null(result.ReportedOutputTokens);
        Assert.False(result.UsageReported);
    }

    [Fact]
    public async Task Core_policy_applies_to_completed_streamed_calls()
    {
        var (prefix, tail) = OpenAi();
        var (end, endTail) = OpenAi(tools: false);
        await using var f = new WorldFixture("openai", new Transport(new Chunks(prefix + tail), new Chunks(end + endTail)));
        f.Host.AddPolicy(Dominatus.Core.Runtime.ActuationPolicies.Predicate((_, cmd) => cmd is not Compute));
        f.Session.SubmitObjective("compute");
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.Completed, f.Session.State);
        Assert.Empty(f.Handler.Invocations);
        Assert.Equal(2, f.Session.CallEvents.Count(e => e.Stage == ConversationCallStage.ResultAvailable
            && e.Result!.Value.GetProperty("error").GetString() == "actuation_denied"));
    }

    [Fact]
    public async Task Pending_http_request_observes_cancellation_without_a_turn()
    {
        var handler = new PendingHandler();
        using var http = new HttpClient(handler);
        using var cts = new CancellationTokenSource();
        var task = Client("openai", new HttpClientLlmTransport(http)).RespondStreamingAsync(Request(), _ => { }, cts.Token);
        await handler.Started.Task;
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(handler.Cancelled);
    }

    private sealed class PendingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Started.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); throw new InvalidOperationException(); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
        }
    }

    [Theory]
    [InlineData("openai", "unknown")]
    [InlineData("anthropic", "unknown")]
    [InlineData("gemini", "unknown")]
    [InlineData("openai", "bad_args")]
    [InlineData("anthropic", "bad_args")]
    [InlineData("gemini", "bad_args")]
    [InlineData("openai", "bad_json")]
    [InlineData("anthropic", "bad_json")]
    public async Task Invalid_completed_streamed_tool_calls_are_not_admitted(string provider, string defect)
    {
        var (prefix, tail) = Turn(provider, name: defect == "unknown" ? "unregistered" : "compute",
            args: defect == "bad_args" ? "[]" : defect == "bad_json" ? "{" : """{"value":2}""");
        await using var f = new WorldFixture(provider, new Transport(new Chunks(prefix + tail)));
        f.Session.SubmitObjective("compute");
        f.Until(() => f.Terminal);
        Assert.Equal(ConversationExecutionState.Failed, f.Session.State);
        Assert.Empty(f.Handler.Invocations); Assert.Empty(f.Session.CallEvents);
    }

    [Fact]
    public async Task Gemini_repeated_idless_call_is_rejected_fail_closed()
    {
        const string call = """{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"compute","args":{"value":2}}}]}}]}""";
        var data = Raw(call) + Raw(call) + Raw("""{"candidates":[{"finishReason":"STOP"}]}""");
        await Assert.ThrowsAsync<LlmConversationStreamException>(() =>
            Client("gemini", new Transport(new Chunks(data))).RespondStreamingAsync(Request(), _ => { }, default));
    }

    [Fact]
    public async Task Http_response_is_disposed_on_cancellation_during_read()
    {
        var (prefix, tail) = OpenAi();
        var stream = new Chunks(prefix + tail, 8, Encoding.UTF8.GetByteCount(prefix));
        using var http = new HttpClient(new Handler(stream));
        using var cts = new CancellationTokenSource();
        var task = Client("openai", new HttpClientLlmTransport(http)).RespondStreamingAsync(Request(), _ => { }, cts.Token);
        await WaitUntil(() => stream.Waiting);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(stream.Disposed);
    }
}
