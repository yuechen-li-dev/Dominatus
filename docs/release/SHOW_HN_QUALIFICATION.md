# Show HN consolidated qualification — M9

**Status: PASS under the accepted bounded, host-authorized Linux developer preview contract.** The original broad live coding-agent vision is not verified. Deterministic task success, native provider-wire fixtures, actual PTY and subprocess behavior, and live inference are different evidence classes. No critical correctness/authorization/data-loss defect found in the exercised contract; not a universal safety guarantee.

## Revisions and environment

- Original/current HEAD: `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`. Existing M0–M8 edits and untracked sources preserved; no commit/push. M9 adds only two test cases, comparison/test runner/audit scripts and reports. [Input manifest](SHOW_HN_M9_INPUTS.sha256): **974 files**, SHA256 **e4cb63121ced7e3475ddeca2fd2fff0d4902adfefcce62484bfa8969855b97ea**. This is a sorted per-file SHA256 fingerprint of actual tracked/nonignored untracked files (excluding output reports, mutable traceability and manifest itself, see audit.py). Excludes generated bin/obj/dependency caches. Verified with `sha256sum -c docs/release/SHOW_HN_M9_INPUTS.sha256`. Prior traceability SHA256 f7ef646c4fcbe1631d3337a59bf8568aac1cdd7afd65414ab80277fa9d25f58e. Reproducible source fingerprint, not a claim of hermetic reproducible binaries.
- [Frozen corpus](SHOW_HN_M9_CORPUS.md) SHA256 bb6ac4946a7bbb6dde10ff5d480f21a21bcde184f7ecae1aaa68ae64e918d71a; test file CodingToolsTests.cs SHA256 0a3878cde34e6e1ac8a7227e1efa3cddaeeb5632b2206c9fd8bfd7fbecc17114. Frozen before M9 outcomes. No task score requirements changed.
- Pi pinned commit `618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc`, inspected checkout HEAD verified, package metadata 1.8.0. [Source comparison and Pi runtime scope](SHOW_HN_PI_COMPARISON.md).
- 2026-12-04, Cloud Linux x86-64 Debian 13, kernel 6.18.64, glibc 2.41, 5 reported logical CPUs. .NET SDK 10.0.404 / MSBuild 18.9.15+2ab285486; NETCore and ASP.NET runtimes 8.0.34 and 10.0.15; generator netstandard2.0; TinyTown and some samples/tests target net10 only. Python 3.12.14 with pexpect, Git 2.56.1, Node 24.22.3/npm 11.19.1/Vitest 4.1.12 for Pi. SDK at /tmp/dominatus-sdk; actual trusted DOTNET_HOST_PATH /tmp/dominatus-sdk/dotnet. .NET build/restore reused normal local cache; no source substitution.
- Name-only environment credential check: OPENAI_API_KEY, ANTHROPIC_API_KEY, GEMINI_API_KEY, GOOGLE_API_KEY absent/blank; Cloud status no bound secrets or outbound identities. No unrelated secret search, no credentials requested or exposed. No live provider, payment or hardware operations. Fixture mode explicitly excludes provider credentials.
- GNU Readline `libreadline.so.8` installed; real subprocess + PTY tests executed both TFMs. DISPLAY/WAYLAND_DISPLAY/XDG_RUNTIME_DIR unset, no Xvfb; installed Godot 4.7.2.stable.official.ed1daf0bf not .NET-enabled. M8 actual scene C# loading failure and MonoGame no verified render documented; desktop state unknown in M9 status, not treated as a graphical success. No M9 graphical run, no Windows environment or qualification.

## Full regression — actual results

Frozen release build and application builds exited 0; incremental build reports **0 warnings, 0 errors** for release, CLI, ConversationDemo and CodingDemo. Test build commands exited 0; no new compiler warnings/errors in captured supplemental logs. Nonfatal VSTEST_ARTIFACTS_DIRECTORY fallback warning from test SDK remains; historical clean M0 build reported Stripe xUnit1051 warnings. This is incremental Linux qualification, not a clean Windows build.

Per-project executions (pass / skip / fail; dash = not targeted):

