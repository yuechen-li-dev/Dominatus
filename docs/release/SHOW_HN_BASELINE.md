# Show HN release baseline — M0

Audit date: 2026-12-03 UTC. Scope: repository inventory and qualification only, plus the user-authorized Linux-only test skip exception after the unmodified baseline run. The frozen M1–M10 names below are **Show HN** milestones, not the older numbered milestones in repository docs.

## 1. Repository and qualification boundary

- Remote: https://github.com/yuechen-li-dev/Dominatus ; branch `master`, commit `7b52df3024656ec811b9b1ceb4208cd2464eb6ab` (2026-10-20, “Add Dominatus campaign systems and improve combat UI”).
- The selected workspace initially contained no repository (including an empty top-level `.git` placeholder; `git rev-parse` failed). A read-only remote discovery identified this repository; a shallow clone was made at `/workspace/Dominatus`. Starting clone status: `## master...origin/master`, no tracked modifications or untracked files. This is the remote baseline, **not** a claim about any unconnected local branch or uncommitted work on another computer.
- `AGENTS.md` requires convergence or an honest evidence-based stop. The initial baseline was tested unchanged. Subsequently the user explicitly requested Linux skips for unrunnable tests; the only test changes are described in §2. No product modifications, commits, pushes, tags, publication or external effects were made for M0.

### Boundaries and frameworks

| Boundary | Existing projects |
|---|---|
| Approved 1.0 manifest / release solution | Core, OptFlow, UtilityLite (compatibility), Ariadne.OptFlow, Actuators.Standard, Actuators.HomeAssistant, Actuators.Audio, Actuators.Payments, Actuators.Payments.Stripe, Actuators.Payments.PayPal. All target net8.0 and net10.0. |
| Compiler/authoring | OptFlow.Generators targets netstandard2.0; referenced as analyzer, not runtime library. OptFlow depends on Core; UtilityLite forwards compatibility types to OptFlow. |
| LLM / context / server preview | Llm.OptFlow (Core + Llm.Context), Llm.Context, Server (Core + Llm.OptFlow + ASP.NET Core). All multi-target net8.0/net10.0; Llm.OptFlow and Server declare 0.2.1-preview. Not in release solution or 1.0 manifest. |
| Human frontends | Ariadne.OptFlow depends on Core + OptFlow; Ariadne.ConsoleApp is net8.0 executable, referenced by net10.0 Ariadne console tests. |
| Other preview libraries | Assets.Toml, SpriteForge, MonoGameConn, Actuators.SemanticKernel (net8.0/net10.0); GodotConn (net8.0); StrideConn (net10.0). |
| Samples, templates, tools | Conventional game/engine examples (TinyTown, FishTank, Godot, Stride, MonoGame RTS, RTSBenchmark); simulated Quadcopter and Quadcopter3D (shared plant, conventional and Dominatus controllers), LLM DemoConsole/ContextDogfood, SemanticKernel demonstrations, HomeAssistant/PR templates, sprite tools. These are not release packages. Full `Dominatus.slnx` includes platform/engine projects and nonrelease tests. |

Source of truth: `Dominatus.Release.slnx`, `Dominatus.slnx`, each `src/*/*.csproj`, `tests/*/*.csproj`, `docs/release/DOMINATUS_1_0_PACKAGE_MANIFEST.md`. Release lists 10 library projects and 10 test projects (18 target-framework runs; generator and Ariadne tests net10.0-only). Transitive generator, ConsoleApp and process test tool build as dependencies. Preserve these TFMs and existing API signatures.

### Build/test and distribution entry points

