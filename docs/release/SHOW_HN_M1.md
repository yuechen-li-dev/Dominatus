# Show HN M1 — Unified model/tool agent execution

Baseline: `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`; M0 documents and Linux OpenCV test-only skips retained. M1 implements the user-approved bounded, supervised contract. Qualification here is deterministic, read-only/simulated tool execution, **not** authority to act on external systems. No live provider credentials required.

## Architecture and public surface

The implementation lives in the existing optional `src/Dominatus.Llm.OptFlow` package. It adds one project reference to `Dominatus.OptFlow` (both net8.0 and net10.0); Core, OptFlow, existing native adapters, Ariadne, Standard actuators and the frozen 1.0 release manifest/solution are unchanged. No runtime or scheduler is added. Conventional agents do not acquire an LLM dependency.

- `ConversationAgent.cs`: `ConversationAgent(ILlmConversationClient, provider, model, instructions, IEnumerable<ConversationTool>, ConversationLimits?)`. The host constructs and owns one in-memory session, injects a fixed client and labels, supplies instructions (empty permitted), and grants the catalog. `CreateAgent(ActuatorHost)` registers the internal model-turn handler and returns an ordinary `AiAgent` whose `FlowDefinition` creates an HFSM brain. A session can only be attached once.
- `SubmitObjective(string)` admits an initial objective or a follow-up after clean completion. `Cancel()` requests cooperative interruption. All session API calls and world ticks are owner-thread operations. There is no background scheduler or multi-agent orchestration API. Use the existing `AiWorld.Tick` path.
- Read-only observable properties: `Provider`, `Model`, `State`, `Reason`, `Text`, `ModelTurns`, `ToolInvocations`, `Tokens`, `Transcript`, `CallEvents`. `ConversationStateChanged` and `ConversationCallEvent` are existing event-bus publications on the owner tick, not worker-thread mutations.
- `ConversationExecutionState`: AwaitingObjective, AwaitingModelResponse, ExecutingTools, Completed, Interrupted, Failed, ResourceLimitReached. These are observations of the authored flow, not a replacement state-machine engine. Completed allows explicit follow-up; all other terminal outcomes stop at an OptFlow steady step.
- `ConversationTool.cs`: immutable tool descriptor with `Name` and provider-facing `Schema`; `ConversationTool.Create<TCommand,TResult>(name, description, parameters, bind, authorize, project)` binds a host-authored validated JSON object to a typed command and projects typed results. The command type is a reference type implementing `IActuationCommand`. Registration occurs only in trusted application C# code and is copied into the session catalog. Duplicate names reject.
- `ConversationLimits`: positive max model turns, nonnegative max tool invocation attempts, positive total reported tokens, positive elapsed wall time. Defaults: 12 turns, 24 tool attempts, 32,768 tokens, two minutes.

### Execution lifecycle

The conversation node sits inside a normal OptFlow root, waits for an objective using `Ai.Until`, appends its user text and constructs `LlmConversationRequest`. The private model command is an ordinary `IActuationCommand` executed by `AsyncActuationHandler`. Model I/O produces a typed `LlmConversationTurn` through `ActuatorHost`; the node checks immediate completion or observes correlated `ActuationCompleted` on the world event bus. Pending operations yield the flow, allowing other agents to tick. No task continuation writes world/session state. The same dispatch/observation boundary is used for the separately registered tools.

An accepted turn's original native output elements are cloned into the transcript unchanged. The behavior checks batch-wide unique nonempty call identities (including previously used IDs), the catalog, schema, binder and host authorization. The catalog is fixed and the model cannot modify it. Admitted calls are dispatched sequentially through the host's normal policies and typed handlers. Each result is appended as a `function_call_output` item with the provider's original normalized `call_id` and JSON object output string; success is `{"ok":true,"result":...}`, errors `{"ok":false,"error":"..."}`. A tick boundary follows every result, including denials, before any subsequent dispatch or model request. No next model request occurs until the preceding batch has all results.

The new behavior uses the existing event cursor and `Ai.Until` rather than trying to make `Ai.Perform` an implicit durable completed-result cache or change its API. The node owns a linked cancellation token per objective and preserves the existing `AiCtx` surfaces; `ActuatorHost` remains the only dispatcher, including its `IActuationPolicy` gate. `AiWorld.Tick` drains completion queues before ticking agents. There is no nested world, background polling loop, automatic planning or reviewer.

### Authority and validation boundary (accepted clarification of ARCH-04/M1.03)

