#!/usr/bin/env python3
"""
Cross-project Engineering Hygiene & Guardrails Checker (Zero External Dependencies).

Reads `.hygiene.json` at repository root and enforces:
  1. Forbidden tracked files (keystores, secrets, binaries, local configs)
  2. Max tracked file size guard
  3. Secret / privacy pattern scan across tracked text files
  4. Source file line-count budget with ratchet baseline (old files cannot grow)
  5. Optional AndroidManifest permission allowlist
  6. Optional built artifact size budget (--check-artifacts)

Usage:
  python scripts/check_hygiene.py
  python scripts/check_hygiene.py --check-artifacts
"""

from __future__ import annotations

import argparse
import fnmatch
import json
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

TEXT_EXTENSIONS = {
    ".kt", ".kts", ".java", ".py", ".md", ".txt", ".json", ".yml", ".yaml",
    ".xml", ".toml", ".properties", ".gradle", ".pro", ".sh", ".ps1", ".ts",
    ".tsx", ".js", ".jsx", ".css", ".html", ".sql", ".c", ".cpp", ".h", ".rs", ".go",
}


def git_tracked_files(root: Path, errors: list[str]) -> list[str]:
    try:
        result = subprocess.run(
            ["git", "ls-files", "-z"],
            cwd=root,
            capture_output=True,
            check=False,
        )
    except OSError as exc:
        errors.append(f"[GIT FAIL-CLOSED] Failed to execute 'git ls-files -z': {exc}")
        return []
    if result.returncode != 0:
        detail = (result.stderr or result.stdout).decode("utf-8", errors="replace").strip()
        errors.append(f"[GIT FAIL-CLOSED] 'git ls-files -z' exited with code {result.returncode}: {detail}")
        return []
    tracked = [
        entry.decode("utf-8", errors="surrogateescape").replace("\\", "/")
        for entry in result.stdout.split(b"\x00")
        if entry
    ]
    if not tracked:
        errors.append("[GIT FAIL-CLOSED] 'git ls-files -z' returned 0 tracked files; refusing to skip checks.")
    return tracked


def check_forbidden_and_size(root: Path, tracked: list[str], cfg: dict, errors: list[str]) -> None:
    forbidden = cfg.get("forbiddenTrackedPatterns", [])
    max_kb = cfg.get("maxTrackedFileSizeKB", 2048)

    for rel in tracked:
        name = Path(rel).name
        for pat in forbidden:
            if fnmatch.fnmatch(rel, pat) or fnmatch.fnmatch(name, pat):
                errors.append(f"[FORBIDDEN FILE] Tracked file matches forbidden pattern '{pat}': {rel}")
        full = root / rel
        if full.is_file():
            size_kb = full.stat().st_size / 1024.0
            if size_kb > max_kb:
                errors.append(f"[LARGE FILE] {rel} is {size_kb:.1f} KB (limit: {max_kb} KB)")


def check_secrets(root: Path, tracked: list[str], cfg: dict, errors: list[str]) -> None:
    excludes = set(cfg.get("secretScanExclude", []))
    compiled = [
        (item["name"], re.compile(item["pattern"]))
        for item in cfg.get("secretRegexes", [])
    ]
    if not compiled:
        return

    for rel in tracked:
        if rel in excludes:
            continue
        ext = Path(rel).suffix.lower()
        if ext not in TEXT_EXTENSIONS:
            continue
        full = root / rel
        if not full.is_file():
            continue
        try:
            content = full.read_text(encoding="utf-8", errors="ignore")
        except OSError as exc:
            errors.append(f"[READ FAIL-CLOSED] Could not read tracked file for secret scan: {rel} ({exc})")
            continue
        for rule_name, regex in compiled:
            match = regex.search(content)
            if match:
                line_no = content[: match.start()].count("\n") + 1
                errors.append(f"[SECRET/PRIVACY] {rule_name} matched in {rel}:{line_no}")


def check_file_lines(root: Path, cfg: dict, errors: list[str], warnings: list[str]) -> None:
    line_cfg = cfg.get("fileLines", {})
    warn_limit = int(line_cfg.get("warn", 800))
    max_limit = int(line_cfg.get("max", 1200))
    baseline = line_cfg.get("baseline", {})
    exts = set(cfg.get("sourceExtensions", [".kt"]))

    for src_dir in cfg.get("sourceDirs", []):
        base = root / src_dir
        if not base.exists():
            continue
        for path in base.rglob("*"):
            if not path.is_file() or path.suffix not in exts:
                continue
            rel = path.relative_to(root).as_posix()
            try:
                count = sum(1 for _ in path.open("r", encoding="utf-8", errors="ignore"))
            except OSError as exc:
                errors.append(f"[READ FAIL-CLOSED] Could not count lines for source file: {rel} ({exc})")
                continue

            if rel in baseline:
                allowed = int(baseline[rel])
                if count > allowed:
                    errors.append(
                        f"[LINE RATCHET] Frozen large file grew: {rel} has {count} lines "
                        f"(frozen baseline: {allowed}). Refactor instead of adding lines."
                    )
                elif count < allowed:
                    warnings.append(
                        f"[LINE IMPROVED] {rel} shrank to {count} lines (baseline {allowed}); "
                        f"consider lowering baseline in .hygiene.json."
                    )
            elif count > max_limit:
                errors.append(
                    f"[FILE TOO LONG] {rel} has {count} lines (max allowed: {max_limit}). "
                    f"Split into cohesive smaller files."
                )
            elif count > warn_limit:
                warnings.append(
                    f"[LINE WARN] {rel} has {count} lines (warning threshold: {warn_limit})."
                )


