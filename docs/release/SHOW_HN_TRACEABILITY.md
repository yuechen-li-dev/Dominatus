# Show HN release requirements traceability — M0

Baseline: `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`. See [baseline](SHOW_HN_BASELINE.md) for evidence, classifications and actual qualification; [plan](SHOW_HN_IMPLEMENTATION_PLAN.md) for sequencing and estimates. This is a contract mapping, not a feature implementation.

**Existing** = requirement subset covered by source and tests; **Partial** = reusable but incomplete; **Missing** = implementation not found in the audited checkout. Every listed acceptance check is required future qualification unless explicitly marked baseline. Do not count a fixture as live provider access; do not count an ordinary actuation as completed external-effect durability. Milestone locations are recommendations, not newly created files.

Path shorthand: `Core` = `src/Dominatus.Core`; `OptFlow` = `src/Dominatus.OptFlow`; `LLM` = `src/Dominatus.Llm.OptFlow`; `Context` = `src/Dominatus.Llm.Context`; `Standard` = `src/Dominatus.Actuators.Standard`; `Ariadne` = `src/Ariadne.OptFlow`; `Server` = `src/Dominatus.Server`. Test filenames below refer to matching `tests/<package>.Tests/` projects; Core also owns OptFlow runtime tests, Ariadne uses `tests/Ariadne,ConsoleApp.Tests/`.

## M1 — General-purpose agent execution (PASS with accepted bounded/supervised qualification; M0 baseline below)

| Frozen requirement | Evidence and reuse | Remaining work / location |
|---|---|---|
| Reusable model/tool conversation via Dominatus | LLM `LlmConversation.cs`, `AnthropicConversationClient.cs`, `GeminiConversationClient.cs`, `ConversationProtocol.cs`: completed native turns, raw output and normalized calls. Core `Runtime/AiWorld.cs`, `AiAgent.cs`, `ActuatorHost.Async.cs`; OptFlow `Ai.cs`, `FlowDefinition.cs`. `LlmConversationTests`, `NativeConversationTests`, `AsyncActuationTests`. | No ordinary reusable conversation workflow consumer found. Compose a small optional LLM-layer behavior through existing HFSM/OptFlow and typed actuation, not a second scheduler. |
| Typed tool registration, argument validation & correlation | Core `Runtime/IActuationCommand.cs`, `IActuatorHandler.cs`, `ActuatorHost.cs` typed dispatch, IDs and policies; native adapters reject unknown/duplicate calls and non-object args. `ActuationTypedResultsTests`, `ActuatorHostPolicyTests`, native tests. | Missing provider-independent host-facing typed tool descriptor/binding/validation and call-ID-to-actuation/result mapping. Optional `src/Dominatus.Actuators.SemanticKernel/SemanticKernelToolCatalog.cs` projects granted SK function schemas; `SemanticKernelTypedAsyncTests.cs` confirms nested DTOs bind and produce structured JSON; reuse patterns without forcing SK into native app. Keep provider schemas at LLM boundary; use registered command types, avoid mandatory reflection. |
| Errors, cancellation, resources, follow-up | Async handler linked cancellation; `ActuationCompletedT.cs`, `LlmConversationTurn` usage, output cap, provider rejection. `AsyncActuationTests`, `EventAndCancelTests`, native tests. | App-level turn/usage/deadline policy, recoverable tool failures and user-request continuation; distinguish failure vs cancellation vs completed, no blind retry of side effects. Follow-up semantics coordinated with M5. |

**Location/dependencies:** Llm.OptFlow (optional layer) + ordinary application composition; existing Core/OptFlow only. If explicit OptFlow project reference is required, additive and review dependency graph. Provider/typed command authority set by host, not model. **Core changes:** no evidenced necessity. **Risks:** owner-thread mutation, duplicate vs unresolved calls, unbounded loops, model/provider mismatch; native adapters' differing result validation, unsupported model reasoning options. **Acceptance:** fixtures for multi-turn success and no-tool text, unknown/unregistered/invalid typed arguments cause no dispatch, exactly one correlated terminal result for each admitted call, mixed failed/success results, cancel during model/tool waits, resource exhaustion stops cleanly, follow-up after completion, conventional agent can tick during LLM I/O. Both TFMs.

### M1 implementation and verification — bounded, supervised contract (2026-12-03)

See [M1 implementation and qualification](SHOW_HN_M1.md) for the full requirement IDs M1.01–M1.08, public API, actual test counts, authority contract, lifecycle and M4 integration seam. The historical M0 table above is preserved.

