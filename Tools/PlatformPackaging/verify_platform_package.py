#!/usr/bin/env python3
"""
Check packaging reports against the artifacts each platform must produce.

Reads the `package-report.json` files written by `build_player.py`, resolves the effective target
from the report and applies per-target "must exist" checks inside the player folder. Exit code 0
when every report passes; each failed check names the missing path.

Usage:
  py Tools/PlatformPackaging/verify_platform_package.py Build/PlatformPackaging/Windows/package-report.json
  py Tools/PlatformPackaging/verify_platform_package.py --root Build/PlatformPackaging
  py Tools/PlatformPackaging/verify_platform_package.py --root Build/PlatformPackaging --json
"""

from __future__ import annotations

import argparse
import json
import sys
import zipfile
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Callable


REPORT_NAME = "package-report.json"

# `--platform` ids the editor accepts map onto one pipeline; mini-game ids are web sub-targets.
MINI_GAME_IDS = {
    "wechat": 1, "douyin": 2, "alipay": 3, "baidu": 4, "taobao": 5, "kuaishou": 6, "qq": 7,
    "wechat-miniprogram": 8, "xiaomi": 9, "oppo": 10, "vivo": 11, "huawei": 12, "honor": 13,
}
DESKTOP_PLATFORMS = {0: "windows", 1: "linux", 2: "macos"}
# Output folder of each mini-game sub-target inside xengine-web-player/ (the others follow the registry).
MINI_GAME_DIRS = {1: "wechat", 2: "douyin"}
PIPELINE_ALIASES = {"desktop": "xengine.desktop", "android": "xengine.android", "ios": "xengine.ios",
                    "harmonyos": "xengine.harmonyos", "web": "xengine.web"}


@dataclass
class Target:
    pipeline: str
    label: str
    desktop: int | None = None
    web_sub_target: int | None = None
    web_output_mode: int | None = None
    android_output: int | None = None
    harmonyos_output: int | None = None
    android_runtime: int | None = None


@dataclass
class Check:
    name: str
    passed: bool
    detail: str = ""


@dataclass
class ReportResult:
    path: Path
    target: str
    built: bool
    checks: list[Check] = field(default_factory=list)
    error: str | None = None

    @property
    def ok(self) -> bool:
        return self.built and self.error is None and all(check.passed for check in self.checks)

    @property
    def failed(self) -> list[Check]:
        return [check for check in self.checks if not check.passed]


def resolve_target(report: dict[str, Any]) -> Target:
    target = report.get("target") or {}
    pipeline = target.get("pipeline") or report.get("platform") or ""
    profile_settings_present = bool(target.get("profileName"))
    sub_target = web_mode = None
    if pipeline in MINI_GAME_IDS:
        sub_target = MINI_GAME_IDS[pipeline]
        pipeline = "xengine.web"
    else:
        pipeline = PIPELINE_ALIASES.get(pipeline, pipeline)
    label = target.get("profileName") or report.get("buildProfile") or report.get("platform") or pipeline
    android_output = harmonyos_output = android_runtime = None
    desktop = None
    if profile_settings_present or "Platform" in target:
        desktop = target.get("Platform")
        sub_target = target.get("SubTarget", sub_target)
        web_mode = target.get("OutputMode") if pipeline == "xengine.web" else None
        android_output = target.get("OutputMode") if pipeline == "xengine.android" else None
        android_runtime = target.get("RuntimeBackend") if pipeline == "xengine.android" else None
        harmonyos_output = target.get("OutputMode") if pipeline == "xengine.harmonyos" else None
    if pipeline == "xengine.web" and sub_target is None:
        sub_target = 0
    if pipeline == "xengine.desktop" and desktop is None:
        desktop = host_desktop_platform()
    return Target(pipeline, label, desktop, sub_target, web_mode, android_output, harmonyos_output, android_runtime)


def host_desktop_platform() -> int:
    import platform

    system = platform.system()
    return 2 if system == "Darwin" else 1 if system == "Linux" else 0


def find(output: Path, pattern: str) -> list[Path]:
    return sorted(p for p in output.glob(pattern) if p.is_file())


def require(name: str, matches: list[Path], output: Path, note: str = "") -> Check:
    if matches:
        return Check(name, True, f"{len(matches)} match(es)" + (f", {note}" if note else ""))
    return Check(name, False, f"no {name} under {output}")


def check_zip_entries(name: str, archive: Path, required: tuple[str, ...]) -> Check:
    try:
        with zipfile.ZipFile(archive) as bundle:
            entries = set(bundle.namelist())
    except (OSError, zipfile.BadZipFile) as error:
        return Check(name, False, f"{archive.name} is not a readable zip: {error}")
    missing = [entry for entry in required if not any(e == entry or e.startswith(entry) for e in entries)]
    if missing:
        return Check(name, False, f"{archive.name} lacks {', '.join(missing)}")
    return Check(name, True, f"{archive.name} has {len(entries)} entries")


