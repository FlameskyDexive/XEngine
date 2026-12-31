"""Run with python3 Tests~/validate.py [--graphics vulkan] from the package folder."""
import argparse
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile

PACKAGE = Path(__file__).resolve().parents[1]


def check(root, graphics, output):
    home = root / "home"
    (home / "Library/Application Support").mkdir(parents=True)
    env = dict(os.environ, HOME=str(home), CFFIXED_USER_HOME=str(home), XENGINE_NPM_DISABLE="1")
    env.pop("XENGINE_PROJECT_ROOT", None)
    env.setdefault("DOTNET_CLI_HOME", str(Path.home()))
    env.setdefault("NUGET_PACKAGES", str(Path.home() / ".nuget/packages"))
    project = root / "TileProbe"

    def cli(*args, cwd=project):
        proc = subprocess.run(["xengine", *args], cwd=cwd, env=env, text=True,
                              capture_output=True, timeout=180)
        if proc.returncode:
            raise RuntimeError((args, proc.stdout, proc.stderr))
        return json.loads(proc.stdout)

    def island_grid():
        components = cli("component", "get", "Island", "TerrainTilemap")["object"]["components"]
        values = next(c["values"] for c in components if c["type"] == "TerrainTilemap")
        return values["Columns"], values["Rows"]

    def capture():
        shot = Path(cli("screenshot")["path"])
        data = shot.read_bytes()
        assert struct.unpack(">II", data[16:24]) == (1920, 1080)
        if shutil.which("magick"):
            count = subprocess.check_output(["magick", "identify", "-format", "%k", str(shot)])
            assert int(count) > 12, "map is blank"
        return data

    cli("create", project.name, cwd=root)
    shutil.copytree(PACKAGE, project / "Packages" / PACKAGE.name)
    shutil.copy(PACKAGE / "Tests~/StrokeProbe.cs", project / "Packages" / PACKAGE.name / "Editor")
    shutil.copy(PACKAGE / "Tests~/PainterChecks.cs", project / "Packages" / PACKAGE.name / "Editor")
    for script in (PACKAGE / "Samples~/Starter").glob("*.cs"):
        shutil.copy(script, project / "Assets")
    shutil.copy(PACKAGE / "Tests~/TerrainChecks.cs", project / "Assets")
    cli("open", "--headless", "--graphics", graphics)
    try:
        assert cli("component", "list", "TerrainTilemap")["types"]
        cli("component", "set", "Main Camera", "Camera", "ProjectionMode=Orthographic",
            "OrthographicSize=17", "ClearFlags=SolidColor")
        cli("object", "move", "Main Camera", "0,0,-10")
        for name in ("Sea", "Island"):
            cli("object", "create", name, "--components", "TerrainTilemap")
            cli("component", "add", name, "Terrain" + name)
            cli("component", "remove", name, "Terrain" + name)
        cli("object", "create", "Probe", "--components", "TerrainTilemap,TerrainChecks")
        cli("component", "add", "Probe", "PaletteProbe")
        cli("component", "remove", "Probe", "PaletteProbe")
        cli("scene", "save-as", "Scenes/Islands.scene")
        expected = capture()
        cli("restart")
        assert capture() == expected, "scene or palette did not round-trip"
        original_grid = island_grid()
        cli("component", "add", "Island", "StrokeProbe")
        assert island_grid() == (4, 9) and original_grid != (4, 9), "slice edit"
        components = cli("component", "get", "Island", "StrokeProbe")["object"]["components"]
        assert next(v["values"]["Result"] for v in components if v["type"] == "StrokeProbe") == "PASS"
        painted = capture()
        assert painted != expected, "brush did not update previously rendered chunks"
        cli("undo")
        assert island_grid() == original_grid, "undo slice edit"
        assert capture() == expected, "undo"
        cli("redo")
        assert island_grid() == (4, 9), "redo slice edit"
        assert capture() == painted, "redo"
        cli("undo")
        cli("play")
        values = cli("component", "get", "Probe", "TerrainChecks")["object"]["components"]
        result = next(v["values"]["Result"] for v in values if v["type"] == "TerrainChecks")
        assert result == "PASS", result
        assert capture() == expected, "Play changed output"
        state = cli("command", "runtime_state")
        assert not state["hasWindow"] and state["graphicsDevice"].lower() == graphics, state
        cli("stop")
        assert capture() == expected, "Stop changed output"
        cli("component", "add", "Probe", "AtlasProbe")
        atlas = Path(cli("screenshot")["path"])
        assert atlas.read_bytes() != expected, "custom atlas did not render"
        if shutil.which("magick"):
            # Orthographic height 17. Check both tile order and orientation within tile zero.
            fmt = " ".join(f"%[fx:p{{974,{y}}}.{c}]" for y in (492, 524, 556) for c in "rgb")
            rgb = list(map(float, subprocess.check_output(["magick", "identify", "-format", fmt, str(atlas)]).split()))
            for i in range(3):
                pixel = rgb[3*i:3*i+3]
                assert pixel[i] > 0.5 and pixel.index(max(pixel)) == i, ("atlas orientation", rgb)
        cli("undo")
        cli("object", "create", "BrushLayer", "--components", "TerrainTilemap")
        cli("component", "add", "BrushLayer", "PainterChecks")
        checks = cli("component", "get", "BrushLayer", "PainterChecks")["object"]["components"]
        result = next(v["values"]["Result"] for v in checks if v["type"] == "PainterChecks")
        assert result == "PASS", result
        if output:
            output.write_bytes(expected)
        print("PASS", graphics, "256 masks, rules, closed fill, 2 layers, save/reopen, brush, undo/redo, Play/Stop, atlas, shortcuts, stamp, preview, slicing, 2D/3D pan, six brush combinations, pick recovery, flood erase")
    finally:
        cli("close", "--if-dirty", "save")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--graphics", choices=["metal", "vulkan"], default="metal")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="xengine-tiles-") as directory:
        check(Path(directory), args.graphics, args.output)
