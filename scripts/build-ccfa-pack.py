#!/usr/bin/env python3
"""Build or verify src/PaperLens.Core/Resources/CcfaSkills/ccfa-pack.json.

The pack manifest records where the bundled CCFA-Skills material came from
(upstream repository, release version, commit, license and holder), which
skills are bundled, which bundled skills back each default prompt/template,
and the size + SHA-256 of every bundled file.

Usage (from the repository root):
    python scripts/build-ccfa-pack.py            # rewrite ccfa-pack.json if needed
    python scripts/build-ccfa-pack.py --check    # verify it is up to date (exit 1 if not)
    python scripts/build-ccfa-pack.py --refresh-remote
                                                 # look up the latest release / commit on GitHub first
    python scripts/build-ccfa-pack.py --version 0.13.0 --commit <sha>
"""

from __future__ import annotations

import argparse
import hashlib
import json
import sys
import urllib.error
import urllib.request
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
PACK_DIR = REPO_ROOT / "src" / "PaperLens.Core" / "Resources" / "CcfaSkills"
PACK_FILE = PACK_DIR / "ccfa-pack.json"
PACK_NAME = "ccfa-pack.json"

DEFAULT_SOURCE = "https://github.com/mikubaka88/CCFA-Skills"
DEFAULT_NAME = "CCFA-Skills"
DEFAULT_VERSION = "0.13.0"
DEFAULT_COMMIT = "1789695887b62e2a04226e26ff5e127ec6212625"
DEFAULT_LICENSE = "MIT"
DEFAULT_LICENSE_HOLDER = "Copyright (c) 2026 Chaoyue Li"

# Default templates / prompts compiled from CCFA-Skills and the bundled skills
# that back each of them. Keep in sync with CcfaPackService and the prompt files.
USED_BY_DEFAULTS = {
    "template1": [
        "ccf-humanization",
        "ccf-common",
        "ccf-paper-reviewer",
        "ccf-integrity-auditor",
        "ccf-experiment-designer",
    ],
    "template2": [
        "ccf-humanization",
        "ccf-common",
        "ccf-paper-reviewer",
        "ccf-integrity-auditor",
        "ccf-experiment-designer",
        "ccf-research-engineer",
        "ccf-visual-composer",
    ],
    "compare": [
        "ccf-humanization",
        "ccf-common",
        "ccf-paper-reviewer",
        "ccf-integrity-auditor",
        "ccf-experiment-designer",
    ],
    "followup-ask": [
        "ccf-humanization",
        "ccf-common",
        "ccf-paper-reviewer",
        "ccf-integrity-auditor",
    ],
    "followup-critique": [
        "ccf-humanization",
        "ccf-common",
        "ccf-idea-reviewer",
        "ccf-idea-optimizer",
        "ccf-paper-reviewer",
        "ccf-integrity-auditor",
    ],
    "followup-repro": [
        "ccf-humanization",
        "ccf-common",
        "ccf-experiment-designer",
        "ccf-research-engineer",
        "ccf-integrity-auditor",
    ],
}


def sha256_of(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 256), b""):
            digest.update(chunk)
    return digest.hexdigest()


