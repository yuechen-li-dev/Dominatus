using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ariadne.OptFlow;
using Ariadne.OptFlow.Presentation;
using Dominatus.Llm.OptFlow;

namespace Dominatus.Cli;

internal sealed class Presentation(bool json, Terminal? terminal)
{
    private readonly Dictionary<string, StringBuilder> _provisional = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web)
    { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    public string? SessionId { get; set; }

    // Do not interpret provider text or terminal control characters.
    public static string Safe(string? value, int max = 1600)
    {
        value ??= "";
        var trimmed = value.Length > max ? value[..max] + " [truncated]" : value;
        return string.Concat(trimmed.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format
            ? c == '\n' ? "\\n" : c == '\t' ? " " : "�" : c.ToString()));
    }

    public void Event(string type, string? id, object data, string human)
    {
        if (json)
        {
            string line = JsonSerializer.Serialize(new { version = 1, type, sessionId = SessionId, correlationId = id, data }, Serializer);
            Console.WriteLine(line);
            Console.Out.Flush();
        }
        else if (terminal is not null) terminal.Write(human);
        else { Console.WriteLine(human); Console.Out.Flush(); }
    }

    public void Show(InteractionPresentationEvent e, ConversationContextStatus? context)
    {
        switch (e)
        {
            case AssistantPresentation a:
                bool streamed = false, same = false;
                if (a.Phase == AssistantPresentationPhase.Provisional)
                {
                    streamed = !_provisional.TryGetValue(a.Id, out var buffer);
                    if (streamed) _provisional[a.Id] = buffer = new();
                    if (buffer!.Length <= 65536) buffer.Append(a.Text);
                }
                else if (a.Phase == AssistantPresentationPhase.Committed && _provisional.Remove(a.Id, out var prior))
                    same = prior.Length <= 65536 && prior.ToString() == a.Text;
                var human = a.Phase switch
                {
                    AssistantPresentationPhase.Pending => $"[assistant pending {a.Id}]",
                    AssistantPresentationPhase.Provisional => $"{(streamed ? "assistant (provisional)" : "  delta")}: {Safe(a.Text, 16000)}",
                    AssistantPresentationPhase.Committed => same ? "[assistant committed]" : $"assistant (committed): {Safe(a.Text, 16000)}",
                    _ => $"[assistant {a.Phase.ToString().ToLowerInvariant()}: {Safe(a.Reason)}; provisional output not committed]"
                };
                if (a.Phase is AssistantPresentationPhase.Failed or AssistantPresentationPhase.Cancelled) _provisional.Remove(a.Id);
                Event("assistant", a.Id, a, human);
                if (a.InputTokens is not null || a.OutputTokens is not null)
                    Event("usage", a.Id, new { a.InputTokens, a.OutputTokens }, $"[usage input={a.InputTokens} output={a.OutputTokens}]");
                break;
            case ToolPresentation t:
                Event("tool", t.Id, t, $"[tool {Safe(t.Name)} {Safe(t.Id)} {Safe(t.Stage)}] {Safe(t.Data, 300)}");
                break;
            case InteractionProgress p:
                Event("progress", null, new { p.State, p.Reason, p.Tokens, p.CompactedItems, p.ContextFits, context },
                    $"[state {p.State} {Safe(p.Reason)} tokens={p.Tokens} compacted={p.CompactedItems} fits={p.ContextFits}"
                    + (context is null ? "]" : $" estimated-input={context.EstimatedInputTokens} reserve={context.ReservedOutputTokens}]"));
                break;
            case InputApplied i:
                Event("input_applied", i.Id.ToString(), i, $"[input {(i.Steering ? "steering" : "objective")} applied {i.Id}]");
                break;
        }
    }

    public void Request(HumanRequestChanged change)
    {
        var request = change.Request;
        Event("human_request", request.Id.ToString(), new { kind = request.Kind, state = change.State, request.Correlation, request.Text },
            $"[host {request.Kind} {request.Id} {change.State}] {Safe(request.Text)}"
            + (change.State == HumanRequestState.Pending && request.Kind == HumanRequestKind.Approval
                ? $" — /approve {request.Id} or /deny {request.Id}" : ""));
    }

    public void Session(ConversationSession session, Options options)
    {
        SessionId = session.Info.Id;
        var status = ConversationInteraction.Recovery(session);
        Event("session", session.Info.Id, new { session.Info.Id, session.Info.Workspace, status.Provider, status.Model, status.State, status.Reason, status.Context, session.ContextBudget, options.Profile, options.File },
            $"Dominatus 0.2.1-preview | {Safe(session.Info.Workspace)} | {Safe(status.Provider)}/{Safe(status.Model)} | session {session.Info.Id} | {status.State} | profile {options.Profile} | file {Safe(options.File ?? "(none)")}");
        if (status.UncertainCallIds.Count > 0)
            Event("recovery_required", session.Info.Id, new { callIds = status.UncertainCallIds },
                $"[recovery required] {string.Join(", ", status.UncertainCallIds.Select(x => Safe(x)))}. Trusted host must use ConversationSession.Reconcile or AbandonOperation before continuation.");
    }
}
