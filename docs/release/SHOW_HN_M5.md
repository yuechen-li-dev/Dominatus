# Show HN M5 — Nonblocking human interaction through Ariadne

Baseline: `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`, with the accepted uncommitted M0–M4 implementation retained. **Ariadne owns interaction semantics, renderers own presentation, Dominatus owns execution.** No terminal renderer, CLI, new dialogue language, storage engine, scheduler or permission system.

## Architecture and existing infrastructure

- `src/Ariadne.OptFlow/HumanInteraction.cs`: additive renderer-neutral human-request rendezvous and nonblocking implementations of existing `DiagLineCommand`, `DiagAskCommand`, and `DiagChooseCommand`. Uses `AsyncActuationHandler<T>` and the existing typed actuation completion path. Existing `Diag`, `DiagSteps`, dialogue lowering, `DiagOperationId`, blackboard checkpoint identities, and `DialoguePresentationProjector` are unchanged. Existing synchronous `Ariadne.Console/DialogueHandlers.cs` remains available.
- `src/Ariadne.OptFlow/InteractionPresentation.cs`: small generic presentation records and bounded, thread-safe pending human input queue. No LLM, terminal or game dependency.
- `src/Dominatus.Llm.OptFlow/ConversationInteraction.cs`: optional adapter projecting existing conversation response, stream, and call lifecycle data into Ariadne presentation; pumps user objective requests on the owner tick and exposes session/recovery facts. The existing Llm.OptFlow project references Ariadne.OptFlow (not the other way around); conventional Ariadne applications have no new LLM dependency.
- `ConversationAgent.cs`: small safe-boundary steering and optional confirmation hooks in the existing loop, no duplicate scheduler. `ConversationTool.cs` factors the existing typed host grant into a recheckable method. `ConversationProtocol.cs` combines consecutive native user content, preserving result blocks first, for Anthropic/Gemini steering after a tool group.
- No Core, OptFlow, Llm.Context, frozen release solution or 1.0 package manifest edits.

## Public APIs and request lifecycle (M5.01/M5.02/M5.09)

`HumanInteraction.RegisterDialogueHandlers(host)` selects the nonblocking handlers for this host. `Pending` is a snapshot of immutable `HumanRequest` descriptors: fresh GUID response identity, kind (Advance/Text/Choice/Approval), text, agent/actuation and authored semantic IDs where available, speaker, choices and optional host correlation. The original authored ID identifies a dialogue operation across patches; a fresh request ID identifies **one occurrence**, never reusable on a later occurrence. It is not a durable actuation or permission ID.

`Respond(id, value)` atomically accepts one valid response: empty string for advance, text for ask, exact declared choice key, or explicit approve/deny for host confirmation. Unknown, stale, duplicate, foreign-hub and invalid-choice replies reject. `Cancel(id)` resolves a pending request without fabricating user input. `DrainChanges()` yields pending/completed/cancelled request notifications; completion means response accepted, not necessarily completion of the calling agent or external effect. State transitions are synchronized around a task-completion rendezvous; continuations run asynchronously. Frontend threads can submit a response independently. The handler returns to the existing ActuatorHost deferred completion path and the world owner tick publishes the result. Cancellation of the operation also removes the pending frontend request.

A request/terminal-notification backlog has a capacity of 4096 slots (one reserved terminal slot per pending request); new requests fail closed if not drained. The host should consume changes and pending snapshots regularly. Free-form reply and input strings are limited to 65,536 characters. The surface is trusted in-process frontend API, not an authentication or remote authorization protocol.

Conventional usage (without Llm.OptFlow):

```csharp
var human = new HumanInteraction();
human.RegisterDialogueHandlers(host);
var name = new BbKey<string>("name");
IEnumerator<AiStep> Conversation(AiCtx ctx)
{
    yield return Diag.Line(new DiagOperationId("hello"), "Hello");
    yield return Diag.Ask(new DiagOperationId("name"), "Your name?", name);
    yield return Diag.Choose(new DiagOperationId("choice"), "Continue?",
        [Diag.Option("yes", "Yes"), Diag.Option("no", "No")], new BbKey<string>("choice"));
    yield return Ai.Steady();
}
// Ordinary HFSM/OptFlow agent; tick world as usual.
// Frontend: human.Pending, human.DrainChanges(), human.Respond(request.Id, "Ada").
```

