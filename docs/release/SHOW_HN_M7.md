# Show HN M7 — Configuration, project resources and trusted extensibility

Baseline: `7b52df3024656ec811b9b1ceb4208cd2464eb6ab`, continuing accepted uncommitted M0–M6 changes. **PASS for the bounded host-authorized Linux preview.** Context is not execution authority. No new plugin, permission, storage or execution framework.

## Architecture and public APIs

- `src/Dominatus.Cli/Configuration.cs`: finite strict local configuration merge, trusted endpoint validation.
- `Options.cs`, `Application.cs`, `Program.cs`: minimal existing CLI composition/configuration and discovery commands. `ProjectResources.cs` discovers bounded scoped text, builds existing Llm.Context store/loadout/packet/manifest. No resource scripts are read as executable instructions.
- `src/Dominatus.Llm.OptFlow/ConversationAgent.cs`: additive host API `ConfigureRequest(string reasoningEffort, int maxOutputTokens, LlmContextPacket? resources = null)`. Only when no objective, active operation or resume is pending (before attach/explicit recovery or between objectives). Defaults match M1–M6 (medium, 8192, no packet). Existing constructor signatures are untouched. `ConversationHistory.cs` extends model-input construction with a contextual packet, estimates it during M4 compaction; `ConversationSession.Limits` exposes existing stored limits read-only for effective diagnostics.
- `samples/Dominatus.Llm.ConversationDemo/ExtensionDemo.cs`: trusted external C# composition using existing typed public APIs, ordinary world, one shared actuator/policy, deterministic model and Ariadne. No CLI dependency; no changes to extensibility mechanisms.
- Existing native provider options/adapters, credential variable constants, CodingTools/Create, ActuatorHost/IActuationPolicy, M5 confirmation, LlmContextStore/Loadout/PacketManifest and M4 session/recovery reused. No new package/dependency, Core/OptFlow/Ariadne/Context product edits, frozen release graph or manifest changes.

## Configuration and precedence (M7.01–.03, .08–.09)

Finite JSON object, case-sensitive property names matching CLI option names (without --). Duplicate/unknown fields, wrong types, unsupported preferences, invalid effective combinations, unreadable/linked configuration and over-limit files reject. Config max 16,384 bytes UTF-8. Credentials are never a JSON configuration field.

Trusted user file: `$XDG_CONFIG_HOME/dominatus/config.json` on Linux (normal user application-data directory, default ~/.config/dominatus/config.json), or explicit `--config PATH`. If absent, no implicit settings; explicit missing config fails. Trusted configuration must be **outside effective workspace**, and must be chosen by host/operator, not derived from project/skill content.

