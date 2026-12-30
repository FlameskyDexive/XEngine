#!/usr/bin/env python3
"""
Headless player-packaging driver: one invocation builds one platform of a game project.

Wraps `dotnet XEngine.Editor.dll --buildmode <project> -o <out> [--build-profile T | --platform ID]`,
keeps the editor's progress stream in a log file instead of memory, inventories the player folder and
writes a `package-report.json` next to it. The report is what `verify_platform_package.py` checks
and `summarize.py` tabulates, so CI jobs only have to run this script and look at its exit code.

Usage:
  py Tools/PlatformPackaging/build_player.py --build-profile Windows
  py Tools/PlatformPackaging/build_player.py --platform wechat --zip
  python3 Tools/PlatformPackaging/build_player.py --platform desktop --output out/player --report out/r.json

The editor DLL comes from --editor, then $XENGINE_EDITOR_DLL, then the newest build under
Build/Editor, then the lookup the mini-game smoke test uses.
"""

from __future__ import annotations

import argparse
import base64
import datetime as dt
import hashlib
import importlib.util
import json
import os
import platform as host_platform
import re
import shutil
import subprocess
import sys
import time
import zipfile
from pathlib import Path
from typing import Any


REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_PROJECT = REPO_ROOT / "Tools" / "PlatformPackaging" / "ReferenceGame"
REPORT_SCHEMA = 1
LOG_TAIL_BYTES = 8 * 1024
ENGINE_LOG_ERRORS = 20
DEFAULT_TIMEOUT_SECONDS = 90 * 60

# Numeric Echo suffixes (`1L`, `2F`, `0B`, `4294967295U`) are not strict JSON; strip them before
# parsing a .buildprofile.
_NUMERIC_SUFFIX = re.compile(r"(\d+(?:\.\d+)?)[A-Z](?=\s*[,}\]\r\n])")


def load_minigame_helpers():
    """Import `Tools/MiniGameSmokeTest/verify_minigame_build.py` for its editor lookup."""
    source = REPO_ROOT / "Tools" / "MiniGameSmokeTest" / "verify_minigame_build.py"
    spec = importlib.util.spec_from_file_location("xengine_minigame_verify", source)
    if spec is None or spec.loader is None:
        raise ImportError(f"Cannot import {source}")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def newest_repo_editor() -> Path | None:
    """The most recently written editor build under Build/Editor, whatever its configuration.

    The mini-game smoke test's lookup prefers Debug; a packaging run should drive the build that
    was produced last, otherwise a stale editor silently decides what gets packaged."""
    builds = [path for path in (REPO_ROOT / "Build" / "Editor").glob("*/net*/XEngine.Editor.dll") if path.is_file()]
    if not builds:
        return None
    return max(builds, key=lambda path: path.stat().st_mtime)


def resolve_editor(explicit: str | None) -> Path:
    if explicit:
        path = Path(explicit).resolve()
        if not path.is_file():
            raise FileNotFoundError(f"--editor points to a missing file: {path}")
        return path
    from_env = os.environ.get("XENGINE_EDITOR_DLL")
    if from_env:
        path = Path(from_env).resolve()
        if not path.is_file():
            raise FileNotFoundError(f"$XENGINE_EDITOR_DLL points to a missing file: {path}")
        return path
    newest = newest_repo_editor()
    if newest is not None:
        return newest
    return load_minigame_helpers().find_editor_dll()


def read_build_profile(project: Path, token: str) -> dict[str, Any] | None:
    """Resolve a profile token (name or project-relative path) to its parsed `.buildprofile`."""
    candidates = [project / token] if token.endswith(".buildprofile") else []
    folder = project / "Assets" / "Settings" / "BuildProfiles"
    candidates.append(folder / f"{token}.buildprofile")
    for path in candidates:
        if path.is_file():
            text = _NUMERIC_SUFFIX.sub(r"\1", path.read_text(encoding="utf-8-sig"))
            return json.loads(text)
    return None


