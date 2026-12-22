#!/usr/bin/env python3
"""Validate the XEngine Alpha/Beta/Final/Release tag and editor version fields.

Version stage rules:
  - aN: Alpha (prerelease, preview channel)
  - bN: Beta (prerelease, preview channel)
  - fN: Final (stable release, latest channel)
  - bare X.Y.Z: Release (stable release, compatible form)

The release workflow uses this script as its single format gate.  It deliberately
does not accept generic prerelease labels such as rc, preview, or -prerelease for
new releases; old manifests remain readable by XHub separately.
"""
from __future__ import annotations

import argparse
import json
import re
import sys
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from pathlib import Path


TAG_RE = re.compile(r"^v(?P<core>[0-9]+\.[0-9]+\.[0-9]+)(?P<stage>[abf])?(?P<sequence>[1-9][0-9]*)?$")
CANONICAL_RE = re.compile(r"^(?P<core>[0-9]+\.[0-9]+\.[0-9]+)(?:-(?P<stage>[abf])(?P<sequence>[1-9][0-9]*))?$")
DISPLAY_RE = re.compile(r"^V(?P<core>[0-9]+\.[0-9]+\.[0-9]+)(?P<stage>[abf])?(?P<sequence>[1-9][0-9]*)?$")


@dataclass(frozen=True)
class ReleaseVersion:
    core: str
    stage: str
    sequence: int | None

    @property
    def has_stage(self) -> bool:
        return self.stage in {"a", "b", "f"}

    @property
    def prerelease(self) -> bool:
        return self.stage in {"a", "b"}

    @property
    def stage_name(self) -> str:
        return {"a": "alpha", "b": "beta", "f": "final", "": "release"}[self.stage]

    @property
    def canonical(self) -> str:
        return f"{self.core}-{self.stage}{self.sequence}" if self.has_stage else self.core

    @property
    def display(self) -> str:
        return f"V{self.core}{self.stage}{self.sequence}" if self.has_stage else f"V{self.core}"


def _from_match(match: re.Match[str]) -> ReleaseVersion:
    stage = match.group("stage") or ""
    sequence_text = match.group("sequence")
    sequence = int(sequence_text) if sequence_text is not None else None
    if stage and sequence is None:
        raise ValueError("Alpha/Beta/Final versions require a positive sequence number")
    if not stage and sequence is not None:
        raise ValueError("bare release versions cannot carry a sequence number")
    return ReleaseVersion(match.group("core"), stage, sequence)


def parse_tag(tag: str) -> ReleaseVersion:
    match = TAG_RE.fullmatch(tag.strip())
    if not match:
        raise ValueError(
            f"invalid tag {tag!r}; expected vX.Y.Z, vX.Y.ZaN, vX.Y.ZbN, or vX.Y.ZfN"
        )
    return _from_match(match)


def parse_canonical(value: str) -> ReleaseVersion:
    match = CANONICAL_RE.fullmatch(value.strip())
    if not match:
        raise ValueError(
            f"invalid Version {value!r}; expected X.Y.Z, X.Y.Z-aN, X.Y.Z-bN, or X.Y.Z-fN"
        )
    return _from_match(match)


def parse_display(value: str) -> ReleaseVersion:
    match = DISPLAY_RE.fullmatch(value.strip())
    if not match:
        raise ValueError(
            f"invalid InformationalVersion {value!r}; expected VX.Y.Z, VX.Y.ZaN, VX.Y.ZbN, or VX.Y.ZfN"
        )
    return _from_match(match)


def validate_values(tag: str, canonical: str, display: str) -> dict[str, object]:
    tag_version = parse_tag(tag)
    canonical_version = parse_canonical(canonical)
    display_version = parse_display(display)
    expected = (tag_version.core, tag_version.stage, tag_version.sequence)
    for label, value in (("Version", canonical_version), ("InformationalVersion", display_version)):
        actual = (value.core, value.stage, value.sequence)
        if actual != expected:
            raise ValueError(
                f"{label} {value.canonical if label == 'Version' else value.display!r} "
                f"does not match tag {tag!r}"
            )
    return {
        "version": tag_version.canonical,
        "canonical": tag_version.canonical,
        "display": tag_version.display,
        "stage": tag_version.stage_name,
        "prerelease": "true" if tag_version.prerelease else "false",
        "sequence": tag_version.sequence or "",
    }


def read_project_versions(path: Path) -> tuple[str, str]:
    root = ET.parse(path).getroot()
    values: dict[str, str] = {}
    for element in root.iter():
        name = element.tag.rsplit("}", 1)[-1]
        if name in {"Version", "InformationalVersion"} and name not in values:
            values[name] = (element.text or "").strip()
    try:
        return values["Version"], values["InformationalVersion"]
    except KeyError as exc:
        raise ValueError(f"missing {exc.args[0]} in {path}") from exc


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--tag", required=True)
    parser.add_argument("--editor-csproj", type=Path, required=True)
    parser.add_argument("--github-output", type=Path)
    args = parser.parse_args(argv)
    try:
        canonical, display = read_project_versions(args.editor_csproj)
        result = validate_values(args.tag, canonical, display)
    except (OSError, ET.ParseError, ValueError) as exc:
        print(f"release version validation failed: {exc}", file=sys.stderr)
        return 2

    if args.github_output:
        with args.github_output.open("a", encoding="utf-8") as stream:
            for key, value in result.items():
                stream.write(f"{key}={value}\n")
    print(json.dumps(result, sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
