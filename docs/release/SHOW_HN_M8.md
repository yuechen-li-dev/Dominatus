# Show HN M8 — Unified autonomy engine demonstrations

## Scope and baseline

M8.01–M8.07: four credential-free demonstration paths in three existing sample projects and the existing CLI. Starting repository HEAD `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`; continued the accepted, uncommitted M0–M7 working tree. All M8 implementation changes are sample-only. No changes to Core, provider adapters, runtime, authorization, coding-tool catalog, CLI, session format or frozen 1.0 package manifest. No additional permissions or platform skips. No commits/publication.

| Demonstration | Selected existing application | Why |
|---|---|---|
| Coding | `samples/Dominatus.Llm.CodingDemo` and M6 `src/Dominatus.Cli` | Existing M2 failure/correction oracle and fixed operations; existing CLI has streaming, JSON events, session reopening and fixed fixture profile. |
| Game AI | `samples/Dominatus.TinyTown` | Already headless, meaningful utility choices, HFSM/OptFlow, relationship state and mailbox visits. |
| Simulated robotics | `samples/Dominatus.Robotics.Quadcopter` (2D roll simulation) | Existing deterministic controller, simulated observations, typed motor mix commands, HFSM and two supported TFMs; avoids native 3D Windows visualization dependency. |
| Mixed agents | Same TinyTown, `--cooperation` | Real existing town simulation plus conventional clerk, optional town crier and Ariadne approvals in one world; no independent orchestration product. |

Inspected alternatives: GodotTinyTown (`scripts/TinyTownVillagerBrain.cs`, existing visual scene), MonoGame RTS (`RtsDemoSimulation.cs` and tests), StrideSandbox (engine-specific sample), 3D quadcopter (`DominatusFlightController.cs`, `DominatusFlightFlow.cs`, existing comparison tests). They need no product changes for this milestone. Also reused M1–M7 independent ConversationDemo (clock, streaming, sessions, interaction and shared typed extension), rather than starting another harness. The selected TinyTown and roll simulation have no graphics requirement.

## Reproduce on Linux

Prerequisites: checkout containing M0–M8 changes, .NET SDK 10 (with .NET 8 and 10 runtimes for both-framework runs); restore existing NuGet dependencies. No API keys, external inference, GPU, hardware or graphical desktop required. Use a trusted absolute dotnet host for the fixed process verifier.

```sh
export DOTNET_HOST_PATH="$(command -v dotnet)"
dotnet build src/Dominatus.Cli -c Release
dotnet build samples/Dominatus.Llm.CodingDemo -c Release
dotnet build samples/Dominatus.TinyTown -c Release
dotnet build samples/Dominatus.Robotics.Quadcopter -c Release
```

Run commands below from repository root. All selected demo paths are finite; successful exit is 0, invariant failure throws or returns nonzero. TinyTown originally targets net10.0 only; coding, CLI and 2D robotics support net8.0 and net10.0. The examples below use net10.0, also qualified net8.0 where supported.

## M8.01 — Bounded coding harness

```sh
dotnet run --project samples/Dominatus.Llm.CodingDemo -c Release -f net10.0 --no-build
```

The existing source-text fixture creates a disposable workspace with Widget.cs, reads it through standard typed read, proposes the exact 3→4 edit, creates WidgetTests.cs, invokes the host-defined verify operation, observes exit 1, edits 4→5 using the returned revision, verifies exit 0, then checks both files independently. All six calls have exact host-reviewed grants. The process is a precompiled trusted source-text verifier, **not** arbitrary shell or a build of model-authored code. The independent M2 fixture intentionally uses a known exact source-text oracle, not a test of model coding ability.

M8 adds streamed text via ILlmStreamingConversationClient and Ariadne ConversationInteraction/Pump/Poll, observes results and execution state, and persists the actual native transcript and lifecycle through M4 ConversationSession in a sibling directory outside tool roots. The original host and session are disposed; a new host reuses the fixed policy, reopens the compatible session and submits a follow-up. The fixture checks seven first-interaction turns, exactly six grants, the original results, a single follow-up turn, unchanged call-event count and exact final files again. Both temporary directories are removed in the fixture's finally. Session is not an authority grant.

