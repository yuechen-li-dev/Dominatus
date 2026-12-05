# Show HN M4 — Sessions, context and durable recovery

Baseline: `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`, continuing the accepted, uncommitted M0–M3 changes. M4 remains a bounded, host-authorized conversation application. It never replays a historical tool dispatch. No change to Core, OptFlow, Context, the release solution or the frozen 1.0 package manifest.

## Architecture and public API

- `src/Dominatus.Llm.OptFlow/ConversationSession.cs`: local `ConversationSession.Create(directory, workspace, provider, model, instructions, limits?, budget?)`, `List(directory)`, `Open(directory, id, workspace, provider, model)`, `Dispose()`. `Info` exposes `ConversationSessionInfo` (identity, version, timestamps, workspace, provider/model, revision, execution state/reason, current-objective tokens, accumulated reported input/output tokens and committed model turn count). `Transcript`, `CallEvents`, `UncertainOperations`, `Compaction`, `ContextBudget` and `ContextStatus` expose the committed record; no API key, client, policy or tool binder is serialized.
- `ConversationAgent.cs`: additive constructor `ConversationAgent(ILlmConversationClient client, ConversationSession session, IEnumerable<ConversationTool> tools)`. The old in-memory constructor and ordinary OptFlow behavior remain supported. Reopened sessions require a new host and an explicit `SubmitObjective` after completion or `Resume` after interruption. One attachment per opened session. Native HTTP clients additionally check their configured provider/model identity against the session; custom injected clients rely on the trusted host's identity declaration.
- `ConversationCallStage`: additive `Received`, `Validated`, `DispatchIntent`, `Reconciled`; the M1 in-memory event sequence is unchanged. The durable behavior uses the existing `ConversationCallEvent` log. `ConversationTool.Admit` records validation before invoking the host's authorization callback; persistence errors propagate rather than becoming permission decisions.
- `ConversationHistory.cs`: `ConversationContextBudget(MaxTokens, ReservedOutputTokens)`, `ConversationContextStatus`, `ConversationCompaction` (original transcript boundary, historical excerpt packet and `LlmContextPacketManifest`). No frontend dependencies.
- `Reconcile(callId, verifiedResult)` and `AbandonOperation(callId)` are trusted host APIs. They resolve a pending uncertain record without dispatching a command or granting authority. The original uncertainty remains visible in the call history.

The existing Dominatus world and owner tick continue scheduling both model and conventional agents. The M1/M3 model and tool dispatch paths, progress reporting, native adapters, cancellation and `IActuationPolicy` remain in place. No durable CLR stack or pending Task is restored. Storage writes are synchronous owner-tick barriers, so local I/O latency can delay a tick; no new scheduler or background runner.

## Existing infrastructure and persistence boundary

Inspected Core `Persistence/SaveFile.cs`, `DominatusCheckpoint.cs`, `DominatusCheckpointBuilder.cs`, `DominatusSave.cs`, `ReplayDriver.cs` and `ReplayLog.cs`: checkpoints represent stable runtime state, not CLR enumerator stacks; replay matches recorded external events to pending actuation identifiers, not proof of arbitrary side-effect completion. SaveFile writes directly, without an atomic revision/intent protocol. OptFlow pending operation identities intentionally are not a durable completed-result cache. The existing JSON LLM cassette (`JsonLlmCassette.cs`, decision/MAGI counterparts) stores hashed model responses, not external-operation outcomes. Reuse JSON serialization and the cassette's local temp/replace pattern, not the runtime checkpoint or response cache as an effect journal.

Session-specific persistence is therefore in the optional Llm.OptFlow package, not Core. No additional dependency: the existing Llm.Context reference supplies `LlmContextStore`, `LlmContextChunk`, `LlmContextLoadout`, `BuildPacket`, and `ToManifest`. Context container/store/manifest JSON are for context artifacts, not transactional conversation snapshots; the same packet manifest type is included in this local snapshot.

## Representation, integrity and durability

