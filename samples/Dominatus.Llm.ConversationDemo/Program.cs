using System.Text.Json;
using Dominatus.Actuators.Standard;
using Dominatus.Core.Runtime;
using Dominatus.Llm.OptFlow;

if (args is ["--extension"])
{
    ExtensionDemo.Run();
    return;
}

if (args is ["--interaction"])
{
    await InteractionDemo.RunAsync();
    return;
}

if (args is ["--sessions"])
{
    SessionDemo.Run();
    return;
}
if (args is ["--session-crash-cli", var store, var workspace])
{
    SessionDemo.CrashFixture(store, workspace);
    return;
}
if (args is ["--session-crash", var directory])
{
    SessionDemo.CrashFixture(directory);
    return;
}

if (args is ["--streaming"])
{
    await StreamingDemo.RunAsync();
    return;
}

using var host = new ActuatorHost();
host.RegisterStandardTimeActuators(new FixtureClock());
host.Register<OffsetCommand>(new OffsetHandler());

var empty = Json("""{"type":"object","properties":{},"required":[],"additionalProperties":false}""");
var offset = Json("""{"type":"object","properties":{"utc":{"type":"string"},"local":{"type":"string"}},"required":["utc","local"],"additionalProperties":false}""");
var tools = new[]
{
    ConversationTool.Create<GetUtcNowCommand, TimeResult>("utc", "Read the simulated UTC clock", empty,
        _ => new(), _ => true, x => JsonSerializer.SerializeToElement(x.Timestamp)),
    ConversationTool.Create<GetLocalNowCommand, TimeResult>("local", "Read the simulated local clock", empty,
        _ => new(), _ => true, x => JsonSerializer.SerializeToElement(x.Timestamp)),
    ConversationTool.Create<OffsetCommand, int>("offset", "Compare the two simulated clock readings", offset,
        args => DateTimeOffset.TryParse(args.GetProperty("utc").GetString(), out var utc) &&
                DateTimeOffset.TryParse(args.GetProperty("local").GetString(), out var local) &&
                utc.UtcDateTime == local.UtcDateTime ? new(utc, local) : null,
        command => command.Utc.Offset == TimeSpan.Zero && Math.Abs(command.Local.Offset.TotalMinutes) <= 14 * 60,
        result => JsonSerializer.SerializeToElement(result))
};
var session = new ConversationAgent(new ClockConversationFixture(), "fixture", "clock", "Use only the simulated clocks.", tools);
var world = new AiWorld(host);
world.Add(session.CreateAgent(host));
session.SubmitObjective("What is the local clock offset from UTC?");
for (var i = 0; i < 100 && session.State is ConversationExecutionState.AwaitingObjective or
    ConversationExecutionState.AwaitingModelResponse or ConversationExecutionState.ExecutingTools; i++)
    world.Tick(0.02f);
foreach (var e in session.CallEvents.Where(e => e.Stage == ConversationCallStage.ResultAvailable))
    Console.WriteLine($"{e.Name} ({e.CallId}): {e.Result}");
Console.WriteLine($"{session.State}: {session.Text}");
Console.WriteLine($"Model turns={session.ModelTurns}; tool calls={session.ToolInvocations}; tokens={session.Tokens}");
if (session.State != ConversationExecutionState.Completed || session.Text != "Local clock is UTC+120 minutes."
    || session.ModelTurns != 3 || session.ToolInvocations != 3)
    throw new InvalidOperationException("Clock fixture did not produce expected observable result.");

static JsonElement Json(string text)
{
    using var doc = JsonDocument.Parse(text);
    return doc.RootElement.Clone();
}

sealed class FixtureClock : IStandardSystemClock
{
    public DateTimeOffset UtcNow => new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    public DateTimeOffset LocalNow => UtcNow.ToOffset(TimeSpan.FromHours(2));
}

sealed record OffsetCommand(DateTimeOffset Utc, DateTimeOffset Local) : IActuationCommand;
sealed class OffsetHandler : IActuationHandler<OffsetCommand>
{
    public ActuatorHost.HandlerResult Handle(ActuatorHost host, AiCtx ctx, ActuationId id, OffsetCommand command)
        => ActuatorHost.HandlerResult.CompletedWithPayload((int)(command.Local.Offset - command.Utc.Offset).TotalMinutes);
}

// A deterministic stand-in for a provider; it chooses the next simulated tool
// using actual prior results. No network, credentials or external effects.
sealed class ClockConversationFixture : ILlmConversationClient
{
    public Task<LlmConversationTurn> RespondAsync(LlmConversationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var results = request.Input.Where(i => i.TryGetProperty("type", out var t) && t.GetString() == "function_call_output").ToArray();
        JsonElement Read(JsonElement item)
        {
            using var doc = JsonDocument.Parse(item.GetProperty("output").GetString()!);
            if (!doc.RootElement.GetProperty("ok").GetBoolean()) throw new InvalidOperationException("Fixture tool failed.");
            return doc.RootElement.GetProperty("result").Clone();
        }
        if (results.Length == 0) return Task.FromResult(Turn(new("utc-1", "utc", "{}"), new("local-1", "local", "{}")));
        if (results.Length == 2)
        {
            var args = JsonSerializer.Serialize(new { utc = Read(results[0]), local = Read(results[1]) });
            return Task.FromResult(Turn(new LlmFunctionCall("offset-1", "offset", args)));
        }
        var minutes = Read(results[2]).GetInt32();
        string text = $"Local clock is UTC+{minutes} minutes.";
        return Task.FromResult(new LlmConversationTurn("final",
            [JsonSerializer.SerializeToElement(new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } })],
            text, [], 10, 5));
    }

    private static LlmConversationTurn Turn(params LlmFunctionCall[] calls) => new("tool-turn",
        calls.Select(c => JsonSerializer.SerializeToElement(new { type = "function_call", call_id = c.CallId, name = c.Name, arguments = c.Arguments })).ToArray(),
        "", calls, 10, 5);
}
