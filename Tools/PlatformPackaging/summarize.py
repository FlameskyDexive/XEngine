#!/usr/bin/env python3
"""
Tabulate packaging reports: one line per platform build — pass or fail, size, hash.

`build_player.py` leaves a `package-report.json` per build (`capture_player.py` adds a
`capture-report.json` next to it). This script gathers them, prints a table, appends the same
table to $GITHUB_STEP_SUMMARY inside GitHub Actions, and exits non-zero when a report failed or
an expected platform has no report.

Usage:
  py Tools/PlatformPackaging/summarize.py                                            # Build/PlatformPackaging/*/package-report.json
  python3 Tools/PlatformPackaging/summarize.py --reports-dir downloads --expect desktop-windows,desktop-linux,web
  python3 Tools/PlatformPackaging/summarize.py --reports-dir downloads --json merged-reports.json
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import sys
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_REPORTS_DIR = REPO_ROOT / "Build" / "PlatformPackaging"

# Echo serialises these enums as integers; the names come from the build profile classes.
OUTPUT_MODES = {
    "web": {0: "export", 1: "build-and-preview"},
    "android": {0: "ExportProject", 1: "Apk", 2: "Aab"},
    "harmonyos": {0: "ExportProject", 1: "Hap", 2: "App"},
}
COLUMNS = ("key", "target", "result", "seconds", "player", "archive", "capture")


def collect(reports_dir: Path) -> dict[str, dict[str, Any]]:
    """Every package report under the directory, keyed by platform key (latest build wins)."""
    found: dict[str, dict[str, Any]] = {}
    for path in sorted(reports_dir.rglob("package-report*.json")):
        if path.name == "package-report.json":
            key = path.parent.name
        else:
            key = path.stem[len("package-report-"):]
        try:
            report = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as error:
            print(f"[summarize] cannot read {path}: {error}", file=sys.stderr)
            found.setdefault(key, {"key": key, "_path": str(path), "success": False, "error": f"unreadable report: {error}"})
            continue
        report["key"] = key
        report["_path"] = str(path)
        previous = found.get(key)
        if previous is not None and str(previous.get("startedUtc", "")) > str(report.get("startedUtc", "")):
            continue
        found[key] = report
        # capture_player.py writes its report into a `capture/` folder next to the player by default;
        # the workflow stages it as capture-report-<key>.json next to the package report.
        for capture_path in (
            path.parent / "capture-report.json",
            path.parent / "capture" / "capture-report.json",
            path.parent / f"capture-report-{key}.json",
        ):
            if capture_path.is_file():
                try:
                    report["_capture"] = json.loads(capture_path.read_text(encoding="utf-8"))
                except ValueError:
                    pass
                break
    # Keys that only stage a toolchain (no player package yet) report through toolchain-report-<key>.json.
    for path in sorted(reports_dir.rglob("toolchain-report-*.json")):
        key = path.stem[len("toolchain-report-"):]
        if key in found:
            continue
        try:
            report = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as error:
            found[key] = {"key": key, "_path": str(path), "success": False, "error": f"unreadable toolchain report: {error}"}
            continue
        report["key"] = key
        report["_path"] = str(path)
        report["_toolchain"] = True
        report.setdefault("target", {"pipeline": f"xengine.{report.get('platform') or key}", "profileName": "toolchain"})
        found[key] = report
    return found


def target_label(report: dict[str, Any]) -> str:
    target = report.get("target") or {}
    pipeline = str(target.get("pipeline") or report.get("platform") or "?")
    name = target.get("profileName") or report.get("buildProfile") or ""
    parts = [pipeline]
    if name and name != pipeline:
        parts.append(name)
    sub_target = target.get("SubTarget")
    if sub_target not in (None, ""):
        parts.append(f"sub={sub_target}")
    output_mode = target.get("OutputMode")
    if output_mode is not None:
        mode = OUTPUT_MODES.get(pipeline.removeprefix("xengine."), {}).get(output_mode, output_mode)
        parts.append(f"mode={mode}")
    backend = target.get("RuntimeBackend")
    if backend:
        parts.append(f"backend={backend}")
    return " ".join(parts)


def human_bytes(count: int | float | None) -> str:
    if count is None:
        return "-"
    return f"{count / (1024 * 1024):.2f} MB"


def row(report: dict[str, Any]) -> dict[str, str]:
    player = report.get("player") or {}
    archive = report.get("archive") or {}
    capture = report.get("_capture")
    return {
        "key": report.get("key", "?"),
        "target": target_label(report),
        "result": "ok" if report.get("success") else "FAILED",
        "seconds": f"{report.get('durationSeconds', 0):.0f}" if report.get("durationSeconds") is not None else "-",
        "player": f"{player.get('fileCount', 0)} files, {human_bytes(player.get('totalBytes'))}" if player else "-",
        "archive": f"{archive.get('name', '')} {str(archive.get('sha256', ''))[:12]}" if archive else "-",
        "capture": (f"subject {capture['checks']['subjectFractionMin']:.1%}, motion {capture['checks']['motionFraction']:.2%}"
                    if capture and capture.get("checks") else ("FAILED" if capture else "-")),
    }


def notes(report: dict[str, Any]) -> list[str]:
    lines: list[str] = []
    if report.get("error"):
        lines.append(f"{report['key']}: {report['error']}")
    engine_errors = (report.get("engineLog") or {}).get("errors") or []
    for line in engine_errors[:3]:
        lines.append(f"{report['key']}: {line}")
    capture = report.get("_capture")
    if capture and not capture.get("success") and capture.get("error"):
        lines.append(f"{report['key']} capture: {capture['error']}")
    return lines


def text_table(rows: list[dict[str, str]]) -> str:
    widths = {column: max(len(column), *(len(row[column]) for row in rows)) if rows else len(column) for column in COLUMNS}
    line = "  ".join(column.ljust(widths[column]) for column in COLUMNS)
    rule = "  ".join("-" * widths[column] for column in COLUMNS)
    body = ["  ".join(row[column].ljust(widths[column]) for column in COLUMNS) for row in rows]
    return "\n".join([line, rule, *body])


def markdown_table(rows: list[dict[str, str]]) -> str:
    def cell(value: str) -> str:
        return value.replace("|", "\\|").replace("-", "‑")

    head = "| " + " | ".join(COLUMNS) + " |"
    rule = "|" + "---|" * len(COLUMNS)
    body = ["| " + " | ".join(cell(row[column]) for column in COLUMNS) + " |" for row in rows]
    return "\n".join(["### Packaging", "", head, rule, *body])


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--reports-dir", type=Path, default=DEFAULT_REPORTS_DIR,
                        help="folder to search for package-report*.json (default: Build/PlatformPackaging)")
    parser.add_argument("--expect", help="comma-separated platform keys that must have a successful report")
    parser.add_argument("--json", type=Path, help="also write the merged reports to this file")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    reports = collect(args.reports_dir)
    expected = [key.strip() for key in (args.expect or "").split(",") if key.strip()]
    rows = [row(reports[key]) for key in sorted(reports)]
    table = text_table(rows)
    print(table)
    problems = [line for key in sorted(reports) for line in notes(reports[key])]
    missing = [key for key in expected if key not in reports]
    failed = [key for key in sorted(reports) if not reports[key].get("success")]
    for line in problems:
        print(f"  ! {line}")
    for key in missing:
        print(f"  ! {key}: no package report found")
    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as handle:
            handle.write(markdown_table(rows) + "\n")
            for line in problems:
                handle.write(f"\n- {line}")
            for key in missing:
                handle.write(f"\n- {key}: no package report found")
            handle.write("\n")
    if args.json:
        merged = {
            "generatedUtc": dt.datetime.now(dt.timezone.utc).replace(microsecond=0).isoformat(),
            "expected": expected,
            "ok": not missing and not failed,
            "reports": [reports[key] for key in sorted(reports)],
        }
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(merged, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    if missing or failed:
        print(f"[summarize] FAILED: missing={missing} failed={failed}")
        return 1
    print(f"[summarize] ok: {len(reports)} report(s)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
