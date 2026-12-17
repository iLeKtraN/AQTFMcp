#!/usr/bin/env python3
"""Synchronise the AQTF vault into the Studies repository.

The vault (AQTF_ROOT, normally D:\\Projects\\Programming\\AQTFMcp\\Docs) is the working copy: the aqtf tools read it
and `promote` writes new framework versions there, under versioned file names. The Studies folder
(AQTF_STUDIES, normally D:\\Projects\\Studies\\A Quantum-Theological Framework) is a git repository that keeps
each document under a stable name and records versions as commits and tags.

Sync runs one way, vault -> Studies, and only touches the files listed in SERIES and FILES below.

    python tools/sync_studies.py              # dry run: print the plan, change nothing
    python tools/sync_studies.py --apply      # copy, commit and tag
    python tools/sync_studies.py --apply --push

Rules
- A versioned series (framework, condensed edition, guidelines, ...) is synced by version. Every vault version
  newer than the series' newest tag becomes its own commit, dated by the vault file's modification time, with
  the message "<Label> v<version>" and the tag "<prefix><version>". A series with no tag yet takes only its
  newest vault version.
- A companion file (a changelog) is copied with the newest new version of its series.
- An unversioned file (the status document, ...) is copied whenever its bytes differ, in one closing commit.
- A vault version that is not newer than the series' tag, but whose bytes differ from the Studies copy, is
  reported as drift and never overwritten: a released version is not edited in place.
- Vault .md files that match no rule are listed, so nothing is skipped silently.

The run refuses to start if the Studies working tree has uncommitted changes, is not on main, or a stage is
open in the vault.
"""
from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path


@dataclass(frozen=True)
class Series:
    name: str
    pattern: str            # regex on the vault file name; groups are the version parts
    dest: str               # path in Studies, relative, "/" separated
    tag_prefix: str
    label: str
    minor_width: int = 0    # zero-pad the second version part to this width ("2.07")
    companions: dict[str, str] = field(default_factory=dict)   # vault file name -> Studies path


SERIES = [
    Series("framework", r"^A Quantum-Theological Framework v(\d+)\.(\d+)\.md$",
           "framework/A Quantum-Theological Framework.md", "framework-v", "Framework", 2,
           {"A_Quantum-Theological_Framework_CHANGELOG.md": "framework/A_Quantum-Theological_Framework_CHANGELOG.md"}),
    Series("condensed", r"^A Quantum-Theological Framework - Condensed v(\d+)\.(\d+)\.md$",
           "derivatives/condensed/A Quantum-Theological Framework - Condensed.md", "condensed-v", "Condensed edition", 0,
           {"AQTF_Condensed_CHANGELOG.md": "derivatives/condensed/AQTF_Condensed_CHANGELOG.md"}),
    Series("guidelines", r"^AQTF - Guidelines v(\d+)\.md$",
           "governance/AQTF - Guidelines.md", "guidelines-v", "Guidelines"),
    Series("condensed-guidelines", r"^AQTF - Condensed Companion Guidelines v(\d+)\.(\d+)\.md$",
           "governance/AQTF - Condensed Companion Guidelines.md", "condensed-guidelines-v",
           "Condensed Companion Guidelines"),
    Series("specification", r"^AQTF_-_validate_Specification_Draft(\d+)\.md$",
           "tooling/AQTF - validate Specification.md", "spec-draft", "validate specification Draft"),
]

FILES = {   # unversioned: vault file name -> Studies path
    "AQTF - STATUS.md": "AQTF - STATUS.md",
    "AQTF_-_Index_Audit_v2.07.md": "research/AQTF - Index Audit v2.07.md",
}

DEFAULT_STUDIES = r"D:\Projects\Studies\A Quantum-Theological Framework"


def vtuple(s: str) -> tuple[int, ...]:
    return tuple(int(p) for p in s.split("."))


def vstr(parts: tuple[int, ...], minor_width: int) -> str:
    if len(parts) == 2 and minor_width:
        return f"{parts[0]}.{parts[1]:0{minor_width}d}"
    return ".".join(str(p) for p in parts)


class Git:
    def __init__(self, repo: Path):
        self.repo = repo

    def __call__(self, *args: str, env: dict | None = None) -> str:
        r = subprocess.run(["git", *args], cwd=self.repo, capture_output=True, text=True,
                           env={**os.environ, **(env or {})})
        if r.returncode:
            sys.exit(f"git {' '.join(args)} failed:\n{r.stderr.strip()}")
        return r.stdout.strip()


@dataclass
class Step:
    when: float                      # epoch seconds, for ordering and the commit date
    message: str
    tag: str | None
    copies: list[tuple[Path, Path]]  # (vault file, Studies file)


def same_bytes(a: Path, b: Path) -> bool:
    return b.exists() and a.stat().st_size == b.stat().st_size and a.read_bytes() == b.read_bytes()


