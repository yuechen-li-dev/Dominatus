# Show HN M6 — Interactive terminal and headless CLI

Baseline: `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`, continuing the accepted uncommitted M0–M5 work. **One Dominatus execution path; three frontend consumption modes.** No new runtime, persistence, permission, dialogue or renderer framework.

## Architecture and boundaries

- `src/Dominatus.Cli/Dominatus.Cli.csproj`: optional executable, assembly name `dominatus`, version 0.2.1-preview, net8.0/net10.0. Added to the development solution only. Depends on existing Llm.OptFlow (and its existing Ariadne dependency); conventional Ariadne has no new dependency. Frozen release solution and 1.0 package manifest untouched.
- `Options.cs`: small explicit argument parser, workspace/session-directory validation, limits, profile selection. No project configuration discovery.
- `Application.cs`: trusted composition of existing client, ActuatorHost, typed CodingTools, current host policy, ConversationSession, AiWorld, ConversationAgent and ConversationInteraction. One owner tick calls interaction Pump then world Tick. No parallel execution loop. `ReviewedFixture.cs` is the fixed credential-free text-only M2-style qualification profile.
- `Program.cs`: one composition and owner-loop entry path for interactive, single-prompt and JSONL; commands, cancellation, session switching and terminal outcome.
- `Presentation.cs`: Ariadne response/tool/progress/human-request projection only. No authoritative transcript copy. A small transient per-response text buffer compares provisional chunks with committed text; normally a commit marker replaces duplicated text. A differing authoritative message is displayed distinctly.
- `Terminal.cs`: system GNU Readline callback adapter on Linux. Uses existing line-editing/history/paste/redisplay and terminal setup/removal; no custom terminal editor or rendering engine. No terminal dependency in headless mode. Existing synchronous Ariadne.Console adventure app and handlers remain unchanged. Reused M5 nonblocking HumanInteraction, request IDs, queue, Pump/Poll and presentation semantics instead of its legacy blocking ConsoleUi methods.

## Build and command reference (M6.01/M6.02/M6.08)

From repository root:

```sh
dotnet build src/Dominatus.Cli -c Release -m:1
dotnet src/Dominatus.Cli/bin/Release/net10.0/dominatus.dll --help
dotnet src/Dominatus.Cli/bin/Release/net10.0/dominatus.dll --version
```

Examples below omit the assembly invocation prefix as `dominatus` (use the compiled DLL with dotnet as above; pack/install distribution is M10).

| Command | Meaning |
|---|---|
| `dominatus agent --fixture --workspace W --session-dir S` | Interactive deterministic session; Linux TTY required. |
| `dominatus agent --fixture --workspace W --session-dir S --prompt "read"` | Single-objective human-readable headless run. |
| Add `--json` to headless invocation | Machine-readable JSON Lines on stdout only. |
| `dominatus agent ... --resume SESSION_ID` | Explicit compatible session open; interrupted objectives continue only after checks. Interactive completed/ready sessions wait for an objective. |
| `dominatus agent ... --resume SESSION_ID --prompt "follow up"` | Headless continuation of a ready/completed session. An interrupted session requires resume without a new prompt (use --json for headless). |
| `dominatus sessions --workspace W --session-dir S` | List session identity, provider/model, state and workspace. |
| `dominatus models` | Lists fixture and supported configured native provider/model choices; no provider account discovery. |
| `dominatus --help`, `dominatus --version` | Usage and application version. |

Options: `--workspace` (current directory default), `--session-dir` (user local application data dominatus/sessions default), `--fixture` or `--provider openai|anthropic|gemini --model MODEL`, `--file RELATIVE_PATH`, `--profile read-only|confirm-read|fixture-coding`, `--turns`, `--tools`, `--tokens`, `--seconds`, `--context`, `--reserve`. Defaults match M1 limits (12 model turns, 24 tool attempts, 32768 tokens, 120 seconds), and 32000 model-facing context estimate with 1024 reserved output. Limit/budget flags configure new sessions; reopen uses the recorded M4 objective limits. Session/workspace paths are normalized and must be disjoint; existing linked ancestors reject. Choose a trusted private storage directory outside workspace roots. No credentials accepted in CLI arguments.

## Interactive input and editing (M6.02/M6.03/M6.07)