- Release workflow `.github/workflows/publish-nuget.yml`: Windows, .NET SDK 10, restore/build/test release solution, hang diagnostics, pack only ten manifest packages at 1.0.0; inspect analyzer in nupkg; restore/run `tests/Dominatus.Release.PackageSmoke` from isolated local feed. Optional manual NuGet OIDC publishing and GitHub release; workflow freezes 1.0.0. No publish operation performed.
- `.github/workflows/dotnet-test-libraries.yml`: Ubuntu .NET 8, iterates **src** projects on main pushes/PRs; does not substitute for explicit test-project qualification and is not aligned with net10.0 or current master branch. Record as qualification debt, not automatic CI change in M0.
- `tests/Dominatus.Actuators.Standard.PackageSmoke` and `tests/Dominatus.Release.PackageSmoke` are executable package consumers, not xUnit suites. No `PackAsTool` or `ToolCommandName` found in project files. Existing console adventures and sample executables are not coding-agent CLI distribution.
- No tracked nupkg/snupkg or artifacts directory found. GitHub public releases API returned one release, tag `demo` (2026-04-10), asset `Dominatus.FishTank-win-x64.zip`. Remote tag resolves to `eb706712e106710a678be9c94fe5936e141642e0`. Public NuGet flat-container version indexes queried 2026-12-03: all ten manifest IDs list 1.0.0; Llm.OptFlow, Llm.Context and Server each list 0.4.0 as latest version returned, not 1.0.0. Current source project metadata differs from already published preview versions; deliberate version/dependency selection is needed for Show HN. This is registry metadata, not a verification that the published binaries match this commit. Local package validation below is separate from public publishing.
- Key decisions: `docs/user/ARCHITECTURE.md` (world tick, HFSM, typed effects, persistence); `docs/architecture/OPTFLOW_SOURCE_GENERATION.md`; `docs/user/OPTFLOW_1_0_DURABLE_OPERATION_SITES.md` (pending-only); `docs/actuators/ASYNC-ACTUATION.md` (owner tick); `docs/user/ACTUATION_POLICY.md`; `docs/user/PERSISTENCE_CHECKPOINT_REVIEW.md`; `docs/llm/LLM_CONVERSATIONS.md` (host-owned transcript, no provider effects/streaming); `docs/llm/LLM_V1_M9a_STREAMING.md`, `M9b_STREAM_HELPER`, `M10a_RANKED_CLIENT`, `M10b_RANKED_CLIENT_AVAILABILITY`, `M11a_OPENROUTER_CLIENT` (same directory, full filename prefixes LLM_V1_); context M0–M5 docs there; `docs/user/ARIADNE_STABLE_OPERATION_IDENTITY.md`, `docs/Ariadne/dialogue-lowering.md`; `docs/server/DOMINATUS_SERVER_M{0,1_STREAMS,2_STREAM_SSE}.md` (actual M0 filename DOMINATUS_SERVER_M0.md); and 1.0 release checklist/notes/upgrade guide.
- Historical docs describe previous contracts; implementation and tests take precedence.

## 2. Actual qualification

Linux x64 cloud environment. Initially no dotnet; downloaded SDK 10.0.404 and .NET 8 runtime 8.0.34 under /tmp/dominatus-sdk; SDK includes 10 runtime. Installed ASP.NET Core 8 runtime 8.0.34 for supplemental server tests. First restore in restricted shell failed before evaluating projects: `System.IO.IOException ... 'NuGet-Migrations'` at named mutex initialization. Retried with authorized full command execution (no repository changes), isolated CLI home and NuGet package cache under /tmp. Restore exit 0; release build exit 0, **40 warnings, 0 errors**, 20.03 s (existing xUnit1051 warnings in Stripe tests). Release test exit 0. The VSTEST artifacts-directory warning is nonfatal.

Commands (from clone root, temporary SDK on PATH; DOTNET_ROOT and DOTNET_HOST_PATH point to it):

```sh
dotnet restore Dominatus.Release.slnx
dotnet build Dominatus.Release.slnx -c Release --no-restore
dotnet test Dominatus.Release.slnx -c Release --no-build --blame-hang-timeout 2m --blame-hang-dump-type mini
```

Counts are executions by TFM, not unique test methods. Explicit skips are not successes.