- `src/Dominatus.Llm.OptFlow/ConversationAgent.cs`: host-owned in-memory transcript, observable execution, ordinary OptFlow/HFSM node, model and sequential tool dispatch using existing ActuatorHost/correlated completion, cancellation and limits, completed-objective continuation. Native items are preserved unchanged; client and provider/model fixed.
- `src/Dominatus.Llm.OptFlow/ConversationTool.cs`: immutable host-defined typed tool catalog binding, strict schema subset and capability-specific binder, mandatory independent typed authorization before dispatch, structured denials/failures; existing core policies still gate dispatch. Qualification uses bounded simulated/read-only tools, not real external coding effects.
- `tests/Dominatus.Llm.OptFlow.Tests/ConversationAgentTests.cs`: observable no-tool, multi-turn/batch, native adapter fixtures (three providers), follow-up, typed binding, schema/authority rejection, call identity, ordinary failure, cancellation, limits, unrelated conventional-agent progress and M4 lifecycle evidence.
- `samples/Dominatus.Llm.ConversationDemo/Program.cs`: three-step deterministic clock fixture; both supported TFMs, two existing typed standard time routes and custom comparison handler. No credentials or external effects.
- Fixture qualification: 29 new tests per TFM (58 pass executions), full LLM suite 741 pass per TFM, release solution 1,453 pass/8 skip, total 3,407 pass/26 prior skips/0 fail. No live provider claims.
- Core/OptFlow runtime unchanged. Only additive reference from optional LLM project to OptFlow; release manifest unchanged. M4 durable state remains distinct from pending identities (admitted / initiated / accepted / completed / result available / consumed / uncertain). Native streaming, real filesystem/process authority work, durable session and Ariadne/CLI requirements remain their original milestones.

## M2 — Standard coding tools (PASS, bounded workspace / fixed-operation qualification; M0 baseline below)

| Requirement | Evidence and reuse | Remaining work / location |
|---|---|---|
| Read and write | Standard `SandboxedFileContracts.cs`, `SandboxedFileResolver.cs`, `SandboxedFileActuationHandler.cs`; `StandardActuatorsTests` real temporary-directory read/write, overwrite guard, path rejection, byte caps, typed payloads. | Wrap existing handlers via M1 typed tool registration; improve conflict and root authority qualification as required. Bounded presentation of results. Do not replace file I/O subsystem. |
| Exact-match edit | Existing write with explicit overwrite, but no edit command, no expected content/version contract. | Add narrow conflict-aware edit to Standard; fail on stale/ambiguous/no match. Preservation of non-target text, line endings and appropriate encoding must be tested. |
| Platform shell and limits | Standard `Process/RunProcessCommand` in `ProcessCommands.cs`, `ProcessActuationHandler.cs`, `ProcessRequestResolver.cs`, `AllowedProcess.cs`, `ProcessActuatorOptions.cs`; tests in `ProcessActuatorsTests` verify argv without shell, timeout, caps, reaping, policy denial. | Existing allowed process is not a shell sandbox. Provide explicitly authorized platform-appropriate command surface via existing process infrastructure, not a second executor. Keep executable/cwd/output/time authority explicit; qualify inherited environment, links, and OS isolation limits. |

**Location/dependencies:** Standard for effect-specific operations; coding app for schema/presentation and host-supplied authorization. M1. **Core changes:** no. **Risks:** unauthorized filesystem/process effects, concurrent edits, child lifetime, credential leakage; a cwd or allowlist does not imply containment of arbitrary processes. **Acceptance:** temp workspace read/write text and exact edit, absent/ambiguous/stale edit leaves file unchanged, denied path/root/link/authority leaves outside files untouched; cross-platform process fixture, bounded stdout/stderr, nonzero status, timeout/cancel reaps children; authority refusals tested without external effects. Existing read/write/process coverage already passed; do not duplicate.

### M2 implementation and verification — bounded workspace / fixed operations

See [M2 implementation and qualification](SHOW_HN_M2.md) for actual results, M2.01–M2.06 requirements, public API, schemas, host policy, and residual risks. M0 evidence above retained.

