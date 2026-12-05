using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Dominatus.Actuators.Standard;
using Dominatus.Core.Runtime;
using Dominatus.Llm.OptFlow;

internal static class StreamingDemo
{
    public static async Task RunAsync()
    {
        await RunCase(cancel: false);
        await RunCase(cancel: true);
    }

    private static async Task RunCase(bool cancel)
    {
        // Native Claude fixture with a read-only clock tool. Gate the stream between
        // the two input JSON fragments; there is no provider connection or API key.
        const string prefix = """
            data: {"type":"message_start","message":{"id":"r1","role":"assistant","content":[],"usage":{"input_tokens":5}}}

            data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

            data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Checking "}}

            data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"the clock."}}

            data: {"type":"content_block_stop","index":0}

            data: {"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"clock-1","name":"utc","input":{}}}

            data: {"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{"}}

            """;
        const string suffix = """
            data: {"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"}"}}

            data: {"type":"content_block_stop","index":1}

            data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":3}}

            data: {"type":"message_stop"}

            """;
        const string final = """
            data: {"type":"message_start","message":{"id":"r2","role":"assistant","content":[],"usage":{"input_tokens":8}}}

            data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

            data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Clock verified."}}

            data: {"type":"content_block_stop","index":0}

            data: {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":2}}

            data: {"type":"message_stop"}

            """;
        var stream = new GateStream(prefix + "\n" + suffix + "\n", Encoding.UTF8.GetByteCount(prefix + "\n"));
        var transport = new FixtureTransport(stream, final + "\n");
        var client = new AnthropicConversationClient(new("anthropic", "fixture", new("https://example.test/v1/messages"), "fixture-key"), transport);
        await using var host = new ActuatorHost();
        host.RegisterStandardTimeActuators(new FixtureClock());
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{},"required":[],"additionalProperties":false}""");
        int approvals = 0;
        var utc = ConversationTool.Create<GetUtcNowCommand, TimeResult>("utc", "Read simulated UTC", schema.RootElement,
            _ => new(), _ => { approvals++; return true; }, time => JsonSerializer.SerializeToElement(time.Timestamp));
        var session = new ConversationAgent(client, "anthropic", "fixture", "Use the simulated clock.", [utc]);
        var world = new AiWorld(host);
        var agent = session.CreateAgent(host); world.Add(agent);
        session.SubmitObjective("Read the clock.");
        var timer = Stopwatch.StartNew();
        EventCursor cursor = default;
        var visible = new StringBuilder();
        void Tick()
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Streaming fixture timed out.");
            world.Tick(.01f);
            while (agent.Events.TryConsume<LlmStreamChunkAvailable>(ref cursor, null, out var chunk))
            {
                visible.Append(chunk.Text);
                Console.WriteLine($"Provisional: {chunk.Text}");
            }
            Thread.Sleep(1);
        }
        while (visible.ToString() != "Checking the clock." || !stream.Waiting) Tick();
        if (approvals != 0 || session.CallEvents.Count != 0 || session.Transcript.Count != 1)
            throw new InvalidOperationException("Partial tool use became authoritative.");
        if (cancel) session.Cancel(); else stream.Gate.SetResult();
        while (session.State is ConversationExecutionState.AwaitingObjective or ConversationExecutionState.AwaitingModelResponse or ConversationExecutionState.ExecutingTools) Tick();
        if (cancel)
        {
            if (session.State != ConversationExecutionState.Interrupted || approvals != 0 || session.CallEvents.Count != 0 || session.Transcript.Count != 1)
                throw new InvalidOperationException("Cancelled fixture dispatched a tool.");
            while (!stream.Disposed) Tick();
            Console.WriteLine("Interrupted during partial arguments; 0 authorizations, 0 calls, stream disposed.");
        }
        else
        {
            if (session.State != ConversationExecutionState.Completed || approvals != 1 || session.Text != "Clock verified."
                || !session.CallEvents.Any(e => e.CallId == "clock-1" && e.Stage == ConversationCallStage.ResultConsumed)
                || transport.Requests != 2)
                throw new InvalidOperationException("Completed fixture did not correlate its clock result.");
            Console.WriteLine($"Completed: {session.Text} 1 authorization; {session.ToolInvocations} correlated tool result; tokens={session.Tokens}");
        }
    }

    private sealed class GateStream(string data, int gateAt) : MemoryStream(Encoding.UTF8.GetBytes(data))
    {
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Waiting { get; private set; }
        public bool Disposed { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position >= gateAt && !Gate.Task.IsCompleted) { Waiting = true; await Gate.Task.WaitAsync(ct); }
            int count = Position < gateAt ? (int)Math.Min(buffer.Length, gateAt - Position) : buffer.Length;
            return await base.ReadAsync(buffer[..count], ct);
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
    private sealed class FixtureTransport(GateStream first, string final) : ILlmHttpStreamingTransport
    {
        public int Requests { get; private set; }
        public Task<LlmHttpResponse> SendAsync(LlmHttpRequest req, CancellationToken ct) => throw new InvalidOperationException();
        public Task<LlmHttpStreamResponse> SendStreamingAsync(LlmHttpRequest req, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (++Requests == 1) return Task.FromResult(new LlmHttpStreamResponse(200, first));
            using var json = JsonDocument.Parse(req.Body);
            var messages = json.RootElement.GetProperty("messages");
            var result = messages[2].GetProperty("content")[0];
            if (result.GetProperty("tool_use_id").GetString() != "clock-1" ||
                !result.GetProperty("content").GetString()!.Contains("2026-12-03", StringComparison.Ordinal))
                throw new InvalidOperationException("Expected actual correlated clock value.");
            return Task.FromResult(new LlmHttpStreamResponse(200, new MemoryStream(Encoding.UTF8.GetBytes(final))));
        }
    }
}