| Suite (tests project suffix) | net8.0 pass/skip/fail | net10.0 pass/skip/fail |
|---|---:|---:|
| Dominatus.Core.Tests | 264/0/0 | 264/0/0 |
| Dominatus.OptFlow.Generators.Tests | — | 26/0/0 |
| Dominatus.UtilityLite.Tests | 33/0/0 | 33/0/0 |
| Ariadne,ConsoleApp.Tests | — | 31/0/0 |
| Dominatus.Actuators.Standard.Tests | 203/0/0 | 203/0/0 |
| Dominatus.Actuators.HomeAssistant.Tests | 60/0/0 | 60/0/0 |
| Dominatus.Actuators.Audio.Tests | 50/0/0 | 50/0/0 |
| Dominatus.Actuators.Payments.Tests | 29/0/0 | 29/0/0 |
| Dominatus.Actuators.Payments.Stripe.Tests | 38/4/0 | 38/4/0 |
| Dominatus.Actuators.Payments.PayPal.Tests | 21/0/0 | 21/0/0 |
| **Release total** | **698/4/0** | **755/4/0** |

**Release: 1,453 passed, 8 skipped, 0 failed (1,461 total).** Stripe live smoke (checkout, destination charge, payment intent create/cancel and status) skipped on both TFMs. No live payment operations or provider calls requested. Linux is not a Windows release workflow execution.

### Supplemental Show HN-relevant suites (not in the release solution), original qualification

Each executed with `dotnet test tests/Dominatus.<name>.Tests/Dominatus.<name>.Tests.csproj -c Release --blame-hang-timeout 2m --blame-hang-dump-type mini` (restore/build included).

| Suite suffix | net8.0 pass/skip/fail | net10.0 pass/skip/fail | Exit |
|---|---:|---:|---:|
| Llm.OptFlow | 712/0/0 | 712/0/0 | 0 |
| Llm.Context | 70/0/0 | 70/0/0 | 0 |
| Llm.ContextDogfood | — | 23/0/0 | 0 |
| Server | 39/0/0 | 39/0/0 | 0 |
| TinyTown | — | 19/0/0 | 0 |
| Robotics.Quadcopter | 6/0/0 | 6/0/0 | 0 |
| Robotics.Quadcopter3D | 18/0/17 | 18/0/17 | 1 |
| MonoGameRtsDemo | — | 24/0/0 | 0 |
| Actuators.SemanticKernel | 70/0/0 | 70/0/0 | 0 |

Original supplemental baseline: **1,896 passed, 34 failed, 0 skipped (1,930 total)**. Aggregate original release + supplemental: **3,349 passed, 34 failed, 8 skipped (3,391 executions)**.

All 34 3D failures have the same native loader root, `TypeInitializationException` / `DllNotFoundException: OpenCvSharpExtern`, e.g. `SharedSimulationTests.OpenCvPipeline_RecoversSyntheticHorizon` at `VisionPipeline.Render` line 11; nominal controller, known fault, anomaly, emergency disarm, pending vision replay, checkpoint and comparison/measurement tests also affected. `samples/Dominatus.Robotics.Quadcopter3D.Shared/Dominatus.Robotics.Quadcopter3D.Shared.csproj` references OpenCvSharp4 and **OpenCvSharp4.runtime.win**, both 4.10.0.20241108. Build output contains only win-x64/win-x86 native DLLs and no Linux .so. This is a specific platform dependency blocker, not evidence the controller assertions pass or fail on the supported Windows runtime. No test edits were made for this original baseline run, and no native libraries were substituted. Windows remains unverified; rerun on Windows before demonstrating 3D. The simpler 2D simulated suite passed both TFMs. Full nonrelease solution, graphical desktop samples and unrelated tests were not run; no full-system Windows or live LLM verification performed.

### User-authorized Linux-only qualification adjustment

After the original failure was isolated, the user requested explicitly that unrunnable tests skip on Linux. Added `tests/Dominatus.Robotics.Quadcopter3D.Tests/OpenCvPlatformAttributes.cs` with two xUnit attributes which set Skip only on Linux and an explanatory native-runtime reason. Changed only the attribute on nine methods in `ConventionalAndComparisonTests.cs`, `DominatusControllerTests.cs`, `MeasurementTests.cs` and `SharedSimulationTests.cs`. These are exactly the affected methods; all assertions, inline data, test bodies, product source and dependencies are unchanged. All other tests remain enabled. Windows behavior is unchanged by the attribute (no skip assigned); execution on Windows remains unverified.

