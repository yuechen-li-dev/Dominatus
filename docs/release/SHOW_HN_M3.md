# Show HN M3 — Native streaming conversations

M0–M2 accepted under bounded host-authorized execution. Baseline `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`, continued from authorized working tree. M3 adds streaming to the same model/tool behavior; it adds no tool capabilities, new execution runtime, Core changes, or frozen manifest changes.

## Architecture and public APIs

- `ILlmStreamingConversationClient : ILlmConversationClient` complements the existing nonstreaming interface. `CanStream` declares transport/endpoint suitability. `RespondStreamingAsync(request, Action<LlmStreamDelta>, cancellationToken)` reports **provisional assistant text** while the provider adapter reconstructs tool calls internally; its successful return is the complete existing `LlmConversationTurn`, not a partial executable tool. Exceptions are terminal failure/cancellation. Existing `RespondAsync` stays available and shares final turn parsing.
- `LlmConversationTurn.ReportedInputTokens`, `ReportedOutputTokens` (nullable) and `UsageReported` distinguish provider-reported usage from missing counts. Existing constructor, counts and continuation fields retain their M1 contracts.
- `ILlmHttpStreamingTransport : ILlmHttpTransport` adds `SendStreamingAsync` returning owned `LlmHttpStreamResponse` (status, body stream, optional media type and disposal owner). `HttpClientLlmTransport` implements this using the existing request/header setup with `ResponseHeadersRead`. Injected HttpClient still host-owned. Existing transports need not implement streaming. `LlmConversationStreamException.Code` supplies sanitized, structured failures without raw response bodies/credentials.
- `NativeConversationStreaming.cs` owns bounded SSE framing and transport lifetime; provider reconstruction lives in partial class files `OpenAiConversationStreaming.cs`, `AnthropicConversationStreaming.cs`, `GeminiConversationStreaming.cs`. Existing final native parsers, history, schema and transcript envelopes reused, not replaced.
- `LlmConversationResponseEvent` is an owner-tick lifecycle event keyed by a host-generated per-request `StreamId`. Streaming (or Pending for nonstreaming) signals start; Completed carries committed text and reported usage, Failed/Cancelled carry a reason. Incremental text uses existing `LlmStreamChunkAvailable(StreamId, Index, Text, IsFinal:false, FinishReason:null)`; completion of a native turn is the lifecycle event, never an increment's final flag. Partial tool discovery/arguments stay inside adapters and are not callable or authoritative until final turn; `ConversationCallEvent` remains the only tool activity lifecycle.
- Reuses `LlmStreamDelta`, `LlmStreamStatus`, `LlmStreamChunkAvailable`, existing async actuation progress queue and `AsyncActuationContext.Report`. Existing text-only `ILlmStreamingClient`/`LlmStreamRecorder` unchanged—its text snapshot is not a native tool transcript.

## Provider differences and native preservation

Protocol references consulted (official provider documentation, 2026-12-03):