Normal terminal scrollback with a prompt, banner (name/version/workspace/provider/model/session/profile/file), labelled user, assistant, tool, approval, status and usage lines. Native Readline provides cursor movement, backspace/delete, history up/down, paste and redisplay while the owner tick continues. No color dependency, no full screen or transcript redraw. For multiline input type /multi, paste or enter lines, then /end; /cancel cancels the multiline buffer. Ordinary lines submit objectives; use /multi for pasted multiple lines to avoid interpreting them as separate input/commands. Input is capped at 65536 characters; history is process-local and not persisted.

| Interactive command | Semantics |
|---|---|
| Plain line, `/followup TEXT` | Initial objective or FIFO queued follow-up when busy. |
| `/multi`, `/end` | Collect literal multiline input; submit once at end marker. |
| `/steer TEXT` | Queue steering only while active; applies after the complete preceding native tool-result group. |
| `/drop ID` | Remove identified pending input. |
| `/approve ID`, `/deny ID` | Reply only to exact identified pending host approval request. |
| `/cancel` | Cancel active objective (or multiline buffer), suspend queued submissions. Ctrl+C also cancels. |
| `/new` | New session using current host configuration. |
| `/sessions`, `/resume ID` | List and explicitly open/continue compatible session. |
| `/model` | Show active configured provider/model; select another by restarting with --model (fresh session). |
| `/help`, `/exit` | Help and graceful exit. |

Session switching rejects active execution, queued input and pending approval; drop/cancel explicitly first. A switch from a recovery-blocked session informs the user that its unresolved records remain stored. No automatic resume on startup. A new explicit objective can reactivate a suspended queue only when M5 says the conversation is ready. A cancelled terminal conversation needs a new session or explicit compatible reopen. Uncommitted inputs on exit are counted and reported, not silently persisted or replayed.

## Streaming and tool authority (M6.04/M6.05/M6.09)

Projection uses existing Ariadne Pending, Provisional, Committed, Failed and Cancelled phases. Each delta renders immediately as provisional text; identical committed response produces only a commit marker. Terminal sanitizes control/format characters in displayed text and bounds tool result excerpts; JSONL preserves escaped event data. Per-type event projection is not a globally ordered historical log; correlate by stream/call/request identity. Context estimates, reserved output and compaction boundary appear as progress; usage appears when reported.

Capability profiles are trusted host configuration, independent of model input and prior sessions:

- **read-only** (default): existing M2 CodingTools read capability restricted to the one exact host-selected workspace-relative file. With no file specified live, read requests deny. Fixture defaults to Fixture.txt. No live write, edit, or process permission; both tool authorizer and existing IActuationPolicy enforce the profile.
- **confirm-read**: same exact read grant plus separate M5 confirmation, with the typed path/range displayed in a host request. User must enter /approve or /deny with that exact GUID. Ordinary user/model text never authorizes. M5 rechecks host authorization and IActuationPolicy at dispatch. Headless automatically **denies** required confirmation, never approves it.
- **fixture-coding**: available only with the credential-free fixture, not a native provider, no caller-supplied file/operation. Controlled disposable workspace must have Fixture.txt containing exactly `initial fixture\\n`. Explicit host grants permit read, one fixed literal edit to `reviewed fixture\\n` using the observed revision, creation of Fixture.note.txt with fixed `fixed verification note\\n` (no overwrite), and a single fixed M2-style process operation `verify` invoking the trusted precompiled CLI's text verifier. `DOTNET_HOST_PATH` must be the absolute trusted dotnet executable, as in M2. No inherited process environment, fixed argv, fixed working root, 5s timeout and bounded output. The verifier reads fixed files as data and emits a fixed verdict; never compiles/executes generated code. The shell schema still accepts only the named operation, no arbitrary shell text, executable, arguments or environment. No new live process authority.

For automation, explicit fixture-coding grants are pre-reviewed fixed fixture operations; there is no blanket approval switch. The fixture is deliberately not a general live coding write profile. Real host-defined repository-edit or build/test operation policies remain application composition work: do not expose unrestricted shell execution or derive permissions from project/model text. Existing M2 CodingTools and trusted embedding API remain available unchanged.

Headless does not read interactive input. One objective is submitted through the same M5 queue and owner loop, native stream and M4 session. Completed conversation exit status is not an independent proof that every tool result succeeded; inspect tool results and final model response. The deterministic coding fixture independently verifies exact file contents and actual verifier exit code. Live provider calls use existing clients with the existing timeouts and configured model; a credential-free fixture is not evidence of live compatibility.