def plan(vault: Path, studies: Path, git: Git) -> tuple[list[Step], list[str]]:
    tags = set(git("tag", "--list").splitlines())
    steps: list[Step] = []
    notes: list[str] = []
    matched: set[str] = set()

    for s in SERIES:
        rx = re.compile(s.pattern, re.IGNORECASE)
        found = []
        for f in vault.glob("*.md"):
            m = rx.match(f.name)
            if m:
                matched.add(f.name)
                parts = tuple(int(g) for g in m.groups())
                found.append((parts, f))
        matched.update(c for c in s.companions)
        if not found:
            continue
        found.sort()
        tagged = [vtuple(t[len(s.tag_prefix):]) for t in tags
                  if t.startswith(s.tag_prefix) and re.fullmatch(r"[\d.]+", t[len(s.tag_prefix):])]
        newest_tag = max(tagged) if tagged else None
        new = [x for x in found if newest_tag is None or x[0] > newest_tag]
        if newest_tag is None:
            new = new[-1:]
            notes.append(f"{s.name}: no tag yet, taking only the newest vault version")
        dest = studies / s.dest
        for parts, f in found:
            if newest_tag is not None and parts == newest_tag and not same_bytes(f, dest):
                notes.append(f"DRIFT {s.name}: vault {f.name} differs from the tagged Studies copy "
                             f"({s.tag_prefix}{vstr(parts, s.minor_width)}); not overwritten")
        for i, (parts, f) in enumerate(new):
            ver = vstr(parts, s.minor_width)
            copies = [(f, dest)]
            if i == len(new) - 1:
                copies += [(vault / src, studies / d) for src, d in s.companions.items() if (vault / src).exists()]
            steps.append(Step(f.stat().st_mtime, f"{s.label} v{ver}" if not s.label.endswith("Draft")
                              else f"{s.label} {ver}", f"{s.tag_prefix}{ver}", copies))

    # companions and unversioned files that changed without a new version
    pending = {d for st in steps for _, d in st.copies}
    loose = [(vault / src, studies / d) for s in SERIES for src, d in s.companions.items()]
    loose += [(vault / src, studies / d) for src, d in FILES.items()]
    matched.update(FILES)
    changed = [(a, b) for a, b in loose if a.exists() and b not in pending and not same_bytes(a, b)]
    if changed:
        steps.append(Step(max(a.stat().st_mtime for a, _ in changed), "Sync from vault: " +
                          ", ".join(b.name for _, b in changed), None, changed))

    for f in sorted(vault.glob("*.md")):
        if f.name not in matched:
            notes.append(f"not mapped (left in the vault only): {f.name}")
    steps.sort(key=lambda st: (st.tag is None, st.when))
    return steps, notes


def main() -> int:
    here = Path(__file__).resolve().parent
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--vault", default=os.environ.get("AQTF_ROOT") or str(here.parent / "Docs"))
    ap.add_argument("--studies", default=os.environ.get("AQTF_STUDIES") or DEFAULT_STUDIES)
    ap.add_argument("--apply", action="store_true", help="copy, commit and tag (default: dry run)")
    ap.add_argument("--push", action="store_true", help="with --apply: push main and the new tags")
    a = ap.parse_args()
    vault, studies = Path(a.vault), Path(a.studies)
    for p, what in ((vault, "vault"), (studies, "Studies folder")):
        if not p.is_dir():
            sys.exit(f"{what} not found: {p}")
    git = Git(studies)
    if git("rev-parse", "--abbrev-ref", "HEAD") != "main":
        sys.exit("Studies repository is not on main.")
    if git("status", "--porcelain"):
        sys.exit("Studies repository has uncommitted changes; commit or stash them first.")
    stages = vault / ".aqtf" / "stages"
    if stages.is_dir() and any(stages.iterdir()):
        sys.exit("A stage is open in the vault; sync after it is promoted or discarded.")

    steps, notes = plan(vault, studies, git)
    for n in notes:
        print(f"  note: {n}")
    if not steps:
        print("Studies is up to date with the vault.")
        return 0
    print(("Applying" if a.apply else "Dry run —") + f" {len(steps)} commit(s):")
    for st in steps:
        stamp = datetime.fromtimestamp(st.when, timezone.utc).strftime("%Y-%m-%d %H:%M")
        print(f"  {stamp}  {st.message}" + (f"  [tag {st.tag}]" if st.tag else ""))
        for src, dst in st.copies:
            print(f"      {src.name}  ->  {dst.relative_to(studies).as_posix()}")
    if not a.apply:
        print("Nothing changed. Run with --apply to commit.")
        return 0

    new_tags = []
    for st in steps:
        for src, dst in st.copies:
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, dst)
            git("add", "--", dst.relative_to(studies).as_posix())
        if not git("diff", "--cached", "--name-only"):
            print(f"  skipped (no change): {st.message}")
            continue
        date = f"@{int(st.when)} +0000"
        git("commit", "-q", "-m", st.message, env={"GIT_AUTHOR_DATE": date, "GIT_COMMITTER_DATE": date})
        if st.tag:
            git("tag", st.tag)
            new_tags.append(st.tag)
    print(f"Committed. New tags: {', '.join(new_tags) or 'none'}")
    if a.push:
        git("push", "origin", "main")
        for t in new_tags:
            git("push", "origin", f"refs/tags/{t}")
        print("Pushed main" + (" and the new tags." if new_tags else "."))
    return 0


if __name__ == "__main__":
    sys.exit(main())