A schema advertises a capability, not permission. The host owns both the catalog and the separate required typed authorization callback. Every proposed call is checked against the grant in that catalog, a strict schema subset, a trusted binder enforcing command-specific constraints, and the typed `authorize` decision; only then may the command enter the existing host dispatch/policy gate. Registration alone does not grant authority. Authorization callbacks can check a previously established explicit human decision; if no grant is present, return false. No blocking approval UI or dynamic policy mutation is implemented. Trusted binders, authorizers and projectors must be fast, nonblocking and side-effect-free. For this milestone expose only bounded read-only/simulated capabilities; external-effect integrations are not qualified. Direct arbitrary shell, filesystem, network actions and physical effects are not shipped with this behavior or demo.

The deliberately restricted schema accepts a closed flat object, `properties`, `required`, `additionalProperties: false`, primitive string/boolean/number/integer properties and optional description. Registration rejects unsupported keywords, duplicate properties, malformed or unsupported types, invalid required names. The argument check denies non-object JSON, missing required keys, extra keys, duplicate keys, wrong primitive types, non-finite numbers or integers outside Int64. The trusted binder performs any narrower range/type/semantic constraint and returns a command or null. This is not a general JSON Schema compiler. M7 may extend the supported subset if a concrete tool requires it.

Unknown tools, malformed arguments, invalid constraints and authorization denial have no actuator dispatch and return structured `unknown_tool`, `invalid_arguments` or `denied` results when the client protocol permits. The native adapters themselves already reject unknown/malformed/duplicate/incomplete responses as protocol-invalid before returning a turn; that path fails closed rather than forging a native result item. Host/actuator policy rejection is `actuation_denied`; ordinary completed failure is `actuation_failed`; invalid result projection is `invalid_result`. These are separate from malformed turn failure, cancellation and resource limits. Raw exception details are not copied to model-visible results. Policy/binder exceptions deny instead of granting. A duplicate call ID anywhere in a session fails the complete turn before effects; no automatic repeated dispatch even across objectives.

This is a trusted developer boundary, not an OS sandbox. The host must not register side-effecting tools based on prompts, untrusted resources or tool outputs; a model cannot add an actuator, edit the policy or gain new permissions. Real coding filesystem/process effects and their authority/cancellation qualification are explicitly M2, not part of this milestone.

### Minimal usage

See the executable [clock fixture](../../samples/Dominatus.Llm.ConversationDemo/Program.cs). The excerpt uses an existing typed time handler with a deterministic host clock; `fixtureClient` is an injected deterministic conversation client with matching provider/model.

```csharp
using var host = new ActuatorHost();
host.RegisterStandardTimeActuators(fixtureClock);
using var doc = JsonDocument.Parse(
    """{"type":"object","properties":{},"required":[],"additionalProperties":false}""");
var utc = ConversationTool.Create<GetUtcNowCommand, TimeResult>(
    "utc", "Read the simulated UTC clock", doc.RootElement,
    _ => new GetUtcNowCommand(),
    _ => true, // explicitly authorize this particular simulated read
    time => JsonSerializer.SerializeToElement(time.Timestamp));
var session = new ConversationAgent(fixtureClient, "fixture", "clock",
    "Use the simulated clock only.", [utc], new ConversationLimits(MaxModelTurns: 4));
var world = new AiWorld(host);
world.Add(session.CreateAgent(host));
session.SubmitObjective("What time is it in UTC?");
// Advance world.Tick(dt) from the application's existing owner tick.
// Inspect session.State, Text, Transcript, CallEvents.
// After Completed: session.SubmitObjective("What was the reading?");
```

The demo also binds an externally registered, pure `OffsetCommand`/handler with validated clock arguments and an explicit typed grant, proving custom registration without changes to Core or the conversation loop. This is not dynamic plugin loading.

### Cancellation, resource limits and native transcript

Each accepted objective gets independent counters and a monotonic wall-clock deadline beginning when the flow starts it. A linked token reaches async model and actuator handlers; the owner tick checks cancellation and elapsed limits at entry, completion and before subsequent dispatch. Cancellation can stop pending model/tool waits and between calls, including after the last result before another model request. The host's tick observes the terminal state and stops issuing new commands. Synchronous handlers must be fast; timers and cancellation cannot preempt a handler already running, roll back its effects, or guarantee cooperative termination. A pending tool interrupted before a usable result is known is recorded as uncertain. Cancellation from another thread is not an API contract; route requests via the application's owner tick. Cancel active sessions before removing/discarding the agent and continue ticking/dispose the host as appropriate to drain its pending work.