Direct typed dialogue cancellation returns a failed completion (not a fake empty answer); existing high-level DiagSteps retain their existing exception-on-failed-completion semantics. A conventional host can remove/cancel its agent or consume failed typed completion explicitly where it needs a graceful cancellation branch. New request IDs are not checkpointed: existing authored dialogue projector/replay semantics still govern restored pending dialogue steps; there is no automatic re-request on a restored pending cursor.

## Conversation and presentation (M5.02/M5.03/M5.08)

`ConversationInteraction(conversation, runtimeAgent, human, capacity: 16, confirmation: ...)` is a single projection owner for an already created conversation agent. It does not own a second transcript. Before each world tick call `Pump()`; afterwards call `Poll()` on the owner thread. Frontend may separately queue input/respond/cancel; it must not access the world event bus concurrently.

- `AssistantPresentation`: Pending, Provisional, Committed, Failed, Cancelled, keyed by existing stream ID. Committed text comes only from M3 validated native response events after the M4 commit boundary (if durable). A provisional chunk is never an authoritative assistant message. Failed/cancelled streams need not commit any assistant item.
- `ToolPresentation`: proposal (untrusted displayed arguments), the existing call lifecycle stages and structured result; admitted does not mean dispatched. Core refusal and ordinary failures remain visible in results.
- `InteractionProgress`: changes to execution state/reason, reported tokens, compacted-item boundary and budget fit; terminal states include failure, interruption and resource limits.
- `InputApplied`: accepted initial/follow-up submission or applied steering ID. For objective acceptance the actual transcript append happens in the normal behavior, not in the UI adapter.
- `ConversationInteraction.Status`: session ID, provider/model, state/reason, counters, optional reported usage, context status and unresolved call IDs. `Recovery(openedSession)` projects the same facts without attaching or mutating a session. It contains no reconciliation or execution handle.

Poll drains existing per-type event buckets, with pending response markers before provisional chunks and terminal response markers after. Correlation is by ID; grouping across event types is not a global chronological transaction log. One reader per event type/agent matches the existing AiEventBus cursor assumptions. Hosts multiplex to renderers themselves. Poll does not store past assistant messages; for authoritative history use ConversationAgent/ConversationSession. Reopened sessions do not recreate previous provisional display state.

## Pending input and steering (M5.04/M5.05)

`HumanInputQueue.Submit(text, steering: false)` returns a fresh ID, or null when capacity is full. `Pending` snapshots the queue, `Remove(id)` removes an unconsumed item. Default capacity 16, shared across two FIFO lanes: follow-ups wait for completion; steering revises the active objective at its next safe boundary and may overtake a queued follow-up. The order within each lane is preserved. Input is ephemeral until the behavior commits it. No frontend thread mutates the transcript.

Pump submits at most one objective when `CanSubmitObjective` is true (no active/queued objective, normal ready/completed state). It never silently resumes an interrupted or recovery-blocked session.

Steering is consumed only after a validated terminal no-tool model turn or after **all** correlated results in a model tool-call batch are committed, before the next model request. The admitted batch is allowed to settle under existing authority; steering does not preempt/roll back a tool, skip its required result, or insert a user item inside a pending group. At a safe boundary a normal user item is appended and persisted; no execution counters, deadline or grants reset. OpenAI retains explicit output items; Claude/Gemini combine the following user text with the native result message, results first, without touching the signed assistant message. If limits or cancellation prevent reaching the boundary, steering remains pending/removable. Explicit cancellation is the immediate stop request, separate from steering.

## Approval and authority (M5.06)

Optional confirmation is an **additional veto** for already bound and independently host-authorized typed commands, not a grant. The trusted host supplies a selector/description based on the actual typed command. A non-null description creates a separate `HumanRequestKind.Approval` with fresh request ID, agent ID, call correlation and host-projected operation arguments. A null description means no additional confirmation for that already-authorized operation. The frontend must distinguish the typed approval request from ordinary assistant text and untrusted proposal data; never infer confirmation from text. The model cannot call the host's confirmation API or register a tool.

