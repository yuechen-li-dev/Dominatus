# M9 — Pinned Pi functional comparison

Pi is a mature coding-specific product. Dominatus is a general-purpose autonomy engine with an explicitly bounded coding application preview. This is a capability comparison, not a leaderboard, architecture ranking or claim of Pi parity.

## Revisions and method

- Pi: [earendil-works/pi at 618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc](https://github.com/earendil-works/pi/tree/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc); local HEAD exactly matches. Package `@earendil-works/pi-coding-agent` 1.8.0 in that revision. No tracked Pi source edits. Inspected source, package manifests, README, security, CLI, sessions, compaction, SDK, configuration, skills, extension and subscription docs in the pinned checkout. Not substituting published package or moving branch.
- Dominatus: baseline `7b52df3024656ec811b9b1ceb4208cd2464eb6ab` plus accepted working tree and M9 test-only harness; see [qualification](SHOW_HN_QUALIFICATION.md) / [input manifest](SHOW_HN_M9_INPUTS.sha256).
- Classifications: **Verified** means implementation actually inspected, with runtime fixture/regression where indicated; **Partial** means narrower implementation/coverage; **Different semantics** means non-equivalent mechanisms, not inferiority; **Unsupported** means outside this app's current scope; **Unverified** means insufficient execution/source evidence for the indicated claim. Pi source evidence is not live execution. No live keys on either side. For Dominatus, verified execution means deterministic Linux qualification unless explicitly stated.

Path abbreviations: Pi **A** = `packages/agent/src`, **AI** = `packages/ai/src`, **C** = `packages/coding-agent/src`, **D** = `packages/coding-agent/docs`, **TUI** = `packages/tui/src`; Dominatus **LLM** = `src/Dominatus.Llm.OptFlow`, **Std** = `src/Dominatus.Actuators.Standard`, **CLI** = `src/Dominatus.Cli`. All source paths refer to the pinned input revisions, not a current upstream website.

## Capability matrix

| Execution | Pi — evidence/status | Dominatus — evidence/status |
|---|---|---|
| Model/tool conversation | **Verified:** A/agent-loop.ts runLoop, Agent; 40 pinned agent-loop tests passed incl. tool/continuation | **Verified:** LLM/ConversationAgent.cs ordinary HFSM/OptFlow owner-tick behavior; ConversationAgentTests, T1–T5 |
| Native function calling | **Verified implementation:** AI/api/openai-responses-shared.ts, AI/providers/anthropic.ts, google.ts; A validates schema; T1 mock function call, not live native wire | **Verified:** OpenAI Responses, Anthropic Messages, Gemini GenerateContent native items via LLM adapters and NativeConversationStreamingTests; actual protocol fixtures, no live |
| Multiple calls | **Verified:** A/agent-loop.ts sequential/parallel paths, order and abort test cases | **Different semantics:** sequential typed calls, whole native groups, M1 tests; no parallel tool execution claim |
| Streaming | **Verified implementation:** AI provider adapters, A event stream; pure mocked loop events tested, no live | **Verified:** native SSE parsing, chunks/terminal validation/disposal, provisional/committed output; streaming and transport tests + CLI |
| Cancellation | **Verified:** A/agent-loop.ts AbortSignal and abort-batch tests | **Verified:** owner-tick cancellation during model, interaction and supported process; no rollback; M1–M5 tests |
| User steering | **Verified:** A/agent-loop.ts getSteeringMessages/getFollowUpMessages and prepareNextTurn tests | **Different semantics:** M5 safe group boundary, separate FIFO lanes; three native steering fixtures and PTY |
| Resource limits | **Different semantics:** A/types.ts finishTurn, abort, model token/window configuration and compaction; no verified equivalent to universal Dominatus turn/call/reported-token/elapsed gate | **Verified:** ConversationLimits, estimated context budget, no new effects after limit; M1/M3/M4 tests. Usage not spend guarantee |

| Coding tools | Pi — evidence/status | Dominatus — evidence/status |
|---|---|---|
| File reading | **Verified:** C/core/tools/read.ts pluggable ops, range and text/image handling; selected-file T1 passed with restricted test backend | **Verified:** Std sandboxed bounded text/range read; shipped live CLI host-selected file only; T1 / CodingFileTests |
| File creation | **Verified implementation:** C/core/tools/write.ts creates/overwrites via ops | **Partial:** explicit host-approved create/overwrite, byte caps, text only; fixed CLI fixture and trusted C# app, not live CLI mutation; T3/T4 |
| Exact-match editing | **Verified implementation:** C/core/tools/edit.ts, edit-diff.ts and mutation queue; edit matching and diff behavior, not matched runtime | **Verified within bounded app:** unique exact match, optional expected revision, same-dir replace, preserve encoding/line endings; fixed fixture only in shipped CLI; T2–T4 and Standard tests |
| Process execution | **Different semantics:** C/core/tools/bash.ts and powershell.ts expose command string, default local shell backend; configurable ops; not executed in M9 | **Different semantics:** LLM/CodingTools.cs `shell` selects preapproved operation name with fixed executable/argv/cwd, Std/Process handlers. No arbitrary commands or model-authored executable; T3/T4 and process tests |
| Tool authority and confirmation | **Different semantics:** D/security.md explicitly says project trust is not tool sandbox and Pi does not approve every tool call; C/core/sdk.ts tool selection, agent-session.ts _beforeToolCall and extensions can intervene, OS permission boundary | **Verified:** catalog snapshot, argument checks, explicit typed host gate, optional Ariadne request/recheck, independent IActuationPolicy; M1/M2/M5/M7 tests. Directory checks are not OS sandbox, same-account processes not contained |
| Repository exploration | **Verified implementation:** C/core/tools/{find,grep,ls,read}.ts, shell; availability depends on configuration | **Partial:** selected-file read in live CLI, bounded known files in deterministic fixture, no equivalent general discovery/search/shell semantics; do not claim repository-wide autonomous maintenance |

| Context and persistence | Pi — evidence/status | Dominatus — evidence/status |
|---|---|---|
| Context budget | **Verified implementation:** C/core/compaction/compaction.ts shouldCompact vs contextWindow/reserveTokens; model config | **Verified:** ConversationHistory estimates, reserve and resource packet caps, budget exhaustion; T6, M7 context tests; not tokenizer |
| Compaction | **Different semantics:** compaction.ts model-generated structured summary and retained recent messages, D/compaction.md | **Different semantics:** deterministic historical excerpts, whole-group safe cut, valid fresh same-provider context, old opaque items retained only in original; T6 |
| Original transcript retention | **Verified implementation:** C/core/session-manager.ts appendCompaction/buildSessionContext, append-only tree (D/session-format.md) | **Verified:** full native items retained separate from projected context, checksum snapshot; M4/T6 |
| Session continuation | **Verified implementation:** C/core/session-manager.ts, agent-session.ts, D/sessions.md; matched T1 only in-memory | **Verified:** separate process reopen, fixed provider/model/workspace, completed result and current authority; CLI/T3/T4/M4 |
| Session branching | **Verified implementation:** session-manager.ts branch/branchWithSummary, D/sessions.md | **Unsupported:** accepted defer; no branching |
| Provider portability | **Different semantics:** AI/api/transform-messages.ts cross-provider normalization; broad model ecosystem | **Unsupported across providers:** fixed provider/model/workspace identity per durable session; native preservation not conversion |
| Recovery after interruption | **Partial/source:** append-only session reader, session-file validation and agent-loop continuation; M9 did not exercise Pi recovery | **Verified:** actual abrupt fixture child exits 73 after intent, reopen/reconcile, recover unconsumed result and stream interruption; M4 demo + tests |
| External-effect uncertainty | **Unverified equivalent:** inspected coding-agent transcript and retry paths, no evidence here of an equivalent host-reviewed per-effect durable intent/reconciliation contract; not claiming absent in all Pi packages (e.g. durable) | **Verified bounded contract:** durable intent/result/consumed stages, uncertain effect blocks redispatch, explicit reconciliation only; no exactly-once, automatic rollback or power-loss guarantee |

| Human interaction | Pi — evidence/status | Dominatus — evidence/status |
|---|---|---|
| Interactive terminal | **Verified implementation:** C/modes/interactive/interactive-mode.ts, TUI renderer; D/cli.md, keybindings.md | **Verified:** actual Linux PTY, CLI/Terminal.cs and Ariadne projection; GNU Readline dependency; not Windows |
| Multiline input | **Verified implementation:** TUI/components/editor.ts paste/cursor handling, keybindings docs | **Verified:** PTY multiline, bracketed paste and following objectives |
| Input history | **Verified implementation:** TUI editor, interactive mode | **Verified:** PTY history via GNU Readline |
| Tool presentation | **Verified implementation:** interactive/components, tools/renderers; D/tui.md | **Verified:** CLI/Presentation.cs correlated proposals/provisional, approval, results and recovery |
| Headless | **Verified implementation:** C/modes/print-mode.ts, D/cli.md | **Verified:** same world/session path, JSON and human terminal status; fail-closed required confirmation |
| Machine-readable events | **Verified implementation:** C/modes/json-event.ts, rpc/, D/json.md and rpc.md | **Different semantics:** versioned JSONL output, not Pi wire protocol or interactive RPC; CLI tests |
| Embedding | **Verified implementation:** C/core/sdk.ts custom tools, agent/runtime API; T1 lower-level agent loop | **Verified:** independent ConversationDemo; ordinary C# composition no CLI dependency |

| Configuration/extensibility | Pi — evidence/status | Dominatus — evidence/status |
|---|---|---|
| Provider configuration | **Verified implementation:** model registry/resolver, D/models-configuration.md, providers.md; broader provider roster | **Partial:** three native providers (OpenAI, Anthropic, Gemini), fixed reviewed endpoint origins; configuration & wire fixtures only |
| Project instructions | **Verified implementation:** C/core/resource-loader.ts AGENTS.override/AGENTS/CLAUDE discovery; D/security.md | **Different semantics:** bounded root+selected-file ancestors only, resource manifest and contextual input, never grants; M7 tests |
| Skills | **Verified implementation:** C/core/skills.ts, resource loader; D/skills.md | **Partial:** bounded explicit local SKILL.md loading, no automatic activation or executing scripts; CLI tests |
| Trusted custom tools | **Verified:** SDK customTools and AgentTool hooks; mocked typed echo tests | **Verified:** C# typed command/handler, ConversationTool + same IActuationPolicy and Ariadne; independent extension sample |
| Dynamic extensions | **Verified implementation:** C/core/extensions/{loader,jiti-loader,runner}.ts, project trust and D/extensions.md | **Unsupported:** compiled trusted C# composition only, no plugin marketplace/automatic executable loading |
| Authentication | **Verified implementation:** C/core/auth-storage.ts, runtime-credentials.ts; D/subscriptions.md API keys and subscription logins, not live-tested | **Partial:** approved environment API keys and missing-credential errors; no subscription OAuth, no actual authenticated inference this milestone |
| Distribution | **Verified implementation:** pinned npm package bin/files/build scripts, D/quickstart.md | **Partial:** source build + frozen library package smoke, no preview CLI package/install gate until M10; no publication |

| General-purpose autonomy | Pi — evidence/status | Dominatus — evidence/status |
|---|---|---|
| Conventional deterministic agents | **Unsupported as target:** coding agent loop can execute deterministic tools, not demonstrated independent simulation-agent lifecycle | **Verified:** Core ordinary agents, independent clock/clerk/game/simulation |
| Utility AI | **Unsupported as targeted subsystem:** no utility simulation contract evidenced | **Verified:** existing OptFlow/UtilityLite and TinyTown |
| HFSM behavior | **Unsupported as targeted subsystem:** coding loop not authored HFSM engine | **Verified:** unchanged Core HFSM / OptFlow, all demos |
| Mixed-agent execution | **Different semantics:** Pi agent/codemode/extension ecosystem not same-world simulation scheduling; equivalent world evidence unverified | **Verified:** M8 shared same-world conventional/model/human clerk and crier; progress counters |
| Typed actuator sharing | **Different semantics:** AgentTool schema/hook tool model; no verified equivalent conventional simulation actuation policy | **Verified:** shared IActuationPolicy across conventional and LLM-driven typed actuation; M7 extension |
| Human interaction independent of LLM | **Partial:** terminal and extensions can ask humans; no same-world conventional dialogue proof | **Verified:** Ariadne typed Diag commands and independent conventional agent progress, M5/M8 |
| Game AI | **Unsupported as product target:** no game benchmark requested | **Verified:** TinyTown headless, utility and optional semantic NPC; not graphics |
| Robotic supervisory simulation | **Unsupported as product target:** no robot benchmark requested | **Verified:** existing deterministic 2D simulation with human review; no hardware/real-world safety |

## Actual runtime reference

Node 24.22.3, npm 11.19.1, Vitest 4.1.12. Used exact lockfile via `npm ci --ignore-scripts --no-audit --no-fund --fetch-retries=0` (340 packages; unrelated p3/p4 workspaces warned Node >=26.3.1, not full-build qualification). No install lifecycle scripts, no live inference, no default Pi command tool enabled.

- `PI_OFFLINE=1 npm --workspace @earendil-works/pi-agent-core test -- test/agent-loop.test.ts`: **40 passed**, 0 failed, 1.23 s Vitest total; mocked model, schema/hook, order, continuation, queue, abort cases. Existing source tests only, separate from corpus.
- [Frozen task definitions](SHOW_HN_M9_CORPUS.md): T1 selected-file read is the smallest meaningful common operation. Minimal test-only adapter [pi-read.test.ts](../../tools/show-hn-qualification/pi-read.test.ts) uses existing pinned Pi AgentLoop and built-in read with existing pluggable read operations guarding the exact temporary path; no shell/write tools registered. Same initial bytes, objective, selected file, line limit and expected actual unchanged file. Two scripted assistant turns, fixed token fields 3+4 and 4+5, correlated result to second turn. Not an OS sandbox or stock CLI policy; test path receives no dynamic granting. Test-only `AbortSignal.timeout(15000)` and bounded two-turn script differ from Dominatus's configured 120-second/12-turn gate.
- Initial Pi coding-agent test import failed because pi-schema build output was absent. `npm --workspace @earendil-works/pi-schema run build` exit 0. Repeated `PI_OFFLINE=1 npm --workspace @earendil-works/pi-coding-agent test -- test/m9-selected-read.test.ts` on the copied test: **1 passed**, 0 failed, 24 ms test duration / 1.88 s Vitest total. No Pi tracked files changed.

| Corpus | Dominatus .NET 8 / .NET 10 | Pi comparable runtime | Scope/equivalence |
|---|---|---|---|
| T1 selected-file read | 2/2 verified | 1/1 verified subset | Same bytes/objective/read limit, 2 turns, 1 executed read, 0 failed/denied, 16 scripted tokens; Pi AgentLoop not production CLI/session, no native provider stream or persistence equivalence |
| T2 single edit | 2/2 verified | Unqualified | Pi built-in edit/write ops and mutation semantics differ, no equivalent reviewed revision gate executed |
| T3 multiple files | 2/2 verified | Unqualified | Fixed operation and durable resume, no Pi equivalent tested |
| T4 verification failure/correction | 2/2 verified | Unqualified | Exact precompiled named verifier + recovery; do not enable unrestricted Pi shell for comparison |
| T5 ordinary file failure/recovery | 2/2 verified | Unqualified as shared corpus | Existing Pi agent-loop mock error/hook tests pass, not same filesystem task |
| T6 long context | 2/2 verified | Unqualified | Pi model summarization differs from deterministic excerpt; no live model available |

Do not compare wall-clock durations (Pi test body vs Dominatus child process startup/fixture waits/tests), synthetic tokens or success percentages across unmatched tasks. T1 is an execution-path check, no independent reasoning. Pi full coding CLI/TTY, mutation/recovery, live endpoints and package release not run. Dominatus full automation is not Pi-level usability evidence.

Reproduce Pi checks in a separate checkout of the pinned commit: run the install and schema build above, copy the test-only adapter into `packages/coding-agent/test/m9-selected-read.test.ts`, run the two commands. Do not use existing user directories, API keys or default shell; tests generate their own temporary directory.

## Claims and scope decision

Supported: additive Dominatus runtime composition; bounded typed coding operations and recovery with deterministic qualification; actual Linux PTY, provider-protocol fixtures and programmatic embedding; independent conventional agents and mixed human/model activity. Pi common selected-file mock path also runs.

Not supported: general live coding-agent success, unrestricted Pi equivalence, faster/safer than Pi in general, real model performance, a universal process sandbox, arbitrary shell or dynamic executable extensions, automatic recovery of unknown effects, cross-provider session portability, graphical or hardware qualification. Pi's richer coding-specific features are not deficiencies against the accepted narrower Dominatus contract. M10 should choose explicit developer-preview wording and distribution, not advertise broad Pi parity.