## JSON Lines protocol v1 (M6.10)

Each stdout line is a complete UTF-8 JSON object, with `version: 1`, `type`, `sessionId` (null if unavailable), `correlationId` (null for overall status) and `data`. Types:

- session, input_queued, input_applied
- assistant (phase pending/provisional/committed/failed/cancelled, correlated stream ID, text/usage/reason as available)
- tool (call ID, name, stage, serialized proposal/result data)
- human_request (fresh request ID, kind, state, provider-call correlation, trusted host description)
- usage, progress (execution state, tokens, context estimate/status, compaction boundary)
- recovery_required, notice, terminal (outcome, exitCode, state and uncertain call IDs where available)

Illustrative events (identities shortened):

```json
{"version":1,"type":"assistant","sessionId":"session-id","correlationId":"stream-id","data":{"id":"stream-id","phase":"provisional","text":"Fixture ","inputTokens":null,"outputTokens":null,"reason":null}}
{"version":1,"type":"terminal","sessionId":"session-id","correlationId":null,"data":{"outcome":"completed","exitCode":0,"state":"Completed","uncertainCallIds":[]}}
```

Stdout contains no decorative rendering/ANSI sequence in this mode. Configuration/handled errors go to stderr in sanitized form and a terminal error event is attempted. A broken stdout pipe cannot guarantee delivery; process returns failure. No credentials, authorization headers or private policy objects serialized. **Conversation/tool output and session files may contain sensitive workspace or user content;** selected files may themselves contain secrets, so choose deliberately, and treat JSON consumers/storage as trusted. Provisional events may be displayed before a failed/cancelled outcome; only committed native items represent durable conversation.

| Exit code | Meaning |
|---|---|
| 0 | Completed objective or clean idle/normal interactive exit, successful command. |
| 2 | Invalid/missing configuration, incompatible session or input. |
| 3 | Execution, storage, serialization or other handled failure. |
| 4 | Resource limit reached. |
| 5 | Recovery required; no continuation or redispatch. |
| 6 | Headless required confirmation denied (conversation may otherwise complete). |
| 130 | Interruption/cancellation or exit while active. |

Interactive /exit reports the last terminal state (normal idle/completed exit 0; failure/limit/recovery/interruption use corresponding code). Ctrl+C routes to interaction Cancel on the owner tick; first active Ctrl+C requests cancellation and leaves interactive session visible, repeated/idle interruption requests graceful exit. Headless signals and POSIX SIGTERM request cancellation and exit; no forced kill of an in-progress operation. Readline callback removal restores terminal state on handled exits. A hard external kill cannot ensure frontend cleanup; M4 intent/outcome recovery applies. No claim of rollback, exactly-once effects or power-loss durability.

## Sessions and recovery (M6.06/M6.11)

M4 session APIs create/list/open and own original native transcript and durable call records. Compatible workspace/provider/model required. Current profile/capabilities are independently supplied on each invocation, not restored from history. Resume is explicit. If uncertain operations exist, CLI displays their IDs and does not construct/attach a conversation agent, issue a request, or assert an outcome. Trusted host must use ConversationSession.Reconcile or AbandonOperation with independently verified evidence, then explicitly reopen/continue. There is no generic approval-to-reconcile command. Storage follows M4 local atomic replacement/lease/revision and documented durability limitations.

## Credentials (M6.13)

Native clients use existing LlmHttpProviderOptions, conversation adapters and HttpClientLlmTransport. Environment only: OPENAI_API_KEY, ANTHROPIC_API_KEY, GEMINI_API_KEY (GOOGLE_API_KEY fallback). Supply appropriate provider/model at runtime; absent credential gives clear name-only configuration error. No credential setup/provisioning, live request, OAuth or project discovery performed in qualification. No provider credentials serializable in session metadata. No full configuration framework (M7).

## Embedding (M6.12)

Existing independent `samples/Dominatus.Llm.ConversationDemo -- --sessions` now submits through ConversationInteraction and observes committed/provisional Ariadne events while retaining M4 session continuation and recovery tests. Its project references Llm.OptFlow and Standard, **not Dominatus.Cli**. Creates a typed clock actuator, trusted tool binder/authorizer, explicit fixture client, normal world and session; reopens a completed session and asserts committed presentation and no repeated effect.

