#!/usr/bin/env python3
"""
Cross-platform Release SHA-256 Checksum Generator (Zero External Dependencies).

Computes full 64-char lowercase SHA-256 digests for release artifacts, writes a
standard `SHA256SUMS.txt` (`sha256sum -c` / `Get-FileHash` compatible), and
prints a ready-to-paste Markdown table for GitHub Release notes.

Usage:
  python scripts/generate_checksums.py --out SHA256SUMS.txt dist/app.apk dist/plugin.jar
"""

from __future__ import annotations

import argparse
import hashlib
import sys
from pathlib import Path


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def format_size(num_bytes: int) -> str:
    if num_bytes >= 1024 * 1024:
        return f"{num_bytes / (1024 * 1024):.2f} MB"
    if num_bytes >= 1024:
        return f"{num_bytes / 1024:.1f} KB"
    return f"{num_bytes} B"


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate SHA256SUMS.txt and Release Markdown table.")
    parser.add_argument("--out", default="SHA256SUMS.txt", help="Output checksum file path")
    parser.add_argument("files", nargs="+", help="Artifact file paths to hash")
    args = parser.parse_args()

    resolved: list[Path] = []
    for raw in args.files:
        p = Path(raw)
        if not p.is_file():
            print(f"ERROR: Artifact not found: {raw}", file=sys.stderr)
            return 1
        resolved.append(p)

    sum_lines: list[str] = []
    md_rows: list[str] = [
        "| 文件 | 大小 | SHA-256 |",
        "| :--- | ---: | :--- |",
    ]

    for p in resolved:
        digest = sha256_file(p)
        size_str = format_size(p.stat().st_size)
        sum_lines.append(f"{digest}  {p.name}")
        md_rows.append(f"| `{p.name}` | {size_str} | `{digest}` |")

    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text("\n".join(sum_lines) + "\n", encoding="utf-8", newline="\n")

    print(f"Wrote {out_path} ({len(resolved)} artifact(s))\n")
    print("\n".join(md_rows))
    return 0


if __name__ == "__main__":
    sys.exit(main())
