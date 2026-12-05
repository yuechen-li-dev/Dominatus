using System.Diagnostics;
using System.Text.Json;
using Ariadne.OptFlow;
using Ariadne.OptFlow.Presentation;
using Dominatus.Core;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.Llm.OptFlow;
using Dominatus.OptFlow;

internal static class ExtensionDemo
{
    // Independent, pure unit conversion, with no filesystem/process/network effect.
    private sealed record Millimeters(int Centimeters) : IActuationCommand;
    private sealed class Handler : IActuationHandler<Millimeters>
    {
        public int Calls { get; private set; }
        public ActuatorHost.HandlerResult Handle(ActuatorHost host, AiCtx ctx, ActuationId id, Millimeters command)
        { Calls++; return ActuatorHost.HandlerResult.CompletedWithPayload(checked(command.Centimeters * 10)); }
    }
    private sealed class Bounds : IActuationPolicy
    {
        public ActuationPolicyDecision Evaluate(AiCtx ctx, IActuationCommand command) =>
            command is Millimeters m && m.Centimeters is < 0 or > 100
                ? ActuationPolicyDecision.Deny("fixture bound") : ActuationPolicyDecision.Allow();
    }

    public static void Run()
    {
        using var host = new ActuatorHost();
        var handler = new Handler();
        host.Register<Millimeters>(handler);
        host.AddPolicy(new Bounds());
        var world = new AiWorld(host);
        bool conventional = false;
        IEnumerator<AiStep> Conventional(AiCtx ctx)
        {
            var valid = ctx.Act.Dispatch(ctx, new Millimeters(25));
            var denied = ctx.Act.Dispatch(ctx, new Millimeters(150));
            conventional = valid.Ok && valid.Payload is int result && result == 250 && !denied.Accepted;
            yield return Ai.Steady();
        }
        var graph = new HfsmGraph { Root = StateId.Of("conversion") };
        graph.Add(graph.Root, Conventional); world.Add(new AiAgent(new HfsmInstance(graph)));
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"centimeters":{"type":"integer"}},"required":["centimeters"],"additionalProperties":false}""");
        var tool = ConversationTool.Create<Millimeters, int>("millimeters", "Convert bounded centimeters to millimeters", schema.RootElement,
            args => new(args.GetProperty("centimeters").GetInt32()), command => command.Centimeters is >= 0 and <= 200,
            value => JsonSerializer.SerializeToElement(value));
        var client = new Fixture();
        var agent = new ConversationAgent(client, "fixture", "units", "Simulated conversion only.", [tool]);
        var runtime = agent.CreateAgent(host); world.Add(runtime);
        var interaction = new ConversationInteraction(agent, runtime, new HumanInteraction());
        interaction.Inputs.Submit("Convert centimeters.");
        var timer = Stopwatch.StartNew();
        bool presented = false;
        while (agent.State != ConversationExecutionState.Completed)
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException();
            interaction.Pump(); world.Tick(.01f);
            foreach (var e in interaction.Poll())
                if (e is ToolPresentation { Stage: "ResultAvailable" }) presented = true;
            Thread.Sleep(1);
        }
        if (!conventional || handler.Calls != 2 || !client.Correlated || !presented)
            throw new InvalidOperationException("Shared actuator qualification failed.");
        Console.WriteLine("Extension: conventional and LLM conversion 25 cm = 250 mm; invalid/host/core-denied calls blocked; correlated Ariadne results; 2 handler calls total.");
    }

    private sealed class Fixture : ILlmConversationClient
    {
        public bool Correlated { get; private set; }
        public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken ct)
        {
            var results = request.Input.Where(i => i.TryGetProperty("type", out var type) && type.GetString() == "function_call_output").ToArray();
            if (results.Length == 0)
            {
                var calls = new LlmFunctionCall[] { new("valid", "millimeters", """{"centimeters":25}"""),
                    new("schema", "millimeters", """{"centimeters":"bad"}"""), new("host", "millimeters", """{"centimeters":250}"""),
                    new("core", "millimeters", """{"centimeters":150}""") };
                return Task.FromResult(new LlmConversationTurn("proposed", calls.Select(c => JsonSerializer.SerializeToElement(new
                    { type = "function_call", call_id = c.CallId, name = c.Name, arguments = c.Arguments })).ToArray(), "", calls, 1, 1));
            }
            var expected = new[] { "valid", "schema", "host", "core" };
            Correlated = results.Select(i => i.GetProperty("call_id").GetString()).SequenceEqual(expected);
            for (int i = 0; i < results.Length; i++)
            {
                using var value = JsonDocument.Parse(results[i].GetProperty("output").GetString()!);
                Correlated &= value.RootElement.GetProperty("ok").GetBoolean() == (i == 0);
                if (i == 0) Correlated &= value.RootElement.GetProperty("result").GetInt32() == 250;
            }
            const string text = "250 mm";
            return Task.FromResult(new LlmConversationTurn("done", [JsonSerializer.SerializeToElement(new
                { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } })], text, [], 1, 1));
        }
    }
}