The host chooses a private local directory **outside all model-readable/writable tool roots**. There is no default OS path or automatic discovery. Each session is a canonical lowercase GUID in N format, stored as `<id>.session`. A persistent `<id>.session.lock` file provides a cooperative exclusive lifetime lease. List is metadata-only and does not execute anything; malformed sessions fail closed rather than silently skipping records. Open compares caller-supplied workspace, provider and model exactly; a host must canonicalize its own workspace identity, not derive it from untrusted content. No cross-provider translation.

Format version **1**: outer JSON envelope with base64-encoded UTF-8 JSON snapshot and SHA-256 checksum of those bytes. Snapshot contains metadata, instructions, limits, original provider-native JSON items, pending native call identities/arguments, ordered call events and results, current-objective start/counters, latest effective compaction and last context-budget status. The checksum detects accidental corruption, not forgery by an attacker who can rewrite the private directory. Native JSON values (including opaque signed/encrypted fields) survive serialization; lexical whitespace or escaping need not be identical. No credentials, transport headers, tool catalog or historical grants are captured as configuration.

Each authoritative boundary writes a new full snapshot at revision +1 to a unique same-directory temporary file, flushes it with `Flush(flushToDisk: true)`, then replaces the target by same-filesystem move. The previous complete snapshot stays authoritative until replacement. Incomplete temporary files are ignored on open/list; there is deliberately no automatic fallback to a potentially older authoritative revision. The exclusive lease and revision comparison prevent cooperative concurrent sessions overwriting a newer revision. A failed save faults the current handle and stops subsequent dispatch; reopen and inspect the last committed record. Owner-tick exceptions may surface to the host. Read validates size (48 MiB enclosing file/32 MiB payload write limit), checksum, metadata/version, lifecycle transitions, call identity matching, result envelopes, correlation and ordering, provider-native history where applicable, and budget/compaction boundaries. Invalid GUIDs and direct storage links are rejected.

On Unix a newly created directory uses owner-only permissions, and newly created lease/snapshot files use owner read/write. Existing directories/ancestors must be trusted; Windows uses OS ACL inheritance, not custom ACLs. These are local filesystem guarantees, not a defense against concurrent hostile mutation of the storage tree or a network filesystem with different locking/rename semantics. File data is flushed; parent-directory metadata is not explicitly flushed. No claim of power-loss durability, authenticated integrity, encryption, distributed transactions or exactly-once effects.

## Durable lifecycle and recovery

The agent commits a validated model turn as one revision with all native items and pending calls (Received), prior ResultConsumed records and observed usage. No provisional delta enters this transaction. Validated and Admitted/Denied record the independently performed validation and grant decisions; neither is a historical permission for another operation. DispatchIntent is flushed **before** DispatchInitiated and before the existing host dispatch. DispatchInitiated records the attempt boundary, DispatchAccepted records the runtime ID if available; neither proves execution. Completed observes the host's terminal response. ResultAvailable stores the structured result in a separate revision **before** appending its correlated function_call_output to the transcript and removing the pending call. ResultConsumed is committed only with the next accepted native model turn. OutcomeUncertain persists when an initiated operation lacks an observed durable result. The durable result rather than the in-memory actuation ID determines recovery. Failure/denial uses the existing structured M1/M2 result envelopes.

| Last durable point | Reopening behavior |
|---|---|
| New/completed session | Idle; host explicitly submits objective; original transcript and prior call identities retained. |
| Model requested / partial stream | Interrupted; only previous authoritative items remain; model attempt charged; host may explicitly Resume within remaining budget. |
| Validated native turn, Received/Validated/Admitted/Denied, no intent | No operation is dispatched from history; explicit Resume closes never-attempted calls with a correlated not-dispatched error. |
| DispatchIntent / Initiated / Accepted, or Completed without ResultAvailable | Uncertain even if operation might not have started; append OutcomeUncertain if not already present; no attachment until host resolves. |
| ResultAvailable, no transcript append | Recover exact durable structured result in pending group order during explicit Resume; zero dispatch. |
| Result appended, not yet consumed by accepted model turn | Preserve output; next model call receives it and commits ResultConsumed only upon acceptance. |
| Model response accepted, tool group complete | Persist native output and usage; terminal turn remains Completed; pending calls after crash never auto-dispatch. |
| Failed save / malformed record / conflicting identity or revision | Stop, do not overwrite newer revision, no dispatch from invalid record. |