Actual net10.0 output excerpt (session ID omitted; tool envelopes abbreviated only in prose):
```text
Provisional: Reviewed fixture step: read
shell (call-3): {"ok":true,"result":{"status":"process_failed","exitCode":1,"timedOut":false,"stdout":"","stderr":"Fixture expected return 5.\n"}}
shell (call-5): {"ok":true,"result":{"status":"success","exitCode":0,"timedOut":false,"stdout":"Source-text verification passed.\n","stderr":""}}
State: Completed
Source-text verification passed.
Completed: Verified.; 6 explicit fixture grants; 7 model turns; session [omitted]
State: AwaitingModelResponse
Provisional: Verified.
State: Completed
Source-text verification passed.
Reopened session: verification retained; zero repeated operations.
```

Integration excerpt, `samples/Dominatus.Llm.CodingDemo/Program.cs`:
```csharp
var agent = new ConversationAgent(new Fixture(), session, tools);
var world = new AiWorld(host);
var runtime = agent.CreateAgent(host); world.Add(runtime);
var interaction = new ConversationInteraction(agent, runtime, new HumanInteraction());
interaction.Inputs.Submit(objective);
```

The actual shipped CLI's complementary fixed-profile demonstration uses a bounded, one-pass verification, then process-level session continuation. This runs the production frontend and its existing policies, not a new coding CLI. In a new temporary directory:
```sh
demo="$(mktemp -d)"
mkdir "$demo/work"
printf 'initial fixture\n' > "$demo/work/Fixture.txt"
cli=src/Dominatus.Cli/bin/Release/net10.0/dominatus.dll
export XDG_CONFIG_HOME="$demo/config"
dotnet "$cli" agent --fixture --profile fixture-coding --workspace "$demo/work" \
  --session-dir "$demo/store" --json --prompt "Verify fixed text." > "$demo/events.jsonl"
sid="$(python -c 'import json,sys; print(next(e["sessionId"] for e in map(json.loads,open(sys.argv[1])) if e["type"]=="session"))' "$demo/events.jsonl")"
dotnet "$cli" agent --fixture --profile fixture-coding --workspace "$demo/work" \
  --session-dir "$demo/store" --resume "$sid" --json --prompt "Report persisted outcome." > "$demo/resumed.jsonl"
cat "$demo/work/Fixture.txt" "$demo/work/Fixture.note.txt"
```
Actual CLI run: first exit 0, four ResultAvailable events (read/edit/write/shell in order), four DispatchIntent events, resumed exit 0 with zero tool dispatches. Both terminal events report completed, empty uncertainCallIds. Actual final contents:
```text
reviewed fixture
fixed verification note
```

The reusable harness allows trusted C# applications to compose typed tools and narrowly reviewed operations; the shipped CLI remains bounded to its existing capability profiles and explicit host authority. Only the existing deterministic fixture-coding profile is granted the exact fixture mutations and trusted verifier. Live providers retain their existing restricted profile; no arbitrary shell, no unrestricted Pi parity, no new live write/process permissions. Fixture scripts determine decisions; neither sample proves live autonomous coding proficiency. The command named shell selects an exact preconfigured operation, not model-authored command lines. Reuse M2 filesystem/process restrictions and M1/M4 authority/lifecycle, no bypass. Source: `src/Dominatus.Llm.OptFlow/{ConversationAgent,CodingTools,ConversationSession,ConversationInteraction}.cs`, `src/Dominatus.Actuators.Standard`, `src/Dominatus.Cli`. Regression: M2 tool authority tests and M6/M7 CLI fixed profile test, plus new subprocess test checking failure, correction, streaming and reopened sample.

## M8.02 — Conventional game AI and optional model crier

```sh
dotnet run --project samples/Dominatus.TinyTown -c Release --no-build -- --conventional
dotnet run --project samples/Dominatus.TinyTown -c Release --no-build -- --npc
```