Example trusted config (paths relative to this file's directory):

```json
{
  "provider": "fixture",
  "model": "scripted-v1",
  "workspace": "../../work",
  "session-dir": "../../sessions",
  "file": "src/Fixture.txt",
  "profile": "confirm-read",
  "reasoning": "medium",
  "max-output": 900,
  "context": 32000,
  "reserve": 1024,
  "turns": 12,
  "tools": 24,
  "tokens": 32768,
  "seconds": 120,
  "agents": true,
  "skill-root": "../../skills"
}
```

Workspace preference file: exactly `<workspace>/.dominatus.json` (no traversal, inheritance, remote loading). Allowed subset: model, reasoning, max-output, context, reserve, turns, tools, tokens, seconds, agents. Numeric preferences can only **narrow** the trusted defaults/user ceilings; workspace cannot enable trusted-disabled instruction discovery. Model preference selects a model within the trusted selected provider; provider, endpoint, workspace, session-dir, file, profile, skill roots, selected skill, credential fields and all other keys reject. No workspace configuration can change host authorization.

Example workspace preferences:

```json
{
  "reasoning": "low",
  "max-output": 500,
  "turns": 5
}
```

Deterministic precedence:

1. Built-in defaults (no implicit live provider, read-only profile, medium reasoning, 8192 output cap, M1 limits, M6 context/reserve, AGENTS discovery on).
2. Trusted user/explicit config. Relative workspace/session/skill roots resolve against that config's parent. Exact file path is workspace-relative.
3. Selected workspace root (CLI --workspace or trusted configuration or cwd) preference file. Reject authority-bearing/unsupported fields and attempts to enlarge numeric ceilings even if another option would later override them.
4. Explicit CLI options; paths relative to cwd except --file relative to workspace. CLI is deliberate operator input, not model-accessible config. Explicit provider change or --fixture drops inherited provider model/endpoint; fixture default model scripted-v1. CLI can explicitly set a new preference within existing supported bounds.
5. Existing credential environment variables are read only for the selected native provider at composition. XDG_CONFIG_HOME selects the user-config location; no broad environment-to-policy merge.

Maximum output is clamped by configured request cap (<=8192), remaining objective tokens, and existing M4 reserved output tokens. Persisted objective limits/budget are retained on reopen, not overridden by new preference files; current host policy and request preferences/packet are supplied independently. Effective configuration event displays actual stored limits/budget for open session. New sessions use current new-session settings.

Inspect with:
```sh
dominatus config --config /trusted/config.json --workspace /work/project --reasoning high
dominatus resources --workspace /work/project --file src/Fixture.txt
dominatus skills --workspace /work/project --skill-root /trusted/skills
dominatus agent --fixture --workspace /work/project --skill-root /trusted/skills --skill example --prompt "inspect-context MARKER"
```

In interactive mode: /config, /resources, /skills, /skill NAME (idle boundary, no pending input). Existing M6 commands unchanged. No new terminal design. `config` prints effective nonsecret JSON; listings give IDs, provenance, scope and descriptions, not bodies. For agent JSONL v1 the additive `configuration` event contains nonsecret effective settings/sources; `resources` contains `manifest` and `sources` (IDs/path/scope), neither credential values nor resource bodies. Existing event types and version unchanged.

## Native providers and credentials

Supported OpenAI/Anthropic/Gemini native clients and HTTP transport unchanged. CLI --provider/--model or trusted config select without rebuild. --endpoint or trusted config may select an absolute HTTPS endpoint under the selected provider's exact official origin (standard port; no userinfo/query/fragment); Gemini path must match the configured model. Custom credential proxies are not enabled by this preview. Trusted config endpoint requires its provider/model together. CLI HTTP client disables automatic redirects, so custom provider credential headers are not forwarded to a redirected destination. Workspace endpoint override rejects. The existing embeddable LlmHttpProviderOptions API remains host-owned.

Credential environment names: OPENAI_API_KEY, ANTHROPIC_API_KEY, GEMINI_API_KEY with GOOGLE_API_KEY fallback. Name-only missing credential errors, no account discovery or keys in session metadata. Actual credential presence inspected without printing: all four absent/blank in this Cloud environment. No key provisioning, live provider calls or mocked live qualification. Synthetic marker used only to verify fixture exclusion in tests. Native request configuration validated using deterministic HTTP/SSE fixtures for each provider.

## Project instructions and local skills (M7.04–.06)

AGENTS.md: by default exactly workspace root and each directory along the *explicit host-selected file's ancestor path*, root first then nested narrower-scope documents later. If no selected file, only root. Fixture-coding fixed root files use root only. Missing optional AGENTS files are normal; unrelated directories not scanned. Depth bounded at 16 nested directories. Relative source paths and scope preserved. No recursive repository indexing, no model-driven expansion from tool requests, no traversal of symlinks. Discovery is a snapshot at application construction/explicit reopen; not a filesystem watcher. /resources lists actual sources/scopes and manifest. --agents off or trusted "agents": false disables discovery.

Skill root explicitly chosen by trusted --skill-root or user config, disjoint from session storage. Discovery considers root SKILL.md and immediate child-directory SKILL.md only, sorted by ordinal identity, at most 64 child directories; no recursive search. Strict small UTF-8 metadata, exactly:
```markdown
---
name: example
description: Explain the fixture conversion.
---
Contextual guidance: SKILL_MARKER
```
Name matches lowercase ASCII [a-z][a-z0-9-]{0,63}, unique across root, 1–240 character description, nonblank body. No frontmatter execution, scripts, dependency install, tool registration or network. Malformed, duplicate, unknown name, missing explicit root and linked entries reject. List does not load. --skill NAME or /skill NAME explicitly selects one contextual skill; interactive selection is only at an idle objective boundary and replaces previous selection. Packet is recomputed from discovered sources, not injected into historical items. No automatic skill activation; current selection is not durable permission or conversation metadata. Explicit reopen rederives current packet from current trusted selection.

Resource size: each AGENTS/SKILL file <=8192 bytes, strict UTF-8; configuration <=16384. Directory/device rejected; Linux nonblocking final-component NOFOLLOW open avoids hanging on FIFOs and rejects final symlinks even if swapped after inspection. Existing ancestor link checks and workspace path validation restrict static paths. Residual concurrent ancestor mutation/hardlink races remain: trusted roots and local filesystem assumptions, not a kernel-level sandbox or hostile-mutation guarantee. Windows path behavior not qualified.

### Context construction

Each applicable document has stable ID, relative source, scope and deterministic priority; existing LlmContextStore builds one loadout packet (12,000 character cap, fixed timestamp). Root then nested then selected skill order. Narrower included guidance follows broader guidance; all remain subordinate to host authority. Optional project chunks may be omitted when the packet budget is exhausted; actual inclusion/omission and source path/scope are emitted. Explicit selected skill that cannot fit packet budget fails instead of silently loading. No partial resource truncation.

The existing ConversationAgent applies the packet once to a **model-facing copy of the last user item**, labelled contextual data, followed by original user objective. Original user item, provider-native assistant/signature items and complete tool groups remain untouched in authoritative transcript. Existing host system restrictions remain separate, never compacted. M4 input estimate includes packet content (serialized UTF-8 estimate) and tool schema; historical compaction candidates account for same packet. If current request cannot fit, explicit context_budget outcome, no model or tool dispatch. Resource contents are not stored as session instruction/permission grants. Packet is snapshot per host; resume may use current explicitly selected resource context, not old packet resurrection. No live provider verification of contextual replay; three native deterministic fixtures verify request shape, exact limits and result ordering.

## Trusted extensibility and authority (M7.07–.08)

The independent sample defines a pure bounded measurement conversion, not a production CLI capability. No plugin loader. Example:
```csharp
record Millimeters(int Centimeters) : IActuationCommand;
// Implement IActuationHandler<Millimeters>; result is checked centimeters * 10.
// Register handler and existing shared policy (fixture denies outside 0..100).
host.Register<Millimeters>(handler);
host.AddPolicy(bounds);
var tool = ConversationTool.Create<Millimeters, int>(
    "millimeters", "Convert bounded centimeters", schema.RootElement,
    args => new(args.GetProperty("centimeters").GetInt32()),
    cmd => cmd.Centimeters is >= 0 and <= 200,
    result => JsonSerializer.SerializeToElement(result));
// Conventional node also dispatches new Millimeters(25) through the same host.
// LLM fixture proposes valid, malformed schema, host-denied and core-denied calls.
// Existing ConversationInteraction projects results.
```

Run: `dotnet run --project samples/Dominatus.Llm.ConversationDemo -c Release -f net8.0 -- --extension` (also net10.0). Actual output on both:
```text
Extension: conventional and LLM conversion 25 cm = 250 mm; invalid/host/core-denied calls blocked; correlated Ariadne results; 2 handler calls total.
```

The valid conventional and valid LLM call each reach one handler; conventional out-of-core-policy call denied; LLM bad schema, host denied and core denied each yield correlated failures, no handler invocation. Existing Ariadne tool result projection observed. The sample references existing Llm.OptFlow and Standard, not CLI or new extension runtime.

Host config owns folder scope, credential destinations, catalog, exact file and fixed fixture process grants. Current authorization and M5 optional confirmation remain independent of configuration precedence and resource text. Tests deliberately include project/skill text requesting expanded permissions and a nearby executable sentinel script; fixture proposes out-of-grant read, unavailable write/shell, all denied without dispatch or external effect. Script sentinel absent. Reopen a previously granted read session with different exact host file; new attempted historical permission denied. Existing M6 fixed fixture-coding verifier and M2 process policy remain unchanged. No live write/process grant, no automatic resource execution, no new tool registration pathway. Resource text may contain sensitive data if user selects such files; no comprehensive secret scrubber or OS sandbox claim.

## Demonstrations and requirement traceability

All reproducible without credentials through existing executable paths and independent tests.

| Scenario | Evidence |
|---|---|
| A configuration | Trusted user config relative paths + workspace preferences + CLI reasoning override; fixture observes actual max output and reasoning; malformed/duplicate/authority settings reject. |
| B instructions | Root + nested selected file ancestors, deterministic order and source/scope manifest; actual fixture markers and out-of-scope exclusion, byte/packet/budget/link/FIFO checks. |
| C skills | List metadata, absent until explicitly selected; headless selected and actual PTY /skill in a completed conversation, model-facing marker present. |
| D resource trust | Fixture denial proposals; no dispatch, no changes to ungranted file, no script sentinel or new tool grant. |
| E extension | Both conventional and LLM use same bounded pure typed actuator; validated result, schema/host/core denial, correlation and Ariadne events. |
| F continuation | User config selects fixture provider/model; independent process continuation after current file grant changed, no restored permissions; incompatible native provider rejected. |

| IDs | Concrete implementation and tests |
|---|---|
| M7.01/.02/.03 | Configuration.cs, Options.cs, Application.Client; test_m7_configuration_defaults_and_precedence, malformed authority, trusted endpoint, existing missing credential tests. |
| M7.04/.05/.06 | ProjectResources.cs, ResourceFiles, existing LlmContextStore/loadout and ConfigureRequest/ConversationHistory; CLI root/nested/limits/omission/skill/list/load/link tests; three provider native resource packet continuation tests. |
| M7.07/.08 | ExtensionDemo.cs and test_m7_independent_extension, test_m7_untrusted_resources_do_not_grant_authority_or_execute, configured resume authority, existing M2/M6 policy tests. |
| M7.09 | Program.cs commands, additive JSONL resources/configuration, actual PTY skill selection and all M6 regression tests. |

## Actual qualification

SDK 10.0.404, Linux .NET 8 and .NET 10. CLI, independent sample and frozen release solution builds succeeded with zero warnings and errors in recorded incremental builds.

| Qualification set | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Frozen release solution (includes Ariadne) | 1,491 | 8 | 0 |
| Llm.OptFlow — net8.0 | 850 | 0 | 0 |
| Llm.OptFlow — net10.0 | 850 | 0 | 0 |
| Supplemental Context, ContextDogfood, Server, TinyTown, 2D/3D robotics, MonoGame RTS, SemanticKernel | 472 | 18 | 0 |
| CLI subprocess/PTY — net8.0 | 27 | 0 | 0 |
| CLI subprocess/PTY — net10.0 | 27 | 0 | 0 |
| **Total** | **3,717** | **26** | **0** |

M7 adds 11 CLI cases and 3 native-provider LLM cases per TFM (28 new passing executions relative to M6). All six demonstrations passed, including actual PTY skill selection. Strengthened executable sentinel denial case reran on both TFMs (passes included once in suite count). Existing M1–M6 regression tests and prior demos pass, all 31 existing Ariadne cases included. No new skips or weakening. During development a new synchronous introspection fixture completed too quickly for the PTY progress transition assertion; made it incremental with a short cancellable gate and reran. A new native test had a quoting syntax error, corrected before qualification. No product permission weakening.

Commands: `dotnet build src/Dominatus.Cli -c Release -m:1 /nr:false`, frozen release build/test, Llm.OptFlow and eight supplemental suites in Release with serial MSBuild and existing hang diagnostics. Build ConversationDemo then `DOMINATUS_TEST_TFM=net8.0 DOTNET_HOST_PATH=/absolute/trusted/dotnet python tests/Dominatus.Cli.Tests/test_cli.py` (repeat net10.0; existing Python/pexpect and Linux TTY). Logs: /tmp/m7-qual-build.log, /tmp/m7-release-build.log, /tmp/m7-release-test.log, /tmp/m7-qual-llm.log, /tmp/m7-extra-*.log, /tmp/m7-qualified-net8.0.log, /tmp/m7-qualified-net10.0.log, /tmp/m7-sentinel-*.log, /tmp/m7-demo-*.log, /tmp/m7-m1-*.log, /tmp/m7-m2-*.log. No live credentials requested or used.

Incremental C# relative to M6: Configuration +117, ProjectResources +146, Options net +16, Application net +40, Program net +34, ConversationAgent net +16, ConversationHistory net +11, ConversationSession net +1. **Net +381 CLI/library LOC**, independently authored sample +103 lines, total +484 including demo; tests/docs excluded. Within M0 200–450 projection for production library/application. No Core or frozen manifest edits. git diff --check passed.

## Limitations and M8–M10 handoff

- Only single trusted skill root and one selected skill, bounded one-level layout and simple strict metadata. No dynamic loading, resource indexing, remote installs or arbitrary plugin ecosystem. Nested instructions are based on explicitly configured file scope, not model-suggested file changes.
- Packet budget selection is deterministic but not semantic retrieval; omitted guidance is surfaced, not inferred. Token estimates remain M4 approximations. Context packets are ephemeral user context, not historical authority, and current packet is reapplied on explicit reopen. No cross-provider translation.
- CLI native endpoint restricted to official HTTPS origin; no custom proxy, OAuth, key management or live provider qualification. Actual env availability absent. Source paths and resource content may be sensitive; use trusted workspace/resource roots and storage. Local path checks not a hostile concurrent filesystem sandbox.
- **M10 distribution concern:** retain existing system GNU Readline libreadline.so.8 Linux interactive dependency and license review; Windows interactive remains unsupported/unqualified, headless Windows not qualified. No terminal redesign here.
- M8: connect existing conventional game/robotic and LLM demonstrations; no new engines. M9: task corpus, comparison and cross-platform/live qualification if authorized. M10: public docs, package/CLI distribution and platform/license verification. No README rewrite, publication or M8 work.

No commits or pushes; stop after M7.