- Standard `SandboxedTextEditing.cs`, `SandboxedFileContracts.cs`, `SandboxedFileResolver.cs` and existing handler: bounded range reads, strict common text encodings, explicit truncation, unique exact-match edit with revision check and same-directory atomic replacement, bounded write and link/path checks. `CodingFileTests.cs` exercises actual files.
- Existing `ProcessActuationHandler.cs`, `ProcessRequestResolver.cs`, `ProcessActuatorOptions.cs`: fixed reviewed operation through existing process path, environment opt-out, explicit output-limit typed detail and link/working directory checks. Existing timeout/cancel/reaping retained; `ProcessActuatorsTests.cs` qualifies actual processes.
- LLM `CodingTools.cs` uses M1 `ConversationTool.Create`, per-command authorizer and existing common core policy. No model-driven catalog, root, executable, argv, cwd or environment expansion; `shell` accepts only fixed operation name. `ConversationTool.cs` additive typed-failure projection. The same IActuationPolicy gates conventional and LLM commands, trusted C# policy changes reviewed through ordinary source workflow.
- `CodingToolsTests.cs` exercises correlation, denial, read-only, actual effects, immutable grants, output limits, cancellation and conventional-agent progress. `samples/Dominatus.Llm.CodingDemo/Program.cs` verifies temp workspace source text and actual fixed verifier process exit 1 then 0; no model-authored code execution.
- Qualification: 52 new passing executions, 3,459 total pass/26 existing skips/0 fail, both samples on net8/net10, local ten-package pack and smoke pass. Windows links and live providers not qualified.
- No Core, OptFlow, manifest or runtime changes; arbitrary shell command input not provided. M3 and subsequent requirements unchanged.

## M3 — Native streaming conversations (PASS, deterministic native protocol / bounded qualification; M0 baseline below)

| Requirement | Evidence and reuse | Remaining work / location |
|---|---|---|
| Incremental text | LLM `ILlmStreamingClient.cs`, `LlmStreamRecorder.cs`, `LlmStreamActuationHandler.cs`, `LlmStreamingModels.cs`, `Llm.Stream`; `LlmStreamingTests`, `LlmStreamStepTests` fake/gated chunks and terminal snapshot. | Existing contract is text-only and fake concrete streaming client; provider HTTP transport `HttpClientLlmTransport.cs` buffers responses. Add native conversation streaming support alongside existing interfaces. |
| Complete tool-call reconstruction/provider items | M1 native adapters already validate final native messages and preserve opaque reasoning/signatures. `NativeConversationTests`, `LlmConversationTests`. | Complete provider-specific parsing of stream terminal turn, preserving the existing native continuation envelope. No partial call accepted; final stop/status/arguments validated as with nonstreaming. |
| Cancellation | Core async progress/report and cancellation tests already pass. | Propagate cancellation through streaming transport and provider adapter; observable partial text, terminal failure; no tool effects from incomplete streams. |

**Location/dependencies:** Llm.OptFlow native adapter/transport extensions; existing owner-tick events, M1 turn contract; Server already observes text snapshots but no required API change. **Core changes:** none justified. **Risks:** provider protocol variants, fragmented UTF-8/JSON and tool fragments, missing terminal records, double completions, stale progress, signature preservation. **Acceptance:** deterministic streaming fixtures for each provider with incremental text, fragmented/multiple tool calls and native opaque items; disconnect/cancel/incomplete/invalid terminal never yields executable calls, final transcript continues same provider, progress before completion and chunk limits; existing text APIs/tests unchanged.

### M3 implementation and verification — native conversation streaming

See [M3 implementation and qualification](SHOW_HN_M3.md) for M3.01–M3.09, API, provider differences, actual tests, usage, cancellation, native transcript and M4/M5 integration boundaries. Historical M0 table retained.

- `src/Dominatus.Llm.OptFlow/NativeConversationStreaming.cs` adds optional ILlmStreamingConversationClient and response lifecycle, bounded SSE UTF-8 framing, sanitized failures. `ILlmHttpTransport.cs`/ `HttpClientLlmTransport.cs` use owned response streams and ResponseHeadersRead, old SendAsync unchanged.
- `OpenAiConversationStreaming.cs`, `AnthropicConversationStreaming.cs`, `GeminiConversationStreaming.cs`: documented Responses output item completion, Messages ordered content blocks/tool argument fragments/signatures, GenerateContent whole function-call parts/STOP. Native final parsers and history reused. Opaque reasoning/signatures retained; Gemini idless host correlation retained, repeated ambiguous calls rejected. No Interactions API or speculative execution.
- `ConversationAgent.cs`: existing async model actuation, Report + existing LlmStreamChunkAvailable for provisional text, owner tick commits only valid completed turn, cancellation boundary before tool dispatch. Native reported usage tracked once; existing limits, host authorization, IActuationPolicy, ConversationCallEvent, and nonstreaming fallback when streaming unsupported retained. Failed/interrupted streams do not commit partial assistant data or dispatch.
- `tests/Dominatus.Llm.OptFlow.Tests/NativeConversationStreamingTests.cs`: protocol reconstruction, native continuation, malformed/duplicate/unknown/incomplete rejection, cancellation/disposal and bounded framing, usage and owner-tick evidence plus common policy/authority.
- `samples/Dominatus.Llm.ConversationDemo/StreamingDemo.cs` extends M1 demo with gated native read-only clock fixture; one completed/correlated tool and cancelled partial invocation with zero effects. Both TFMs.
- Qualification: 55 new tests per TFM (110 passes), full LLM suite 803 per TFM, total 3,569 pass/26 existing skips/0 fail. No live credentials used, no Core or manifest changes. M4/M5 and subsequent milestones unchanged.