In conventional mode, four established townies run 100 ticks, selecting eat, sleep, work, visit and other actions using existing utility and OptFlow. No model object is registered or invoked; ordinary greetings replace optional scripted dialogue. Legacy no-argument sample and its prior dialogue behavior remain available. Conventional application behavior does not need an inference dependency; the existing sample project already references the optional LLM library to support its other modes.

The new town crier is a small ordinary ConversationAgent in the same AiWorld. Maya's post-action TownieSnapshot is delivered by the existing mailbox to a conventional OptFlow clerk. The observed snapshot, not a fabricated fact, is passed as a user objective to the fixture. While the first model response is held pending for three simulation ticks, conventional activity continues. The fixture proposes a typed PublishNotice bound to this observation identity; the host checks identity and the shared core IActuationPolicy admits only the activity topic and matching observation. The handler constructs a notice from the trusted snapshot, not model-supplied arbitrary text, and sends it to the clerk via existing mailbox. A second topic is denied; complete result identities/order and the actual notice are checked. No model access to townie BB mutation, movement, physics or relationship changes. This new optional path uses ordinary ConversationAgent rather than the legacy sample's host-driven immediate fake dialogue.

Actual excerpts:
```text
- tick 2: Lina slept
- tick 3: Maya ate at Park
LLM call count: 0
```
```text
Observation: Maya at Cafe: VisitFriend; assistant: Observed activity: Maya at Cafe: VisitFriend
Clerk received: Maya at Cafe: VisitFriend
Town actions while model pending=18, human pending=0; published=1, declined=0, approved=0, core denied=1; correlated=True
```

Sample integration: `samples/Dominatus.TinyTown/TinyTownDemo.cs` normal utility flow and snapshot; `TownReporter.cs` ordinary clerk flow and typed notice:
```csharp
yield return Ai.Until(c => c.Events.TryConsume<Observation>(ref cursor, null, out _observed));
EventCursor notices = default;
yield return Ai.Until(c => c.Events.TryConsume<Notice>(ref notices, n => n.ObservationId == _observed!.Id, out _received));
```
The original town simulation applies conventional action effects through its existing host/blackboard logic; not every existing world update was a typed actuator. All **new** model-facing world effects are the typed notice handler and policy. Tests: existing TinyTownDemoTests plus new conventional mode and optional reporter/mixed-mode cases. Headless state output, not a new game or rendering engine.

## M8.03 — Robotic supervisory control (simulation only)

```sh
dotnet run --project samples/Dominatus.Robotics.Quadcopter -c Release -f net10.0 --no-build -- --review
dotnet run --project samples/Dominatus.Robotics.Quadcopter -c Release -f net10.0 --no-build -- --decline
```

The established simulated roll controller starts at 18 degrees. Existing sensor/plant state, numerical controller, HFSM and typed MotorMixCommand continue unchanged. A separate conventional supervisor in the same world waits for the existing roll/rate tolerances, captures BB observations and presents an Ariadne nonblocking Diag.Choose request. The simulated frontend waits 12 simulation ticks and responds by the pending interaction identity. The vehicle continues generating typed motor commands while waiting. If the simulated operator chooses end, the supervisor rechecks the existing stability predicate, then sets the existing trusted DisarmRequested flag; the original controller, not the human or model, interprets that flag and produces the existing disarmed zero command. If declined, the observation continues and no disarm occurs before the finite demonstration exits.

Actual net8.0/net10.0 output (counts can differ slightly because of async completion timing):
```text
Simulation-only roll observation: 0.68 degrees, rate -1.85; end requested
Existing controller commands during pending human review=7; total=209; approved=True; simulated motors disarmed=True
Simulation-only roll observation: 0.68 degrees, rate -1.85; observation continues
Existing controller commands during pending human review=7; total=208; approved=False; simulated motors disarmed=False
```