- [OpenAI Responses streaming events](https://developers.openai.com/api/reference/resources/responses/streaming-events) and [streaming guide](https://developers.openai.com/api/docs/guides/streaming-responses).
- [Anthropic Messages streaming](https://platform.claude.com/docs/en/build-with-claude/streaming) and [Messages API](https://platform.claude.com/docs/en/api/http/messages).
- [Gemini generateContent/streamGenerateContent reference](https://ai.google.dev/api/generate-content) and [current migration guide's comparison of streaming function calls](https://ai.google.dev/gemini-api/docs/migrate-to-interactions#streaming-tools-and-function-calls). Interactions is a different API and is out of scope.

| Provider | Implementation |
|---|---|
| OpenAI Responses | Existing endpoint, `stream:true`, `store:false`, request encrypted reasoning as before. Response creation and terminal IDs, output item index/type/ID, unique item IDs, optional increasing sequence numbers, incremental text/content part events and fragmented function arguments; verify final argument completion against fragments and item's call ID/name. A validated `response.completed` with status completed and all items done is mandatory. Cross-check final response items and preserve full `output_item.done` values, explicitly retaining encrypted reasoning that may only appear there. Reasoning/annotation progress is not presented as assistant text. Error, incomplete status/event, EOF before completion, contradictory/missing item completion fail closed. |
| Anthropic Messages | Existing endpoint with stream true. Build ordered native content blocks from message/content start, delta, stop; text, tool JSON fragments, thinking and signature fragments and redacted-thinking preserved. Parse complete tool JSON object only at block stop. Thinking signatures required for completed thinking blocks; no thinking/reflection exposure. Merge cumulative usage updates (not sum repeated events); require valid stop reason and message_stop with all blocks closed. Retain original message content/envelope for history and grouped native tool results. Invalid block index/type, unknown deltas, provider error or incomplete stream fail closed. |
| Gemini generateContent | Default-compatible `:generateContent` endpoint changed only for streaming requests to `:streamGenerateContent?alt=sse`, preserving other query parameters. Streamed response chunks are GenerateContentResponse objects, not OpenAI/Claude-style type events. Require one candidate index 0, accumulate ordered native parts without modifying signed content (including thoughtSignature), concatenate visible text separately, ignore thought text for presentation. Whole functionCall parts contain complete args objects in this API; no fabricated partial-argument protocol. Preserve native IDs and existing host-generated IDs for missing native IDs in the transcript envelope; reject repeated IDs and semantically identical idless calls as ambiguous rather than duplicating effects. Merge cumulative usage and allow a usage-only chunk after explicit STOP; clean EOF alone never implies success. Blocked/partial/non-STOP/failure/extra candidate data after STOP fails closed. |

OpenAI and Anthropic reconstruct genuinely fragmented function-call argument strings. Gemini's documented **generateContent** streaming supplies complete calls, unlike the newer Interactions API; any unsupported partialArgs/willContinue representation rejects rather than inventing a merge or modifying a signed part. This is the provider-specific interpretation of M3's fragmented argument requirement and not a provider-family expansion. Same-provider continuation fixtures verify original encrypted/opaque reasoning, signature values, redacted-thinking content, native order, and tool result grouping/correlation; semantic JSON values preserved (wire escaping may be normalized). No cross-provider transcript translation or hidden provider-side conversation memory.

## Transport framing, limits and failures

SSE framing reads byte chunks from the owned incremental HTTP stream. It collects complete lines before strict UTF-8 decoding, handles split UTF-8 characters, CRLF/LF/CR, optional event name, comments, blank delimiters, multiline data fields and multiple events per read. An unfinished frame at EOF is rejected. Fixed defenses: 8 MiB total wire bytes, 1 MiB per event/line, 16,384 data events; exceeding any cap fails explicitly. Progress publication also caps independently supplied text chunks and characters. Limits may reject unusually large valid responses; no unbounded buffering, tokenizer, generalized networking framework, or new runtime. The callback is synchronous, ordered, and should be fast; non-host direct callers must handle their own presentation threading.

Response resources are disposed on success, failure and cancellation. Provider/request timeout is honored through a linked token where configured; ConversationAgent's objective deadline continues to be used. HTTP error status and unsupported content type reject before body reconstruction, malformed framing/JSON/protocol is sanitized, provider errors/incomplete outcomes distinguished from cancelled request token. Failure or cancellation never retries nonstreaming or replays an effect. No partial response is ever a successful turn.

## ConversationAgent integration, presentation and authority

The same ordinary OptFlow node dispatches the model-turn command via ActuatorHost. If the injected client supports the new optional contract and its transport/endpoint is suitable, the existing async model handler calls the streaming method; otherwise it calls the original nonstreaming method. Async worker callbacks only report existing immutable chunk events through `AsyncActuationContext.Report`. Core drains progress before terminal completion on owning ticks. State, committed transcript, model text, accounting and tool admissions remain on the world owner tick. No new tick loop/scheduler; unrelated conventional agents continue operating.

A start lifecycle event identifies each model request. Chunks are provisional and may be shown before the native response completes; `ConversationAgent.Text` and the authoritative transcript are not changed from those chunks. An accepted, validated complete turn is appended unchanged using M1's transcript contract and only then publishes Completed. Cancelled/failed/invalid streams have no assistant native output committed and no tool dispatch; already displayed provisional text must be marked/discarded as incomplete by the presentation consumer. A completed streamed tool-request turn gets a separate owner tick boundary before its first tool admission, so an explicit cancellation at that point prevents dispatch. A completed turn cancelled before effects may leave an unresolved native request; existing M1 interrupted-session/no-resume policy stays intact.

All tool validation, host catalog binding, typed per-invocation authorization, shared IActuationPolicy gate, sequential execution, duplicate call identity protection across the session and result availability/consumption events remain in the M1 path. Neither syntactically complete input fragments nor provider item completion alone permit execution. Conventional and LLM agents share the same core policy. Existing approved M2 commands/capabilities not changed or expanded. No speculative execution.

User cancel or objective deadline cooperatively cancels model read, including before headers and during incomplete arguments/text. A terminal cancelled model response event is distinct from provider failure. No claims cancellation reverses a completed external operation; M1 uncertainty lifecycle remains for already initiated effects; M4 must durably reconcile them. A valid returned turn's reported tokens update the existing limits before further effects. Input/output nullable metadata distinguishes absent usage from a reported zero, while legacy int counters remain compatible (unknown contributes no estimate). OpenAI counters final, Claude input+cache counts and cumulative output, Gemini prompt plus candidate/thought output counts. Final usage may overshoot remaining budget before the host can observe it; budget exhaustion prevents subsequent dispatch. Incomplete/failed requests can still incur provider usage; no final committed usage is inferred for these, so counts are not a billing ledger.

### Minimal integration example

With a fixed native client, use the same M1 session and existing host tool registration. For direct adapter-only usage (no tool execution), a native client whose CanStream is true supports the additional text callback. The host retains the returned turn and appends its native items only after success.

```csharp
// client and reviewed read-only tools are supplied by the trusted application.
var session = new ConversationAgent(client, provider, model, instructions, tools);
var world = new AiWorld(host);
var agent = session.CreateAgent(host);
world.Add(agent);
session.SubmitObjective("Inspect the simulated readings.");
EventCursor chunks = default;
EventCursor lifecycle = default;
// On the existing owner tick:
// world.Tick(dt);
// while (agent.Events.TryConsume<LlmStreamChunkAvailable>(ref chunks, null, out var chunk))
//     PresentProvisional(chunk.StreamId, chunk.Text);
// while (agent.Events.TryConsume<LlmConversationResponseEvent>(ref lifecycle, null, out var response))
//     PresentStatus(response);
// Actual render/interaction semantics belong to M5 / Ariadne.
```

No new renderer, streaming-specific runtime or CLI implementation.

## Deterministic demonstration

Extended M1 [ConversationDemo](../../samples/Dominatus.Llm.ConversationDemo/Program.cs) with `--streaming` and [StreamingDemo.cs](../../samples/Dominatus.Llm.ConversationDemo/StreamingDemo.cs). A native Anthropic fixture streams text, gates delivery between input fragments of a simulated read-only UTC tool, proves zero approvals/dispatches and one user-only transcript item while waiting, then releases the gate and verifies actual clock result on a subsequent native request. A second independent session cancels at the same partial argument boundary, verifies no authorization/call or assistant transcript commit and waits for stream disposal. Output:

```text
Provisional: Checking
Provisional: the clock.
Provisional: Clock verified.
Completed: Clock verified. 1 authorization; 1 correlated tool result; tokens=18
Provisional: Checking
Provisional: the clock.
Interrupted during partial arguments; 0 authorizations, 0 calls, stream disposed.
```

Run on both frameworks: `dotnet run --project samples/Dominatus.Llm.ConversationDemo -c Release -f net8.0 -- --streaming` (or net10.0). Without --streaming the existing M1 demo is unchanged. Fixture keys inert; no provider connection or real credentials.

## Requirement mapping

| ID | Implementation/verification |
|---|---|
| M3.01 | Optional streaming interface, final native turn + nullable reported usage, typed lifecycle; native adapter tests. |
| M3.02 | OpenAI Responses item/correlation/fragments/terminal/opaque content; OpenAI fixtures including output_item.done encrypted reasoning and failure. |
| M3.03 | Claude ordered blocks, fragmented JSON, thinking signatures/redacted content, cumulative usage/explicit stop; Claude fixtures. |
| M3.04 | Gemini streamGenerateContent native chunks/complete calls/opaque parts/host ID/STOP, repeated ID/ambiguous idless rejection; Gemini fixtures. |
| M3.05 | Owned HTTP streaming response, SSE byte framing, caps/UTF-8/cancellation/disposal; real HttpClient transport with injected handler and fragmented byte streams. |
| M3.06 | Existing ConversationAgent model handler/progress/owner tick/terminal M1 admission, conventional progress and continuation tests. |
| M3.07 | Provisional chunk events, lifecycle start/complete/fail/cancel + usage, transcript commits only on valid terminal turn. |
| M3.08 | Cancellation before HTTP header, active read/partial tools and completed-turn boundary, malformed/incomplete/failed no dispatch/retry; fixtures. |
| M3.09 | Nullable provider usage/cumulative counts/limit overshoot stops further tools; reported and absent usage tests. |

## Actual qualification

**PASS for the accepted bounded/host-authorized Linux fixture baseline.** SDK 10.0.404, net8.0 and net10.0. Release build exit 0: zero warnings and errors (incremental build). An initial parallel MSBuild run lost child nodes (MSB4166); serial MSBuild with node reuse disabled subsequently built and tested successfully. No source or test weakening to work around the environment.

| Qualification set | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Frozen release solution | 1,491 | 8 | 0 |
| Llm.OptFlow (includes M1/M2/M3, native and text streaming) | 1,606 | 0 | 0 |
| Llm.Context, ContextDogfood, Server, TinyTown, 2D/3D robotics, MonoGame RTS, SemanticKernel | 472 | 18 | 0 |
| **Total** | **3,569** | **26** | **0** |

**55 new M3 tests per TFM, 110 passing executions**; 803 LLM passes per framework versus 748 at M2. All prior M1/M2 and native/nonstreaming/text-streaming tests remain passing. No new skips; eight prior live Stripe skips and 18 authorized Linux OpenCV skips remain. Final streaming demonstration and previous nonstreaming M1/M2 demos each exited 0 on both frameworks. No live provider smoke performed. Existing release package artifact qualification was performed at M2; no changes to frozen release projects in M3, no packages pushed.

Commands: `dotnet build Dominatus.Release.slnx -c Release --no-restore -m:1 /nr:false`; `dotnet test Dominatus.Release.slnx -c Release --no-build -m:1 /nr:false --blame-hang-timeout 2m --blame-hang-dump-type mini`; `dotnet test tests/Dominatus.Llm.OptFlow.Tests -c Release -m:1 /nr:false --blame-hang-timeout 2m --blame-hang-dump-type mini`; same options for eight supplemental projects; both streaming/nonstreaming demos at both TFMs. Logs: /tmp/m3-release-build.log, /tmp/m3-release-test.log, /tmp/m3-llm-all.log, /tmp/m3-extra-*.log, /tmp/m3-demo-final-*.log, /tmp/m3-m1-demo-*.log, /tmp/m3-m2-demo-*.log. No live API keys or account access requested.

Production LOC relative to M2: four new streaming C# files total 581 lines; five tracked transport/native adapter files net +98; ConversationAgent net +50 (373 versus M1/M2's 323). **Net +729 library C# lines**. Extended sample +145 lines including switch/new file, total net +874 including demo. Tests/docs excluded. No new project dependency, Core changes, or frozen manifest changes.

## Known limitations and remaining work

- Deterministic protocol fixture qualification only; no live OpenAI/Claude/Gemini accounts or entitlement tested. Native variants not covered by the existing text/client-function protocol fail closed (multimodal/server tools, additional APIs, provider-specific new delta types). No automatic provider fallback.
- Gemini streamGenerateContent whole-call semantics and conservative identical idless rejection; no Interactions/Bidi or speculative fragment merge. Signed content preserved, not cryptographically verified by Dominatus; actual provider validation of subsequent native requests remains live qualification.
- SSE cap fixed, strict supported event shapes and terminal requirements. A streaming transport implementing the public interface must cooperate with cancellation; provider/request deadline and M1 cancellation are not hard preemption.
- Final usage only when accepted; invalid, cancelled or incomplete calls may still bill and may not report final counts. Missing usage cannot be treated as known zero spend; no exact price estimate. No context compaction/tokenizer.
- M4: persist the completed native transcript, session and call lifecycle records, keep provisional text separate, reconcile uncertain effects; do not resume unresolved native calls or auto-repeat them. M5: Ariadne may project the owner-tick start/chunk/terminal lifecycle and existing call events, including explicit cancellation; no renderer/UI work done here.
- Full prior M0/M1/M2 release scope and authority are unchanged. Windows 3D/link platform limitations and live Stripe skips remain. No further contract amendment except clarification of Gemini's documented whole-call stream shape; no requirement extension.

No commits, pushes or package publication. Stop at M3.