| Suite | net8.0 | net10.0 | Unique case instances across TFMs |
|---|---:|---:|---:|
| Ariadne console | — | 31/0/0 | 31 |
| Actuators.Audio | 50/0/0 | 50/0/0 | 50 |
| Actuators.HomeAssistant | 60/0/0 | 60/0/0 | 60 |
| Actuators.Payments.PayPal | 21/0/0 | 21/0/0 | 21 |
| Actuators.Payments.Stripe | 38/4/0 | 38/4/0 | 42 |
| Actuators.Payments | 29/0/0 | 29/0/0 | 29 |
| Actuators.Standard | 222/0/0 | 222/0/0 | 222 |
| Core | 264/0/0 | 264/0/0 | 264 |
| OptFlow.Generators | — | 26/0/0 | 26 |
| UtilityLite | 33/0/0 | 33/0/0 | 33 |
| **Frozen release subtotal** | | | **778** |
| Llm.OptFlow | 852/0/0 | 852/0/0 | 852 |
| Llm.Context | 70/0/0 | 70/0/0 | 70 |
| Llm.ContextDogfood | — | 23/0/0 | 23 |
| Server | 39/0/0 | 39/0/0 | 39 |
| TinyTown | — | 22/0/0 | 22 |
| Robotics.Quadcopter | 8/0/0 | 8/0/0 | 8 |
| Robotics.Quadcopter3D | 18/9/0 | 18/9/0 | 27 |
| MonoGameRtsDemo | — | 24/0/0 | 24 |
| Actuators.SemanticKernel | 70/0/0 | 70/0/0 | 70 |
| CLI subprocess/PTY | 28/0/0 | 28/0/0 | 28 |

| Counted set | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Frozen solution | 1491 | 8 | 0 |
| LLM on both frameworks | 1704 | 0 | 0 |
| Eight supplemental suites | 479 | 18 | 0 |
| CLI both frameworks | 56 | 0 | 0 |
| **Total regression executions** | **3730** | **26** | **0** |

3756 executions including skips; 1941 framework-normalized case instances including 13 skipped cases (1928 passed unique case instances, no failed). Method: `--list-tests` union of fully qualified display names for release and supplemental groups; LLM delayed theories list only 845 per TFM, actual TRX rerun reports 852 each with identical display-name multisets (851 distinct display names, one truncated theory-name collision; 852 case instances per TFM, not 852 distinct strings). 1940 distinct displayed names including CLI; 1941 case instances assuming both TFM rows with equal name multiset represent same theory rows. CLI 28 unique methods. Repeated corpus and demonstrations, package executables and isolated TRX rerun not added to regression total. Pi's 41 tests separate. Four additional test executions (two case instances x two TFMs) since M8.

Skips exactly previous Linux baseline: four Stripe live smoke operations per TFM lacking live qualification; 9 3D test methods per TFM use authorized Linux skip attributes because `OpenCvSharpExtern` was missing, Windows runtime package only. Original M0 logged 34 failures before authorized adjustment; retained assertion bodies and current platform skips, no new skip. No live payment. Nonrelease unrelated connector, template/engine benchmarking and graphical suites outside accepted M0–M8 supplemental matrix remain unqualified rather than silently included in totals. No full developmental solution/Windows or generic connector benchmark claim.

### Commands

```sh
export DOTNET_HOST_PATH="$(command -v dotnet)"
dotnet build Dominatus.Release.slnx -c Release -m:1 /nr:false
dotnet test Dominatus.Release.slnx -c Release --no-build -m:1 /nr:false
for suite in Llm.OptFlow Llm.Context Llm.ContextDogfood Server TinyTown Robotics.Quadcopter Robotics.Quadcopter3D MonoGameRtsDemo Actuators.SemanticKernel; do
  dotnet test "tests/Dominatus.$suite.Tests" -c Release -m:1 /nr:false
done
dotnet build src/Dominatus.Cli -c Release -m:1 /nr:false
dotnet build samples/Dominatus.Llm.ConversationDemo -c Release -m:1 /nr:false
dotnet build samples/Dominatus.Llm.CodingDemo -c Release -m:1 /nr:false
for tfm in net8.0 net10.0; do
  DOMINATUS_TEST_TFM="$tfm" python tests/Dominatus.Cli.Tests/test_cli.py
done
python tools/show-hn-qualification/run.py /tmp/dominatus-m9-results
```