Reran the 3D suite with the same test command plus `--no-restore`. Exit 0 on both TFMs:

| Suite rerun | net8.0 pass/skip/fail | net10.0 pass/skip/fail |
|---|---:|---:|
| Robotics.Quadcopter3D, Linux conditional skips | 18/9/0 | 18/9/0 |

xUnit reports each skipped theory as one skipped test instead of expanding its 2 or 8 rows. Thus 17 originally failing cases per TFM became 9 reported skips per TFM; no passing test was suppressed. Original 34 failure executions remain explicitly recorded above. Final combined applicable result (replace original 3D outcome with rerun, do not double count): **3,349 passed, 26 skipped, 0 failed (3,375 reported test cases)**. Skips = 8 Stripe live plus 18 reported Linux/OpenCV skips. Windows 3D evidence is still outstanding. This is a narrow test-only exception to M0 at the user's request, not product implementation or a claim that Windows-specific cases passed.

### Local release artifact check

Pack loop matching the ten-entry manifest (each `dotnet pack src/<package>/<package>.csproj -c Release --no-restore -o /tmp/dominatus-packages /p:Version=1.0.0`): exit 0, ten local nupkg files. Inspected the OptFlow archive: `analyzers/dotnet/cs/Dominatus.OptFlow.Generators.dll` present, no generator under lib; net8.0 and net10.0 runtime DLLs present. With separate `NUGET_PACKAGES=/tmp/dominatus-smoke-nuget`, restore `tests/Dominatus.Release.PackageSmoke/Dominatus.Release.PackageSmoke.csproj --source /tmp/dominatus-packages` then `dotnet run --project tests/Dominatus.Release.PackageSmoke/Dominatus.Release.PackageSmoke.csproj -c Release --no-restore`: exit 0, printed **Dominatus release package smoke: OK**. No packages pushed. This executable smoke is not added to xUnit test counts.

Local command logs: `/tmp/dominatus-restore.log` (first attempt), `/tmp/dominatus-restore-retry.log`, `/tmp/dominatus-build.log`, `/tmp/dominatus-test.log`, `/tmp/dominatus-extra-<name>.log`, and `/tmp/dominatus-robotics-linux-rerun.log`.

The release gate passed; M0 is **PASS for the agreed Linux baseline** after the user-authorized explicit platform skips. The audit and planning documents are complete. This status does not qualify the Windows 3D sample, live providers, or unconnected local worktrees.

## 3. Implementation-backed capability inventory

Classification: **Verified existing** means source behavior and supporting assertion-bearing tests exist, not that a live provider or hardware was exercised. **Partial** means the existing mechanism is useful but the release-facing capability is incomplete; **Missing** means no suitable implementation found in examined source; **Unverified** means evidence insufficient. Paths relative to root. Test outcomes are in §2; fixtures are not proof of live account access.