Source: `samples/Dominatus.Robotics.Quadcopter/QuadcopterAttitudeController.cs` and the new sample-only `SupervisoryDemo.cs`:
```csharp
yield return Ai.Until(_ => Stable());
// Capture the existing simulated roll and rate, then ask through Ariadne.
yield return Diag.Choose("sim.review",
    $"Simulated stable observation: roll={roll:F2}, rate={rate:F2}. End simulated run?",
    [Diag.Option("finish", "End simulation"), Diag.Option("continue", "Continue observing")], choice);
```
Existing controller constraints and authored states unchanged. No LLM involved, no raw motor access from semantic/human interface, no LLM in numerical loop; this is a **simulation-only** example of supervisory review at a defined observation boundary, not physical hardware, hard real-time control or a safety-certified design. Two additional tests per TFM verify tolerances, progress during review and both outcomes. Existing 3D tests run with the previously authorized 18 OpenCV Linux skips across both TFMs.

## M8.04 — Mixed-agent cooperation

```sh
dotnet run --project samples/Dominatus.TinyTown -c Release --no-build -- --cooperation
```

Same simulated town, with a conventional clerk awaiting its relevant observation and notice, ongoing utility-driven townies, the bounded model crier, and a simulated human frontend consuming trusted Ariadne approval requests. The actual flow is observation → clerk event → model proposal → exact correlated human response and current host checks → existing core policy and typed notice → mailbox delivery → clerk consumes correct identity → model receives ordered results. Three proposed calls: first activity request explicitly denied, separately identified second approved/published, third approved by human but independently denied by shared core policy (unsupported topic). Approval is a veto, never a capability grant. Only one notice reaches the handler and the clerk. Conventional actions continue both before model completion and while human approval is pending. The model learns the actual denial/approval results; the fixture verifies each result identity and the published text.

Actual output:
```text
Observation: Maya at Cafe: VisitFriend; assistant: Observed activity: Maya at Cafe: VisitFriend
Clerk received: Maya at Cafe: VisitFriend
Town actions while model pending=18, human pending=93; published=1, declined=1, approved=2, core denied=1; correlated=True
```

Source `TownReporter.cs`: ConversationTool.Create binds a typed command and checks the admitted observation; `ConversationInteraction` supplies the trusted confirmation callback. The conventional clerk is an ordinary AiAgent/HfsmInstance, not an LLM reviewer. The earlier `samples/Dominatus.Llm.ConversationDemo --extension` also runs conventional and LLM agents using the same typed actuator and policy; `--interaction` qualifies streaming, approval, nonblocking conventional interaction and steering. These remain independent embeddable paths, not CLI dependencies.

## M8.05 — Architecture reuse matrix

| Existing component | Coding | Conventional/optional game | Simulated robotics | Mixed cooperation |
|---|---|---|---|---|
| Agent creation/tick owner | AiWorld + ConversationAgent.CreateAgent | Established town HFSM agents + optional crier in same world | Existing vehicle and supervisor HFSM in same world | Same town, clerk + crier |
| Behavior authoring | Existing conversation OptFlow behavior | Town HFSM/OptFlow utility choice with optional authored clerk | Authored hybrid controller and supervisor OptFlow | Town utility and clerk plus ConversationAgent |
| Decision mechanism | Scripted provider fixture | Needs/schedules and optional semantic fixture | Numerical control + trusted human choice | Utility/deterministic, model and human |
| Observation and state | Typed read, result payloads, own native transcript | Actual TownieSnapshot from BB; world tick, relationships | Roll/rate simulated plant observations, BB and controller mode | Snapshot received by conventional clerk |
| Communication | Correlated tool/native results, events | Existing visit mailbox/events, typed notice mailbox | Existing control state, correlated Ariadne choice | Observation + notice mailbox with exact identity; approval and result events |
| Typed actuation | Standard read/edit/write/process | Bounded PublishNotice for new optional model path | Existing MotorMixCommand and Ariadne choice | Typed notice and core policy; existing confirmation |
| Authority/domain constraints | Fixed grants, sandboxed file roots, named verifier, existing policy | Host checks observation; shared policy checks topic and identity | Existing tolerances and controller constraints; trusted supervisor rechecks | Denial + approval + independent core policy veto |
| Ariadne | ConversationInteraction for streaming, existing CLI | Optional reporter presentation | Nonblocking choice, simulated frontend | Host-controlled confirmation, correlation |
| Persistence | ConversationSession, explicit reopen and no repeat | In-memory simulation (not session product) | In-memory simulation | In-memory simulation; M4 unchanged |

