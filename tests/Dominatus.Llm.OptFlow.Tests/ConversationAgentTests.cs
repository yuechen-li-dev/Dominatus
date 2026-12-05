using System.Diagnostics;
using System.Text.Json;
using Dominatus.Core;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.OptFlow;

namespace Dominatus.Llm.OptFlow.Tests;

public sealed class ConversationAgentTests
{
    private static JsonElement J(string value)
    {
        using var doc = JsonDocument.Parse(value);
        return doc.RootElement.Clone();
    }

    private static readonly JsonElement Schema = J("""{"type":"object","properties":{"value":{"type":"integer"}},"required":["value"],"additionalProperties":false}""");
    private sealed record Compute(int Value) : IActuationCommand;
    private sealed record Computed(int Value);
    private sealed class ComputeHandler : AsyncActuationHandler<Compute>
    {
        public List<int> Invocations { get; } = [];
        public TaskCompletionSource<bool>? Gate { get; init; }
        public CancellationToken Cancellation { get; private set; }
        public override async ValueTask<ActuatorHost.HandlerResult> HandleAsync(AsyncActuationContext context, Compute command, CancellationToken ct)
        {
            Invocations.Add(command.Value);
            Cancellation = ct;
            if (Gate is not null) await Gate.Task.WaitAsync(ct);
            return command.Value == 0
                ? ActuatorHost.HandlerResult.CompletedFailure("simulated failure")
                : ActuatorHost.HandlerResult.CompletedWithPayload(new Computed(command.Value * 2));
        }
    }

    private static ConversationTool Tool(Func<Compute, bool>? authorize = null) =>
        ConversationTool.Create<Compute, Computed>("compute", "Double a bounded integer", Schema,
            args => args.GetProperty("value").TryGetInt32(out var value) && value is >= 0 and <= 100
                ? new Compute(value) : null,
            authorize ?? (_ => true), result => JsonSerializer.SerializeToElement(result.Value));