```csharp
var interaction = new ConversationInteraction(conversation, runtimeAgent, human,
    confirmation: cmd => cmd is SimulatedRead read ? $"Confirm simulated read {read.Value}" : null);
// Existing catalog binder and authorizer must already allow the typed command.
// For the exact pending approval request only:
human.Respond(approval.Id, "approve"); // or "deny", or human.Cancel(approval.Id)
```

No intent/dispatch while waiting. After approval the existing typed host authorizer is rechecked on the original bound command and normal IActuationPolicy still runs at dispatch. Trusted binders/authorizers/description selectors must be fast, pure and use immutable command arguments; selectors cannot register capabilities or relax policy. Denial/fault/cancellation cannot dispatch. Confirmation is ephemeral and is never restored from a session or carried to another call. Approval is not a permission escalation or an external-effect retry. Qualification uses only simulated read-only operations.

## Cancellation and recovery (M5.07/M5.08)

`ConversationInteraction.Cancel()` requests cancellation on the next owner Pump; it also suspends automatic submission of queued objectives. `ResumeInputs()` explicitly allows queued submission again only if the conversation is ready; this is not ConversationAgent.Resume or durable session resumption. Cancellation stops the existing linked token, including pending model/actuator/confirmation waits. No further dispatch after the owner observes cancellation. A response racing with cancellation cannot bypass the subsequent owner-thread cancellation check. Queued inputs remain observable/removable. `HumanInteraction.Cancel(id)` independently cancels a pending human request.

An interrupted durable conversation follows M4 rules: explicit compatible reopening, trusted host reconciliation of uncertain operations, then explicit continuation. A presentation projection can report unresolved IDs before attachment, but cannot reconcile or dispatch them. Completed durable outcomes remain intact; unobserved initiated effects may be uncertain. No rollback, hard preemption, or exactly-once claim. A cancelled in-memory conversation remains terminal per existing behavior; the same human frontend can be reused for other agents/new sessions.

## Minimal frontend integration

```csharp
var runtime = conversation.CreateAgent(host);
world.Add(runtime);
var interaction = new ConversationInteraction(conversation, runtime, human);
interaction.Inputs.Submit("Initial objective");
// Each owner tick:
interaction.Pump();
world.Tick(dt);
foreach (var viewEvent in interaction.Poll()) Render(viewEvent);
foreach (var requestEvent in human.DrainChanges()) Render(requestEvent);
// Input handlers may enqueue follow-up/steering, respond to exact request ID,
// remove pending input, or request cancellation. No world mutation from UI threads.
```

## Demonstration

`dotnet run --project samples/Dominatus.Llm.ConversationDemo -c Release -f net8.0 -- --interaction` (also net10.0). `InteractionDemo.cs` uses a single ordinary world for A–E, with conventional dialogue agent, unrelated heartbeat agent and deterministic streamed ConversationAgent; F creates and reopens a controlled temporary M4 fixture. No API credentials or external-effect operations.

```text
A: conventional dialogue resumed; unrelated agent kept ticking.
B: provisional assistant text observed before authoritative commit.
C: denied and core-policy-denied operations did not execute; approved read executed once.
D: steering applied after complete tool group; follow-up completed.
E: interrupted provisional stream; no new actuation; unrelated agent still ticking.
F: reopened uncertain operation visible; no reconciliation or redispatch from presentation.
```

## Requirement mapping

| ID | Concrete implementation and verification |
|---|---|
| M5.01/M5.09 | HumanInteraction async typed dialogue handlers; ConversationInteractionTests line/ask/choice, identity, invalid/foreign/stale replies, cancelled typed actuation and removed agent, unrelated heartbeat, existing Ariadne adventure suites. |
| M5.02/M5.03 | InteractionPresentation, ConversationInteraction projection, tests provisional/committed/nonstream/failed/cancelled text, tool events, usage/status; demo B/C. |
| M5.04/M5.05 | HumanInputQueue, Pump, ConversationAgent safe boundary, queue capacity/removal/order and preserved results; NativeConversationStreamingTests exercises durable steering for all three provider adapters. |
| M5.06 | Existing binder and authorization, exact request confirmation, recheck and core actuation policy. Denial, stale/duplicate response, changed grant and shared conventional policy tests, demo C. |
| M5.07 | Cancel/Pump, linked cancellation, pending confirmation cancellation, explicit typed dialogue cancellation, streaming/actuator cancellation and preserved durable results. |
| M5.08 | Status/Recovery snapshot projection plus M4 durable records; recovery test and demo F. |