On resumed objectives model attempts, tool attempts, token consumption and original UTC objective start are restored; offline time counts against elapsed allowance. A backwards clock or expired deadline terminates conservatively. New user objectives after normal completion receive the original M1 per-objective limits. Accumulated reported input/output totals reflect accepted turns only, nullable until reported (legacy nonzero counters are also accepted); missing usage and interrupted billing are not estimates of actual cost. Failed or exhausted objectives generally require a new session; reconciliation may make an interrupted history resumable, but does not reset counters or extend deadline.

### Host reconciliation example

```csharp
using var local = ConversationSession.Open(directory, sessionId, workspaceId, "anthropic", model);
foreach (var uncertain in local.UncertainOperations)
{
    // Trusted application verifies an observed outcome independently.
    // Never treat a model suggestion as evidence or permission.
    local.Reconcile(uncertain.CallId,
        JsonSerializer.SerializeToElement(new { ok = true, result = verifiedObservation }));
    // Alternatively, local.AbandonOperation(uncertain.CallId) records an
    // explicit failed/abandoned result without asserting no effect occurred.
}
var behavior = new ConversationAgent(client, local, currentHostTools);
world.Add(behavior.CreateAgent(host));
behavior.Resume(); // explicit; tick the ordinary world from the owner thread
```

Reconciliation admits a structured JSON result envelope with boolean ok and appropriate result/error property, associated with a presently uncertain native call ID. It is not an actuator, a permission restoration, a retry, or cryptographic evidence. The host may also abandon the session simply by never continuing it. Historical uncertainty remains in the log even after resolution. Independently proposed new calls must satisfy the current binder, host grant and actuation policy; the host must review possible repeated effects, even if the model gives them a new ID. No automatic replay of effects, compensating operation or rollback.

## Context budget and compaction

A configured context budget is independent of cumulative reported token consumption. The context library's existing packet selection/loadout budget is character-based; no existing provider tokenizer was found. Estimate input using UTF-8 byte counts of system instructions, tool schemas and native JSON items plus small per-item framing allowance, reserve output tokens, and cap requested output to the reservation and M1 remaining token budget. It is a conservative heuristic, not a guaranteed native model context limit; provider framing and tokenization can differ.

When the estimate exceeds budget, compact only at a complete conversation boundary before another model request. A safe candidate starts at a later user objective and retains the current objective and the largest feasible recent suffix of complete native exchanges. Older completed objectives become deterministic context chunks containing bounded user/assistant text and tool-result excerpts, prioritized by recency; the existing loadout and packet budget select whole chunks, recording included/omitted IDs and diagnostics. A fixed timestamp and ordering make equivalent input deterministic. Excerpts are explicitly labeled untrusted historical context and prepended to the first retained user item, **not** to system instructions. No extra model request or tool dispatch is introduced for compaction.

This starts a fresh model-facing provider context with a historical excerpt packet, not continuous provider hidden memory. Older opaque reasoning/signatures are excluded from the new context but preserved unchanged in the original transcript. Retained native messages and full tool-call/result groups are not rewritten. The latest effective boundary, packet text and manifest are persisted separately; previous original objectives and all tool records remain accessible. Unresolved calls are never compacted or sent to a new model request. If the current objective or retained complete group cannot fit (including the summary), stop with ResourceLimitReached/context_budget; packing errors produce Failed/context_compaction_failed. The deterministic excerpt mechanism cannot infer semantic relevance, and it may omit older decisions/constraints/results; original records and manifest are inspectable. It does not silently truncate the current objective or invent a summary of a tool's outcome. No within-current-objective compaction, semantic retrieval, model summarization or new tokenizer. A richer host-driven compaction policy is deferred, not a mandatory cognitive workflow.

