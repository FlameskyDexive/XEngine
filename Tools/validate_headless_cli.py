"""Exercise headless CLI commands. Try --graphics d3d11 or d3d12 on Windows, vulkan on macOS."""
import argparse
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile


BACKENDS = {"metal": "Metal", "vulkan": "Vulkan", "d3d11": "Direct3D11", "d3d12": "Direct3D12"}


PROBE = """using XEngine.Runtime;
using XEngine.PaperUI;
public sealed class PlayProbe : MonoBehaviour
{
    public int Updates, FixedSteps, GuiFrames;
    public bool EndNow;
    public override void Update() { Updates++; if (EndNow) Game.Quit(); }
    public override void FixedUpdate() => FixedSteps++;
    public override void OnGui(Paper paper)
    {
        GuiFrames++;
        paper.Box("overlay").PositionType(PositionType.SelfDirected).Position(50, 50)
            .Size(240, 140).BackgroundColor(XEngine.Vector.Color.Red);
    }
}
"""


def check_capture(cli, project, overlay):
    result = cli("screenshot")
    path = Path(result["path"])
    assert path.parent.resolve() == (project / ".xengine/screenshots").resolve(), path
    with path.open("rb") as stream:
        header = stream.read(24)
    assert header[:8] == b"\x89PNG\r\n\x1a\n" and struct.unpack(">II", header[16:]) == (1920, 1080)
    assert (result["width"], result["height"]) == (1920, 1080)
    if shutil.which("magick"):
        # A top-left OnGui mark must stay above the horizon after GPU readback.
        expression = "%[fx:p{100,100}.r>.99&&p{100,100}.g<.01] %[fx:p{100,980}.r>.99&&p{100,980}.g<.01]"
        pixels = subprocess.check_output(["magick", str(path), "-format", expression, "info:"], text=True)
        assert pixels == ("1 0" if overlay else "0 0"), (pixels, path)
    return path


