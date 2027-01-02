"""Run with python3 Tests~/validate.py [--graphics vulkan] from the package folder."""
import argparse
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import zlib

PACKAGE = Path(__file__).resolve().parents[1]


def use_previous_names(scene):
    # Exercise the old built-in component assembly and the old agent field in the same saved scene.
    data = scene.read_text()
    for new, old in (
        ("XEngine.Runtime.Tilemap, XEngine.2D.Tilemap.Runtime", "XEngine.Runtime.Tilemap, XEngine.Runtime"),
        ("XEngine.Runtime.TilemapRenderer, XEngine.2D.Tilemap.Runtime", "XEngine.Runtime.TilemapRenderer, XEngine.Runtime"),
        ("XEngine.Runtime.NavMeshAgent2D, XEngine.2D.Navigation.Runtime", "XEngine.Tilemaps.NavMeshAgent2D, XEngine.2D.Tilemap.Runtime"),
        ('"Grid":', '"Tilemap":'),
    ):
        assert new in data, new
        data = data.replace(new, old, 1)
    scene.write_text(data)


def check(root, graphics, output, upgrade_from=None):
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
            log = project / "Logs" / "Editor.log"
            tail = log.read_text(errors="replace")[-4000:] if log.exists() else ""
            raise RuntimeError((args, proc.stdout, proc.stderr, tail))
        return json.loads(proc.stdout)

    def island_grid():
        components = cli("component", "get", "Island", "Tilemap")["object"]["components"]
        values = next(c["values"] for c in components if c["type"] == "Tilemap")
        return values["Columns"], values["Rows"]

    def preview():
        components = cli("component", "get", "Island", "PreviewProbe")["object"]["components"]
        values = next(c["values"] for c in components if c["type"] == "PreviewProbe")
        return (values["Chunks"], values["Contours"], values["HasWallOverride"], values["AssetTiles"],
                values["SavedCost"], values["EdgeTile"], values["TransitionTile"], values["PhysicalSlot"])

    def capture():
        shot = Path(cli("screenshot")["path"])
        data = shot.read_bytes()
        assert struct.unpack(">II", data[16:24]) == (1920, 1080)
        if shutil.which("magick"):
            count = subprocess.check_output(["magick", "identify", "-format", "%k", str(shot)])
            assert int(count) > 12, "map is blank"
        return data

    cli("create", project.name, cwd=root)
    installed = project / "Packages" / PACKAGE.name
    if upgrade_from:
        old = json.loads((upgrade_from / "package.json").read_text())
        assert old["name"] == PACKAGE.name

        def snapshot(expected_version):
            cli("component", "add", "Island", "UpgradeProbe")
            components = cli("component", "get", "Island", "UpgradeProbe")["object"]["components"]
            cli("component", "remove", "Island", "UpgradeProbe")
            values = next(c["values"] for c in components if c["type"] == "UpgradeProbe")
            assert values["LoadedVersion"] == expected_version, values
            return values["Snapshot"]

        shutil.copytree(upgrade_from, installed)
        probe = PACKAGE / "Tests~/UpgradeProbe.cs"
        script = project / "Assets" / probe.name
        script.write_text("using Tilemap = XEngine.Tilemaps.TerrainTilemap;\n" + probe.read_text())
        cli("open", "--headless", "--graphics", graphics)
        try:
            cli("object", "create", "Island", "--components", "TerrainTilemap")
            cli("component", "add", "Island", "WriteOldLayer")
            cli("component", "remove", "Island", "WriteOldLayer")
            before = snapshot(old["version"])
            assert before.startswith("68,13,9,-3,") and "|-32,-1,0|" in before and "|32,-52,51|" in before, before
            cli("scene", "save-as", "Scenes/Upgrade.scene")
        finally:
            cli("close", "--if-dirty", "save")
        installed.rename(root / "previous-version")
        shutil.copy(probe, script)
        shutil.copytree(PACKAGE, installed)
        cli("open", "--headless", "--graphics", graphics)
        try:
            version = json.loads((installed / "package.json").read_text())["version"]
            after = snapshot(version)
            assert after == before, (before, after)
            cli("component", "add", "Island", "TilemapCollider2D")
            cli("component", "add", "Island", "TilemapRenderer")
            assert snapshot(version) == before
            print("Upgrade passed", old["version"], "->", version)
        finally:
            cli("close", "--if-dirty", "save")
        return

    shutil.copytree(PACKAGE, installed)
    # Only the integration probes reference navigation. The shipped assemblies are independent.
    navigation = PACKAGE.parent / "com.xengine.2d.navigation"
    shutil.copytree(navigation, installed.parent / navigation.name)
    editor = installed / "Editor/XEngine.2D.Tilemap.Editor.asmdef"
    definition = json.loads(editor.read_text())
    definition["references"].append("XEngine.2D.Navigation.Runtime")
    editor.write_text(json.dumps(definition))
    shutil.copy(PACKAGE / "Tests~/StrokeProbe.cs", project / "Packages" / PACKAGE.name / "Editor")
    shutil.copy(PACKAGE / "Tests~/PainterChecks.cs", project / "Packages" / PACKAGE.name / "Editor")
    for script in (PACKAGE / "Samples~/Starter").glob("*.cs"):
        shutil.copy(script, project / "Assets")
    shutil.copy(PACKAGE / "Tests~/TerrainChecks.cs", project / "Assets")
    # A registered texture exercises frame UVs and references after an editor restart.
    def png_chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    rows = b"".join(bytes([0]) + bytes([y * 31, 128, 0, 255]) * 8 for y in range(8))
    (project / "Assets/Frames.png").write_bytes(
        bytes.fromhex("89504e470d0a1a0a") + png_chunk(b"IHDR", struct.pack(">IIBBBBB", 8, 8, 8, 6, 0, 0, 0)) +
        png_chunk(b"IDAT", zlib.compress(rows)) + png_chunk(b"IEND", b""))
    cli("open", "--headless", "--graphics", graphics)
    try:
        assert cli("component", "list", "Tilemap")["types"]
        cli("component", "set", "Main Camera", "Camera", "ProjectionMode=Orthographic",
            "OrthographicSize=17", "ClearFlags=SolidColor")
        cli("object", "move", "Main Camera", "0,0,-10")
        for name in ("Sea", "Island"):
            cli("object", "create", name, "--components", "Tilemap,TilemapRenderer")
            cli("component", "add", name, "Terrain" + name)
            cli("component", "remove", name, "Terrain" + name)
        cli("object", "create", "Probe", "--components", "Tilemap,TilemapRenderer,TilemapCollider2D,TerrainChecks")
        cli("component", "add", "Probe", "PaletteProbe")
        cli("component", "remove", "Probe", "PaletteProbe")
        cli("object", "create", "Legacy", "--components", "Tilemap,SharedSetProbe")
        init = cli("component", "get", "Legacy", "SharedSetProbe")["object"]["components"]
        if next(c["values"]["Result"] for c in init if c["type"] == "SharedSetProbe") != "created":
            log = (project / "Logs" / "Editor.log").read_text(errors="replace")
            raise AssertionError([line for line in log.splitlines() if "Frames" in line or "[error]" in line or "Probe." in line][-14:])
        cli("scene", "save-as", "Scenes/Islands.scene")
        expected = capture()
        cli("restart")
        assert capture() == expected, "scene or palette did not round-trip"
        shared = cli("component", "get", "Legacy", "SharedSetProbe")["object"]["components"]
        saved = next(c["values"]["Result"] for c in shared if c["type"] == "SharedSetProbe")
        if saved != "PASS":
            log = (project / "Logs" / "Editor.log").read_text(errors="replace")
            print([line for line in log.splitlines() if "Shared.tile" in line or "[error]" in line][-8:])
            raise AssertionError(saved)
        cli("close", "--if-dirty", "save")
        try:
            use_previous_names(project / "Assets/Scenes/Islands.scene")
        finally:
            cli("open", "--headless", "--graphics", graphics)
        assert capture() == expected, "built-in Tilemap and renderer did not migrate"
        shared = cli("component", "get", "Legacy", "SharedSetProbe")["object"]["components"]
        migrated = next(c["values"]["Result"] for c in shared if c["type"] == "SharedSetProbe")
        assert migrated == "PASS", migrated
        original_grid = island_grid()
        cli("component", "add", "Island", "TilemapCollider2D")
        cli("component", "add", "Island", "PreviewProbe")
        chunks, contours, override, assets, cost, edge, transition, physical = preview()
        assert contours == 0 and not override and assets == 0 and cost == 3.5 and edge == 61 and transition == 58 and physical == 143
        cli("component", "add", "Island", "StrokeProbe")
        assert island_grid() == (4, 9) and original_grid != (4, 9), "slice edit"
        components = cli("component", "get", "Island", "StrokeProbe")["object"]["components"]
        assert next(v["values"]["Result"] for v in components if v["type"] == "StrokeProbe") == "PASS"
        assert preview() == (chunks + 1, 2, True, 2, 2, 0, 0, 142), "collision preview"
        painted = capture()
        assert painted != expected, "brush did not update previously rendered chunks"
        cli("undo")
        assert preview() == (chunks, 0, False, 0, 3.5, 61, 58, 143), "undo asset tiles, collision and contours"
        assert island_grid() == original_grid, "undo slice edit"
        assert capture() == expected, "undo"
        cli("redo")
        assert preview() == (chunks + 1, 2, True, 2, 2, 0, 0, 142), "redo asset tiles, collision and contours"
        assert island_grid() == (4, 9), "redo slice edit"
        assert capture() == painted, "redo"
        cli("undo")
        cli("component", "remove", "Island", "PreviewProbe")
        cli("component", "remove", "Island", "TilemapCollider2D")
        cli("play")
        shared = cli("component", "get", "Legacy", "SharedSetProbe")["object"]["components"]
        live = next(c["values"]["Result"] for c in shared if c["type"] == "SharedSetProbe")
        assert live == "PASS", live
        values = cli("component", "get", "Probe", "TerrainChecks")["object"]["components"]
        result = next(v["values"]["Result"] for v in values if v["type"] == "TerrainChecks")
        assert result == "PASS", result
        print(next(v["values"]["Metrics"] for v in values if v["type"] == "TerrainChecks"))
        assert capture() == expected, "Play changed output"
        state = cli("command", "runtime_state")
        assert not state["hasWindow"] and state["graphicsDevice"].lower() == graphics, state
        cli("stop")
        assert capture() == expected, "Stop changed output"
        # Stop restores a snapshot without a scene path. Give the brush edits a save target for close.
        cli("scene", "save-as", "Scenes/Brushes.scene")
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
        cli("object", "create", "BrushLayer", "--components", "Tilemap,TilemapRenderer")
        cli("component", "add", "BrushLayer", "PainterChecks")
        checks = cli("component", "get", "BrushLayer", "PainterChecks")["object"]["components"]
        result = next(v["values"]["Result"] for v in checks if v["type"] == "PainterChecks")
        assert result == "PASS", result
        cli("object", "create", "Overlap", "--components", "Tilemap,TilemapRenderer,SpriteRenderer,YSortProbe")
        front = Path(cli("screenshot")["path"])
        first = front.read_bytes()
        if shutil.which("magick"):
            def pixel(path):
                fmt = " ".join(f"%[fx:p{{989,511}}.{c}]" for c in "rgb")
                return list(map(float, subprocess.check_output(["magick", "identify", "-format", fmt, str(path)]).split()))
            rgb = pixel(front)
            assert rgb[0] > .5 and rgb[2] < .3, ("tile should be in front", rgb)
        cli("component", "add", "Overlap", "NextFrameProbe")
        frame = Path(cli("screenshot")["path"])
        second = frame.read_bytes()
        assert second != first, "changing the frame did not update the tile"
        if shutil.which("magick"):
            rgb = pixel(frame)
            assert rgb[1] > .5 and rgb[0] < .3, ("green tile frame expected", rgb)
        cli("component", "set", "Overlap", "TilemapRenderer", "YSortOrigin=0.5")
        behind = Path(cli("screenshot")["path"])
        assert behind.read_bytes() != second, "changing only the sort point did not change occlusion"
        if shutil.which("magick"):
            rgb = pixel(behind)
            assert rgb[2] > .5 and rgb[0] < .3, ("sprite should be in front", rgb)
        if output:
            output.write_bytes(expected)
        print("PASS", graphics, "Tile atlas reference persistence, remapped UVs and undo/redo, Tile Palette property strokes, shared costs and rules undo/redo, unordered terrain painting, multi-terrain sides and corners, terrain templates, animation creation, prefab drag, Animated Tile UVs, prefab lifecycle, weighted paths, NavMesh Agent 2D, Grid creation, TileSet and .tile assets, legacy map, TileBase identity, Y sort vs SpriteRenderer, 1000 idle collections=0 B, multi-hole packing, angled notches, shallow corners, dense frame merging, local patches, per-contour materials and platforms, inner walls, disjoint contours, holes, islands, concave polygons, vertex editing, "
              "slopes, one-way jumps, friction, restitution, "
              "atlas neighbours, Box2D contacts, holes, triggers, filters, grid transforms, collision undo/redo, "
              "256 masks, rules, closed fill, 2 layers, save/reopen, brush, Play/Stop, atlas, shortcuts, stamp, "
              "preview, slicing, 2D/3D pan, six brush combinations, pick recovery, flood erase")
    finally:
        cli("close", "--if-dirty", "save")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--graphics", choices=["metal", "vulkan"], default="metal")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--upgrade-from", type=Path, help="Run an in-place upgrade test from this package folder")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="xengine-tiles-") as directory:
        check(Path(directory), args.graphics, args.output, args.upgrade_from)