## Minimal session usage

```csharp
using var session = ConversationSession.Create(directory, workspaceId, "openai", model,
    "Use only the current host-authorized capabilities.",
    new ConversationLimits(MaxModelTurns: 6),
    new ConversationContextBudget(MaxTokens: 24000, ReservedOutputTokens: 2048));
var conversation = new ConversationAgent(client, session, currentHostTools);
world.Add(conversation.CreateAgent(host));
conversation.SubmitObjective("Inspect the simulated task.");
// owner-thread world.Tick(dt); inspect session.Info, session.Transcript and CallEvents.
// Stop/dispose the original host before disposing the session lease.
// In a new host: Open(...), check UncertainOperations, attach a new behavior,
// then SubmitObjective after Completed, or Resume after Interrupted.
```

The session directory is plaintext-equivalent local history, potentially containing sensitive source, prompts, user input, tool results and opaque provider content. Do not put secrets into instructions or tool outputs. There is no automatic secret scrubber, keyring, encryption, retention expiration, remote sync or backup. Retain/delete session files under application/user policy after closing handles; do not delete lock files while another process may use them. Treat session data as untrusted content; storing it does not expand authority. Never place the session directory inside a model-authorized workspace root.

## Demonstration and verification mapping

`dotnet run --project samples/Dominatus.Llm.ConversationDemo -c Release -f net8.0 -- --sessions` (also net10.0). Deterministic simulated read-only clock, ordinary typed actuator/host, temporary local storage. A–E are implemented in `SessionDemo.cs`, including an actual subprocess exit with code 73 inside the simulated handler after durable intent. No API credentials or external effecting operation is needed. Scenario B interrupts after ResultAvailable before the next model request; the unit test additionally reconstructs the exact committed snapshot window before transcript append. Scenario E observes the owner-tick progress event before cancellation.

```text
A: reopened completed session; original correlated result retained.
B: durable unconsumed result observed; zero repeated operations.
C: abrupt child exit; uncertain intent required host reconciliation; zero repeated operations.
D: compacted 2 native items; original 4 items retained.
Provisional: Provisional clock text
E: interrupted stream reopened with only committed user item; zero admitted calls.
```

| Requirement | Concrete implementation and verification |
|---|---|
| M4.01, M4.02 | ConversationSession format, lease, atomic replace/checksum/revision; ConversationSessionTests create/list/reopen, identity, corrupt/version/temp and revision conflict. |
| M4.03, M4.04 | ConversationAgent durable call boundaries, ConversationHistory validation, pre-effect captured record, result-before-append simulation, failure, reconciliation/abandonment, duplicate prevention; demo actual abrupt exit. |
| M4.05 | Reopen/attach/explicit Resume, recover result ordering and charge previous attempts; normal continuation/current authority, interruption and restored-limit tests. |
| M4.06, M4.07 | ConversationHistory.Estimate/Compact and existing LlmContextStore/Loadout/Manifest; output reservation, safe complete groups, full transcript retained, overflow and authority tests. NativeConversationStreamingTests exercises compacted requests on three native adapters. |
| M4.08 | NativeConversationStreamingTests durable streamed native continuation and partial-turn cancellation for all three providers; existing M3 tests and demo E. |
| M4.09 | No persisted credentials/grants; strict GUID and workspace/provider/model identity, lease/revision checks, structured snapshot validation; tests conflict, checksum/version, malformed lifecycle and native client mismatch; current M1/M2 grant/policy retained. |
| M4.10 | Public API above; sample and tests exercise the host path, no terminal/Ariadne dependency. |

## Actual qualification