## Actual qualification

**PASS for the accepted bounded, host-authorized Linux fixture baseline.** SDK 10.0.404, .NET 8 and .NET 10. Frozen release solution build succeeded with zero warnings and errors (incremental). All applicable regressions passed, including 31 existing Ariadne console/adventure, identity, lowering and presentation tests. No new skipped or weakened tests.

| Qualification set | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Frozen release solution (includes Ariadne) | 1,491 | 8 | 0 |
| Llm.OptFlow — net8.0 | 847 | 0 | 0 |
| Llm.OptFlow — net10.0 | 847 | 0 | 0 |
| Supplemental Context, ContextDogfood, Server, TinyTown, 2D/3D robotics, MonoGame RTS, SemanticKernel | 472 | 18 | 0 |
| **Total** | **3,657** | **26** | **0** |

M5 adds 18 cases per TFM (36 passing executions relative to M4's 829 LLM cases per TFM): conventional dialogue/request identity and cancellation, approval and existing shared core policy, streaming/failure/cancellation, nonstreaming, bounded queue and steering, durable result/uncertainty, context progress and three provider native steering fixtures. All six demonstration scenarios exited 0 on both frameworks. Prior M1, M2, M3 and M4 demonstrations also exited 0 on both frameworks. Existing live Stripe and authorized Linux OpenCV skips remain; no live provider credentials or account access used.

Commands: `dotnet build Dominatus.Release.slnx -c Release -m:1 /nr:false`; `dotnet test Dominatus.Release.slnx -c Release --no-build -m:1 /nr:false --blame-hang-timeout 2m --blame-hang-dump-type mini`; same diagnostics and serial build for Llm.OptFlow and eight supplemental suites. Logs: /tmp/m5-release-final-build.log, /tmp/m5-release-final-test.log, /tmp/m5-final-verification.log, /tmp/m5-final-extra-*.log, /tmp/m5-qualified-*.log. Samples used the M2 required trusted DOTNET_HOST_PATH for the earlier bounded coding fixture.

Incremental production C# relative to M4: HumanInteraction +113, InteractionPresentation +44, ConversationInteraction +117, ConversationAgent net +37 (594 vs 557), ConversationTool +5, ConversationProtocol net +4. **Net +320 library LOC**, excluding tests/docs and project reference. Sample +168, total +488 including demonstration. No new package or Core modification; frozen manifest and solution unchanged. `git diff --check` passed.

## Limitations and M6 handoff

- Owner-thread Pump/Poll and single cursor ownership required. Frontend must drain and correlate typed events, render untrusted text as data, and use trusted request identity for decisions. No global cross-event sequencing or replayable UI state, no remote frontend authentication. Human queue and approval requests are not durable; session recovery remains explicitly host controlled.
- Steering operates at complete model/tool-group boundaries, not immediate interruption of an already admitted operation or partial native response. If user needs immediate stop, cancel; side effects may already have happened.
- Nonblocking conventional handlers are opt-in; legacy dialogue failure semantics and synchronous adventure paths are unchanged. New async request occurrence recovery is not a new durable dialogue replay protocol.
- Usage is provider-reported when available; context status inherits M4 estimation limits. No live provider verification or physical robotics deployment.
- M6: use HumanInteraction and ConversationInteraction as the shared renderer-neutral surface for terminal/headless modes, route input/cancel to queue/IDs, pump on existing owner loop, render provisional/committed phases and tool/recovery facts distinctly. Use M4 trusted APIs for session selection/reopen/reconciliation, M7 host configuration for credentials and catalog. Do not give renderers authority to dispatch tools or change grants. Existing synchronous adventures can continue using their existing handlers.

No commits, pushes or publication; stop at M5.