## M4 — Sessions, context and recovery (PASS, bounded Linux deterministic qualification)

See [SHOW_HN_M4.md](SHOW_HN_M4.md) for format, public APIs, explicit recovery and actual qualification.

| Requirement | Implementation / verification | Limits / subsequent dependencies |
|---|---|---|
| M4.01/M4.02/M4.10 session identity, persistence, API | `src/Dominatus.Llm.OptFlow/ConversationSession.cs` local checksummed versioned snapshot, lease, revision, identity and reopen/list; `ConversationSessionTests` creation, corruption, conflict, compatible continuation. | Trusted private directory, local replace + flushed file, no parent fsync or power-loss guarantee; M6 frontend uses this API. |
| M4.03/M4.04/M4.05 durable outcomes and explicit continuation | `ConversationAgent.cs` / `ConversationTool.cs` durable validation, intent, completion and result boundaries; `ConversationHistory.cs` validation; `ConversationSessionTests` captured intent, unconsumed result, duplicates and current authorization; `SessionDemo.cs` actual abrupt subprocess exit. | No historical redispatch, recovery requires trusted reconciliation, no exactly-once claim. Current host authorization remains required for every new invocation. M5 may surface reconciliation state. |
| M4.06/M4.07 bounded context | `ConversationHistory.cs` UTF-8 estimate/reservation, existing Llm.Context store/loadout and packet manifest; safe complete-objective boundary and original history preserved; budget, compaction, group and authority tests, three provider native fixture requests. | Deterministic excerpts, fresh provider context at compaction boundary; no semantic memory, old opaque items remain only in original history, current objective that cannot fit stops explicitly. |
| M4.08/M4.09 streaming and security | M3 model-turn commit boundary, native provider identity, partial-turn cancellation and durable native continuation in `NativeConversationStreamingTests.cs`; revision/authority/lifecycle tests. | No credentials/grants serialized, transcripts sensitive and unauthenticated plaintext-equivalent, host must keep directory outside tool roots. No background resumption. |

**Dependencies:** existing optional Llm.OptFlow / Llm.Context, M1–M3; no new package or Core changes. Existing checkpoints/replay/cassettes are not a durable external-effect cache. Qualification: 3,621 passed, 26 pre-existing skips, 0 failed; 26 new LLM cases per TFM. Five scenarios on net8/net10 including abrupt subprocess exit. Platform limits in M4 report. Frozen manifest unchanged.

## M5 — Ariadne interaction (PASS, bounded Linux deterministic qualification)

See [SHOW_HN_M5.md](SHOW_HN_M5.md) for public APIs, owner-thread integration, authority boundaries, actual test and demonstration evidence.

| Requirement | Implementation / verification | Limits / subsequent dependencies |
|---|---|---|
| M5.01/M5.02/M5.09 nonblocking human interaction | `src/Ariadne.OptFlow/HumanInteraction.cs` asynchronous existing Diag commands and fresh request IDs, `InteractionPresentation.cs` neutral phases/queue; `ConversationInteractionTests` typed dialogue, wrong/stale/duplicate responses, cancellation and conventional heartbeat; existing adventure tests. | Opt-in handlers; existing synchronous dialogue/operation identity/projector preserved. No mandatory LLM dependency. |
| M5.03/M5.08 conversation presentation/recovery | `src/Dominatus.Llm.OptFlow/ConversationInteraction.cs` projects M3 response/chunk and M1/M4 call events, status/context/recovery; streamed, nonstreamed, cancellation/failure and recovery tests; demo B/F. | Provisional output not authoritative; recovery projection has no authority to reconcile. One event cursor reader per type. |
| M5.04/M5.05 input/steering | HumanInputQueue, Pump and ConversationAgent safe boundary; queue/removal/ordering tests and all three native provider durable steering fixtures. | Separate FIFO steering/follow-up lanes; complete native tool group before steering; no reset of limits. |
| M5.06/M5.07 confirmation/cancellation | Typed host binder and authorization, additional Ariadne confirmation, recheck and existing core policy; denied/stale/duplicate/cancelled approval, preserved result and supported actuator cancellation tests; mixed-world demo A–F. | Confirmation not restored or authority grant; cancellation not rollback. |

