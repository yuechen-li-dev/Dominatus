#!/usr/bin/env python3
"""Run the frozen M9 corpus after Release builds; output JSON records and retain logs.
No credentials or live provider calls. T2/T5/T6 use existing xUnit assertions."""
import base64
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[2]
OUT = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(tempfile.mkdtemp(prefix="dominatus-m9-"))
OUT.mkdir(parents=True, exist_ok=True)
DOTNET = os.environ.get("DOTNET_HOST_PATH", "dotnet")
TFMS = ("net8.0", "net10.0")
env = dict(os.environ)
for key in ("OPENAI_API_KEY", "ANTHROPIC_API_KEY", "GEMINI_API_KEY", "GOOGLE_API_KEY"):
    env.pop(key, None)

def run(label, args, local_env=env, timeout=45):
    start = time.monotonic()
    p = subprocess.run(args, cwd=ROOT, env=local_env, capture_output=True, text=True, timeout=timeout)
    elapsed = round(time.monotonic() - start, 3)
    (OUT / (label + ".log")).write_text(p.stdout + "\n--- stderr ---\n" + p.stderr)
    if p.returncode:
        raise RuntimeError(f"{label}: exit {p.returncode}, see {OUT}")
    return p.stdout, elapsed

def cli_task(tfm, task):
    coding = task == "T3"
    with tempfile.TemporaryDirectory(prefix="dominatus-m9-task-") as d:
        root = Path(d)
        work, store = root / "workspace", root / "sessions"
        work.mkdir()
        file = work / "Fixture.txt"
        initial = b"initial fixture\n" if coding else b"bounded fixture content\n"
        file.write_bytes(initial)
        cli = ROOT / "src/Dominatus.Cli/bin/Release" / tfm / "dominatus.dll"
        args = [DOTNET, str(cli), "agent", "--fixture", "--workspace", str(work),
                "--session-dir", str(store), "--json", "--profile", "fixture-coding" if coding else "read-only"]
        local_env = dict(env, XDG_CONFIG_HOME=str(root / "config"))
        raw, elapsed = run(f"{tfm}-{task}", args + ["--prompt", "verify fixed text" if coding else "read"], local_env)
        events = [json.loads(line) for line in raw.splitlines()]
        sid = next(e["sessionId"] for e in events if e["type"] == "session")
        assert all(e["version"] == 1 and e["sessionId"] == sid for e in events)
        assert events[-1]["type"] == "terminal" and events[-1]["data"]["outcome"] == "completed"
        def stage(name):
            return [e for e in events if e["type"] == "tool" and e["data"]["stage"] == name]
        results = stage("ResultAvailable")
        assert [e["data"]["name"] for e in results] == (["read", "edit", "write", "shell"] if coding else ["read"])
        assert {e["correlationId"] for e in results} == {e["correlationId"] for e in stage("DispatchIntent")}
        assert all(json.loads(e["data"]["data"])["ok"] for e in results)
        assert not stage("Denied")
        assert json.loads(results[0]["data"]["data"])["result"]["text"] == initial.decode()
        provisional = {e["correlationId"] for e in events if e["type"] == "assistant" and e["data"]["phase"] == "provisional"}
        committed = {e["correlationId"] for e in events if e["type"] == "assistant" and e["data"]["phase"] == "committed"}
        assert provisional and provisional == committed
        snapshot = json.loads(base64.b64decode(json.loads((store / (sid + ".session")).read_text())["Payload"]))
        assert snapshot["Info"]["State"] == 3
        usage = [e["data"] for e in events if e["type"] == "usage"]
        summary = dict(turns=len(usage), proposals=len(stage("Proposed")), dispatches=len(stage("DispatchAccepted")),
                       denied=0, failed=0, tokens=sum(e["inputTokens"] + e["outputTokens"] for e in usage),
                       seconds=elapsed)
        if coding:
            assert file.read_bytes() == b"reviewed fixture\n"
            assert (work / "Fixture.note.txt").read_bytes() == b"fixed verification note\n"
            assert sorted(p.name for p in work.iterdir()) == ["Fixture.note.txt", "Fixture.txt"]
            assert json.loads(results[-1]["data"]["data"])["result"]["exitCode"] == 0
            resumed, duration = run(f"{tfm}-{task}-resume", args + ["--resume", sid, "--prompt", "follow up"], local_env)
            follow = [json.loads(line) for line in resumed.splitlines()]
            assert follow[-1]["data"]["outcome"] == "completed"
            assert not any(e["type"] == "tool" and e["data"]["stage"] == "DispatchIntent" for e in follow)
            assert file.read_bytes() == b"reviewed fixture\n"
            assert (work / "Fixture.note.txt").read_bytes() == b"fixed verification note\n"
            summary.update(resume_seconds=duration, resume_dispatches=0)
        else:
            assert file.read_bytes() == initial and list(work.iterdir()) == [file]
        return summary

def xunit(tfm, name, label):
    return run(f"{tfm}-{label}", [DOTNET, "test", "tests/Dominatus.Llm.OptFlow.Tests", "-c", "Release",
        "-f", tfm, "--no-build", "--filter", "FullyQualifiedName~" + name], timeout=90)

for tfm in TFMS:
    for task in ("T1", "T2", "T3", "T4", "T5", "T6"):
        if task in ("T1", "T3"):
            result = cli_task(tfm, task)
        elif task == "T4":
            output, seconds = run(f"{tfm}-{task}", [DOTNET, str(ROOT / "samples/Dominatus.Llm.CodingDemo/bin/Release" / tfm / "Dominatus.Llm.CodingDemo.dll")])
            assert '"exitCode":1' in output and '"exitCode":0' in output
            assert "6 explicit fixture grants; 7 model turns" in output
            assert "zero repeated operations" in output
            result = dict(turns=7, proposals=6, dispatches=6, denied=0, failed=1, tokens=105,
                          resume_turns=1, resume_tokens=15, resume_dispatches=0, seconds=seconds,
                          metrics="fixture assertions and fixed usage")
        else:
            method, turns, dispatches, failed, tokens = {
                "T2": ("M9_single_file_exact_edit", 2, 2, 0, 4),
                "T5": ("M9_missing_file_then_recover", 3, 2, 1, 6),
                "T6": ("Context_budget_compacts_prior_objectives_without_changing_history", 2, 0, 0, 10),
            }[task]
            output, seconds = xunit(tfm, method, task)
            assert "Passed:" in output
            result = dict(turns=turns, proposals=dispatches, dispatches=dispatches, failed=failed, denied=0,
                          tokens=tokens, seconds=seconds, metrics="fixture assertions/source, not measured inference")
        print(json.dumps(dict(tfm=tfm, task=task, passed=True, **result)), flush=True)
