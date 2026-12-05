# Show HN release minimal implementation plan — M0

Baseline: `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`. No product implementation in M0. User authorized a narrow Linux-only test skip exception after baseline qualification. See [baseline](SHOW_HN_BASELINE.md) and [traceability](SHOW_HN_TRACEABILITY.md).

## 1. Pi reference, pinned

Inspected 2026-12-03 from a separate shallow clone (not vendored or built): [earendil-works/pi](https://github.com/earendil-works/pi), commit **`618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc`**, author date 2026-12-03 18:18:51 UTC. Local HEAD and GitHub commit lookup match. Coding-agent package at that revision is `@earendil-works/pi-coding-agent` version `1.8.0` (package.json, not a claim that this commit is the published npm release). Pin the SHA for M9 comparison; do not compare against a moving branch or conflate it with old badlogic/pi-mono releases. Pi was source/documentation-inspected, not run or benchmarked at M0.

References (all pinned, implementation as well as docs):

- [Coding-agent README](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/README.md), [agent loop](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/agent/src/agent-loop.ts), [agent types](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/agent/src/types.ts).
- [Tools](https://github.com/earendil-works/pi/tree/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/src/core/tools) (read.ts, edit.ts, write.ts, bash.ts, powershell.ts, truncate.ts).
- [Session manager](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/src/core/session-manager.ts), [compaction](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/compaction.md), [sessions](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/sessions.md).
- [CLI](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/cli.md), [usage](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/usage.md), [SDK](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/sdk.md).
- [Providers](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/providers.md), [configuration](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/configuration.md), [skills](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/skills.md), [security/trust](https://github.com/earendil-works/pi/blob/618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc/packages/coding-agent/docs/security.md).

### Functional comparison, not a design template

| Pi category | Observations at pinned revision | Dominatus frozen contract disposition |
|---|---|---|
| Essential harness | `packages/agent/src/agent-loop.ts`: model turns, schema-validated tool calls (sequential/parallel paths), result messages, streaming, cancellation, queued steering/follow-up. `session-manager.ts` appends messages/compactions to JSONL, projects context; compaction keeps original entries. CLI supports interactive/headless/JSON; SDK embeds session. | M1, M3–M6 cover essentials. Dominatus already has native conversation and tick/actuation boundaries; do not port Pi's loop/runtime/state model. Sequential effects are sufficient for preview; parallelism is not a release requirement. |
| Coding basics | Read, write, edit, shell tools; read ranges with bounded/truncated output; edit validates unique nonoverlapping matches against original text. Shell output bounded and supports platform-specific path; docs distinguish working directory from security boundary. | M2 covers basics; exact single-match edit is sufficient, ranged read is helpful for large files but no multi-edit or search-tool parity required. M2 acceptance should include useful bounded reads for ordinary large files. |
| Coding conveniences | Search/list tools, prompt templates, file attachments, commands and shortcuts, selection and session naming, transcript export, trees/forks, custom code-mode and tool search. | No need for parity. Read/list already exists. Keep extra conveniences deferred; no branching or new extension infrastructure. |
| Provider ecosystem | API keys and subscriptions, model catalogs/override config, custom backends and gateway options, model controls/usage. | M7/M6 API-key auth, explicit native model and usage only. Existing OpenRouter ranked text clients are reusable where appropriate but no cross-provider continuation or subscription OAuth. |
| Optional UI / extension ecosystem | SDK and RPC, flexible terminal UI, themes, packages, extensions, local skills, MCP, rich terminal behavior. README explicitly treats prescribed workflows as optional. | M5–M7 replaceable Ariadne frontend, local skills and typed C# extensions only. No new terminal engine, RPC requirement, package manager, marketplace, MCP/code-mode, browser UI or required cognitive workflow. |

**Potential contract amendment, not an expansion:** the current Pi security docs explicitly separate project resource trust from OS process permissions; project-supplied executable extensions do not silently load merely because a folder is opened. M2 already calls for explicit authority and M7 calls for deterministic discovery, but their intersection is not explicit. Propose adding a release acceptance sentence: *Repository-provided instructions and skill metadata are untrusted input; they cannot grant tools, credentials or new authority. Loading an externally authored executable tool requires explicit host approval; headless mode has a defined deny-by-default trust decision, and documentation distinguishes process privileges from directory scope.* This is a clarification/amendment to present for approval, not a new implementation milestone. No other essential functional gap outside M1–M10 was established. Rich provider options, forks, themes, marketplace, RPC and parallel tool execution are not essential to the stated Pi-class preview.

M9 should use the same disposable benign tasks, model/provider (where both clients actually support it), clean source revision, tool permissions, prompt, resource limits and independent executable result oracle; record actual differences (especially Pi trust/authority vs Dominatus) rather than declaring feature parity or superiority. Pin environment/package versions and capture outcomes/usage, never evaluate by model self-report. No benchmark performed in M0.

## 2. Minimal package/application layout

| Existing boundary | Keep / change only what is missing |
|---|---|
| Dominatus.Core | Keep tick, HFSM, utility, event cursors, blackboards, typed actuation, async completion/progress and save/replay unchanged by default. |
| Dominatus.OptFlow | Reuse Flow/State/Perform/Await/interrupts; pending-only operation sites are intentional. No general operation result cache or generator rework. |
| Dominatus.Llm.OptFlow | Natural optional boundary for reusable native model-turn behavior, explicit host tool binding, native streaming extension and native fixtures/cassette integration. Existing text helpers, decision/approval/MAGI behavior remain optional and intact. Do not duplicate context or actuation types. The optional SemanticKernelToolCatalog already demonstrates grant-based schema projection and nested typed argument binding; reuse the pattern and allow optional adapters without introducing a required Semantic Kernel dependency. |
| Dominatus.Actuators.Standard | Natural owner of file conflict-aware edit and existing bounded file/process behavior. Authority policy set by host, not model; document actual limits. |
| Dominatus.Llm.Context | Reuse loadouts, manifests, containers; add only budgeting/compaction support needed by session context. Keep original provider transcript in its session-specific store rather than forcing it into textual packet format. |
| Ariadne.OptFlow | Semantic interaction command/projection surface for prompt, progress, follow-up, steering and cancellation; no provider-specific or terminal dependency. Preserve line/ask/choice contracts and previously authored adventures. |
| Dominatus.Server | Existing inspection and SSE can observe progress; not on coding CLI critical path. No new server/control plane needed. |
| New app library, e.g. Dominatus.CodingAgent | Justified boundary: ordinary Dominatus application graph, repository-specific tool/config composition, session persistence/reconciliation and embeddable C# API; dependencies point to existing layers, not vice versa. Not a runtime. No reason to split registry, policy or sessions into more standalone packages initially. |
| New thin executable, e.g. Dominatus.CodingAgent.Cli | Justified frontend/deployment boundary; interactive and headless entry points share app/API and Ariadne semantics. Use existing console/terminal components where suitable; no new renderer engine. |
| Existing tests/samples | Add acceptance tests and tiny demo adapters in existing relevant projects or one app test project. Keep original release manifest/CI separate from new preview gate. |

### Reusable integration invariants

- One world owner controls ticks, HFSM transitions and event consumption; pending async operations report through existing ActuatorHost and typed completions. No nested private scheduler or provider-owned tool execution.
- Author turn progression and human boundaries in the existing flow model; model calls are effects with host-defined scope, not the agent's lifecycle. Conventional state/utility logic remains a first-class option; a model is not required for every behavior or deployment.
- Stable operation sites identify pending work, existing checkpoints restore semantic state, existing replay fixtures supply deterministic evidence. Session-level completed/uncertain records have a different responsibility; use the existing save/chunk seam rather than extending Core persistence into provider-specific storage.
- Keep normalized presentation separate from the original native transcript. Native opaque reasoning/signature items never get rendered as free-form instructions or translated to other providers. Compact a derived view preserving complete exchanges and retain original history.
- A schema advertises a capability, not permission. Host authority, resource policy, cancellation and result validation remain in control of effects; human interaction semantics belong to Ariadne, rendering adapters consume the projection.
- Use the same application behavior and session contract for terminal, headless and embedding. No hidden UI-only state needed to resume.
- Start from text/function turns for interactive coding; avoid replacing existing text clients with a one-size-fits-all provider API.

## 3. Sequence, estimates and gates

Incremental **production** LOC estimates (C# and small build/CLI integration changes, excluding tests, docs, generated output and dependencies). These are envelopes to size work, not targets. They assume additive existing APIs, one thin coding application and one CLI, native adapters already implemented, minimum preview UX and no new engine. No mandatory cognitive strategy. Estimates are intentionally ranges; actual work should be driven by tests.

| Milestone | Incremental production LOC | Dependency / smallest useful increment |
|---|---:|---|
| M1 | 350–700 | Reusable optional LLM behavior and host typed tool boundary; fixture-only proof through world, then native nonstreaming calls. |
| M2 | 200–450 | M1; exercise existing read/write/process and add exact edit, limits and authority integration. |
| M3 | 550–1,000 | M1; native adapters/stream transport for three providers; reuse async progress, test before frontend. |
| M4 | 450–900 | Start session format with M1, close recovery/compaction once M2/M3 semantics stable; keep session/application-level records. |
| M5 | 200–450 | M1 and M3 projection; M4 recovery; extend Ariadne semantics without breaking dialogue. |
| M6 | 350–700 | M1–M5, M7 config; one thin CLI with shared embeddable app surface and existing rendering library. |
| M7 | 200–450 | Config/model resolution early with M1; resource discovery, explicit tools with M2, complete before M6. |
| M8 | 100–300 | M1–M7; existing samples, minimal wiring; 3D native-runtime verification separately. |
| M9 | 0–150 | Mostly test/fixture/corpus code (excluded); minimal necessary production diagnostics only, no benchmark-specific runtime. |
| M10 | 30–120 | Mostly docs/packaging (docs excluded); clean install/pack gate; no publication under M0. |
| **Total** | **2,430–5,220** | Approx. 2.4–5.2k incremental production LOC; test/fixture work is substantial and additional. |

**Critical path:** baseline qualified release graph → M1 observable, tool-correlated ordinary application → M2 authority and tool semantics + M3 complete native streaming → M4 durable recovery/compaction → M5 nonblocking Ariadne semantics → M6 terminal/headless with M7 deterministic config → M8 end-to-end demos → M9 qualification → M10 distribution. Start M7 foundation and M9 fixtures early, not after UI. M3 and M2 can proceed independently after M1 contract; M4 and M5 may overlap once state boundaries are stable. M10 documentation can develop throughout, but install/publish gate last.

Concrete gates:
1. **Nonstreaming fixture:** one conversation agent executed by AiWorld; typed result/error is observable; ordinary agents still advance; no core changes.
2. **Local coding path:** disposable repository maintenance with read/write/edit and explicitly scoped process activity, actual executable verdict; bounded results, cancellation and denied effects proven.
3. **Native stream + recovery:** same-provider continuation with complete native calls/results; no effect based on partial response; cancellation and recovered uncertain effect produce explicit terminal semantics.
4. **Interaction + UI equivalence:** Ariadne drives nonblocking input, progress and steering independent of render mode; interactive, JSONL and embedded callers share observable state; existing adventures unchanged.
5. **Preview:** package-only smoke including LLM/CLI, qualification against pinned Pi, realistic demos and reproducible setup; no provider/network/Windows claims without actual verification.

## 4. Highest-risk integration points and blockers

| Risk | Why this is high risk | Gate/mitigation |
|---|---|---|
| External effect vs. durable state | Crash after a tool starts but before its result is durably recorded cannot generally be resolved by a checkpoint. OperationSite durable completed cache deliberately unsupported. | M4 crash/recovery acceptance; preserve uncertainty and require reconciliation; no silent repeat. Keep application-specific, not universal transaction machinery. |
| Provider-native streaming / continuation | Incomplete calls, differing terminal states and opaque signatures must not be lost; no live model entitlement guaranteed. | M3 native deterministic fixtures and explicit same-provider/model guard; qualified live smoke only with authorized keys. |
| File/process authority | Existing file size/lexical-root checks and process allowlist/cwd do not establish OS isolation; concurrent mutation, links, inherited environment and cancellation need precise guarantees. | M2 authority tests with temporary resources and documented OS privilege limits; fail safely. |
| Interaction/tick ownership | Console line/ask/choose handlers block; speculative asynchronous UI could mutate state off tick or steer during uncertain effect. | M5 one semantic projection, owner-tick handoff, cancel/queue semantics; regression adventures. |
| Preview packaging | LLM, context and Server absent from 1.0 release manifest; 1.0 manual workflow freezes version; old library CI not enough. | M9–M10 additive preview release gate, net8/net10 tests, dedicated clean package-only consumption; avoid modifying original manifest blindly. |
| Robotics platform | All 34 original failed supplemental executions caused by Windows-only OpenCvSharp runtime in Linux; user requested conditional Linux skips. Rerun: 36 passed, 18 reported skips, 0 failures (two skipped theories counted once each per TFM). | Qualify unchanged tests on Windows before 3D demo, or use already-qualified 2D simulated sample and visibly record 3D limitation. No physical control. |
| Original workspace absent | Only public remote checkout available, no evidence of user's local uncommitted state. | Public master is the accepted cloud baseline; preserve any later local user changes when transferring docs and targeted tests; no remote write was performed. |
| Baseline qualification limits | Stripe live tests skipped, LLM protocol fixtures not actual account access, no Windows/GUI/full solution run. | Record scope of claims; verify applicable platforms and credentials with explicit authorization only when needed for release. |

## 5. Deferred backlog (not M0 changes)

- Full platform matrix and preview package workflow; Windows 3D native qualification and only if justified, deliberate cross-platform native runtime support in existing sample. Do not change runtime mechanics for sample portability.
- Old CI branch/SDK/test-project coverage alignment and existing test warnings, isolated follow-up rather than unrelated cleanup. Public NuGet indexes confirm the ten 1.0 packages and prior 0.4.0 LLM/context/server packages; confirm artifact provenance and preview versions during distribution.
- Optional richer model catalog/ranking/availability for *fresh* conversations; OpenRouter native tool/stream support if prioritized later. No provider switching within a transcript.
- Ranged file read and other nonessential coding conveniences (multi-edit, named sessions, optional search/list polish); qualification may identify need for bounded reads under M2, but no Pi UI parity.
- Additional opt-in tooling, reporting, richer UI affordances, and server embedding only if actual preview feedback justifies them. No agent cognition framework or mandatory reviewer/planner.
- Explicitly excluded: new execution infrastructure, desktop GUI/debugger, new terminal engine, subscription OAuth, transcript translation, session branching, cloud sync, extension marketplaces/package managers, distributed orchestration, vector/embedding infrastructure, Copeland/Roslyn integration, new games/simulation/robotics stacks, physical deployment, hard real-time control, unrelated optimization/refactoring.

## 6. M0 closure

Audit and contract mapping complete; all ten release test suites and local package-only smoke passed (1,453 passed, 8 skips). Original supplemental 3D suite failed on Linux due to Windows native runtime; exact failures and counts in baseline. At the user’s request, only the nine affected test methods received Linux-only skip attributes; rerun succeeded, and no test body or product functionality changed. Final aggregate: 3,349 pass, 26 skips, 0 fail. Windows-native 3D cases remain unverified. Pi revision pinned, no Pi features implemented. M0 status **PASS for the agreed Linux baseline**; not a claim of Windows or live provider qualification. Next authorized work is a separate M1 milestone; stop here.