**Dependencies:** optional Llm.OptFlow adapter depends on Ariadne.OptFlow; no Core or frozen manifest change. M6 consumes these semantic events and input/request identities, not a new execution loop. Qualification: 3,657 passed, 26 pre-existing skips, 0 failed; 18 new cases per TFM; six demo scenarios on both frameworks. Qualification and limitations in M5 report.

## M6 — Terminal and headless CLI (PASS, bounded Linux deterministic qualification)

See [SHOW_HN_M6.md](SHOW_HN_M6.md) for command reference, outcome/protocol definitions, authority boundary, actual interactive output and qualification.

| Requirement | Implementation / verification | Limits / dependencies |
|---|---|---|
| M6.01–.04 interactive and presentation | `src/Dominatus.Cli/{Application,Program,Terminal,Presentation}.cs`, shared M5 Pump/Poll and system Readline callback; `tests/Dominatus.Cli.Tests/test_cli.py` actual PTY for editing/multiline/history/resize/stream/exit. | Linux libreadline.so.8 interactive; no Windows qualification, no new renderer. |
| M6.05–.08 tool authority, session commands and CLI | `Options.cs`, existing CodingTools, M5 exact confirmation, M4 create/list/open/recovery. PTY approval/denial/stale/cancel, session switch, independent resume and recovery subprocess. `ReviewedFixture.cs` fixed text edit/write/verifier profile. | No live process or write grants; live exact selected read only; fixed fixture operation, no arbitrary shell. Current profile not restored from session. |
| M6.09–.11 headless, JSONL, cancellation | Same composition and existing owner tick, versioned per-event JSONL, exit codes, SIGINT/Ctrl+C, durable result test; independent test process validates framing/correlation/no decoration and exit status. | No RPC or auto-approval; M4 storage guarantees and uncertainty semantics unchanged. |
| M6.12/.13 embedding and credentials | Updated existing independent `SessionDemo.cs` with Ariadne Pump/Poll and continuation; existing native options and environment credential names; missing credential/fixture exclusion tests. | No live requests/credentials provisioned; M7 discovery and M10 distribution deferred. |

**Dependencies:** M1–M5, optional CLI executable added only to development solution. No Core/OptFlow/Ariadne/LLM library changes, no frozen manifest change. Qualification: 3,689 passed, 26 pre-existing skips, 0 failed; 16 new CLI subprocess/PTY tests per TFM. Qualification in M6 report.

## M7 — Configuration and trusted extensibility (PASS, bounded Linux deterministic qualification)

See [SHOW_HN_M7.md](SHOW_HN_M7.md) for strict preference precedence, trusted endpoint boundary, resource scope/metadata, extension example and qualification.

| Requirement | Implementation / verification | Limits / dependencies |
|---|---|---|
| M7.01–.03 configuration/credentials | CLI `Configuration.cs`, `Options.cs`, existing native client options/environment credentials; user/workspace/CLI precedence, narrowed workspace limits, strict malformed/authority rejection and official HTTPS origin/no-redirect policy. CLI configuration and missing-key tests. | No live credential provisioning, additional provider or custom proxy. |
| M7.04–.06 project/skill context | `ProjectResources.cs`, bounded UTF-8, selected file ancestor scope and explicit one-level skill root; existing LlmContextStore/loadout/manifest, `ConversationAgent.ConfigureRequest` model-facing only and M4 estimates. CLI provenance/omission/path/PTY skill and native three-provider request tests. | Ephemeral contextual packet, no tool registration or script execution; budget/authority independent. |
| M7.07–.09 trusted composition and CLI | Independent `ExtensionDemo.cs` shared pure typed actuator with conventional and deterministic LLM agent, existing host/core policy, correlation and Ariadne; untrusted resource denial and session reauthorization tests. `config/resources/skills`, /skill and additive v1 events. | M2/M6 profiles unchanged; no dynamic plugins, expanded live write/process grant or model-owned policy. |