A turn budget is checked before every model request; a tool-requesting last allowed model response exits with a limit before dispatch (no spare turn to observe results). Tool attempts include denied/invalid proposed calls; a batch exceeding the remaining count is rejected before any of it dispatches. The token budget uses actual provider-reported input + output tokens, with a remaining-budget cap on requested output (at most 8192); provider input cost cannot always be predicted and can overshoot, or usage may be unavailable/zero. A reported exhausted budget stops before subsequent effects. This is not a precomputed context-window or cost guarantee. Elapsed, turn, invocation and token exhaustion have explicit ResourceLimitReached reason codes.

Same injected client, provider/model identity and transcript are retained across a clean objective followed by another. Provider/model envelope metadata must match the configured session identity; for clients without an envelope, the host is responsible for supplying the correct fixed identity. The existing native clients own format validation and reconstruction for their own APIs, including provider-specific opaque items; the session preserves them. No cross-provider translation or switching, hidden provider memory, streaming, compaction or durable sessions.

### M4 durable integration seam

`ConversationCallEvent` lifecycle (on the owner tick):

1. Admitted or Denied — validated and authorized, or rejected before dispatch.
2. DispatchInitiated — immediately before invoking the existing host dispatch; no effect claim and not yet an actuation ID.
3. DispatchAccepted — accepted dispatch identity.
4. Completed — observed terminal host result (including host policy refusal without acceptance).
5. ResultAvailable — structured JSON ready for the transcript. Denied calls can go directly here with no dispatch.
6. ResultConsumed — a subsequent model turn carrying this result has been accepted, so the prior correlation is retained. This is not proof of provider-side persistent state.
7. OutcomeUncertain — dispatch initiated but observer could not obtain a usable terminal result before interruption/failure.

The event log contains native call ID, tool name, stage and actuation ID where known; result-available contains its structured result. M4 will attach durable recording before dispatch, capture native transcript and result records, and reconcile unresolved identities before resumption. The session's in-memory seen-call set is not a durable duplicate-effect guarantee. M1 refuses to continue interrupted, failed or resource-limited sessions with unresolved history; no automatic redispatch, crash recovery or exactly-once claim. Existing pending-only OptFlow operation identity and Core persistence are unmodified.

## M1 requirement and verification mapping

| ID | Implementation and verification |
|---|---|
| M1.01 | `ConversationAgent.Run` ordinary OptFlow root; async model handler; objective/no-tool, sequential turns and gated asynchronous model/tool completion tests. |
| M1.02 | `ConversationTool.Create`, strict schema subset + command binder + typed result projector; fixture custom Compute and demo Offset; registration and rejection tests. |
| M1.03 | Fixed host catalog, mandatory typed authorizer, existing host policy; invalid args/unknown/denial tests, duplicate within/across turns/objectives, invalid provider failure. |
| M1.04 | Sequential batch, matching call IDs and ordered completion; tests multi-call and actual native OpenAI/Claude/Gemini fixture roundtrips. |
| M1.05 | Observable State/Reason, counters and event publications; model/tool/token/deadline tests. |
| M1.06 | Objective-linked cancellation during model/tool, before first dispatch and between calls/turns; unrelated conventional agent tick tests. |
| M1.07 | Host transcript retains native items and fixed client; completed follow-up test, duplicate ID across follow-up test. |
| M1.08 | Call lifecycle above; tests observe outcome uncertainty and consumed/available distinction; M4 recording point documented. |

## Demonstration

```sh
dotnet run --project samples/Dominatus.Llm.ConversationDemo -c Release -f net8.0
dotnet run --project samples/Dominatus.Llm.ConversationDemo -c Release -f net10.0
```

Two existing typed standard actuator routes (GetUtcNowCommand and GetLocalNowCommand, one TimeActuationHandler implementation) and a custom application-registered OffsetCommand. A fixed simulated clock emits 10:00 UTC and 12:00 local; the fixture reads the actual correlated tool outputs, requests their comparison, and uses the result. Both TFMs exited 0:

```text
utc (utc-1): {"ok":true,"result":"2026-12-03T10:00:00\u002B00:00"}
local (local-1): {"ok":true,"result":"2026-12-03T12:00:00\u002B02:00"}
offset (offset-1): {"ok":true,"result":120}
Completed: Local clock is UTC+120 minutes.
Model turns=3; tool calls=3; tokens=45
```

The sample asserts expected observable completion and counts. Fixtures do not establish live LLM entitlement or behavior. No live provider smoke run; no API credentials requested or used.

## Actual qualification

**PASS for the accepted bounded/supervised Linux baseline.** SDK 10.0.404 and .NET 8/10 runtimes from M0. Build/test on both supported TFMs; existing frozen release solution rebuilt with zero errors and zero warnings (incremental build). There were no test edits outside the new M1 tests; M0's authorized platform-specific skips remain untouched.

