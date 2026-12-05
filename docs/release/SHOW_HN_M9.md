# M9 — Comparative qualification and release audit

**PASS for the accepted bounded, host-authorized Linux developer preview.** Qualification does not establish general live Pi-class coding capability. No M9 product changes, commits, pushes or publication. Original HEAD `7b52df3024656ec811b9b1ceb4208cd2464eb6ab` plus accepted M0–M8 working tree. Pi pinned `618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc`.

## Deliverables

- [Consolidated qualification](SHOW_HN_QUALIFICATION.md): environment, full actual counts, captured demo evidence, recovery, authority, package checks, performance context, limitations.
- [Pinned Pi comparison](SHOW_HN_PI_COMPARISON.md): evidence classification for every requested capability, actual offline runtime checks and unavailable comparisons.
- [Frozen corpus v1](SHOW_HN_M9_CORPUS.md), [input hashes](SHOW_HN_M9_INPUTS.sha256), [repeatable runner](../../tools/show-hn-qualification/run.py), [audit script](../../tools/show-hn-qualification/audit.py), [minimal Pi read-only test adapter](../../tools/show-hn-qualification/pi-read.test.ts).
- [Traceability](SHOW_HN_TRACEABILITY.md) retains historical M0–M8 mappings plus final M9 evidence-level audit.

Read M0 baseline, original implementation plan, all M1–M8 reports and traceability. Existing baseline/skip decisions remain unchanged. M9 frozen input manifest hash e4cb63121ced7e3475ddeca2fd2fff0d4902adfefcce62484bfa8969855b97ea, 974 SHA256 path entries checked; corpus hash bb6ac4946a7bbb6dde10ff5d480f21a21bcde184f7ecae1aaa68ae64e918d71a.

## Implemented requirements and results

| M9 ID | Evidence / disposition |
|---|---|
| .01 revisions | Baseline/current HEAD, exact Pi HEAD, working-tree manifest, toolchain, credential presence only, terminal/display availability in qualification; source hash, no commit |
| .02 regressions | **3730 passed / 26 accepted skips / 0 failed** (3756 executions, 1941 framework-normalized unique case instances including 13 skips; 1940 distinct display names). Release + 1704 LLM + eight supplemental + CLI; 10 manifest packages locally packed and package-only smoke both frozen and legacy |
| .03 functional comparison | Matrix per requested capability, pinned source/docs, not a product ranking; precise source vs runtime status |
| .04 frozen corpus | Six independent tasks frozen before collecting outcomes, exact bytes/oracles, limits and permitted actions; new test-only T2 and T5, no broadened authority |
| .05 Dominatus corpus | 12/12 task executions passed .NET8/.NET10, actual failed verifier and missing file, successful correction, durable resume and context cap; reported metrics and wall times |
| .06 Pi comparative | 40 original offline agent-loop cases passed; 1 minimal selected-file T1 subset passed, same objective and file result, non-equivalent outer layers; T2–T6 unqualified (explicit reasons); no live comparison |
| .07 live provider | Unqualified: no approved env key available; don't infer live performance |
| .08 recovery | Both TFMs M4 tests and separate abrupt-child demo exit 73 detected uncertain intent, explicit reconcile, no redispatch; normal reopen, result persisted, corrupt/conflict/identity and provisional stream cases, history retained |
| .09 interaction/authority | Both TFMs communication/approval/recheck/core veto/cancel, CLI actual PTY and resource-authority tests, independent C# shared handler |
| .10 autonomy | T4 + CLI, TinyTown 3 modes, quad 2 scenarios x 2 TFMs, original ConversationDemo 5 modes x 2 TFMs all exit 0; actual counters and excerpts in qualification |
| .11 architecture/footprint | Baseline-relative measured lines below, Core/OptFlow/Context/synchronous Ariadne unchanged; explicit composition refs only |
| .12 overhead | Single per-task process-level wall samples and real conventional progress counters, no isolated microbenchmark or misleading comparative latency; deferred representative profiling |
| .13 blockers | No exercised critical blocker; explicit release qualification, product and deferred categories in qualification |
| .14 traceability | Evidence-level overlay; original live coding breadth and M10 distribution not satisfied/claimed; user-approved narrower contract preserved |

The two test-only cases were added to existing `tests/Dominatus.Llm.OptFlow.Tests/CodingToolsTests.cs`: exact single-file read/edit, actual missing-resource result fed to next model turn then successful selected read. The private test fixture Start parameter widened to existing ILlmConversationClient; existing test assertions and grants unchanged. No new production process/filename/grant. T6 uses prior context test with actual original transcript checks. Full native/authority regression is independent of the success-path corpus. Pi test adapter only selects existing read tool through built-in pluggable operations, evaluates exact temporary file and one read, no shell; no tracked Pi edits or alternate architecture.

## Cumulative implementation footprint (M0 baseline to final M9)

Method: physical source lines (including blank/comment lines) rather than semantic statements, `git diff --numstat 7b52df3...` for modifications, UTF-8 splitlines for new nonignored files; separate C#/test scripts/docs/project configuration. No generated outputs, dependencies, manifest hash list, binary artefacts. Existing accepted uncommitted files counted as *new relative to original baseline*, not mistakenly M9 additions. Test runner/audit/comparison adapter separated from product. See audit.py, reproducible with `python tools/show-hn-qualification/audit.py`. New file count and modified file add/delete separately; modified additions are actual diff lines, not full contents of modified files.