def check(root, graphics):
    home = root / "home"
    (home / "Library/Application Support").mkdir(parents=True)
    env = dict(os.environ, HOME=str(home), CFFIXED_USER_HOME=str(home), XENGINE_NPM_DISABLE="1")
    env.pop("XENGINE_PROJECT_ROOT", None)
    env.setdefault("NUGET_PACKAGES", str(Path.home() / ".nuget/packages"))
    env.setdefault("DOTNET_CLI_HOME", str(Path.home()))
    project = root / "HeadlessCLI"
    executable = shutil.which("xengine") or "xengine"  # Also resolve the Windows .cmd shim.

    def cli(*args, fails=False, cwd=project):
        process = subprocess.Popen([executable, *args], cwd=cwd, env=env, text=True,
                                   stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        try:
            stdout, stderr = process.communicate(timeout=180)
        except subprocess.TimeoutExpired:
            # On Windows subprocess.run retries communicate without a deadline. If the
            # editor inherited a pipe, we must reach the project cleanup below to close it.
            process.kill()
            process.wait(timeout=10)
            raise
        if (process.returncode != 0) != fails:
            raise RuntimeError((args, process.returncode, stdout, stderr))
        return json.loads(stdout) if not fails else stdout + stderr

    selection = ["--graphics", graphics] if graphics else []
    expected = BACKENDS[graphics or ("metal" if sys.platform == "darwin" else "vulkan")]
    capture = sys.platform in ("darwin", "win32")
    try:
        # Captured stdout and stderr must reach EOF while the launched editor is still alive.
        opened = cli("create", project.name, "--open", "--headless", *selection, cwd=root)["open"]
        first = cli("status")
        assert first["instanceId"] == opened["instanceId"], (opened, first)
        assert first["isHeadless"] and first["status"] == "ready", first
        assert cli("open", "--headless")["instanceId"] == first["instanceId"]
        assert cli("command", "runtime_state")["isHeadless"]
        tools = set(cli("attach")["tools"])
        assert {"runtime_prefab_file", "runtime_playmode", "runtime_screenshot"} <= tools
        assert tools.isdisjoint({"runtime_eval", "runtime_panel_screenshot"})
        refresh = cli("editor", "refresh")
        assert refresh["succeeded"] and refresh["mode"] == "live", refresh
        cli("open", "--headless", "--focus", fails=True)
        assert "invalid_arguments" in cli("open", "--headless", "--graphics", "opengl", fails=True)
        assert first["captureBackend"] == expected, first
        assert cli("open", "--headless", "--graphics", expected)["instanceId"] == first["instanceId"]
        for name, backend in BACKENDS.items():
            if backend != expected:
                error = cli("open", "--headless", f"--graphics={name}", fails=True)
                assert "GRAPHICS_MISMATCH" in error and f"--graphics {backend}" in error, error
        cli("scene", "new")
        cli("object", "create", "Lamp")
        cli("component", "add", "Lamp", "DirectionalLight", "Intensity=2.5")
        assert "EDITOR_DIRTY" in cli("close", fails=True)
        cli("prefab", "create", "Lamp", "Prefabs/Lamp.prefab")
        cli("scene", "save-as", "Scenes/Lights.scene")
        cli("prefab", "open", "Prefabs/Lamp.prefab")
        cli("play", fails=True)
        cli("object", "create", "Bulb", "--parent", "Lamp")
        assert "EDITOR_DIRTY" in cli("restart", fails=True)
        cli("prefab", "save")
        cli("prefab", "close")
        cli("scene", "save")
        (project / "Assets/PlayProbe.cs").write_text(PROBE)
        marker = project / f"{project.name}.xengine"
        second = cli("restart", str(marker), cwd=root)
        assert second["isHeadless"] and second["instanceId"] != first["instanceId"], second
        assert second.get("captureBackend") == first.get("captureBackend"), second
        assert cli("scene", "tree", "--name", "Bulb")["objects"][0]["path"] == "Lamp/Bulb"
        lamp = cli("component", "get", "Lamp", "DirectionalLight")["object"]
        assert lamp["components"][0]["values"]["Intensity"] == 2.5

        def counts():
            obj = cli("component", "get", "Probe", "PlayProbe")["object"]
            return next(c["values"] for c in obj["components"] if c["type"] == "PlayProbe")

        cli("object", "create", "Probe", "--shape", "cube", "--position", "0,1,0")
        cli("component", "add", "Probe", "PlayProbe")
        cli("play")
        before = cli("command", "runtime_state")
        assert before["isPlaying"] and not before["hasWindow"] and not before.get("graphicsDevice"), before
        assert cli("status")["isPlaying"]
        running = counts()
        assert running["FixedSteps"] > 0 and running["Updates"] > 0 and running["GuiFrames"] == 0
        assert "EDITOR_DIRTY" in cli("close", fails=True)
        if capture:
            original = check_capture(cli, project, overlay=True)
            cli("object", "move", "Probe", "3,2,0")
            moved = check_capture(cli, project, overlay=True)
            assert moved != original and moved.read_bytes() != original.read_bytes()
            assert counts()["GuiFrames"] == 2
            during = cli("command", "runtime_state")
            assert during["graphicsDevice"] == expected and not during["hasWindow"], during
            cli("object", "delete", "Main Camera")
            assert "No active camera" in cli("screenshot", fails=True)
        assert counts()["Updates"] > running["Updates"]
        cli("stop")
        stopped = cli("status")
        assert not stopped["isPlaying"] and stopped["isDirty"], stopped
        restored = counts()
        assert restored["Updates"] == restored["FixedSteps"] == 0
        if capture:
            check_capture(cli, project, overlay=False)
        cli("scene", "save")
        cli("play")
        if capture:
            check_capture(cli, project, overlay=True)
        cli("component", "set", "Probe", "PlayProbe", "EndNow=true")
        assert not cli("status")["isPlaying"]
        cli("play")
    except Exception:
        # Only discard changes in the temporary test project, including unnamed scenes.
        if project.is_dir():
            for args in [("stop",), ("prefab", "close", "--discard"), ("scene", "new", "--discard"), ("close",)]:
                subprocess.run([executable, *args], cwd=project, env=env, capture_output=True, timeout=30)
        raise
    cli("close")
    assert cli("status")["status"] == "offline"
    print("PASS xengine headless editing, restart, Play, scene restoration and close",
          f"including {expected} screenshots" if capture else "(screenshots skipped)")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--graphics", choices=BACKENDS)
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="xengine-cli-") as directory:
        check(Path(directory), options.graphics)