```csharp
var conversation = new ConversationAgent(client, session, hostTools);
var runtime = conversation.CreateAgent(host);
world.Add(runtime);
var interaction = new ConversationInteraction(conversation, runtime, new HumanInteraction());
interaction.Inputs.Submit("Read the simulated clock");
// Owner tick:
interaction.Pump();
world.Tick(dt);
foreach (var e in interaction.Poll()) Observe(e);
// Following completion, dispose host/session, open same compatible session
// through M4, furnish a current trusted catalog and construct a new host.
```

## Demonstrations and actual terminal execution

| Required scenario | Evidence |
|---|---|
| A interactive | Actual Linux pseudo-terminal with readline, input editing/history/multiline/resize and explicit approval, streamed read, follow-up, clean exit. |
| B headless | Fixture read and separate fixed coding fixture with independently checked files and real fixed verifier exit 0; persisted session. |
| C JSON | Independent subprocess parses every stdout line, IDs, phases, tool lifecycle, usage/status, final outcome, no control escapes and matching exit status. |
| D continuation | Separate process opens existing session and follows up without historical dispatch; also interactive /sessions, /new, /resume. |
| E cancellation | Actual Ctrl+C in PTY and SIGINT in headless during gated stream; pending approval cancellation; completed durable result retained and no partial assistant commit. |
| F recovery | Independent M4 sample abrupt child exit after intent creates an uncertain record. CLI reports IDs, exits 5, no dispatch or reconciliation. |
| G embedding | Independent C# conversation sample with Ariadne event observation and normal persistent continuation. |

Excerpt from actual Linux net10.0 terminal capture (/tmp/m6-terminal-actual.log; control sequences removed, IDs and temp path shortened, intermediate stages omitted):

```text
Dominatus 0.2.1-preview | /tmp/m6-demonstration-…/workspace | fixture/scripted-v1 | session fdb73d… | AwaitingObjective | profile confirm-read | file Fixture.txt
assistant (provisional): Fixture
[tool read e1d584… Proposed] {"path":"Fixture.txt","max_lines":8}
[assistant committed]
[host Approval be9e002f-… Pending] read: Read Fixture.txt, start=1, lines=8 — /approve … or /deny …
[host Approval be9e002f-… Completed] read: Read Fixture.txt, start=1, lines=8
[tool read e1d584… DispatchIntent]
[tool read e1d584… ResultAvailable] {"ok":true,"result":…}
assistant (provisional): Fixture
  delta: read completed.
[assistant committed]
[state Completed  tokens=16 compacted=0 fits=True estimated-input=1138 reserve=1024]
…
[state Completed  tokens=9 compacted=0 fits=True estimated-input=1292 reserve=1024]
[terminal exit; exit=0]
```

Fixed coding headless actual excerpt (/tmp/m6-headless-actual.log):

```text
[tool shell 46948c… ResultAvailable] {"ok":true,"result":{"status":"success","exitCode":0,"timedOut":false,"stdout":"Fixed text verification passed.\\n","stderr":""}}
assistant (provisional): Fixture
  delta: fixed coding verification completed.
[assistant committed]
[state Completed  tokens=37 compacted=0 fits=True estimated-input=4153 reserve=1024]
[terminal completed; exit=0]
```

## Requirement mapping

| IDs | Implementation and verification |
|---|---|
| M6.01/.02/.03 | CLI csproj, Application, Terminal/Program; actual pexpect PTY edit, history, resize, multiline and terminal restoration tests. |
| M6.04/.05 | Presentation + HumanInteraction/M5 confirmation + policy, fixture coding, denied headless/read-only, streamed/committed and tool event tests. |
| M6.06/.07/.08 | Options/Program session commands, identity/queue switched-session and independent subprocess continuation/recovery tests. |
| M6.09/.10/.11 | Shared Pump/Tick, versioned JSONL, terminal outcome mapping and signal tests, no automatic approval, durable result preservation. |
| M6.12 | Independent ConversationDemo --sessions with public interaction/session, typed tool and continuation assertions. |
| M6.13 | Existing native providers/env source, missing-key and fixture sentinel exclusion tests, no API account access. |

## Actual qualification

**PASS for the accepted bounded, host-authorized Linux fixture baseline.** SDK 10.0.404; CLI and frozen release solution built successfully, zero warnings/errors in the recorded incremental builds. All applicable regression suites passed. CLI tests exercise real executables independently, with Python unittest and pexpect, no credentials.