| # | Capability / classification | Implementation and supporting evidence | Limit / disposition |
|---:|---|---|---|
| 1 | Lifecycle, scheduling, events, behavior — **Verified existing** | `src/Dominatus.Core/Runtime/AiWorld.cs` Add/Remove/Tick advances clock, expires world BB, ticks host then agents; `AiAgent.cs` owns per-agent BB/events/Brain; `AiEventBus.cs` cursor consumption; `ParallelAiWorldRunner.cs` staged world effects; `Hfsm/HfsmInstance.cs`, `Nodes/NodeRunner.cs`, `Decision/DecisionPolicy.cs`. Tests `tests/Dominatus.Core.Tests/{AiWorldAgentLifecycleTests,AiEventBusV2Tests,HfsmInstanceTests,ParallelAiWorldRunnerTests,DecisionTests,NodeRunnerTests}.cs`: removal clears snapshot, cursor advances, stack returns, staged writes/barrier mail, utility hysteresis/min-commit. | Existing scheduler sufficient; host owns tick cadence. No mandatory LLM. |
| 2 | OptFlow authoring and resumable execution — **Verified existing** | `src/Dominatus.OptFlow/{Ai,FlowDefinition,OperationSites}.cs`: Flow builds HFSM; typed Act/Await and Perform stable site IDs (started/pendingId keys); source generator `src/Dominatus.OptFlow.Generators/OptFlowGenerator.cs`. Core `FlowDefinitionTests.cs`, `OperationSiteTests.cs` assert stable ID, zero generated states, immediate typed result cleanup; generator suite verifies generated flow. | Pending-only durability, not arbitrary suspended iterator serialization, no concurrent reuse of same site, no durable completed-result cache. |
| 3 | Typed actuation, async completion/cancel — **Verified existing** | `src/Dominatus.Core/Runtime/{ActuatorHost,ActuatorHost.Async,AsyncActuationHandler,ActuationCompletedT,ActuationPolicies}.cs`: registration, linked context/shutdown cancellation, worker completion/progress queues, owner-tick publication and in-flight clearing; disposal awaits observation. Core `AsyncActuationTests.cs` checks nonblocking dispatch, ordered progress before terminal, cancellation/removal suppression, ownership disposal; `ActuatorHostPolicyTests.cs`, `ActuationTypedResultsTests.cs`. | Cooperative cancellation, no automatic transaction/rollback. Progress queue and lifecycle require host resource limits. |
| 4 | Native OpenAI, Anthropic, Gemini conversations — **Verified existing** | `src/Dominatus.Llm.OptFlow/LlmConversation.cs` OpenAiConversationClient uses Responses and store:false; `AnthropicConversationClient.cs`, `GeminiConversationClient.cs`, `ConversationProtocol.cs` native Messages/generateContent, retain thinking/signatures, grouped correlated outputs; usage returned. `tests/Dominatus.Llm.OptFlow.Tests/{LlmConversationTests,NativeConversationTests}.cs` assert encrypted reasoning, native signatures, parallel calls/results, invalid/incomplete rejection, redacted errors and cancellation. | Nonstreaming, text + client functions only; model-specific reasoning options, no live credentials tested; no automatic host integration. |
| 5 | OpenRouter and ranked providers — **Verified existing** (text scope) | `src/Dominatus.Llm.OptFlow/{OpenRouterLlmClient,RankedLlmClient,LlmProviderClientFactory}.cs`; OpenRouter sends chat/messages/auth; ranked text clients track health and cooldown. `OpenRouterLlmClientTests.cs` validates options/auth/request; `RankedLlmClientTests.cs`, `RankedLlmClientAvailabilityTests.cs` ordering, availability/cooldown and failure handling. | Not native conversation or streaming fallback. Do not switch provider/model on an active native transcript. |
| 6 | Native function calling, transcript ownership — **Partial** | Same conversation adapters expose `LlmFunctionCall(CallId, Name, Arguments)` and original output; host supplies input and tool schemas. `ConversationProtocol.History` verifies Anthropic/Gemini results and provider/model invariants; OpenAI preserves raw items, rejects malformed arguments/unknown tool/duplicate identity/incomplete turn. Tests above simulate next native turn. | No reusable provider-independent typed JSON-to-actuation catalog/general loop found; an optional Semantic Kernel bridge already provides schema projection and nested typed DTO binding for explicitly allowed SK functions: `src/Dominatus.Actuators.SemanticKernel/{SemanticKernelToolCatalog,SemanticKernelFunctionCatalog,SemanticKernelActuator}.cs`; `tests/Dominatus.Actuators.SemanticKernel.Tests/SemanticKernelTypedAsyncTests.cs` asserts nested schema and structured result, and `SemanticKernelMcpBridgeSmokeTests.cs` asserts discovery does not grant authority. Its 140 test executions passed. Reuse the grant/schema discipline, not a mandatory SK dependency; search for ILlmConversationClient references found adapters and tests, no runtime consumer. JSON object shape validation is not full typed/schema/authority validation. Host needs persistent correlation, OpenAI transcript provider/model guard and complete result accounting. |
| 7 | Existing streaming — **Partial** | `src/Dominatus.Llm.OptFlow/{ILlmStreamingClient,LlmStreamingModels,LlmStreamRecorder,LlmStreamActuationHandler,FakeLlmStreamingClient,Llm}.cs` handles text deltas, snapshots, status, typed chunks, `Llm.Stream`; `LlmStreamingTests.cs` gated progress visible mid-I/O only after tick and final snapshot; `LlmStreamStepTests.cs` stores text/status and emits chunks. | Only concrete ILlmStreamingClient in src is fake; text contract cannot express native tool call fragments or full opaque output. HTTP conversation transport buffers full response. |
| 8 | Filesystem and process — **Partial** | `src/Dominatus.Actuators.Standard/{SandboxedFileContracts,SandboxedFileResolver,SandboxedFileActuationHandler}.cs`: named roots, bounded text read/write/append, explicit overwrite, exists/list; `Process/{AllowedProcess,ProcessCommands,ProcessRequestResolver,ProcessActuationHandler,ProcessActuatorOptions}.cs`: registered executable, argv (no shell interpretation), rooted cwd, timeout, output bounds, environment policy, process-tree reaping. `StandardActuatorsTests.cs` traversal, containment, overwrite/no overwrite, caps, typed results; `ProcessActuatorsTests.cs` exit codes, literal args, caps, timeout/cancel/disposal, policy denial. | Missing exact-match conflict-aware edit and coding-facing shell policy. Root validation is not OS sandboxing; link resolution/concurrent mutation and inherited process environment need qualification before public use. |
| 9 | Context containers/loadouts/manifests/token budget — **Partial** | `src/Dominatus.Llm.Context/{LlmContextModels,LlmContextContainer,LlmContextStoreJson,LlmContextPacketManifestJson}.cs`: priority/filter/required chunks, MaxChars, omission diagnostics, provenance, versioned binary container and JSON. `src/Dominatus.Llm.OptFlow/{LlmContextBuilder,LlmSamplingOptions,LlmConversation}.cs` packet metadata and output-token cap, conversation token usage. `tests/Dominatus.Llm.Context.Tests/{LlmContextContainerTests,LlmContextLoadoutTests,LlmContextPacketManifestTests,LlmContextStoreTests}.cs`, `LlmPromptCallContextPacketTests.cs`, `ContextDogfoodDemoTests.cs` roundtrip, required overflow and deterministic manifests/budget omissions. | Character cap is not a model-aware input-token budget; no transcript compaction/retention or per-session aggregate usage. |
| 10 | Checkpoints, persistence, replay, cassettes — **Verified existing** primitives | `src/Dominatus.Core/Persistence/{DominatusCheckpointBuilder,DominatusSave,SaveFile,ISaveChunkContributor,EventCursorCodec,ReplayDriver,ReplayLog}.cs`: capture semantic world/BB/HFSM/pending IDs, chunk storage, replay typed completion/external events. `CheckpointSnapshotRestoreTests.cs`, `Persistence/{M5a_SaveContractTests,M5c_ReplayDriverTests,BlackboardTtlPersistenceTests}.cs` check restoration, pending completion identity and cleanup. `src/Dominatus.Llm.OptFlow/{JsonLlmCassette,JsonLlmDecisionCassette,JsonLlmMagiCassette,LlmRequestHasher}.cs`; `JsonLlmCassetteTests.cs` deterministic order, hash mismatches, replay suppresses client. | Not durable native conversation session or external-effect journal. Pending IDs do not prove an external effect ran or did not run; completed result persistence/reconciliation is missing. |
| 11 | Ariadne commands, projection, console — **Partial** | `src/Ariadne.OptFlow/{Diag,DiagSteps,DiagOperationIdentity,DialoguePresentation}.cs`, `Commands/Diag{Line,Ask,Choose}Command.cs`, `Dialogue/DialogueLowering.cs`: operation-based ask/line/choice, stable identity, renderer-neutral line/choice snapshot reconstructs pending ID. `src/Ariadne.Console/{DialogueHandlers,ConsoleUi}.cs` synchronous PrintLine/WaitAdvance/Ask/Choose. `tests/Ariadne,ConsoleApp.Tests/{DialoguePresentationTests,DiagOperationIdentityTests,DialogueAuthoringTests,AriadneThreadOfNightFlowTests}.cs` stable choice order, restored identity, no renderer dependency/adventure flow. | Blocking console handlers plus projection limited to line/choice; streaming chat, follow-up queue and safe-boundary steering not implemented. |
| 12 | Server and programmatic integration — **Partial** | `src/Dominatus.Server/{DominatusServerRuntime,DominatusServerEndpointRouteBuilderExtensions,DominatusLlmStreamRegistry}.cs`: synchronized Read/Write wrapper, read-only world/agent/BB/path/snapshot endpoints, ordered stream chunks, SSE. `tests/Dominatus.Server.Tests/{DominatusServerEndpointTests,DominatusServerRuntimeTests,LlmStreamRegistryTests}.cs` HTTP status/data, stream ordering and idempotence. Core public C# world/actuator APIs already embeddable. | No coding-agent C# session facade/headless JSONL or authenticated mutation API. No need for server to host CLI. |
| 13 | Game AI and robotic simulation — **Verified existing** | `samples/Dominatus.TinyTown/TinyTownDemo.cs` uses AiWorld, utility hunger/social/work, mailbox and fake LLM chat; `TinyTownDemoTests.cs` verifies chat only calls model, coordination, bounded relationship deltas. `samples/Dominatus.MonoGameRtsDemo/RtsDemoSimulation.cs` uses HFSM/utility and deterministic simulation; `RtsDemoSimulationTests.cs` actions, determinism/no LLM. `samples/Dominatus.Robotics.Quadcopter3D/{DominatusFlightController,DominatusFlightFlow}.cs` uses OptFlow/actuation, known-fault authored recovery and bounded LLM anomaly handling in simulation with shared plant; `tests/Dominatus.Robotics.Quadcopter3D.Tests/DominatusControllerTests.cs` stable authored states, emergency disarm, checkpoint pending vision replay, independent controllers. | `samples/Dominatus.Robotics.Quadcopter/QuadcopterAttitudeController.cs` composes a world/agent and authored utility states; `QuadcopterAttitudeControllerTests.cs` verifies plant stability, disarm and stable state identity (12 passed). The 3D supervisor uses a local counting decision client, not verified live LLM. Optional LLM dialogue/supervisory roles already illustrated; no unified developer preview demo or human cooperation showcase qualified yet. Simulated only, no physical/hard-real-time claims. |
| 14 | Package publishing and CLI distribution — **Partial** | Release manifest/workflow and project pack metadata; `tests/Dominatus.Release.PackageSmoke/{Dominatus.Release.PackageSmoke.csproj,Program.cs}` package-reference-only executable; actual local pack/smoke results §2. | LLM/context/server excluded; no coding CLI tool package or binary distribution. New preview release gate must be explicit, not repurpose frozen 1.0.0. |