def check_forbidden_imports(root: Path, cfg: dict, errors: list[str]) -> None:
    rules = cfg.get("forbiddenImports", [])
    if not rules:
        return
    exts = set(cfg.get("sourceExtensions", [".kt"]))
    for rule in rules:
        scope = root / rule["scopeDir"]
        if not scope.exists():
            continue
        regex = re.compile(rule["pattern"], re.MULTILINE)
        baseline = set(rule.get("baseline", []))
        reason = rule.get("reason", "Architecture layer boundary violation")
        for path in scope.rglob("*"):
            if not path.is_file() or path.suffix not in exts:
                continue
            rel = path.relative_to(root).as_posix()
            if rel in baseline:
                continue
            try:
                content = path.read_text(encoding="utf-8", errors="ignore")
            except OSError as exc:
                errors.append(f"[READ FAIL-CLOSED] Could not read file for arch boundary check: {rel} ({exc})")
                continue
            match = regex.search(content)
            if match:
                line_no = content[: match.start()].count("\n") + 1
                errors.append(f"[ARCH BOUNDARY] {rel}:{line_no} violates '{rule['name']}' ({reason})")


def _verify_manifest_file(manifest: Path, rel_label: str, allowed: set[str], errors: list[str]) -> None:
    if not manifest.is_file():
        errors.append(f"[MANIFEST] AndroidManifest.xml not found at {rel_label}")
        return
    tree = ET.parse(manifest)
    android_ns = "{http://schemas.android.com/apk/res/android}name"
    found = set()
    root_elem = tree.getroot()
    for tag in ("uses-permission", "uses-permission-sdk-23"):
        for elem in root_elem.findall(tag):
            perm = elem.attrib.get(android_ns)
            if perm:
                found.add(perm)
    for extra in sorted(found - allowed):
        errors.append(
            f"[PERMISSION] Unapproved Android permission '{extra}' in {rel_label}. "
            f"Requires explicit review & .hygiene.json allowlist update."
        )


def check_android_permissions(root: Path, cfg: dict, errors: list[str], check_merged: bool = False) -> None:
    perm_cfg = cfg.get("androidManifestPermissions")
    if not perm_cfg:
        return
    allowed = set(perm_cfg.get("allowed", []))
    _verify_manifest_file(root / perm_cfg["manifestPath"], perm_cfg["manifestPath"], allowed, errors)

    merged_rel = perm_cfg.get("mergedManifestPath")
    if check_merged and merged_rel:
        merged_allowed = allowed | set(perm_cfg.get("allowedMergedExtras", []))
        _verify_manifest_file(root / merged_rel, merged_rel, merged_allowed, errors)


def check_doc_version_sync(root: Path, cfg: dict, errors: list[str]) -> None:
    for rule in cfg.get("docVersionSync", []):
        name = rule.get("name", "docVersionSync")
        src_rel = rule.get("sourceFile", "")
        src_pat = rule.get("sourcePattern", "")
        tgt_rel = rule.get("targetFile", "")
        tgt_tpl = rule.get("targetTemplate", "")
        src_path = root / src_rel
        tgt_path = root / tgt_rel
        if not src_path.is_file():
            errors.append(f"[DOC SYNC] {name}: source file not found: {src_rel}")
            continue
        if not tgt_path.is_file():
            errors.append(f"[DOC SYNC] {name}: target file not found: {tgt_rel}")
            continue
        try:
            src_text = src_path.read_text(encoding="utf-8")
            tgt_text = tgt_path.read_text(encoding="utf-8")
        except OSError as exc:
            errors.append(f"[DOC SYNC] {name}: unreadable file ({exc})")
            continue
        match = re.search(src_pat, src_text)
        if not match or match.lastindex is None or match.lastindex < 1:
            errors.append(f"[DOC SYNC] {name}: version pattern did not match in {src_rel}")
            continue
        version = match.group(1)
        expected = tgt_tpl.format(version=version)
        if expected not in tgt_text:
            errors.append(
                f"[DOC SYNC] {name}: expected '{expected}' in {tgt_rel} (from {src_rel} version {version})"
            )