**Dependencies:** M1–M6, existing Llm.Context; no Core, new package or frozen manifest changes. M10 retains GNU Readline runtime/license and Windows terminal qualification concerns. Qualification: 3,717 passed, 26 pre-existing skips, 0 failed; 14 new cases per TFM, six demonstrations. Qualification in M7 report.

## M8 — Unified architecture demonstrations (Implemented; Linux fixture-qualified)

- **M8.01 coding:** reused M2 fixed source-text verifier in `samples/Dominatus.Llm.CodingDemo/Program.cs`, M3 streaming, M4 session and M5 interaction; verifies read/edit/create/failed fixed operation/correction/passing operation, independent exact source checks, new host and session continuation with no repeated effects. Existing CLI `fixture-coding` profile verified independently: four tool results then zero dispatch on process-level reopen. No CLI or process authority expansion; fixture-only, not a model-authored build or live coding claim.
- **M8.02 and .04 game/mixed:** `samples/Dominatus.TinyTown/{TinyTownDemo,TownReporter,Program}.cs` conventional no-model mode, optional ordinary ConversationAgent crier with actual observed townie state, mailbox/OptFlow conventional clerk and typed activity notice with shared IActuationPolicy. Cooperative mode gates a denied proposal, an admitted proposal and a human-approved but policy-denied proposal via Ariadne; exactly one notice delivered, result IDs and actual conventional progress verified while model and human pending. New tests in `tests/Dominatus.TinyTown.Tests/TinyTownDemoTests.cs`: 22 pass including prior 19. Existing M7 extension and M5 interaction sample modes pass both TFMs.
- **M8.03 simulated robotics:** existing `samples/Dominatus.Robotics.Quadcopter/QuadcopterAttitudeController.cs` unchanged; `SupervisoryDemo.cs` ordinary supervisor uses Ariadne nonblocking choice at existing simulated roll/rate tolerance, existing control commands continue while awaiting human, trusted BB transition only after stable recheck. Decline and approve verified, no model/raw motor dispatch. `tests/Dominatus.Robotics.Quadcopter.Tests/QuadcopterAttitudeControllerTests.cs`: 16 pass across net8.0/net10.0 (4 new). Existing 3D tests 36 pass, 18 previously authorized OpenCV skips; no additional platform skips. Simulation, not physical deployment or certification.
- **M8.05–.07 evidence and entry points:** [SHOW_HN_M8.md](SHOW_HN_M8.md) documents commands, observed output, actual results, architecture reuse matrix and source excerpts. TinyTown is headless/net10.0; Godot scene scripts unavailable in installed non-.NET engine, no display/GUI evidence, existing MonoGame simulation tests pass (24). No live provider qualification. Linux regressions **3,726 passed / 26 existing skips / 0 failed**, including 1,491 release, 1,700 LLM, 479 supplemental and 56 CLI subprocess/PTY cases with 9 additional executions. No test weakening. **Core changes:** none. All additions sample-only, no new engine, package manifest or production permission changes. M9 comparative corpus and M10 graphical/distribution qualification remain later work.

## M9 — Qualification (PASS, bounded Linux developer preview; not live parity)

- **Evidence:** [M9 report](SHOW_HN_M9.md), [consolidated qualification](SHOW_HN_QUALIFICATION.md), [pinned Pi comparison](SHOW_HN_PI_COMPARISON.md), [frozen corpus](SHOW_HN_M9_CORPUS.md), [input source fingerprint](SHOW_HN_M9_INPUTS.sha256). 3730 passed / 26 existing skips / 0 failed; 1941 framework-normalized case instances including skips (1940 display names), 12/12 deterministic corpus executions. Local ten-package 1.0 smoke plus legacy package smoke passed. No Core or production changes in M9.
- **Comparison:** Pi commit `618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc` actual 40 agent-loop fixture tests and 1 selected-file read subset; remaining T2–T6 matched runtime comparisons unqualified. No credentials, no live model performance claim; no graphical/Windows claims.
- **Release decision:** no demonstrated critical blocker in accepted scope. Original broad coding-agent goal partially satisfied: shipped live CLI only selected-file read/profile; fixed fixture edits/verification not live coding. M10 explicitly bounded Linux preview distribution recommended, not unrestricted Pi parity. No new amendment or broader grants.

## M10 — Documentation and distribution (Partial)