def describe_target(args: argparse.Namespace, project: Path) -> dict[str, Any]:
    """The effective build target: read from the profile, then corrected for a CLI override."""
    target: dict[str, Any] = {"pipeline": args.platform or "", "profile": args.build_profile or ""}
    if not args.build_profile:
        return target
    profile = read_build_profile(project, args.build_profile)
    if profile is None:
        return target
    settings = profile.get("PlatformSettings") or {}
    target["pipeline"] = profile.get("PipelineId") or target["pipeline"]
    target["profileName"] = profile.get("Name")
    for key in ("Platform", "SubTarget", "OutputMode", "RuntimeBackend"):
        if key in settings:
            target[key] = settings[key]
    if args.output_mode:
        # The override changes what the editor produces, so the report must say so.
        target["OutputMode"] = int(OUTPUT_MODE_VALUES[target["pipeline"]][args.output_mode])
        target["outputModeOverride"] = args.output_mode
    return target


# `--output-mode export` maps onto the editor's per-pipeline switch; the numbers are the profile
# enums as Echo serialises them (ExportProject=0, then the package formats).
OUTPUT_MODE_ARGS = {"xengine.web": "--web-output-mode", "xengine.harmonyos": "--harmonyos-output"}
OUTPUT_MODE_VALUES = {
    "xengine.web": {"export": "0", "package": "1"},
    "xengine.harmonyos": {"export": "0", "hap": "1", "app": "2"},
}


