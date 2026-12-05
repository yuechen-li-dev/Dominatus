# Show HN M2 — Standard coding tools

M0/M1 accepted; baseline SHA `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`. Continue from the authorized working tree, keeping the previous documents and platform skips. M2 adds four small, host-authorized capabilities to the existing ordinary Dominatus agent. The process surface is deliberately a **fixed host-operation selector**, not arbitrary model-supplied shell text or arguments. No M3 work.

## Architecture and APIs

- Existing `Dominatus.Actuators.Standard` owns filesystem and process effects; existing `Dominatus.Llm.OptFlow` owns the typed tool bindings and transcript projection. One additive Standard project reference in the optional LLM package. No change to Core, OptFlow, the scheduler, M1 ConversationAgent lifecycle, supported TFMs or frozen 1.0 manifest/release solution.
- `SandboxedFileContracts.cs`: added `ReadTextFileRangeCommand`, `FileReadRangeResult`, `EditTextFileCommand`, `FileEditResult`, `FileOperationFailure`, and `SandboxedFileActuatorOptions.MaxReadResultChars` (default 64,000 UTF-16 code units). Existing `ReadTextFileCommand` and `WriteTextFileCommand` signatures remain. The new range and edit routes are registered by the same `RegisterStandardFileActuators` helper.
- `SandboxedTextEditing.cs` adds range read and exact replacement to the existing partial `SandboxedFileActuationHandler`, reusing `SandboxedFileResolver` and existing read/write caps. The original write route uses the same bounded atomic commit helper. No additional filesystem service or tool engine.
- `SandboxedFileResolver.cs` now rejects absolute paths, traversal components, colon/drive syntax, links and reparse points on existing ancestors; Unix backslash spelling is rejected to avoid ambiguity. The existing process resolver checks the working directory in the same way, with its own host-configured allowed roots.
- `ProcessActuationHandler` continues using `RunProcessCommand`, `AllowedProcess`, native argument lists, timeout/cancellation and output caps. Adds `ProcessFailure` typed failure information (overflow retains capped prefix; still terminates process) and `ProcessActuatorOptions.InheritEnvironment` which defaults true for existing hosts; the M2 fixture uses false.
- `CodingTools.Create(workspaceRoot, authorize, enabled, approvedOperations)` creates a fixed read-only-by-default catalog using `ConversationTool.Create<TCommand,TResult>`. `CodingToolKinds` flags select Read, Write, Edit and Shell independently. Trusted application code supplies the workspace root alias and immutable snapshot of approved process operation names/parameters. No model-controlled catalog mutation or direct provider/OS bridge.
- Additive `ConversationTool.Create` overload accepts a trusted typed-failure projector. Original overload and M1 generic result behavior unchanged. New coding tools return sanitized codes/details for known typed failures, never raw exception text. M1 call IDs, ordering, result events, interruption and continuation semantics retained.

## Model-facing schemas

Closed object schemas using the existing M1 primitive schema validator. Extra keys and wrong types reject. The model never supplies a root name, executable, working directory, environment, timeout, process arguments or permission.