Summary: 7 verified existing (1,2,3,4,5,10,13); 7 partial (6,7,8,9,11,12,14); 0 globally missing/unverified categories. Subfeatures explicitly missing above. Verification is scoped to source/test evidence and test results, not end-to-end release readiness.

## 4. Architectural conclusions

- The host-owned native conversation seam is exactly the right direction. Put reusable orchestration in the optional LLM layer and the particular coding workflow in an ordinary application graph. No new world scheduler, async runtime, VM, agent lifecycle or blackboard.
- Core already queues asynchronous progress/completion on the owner tick. Use that contract rather than provider threads modifying HFSM or UI state.
- OptFlow operation identity persists pending obligations, **not** completed-result cache. Native transcript, application invocation identity and durable external-effect reconciliation are the highest-risk seam, not a deficiency justifying a general core redesign.
- Ariadne dialogue semantics are separated from rendering, but console is blocking. Extend semantic surface and retain adventure handlers; a new terminal engine or alternate interaction runtime is unnecessary.
- Native adapters, text streams, text ranking and cassettes are different scopes. Preserve their contracts and build only missing bridges. No required MAGI, planning, reviewer, reflection or consensus.
- Preview publishing requires deliberately qualifying the LLM packages that the release manifest currently excludes. Do not change existing 1.0 package policy in M0.

See [traceability](SHOW_HN_TRACEABILITY.md) and [implementation plan](SHOW_HN_IMPLEMENTATION_PLAN.md). Pi reference baseline is in the plan.
