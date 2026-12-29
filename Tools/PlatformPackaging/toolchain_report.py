#!/usr/bin/env python3
"""
Turn the editor's `--install-platform-tools` output into a toolchain report.

The editor prints progress lines and then one JSON object. This script finds that object, checks
`success`, writes `toolchain-report-<key>.json` for `summarize.py`, and optionally exports the
component roots a later step needs (the Android SDK and JDK for apksigner and the toolchain lock,
the bundletool jar, hdc).

Usage:
  python Tools/PlatformPackaging/toolchain_report.py --input toolchain.log --key android \\
      --output "$RUNNER_TEMP/toolchain-report-android.json" --github-output "$GITHUB_OUTPUT"

Exit 0 when the editor reported success, 1 otherwise.
"""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path
from typing import Any

REPORT_SCHEMA = 1


def find_json(text: str) -> dict[str, Any]:
    """The last top-level JSON object in the log (progress lines come first)."""
    decoder = json.JSONDecoder()
    best: dict[str, Any] | None = None
    index = text.find("{")
    while index != -1:
        try:
            value, end = decoder.raw_decode(text, index)
        except ValueError:
            index = text.find("{", index + 1)
            continue
        if isinstance(value, dict):
            best = value
        index = text.find("{", end)
    if best is None:
        raise ValueError("no JSON object in the toolchain output")
    return best


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--input", type=Path, required=True, help="captured stdout of --install-platform-tools")
    parser.add_argument("--key", required=True, help="platform key of the workflow matrix")
    parser.add_argument("--output", type=Path, required=True, help="toolchain report path")
    parser.add_argument("--github-output", help="GITHUB_OUTPUT file to append component roots to")
    args = parser.parse_args(argv)

    text = args.input.read_text(encoding="utf-8", errors="replace")
    try:
        result = find_json(text)
    except ValueError as error:
        print(f"[toolchain_report] FAILED: {error}")
        return 1
    components = {component.get("Id"): {"status": component.get("status"), "root": component.get("Root"), "error": component.get("Error")}
                  for component in result.get("Components") or []}
    report = {
        "schemaVersion": REPORT_SCHEMA,
        "tool": "toolchain_report.py",
        "key": args.key,
        "platform": result.get("platform"),
        "success": bool(result.get("success")),
        "error": result.get("error") or result.get("bundleError"),
        "installRoot": result.get("InstallRoot"),
        "officialSdkRoot": result.get("officialSdkRoot"),
        "hdc": result.get("hdc"),
        # The Android channel runs sdkmanager after the archive components: what it installed is
        # listed here, not in `components` (whose `sdk` entry only says it waited for the channel).
        "sdkPackages": result.get("sdkPackages"),
        "components": components,
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    for name, component in components.items():
        print(f"[toolchain_report] {name}: {component['status']} {component['root'] or ''}")
    if report["sdkPackages"]:
        print(f"[toolchain_report] sdkPackages: {json.dumps(report['sdkPackages'], ensure_ascii=False)}")
    if args.github_output and report["success"]:
        with open(args.github_output, "a", encoding="utf-8") as handle:
            for name in ("sdk", "jdk", "bundletool"):
                root = components.get(name, {}).get("root")
                if root:
                    handle.write(f"{name}_root={root}\n")
            if report["hdc"]:
                handle.write(f"hdc={report['hdc']}\n")
    state = "ok" if report["success"] else "FAILED"
    print(f"[toolchain_report] {state} {args.key} -> {args.output}")
    return 0 if report["success"] else 1


if __name__ == "__main__":
    sys.exit(main())
