"""Use the installed xengine CLI to exercise one headless project across commands."""
import json
import os
from pathlib import Path
import subprocess
import tempfile


def check(root):
    home = root / "home"
    (home / "Library/Application Support").mkdir(parents=True)
    env = dict(os.environ, HOME=str(home), CFFIXED_USER_HOME=str(home), XENGINE_NPM_DISABLE="1")
    env.pop("XENGINE_PROJECT_ROOT", None)
    env.setdefault("NUGET_PACKAGES", str(Path.home() / ".nuget/packages"))
    env.setdefault("DOTNET_CLI_HOME", str(Path.home()))
    project = root / "HeadlessCLI"

    def cli(*args, fails=False, cwd=project):
        process = subprocess.run(["xengine", *args], cwd=cwd, env=env, text=True,
                                 capture_output=True, timeout=180)
        if (process.returncode != 0) != fails:
            raise RuntimeError((args, process.returncode, process.stdout, process.stderr))
        return json.loads(process.stdout) if not fails else process.stdout + process.stderr

    cli("create", project.name, "--open", "--headless", cwd=root)
    try:
        first = cli("status")
        assert first["isHeadless"] and first["status"] == "ready", first
        assert cli("open", "--headless")["instanceId"] == first["instanceId"]
        assert cli("command", "runtime_state")["isHeadless"]
        tools = set(cli("attach")["tools"])
        assert "runtime_prefab_file" in tools
        assert tools.isdisjoint({"runtime_eval", "runtime_playmode", "runtime_screenshot"})
        refresh = cli("editor", "refresh")
        assert refresh["succeeded"] and refresh["mode"] == "live", refresh
        cli("open", "--headless", "--focus", fails=True)
        cli("open", "--headless", "--graphics", "metal", fails=True)
        cli("scene", "new")
        cli("object", "create", "Lamp")
        cli("component", "add", "Lamp", "DirectionalLight", "Intensity=2.5")
        assert "EDITOR_DIRTY" in cli("close", fails=True)
        cli("prefab", "create", "Lamp", "Prefabs/Lamp.prefab")
        cli("scene", "save-as", "Scenes/Lights.scene")
        cli("prefab", "open", "Prefabs/Lamp.prefab")
        cli("object", "create", "Bulb", "--parent", "Lamp")
        assert "EDITOR_DIRTY" in cli("restart", fails=True)
        cli("prefab", "save")
        cli("prefab", "close")
        cli("scene", "save")
        marker = project / f"{project.name}.xengine"
        second = cli("restart", str(marker), cwd=root)
        assert second["isHeadless"] and second["instanceId"] != first["instanceId"], second
        assert cli("scene", "tree", "--name", "Bulb")["objects"][0]["path"] == "Lamp/Bulb"
        lamp = cli("component", "get", "Lamp", "DirectionalLight")["object"]
        assert lamp["components"][0]["values"]["Intensity"] == 2.5
    except Exception:
        # Only discard changes in the temporary test project, including unnamed scenes.
        for args in [("prefab", "close", "--discard"), ("scene", "new", "--discard"), ("close",)]:
            subprocess.run(["xengine", *args], cwd=project, env=env, capture_output=True, timeout=30)
        raise
    cli("close")
    assert cli("status")["status"] == "offline"
    print("PASS xengine headless launch, reuse, dirty guard, scene, prefab, restart and close")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="xengine-cli-") as directory:
        check(Path(directory))