- **Reuse / evidence:** `README.md`, `docs/user/ARCHITECTURE.md`, `docs/INDEX.md`, sample READMEs, 1.0 package manifest/checklist/upgrade guide and `.github/workflows/publish-nuget.yml`. Pack all ten approved packages and run package-only smoke: passed on Linux. Existing publishing is explicit/manual/OIDC; no coding CLI packaging.
- **Missing:** Show HN-focused README/quickstart, architecture overview and extension example, demo instructions, limitations/platform/provider matrix, source build, convenient CLI distribution and preview package manifest with LLM dependencies deliberately included and tested.
- **Location/deps:** docs/release, README, package/CI definitions and thin app CLI project. M1–M9 qualify before distribution. Preserve existing 1.0 release workflow/API/TFMs; additive preview gate and manifest. **Core changes:** none. **Risks:** wrong version/dependency graph, missing generated analyzer or runtime assets, conflating preview with 1.0, transitive dependencies and installation friction. **Acceptance:** clean source build, package-only install and run on supported platforms, CLI help/headless quickstart on fresh environment, C# external tool sample, docs match shipped command and stated limitations; dry-run publishing without actual publication until authorized.

## Summary of necessity

No M1–M10 requirement at baseline demonstrates a need for new Core scheduling, event buses, lifecycle, persistence formats, utility scoring or HFSM machinery. Application orchestration and extension of existing seams are the remaining work. Preserve APIs/TFMs, avoid competing abstractions, and investigate Core changes only when an acceptance test demonstrates a minimal missing primitive. Any such change needs an explicit rationale and compatibility regression.


## M9 final evidence-level overlay (2026-12-04)

Historical M0 reuse/missing tables above remain context, not current claims. Every mapped requirement group is audited below against actual M9 results. Status vocabulary: **I** verified implementation by source; **D** verified deterministic execution (Linux and specified TFMs), including real bounded local subprocess/PTY/bytes where indicated; **L** verified live execution (none for LLM/providers); **P** partially satisfied relative to original broader intent; **U** unqualified; **X** deferred under accepted contract. I+D never imply L. See original detailed requirement IDs in each M1–M8 report and exact test names, counts and limits in consolidated qualification. No silent contract expansion.