def check_test_companion(
    root: Path,
    cfg: dict,
    errors: list[str],
    warnings: list[str],
    diff_base: str = "",
    strict: bool = False,
) -> None:
    guard = cfg.get("testCompanionGuard")
    if not guard:
        return
    watched_dirs = [d.strip("/") + "/" for d in guard.get("watchedDirs", [])]
    test_dirs = [d.strip("/") + "/" for d in guard.get("testDirs", [])]
    ignore_patterns = guard.get("ignorePatterns", [])
    if not watched_dirs or not test_dirs:
        return

    if diff_base:
        cmd = ["git", "diff", "--name-only", f"{diff_base}...HEAD"]
    else:
        cmd = ["git", "diff", "--cached", "--name-only"]
    res = subprocess.run(
        cmd,
        cwd=root,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    if res.returncode != 0:
        return
    changed = [line.strip().replace("\\", "/") for line in res.stdout.splitlines() if line.strip()]
    if not changed:
        return

    touched_src = [
        f
        for f in changed
        if any(f.startswith(d) for d in watched_dirs)
        and not any(fnmatch.fnmatch(f, pat) for pat in ignore_patterns)
    ]
    if not touched_src:
        return

    touched_tests = [f for f in changed if any(f.startswith(d) for d in test_dirs)]
    if not touched_tests:
        sample = ", ".join(touched_src[:3])
        extra = f" (+{len(touched_src) - 3} more)" if len(touched_src) > 3 else ""
        msg = (
            f"[TEST COMPANION] Modified {len(touched_src)} source file(s) ({sample}{extra}) "
            f"with 0 test file changes under {guard.get('testDirs', [])}. "
            "Add/update regression tests or confirm pure non-behavioral tweak."
        )
        if strict or guard.get("failOnMissing", False):
            errors.append(msg)
        else:
            warnings.append(msg)


def check_artifact_budgets(root: Path, cfg: dict, errors: list[str]) -> None:
    for item in cfg.get("artifactBudgets", []):
        path = root / item["path"]
        max_mb = float(item["maxSizeMB"])
        if not path.is_file():
            errors.append(f"[ARTIFACT MISSING] {item['name']} not found at {item['path']}")
            continue
        size_mb = path.stat().st_size / (1024.0 * 1024.0)
        if size_mb > max_mb:
            errors.append(
                f"[SIZE BUDGET] {item['name']} is {size_mb:.2f} MB (budget: <= {max_mb:.2f} MB)"
            )
        else:
            print(f"  [OK] {item['name']}: {size_mb:.2f} MB / {max_mb:.2f} MB budget")


def main() -> int:
    parser = argparse.ArgumentParser(description="Run repository engineering hygiene checks.")
    parser.add_argument("--config", default=".hygiene.json", help="Path to hygiene JSON config")
    parser.add_argument("--check-artifacts", action="store_true", help="Verify built artifact size budgets")
    parser.add_argument(
        "--diff-base",
        default="",
        help="Optional git ref (e.g. origin/main) for testCompanionGuard PR diff check; defaults to staged diff",
    )
    parser.add_argument(
        "--strict-tests",
        action="store_true",
        help="Fail instead of warn when testCompanionGuard detects source changes with 0 test changes",
    )
    args = parser.parse_args()

    root = Path(__file__).resolve().parent.parent
    cfg_path = root / args.config
    if not cfg_path.is_file():
        print(f"ERROR: Config file not found: {cfg_path}", file=sys.stderr)
        return 2

    cfg = json.loads(cfg_path.read_text(encoding="utf-8"))
    project = cfg.get("projectName", root.name)
    print(f"=== Engineering Hygiene Check: {project} ===")

    errors: list[str] = []
    warnings: list[str] = []
    tracked = git_tracked_files(root, errors)

    check_forbidden_and_size(root, tracked, cfg, errors)
    check_secrets(root, tracked, cfg, errors)
    check_file_lines(root, cfg, errors, warnings)
    check_forbidden_imports(root, cfg, errors)
    check_android_permissions(root, cfg, errors, check_merged=args.check_artifacts)
    check_doc_version_sync(root, cfg, errors)
    check_test_companion(
        root,
        cfg,
        errors,
        warnings,
        diff_base=args.diff_base,
        strict=args.strict_tests,
    )
    if args.check_artifacts:
        check_artifact_budgets(root, cfg, errors)

    if warnings:
        print(f"\nWarnings ({len(warnings)}):")
        for w in warnings:
            print(f"  WARN: {w}")

    if errors:
        print(f"\nFAILED with {len(errors)} error(s):", file=sys.stderr)
        for e in errors:
            print(f"  FAIL: {e}", file=sys.stderr)
        return 1

    print("\nALL HYGIENE CHECKS PASSED.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
