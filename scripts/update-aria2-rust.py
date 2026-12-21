#!/usr/bin/env python3
"""Update vendored aria2-rust crates from an upstream git clone.

Copies the four crates (aria2, aria2-core, aria2-protocol, aria2-rpc) — their
Cargo.toml, src/, include/ and build.rs if present, dropping tests/benches/
examples/docs — plus LICENSE and Cargo.lock into
native/pathweft-downloads/vendor/aria2-rust/, then checks which files recorded
in PATHWEFT-CHANGES.md changed upstream and need Pathweft's changes re-applied.
"""

from __future__ import annotations

import argparse
import hashlib
import re
import shutil
import subprocess
import sys
from pathlib import Path

CRATES = ("aria2", "aria2-core", "aria2-protocol", "aria2-rpc")


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def parse_changed_files(changes_md: Path) -> list[str]:
    if not changes_md.exists():
        return []
    files: list[str] = []
    pattern = re.compile(r"^\|\s*`([^`]+)`\s*\|")
    for line in changes_md.read_text(encoding="utf-8").splitlines():
        m = pattern.match(line.strip())
        if m:
            files.append(m.group(1))
    return files


def copy_crate(src_crate: Path, dst_crate: Path) -> None:
    if dst_crate.exists():
        shutil.rmtree(dst_crate)
    dst_crate.mkdir(parents=True, exist_ok=True)
    shutil.copy2(src_crate / "Cargo.toml", dst_crate / "Cargo.toml")
    shutil.copytree(src_crate / "src", dst_crate / "src")
    for optional_dir in ("include",):
        src_opt = src_crate / optional_dir
        if src_opt.is_dir():
            shutil.copytree(src_opt, dst_crate / optional_dir)
    for optional_file in ("build.rs",):
        src_opt = src_crate / optional_file
        if src_opt.is_file():
            shutil.copy2(src_opt, dst_crate / optional_file)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("upstream", type=Path, help="Path to local aria2-rust git clone")
    parser.add_argument("commit", help="Commit hash or ref to verify/checkout in upstream")
    parser.add_argument(
        "--repo-root",
        type=Path,
        default=Path(__file__).resolve().parent.parent,
        help="Pathweft repository root (default: parent of scripts/)",
    )
    args = parser.parse_args()

    upstream = args.upstream.resolve()
    if not upstream.is_dir():
        print(f"error: upstream directory not found: {upstream}", file=sys.stderr)
        return 1

    # Verify the requested commit exists in the upstream clone.
    res = subprocess.run(
        ["git", "-C", str(upstream), "rev-parse", "--verify", args.commit],
        capture_output=True,
        text=True,
    )
    if res.returncode != 0:
        print(f"error: commit {args.commit!r} not found in {upstream}", file=sys.stderr)
        return 1
    resolved_commit = res.stdout.strip()

    vendor_root = args.repo_root / "native" / "pathweft-downloads" / "vendor" / "aria2-rust"
    changes_md = vendor_root / "PATHWEFT-CHANGES.md"
    tracked_files = parse_changed_files(changes_md)

    before_hashes: dict[str, str] = {}
    for rel in tracked_files:
        p = vendor_root / rel
        if p.is_file():
            before_hashes[rel] = sha256_file(p)

    vendor_root.mkdir(parents=True, exist_ok=True)
    for crate in CRATES:
        copy_crate(upstream / crate, vendor_root / crate)

    for top_file in ("LICENSE", "Cargo.lock"):
        src_file = upstream / top_file
        if src_file.is_file():
            shutil.copy2(src_file, vendor_root / top_file)

    print(f"Updated {vendor_root} from {resolved_commit[:10]}.")
    print("\nFiles listed in PATHWEFT-CHANGES.md to review / re-apply:")
    collisions = 0
    for rel in tracked_files:
        p = vendor_root / rel
        if not p.is_file():
            print(f"  [MISSING] {rel}")
            collisions += 1
            continue
        after_hash = sha256_file(p)
        if before_hashes.get(rel) != after_hash:
            print(f"  [CHANGED] {rel}")
            collisions += 1
        else:
            print(f"  [SAME]    {rel}")

    if collisions:
        print(
            f"\n{collisions} file(s) from PATHWEFT-CHANGES.md differ and need Pathweft's "
            "changes re-applied (including stripping [[test]]/[[bench]] entries)."
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