| Tool | Fields | Result (on a completed actuation) |
|---|---|---|
| `read` | required `path:string`; optional `start_line:integer` (default 1), `max_lines:integer` (>0) | Relative path, literal text, start/end/total lines, truncation flag, SHA-256 revision of full input bytes |
| `write` | required `path:string`, `text:string`, `overwrite:boolean` | Relative path/root and bytes written; existing `FileWriteResult` |
| `edit` | required `path:string`, `original:string`, `replacement:string`; optional `expected_revision:string` | Relative path, bytes written, new full-file revision; exact single replacement |
| `shell` | required `operation:string` (one of the names in the host's fixed operation catalog) | status (success/process_failed/timeout), exit code, timedOut, stdout, stderr; no command input or interpolation |

The process operation name is only a selector of an immutable host-authored `RunProcessCommand`. Its fixed arguments/environment are defensively copied. Enable shell only when a reviewed set of trusted development operations is configured. Every selected operation still requires a separate host authorization decision on its complete typed command. A rejected or unregistered selector performs no work. No unrestricted command or shell interpreter is exposed by the tool schema.

## Single policy model, shared by LLM and conventional agents

The user clarified that safe execution and productive coding should use the same explicit, flexible policy model for all agents, with policy changes reviewed as normal trusted C# code. Accordingly:

1. Trusted application code defines root and executable allowlists, size/time limits and optional operation names. M1 validates model arguments and binds only to those types.
2. The required host authorization callback receives the actual typed command, so it can verify path, literal replacement/write, overwrite flag, fixed process name, working directory and arguments against prior human approval. This callback does not grant new capabilities based on the objective, source text or tool results; an absent approval should deny. No automatic blanket grant for mutation is required or provided by the catalog.
3. `ActuatorHost.AddPolicy(IActuationPolicy)` remains the final, shared dispatch gate for both LLM and conventional agents. An application can put a policy in normal reviewed C# source, change it through ordinary source review/build/deployment, and apply it to the same command types regardless of origin. The model cannot update policy or register capabilities at runtime.
4. Standard actuator-specific constraints are checked before effect: resolved path, links and caps; process executable/cwd/environment/timeout. A denied policy command never reaches its handler.

An explicit human decision can be recorded by host code prior to dispatch; callbacks should remain fast and nonblocking. Interactive approval queues and Ariadne interaction remain M5, not a second permissions engine.

Example host wiring (read-only by default, even if the host also has other capabilities registered):

```csharp
using var host = new ActuatorHost();
host.RegisterStandardFileActuators(new()
{
    Roots = [new("workspace", reviewedWorkspacePath)],
    MaxReadBytes = 1_000_000,
    MaxReadResultChars = 16_000,
    MaxWriteBytes = 1_000_000
});
var tools = CodingTools.Create("workspace",
    command => command is ReadTextFileRangeCommand,
    CodingToolKinds.Read);
var session = new ConversationAgent(client, provider, model, instructions, tools);
var world = new AiWorld(host);
world.Add(session.CreateAgent(host));
```

For a writable workspace, the trusted host can opt into Write/Edit only with an explicit approval callback checking the complete proposed command, including overwrite and stale revision. The existing core policy is also available to apply a read-only rule across conventional agents, so the model's read-only catalog is not mistaken for a policy on unrelated application commands. See the [fixture's C# grant policy](../../samples/Dominatus.Llm.CodingDemo/Program.cs) for exact allowlisted edits and one independent verification operation.

## Filesystem semantics and limits

- Read operates on bounded regular text files, decodes strict UTF-8 (with/without BOM) and BOM-marked UTF-16 LE/BE. Invalid encoding, UTF-32 BOM or NUL-containing content is rejected; not a binary/document parser. Line numbers are one-based; returned text retains CR, LF and CRLF terminators. Empty files have zero total/end lines. A line limit or character cap marks truncation, and the complete byte revision remains available even when only a slice is returned. Oversized input files report read_limit instead of trying to load unbounded bytes.
- Write preserves exact supplied text as UTF-8 without BOM, rejects NUL/invalid encoding, checks configured byte cap before allocation/write, creates parents inside the checked workspace. Explicit false overwrite uses non-overwriting same-directory rename; existing file remains untouched. Read-only file attributes are respected. It uses the existing WriteTextFileCommand/FileWriteResult rather than inventing a second write actuator.
- Edit rejects empty original text, invalid encoding, no literal ordinal occurrence, or multiple occurrences (including overlapping occurrences). No fuzzy matching or newline normalization. Replacement changes only the single exact fragment; supplying matching line terminators preserves the convention, while a different replacement is intentional literal content. BOM and UTF-8/UTF-16 encoding preserved. Check expected_revision if provided, enforce input/output caps and compare the original byte snapshot again immediately before same-directory atomic rename. Best effort preserve existing Unix mode.
- File and process paths remain workspace-root-relative and cannot contain traversal or drive/URI syntax. Existing path components, root and ancestors are checked for reparse points/symlinks. A pre-existing link is not traversed by the M2 file routes. Legacy recursive list/append routes are not exposed by the coding catalog; recursive listing is outside M2 scope.

**Residual risks**: validation and final rename are not handle-relative OS confinement or cross-process compare-and-swap. A hostile concurrent actor may replace a path or change bytes between checks and use; hard links, special files, mount points and platform-native path behavior are not a complete sandbox. Use dedicated trusted regular-file workspaces, do not expose credential-bearing paths, and do not share them with hostile concurrent processes. Atomic rename is filesystem/platform-dependent, not a guarantee of durable flush or complete metadata/ACL preservation. Large read/edit operations are bounded synchronous local file effects; cancellation is cooperative at the M1 tick boundaries, not preemption while a synchronous file operation is running. No exactly-once or rollback claim.

## Process, completion and failure semantics

- Process execution reuses the existing allowlisted executable and rooted working-directory constraints, with a fixed host-defined operation (no argument expansion). An existing process adapter directly uses native argument lists, not shell parsing. Time and stream caps remain enforced, overflow kills and drains the process, and timeout returns a structured timedOut result. Output overflow keeps only the capped prefix of the offending stream and identifies it as truncated; it does not invent a complete second stream.
- Host can set `InheritEnvironment=false` to avoid inheriting parent variables (used by tests/demo). Only explicitly configured overrides from the existing environment allowlist are allowed. Existing callers default to their previous behavior. The environment setting, working-directory root and executable allowlist **do not** isolate process OS permissions; a trusted program can still affect other resources accessible to its account. No privileged execution, arbitrary permission escalation or model-provided process invocation. Do not use model-editable code or build scripts as automatically trusted process operations. Actual execution of changed code requires independently reviewed authority and suitable isolation; the fixture instead verifies source text as data.
- Structured success outer `ok:true` means the actuator produced its observed result; nonzero exits and timeouts include explicit nested `status`, `exitCode`, `timedOut`, stdout/stderr. Typed file failures return `ok:false,error:{code:...}` (missing_resource, invalid_path, permission_denied, unsupported_content, already_exists, read_limit, write_limit, missing_match, ambiguous_match, conflict, file_io_failed, invalid_arguments). Process failures use typed `code` (process_failed, permission_denied, output_limit, cancelled, invalid_arguments), optional prefix/stream/truncated. M1 admission failures still have `ok:false,error:"denied"`, invalid_arguments, unknown_tool, or actuation_denied. Provider protocol itself may reject malformed turns before a result can be returned. No raw exception text projected to the model.
- The existing linked objective cancellation reaches the async process handler; cleanup is best effort `Kill(entireProcessTree:true)` with owned exit/read task observation. The fixture verifies the directly launched process is stopped. Escaping/detached descendants, already exited parents and OS process-tree differences are not guaranteed; no hard-real-time or rollback claims. On interruption the M1 call lifecycle marks an in-flight external effect uncertain rather than silently re-dispatching. A failure after an effect started is not proof that the external effect never happened.

## Deterministic demonstration

`samples/Dominatus.Llm.CodingDemo` uses a disposable source-text workspace and ordinary ConversationAgent. Set DOTNET_HOST_PATH to a trusted absolute .NET host path; run:

```sh
dotnet run --project samples/Dominatus.Llm.CodingDemo -c Release -f net8.0
dotnet run --project samples/Dominatus.Llm.CodingDemo -c Release -f net10.0
```

The model fixture reads Widget.cs (return 3), obtains a specific authorized edit to return 4 using the read revision, creates WidgetTests.cs, requests the fixed verifier operation with explicit host policy, gets exit 1/stderr "Fixture expected return 5.", corrects the exact fragment to return 5, and requests a second verification. It observes exit 0/stdout "Source-text verification passed." The executable independently checks exact resulting file contents, the two actual process exit codes and six grants; both target frameworks exited 0, seven model turns. Temp files removed on exit. The fixed verifier is the precompiled sample assembly outside the temporary workspace; it reads source/text as data rather than compiling or executing LLM-generated code. No API credentials or live-provider claims.

## M2 traceability

| ID | Implementation and evidence |
|---|---|
| M2.01 | Existing resolver/handler plus ReadTextFileRangeCommand; CodingFileTests verifies bounded ranges/encodings/newlines/missing/invalid content/paths/empty. |
| M2.02 | Existing WriteTextFileCommand and typed result; bounded explicit overwrite, atomic commit; file tests and CodingToolsTests check authorized/denied effects. |
| M2.03 | EditTextFileCommand, exact ordinal single match, SHA-256 optional revision and final snapshot check; tests cover overlapping ambiguity, missing/empty, multiline/BOM encoding, stale revision, unchanged outside content, limit and denial. |
| M2.04 | Existing ProcessActuationHandler with fixed host operations only. ProcessActuatorsTests and CodingToolsTests exercise stdout/stderr, nonzero, timeout, overflow prefix, cancellation, working-directory policy, environment opt-out and process reaping. |
| M2.05 | CodingTools.Create flags, fixed root/operation snapshot, required authorization, ordinary core policies. Integration tests prove read-only, disabled tools, denied effects, immutable snapshots, no model-controlled process/roots and conventional policy equivalence. |
| M2.06 | Structured typed success/failure projection, explicit process outcome, M1 correlation/cancellation/uncertainty preserved; deterministic integration verifies exact effect and result identity. |

## Actual qualification

**PASS for the agreed bounded workspace / fixed-operation Linux baseline.** SDK 10.0.404, .NET 8 and .NET 10. Incremental release build exit 0, 0 warnings, 0 errors. Both M1 clock sample and M2 coding sample reran on both TFMs, each exit 0. Pack ten existing manifest packages locally to /tmp/m2-packages; isolated package-only smoke exit 0, printed "Dominatus release package smoke: OK". No package publication.

| Qualification set | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Frozen release solution (includes Standard) | 1,491 | 8 | 0 |
| Llm.OptFlow (includes M1 and M2) | 1,496 | 0 | 0 |
| Context, ContextDogfood, Server, TinyTown, 2D/3D robotics, MonoGameRtsDemo, SemanticKernel | 472 | 18 | 0 |
| **Total** | **3,459** | **26** | **0** |

New M2 cases: 19 per TFM in Standard (222 passes per TFM vs M1 203; includes new file/range/edit/link/structured process cases), 7 per TFM in LLM (748 vs M1 741); **52 new passing test executions**. Existing M0/M1 test counts remain green, including 29 M1 cases per TFM and native conversation adapter tests. All 26 Linux skips are the previous M0 Stripe live and OpenCV cases; no new Linux skips. M2 link tests explicitly skip on Windows (not executed here), as detailed above. M2 demo verifies source and two actual process outcomes independently; no compiled-model-code or live-provider test performed.

Commands: `dotnet build Dominatus.Release.slnx -c Release --no-restore`; `dotnet test Dominatus.Release.slnx -c Release --no-build --blame-hang-timeout 2m --blame-hang-dump-type mini`; `dotnet test tests/Dominatus.Llm.OptFlow.Tests -c Release --blame-hang-timeout 2m --blame-hang-dump-type mini`; individually ran the eight M1 supplemental test projects in the table; sample runs above; local manifest pack and isolated package smoke following M0 commands. Logs: /tmp/m2-release-build.log, /tmp/m2-release-test.log, /tmp/m2-llm-test.log, /tmp/m2-extra-*.log, /tmp/m2-demo-final-*.log, /tmp/m2-m1-demo-*.log, /tmp/m2-pack.log, /tmp/m2-smoke.log.

Production LOC relative to the accepted M1 working tree: Standard tracked files +94/-26 plus 147 new C# lines = net +215; optional LLM library 91 new catalog lines and net +16 typed-failure projection lines = net +107. **Net +322 library C# lines**, plus 128 C# sample lines and 13 build/solution lines = net +463 including sample/build definitions. Tests and docs excluded. Existing M1 implementation and original tests retained.

## Platform limits / deferred work

Linux x64 .NET 8/10 qualification; Windows-specific link/junction behavior remains unverified (new link creation tests explicitly skip on Windows because local privilege/developer-mode setup is not assured). Original M0 OpenCV and Stripe skips retained. User-authorized policy changes remain normal trusted C# workflow; no model runtime policy editing. The fixed approved-operation interpretation of `shell` follows the accepted M2 boundary. Arbitrary command dispatch is not supplied, and automated execution of editable source is not claimed. No additional permissions framework or competing execution runtime, streaming, durable result storage, recovery, compacting, Ariadne, CLI or other excluded features.

Stop after M2. No commits, pushes or publication.