| Qualification set | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Frozen release solution (includes Ariadne) | 1,491 | 8 | 0 |
| Llm.OptFlow — net8.0 | 847 | 0 | 0 |
| Llm.OptFlow — net10.0 | 847 | 0 | 0 |
| Supplemental Context, ContextDogfood, Server, TinyTown, 2D/3D robotics, MonoGame RTS, SemanticKernel | 472 | 18 | 0 |
| CLI subprocess/PTY — net8.0 | 16 | 0 | 0 |
| CLI subprocess/PTY — net10.0 | 16 | 0 | 0 |
| **Total** | **3,689** | **26** | **0** |

Existing M5 baseline 3,657 passing executions plus 32 new CLI passing executions. All 31 existing Ariadne tests pass. No new test skips or weakened previous tests. All prior M1–M5 samples (including the now-Ariadne-aware independent embedding demonstration) exited 0 on both target frameworks. Fixed coding profile independently verified exact file contents and actual reviewed verifier exit 0. Actual interactive PTY tests include normal and cancelled termios restoration, cursor editing, command history, resize, multiline, pending host decision denial/approval/stale response and session switching. Initial PTY test assertions mistyped the intended cursor edit and matched a pre-existing completed-state banner; corrected stimulus and synchronization to verify the actual follow-up completion before exit. No product policy or prior test weakening.

Commands: serial MSBuild with node reuse disabled, `dotnet build src/Dominatus.Cli -c Release -m:1 /nr:false`; `dotnet build Dominatus.Release.slnx -c Release -m:1 /nr:false`; `dotnet test Dominatus.Release.slnx -c Release --no-build -m:1 /nr:false --blame-hang-timeout 2m --blame-hang-dump-type mini`; equivalent options for Llm.OptFlow and eight supplemental suites. Build the ConversationDemo before CLI death-boundary tests. `DOMINATUS_TEST_TFM=net8.0 DOTNET_HOST_PATH=/absolute/trusted/dotnet python tests/Dominatus.Cli.Tests/test_cli.py` (repeat net10.0; Python + pexpect required). Log files /tmp/m6-last-build.log, /tmp/m6-last-net8.0.log, /tmp/m6-last-net10.0.log, /tmp/m6-terminal-actual.log, /tmp/m6-headless-actual.log, /tmp/m6-release-build.log, /tmp/m6-release-test.log, /tmp/m6-llm-test.log, /tmp/m6-extra-*.log, /tmp/m6-embedding-*.log and /tmp/m6-m{1,2}-*.log.

Production code: **697 C# lines** in six new CLI source files; ~24 additional sample lines (fixture recovery entry and embedding observation), excluding tests/docs/project metadata. Within the 350–700 CLI estimate; no changes to existing library product sources relative to M5. Explicit optional development-solution project entry only. `git diff --check` passed.

## Platform qualification and limitations

- Source/build: net8.0 and net10.0 compiled on Linux SDK 10.0.404. Headless code uses cross-platform .NET APIs except POSIX signal registration guarded by platform. Windows build, headless execution, signal behavior and M4 filesystem behavior were not qualified.
- Actual Linux interactive: system libreadline.so.8, PTY including cursor navigation, history, resize, multiline, approval, Ctrl+C and termios restoration. Interactive explicitly rejects unsupported platforms or redirected stdin/stdout; use headless. GNU Readline is a system runtime dependency; distribution/license and Windows interactive line-editing options require later review before public packaging. No custom terminal rendering engine.
- Headless/JSON: Linux subprocess execution and actual SIGINT verified; output correlation is M5 per-event-type ordering. No remote RPC or full bidirectional JSON input. JSON output can be large/sensitive; tool human-readable excerpts bounded.
- No live-provider smoke performed. Live profiles deliberately limited to exact host-selected file read with optional confirmation. Fixed coding fixture demonstrates reviewed edit/write/verify using existing tools only. No arbitrary command dispatch, no automatic reconciliation or live credential provisioning. An interactive session has ephemeral history and queue; no persisted UI state. Hard kill cannot guarantee terminal reset or external-effect cancellation.
- M7: project configuration/resources and trusted typed tool composition remain independent of frontend. Do not grant tools from untrusted instructions. M8: integrate the existing demos across conventional game/robotics/human boundaries. M9: comparative corpus and executable qualification, cross-platform/live verification where feasible. M10: public quickstart, package/CLI distribution and dependency/license/platform qualification. No README rewrite or packaging publication during M6.

No commits, pushes, publication or M7 work.
