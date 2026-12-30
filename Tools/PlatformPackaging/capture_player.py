#!/usr/bin/env python3
"""
Run a packaged desktop player headlessly and check that its frames show something.

The generated desktop player accepts `--headless --capture-dir <dir> --capture-frames N ...` and
writes `frame-NNNNNN.png` plus `capture.json`. A player whose scene or game assembly did not load
still produces frames — sky only — so this script measures every frame instead of trusting the
exit code: how much of each frame differs from its most common colour (the subject), and how much
the picture changes between the first and the last frame (the reference scene spins its cube).
The measurements go to `capture-report.json`; the exit code is non-zero when a check fails.

Needs Pillow (`pip install pillow`).

Usage:
  py Tools/PlatformPackaging/capture_player.py --report Build/PlatformPackaging/Windows/package-report.json
  python3 Tools/PlatformPackaging/capture_player.py --player out/player --output out/capture --frames 20
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import platform as host_platform
import stat
import subprocess
import sys
import time
from collections import Counter
from pathlib import Path
from typing import Any

try:
    from PIL import Image
except ImportError:  # pragma: no cover - reported to the caller
    Image = None  # type: ignore[assignment]


REPORT_SCHEMA = 1
DEFAULT_TIMEOUT_SECONDS = 5 * 60
DEFAULT_MIN_SUBJECT_FRACTION = 0.05
DEFAULT_MIN_MOTION_FRACTION = 0.002
# Frames are measured on a quarter-resolution copy: enough for a share-of-frame estimate, 16x faster.
MEASURE_SHRINK = 4


def load_package_report(path: Path) -> dict[str, Any]:
    report = json.loads(path.read_text(encoding="utf-8"))
    if "player" not in report or "output" not in report:
        raise ValueError(f"{path} is not a build_player.py report (no player/output fields)")
    return report


def find_executable(player: Path, hint: str | None) -> Path:
    """The player's entry point: the report's hint, else the platform layout convention."""
    if hint:
        candidate = player / hint
        if candidate.is_file():
            return candidate
    if os.name == "nt":
        candidates = sorted(player.glob("*.exe"))
    elif host_platform.system() == "Darwin":
        candidates = sorted(player.glob("*.app/Contents/MacOS/*"))
    else:
        candidates = sorted(p for p in player.iterdir() if p.is_file() and p.stat().st_mode & stat.S_IXUSR)
    if len(candidates) == 1:
        return candidates[0]
    raise FileNotFoundError(f"cannot tell which file starts the player in {player}: " + ", ".join(p.name for p in candidates))


def pixels(image: "Image.Image") -> list[tuple[int, int, int]]:
    data = image.tobytes()
    return [(data[i], data[i + 1], data[i + 2]) for i in range(0, len(data), 3)]


def measure(path: Path) -> tuple[int, float, list[tuple[int, int, int]]]:
    """(distinct colours, share of pixels that are not the most common colour, shrunk RGB pixels)."""
    image = Image.open(path).convert("RGB")
    small = image.resize((max(1, image.width // MEASURE_SHRINK), max(1, image.height // MEASURE_SHRINK)))
    values = pixels(small)
    counts = Counter(values)
    subject = 1.0 - counts.most_common(1)[0][1] / len(values)
    return len(counts), subject, values


def changed_fraction(first: list[tuple[int, int, int]], last: list[tuple[int, int, int]]) -> float:
    if len(first) != len(last):
        return 1.0
    return sum(1 for p, q in zip(first, last) if p != q) / len(first)


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--player", type=Path, help="player folder (default: the package report's output)")
    parser.add_argument("--report", type=Path, help="package-report.json of the build to run")
    parser.add_argument("--output", type=Path, help="capture folder (default: <player>/../capture)")
    parser.add_argument("--frames", type=int, default=30)
    parser.add_argument("--fps", type=int, default=30)
    parser.add_argument("--width", type=int, default=1280)
    parser.add_argument("--height", type=int, default=720)
    parser.add_argument("--timeout", type=int, default=DEFAULT_TIMEOUT_SECONDS)
    parser.add_argument("--min-subject-fraction", type=float, default=DEFAULT_MIN_SUBJECT_FRACTION,
                        help="least share of a frame that must differ from its most common colour (default: %(default)s)")
    parser.add_argument("--min-motion-fraction", type=float, default=DEFAULT_MIN_MOTION_FRACTION,
                        help="least share of pixels that must change between first and last frame (default: %(default)s)")
    args = parser.parse_args(argv)
    if args.player is None and args.report is None:
        parser.error("pass --player or --report")
    return args


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    package: dict[str, Any] | None = None
    if args.report is not None:
        try:
            package = load_package_report(args.report.resolve())
        except (OSError, ValueError) as error:
            print(f"[capture_player] FAILED -> {error}")
            return 1
        if args.player is None:
            args.player = Path(package["output"])
    player = args.player.resolve()
    output = (args.output or player.parent / "capture").resolve()
    hint = (package or {}).get("player", {}).get("executableHint")
    report: dict[str, Any] = {
        "schemaVersion": REPORT_SCHEMA,
        "tool": "capture_player.py",
        "player": str(player),
        "output": str(output),
        "success": False,
        "error": None,
    }

    def finish() -> int:
        report_path = output / "capture-report.json"
        output.mkdir(parents=True, exist_ok=True)
        report_path.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        state = "ok" if report["success"] else "FAILED"
        print(f"[capture_player] {state} -> {report_path}")
        return 0 if report["success"] else 1

    if Image is None:
        report["error"] = "Pillow is not installed (pip install pillow)"
        return finish()

    try:
        executable = find_executable(player, hint)
    except (FileNotFoundError, OSError) as error:
        report["error"] = str(error)
        return finish()
    report["executable"] = str(executable)
    output.mkdir(parents=True, exist_ok=True)
    for stale in output.glob("frame-*.png"):
        stale.unlink()
    command = [
        str(executable), "--headless", "--capture-dir", str(output),
        "--capture-frames", str(args.frames), "--capture-fps", str(args.fps),
        "--capture-width", str(args.width), "--capture-height", str(args.height),
    ]
    report["command"] = command
    started = time.monotonic()
    timed_out = False
    with (output / "player.log").open("wb") as handle:
        try:
            completed = subprocess.run(command, cwd=str(player), stdout=handle, stderr=subprocess.STDOUT, timeout=args.timeout)
            exit_code: int | None = completed.returncode
        except subprocess.TimeoutExpired:
            exit_code = None
            timed_out = True
        except OSError as error:
            report["error"] = f"cannot start the player: {error}"
            return finish()
    report.update({"exitCode": exit_code, "timedOut": timed_out, "durationSeconds": round(time.monotonic() - started, 1)})

    frames = sorted(output.glob("frame-*.png"))
    report["frames"] = {"requested": args.frames, "written": len(frames)}
    capture_json = output / "capture.json"
    if capture_json.is_file():
        written = json.loads(capture_json.read_text(encoding="utf-8"))
        written.pop("frameHashes", None)
        report["capture"] = written
    if timed_out:
        report["error"] = f"player did not finish within {args.timeout}s"
    elif exit_code != 0:
        report["error"] = f"player exited with code {exit_code}"
    elif len(frames) != args.frames or len(frames) < 2:
        report["error"] = f"expected {args.frames} frames, found {len(frames)}"
    if report["error"]:
        return finish()

    # Frame 0 is written before the first render (black); every frame after it must show the subject.
    shown = frames[1:]
    if len(shown) < 2:
        report["error"] = "fewer than two rendered frames to measure"
        return finish()
    measured = [measure(path) for path in shown]
    subject_min = min(subject for _, subject, _ in measured)
    motion = changed_fraction(measured[0][2], measured[-1][2])
    checks = {
        "subjectFractionMin": round(subject_min, 4),
        "subjectFractionThreshold": args.min_subject_fraction,
        "motionFraction": round(motion, 4),
        "motionFractionThreshold": args.min_motion_fraction,
        "distinctColoursMin": min(colours for colours, _, _ in measured),
        "firstMeasuredFrame": shown[0].name,
        "lastFrame": shown[-1].name,
    }
    report["checks"] = checks
    if subject_min < args.min_subject_fraction:
        report["error"] = f"frames look blank: at most {subject_min:.1%} of a frame differs from its background"
    elif motion < args.min_motion_fraction:
        report["error"] = f"picture does not change: only {motion:.2%} of pixels differ between first and last frame"
    if report["error"]:
        return finish()
    report["success"] = True
    return finish()


if __name__ == "__main__":
    sys.exit(main())
