#!/usr/bin/env python3
"""
Self-test for plan_targets.py, centered on the handoff to the packaging workflow.

The `plan` job of .github/workflows/packaging.yml runs plan_targets.py with --github-output and the
`package` job evaluates `strategy.matrix: ${{ fromJson(needs.plan.outputs.matrix) }}`. Two things
have to hold for that, and both failed silently on the first real runs (no matrix job was created):
the value has to be JSON, not a Python repr, and it has to be an object ({"include": [...]}), not a
bare list, because strategy.matrix rejects a sequence. The file is parsed exactly the way Actions
exposes it.

Run: py Tools/PlatformPackaging/test_plan_targets.py
"""

from __future__ import annotations

import contextlib
import io
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import plan_targets  # noqa: E402

PUBLIC_REPO = plan_targets.PUBLIC_REPO
ALL_KEYS = [key for key, target in plan_targets.TARGETS.items() if target["available"]]


def read_github_output(path: str) -> dict[str, str]:
    """One NAME=VALUE per line, as Actions turns $GITHUB_OUTPUT into step outputs."""
    values: dict[str, str] = {}
    for line in Path(path).read_text(encoding="utf-8").splitlines():
        name, separator, value = line.partition("=")
        if separator:
            values[name] = value
    return values


def entries(outputs: dict[str, str]) -> list[dict]:
    """What `strategy.matrix: ${{ fromJson(outputs.matrix) }}` accepts: an object with `include`."""
    matrix = json.loads(outputs["matrix"])  # fromJson(): a Python repr would already fail here
    if not isinstance(matrix, dict):
        raise AssertionError(f"strategy.matrix takes an object, got {type(matrix).__name__}")
    return matrix["include"]


class PlanTargetsTests(unittest.TestCase):
    def plan(self, event: str, targets: str = "all", upload: str = "false", repository: str = PUBLIC_REPO) -> tuple[dict[str, str], dict]:
        """Run the script the way the workflow does; return (step outputs, stdout JSON)."""
        handle, path = tempfile.mkstemp(prefix="github-output-")
        os.close(handle)
        stdout = io.StringIO()
        try:
            with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(io.StringIO()):
                plan_targets.main(["--event", event, "--targets", targets, "--upload", upload,
                                   "--repository", repository, "--github-output", path])
            outputs = read_github_output(path)
        finally:
            os.unlink(path)
        return outputs, json.loads(stdout.getvalue())

    def test_github_output_matrix_is_what_strategy_matrix_takes(self) -> None:
        for event in ("push", "pull_request", "workflow_dispatch", "schedule"):
            with self.subTest(event=event):
                outputs, result = self.plan(event, upload="true")
                matrix = entries(outputs)
                self.assertEqual(matrix, result["matrix"])
                self.assertEqual(set(json.loads(outputs["matrix"])), {"include"})
                self.assertEqual(outputs["keys"], result["keys"])
                self.assertEqual(outputs["keys"].split(","), [entry["key"] for entry in matrix])
                self.assertEqual(set(outputs), {"matrix", "keys", "upload"})
                for entry in matrix:
                    self.assertIsInstance(entry["key"], str)
                    self.assertIsInstance(entry["workload"], str)
                    self.assertIsInstance(entry["runner"], str)
                    self.assertIsInstance(entry["profile"], str)
                    self.assertIsInstance(entry["timeout"], int)
                    self.assertIsInstance(entry["capture"], bool)
                    self.assertIsInstance(entry["toolchain"], str)
                    self.assertIsInstance(entry["smoke_target"], str)
                    self.assertIsInstance(entry["output_mode"], str)

    def test_push_and_pull_request_build_the_cheap_subset_without_upload(self) -> None:
        for event in ("push", "pull_request"):
            with self.subTest(event=event):
                outputs, _ = self.plan(event, upload="true")
                self.assertEqual([entry["key"] for entry in entries(outputs)], list(plan_targets.CHEAP_SUBSET))
                self.assertEqual(outputs["upload"], "false")

    def test_dispatch_all_and_a_subset(self) -> None:
        outputs, _ = self.plan("workflow_dispatch", targets="all", upload="false")
        self.assertEqual([entry["key"] for entry in entries(outputs)], ALL_KEYS)
        self.assertEqual(outputs["upload"], "false")
        outputs, _ = self.plan("workflow_dispatch", targets="web, desktop-linux, web", upload="true")
        self.assertEqual([entry["key"] for entry in entries(outputs)], ["web", "desktop-linux"])
        self.assertEqual(outputs["upload"], "true")

    def test_schedule_builds_everything_and_uploads(self) -> None:
        outputs, result = self.plan("schedule", repository=PUBLIC_REPO)
        self.assertEqual([entry["key"] for entry in entries(outputs)], ALL_KEYS)
        self.assertEqual(outputs["upload"], "true")
        self.assertFalse(any("another repository" in note for note in result["notes"]))
        _, elsewhere = self.plan("schedule", repository="someone/else")
        self.assertTrue(any("another repository" in note for note in elsewhere["notes"]))

    def test_stdout_stays_json_when_notices_are_emitted(self) -> None:
        _, result = self.plan("push")
        self.assertEqual(result["event"], "push")
        self.assertTrue(result["notes"])

    def test_workloads_follow_the_platform(self) -> None:
        outputs, _ = self.plan("workflow_dispatch")
        workloads = {entry["key"]: entry["workload"] for entry in entries(outputs)}
        self.assertEqual(workloads["web"], "wasm-tools")
        self.assertEqual(workloads["ios"], "ios")
        self.assertEqual([key for key, value in workloads.items() if value and key not in ("web", "ios")], [])

    def test_unknown_targets_fail_before_anything_is_written(self) -> None:
        with self.assertRaises(SystemExit):
            self.plan("workflow_dispatch", targets="minigame")
        outputs_path = Path(tempfile.gettempdir()) / "plan-targets-selftest-absent"
        outputs_path.unlink(missing_ok=True)
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            plan_targets.main(["--event", "workflow_dispatch", "--targets", "ios-simulator", "--github-output", str(outputs_path)])
        self.assertFalse(outputs_path.exists())


if __name__ == "__main__":
    unittest.main()
