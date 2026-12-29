#!/usr/bin/env python3
"""
Turn the packaging workflow's event and inputs into its build matrix.

TARGETS below is the single source of truth for the workflow: which platform keys exist, which
of them the workflow can run today, the runner, the .NET workload the setup action installs, the
build profile, the job timeout, the extra toolchain a step must install, and whether the player is
run for a capture. The `plan` job prints this script's JSON and the matrix consumes it; "all" means
every available key.

Usage:
  python Tools/PlatformPackaging/plan_targets.py --event workflow_dispatch --targets all --upload true
  python Tools/PlatformPackaging/plan_targets.py --event push
  python Tools/PlatformPackaging/plan_targets.py --event push --github-output "$GITHUB_OUTPUT"

Output (stdout, JSON): {"matrix": [...], "keys": "a,b", "upload": "true"|"false", "event": ...}
With --github-output the same matrix / keys / upload are appended to that file as workflow outputs;
the matrix is written as {"include": [...]} because `strategy.matrix` takes an object and the
package job reads it back with fromJson().
Exit 1 with a plain reason when a requested key is unknown or not available yet.
"""

from __future__ import annotations

import argparse
import json
import sys

# Push and pull_request runs only build the cheap subset: runner minutes are metered on some
# repositories and macOS counts ten times. Everything else runs on workflow_dispatch or the
# schedule of a repository whose runners are free.
CHEAP_SUBSET = ("desktop-linux", "desktop-windows", "web")
PUBLIC_REPO = "FlameskyDexive/XEngine"

TARGETS: dict[str, dict[str, object]] = {
    "desktop-windows": {"workload": "", "runner": "windows-latest", "profile": "Windows", "timeout": 45, "toolchain": "", "output_mode": "", "smoke_target": "", "capture": True, "available": True},
    "desktop-linux": {"workload": "", "runner": "ubuntu-latest", "profile": "Linux", "timeout": 45, "toolchain": "", "output_mode": "", "smoke_target": "", "capture": True, "available": True},
    "desktop-macos": {"workload": "", "runner": "macos-latest", "profile": "macOS", "timeout": 60, "toolchain": "", "output_mode": "", "smoke_target": "", "capture": True, "available": True},
    "web": {"workload": "wasm-tools", "runner": "ubuntu-latest", "profile": "Web", "timeout": 60, "toolchain": "wasm", "output_mode": "", "smoke_target": "", "capture": False, "available": True},
    # Mini-game exports need no wasm publish. smoke_target is the sub-target the Node.js smoke test
    # of Tools/MiniGameSmokeTest runs against the exported runtime.
    "wechat": {"workload": "", "runner": "ubuntu-latest", "profile": "WeChat", "timeout": 45, "toolchain": "node", "output_mode": "export", "smoke_target": "wechat", "capture": False, "available": True},
    "douyin": {"workload": "", "runner": "ubuntu-latest", "profile": "Douyin", "timeout": 45, "toolchain": "node", "output_mode": "export", "smoke_target": "douyin", "capture": False, "available": True},
    # Android: the `android` workload (the resolver and the player build both need it), then the
    # toolchain the job installs itself (sdkmanager with --accept-sdk-licenses) and the lock it
    # resolves from that toolchain. An empty profile means the key only stages a toolchain and
    # writes a toolchain report.
    "android": {"workload": "android", "runner": "windows-latest", "profile": "Android", "timeout": 90, "toolchain": "android", "output_mode": "", "smoke_target": "", "capture": False, "available": True},
    "android-aab": {"workload": "android", "runner": "windows-latest", "profile": "Android-Aab", "timeout": 90, "toolchain": "android", "output_mode": "", "smoke_target": "", "capture": False, "available": True},
    "ios": {"workload": "ios", "runner": "macos-latest", "profile": "iOSSimulator", "timeout": 90, "toolchain": "ios", "output_mode": "", "smoke_target": "", "capture": False, "available": True},
    "harmonyos": {"workload": "", "runner": "windows-latest", "profile": "", "timeout": 90, "toolchain": "harmonyos", "output_mode": "", "smoke_target": "", "capture": False, "available": True},
}


def parse_targets(text: str) -> list[str]:
    seen: list[str] = []
    for part in text.split(","):
        key = part.strip().lower()
        if key and key not in seen:
            seen.append(key)
    return seen


def resolve(event: str, targets: str, upload: bool, repository: str) -> dict[str, object]:
    available = [key for key, target in TARGETS.items() if target["available"]]
    notes: list[str] = []
    if event in ("push", "pull_request"):
        keys = [key for key in CHEAP_SUBSET if key in available]
        upload = False  # these events have no `upload` input; player packages stay on the runner
        notes.append(f"{event}: cheap subset only")
    elif event == "schedule":
        keys = list(available)
        upload = True
        notes.append("schedule: all available targets, packages uploaded for one day")
        if repository != PUBLIC_REPO:
            notes.append("schedule runs are meant for the public repository; this run is on another repository")
    else:
        requested = parse_targets(targets) if targets.strip() and targets.strip().lower() != "all" else ["all"]
        if requested == ["all"]:
            keys = list(available)
        else:
            unknown = [key for key in requested if key not in TARGETS]
            if unknown:
                raise SystemExit("unknown target(s): " + ", ".join(unknown) + ". Known: " + ", ".join(TARGETS))
            pending = [key for key in requested if not TARGETS[key]["available"]]
            if pending:
                raise SystemExit("not available in this workflow yet: " + ", ".join(pending) + ". Available: " + ", ".join(available))
            keys = requested
    matrix = []
    for key in keys:
        target = TARGETS[key]
        matrix.append({"key": key, **target})
    return {"matrix": matrix, "keys": ",".join(keys), "upload": "true" if upload else "false", "event": event, "notes": notes}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--event", required=True, help="github.event_name")
    parser.add_argument("--targets", default="all", help="workflow_dispatch targets input")
    parser.add_argument("--upload", default="false", help="workflow_dispatch upload input ('true'/'false')")
    parser.add_argument("--repository", default="", help="github.repository (only the schedule rule looks at it)")
    parser.add_argument("--github-output", default=None, metavar="FILE",
                        help="also append matrix / keys / upload to $GITHUB_OUTPUT; the matrix is written as "
                             "{\"include\": [...]} JSON for the package job's strategy.matrix")
    args = parser.parse_args(argv)
    result = resolve(args.event, args.targets, args.upload.strip().lower() == "true", args.repository)
    if args.github_output:
        with open(args.github_output, "a", encoding="utf-8") as output:
            # strategy.matrix takes an object, never a bare list: the entries travel under "include".
            output.write("matrix=" + json.dumps({"include": result["matrix"]}, separators=(",", ":")) + "\n")
            output.write(f"keys={result['keys']}\n")
            output.write(f"upload={result['upload']}\n")
    for note in result["notes"]:
        print(f"::notice::{note}", file=sys.stderr)
    json.dump(result, sys.stdout)
    print()
    return 0


if __name__ == "__main__":
    sys.exit(main())