**PASS for the accepted bounded, host-authorized Linux fixture baseline.** SDK 10.0.404, .NET 8 and .NET 10. Frozen release solution build exited 0 (40 existing analyzer warnings during a clean rebuild, zero errors). No new runtime dependency and no added platform skips or weakened tests. The 26 existing Stripe live/OpenCV Linux skips remain.

| Qualification set | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Frozen release solution | 1,491 | 8 | 0 |
| Llm.OptFlow — net8.0 | 829 | 0 | 0 |
| Llm.OptFlow — net10.0 | 829 | 0 | 0 |
| Supplemental Context, ContextDogfood, Server, TinyTown, 2D/3D robotics, MonoGame RTS, SemanticKernel | 472 | 18 | 0 |
| **Total** | **3,621** | **26** | **0** |

M4 adds 26 test cases per TFM (52 passing executions relative to M3's 803 LLM tests per TFM). These include captured pre-effect snapshots, simulated result-before-append interruption, malformed/revision-conflicting record failure, reconciliation/abandonment and native adapter reopening/compaction/cancellation. All five M4 demo scenarios passed on both TFMs, including actual subprocess interruption; existing M1, M2 and M3 samples passed again. Initial M2 sample invocation lacked the required DOTNET_HOST_PATH; rerun with the explicitly trusted local SDK path passed on both frameworks. No live provider smoke performed or keys requested.

Commands: `dotnet build Dominatus.Release.slnx -c Release -m:1 /nr:false`; `dotnet test Dominatus.Release.slnx -c Release --no-build -m:1 /nr:false --blame-hang-timeout 2m --blame-hang-dump-type mini`; same hang diagnostics and serial MSBuild for `dotnet test tests/Dominatus.Llm.OptFlow.Tests -c Release` and eight supplemental suites. Logs: /tmp/m4-release-build.log, /tmp/m4-release-test.log, /tmp/m4-qualification-llm.log, /tmp/m4-qualified-extra-*.log, /tmp/m4-qualification-demo-*.log, /tmp/m4-m1-demo-*.log, /tmp/m4-m2-demo-final-*.log, /tmp/m4-m3-demo-*.log.

Incremental production C# relative to M3: ConversationSession +260, ConversationHistory +234, ConversationAgent net +184 (557 vs 373), ConversationTool net +3, LlmHttpTextClientBase net +2. **Approximately +683 net library LOC**; sample +212, total ~895 including demonstration. Tests/docs excluded. No new package, no Core changes, and no frozen manifest edits. `git diff --check` passed.

## Limitations and later work

- Linux local filesystem qualification, no Windows lock/replace/ACL or network-filesystem guarantee. No directory fsync/power-loss claim, encryption or tamper resistance. Persistent locks and orphan tmp files can be maintained manually after stopping all owners. Snapshot rewrites and validation cost grow with historical size; bounded storage limit deliberately fails closed. No general storage engine or replay framework.
- Durable events cannot establish whether an arbitrary external effect occurred in the interruption window. Recovery demands evidence from a trusted host; do not reconcile while an earlier actuator may still be active. New operations have current authorization, not historical permission. A host must stop/drain its active agent before releasing the lease.
- Compaction is deterministic bounded historical excerpts across objective boundaries, not a semantic memory or guarantee that all old constraints remain in the active context. No live provider validation/credential use. Token estimates and observed usage limitations above.
- M5 can project `Info`, context status, call lifecycle, reconciliation-required reason and provisional streams without changing session ownership. Human approval and reconciliation are host actions; no Ariadne changes in M4.
- M6 can use the public create/list/open APIs, owner-tick attach/continuation and structured metadata; host should choose a private session directory outside workspace roots and explicitly handle incompatible/corrupt sessions. No CLI session commands, background runner or discovery in M4.
- Deferred: potential more scalable append-only representation if snapshot cost becomes measurable, robust platform-specific qualification, optional host-selected historical context policy, per-request provider billing detail. No branches, cross-provider translation, embeddings, cloud sync, database or distributed transactions.

No commits, pushes or publication. Stop at M4.