Actual tests also used existing 2m blame-hang mini diagnostics. Local files /tmp/m9-release-{build,test}.log, /tmp/m9-llm-test.log, /tmp/m9-extra-*.log, /tmp/m9-cli-net*.log, /tmp/m9-list-*.log, /tmp/m9-trx/*.trx, /tmp/m9-*-build.log.

### Frozen package verification

`git diff` original baseline vs current frozen release solution, manifest, .github/workflows/publish-nuget.yml and both package smoke sources: unchanged. Pack all ten 1.0.0 manifest entries to an isolated temporary local feed using `dotnet pack ... -c Release --no-restore --no-build -o <feed> /p:Version=1.0.0`. Verified ten resulting nupkg names and OptFlow archive `analyzers/dotnet/cs/Dominatus.OptFlow.Generators.dll`, both net8/net10 DLLs, no generator in lib. Separate fresh NuGet cache and source only local feed, restore/run existing net10 Release.PackageSmoke exit 0: `Dominatus release package smoke: OK`. Also separate local 0.1.0 Core/Standard package feed for unchanged legacy Standard.PackageSmoke (not 1.0 or publication): exit 0, `File write/read: OK; File exists: OK; Time: OK; HTTP fake transport: OK; Package smoke: OK`. No push of either feed. Smoke references only subset of ten packaged libraries, not all APIs exercised. No LLM preview distribution/package claim. Logs /tmp/m9-pack.log, /tmp/m9-pack-smoke[-restore].log, /tmp/m9-legacy-*.log.

## Deterministic coding task evidence

[Corpus v1](SHOW_HN_M9_CORPUS.md) frozen definitions. Re-run script [run.py](../../tools/show-hn-qualification/run.py); existing fixtures plus two test-only exact-edit/read-recovery cases. Each test is independent fresh workspace/storage, exact oracle and timeout. Both frameworks passed all six, **12/12 task executions**. Same pipeline used product CLI read/fixed profile, existing typed tools and sample behavior, xUnit fixtures with real temporary files. No live mutation/process grants, no model-authored executable.

Metrics below: turns/proposals/accepted dispatches/denied/failed/fixture tokens for original objectives, elapsed process-level seconds (T6 spans both objectives, T4 includes reopen in elapsed). T1/T3 counters from actual JSONL usage and correlated stage events; T2/T5 counts asserted by new tests and fixed call list; T4 actual counts and source-defined token fields; T6 assertions plus two source-defined completions and fixed usage, not provider-measured inference.

| ID | Turns | Proposed | Dispatched | Denied | Failed | Tokens | net8 s | net10 s | Independent result |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| T1 | 2 | 1 | 1 | 0 | 0 | 16 | .734 | .789 | exact bytes unchanged; read payload, native correlated events, provisional/commit IDs, session completed |
| T2 | 2 | 2 | 2 | 0 | 0 | 4 | 1.994 | 1.921 | exact source reviewed, only one file, correct original read + edit result |
| T3 | 5 | 4 | 4 | 0 | 0 | 37 | 1.818 | 1.469 | exact two files; verifier exit 0; resume zero dispatch |
| T4 | 7 | 6 | 6 | 0 | 1 | 105 | .763 | .640 | verifier 1 then 0; exact final two files; 6 grants; no repeated calls |
| T5 | 3 | 2 | 2 | 0 | 1 | 6 | 1.819 | 1.492 | missing_resource correlated to next request; original successfully read; no file changes |
| T6 | 2 | 0 | 0 | 0 | 0 | 10 | 1.585 | 1.505 | 2 projected items compacted, 4 original items, full prior 1500 chars retained; budget fits |

T3 follow-up one turn, 9 tokens, 0 dispatches, .509 / .496 s; exact files independently checked again after second process. T4 follow-up one turn, 15 scripted tokens and 0 dispatches. Failed operations count ordinary verified failures, not failed task runs. T6 2200 estimated budget/200 reserve, independent exact original transcript checks; companion budget-exhaustion case rejected too-large objective before model call. All positive tasks zero denials expected; negative regression checks separate and mandatory, not presenting no-denial positive fixtures as authority proof. Native provider-specific SSE fixtures test real framing, fragmented arguments where native protocol uses them, retained reasoning/signatures, cancellation, invalid/duplicate and incomplete streams on each provider.

Pi: actual pinned agent-loop 40 pass plus selected-file T1 subset 1 pass. T2–T6 no runtime equivalence, no numerical comparison. See separate comparison report for evidence and precise authority/model/session differences. No live performance or autonomous task-reasoning claim.

## Durable recovery and authority qualification

Re-executed all ConversationSessionTests, ConversationAgentTests, NativeConversationStreamingTests, CodingToolsTests, ConversationInteractionTests and CLI tests on both TFMs. Selected concrete evidence (pass as part of tables, not extra counted tests):

| Required behavior | Source test or actual demonstration | Observed |
|---|---|---|
| Normal continuation and current authorization | Create_list_reopen_and_continue_with_current_authorization; CLI test_m7_configured_resume_reapplies_current_authority, T3/T4 | no replay and current grant enforced |
| Durable dispatch intent, abrupt exit and uncertainty | Interrupted_intent_requires_reconciliation_without_redispatch; SessionDemo --sessions child exit 73 inside fixed simulated handler, CLI test_recovery_required | one uncertain operation on reopen, explicit host reconciliation, zero repeats; blocked untrusted continuation |
| Completed unconsumed result | Durable_result_before_transcript_append_is_recovered; SessionDemo B | cached result consumed, handler not rerun |
| Corrupt/session revision conflict | Corrupt_version_and_interrupted_temp_file, Conflicting_revision_prevents_dispatch_and_overwrite, Inconsistent_lifecycle_is_rejected_even_with_valid_checksum, Exclusive_lease_and_identity_checks | no invalid session admission or conflicting overwrite/dispatch |
| Provider/model/workspace identity, duplicate call | Exclusive_lease_and_identity_checks, Duplicate_completed_identity_after_reopening_is_rejected, native identity fixture | rejected; no silently changing provider |
| Original history/compaction | T6, Compaction_preserves_complete_recent_tool_group_and_current_objective, Compaction_does_not_restore_prior_tool_authority | history retained and no authority resurrection |
| Interrupted stream | Interrupted_stream_does_not_commit_provisional_text; all three native partial-stream fixtures; SessionDemo E | user item only, no historical operations; transport disposal |
| Nonblocking conventional dialogue | Conventional_dialogue_line_question_choice_and_foreign_replies; Removed_conventional_agent_cancels_request_and_frontend_remains_usable; M5 A | unrelated agent progress while prompt pending |
| Streaming, input, steering | Streaming_queue_steering_and_followups; Steering_during_pending_actuator_waits_for_complete_result_group; native steering test; interactive PTY | complete tool group first, provisional distinct, no resetting resource counters |
| Approval exact ID, stale/duplicate and revocation | Approval_exact_request_denial_and_core_policy; Host_policy_rechecked_after_confirmation_and_model_cannot_grant_authority | exact correlated request, current authorization recheck, independent core veto |
| Cancellation | Cancellation_during_model_request_allows_conventional_agent_to_tick; Approval_cancellation_preserves_previous_durable_result; Conventional_agent_ticks_during_approved_process_and_cancellation_prevents_next_effect; CLI test_headless_interrupt_preserves_result, PTY cancellation | pending request/model/process cancelled when supported; subsequent effect blocked, previous committed result intact |
| Resource authority | CLI test_m7_untrusted_resources_do_not_grant_authority_or_execute, config malformed/authority rejection, resource path/link bound; CodingToolsTests | instructions/skill content contextual only, no policy override, read-only remains read-only |
| Independent typed extension | CLI test_m7_independent_extension, ConversationDemo --extension, Core ActuatorHostPolicyTests | conventional and LLM route same handler and core policy; invalid denied, no effect |

Session durability limits: trusted private local storage, checksummed snapshot/revision/lease, same-directory replace and flushed file, no power-loss or adversarial tampering guarantee; no exactly-once external effects, compensating action, backup or automatic rollback. Cancellation is not retroactive. All tests above exercise bounded operations in trusted fixture environments, not a guarantee under arbitrary OS permissions or concurrent hostile path replacement.

## Unified autonomy — re-executed demonstrations

Commands as [M8](SHOW_HN_M8.md) and previous milestone reports. ConversationDemo default, --streaming, --sessions, --interaction, --extension on net8/net10 **10/10 exit 0**; T4 CodingDemo both; TinyTown --conventional, --npc and --cooperation **3/3**; quad --review and --decline on both TFMs **4/4**. Production CLI T1/T3 and process continuation both. Logs /tmp/m9-demo-*, /tmp/m9-town-*, /tmp/m9-quad-*, /tmp/m9-corpus/*.log, results /tmp/m9-corpus-results.jsonl; these are transient environment paths. Actual excerpts retained here.

```text
Completed: Local clock is UTC+120 minutes.
Model turns=3; tool calls=3; tokens=45
Completed: Clock verified. 1 authorization; 1 correlated tool result; tokens=18
Interrupted during partial arguments; 0 authorizations, 0 calls, stream disposed.
A: reopened completed session; original correlated result retained.
B: durable unconsumed result observed; zero repeated operations.
C: abrupt child exit; uncertain intent required host reconciliation; zero repeated operations.
D: compacted 2 native items; original 4 items retained.
E: interrupted stream reopened with only committed user item; zero admitted calls.
```

```text
A: conventional dialogue resumed; unrelated agent kept ticking.
B: provisional assistant text observed before authoritative commit.
C: denied and core-policy-denied operations did not execute; approved read executed once.
D: steering applied after complete tool group; follow-up completed.
E: interrupted provisional stream; no new actuation; unrelated agent still ticking.
F: reopened uncertain operation visible; no reconciliation or redispatch from presentation.
Extension: conventional and LLM conversion 25 cm = 250 mm; invalid/host/core-denied calls blocked; correlated Ariadne results; 2 handler calls total.
```

```text
Completed: Verified.; 6 explicit fixture grants; 7 model turns; session [omitted]
Source-text verification passed.
Reopened session: verification retained; zero repeated operations.
LLM call count: 0
Observation: Maya at Cafe: VisitFriend; assistant: Observed activity: Maya at Cafe: VisitFriend
Clerk received: Maya at Cafe: VisitFriend
Town actions while model pending=18, human pending=0; published=1, declined=0, approved=0, core denied=1; correlated=True
Town actions while model pending=18, human pending=93; published=1, declined=1, approved=2, core denied=1; correlated=True
Simulation-only roll observation: 0.68 degrees, rate -1.85; end requested
Existing controller commands during pending human review=7; total=209; approved=True; simulated motors disarmed=True
Simulation-only roll observation: 0.68 degrees, rate -1.85; observation continues
Existing controller commands during pending human review=7; total=208; approved=False; simulated motors disarmed=False
```

Actual counters from this run match M8 (timing counts not required to match across runs). Conventional utility actions and existing control continue while optional semantic/human interaction is pending. Not all town state changes use typed actuation; new model-facing notice does, and the existing quad controller drives the simulation. No raw model motor commands, physical deployment, graphical observation or safety certification.

## Runtime observations

One measured process-level duration per task per TFM, not isolated overhead: table above includes startup, intentional fixture delays, filesystem and process verifier, tick pumping, xUnit for T2/T5/T6. Pi Vitest T1 test body 24 ms plus 1.88 s runner; not comparable to CLI path. No isolated suitable benchmark harness for the new conversation/session boundary; existing RTS benchmark measures different workload. No fabricated latency/throughput comparison. Existing actual idle-vs-wait progress counters show nonblocking behavior, not real-time latency guarantee. Defer representative session-size allocation/persistence latency profiling and repeated warm/cold sampling to post-release if necessary.

## Findings and release disposition

- **Critical blocker:** none demonstrated in the accepted scope. All applicable existing tests pass, no observed authorization/data-loss regression; no claim of exhaustive absence of defects.
- **Qualification limitation:** live API credentials unavailable; no live coding effectiveness, model performance, actual provider interoperability beyond native fixtures, Windows, graphical, physical or matched Pi mutation/compaction runtime evidence. Linux existing OpenCV and Stripe skips. Incremental build and local existing package smoke only, preview distribution M10.
- **Documented product limitation:** shipped live CLI selected-file read-only or confirmation, fixture coding fixed reviewed operations, no arbitrary process execution, no broad repository exploration or autonomous live edits, no cross-provider resume/branching, deterministic historical excerpt compaction, no OAuth/subscription/dynamic plugin load/RPC, trusted local session directory required, no OS sandbox or power-loss guarantee. Residual filesystem concurrent link/ancestor races documented M2/M7.
- **Deferred enhancement:** new provider families, model summarization, dynamic providers/extensions, richer discovery, cross-platform terminal and distribution, nonessential performance optimization. Remain outside this release contract.
- **Narrow release decision:** M10 should ship only explicitly bounded Linux developer preview with source-level library composition, fixture-backed coding, opt-in selected-file read only for live configured providers, native fixture qualification. No broad Pi-class usability or model reasoning marketing. M0–M8 user-accepted authority clarification remains; no new amendment required for bounded scope, but if original broad live coding-agent functionality is required, mark that goal partially satisfied and qualify separately before changing claims.

[Detailed M9 milestone audit](SHOW_HN_M9.md) and [traceability](SHOW_HN_TRACEABILITY.md). Stop at M9; no M10 distribution implementation or publication.