| Category | New files | New LOC | Modified files | Added / deleted | Net incremental |
|---|---:|---:|---:|---:|---:|
| Reusable production libraries | 13 | 2359 | 15 | +259 / -87 | **2531** |
| CLI production (C#) | 8 | 1050 | 0 | 0 / 0 | **1050** |
| Sample integration | 9 | 1150 | 2 | +37 / -13 | **1174** |
| Automated test code (C#, Python, excludes new qualification scripts) | 8 | 3179 | 7 | +88 / -9 | **3258** |
| M9 qualification scripts including Pi test adapter | 3 | 243 | 0 | 0 / 0 | **243** |
| Documentation (M0–M9, including corpus, excluding generated fingerprint) | 15 | 2121 | 0 | 0 / 0 | 2121 |
| Build/project/package configuration | 3 | 37 | 4 | +9 / -0 | **46** |

Net cumulative product/library + CLI = **3581 lines**, or 3627 incl. configuration; with demonstration source = **4801**. Historical M0 anticipated 2430–5220 incremental production lines for M1–M10 (2400–5100 through M9 by subtracting M10 envelope); these measured figures are within the broad envelope, but sample vs library lines were estimates, not targets. M9 incremental *production* **0 LOC** (within 0–150 estimate). Prior milestone deltas were approximate and not summed. Total code size is not evidence of correctness or architectural superiority.

### Invariants checked against baseline

| Boundary | Result |
|---|---|
| src/Dominatus.Core | unchanged, no new scheduler/state/actuation model |
| src/Dominatus.OptFlow (and generators) | unchanged, existing authoring/tick paths |
| src/Dominatus.Llm.Context | unchanged, existing container/store/loadout/manifest reused |
| src/Ariadne.Console | unchanged synchronous dialogue application; existing tests pass |
| Dominatus.Release.slnx | unchanged |
| docs/release/DOMINATUS_1_0_PACKAGE_MANIFEST.md / publish-nuget.yml | unchanged; 10 local pack and smoke |
| Ordinary LLM-free agents | unchanged Core dependency tree; Ariadne nonblocking implementation remains Core/OptFlow only |
| Production process authority | no M9 changes; M2 bounded named operation and M6 fixture-only write/process retained |

New references relative to baseline: Llm.OptFlow directly references existing Standard (typed tools), OptFlow (ordinary behavior), Ariadne.OptFlow (interaction adapter), retaining Core/Context. CLI project depends on optional LLM library, not Core changes; added to **development** solution only and nonpackable. Robotics sample references Ariadne and adds entry point, not new controller. Independent conversation/coding samples and LLM test process fixture use existing projects. No new reusable third-party NuGet dependency in this work. Terminal native imports GNU Readline libreadline.so.8 and libc for Linux poll; Python/pexpect test-only. M10 must review native availability/licensing/distribution and separately qualify Windows terminal; no replacement renderer now.

Actual architecture evidence: a ConversationAgent is an ordinary agent behavior, calls asynchronous provider and typed commands within existing runtime, owner-tick event state and shared IActuationPolicy. Local durable session records boundary outcomes, not independent scheduling. Ariadne request/queue semantics reusable for conventional and LLM agents. Core remained unchanged while model optional, clerk/utility townies and deterministic controllers actively progressed while model/human pending. Independent C# application composes the same typed handler, no CLI dependency.

## Findings and release recommendation

Critical defect: none demonstrated in accepted exercised paths. Regression and package smoke pass with existing skips; no new product fixes required. This is not security certification. Accepted no broad arbitrary shell, trusted code host, no live writes/run beyond existing approved scopes; no model register/escalation. The original wider coding productivity target is **partially satisfied**: meaningful deterministic text-maintenance and session/authority execution proven, not real LLM-driven repository exploration, edits/build/test workflows or general live maintenance. Explicitly distinguish this limitation from unsupported features and unavailable qualification.

Qualification limitations: no actual live provider calls, matching Pi mutation/session/compaction benchmark, external inference token cost or model reasoning; Linux only, no graphical renderer available, Windows link/terminal/OpenCV unqualified. Stripe live skips; 3D original Linux native loader failure remains documented. Product limits: bounded text and fixed named operations, selected-file live read, deterministic excerpt compaction, same-provider/model resume, local private storage/checksum not authenticated or power-loss proof, no automatic external-effect replay, cross-provider branching, OAuth, plugin marketplace or generalized RPC. Deferred: broad provider ecosystem, richer skill/discovery, GUI/Windows/hardware not required, measured overhead on representative transcripts if warranted.

No **new** contract amendment proposed for the accepted bounded scope. Recommend explicit M10 release decision: a unified autonomy engine Linux developer preview with a bounded, fixture-qualified coding harness, real PTY and machine-readable mode, three native protocol adapters qualified against deterministic response fixtures, trusted C# composition and simulated robotics. Say live selected-file read is implemented but not live-qualified here; do not market “Pi parity”, unrestricted shell, proven live coding productivity or comparative superiority. If a general live-purpose coding assistant is required, mark that goal unqualified/partial and arrange separate authorization and meaningful live qualification before that claim. M10 source/build/distribution and user docs remain pending; do not alter frozen 1.0 manifest.

Public claims supported: running deterministic and optional LLM-driven behaviors through existing Core/OptFlow; typed shared policy and nonblocking human interaction; native streaming wire fixture validation; durable replay-aware local sessions with explicit uncertainty; controlled temp-file operations and verifier failures/recovery; actual Linux terminal, headless and JSONL operation; headless game and simulated supervisory examples.
Public claims not supported: live model reasoning or coding performance, comprehensive Pi replacement/benchmark win, cross-platform/graphical/hardware qualification, arbitrary script/process execution, universal sandbox, exactly-once/power-loss/rollback guarantees, installed preview distribution.

M9 complete. Stop before M10. No commit/push/publish.