def checks_for(target: Target, report: dict[str, Any], output: Path) -> list[Check]:
    """The artifacts this target must produce, as checks relative to the player folder."""
    name = report.get("projectName") or "Game"
    result: list[Check] = []
    if target.pipeline == "xengine.desktop":
        relative = {0: f"{name}.exe", 1: name, 2: f"{name}.app/Contents/MacOS/{name}"}[target.desktop]
        result.append(require(f"{DESKTOP_PLATFORMS[target.desktop]} player executable", find(output, relative), output))
        if report.get("target", {}).get("RuntimeBackend", 0) == 0:
            result.append(require(".runtimeconfig.json (CoreCLR player)", find(output, "*.runtimeconfig.json"), output))
    elif target.pipeline == "xengine.web":
        # Both output modes start from the same relocatable player project under xengine-web-player/.
        result.append(require("player project manifest (xengine-web-project.json)", find(output, "**/xengine-web-project.json"), output))
        result.append(require("player sources (Player/wwwroot/index.html)", find(output, "**/Player/wwwroot/index.html"), output))
        mini_game_dir = MINI_GAME_DIRS.get(target.web_sub_target or 0)
        if target.web_output_mode == 0:
            # ExportProject: generated sources only, no dotnet publish.
            if mini_game_dir:
                result.append(require(f"{mini_game_dir} mini-game project (game.json)", find(output, f"**/{mini_game_dir}/game.json"), output))
                result.append(require(f"{mini_game_dir} IDE project (project.config.json)", find(output, f"**/{mini_game_dir}/project.config.json"), output))
            else:
                result.append(require("mini-game project (game.json)", find(output, "**/game.json"), output))
        else:
            # BuildAndPreview: dotnet publish into publish/wwwroot, then the mini-game package copies the payload.
            result.append(require("published wwwroot/index.html", find(output, "**/wwwroot/index.html"), output))
            result.append(require("managed .wasm payload", find(output, "**/wwwroot/_framework/*.wasm"), output))
            if mini_game_dir:
                result.append(require(f"{mini_game_dir} package (game.json)", find(output, f"**/{mini_game_dir}/game.json"), output))
                result.append(require(f"{mini_game_dir} wasm payload", find(output, f"**/{mini_game_dir}/wasm/dotnet.native.wasm*"), output))
    elif target.pipeline == "xengine.android":
        if target.android_output == 1:
            apks = find(output, "**/*.apk")
            result.append(require("APK", apks, output))
            for apk in apks:
                # arm64-v8a is the ABI the reference profiles build; the .so entries are the runtime + native libs.
                required = ["AndroidManifest.xml", "classes.dex", "lib/arm64-v8a/"]
                result.append(check_zip_entries(f"{apk.name} structure", apk, tuple(required)))
        elif target.android_output == 2:
            aabs = find(output, "**/*.aab")
            result.append(require("AAB", aabs, output))
            for aab in aabs:
                result.append(check_zip_entries(f"{aab.name} structure", aab, ("base/manifest/AndroidManifest.xml", "base/dex/classes.dex")))
        else:
            result.append(require("Gradle project", find(output, "**/build.gradle*"), output))
    elif target.pipeline == "xengine.ios":
        result.append(require(".app bundle with Info.plist", find(output, f"**/{name}.app/Info.plist"), output))
    elif target.pipeline == "xengine.harmonyos":
        if target.harmonyos_output == 1:
            result.append(require("HAP", find(output, "**/*.hap"), output))
        elif target.harmonyos_output == 2:
            result.append(require(".app package", [p for p in find(output, "**/*.app")], output))
        else:
            result.append(require("Stage project build-profile.json5", find(output, "**/build-profile.json5"), output))
            result.append(require("entry module", [p for p in output.glob("**/entry/src/main/module.json5")], output))
    else:
        result.append(Check(f"known pipeline (got '{target.pipeline}')", False, "no artifact checks are defined for it"))
    return result


def verify_report(path: Path) -> ReportResult:
    try:
        report = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        return ReportResult(path, "?", False, error=f"cannot read report: {error}")
    target = resolve_target(report)
    if not report.get("success"):
        return ReportResult(path, target.label, False, error=report.get("error") or "build did not succeed")
    output = Path(report.get("output", ""))
    if not output.is_dir():
        return ReportResult(path, target.label, True, error=f"player folder is missing: {output}")
    return ReportResult(path, target.label, True, checks=checks_for(target, report, output))


def collect_reports(root: Path) -> list[Path]:
    if root.is_file():
        return [root]
    return sorted(p for p in root.rglob(REPORT_NAME) if "player" not in p.relative_to(root).parts[:-1])


def format_result(result: ReportResult) -> str:
    if result.error:
        return f"[verify] FAIL {result.target}: {result.error}"
    lines = [f"[verify] {'PASS' if result.ok else 'FAIL'} {result.target}"]
    for check in result.checks:
        lines.append(f"    {'ok  ' if check.passed else 'MISS'} {check.name}: {check.detail}")
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("reports", nargs="*", type=Path, help="package-report.json files")
    parser.add_argument("--root", type=Path, action="append", default=[], help="folder to search for reports (repeatable)")
    parser.add_argument("--json", action="store_true", help="print machine-readable results")
    args = parser.parse_args(argv)
    paths: list[Path] = list(args.reports)
    for root in args.root:
        paths += collect_reports(root)
    if not paths:
        parser.error("give report files or --root <folder>")
    results = [verify_report(path) for path in paths]
    if args.json:
        print(json.dumps([
            {"report": str(r.path), "target": r.target, "ok": r.ok, "error": r.error,
             "checks": [{"name": c.name, "passed": c.passed, "detail": c.detail} for c in r.checks]}
            for r in results
        ], indent=2))
    else:
        for result in results:
            print(format_result(result))
    failed = [r for r in results if not r.ok]
    print(f"[verify] {len(results) - len(failed)}/{len(results)} report(s) passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
