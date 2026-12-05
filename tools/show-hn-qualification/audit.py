#!/usr/bin/env python3
"""Baseline diff LOC and reproducible input manifest (not build artifacts)."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys

root = Path(__file__).resolve().parents[2]
baseline = "7b52df3024656ec811b9b1ceb4208cd2464eb6ab"
def git(*args):
    return subprocess.check_output(["git", "-C", str(root), *args])
def names(*args):
    return [s.decode() for s in git(*args, "-z").split(b"\0") if s]
def category(p):
    if p.endswith((".csproj", ".slnx", ".props", ".targets", ".yml", ".yaml")):
        return "build/package configuration"
    if p.startswith("docs/") or p.endswith(".md"):
        return "documentation"
    if p.startswith(("tests/", "tools/show-hn-qualification/")):
        return "qualification/test code"
    if p.startswith("src/Dominatus.Cli/"):
        return "CLI production code"
    if p.startswith("src/"):
        return "reusable production libraries"
    if p.startswith("samples/"):
        return "sample code"
    return "other"

untracked = sorted(names("ls-files", "--others", "--exclude-standard"))
stats = {}
def count(p, added, removed, new):
    row = stats.setdefault(category(p), dict(new_files=0, new_lines=0, modified_files=0, added_to_existing=0, deleted_from_existing=0))
    if new:
        row["new_files"] += 1
        row["new_lines"] += added
    else:
        row["modified_files"] += 1
        row["added_to_existing"] += added
        row["deleted_from_existing"] += removed

for entry in git("diff", "--numstat", baseline).decode().splitlines():
    a, d, p = entry.split("\t", 2)
    if a != "-":
        count(p, int(a), int(d), False)
for p in untracked:
    if p.endswith("SHOW_HN_M9_INPUTS.sha256"):
        continue  # generated manifest itself is not LOC
    data = (root / p).read_bytes()
    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError:
        continue
    count(p, len(text.splitlines()), 0, True)
print(json.dumps(stats, indent=2, sort_keys=True))

if "--manifest" in sys.argv:
    excludes = {"docs/release/SHOW_HN_M9.md", "docs/release/SHOW_HN_QUALIFICATION.md",
        "docs/release/SHOW_HN_PI_COMPARISON.md", "docs/release/SHOW_HN_TRACEABILITY.md",
        "docs/release/SHOW_HN_M9_INPUTS.sha256"}
    files = sorted(set(names("ls-files", "--cached", "--others", "--exclude-standard")) - excludes)
    out = []
    for p in files:
        f = root / p
        if f.is_file():
            out.append(f"{hashlib.sha256(f.read_bytes()).hexdigest()}  {p}\n")
    dest = root / "docs/release/SHOW_HN_M9_INPUTS.sha256"
    dest.write_text("".join(out), encoding="utf-8")
    print(f"{len(out)} manifest entries; SHA256 {hashlib.sha256(dest.read_bytes()).hexdigest()}")
