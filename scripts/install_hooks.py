#!/usr/bin/env python3
"""
Cross-platform Git pre-commit Hook Installer (Zero External Dependencies).

Installs a lightweight `.git/hooks/pre-commit` script that runs
`scripts/check_hygiene.py` before every local commit so secrets, privacy paths,
oversized files, architecture boundary violations, and unapproved permissions
are blocked before they ever enter Git history.

Usage:
  python scripts/install_hooks.py
"""

from __future__ import annotations

import stat
import sys
from pathlib import Path

HOOK_SCRIPT = """#!/bin/sh
# Auto-installed by scripts/install_hooks.py (Engineering Guardrails)
set -e

if python3 -c "import sys" >/dev/null 2>&1; then
  PY=python3
elif python -c "import sys" >/dev/null 2>&1; then
  PY=python
else
  echo "[pre-commit] ERROR: Python 3 is required to run scripts/check_hygiene.py" >&2
  exit 1
fi

"$PY" scripts/check_hygiene.py
"""


def main() -> int:
    root = Path(__file__).resolve().parent.parent
    hooks_dir = root / ".git" / "hooks"
    if not hooks_dir.is_dir():
        print("ERROR: .git/hooks not found. Run this inside a Git repository.", file=sys.stderr)
        return 1

    hook_path = hooks_dir / "pre-commit"
    hook_path.write_text(HOOK_SCRIPT, encoding="utf-8", newline="\n")
    try:
        mode = hook_path.stat().st_mode
        hook_path.chmod(mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)
    except OSError:
        pass

    print(f"Installed pre-commit hook at: {hook_path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
