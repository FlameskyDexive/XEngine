"""Exercise the Package Manager install operation in fresh XEngine projects."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile

TESTS = Path(__file__).resolve().parent
PACKAGES = TESTS.parents[1]
NAVIGATION = "com.xengine.2d.navigation"
TILEMAP = "com.xengine.2d.tilemap"
FEATURE = "com.xengine.feature.2d"


def check(root, name, graphics):
    project = root / "PackageProbe"
    home = root / "home"
    (home / "Library/Application Support").mkdir(parents=True)
    env = dict(os.environ, HOME=str(home), CFFIXED_USER_HOME=str(home), XENGINE_NPM_DISABLE="1")
    env.pop("XENGINE_PROJECT_ROOT", None)
    env.setdefault("DOTNET_CLI_HOME", str(Path.home()))
    env.setdefault("NUGET_PACKAGES", str(Path.home() / ".nuget/packages"))

    def cli(*args, cwd=project):
        proc = subprocess.run(["xengine", *args], env=env, cwd=cwd, text=True, capture_output=True, timeout=180)
        if proc.returncode:
            log = project / "Logs/Editor.log"
            tail = log.read_text(errors="replace")[-4000:] if log.exists() else ""
            raise RuntimeError((args, proc.stdout, proc.stderr, tail))
        return json.loads(proc.stdout)

    def result(probe):
        entries = cli("component", "get", "Walker" if probe == "NavigationProbe" else "Test", probe)["object"]["components"]
        return next(c["values"]["Result"] for c in entries if c["type"] == probe)

    cli("create", project.name, cwd=root)
    metadata = json.loads((PACKAGES / name / "package.json").read_text())
    installer = project / "Packages/com.xengine.test.installer"
    editor = installer / "Editor"
    editor.mkdir(parents=True)
    (installer / "package.json").write_text(json.dumps({"name": installer.name, "version": "0.1.0"}))
    (editor / "InstallProbe.asmdef").write_text(json.dumps({
        "name": "InstallProbe.Editor", "references": ["XEngine.Editor"], "includePlatforms": ["Editor"]
    }))
    template = (TESTS / "InstallProbe.cs").read_text()
    (editor / "InstallProbe.cs").write_text(template.replace("__PACKAGE__", name).replace("__VERSION__", metadata["version"]))

    cli("open", "--headless", "--graphics", graphics)
    try:
        cli("object", "create", "Test", "--components", "Grid,InstallProbe")
        installed = result("InstallProbe")
        resolved = set(installed.split(","))
        expected = {name, *metadata["dependencies"]}
        assert expected <= resolved, (expected - resolved, installed)
        assert resolved & {NAVIGATION, TILEMAP} == expected & {NAVIGATION, TILEMAP}, installed
        cli("component", "remove", "Test", "InstallProbe")
        cli("scene", "save-as", "Scenes/Install.scene")
    finally:
        cli("close", "--if-dirty", "save")

    if NAVIGATION in resolved:
        (project / "Assets/NavigationProbe.cs").write_text((TESTS / "NavigationProbe.cs").read_text())
    cli("open", "--headless", "--graphics", graphics)
    try:
        if TILEMAP in resolved:
            cli("object", "create", "Floor", "--components", "Tilemap,TilemapRenderer,TilemapCollider2D")
        if NAVIGATION in resolved:
            cli("component", "add", "Test", "NavigationGrid2D")
            cli("object", "create", "Walker", "--components", "NavMeshAgent2D,NavigationProbe")
            state = result("NavigationProbe")
            if state != "created":
                log = (project / "Logs/Editor.log").read_text(errors="replace")
                raise AssertionError((state, [l for l in log.splitlines() if "error" in l or "NavigationProbe" in l][-8:]))
            cli("scene", "save-as", "Scenes/Navigation.scene")
            cli("restart")
            assert result("NavigationProbe") == "reopened", result("NavigationProbe")
        print("PASS", name, metadata["version"], "with", len(expected) - 1, "declared dependencies")
    finally:
        cli("close", "--if-dirty", "save")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--graphics", choices=["metal", "vulkan"], default="metal")
    args = parser.parse_args()
    for package in (NAVIGATION, TILEMAP, FEATURE):
        with tempfile.TemporaryDirectory(prefix="xengine-install-") as directory:
            check(Path(directory), package, args.graphics)