| Requirement(s) | Status | Current implementation and M9 execution | Limitation / remaining work |
|---|---|---|---|
| M1.01–.02 reusable loop/typed registration | I+D | LLM/ConversationAgent.cs + ConversationTool.cs; ConversationAgentTests and clock fixture, T2/T5 | Ordinary optional agent; schema subset; trusted C# host only |
| M1.03, .04 admission/correlation/batch | I+D | schema, explicit authorization and core policy, M1 sequential groups; CodingToolsTests, native and negative cases | no model grant or parallel dispatch; accepted authority clarification ARCH-04 |
| M1.05–.08 limits/cancel/follow-up/lifecycle | I+D | ConversationLimits, state/events, cancellation, persistent outcomes; ConversationAgentTests, M4 tests | cancellation not rollback; uncertainty modeled |
| M2.01–.03 file read/write/exact edit | I+D, P (live CLI breadth) | Standard resolver/contracts/editing and CodingTools; 444 Standard passes, T1–T4 bytes and conflicts | host-scoped text only; live CLI selected read, not broad arbitrary live mutation; Windows links U |
| M2.04 platform shell and limits | I+D, P (original general shell) | Standard process handler, fixed preapproved op; T3/T4, time/output/cancel tests | accepted named-operation contract, no model argv or unrestricted process; cwd not OS sandbox |
| M2.05–.06 authority/failure/result | I+D | immutable catalog, typed result/failure; denied no effect, ordinary failure then recovery T5 | residual filesystem races and subprocess privileges documented |
| M3.01–.04 native streaming contracts/providers | I+D, L unavailable | ILlmStreamingConversationClient, native OpenAI/Anthropic/Gemini adapters, NativeConversationStreamingTests | protocol fixtures not actual API credentials; Gemini whole parts vs fragment streams (accepted) |
| M3.05–.09 framing/agent integration/progress/cancellation/usage | I+D | transport/owner-tick completion, native correlation, cancellation and usage tests, real stream framing and CLI | provider reported usage may be absent/not budget exact; L unavailable |
| M4.01,.02,.10 session identity, storage, API | I+D | ConversationSession checksums/revision/lease/compatible resume; session and CLI tests | trusted local storage; no encryption/tamper or power-loss claim |
| M4.03–.05 durable effect lifecycle/resume | I+D | intent, result, consumed/uncertain, SessionDemo child abrupt exit 73 + explicit reconcile; no repeat | no automatic recovery of unknown effects/exactly-once |
| M4.06–.07 context budget/compaction | I+D, P (semantic quality) | ConversationHistory, Llm.Context packet; T6 and tripartite native tests | deterministic excerpts, not model semantic summary; original retained; no cross-provider portability X |
| M4.08–.09 stream and security | I+D | native partial cancellation, no committed provisional, identity/current grants | no credentials serialized; transcript may contain sensitive data |
| M5.01,.02,.09 nonblocking human/conventional interaction | I+D | Ariadne/HumanInteraction.cs, InteractionPresentation.cs, M5 A; 31 existing Ariadne tests | synchronous app retained; frontend has no execution authority |
| M5.03,.08 presentation/recovery | I+D | ConversationInteraction, stream and uncertain projection | display cannot reconcile |
| M5.04,.05 input/steering | I+D | HumanInputQueue, safe group boundaries and FIFO; PTY/native fixtures | no partial native group injection |
| M5.06,.07 approval/cancellation | I+D | exact confirmation ID, recheck and independent core veto; M5 C–E | approval additional veto, no grant |
| M6.01–.04,.07 terminal/editing/presentation | I+D Linux, U Windows | CLI/Terminal + Presentation, 56 total subprocess/PTY tests | GNU Readline native availability/licensing M10 |
| M6.05–.08 tool authority/sessions/CLI | I+D, P broad shell | CLI profiles, M4 session, fixture-only verify, real reopen | fixed read-only live profile, no generic command execution |
| M6.09–.11 headless/JSONL/cancel | I+D | CLI/Pump, protocol v1, signals, durable state | no Pi RPC or universal Windows signal support |
| M6.12–.13 embedding/credential config | I+D, U live | independent sample, missing-key/fixture exclusion | no subscription auth X |
| M7.01–.03 configuration | I+D, U live | CLI/Configuration, Options, strict official origins/preference authority | no proxy/custom provider or credentials expansion |
| M7.04–.06 project instructions/skills | I+D | CLI/ProjectResources, Llm.Context and model-facing packet | bounded scope, context only, no executable skill |
| M7.07–.09 extension/safety/CLI | I+D | independent ExtensionDemo, actual shared typed handler, resource denial | no dynamic loading X |
| M8.01 coding harness | I+D, P live capability | CodingDemo + CLI T1–T5; actual bytes, fail/correct, no repeat | deterministic only, not live reasoning/maintenance |
| M8.02 game AI | I+D, U graphics | TinyTown conventional LLM count 0, optional observed state and notice | net10 headless, conventional effects existing host-state logic, no actual graphical capture |
| M8.03 robot | I+D simulated, U Windows 3D | 2D controller unchanged, review yes/no both TFMs, 7 commands during wait | simulation only; 18 authorized native Linux skips, no hardware/safety certification |
| M8.04–.07 mixed/evidence/entry points | I+D | TownReporter mailbox + Ariadne, 18 model-pending and 93 human-pending actions, exactly one publication; reports | scripted decisions, no live/graphic claims |
| M9.01–.05 revisions/regression/capabilities/corpus | I+D | input manifest, full counts and 12/12 outcomes, comparison matrix | one fingerprint, not reproducible binary guarantee |
| M9.06–.07 reference/runtime/live | I+D selected subset; U matched T2–T6 and L | pinned Pi 40+1 pass; no credentials | no parity claim |
| M9.08–.10 recovery/authority/autonomy | I+D | actual abrupt subprocess, current-grant/denials, full M8 replay | no unsupported real-world effects |
| M9.11–.14 audit/overhead/blockers/traceability | I+D evidence, U isolated comparative performance | measured baseline LOC, unchanged boundaries, process-level wall durations one sample each | no optimizations; narrow release claims |
| M10 documentation/quickstart/preview distribution | P + X until M10 | existing 1.0 smoke I+D, M0–M9 reports source evidence | not completed; preview packaging/CLI install, GNU Readline licensing, Windows decision and public README remain M10 |

No verified live execution of model inference anywhere in this matrix. Original general-purpose agent/tool loop, native fixtures, durable local sessions and mixed execution pass under accepted authority. Original live Pi-like coding productivity, wider discovery, arbitrary live shell/write and comparable real-model benchmark remain unsupported or unqualified, not concealed by PASS; explicit release decision is bounded Linux preview. All accepted M0–M8 limitations remain. No new amendment required unless scope/claims are broadened.