Not all applications use every subsystem. Shared engine, separate decision algorithms; no new scheduler or orchestration framework.

## M8.06–.07 — Qualification and presentation limitations

Linux SDK 10.0.404 baseline; existing package and project target frameworks unchanged. .NET 8 and .NET 10 qualified where supported. Graphical qualification attempted: installed Godot `4.7.2.stable.official.ed1daf0bf` did not have a loader for C# scene scripts (`No loader found for resource: res://scripts/TinyTownMain.cs` and dependent script/scene parse errors), despite command exit 0. MonoGame existing graphical process was attempted with no DISPLAY or WAYLAND_DISPLAY; it timed out after 12 s with `XDG_RUNTIME_DIR is invalid or not set in the environment`. Cloud desktop initialization failed (`the gaas-browser node_repl sandbox cannot be disabled`), so no actual rendered graphical result was observed and no screenshot is supplied. Existing MonoGame RTS headless simulation tests remain applicable. No graphics mockups or claims of graphical/Windows qualification. The selected demos run headlessly; the graphical alternatives are separate samples, not equivalent visuals of the new crier. Windows/OpenCV visualization and 3D native behavior were not qualified beyond the accepted Linux cases.

No provider keys requested or used. Fixture qualification only; no live inference, provider latency/availability or human-in-the-loop production review claimed. Simulated approvals and fixture model decisions are deliberately reproducible. CLI interactive PTY and headless tests remain real process tests. The small sleep in sample pumps permits async completion to reach owner ticks; observed progress counts may vary with scheduling and are tested for positive progress, not exact timing.

### Automated regression (actual results)

All Release builds succeeded: frozen release solution, CLI, ConversationDemo, CodingDemo, TinyTown and 2D quadcopter. No warnings/errors in recorded incremental builds.

| Qualification | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Frozen release solution (including Ariadne) | 1,491 | 8 | 0 |
| Llm.OptFlow net8.0 | 850 | 0 | 0 |
| Llm.OptFlow net10.0 | 850 | 0 | 0 |
| Llm.Context (two TFMs) | 140 | 0 | 0 |
| ContextDogfood | 23 | 0 | 0 |
| Server | 78 | 0 | 0 |
| TinyTown net10.0 | 22 | 0 | 0 |
| Quadcopter 2D (8 each TFM) | 16 | 0 | 0 |
| Quadcopter 3D (two TFMs) | 36 | 18 | 0 |
| MonoGame RTS | 24 | 0 | 0 |
| Actuators.SemanticKernel | 140 | 0 | 0 |
| CLI subprocess/PTY net8.0 | 28 | 0 | 0 |
| CLI subprocess/PTY net10.0 | 28 | 0 | 0 |
| **Total** | **3,726** | **26** | **0** |

Nine additional test executions since M7: three TinyTown cases, two supervisory outcomes per TFM, one coding subprocess case per TFM. No original tests altered to change assertions; no additional skips. Existing 8 Stride release and 18 Windows/OpenCV simulation skips retained. The new tests exercise runtime observations, actual communication, actual effects and policy vetoes; the full previous authority, cancellation, recovery, adapter, Ariadne and CLI PTY suites run unchanged. Coding sample also ran directly on each TFM. Verified all original ConversationDemo entry points (default clock, --streaming, --sessions, --interaction, --extension) separately on both TFMs: all 10 exit 0. TinyTown conventional, npc, cooperation executions and both robotic review outcomes on each TFM exit 0.