| Suite | net8.0 passed/skipped/failed | net10.0 passed/skipped/failed |
|---|---:|---:|
| Llm.OptFlow (includes 29 new tests per TFM) | 741/0/0 | 741/0/0 |
| Core | 264/0/0 | 264/0/0 |
| UtilityLite | 33/0/0 | 33/0/0 |
| OptFlow.Generators | — | 26/0/0 |
| Ariadne console | — | 31/0/0 |
| Actuators.Standard | 203/0/0 | 203/0/0 |
| Actuators.HomeAssistant | 60/0/0 | 60/0/0 |
| Actuators.Audio | 50/0/0 | 50/0/0 |
| Actuators.Payments | 29/0/0 | 29/0/0 |
| Actuators.Payments.Stripe | 38/4/0 | 38/4/0 |
| Actuators.Payments.PayPal | 21/0/0 | 21/0/0 |
| Llm.Context | 70/0/0 | 70/0/0 |
| Llm.ContextDogfood | — | 23/0/0 |
| Server | 39/0/0 | 39/0/0 |
| TinyTown | — | 19/0/0 |
| Robotics.Quadcopter | 6/0/0 | 6/0/0 |
| Robotics.Quadcopter3D | 18/9/0 | 18/9/0 |
| MonoGameRtsDemo | — | 24/0/0 |
| Actuators.SemanticKernel | 70/0/0 | 70/0/0 |

Counts: **3,407 passed, 26 skipped, 0 failed (3,433 reported executions)**. The 29 new cases on each TFM account for 58 passing executions; existing LLM tests (712 each) remain green. Frozen release set: 1,453 passed, 8 skipped; additional suites including LLM: 1,954 passed, 18 skipped. Skips are the eight previous live Stripe tests and 18 previously authorized Linux/OpenCV-native skip cases. No new skips. The sample executable passed separately on both TFMs (not counted as xUnit tests).

Commands: `dotnet build Dominatus.Release.slnx -c Release --no-restore`; `dotnet test Dominatus.Release.slnx -c Release --no-build --blame-hang-timeout 2m --blame-hang-dump-type mini`; `dotnet test tests/Dominatus.Llm.OptFlow.Tests -c Release --blame-hang-timeout 2m --blame-hang-dump-type mini`; individually ran the supplemental projects in the table with the same Release/hang options; both demo runs above. Logs retained under `/tmp/m1-release-build.log`, `/tmp/m1-release-test.log`, `/tmp/m1-llm-final-rerun.log`, `/tmp/m1-extra-*.log`, `/tmp/m1-demo-final-*.log`. Initial new-test iterations exposed an ambiguous test namespace and an overly strict raw-wire JSON escape comparison; the final test checks native JSON values for exact semantic equivalence rather than encoding spelling. No existing tests weakened.

Production change size: **449 new C# lines** in the optional library (323 ConversationAgent + 126 ConversationTool); 89 C# lines in the fixture executable, 12-line sample project and one added project reference + one full-solution entry (552 lines including sample/build definitions). Test file: 476 lines. No Core/OptFlow product changes, no release manifest changes.

## Known limitations / later milestones

- M2: real repository read/write/edit and platform execution integrations are not part of M1, nor is their OS/credential/process authority qualification. The M1 schema subset is intentionally small; additional types/constraints must be supported explicitly, never silently ignored.
- M3: native streaming and fragmented tool call reconstruction remain absent. Existing nonstreaming adapter contracts unchanged.
- M4: no persisted sessions, durable result cache, compaction, checkpoint or replay reconciliation; in-memory history can grow across completed objectives. Interruption is not resumption.
- M5: no nonblocking human approval workflow or queued steering UI; authorization callback checks existing trusted decisions only. No Ariadne changes.
- M6–M7: no coding TUI, CLI distribution, config/credential/resource discovery or dynamic plugin loader, only minimal immutable host constructor and typed registration. Resolver/host are responsible for binding actual provider/model correctly.
- M8–M10: demonstration is a simulated functional fixture, not repository automation, live provider validation or unified release qualification. Windows-native 3D and live Stripe cases remain M0 environmental skips. Existing broader regression suites are reported separately.
- Synchronous delegates/handlers must be quick; a malicious/incorrect trusted developer implementation is outside this authority model. No preemptive cancellation claim. M1 qualification is ordinary owner-thread `AiWorld.Tick`; parallel staged worlds and arbitrary session transfer are not qualified.
- Accepted authorization clarification is part of the M1 contract. No other contract amendment proposed; the strict schema subset and non-live scope are explicit initial limitations.

No commits, pushes, tags or package publication. Stop after M1.