    private sealed class ScriptClient(params Func<LlmConversationRequest, CancellationToken, Task<LlmConversationTurn>>[] steps) : ILlmConversationClient
    {
        private readonly Queue<Func<LlmConversationRequest, CancellationToken, Task<LlmConversationTurn>>> _steps = new(steps);
        public List<LlmConversationRequest> Requests { get; } = [];
        public CancellationToken Cancellation { get; private set; }
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            Cancellation = ct;
            return _steps.Dequeue()(request, ct);
        }
    }

    private static Func<LlmConversationRequest, CancellationToken, Task<LlmConversationTurn>> Step(LlmConversationTurn turn) =>
        (_, _) => Task.FromResult(turn);
    private static LlmConversationTurn Done(string text = "Done", int tokens = 1) => new("done",
        [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } })],
        text, [], tokens, tokens);
    private static LlmFunctionCall Call(string id, string args = """{"value":2}""", string name = "compute") => new(id, name, args);
    private static LlmConversationTurn Calls(params LlmFunctionCall[] calls) => new("calls",
        [J("""{"type":"reasoning","encrypted_content":"opaque-native"}"""),
            .. calls.Select(c => JsonSerializer.SerializeToElement(new { type = "function_call", call_id = c.CallId, name = c.Name, arguments = c.Arguments }))],
        "", calls, 2, 3);

    private sealed class Harness : IDisposable
    {
        public ActuatorHost Host { get; } = new();
        public AiWorld World { get; }
        public ConversationAgent Session { get; }
        public ComputeHandler Handler { get; }
        public AiAgent Agent { get; }
        public Harness(ILlmConversationClient client, ConversationLimits? limits = null,
            ConversationTool? tool = null, ComputeHandler? handler = null)
        {
            Handler = handler ?? new();
            Host.Register<Compute>(Handler);
            Session = new(client, "fixture", "model", "Only compute", [tool ?? Tool()], limits);
            Agent = Session.CreateAgent(Host);
            World = new(Host);
            World.Add(Agent);
        }
        public void TickUntil(Func<bool> predicate)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate())
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException($"State {Session.State}, reason {Session.Reason}");
                World.Tick(0.01f);
                Thread.Sleep(1);
            }
        }
        public void Run(string objective = "Calculate")
        {
            Session.SubmitObjective(objective);
            World.Tick(0.01f);
            // SubmitObjective can be waiting in the root's initial WaitUntil.
            World.Tick(0.01f);
            TickUntil(() => Session.State is ConversationExecutionState.Completed or ConversationExecutionState.Interrupted
                or ConversationExecutionState.Failed or ConversationExecutionState.ResourceLimitReached);
        }
        public void Dispose() => Host.Dispose();
    }

    private static JsonElement Result(JsonElement item)
    {
        Assert.Equal("function_call_output", item.GetProperty("type").GetString());
        return J(item.GetProperty("output").GetString()!);
    }
    private static JsonElement[] Results(LlmConversationRequest r) => r.Input.Where(x =>
        x.TryGetProperty("type", out var t) && t.GetString() == "function_call_output").ToArray();

    [Fact]
    public void Objective_and_followup_without_tools_preserve_session_and_instructions()
    {
        var client = new ScriptClient(Step(Done("First")), Step(Done("Second")));
        using var h = new Harness(client);
        Assert.Equal(ConversationExecutionState.AwaitingObjective, h.Session.State);
        h.Run("First question");
        Assert.Equal("First", h.Session.Text);
        h.Run("Follow-up question");
        Assert.Equal(ConversationExecutionState.Completed, h.Session.State);
        Assert.Equal("Second", h.Session.Text);
        Assert.Equal("fixture", h.Session.Provider);
        Assert.Equal("model", h.Session.Model);
        Assert.Equal("Only compute", client.Requests[1].Instructions);
        Assert.Equal(3, client.Requests[1].Input.Count);
        Assert.Equal("First question", client.Requests[1].Input[0].GetProperty("content").GetString());
        Assert.Equal("Follow-up question", client.Requests[1].Input[2].GetProperty("content").GetString());
        Assert.Empty(h.Handler.Invocations);
    }

    [Fact]
    public void Sequential_turns_and_multiple_calls_preserve_native_items_and_correlation()
    {
        var first = Calls(Call("first"), Call("second", """{"value":3}"""));
        var third = Calls(Call("third", """{"value":7}"""));
        var client = new ScriptClient(Step(first), Step(third), Step(Done()));
        using var h = new Harness(client);
        h.Run();
        Assert.Equal(ConversationExecutionState.Completed, h.Session.State);
        Assert.Equal(new[] { 2, 3, 7 }, h.Handler.Invocations);
        Assert.Equal(3, h.Session.ModelTurns);
        Assert.Equal(3, h.Session.ToolInvocations);
        Assert.Equal(12, h.Session.Tokens);
        Assert.Equal(first.Output[0].GetRawText(), client.Requests[1].Input[1].GetRawText());
        Assert.Equal(first.Output[1].GetRawText(), client.Requests[1].Input[2].GetRawText());
        var results = Results(client.Requests[2]);
        Assert.Equal(new[] { "first", "second", "third" }, results.Select(x => x.GetProperty("call_id").GetString()));
        Assert.Equal(new[] { 4, 6, 14 }, results.Select(x => Result(x).GetProperty("result").GetInt32()));
        Assert.Equal(new[] { ConversationCallStage.Admitted, ConversationCallStage.DispatchInitiated, ConversationCallStage.DispatchAccepted, ConversationCallStage.Completed,
            ConversationCallStage.ResultAvailable, ConversationCallStage.ResultConsumed },
            h.Session.CallEvents.Where(e => e.CallId == "first").Select(e => e.Stage));
    }

    [Theory]
    [InlineData("missing", """{"value":2}""", "unknown_tool")]
    [InlineData("compute", "not JSON", "invalid_arguments")]
    [InlineData("compute", """{"value":"2"}""", "invalid_arguments")]
    [InlineData("compute", """{"value":2,"extra":1}""", "invalid_arguments")]
    [InlineData("compute", """{"value":2,"value":3}""", "invalid_arguments")]
    [InlineData("compute", """{}""", "invalid_arguments")]
    [InlineData("compute", """{"value":999}""", "invalid_arguments")]
    public void Rejection_is_correlated_and_never_dispatches(string name, string args, string error)
    {
        var client = new ScriptClient(Step(Calls(Call("denied", args, name))), Step(Done()));
        using var h = new Harness(client);
        h.Run();
        Assert.Equal(ConversationExecutionState.Completed, h.Session.State);
        Assert.Empty(h.Handler.Invocations);
        var result = Assert.Single(Results(client.Requests[1]));
        Assert.Equal("denied", result.GetProperty("call_id").GetString());
        Assert.Equal(error, Result(result).GetProperty("error").GetString());
        Assert.DoesNotContain(h.Session.CallEvents, x => x.Stage == ConversationCallStage.DispatchInitiated);
    }

    [Fact]
    public void Host_authority_and_actuator_policy_are_independent()
    {
        var client = new ScriptClient(Step(Calls(Call("no", """{"value":2}"""), Call("policy", """{"value":3}"""))), Step(Done()));
        using var h = new Harness(client, tool: Tool(command => command.Value == 3));
        h.Host.AddPolicy(Dominatus.Core.Runtime.ActuationPolicies.Predicate((_, command) => command is not Compute));
        h.Run();
        Assert.Equal(ConversationExecutionState.Completed, h.Session.State);
        Assert.Empty(h.Handler.Invocations);
        var results = Results(client.Requests[1]).Select(Result).ToArray();
        Assert.Equal("denied", results[0].GetProperty("error").GetString());
        Assert.Equal("actuation_denied", results[1].GetProperty("error").GetString());
    }

    [Fact]
    public void Ordinary_actuator_failure_is_returned_and_next_turn_can_recover()
    {
        var client = new ScriptClient(Step(Calls(Call("bad", """{"value":0}"""))),
            Step(Calls(Call("retry", """{"value":4}"""))), Step(Done()));
        using var h = new Harness(client);
        h.Run();
        Assert.Equal(ConversationExecutionState.Completed, h.Session.State);
        Assert.Equal(new[] { 0, 4 }, h.Handler.Invocations);
        Assert.Equal("actuation_failed", Result(Assert.Single(Results(client.Requests[1]))).GetProperty("error").GetString());
        Assert.Equal(8, Result(Results(client.Requests[2])[1]).GetProperty("result").GetInt32());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Duplicate_call_identity_never_dispatches_again(bool inSameTurn)
    {
        var client = inSameTurn ? new ScriptClient(Step(Calls(Call("id"), Call("id"))))
            : new ScriptClient(Step(Calls(Call("id"))), Step(Calls(Call("id"))));
        using var h = new Harness(client);
        h.Run();
        Assert.Equal(ConversationExecutionState.Failed, h.Session.State);
        Assert.Equal(inSameTurn ? 0 : 1, h.Handler.Invocations.Count);
        Assert.Throws<InvalidOperationException>(() => h.Session.SubmitObjective("cannot resume invalid history"));
    }

    [Fact]
    public void Duplicate_tool_names_and_unsupported_schema_are_rejected_at_registration()
    {
        Assert.Throws<ArgumentException>(() => new ConversationAgent(new ScriptClient(), "fixture", "model", "", [Tool(), Tool()]));
        Assert.Throws<ArgumentException>(() => ConversationTool.Create<Compute, Computed>("compute", "Compute",
            J("""{"type":"object","properties":{"value":{"type":"integer","minimum":5}},"required":["value"],"additionalProperties":false}"""),
            _ => new Compute(1), _ => true, x => JsonSerializer.SerializeToElement(x)));
    }

    [Fact]
    public void Cancellation_during_model_request_allows_conventional_agent_to_tick()
    {
        var gate = new TaskCompletionSource<LlmConversationTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ScriptClient((_, ct) => gate.Task.WaitAsync(ct));
        using var h = new Harness(client);
        int conventionalTicks = 0;
        IEnumerator<AiStep> Conventional(AiCtx _)
        {
            while (true) { conventionalTicks++; yield return Ai.Until(_ => true); }
        }
        var graph = new HfsmGraph { Root = StateId.Of("conventional") };
        graph.Add(graph.Root, Conventional);
        h.World.Add(new AiAgent(new HfsmInstance(graph)));
        h.Session.SubmitObjective("wait");
        h.TickUntil(() => client.Requests.Count == 1);
        var before = conventionalTicks;
        for (int i = 0; i < 5; i++) h.World.Tick(0.01f);
        Assert.True(conventionalTicks > before);
        Assert.Equal(ConversationExecutionState.AwaitingModelResponse, h.Session.State);
        h.Session.Cancel();
        h.TickUntil(() => h.Session.State == ConversationExecutionState.Interrupted);
        Assert.True(client.Cancellation.IsCancellationRequested);
        Assert.Empty(h.Handler.Invocations);
        Assert.Single(client.Requests);
    }

    [Fact]
    public void Cancel_during_tool_marks_outcome_uncertain_and_blocks_next_call()
    {
        var client = new ScriptClient(Step(Calls(Call("running"), Call("not-started"))));
        var handler = new ComputeHandler { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var h = new Harness(client, handler: handler);
        int conventionalTicks = 0;
        IEnumerator<AiStep> Conventional(AiCtx _)
        {
            while (true) { conventionalTicks++; yield return Ai.Until(_ => true); }
        }
        var graph = new HfsmGraph { Root = StateId.Of("conventional") };
        graph.Add(graph.Root, Conventional);
        h.World.Add(new AiAgent(new HfsmInstance(graph)));
        h.Session.SubmitObjective("wait");
        h.TickUntil(() => handler.Invocations.Count == 1);
        var before = conventionalTicks;
        for (int i = 0; i < 5; i++) h.World.Tick(0.01f);
        Assert.True(conventionalTicks > before);
        Assert.Equal(ConversationExecutionState.ExecutingTools, h.Session.State);
        h.Session.Cancel();
        h.TickUntil(() => h.Session.State == ConversationExecutionState.Interrupted);
        Assert.True(handler.Cancellation.IsCancellationRequested);
        Assert.Single(handler.Invocations);
        Assert.Contains(h.Session.CallEvents, x => x.CallId == "running" && x.Stage == ConversationCallStage.OutcomeUncertain);
        Assert.DoesNotContain(h.Session.CallEvents, x => x.CallId == "not-started");
        Assert.Single(client.Requests);
    }

    [Fact]
    public void Cancel_between_tools_prevents_subsequent_dispatch()
    {
        var client = new ScriptClient(Step(Calls(Call("first"), Call("second"))));
        using var h = new Harness(client);
        h.Session.SubmitObjective("two calls");
        h.TickUntil(() => h.Session.CallEvents.Any(e => e.CallId == "first" && e.Stage == ConversationCallStage.ResultAvailable));
        h.Session.Cancel();
        h.TickUntil(() => h.Session.State == ConversationExecutionState.Interrupted);
        Assert.Single(h.Handler.Invocations);
        Assert.DoesNotContain(h.Session.CallEvents, e => e.Stage == ConversationCallStage.OutcomeUncertain);
    }

    [Theory]
    [InlineData("model_turns")]
    [InlineData("tool_invocations")]
    [InlineData("tokens")]
    public void Resource_limits_prevent_additional_work(string reason)
    {
        var limits = reason switch {
            "model_turns" => new ConversationLimits(MaxModelTurns: 1),
            "tool_invocations" => new ConversationLimits(MaxToolInvocations: 0),
            _ => new ConversationLimits(MaxTokens: 4)
        };
        var client = new ScriptClient(Step(Calls(Call("first"))));
        using var h = new Harness(client, limits);
        h.Run();
        Assert.Equal(ConversationExecutionState.ResourceLimitReached, h.Session.State);
        Assert.Equal(reason, h.Session.Reason);
        Assert.Single(client.Requests);
        Assert.Empty(h.Handler.Invocations);
    }

    [Fact]
    public void Elapsed_limit_cancels_pending_model_without_advancing()
    {
        var gate = new TaskCompletionSource<LlmConversationTurn>();
        var client = new ScriptClient((_, ct) => gate.Task.WaitAsync(ct));
        using var h = new Harness(client, new ConversationLimits(MaxElapsed: TimeSpan.FromMilliseconds(150)));
        h.Run();
        Assert.Equal(ConversationExecutionState.ResourceLimitReached, h.Session.State);
        Assert.Equal("elapsed_time", h.Session.Reason);
        Assert.True(client.Cancellation.IsCancellationRequested);
        Assert.Empty(h.Handler.Invocations);
    }

    [Fact]
    public void Cancel_after_last_result_prevents_next_model_turn()
    {
        var client = new ScriptClient(Step(Calls(Call("first"))));
        using var h = new Harness(client);
        h.Session.SubmitObjective("one call");
        h.TickUntil(() => h.Session.CallEvents.Any(e => e.Stage == ConversationCallStage.ResultAvailable));
        h.Session.Cancel();
        h.TickUntil(() => h.Session.State == ConversationExecutionState.Interrupted);
        Assert.Single(client.Requests);
        Assert.Single(h.Handler.Invocations);
    }

    [Fact]
    public void Cancellation_before_first_request_does_not_invoke_client()
    {
        var client = new ScriptClient();
        using var h = new Harness(client);
        h.Session.SubmitObjective("never start");
        h.Session.Cancel();
        h.TickUntil(() => h.Session.State == ConversationExecutionState.Interrupted);
        Assert.Empty(client.Requests);
        Assert.Empty(h.Handler.Invocations);
    }

    [Fact]
    public void Provider_failure_is_terminal_and_does_not_dispatch()
    {
        var client = new ScriptClient((_, _) => Task.FromException<LlmConversationTurn>(new InvalidOperationException("private fixture error")));
        using var h = new Harness(client);
        h.Run();
        Assert.Equal(ConversationExecutionState.Failed, h.Session.State);
        Assert.Equal("invalid_or_failed_model_turn", h.Session.Reason);
        Assert.Empty(h.Handler.Invocations);
    }

    [Fact]
    public void Duplicate_identity_across_completed_followup_is_still_denied()
    {
        var client = new ScriptClient(Step(Calls(Call("id"))), Step(Done()), Step(Calls(Call("id"))));
        using var h = new Harness(client);
        h.Run();
        Assert.Equal(ConversationExecutionState.Completed, h.Session.State);
        h.Run("followup");
        Assert.Equal(ConversationExecutionState.Failed, h.Session.State);
        Assert.Single(h.Handler.Invocations);
    }

    private sealed class NativeFixtureTransport(params string[] replies) : ILlmHttpTransport
    {
        private readonly Queue<string> _replies = new(replies);
        public List<LlmHttpRequest> Requests { get; } = [];
        public Task<LlmHttpResponse> SendAsync(LlmHttpRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(new LlmHttpResponse(200, _replies.Dequeue()));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_adapter_roundtrip_retains_opaque_items_and_result_order(bool gemini)
    {
        var first = gemini
            ? """{"responseId":"r1","candidates":[{"finishReason":"STOP","content":{"role":"model","parts":[{"functionCall":{"id":"c1","name":"compute","args":{"value":2}},"thoughtSignature":"opaque-gemini"},{"functionCall":{"id":"c2","name":"compute","args":{"value":3}}}]}}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":5}}"""
            : """{"id":"r1","stop_reason":"tool_use","content":[{"type":"thinking","thinking":"fixture","signature":"opaque-claude"},{"type":"tool_use","id":"c1","name":"compute","input":{"value":2}},{"type":"tool_use","id":"c2","name":"compute","input":{"value":3}}],"usage":{"input_tokens":10,"output_tokens":5}}""";
        var final = gemini
            ? """{"responseId":"r2","candidates":[{"finishReason":"STOP","content":{"role":"model","parts":[{"text":"Done"}]}}],"usageMetadata":{"promptTokenCount":15,"candidatesTokenCount":1}}"""
            : """{"id":"r2","stop_reason":"end_turn","content":[{"type":"text","text":"Done"}],"usage":{"input_tokens":15,"output_tokens":1}}""";
        var transport = new NativeFixtureTransport(first, final);
        var provider = gemini ? "gemini" : "anthropic";
        var options = new LlmHttpProviderOptions(provider, "fixture", new("https://example.test"), "fixture-key");
        ILlmConversationClient client = gemini ? new GeminiConversationClient(options, transport)
            : new AnthropicConversationClient(options, transport);
        using var host = new ActuatorHost();
        var handler = new ComputeHandler();
        host.Register<Compute>(handler);
        var session = new ConversationAgent(client, provider, "fixture", "", [Tool()]);
        var world = new AiWorld(host);
        world.Add(session.CreateAgent(host));
        session.SubmitObjective("Calculate");
        for (int i = 0; i < 20; i++) world.Tick(0.01f);
        Assert.Equal(ConversationExecutionState.Completed, session.State);
        Assert.Equal(new[] { 2, 3 }, handler.Invocations);
        Assert.Equal(2, transport.Requests.Count);
        var second = J(transport.Requests[1].Body).GetProperty(gemini ? "contents" : "messages");
        Assert.Equal(session.Transcript[1].GetProperty("message").GetRawText(), second[1].GetRawText());
        var results = second[2].GetProperty(gemini ? "parts" : "content");
        if (gemini)
            Assert.Equal(new[] { "c1", "c2" }, results.EnumerateArray().Select(r => r.GetProperty("functionResponse").GetProperty("id").GetString()));
        else
            Assert.Equal(new[] { "c1", "c2" }, results.EnumerateArray().Select(r => r.GetProperty("tool_use_id").GetString()));
    }

    [Fact]
    public void Asynchronous_model_and_tool_completion_are_observed_by_owner_tick()
    {
        var modelGate = new TaskCompletionSource<LlmConversationTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        var toolGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ScriptClient((_, ct) => modelGate.Task.WaitAsync(ct), Step(Done()));
        var handler = new ComputeHandler { Gate = toolGate };
        using var h = new Harness(client, handler: handler);
        h.Session.SubmitObjective("calculate");
        h.TickUntil(() => client.Requests.Count == 1);
        Assert.Equal(ConversationExecutionState.AwaitingModelResponse, h.Session.State);
        modelGate.SetResult(Calls(Call("async")));
        Assert.Empty(handler.Invocations);
        h.TickUntil(() => handler.Invocations.Count == 1);
        Assert.Equal(ConversationExecutionState.ExecutingTools, h.Session.State);
        Assert.Single(client.Requests);
        Assert.DoesNotContain(h.Session.CallEvents, e => e.Stage == ConversationCallStage.ResultAvailable);
        toolGate.SetResult(true);
        Assert.Single(client.Requests);
        h.TickUntil(() => h.Session.State == ConversationExecutionState.Completed);
        Assert.Equal(4, Result(Assert.Single(Results(client.Requests[1]))).GetProperty("result").GetInt32());
    }

    [Fact]
    public void OpenAi_native_roundtrip_keeps_reasoning_and_function_output()
    {
        const string first = """{"id":"r1","status":"completed","output":[{"type":"reasoning","encrypted_content":"opaque"},{"type":"function_call","call_id":"c1","name":"compute","arguments":"{\"value\":2}"}],"usage":{"input_tokens":10,"output_tokens":5}}""";
        const string final = """{"id":"r2","status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Done"}]}],"usage":{"input_tokens":15,"output_tokens":1}}""";
        var transport = new NativeFixtureTransport(first, final);
        var client = new OpenAiConversationClient(new("openai", "fixture", new("https://example.test"), "fixture-key"), transport);
        using var host = new ActuatorHost();
        var handler = new ComputeHandler();
        host.Register<Compute>(handler);
        var session = new ConversationAgent(client, "openai", "fixture", "", [Tool()]);
        var world = new AiWorld(host);
        world.Add(session.CreateAgent(host));
        session.SubmitObjective("Calculate");
        for (int i = 0; i < 20; i++) world.Tick(0.01f);
        Assert.Equal(ConversationExecutionState.Completed, session.State);
        Assert.Equal(new[] { 2 }, handler.Invocations);
        var sent = J(transport.Requests[1].Body).GetProperty("input");
        Assert.Equal("opaque", sent[1].GetProperty("encrypted_content").GetString());
        // Wire serialization may normalize JSON escaping without changing the native values.
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(session.Transcript[2].GetRawText()),
            System.Text.Json.Nodes.JsonNode.Parse(sent[2].GetRawText())));
        Assert.Equal("c1", sent[3].GetProperty("call_id").GetString());
        Assert.Equal(4, Result(sent[3]).GetProperty("result").GetInt32());
    }
}