Reproduction (build both CLI and sample DLLs before Python qualification):
```sh
dotnet build Dominatus.Release.slnx -c Release -m:1 /nr:false
dotnet test Dominatus.Release.slnx -c Release --no-build -m:1 /nr:false
dotnet test tests/Dominatus.Llm.OptFlow.Tests -c Release -m:1 /nr:false
for suite in Llm.Context Llm.ContextDogfood Server TinyTown Robotics.Quadcopter Robotics.Quadcopter3D MonoGameRtsDemo Actuators.SemanticKernel; do
  dotnet test "tests/Dominatus.$suite.Tests" -c Release -m:1 /nr:false
done
dotnet build src/Dominatus.Cli -c Release -m:1 /nr:false
dotnet build samples/Dominatus.Llm.ConversationDemo -c Release -m:1 /nr:false
dotnet build samples/Dominatus.Llm.CodingDemo -c Release -m:1 /nr:false
for tfm in net8.0 net10.0; do
  DOMINATUS_TEST_TFM="$tfm" python tests/Dominatus.Cli.Tests/test_cli.py
done
```

Current environment evidence: /tmp/m8-release-build.log, /tmp/m8-release-test.log, /tmp/m8-llm-test.log, /tmp/m8-extra-*.log, /tmp/m8-cli-net*.log, /tmp/m8-town-*.log, /tmp/m8-quad-*.log, /tmp/m8-coding-net*.log, /tmp/m8-cli-demo.jsonl, /tmp/m8-cli-resume.jsonl, /tmp/m8-demo-*.log, /tmp/m8-godot.log, /tmp/m8-monogame-graphics.log. Excerpts above retained in repository documentation; /tmp files are transient.

## Changes and limits

- Reusable production library/CLI LOC: **0**. New sample files: TownReporter.cs (157 lines), SupervisoryDemo.cs (75) and sample Program.cs (6). Existing TinyTown source net +24 lines; M2 CodingDemo previously documented as 128 C# lines, now 171 (net +43). Approximately **305 net C# sample lines** (+2 sample project configuration lines), tests/docs separate. Existing accepted uncommitted M2 sample has no Git baseline to derive exact added/deleted lines; use the documented M2 LOC and current line count for the sample estimate.
- TinyTown offers an optional semantic NPC in the headless sample only; no model drives routine utility decisions. The sample uses an in-memory observation and notice, not persistent game state. Human decisions are scripted by the demo frontend, not a production gameplay UI.
- Supervisory review is only a toy roll plant; physical deployment, flight control qualification, safety certification and hard real-time guarantees excluded.
- Coding fixture tests an exact text transformation with a trusted verifier. No model-authored executable or unreviewed shell execution. Not a quantitative comparison, not proof of general repository-maintenance success or live provider reliability.
- All selected Linux demos run; actual graphical and Windows execution unavailable, live providers not qualified. Accepted Linux contract is the scope of the M8 gate.

**M8 status: PASS — credential-free Linux demonstration and applicable regression contract.** No contract amendment proposed; record the intentionally bounded qualification and graphical limitations.

## M9 and M10 recommendations (not implemented here)

M9: use the pinned Pi revision `618bc2a55c70da98b56adc3616d3ab2c4cb6d3fc`, clean disposable task snapshots, equivalent explicitly granted capabilities and resource budgets, independent task oracles, and documented differences in authority rather than claiming unrestricted shell parity. Report fixture versus genuinely live runs separately. Include cancellation/recovery and authorization effect checks; characterize uncertainty without automatic replay. Do not turn fixture success into a live coding effectiveness metric.

M10: feature the four actual commands and reuse matrix, explicitly label deterministic fixtures, headless gameplay and simulation-only control; include actual graphical captures only on a compatible display/engine build. Arrange separate Windows/Godot .NET/3D native and live-provider qualification if available. Preserve M6/M7 GNU Readline and Windows terminal distribution concerns, convenient CLI installation and package-only smoke; frozen manifest remains unchanged. No screenshot mockups or benchmark claims.

Stop at M8; M9 is not started.