def read_existing() -> dict:
    if not PACK_FILE.exists():
        return {}
    try:
        return json.loads(PACK_FILE.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        print(f"[ccfa-pack] WARN: cannot read existing {PACK_FILE.name}: {exc}", file=sys.stderr)
        return {}


def scan_files() -> list[dict]:
    files: list[dict] = []
    for path in sorted(PACK_DIR.rglob("*")):
        if not path.is_file() or path.name == PACK_NAME:
            continue
        rel = path.relative_to(PACK_DIR).as_posix()
        if any(part.startswith(".") or part == "__pycache__" for part in Path(rel).parts):
            continue
        files.append({"path": rel, "size": path.stat().st_size, "sha256": sha256_of(path)})
    files.sort(key=lambda item: item["path"])
    return files


def scan_skills() -> list[dict]:
    skills: list[dict] = []
    for skill_md in sorted(PACK_DIR.glob("*/SKILL.md")):
        skill_dir = skill_md.parent
        skill_id = skill_dir.name
        skills.append(
            {
                "id": skill_id,
                "name": skill_id,
                "source": f"{skill_id}/SKILL.md",
            }
        )
    skills.sort(key=lambda item: item["id"])
    return skills


def fetch_remote(source: str) -> tuple[str | None, str | None]:
    """Return (latest_release_tag, latest_commit_on_default_branch) from GitHub."""
    repo = source.rstrip("/").split("/")[-2:]
    if len(repo) != 2:
        return None, None
    slug = f"{repo[0]}/{repo[1]}"
    headers = {"User-Agent": "PaperLens-ccfa-pack-builder", "Accept": "application/vnd.github+json"}

    def get_json(url: str):
        request = urllib.request.Request(url, headers=headers)
        with urllib.request.urlopen(request, timeout=20) as response:
            return json.loads(response.read().decode("utf-8"))

    tag = None
    commit = None
    try:
        release = get_json(f"https://api.github.com/repos/{slug}/releases/latest")
        raw_tag = str(release.get("tag_name") or "").strip().lstrip("vV")
        if raw_tag:
            tag = raw_tag
    except (urllib.error.URLError, TimeoutError, ValueError, OSError) as exc:
        print(f"[ccfa-pack] WARN: cannot read latest release: {exc}", file=sys.stderr)
    try:
        repo_info = get_json(f"https://api.github.com/repos/{slug}")
        branch = str(repo_info.get("default_branch") or "main")
        ref = get_json(f"https://api.github.com/repos/{slug}/commits/{branch}")
        commit = str(ref.get("sha") or "").strip() or None
    except (urllib.error.URLError, TimeoutError, ValueError, OSError) as exc:
        print(f"[ccfa-pack] WARN: cannot read latest commit: {exc}", file=sys.stderr)
    return tag, commit


def build_pack(existing: dict, args: argparse.Namespace) -> dict:
    files = scan_files()
    skills = scan_skills()
    skill_ids = {item["id"] for item in skills}

    missing_refs = sorted(
        {skill for group in USED_BY_DEFAULTS.values() for skill in group if skill not in skill_ids}
    )
    if missing_refs:
        print(
            "[ccfa-pack] WARN: usedByDefaults references skills without SKILL.md: " + ", ".join(missing_refs),
            file=sys.stderr,
        )

    version = args.version or str(existing.get("version") or DEFAULT_VERSION)
    commit = args.commit or str(existing.get("commit") or DEFAULT_COMMIT)
    source = args.source or str(existing.get("source") or DEFAULT_SOURCE)
    if args.refresh_remote:
        tag, remote_commit = fetch_remote(source)
        if tag:
            version = tag
        if remote_commit and args.commit is None:
            commit = remote_commit

    pack = {
        "name": str(existing.get("name") or DEFAULT_NAME),
        "version": version,
        "source": source,
        "commit": commit,
        "license": str(existing.get("license") or DEFAULT_LICENSE),
        "licenseHolder": str(existing.get("licenseHolder") or DEFAULT_LICENSE_HOLDER),
        "skills": skills,
        "usedByDefaults": USED_BY_DEFAULTS,
        "files": files,
    }
    return pack


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--check", action="store_true", help="verify ccfa-pack.json is up to date without writing")
    parser.add_argument("--refresh-remote", action="store_true", help="refresh version/commit from GitHub API")
    parser.add_argument("--version", help="override the upstream release version")
    parser.add_argument("--commit", help="override the upstream commit SHA")
    parser.add_argument("--source", help="override the upstream repository URL")
    args = parser.parse_args()

    if not PACK_DIR.is_dir():
        print(f"[ccfa-pack] ERROR: pack directory not found: {PACK_DIR}", file=sys.stderr)
        return 2

    existing = read_existing()
    pack = build_pack(existing, args)
    text = json.dumps(pack, ensure_ascii=False, indent=2) + "\n"

    current = PACK_FILE.read_text(encoding="utf-8") if PACK_FILE.exists() else None
    changed = current != text
    summary = (
        f"{pack['name']} v{pack['version']} @ {pack['commit'][:12]} | "
        f"{len(pack['skills'])} skills, {len(pack['files'])} files"
    )

    if args.check:
        if changed:
            print(f"[ccfa-pack] OUT OF DATE: {summary}", file=sys.stderr)
            print("[ccfa-pack] Run: python scripts/build-ccfa-pack.py", file=sys.stderr)
            return 1
        print(f"[ccfa-pack] OK: {summary}")
        return 0

    if changed:
        PACK_FILE.write_text(text, encoding="utf-8", newline="\n")
        print(f"[ccfa-pack] Written: {PACK_FILE} ({summary})")
    else:
        print(f"[ccfa-pack] Unchanged: {PACK_FILE} ({summary})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