def sha256_of(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def summarize_engine_log(path: Path) -> dict[str, Any] | None:
    """Error lines of the run's persistent editor log (`<project>/Logs/Editor.log`), if it was written.

    The editor's progress stream only carries pipeline messages; the reason behind a failed build
    (which shader did not compile, which asset failed to load) is logged at error level here."""
    if not path.is_file():
        return None
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    errors = [line for line in lines if " [error] " in line.lower()]
    return {"path": str(path), "lineCount": len(lines), "errorCount": len(errors), "errors": errors[:ENGINE_LOG_ERRORS]}


# In --buildmode the editor also prints its build-status records to stdout as base64 Echo JSON;
# the last error record carries the pipeline's own failure message.
_RECORD_LINE = re.compile(r"^ew0K[A-Za-z0-9+/=]*\s*$")


def decode_progress_records(log_text: str) -> list[tuple[int, str]]:
    """(severity, message) of every base64 build-status record in the editor's stdout.

    Severity follows LogSeverity: 0 verbose … 2 warning, 8 error (Echo writes integers with a type suffix)."""
    records: list[tuple[int, str]] = []
    for line in log_text.splitlines():
        line = line.strip()
        if not _RECORD_LINE.match(line):
            continue
        try:
            text = _NUMERIC_SUFFIX.sub(r"\1", base64.b64decode(line + "=" * (-len(line) % 4)).decode("utf-8", errors="replace"))
            record = json.loads(text)
        except (ValueError, UnicodeDecodeError):
            continue
        message = record.get("Message")
        if isinstance(message, str):
            records.append((int(record.get("Severity") or 0), message))
    return records


def inventory(output: Path, project_name: str) -> dict[str, Any]:
    files = [p for p in output.rglob("*") if p.is_file()]
    total = sum(p.stat().st_size for p in files)
    top_level: list[dict[str, Any]] = []
    for entry in sorted(output.iterdir(), key=lambda p: p.name.lower()):
        if entry.is_dir():
            size = sum(p.stat().st_size for p in entry.rglob("*") if p.is_file())
            top_level.append({"name": entry.name + "/", "bytes": size})
        else:
            top_level.append({"name": entry.name, "bytes": entry.stat().st_size})
    largest = sorted(files, key=lambda p: p.stat().st_size, reverse=True)[:5]
    return {
        "executableHint": executable_hint(output, project_name),
        "fileCount": len(files),
        "totalBytes": total,
        "topLevel": top_level,
        "largestFiles": [
            {"path": p.relative_to(output).as_posix(), "bytes": p.stat().st_size} for p in largest
        ],
    }


def executable_hint(output: Path, project_name: str) -> str | None:
    """The player entry point for the host desktop platform, when the layout has one."""
    if os.name == "nt":
        candidate = output / f"{project_name}.exe"
    elif host_platform.system() == "Darwin":
        candidate = output / f"{project_name}.app" / "Contents" / "MacOS" / project_name
    else:
        candidate = output / project_name
    return candidate.relative_to(output).as_posix() if candidate.is_file() else None


def write_archive(output: Path, archive: Path) -> dict[str, Any]:
    if archive.exists():
        archive.unlink()
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as bundle:
        for path in sorted(output.rglob("*")):
            if path.is_file():
                bundle.write(path, path.relative_to(output).as_posix())
    return {
        "path": str(archive),
        "name": archive.name,
        "bytes": archive.stat().st_size,
        "sha256": sha256_of(archive),
    }


def run_build(editor: Path, args: argparse.Namespace, project: Path, output: Path, log: Path) -> dict[str, Any]:
    command = ["dotnet", str(editor), "--buildmode", str(project), "-o", str(output)]
    if args.build_profile:
        command += ["--build-profile", args.build_profile]
    if args.platform:
        command += ["--platform", args.platform]
    if args.output_mode:
        command += [args.output_mode_arg, args.output_mode]
    for extra in args.arg or []:
        command.append(extra)
    started = time.monotonic()
    timed_out = False
    with log.open("wb") as handle:
        try:
            completed = subprocess.run(command, cwd=str(REPO_ROOT), stdout=handle, stderr=subprocess.STDOUT, timeout=args.timeout)
            exit_code: int | None = completed.returncode
        except subprocess.TimeoutExpired:
            exit_code = None
            timed_out = True
    tail = log.read_bytes()[-LOG_TAIL_BYTES:].decode("utf-8", errors="replace") if log.is_file() else ""
    return {
        "command": command,
        "exitCode": exit_code,
        "timedOut": timed_out,
        "durationSeconds": round(time.monotonic() - started, 1),
        "logTail": tail,
    }


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--project", type=Path, default=DEFAULT_PROJECT, help="game project to build (default: the packaging reference project)")
    parser.add_argument("--platform", help="pipeline id passed to the editor: desktop, android, ios, harmonyos, web, wechat, douyin, ...")
    parser.add_argument("--build-profile", help=".buildprofile asset (name or project-relative path)")
    parser.add_argument("--output", type=Path, help="player output folder (default: Build/PlatformPackaging/<key>/player)")
    parser.add_argument("--report", type=Path, help="report path (default: next to the output folder)")
    parser.add_argument("--editor", help="XEngine.Editor.dll to drive (default: $XENGINE_EDITOR_DLL, then the repo lookup)")
    parser.add_argument("--timeout", type=int, default=DEFAULT_TIMEOUT_SECONDS, help="build timeout in seconds (default: %(default)s)")
    parser.add_argument("--clean", action="store_true", help="delete the output folder first when it already has content")
    parser.add_argument("--zip", action="store_true", help="also pack the player folder into <archive> and record its SHA-256")
    parser.add_argument("--zip-name", help="archive file name without extension (default: <project>-<key>)")
    parser.add_argument("--arg", action="append", help="extra editor argument, repeatable (e.g. --arg=--graphics-backends --arg=vulkan)")
    parser.add_argument("--output-mode", choices=sorted({mode for values in OUTPUT_MODE_VALUES.values() for mode in values}),
                        help="override the profile's output mode (web: export|package, harmonyos: export|hap|app)")
    args = parser.parse_args(argv)
    if not args.platform and not args.build_profile:
        parser.error("pass --platform and/or --build-profile")
    args.project = args.project.resolve()
    if not (args.project / "Assets").is_dir():
        parser.error(f"--project is not an XEngine project (no Assets/): {args.project}")
    args.output_mode_arg = ""
    if args.output_mode:
        if not args.build_profile:
            parser.error("--output-mode needs --build-profile: the editor's switch depends on the pipeline")
        pipeline = (read_build_profile(args.project, args.build_profile) or {}).get("PipelineId") or ""
        if pipeline not in OUTPUT_MODE_VALUES or args.output_mode not in OUTPUT_MODE_VALUES[pipeline]:
            parser.error(f"--output-mode {args.output_mode} is not valid for pipeline '{pipeline}'")
        args.output_mode_arg = OUTPUT_MODE_ARGS[pipeline]
    args.key = re.sub(r"[^A-Za-z0-9._-]+", "-", args.build_profile or args.platform)
    base = REPO_ROOT / "Build" / "PlatformPackaging" / args.key
    args.output = (args.output or base / "player").resolve()
    args.report = (args.report or base / "package-report.json").resolve()
    args.log = args.report.with_suffix(".log")
    return args


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    started_utc = dt.datetime.now(dt.timezone.utc).replace(microsecond=0)
    project_name = args.project.name
    report: dict[str, Any] = {
        "schemaVersion": REPORT_SCHEMA,
        "tool": "build_player.py",
        "startedUtc": started_utc.isoformat(),
        "host": {"os": host_platform.system(), "release": host_platform.release(), "machine": host_platform.machine()},
        "project": str(args.project),
        "projectName": project_name,
        "platform": args.platform,
        "buildProfile": args.build_profile,
        "target": describe_target(args, args.project),
        "output": str(args.output),
        "log": str(args.log),
        "success": False,
        "error": None,
    }

    def finish() -> int:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        state = "ok" if report["success"] else "FAILED"
        print(f"[build_player] {state} {report['target'].get('pipeline') or args.platform} in {report.get('durationSeconds', 0)}s -> {args.report}")
        return 0 if report["success"] else 1

    try:
        editor = resolve_editor(args.editor)
    except (FileNotFoundError, ImportError) as error:
        report["error"] = str(error)
        return finish()
    report["editor"] = str(editor)
    report["editorWrittenUtc"] = dt.datetime.fromtimestamp(editor.stat().st_mtime, dt.timezone.utc).replace(microsecond=0).isoformat()

    if args.output.exists() and any(args.output.iterdir()):
        if not args.clean:
            report["error"] = f"output folder is not empty: {args.output} (pass --clean to replace it)"
            return finish()
        shutil.rmtree(args.output)
    args.output.mkdir(parents=True, exist_ok=True)
    args.log.parent.mkdir(parents=True, exist_ok=True)

    try:
        run = run_build(editor, args, args.project, args.output, args.log)
    except OSError as error:
        report["error"] = f"cannot start the editor: {error}"
        return finish()
    report.update(run)
    log_text = args.log.read_text(encoding="utf-8", errors="replace") if args.log.is_file() else ""
    records = decode_progress_records(log_text)
    editor_errors = [message for severity, message in records if severity >= 8]
    report["editorMessages"] = {
        "recordCount": len(records),
        "errorCount": len(editor_errors),
        "lastError": editor_errors[-1][:ENGINE_LOG_ERRORS * 100] if editor_errors else None,
    }
    report["engineLog"] = summarize_engine_log(args.project / "Logs" / "Editor.log")
    if run["timedOut"]:
        report["error"] = f"build timed out after {args.timeout}s"
    elif run["exitCode"] != 0:
        reason = editor_errors[-1].strip().splitlines()[0] if editor_errors else ""
        report["error"] = f"editor exited with code {run['exitCode']}" + (f": {reason[:300]}" if reason else "")
    if report["error"]:
        return finish()

    report["player"] = inventory(args.output, project_name)
    if report["player"]["fileCount"] == 0:
        report["error"] = "the editor reported success but the output folder is empty"
        return finish()
    if args.zip:
        name = args.zip_name or f"{project_name}-{args.key}"
        report["archive"] = write_archive(args.output, args.report.parent / f"{name}.zip")
    report["success"] = True
    return finish()


if __name__ == "__main__":
    sys.exit(main())
