"""Run sprite import, export and batch checks in a disposable headless Metal project."""
import json
import os
from pathlib import Path
import random
import runpy
import shutil
import subprocess
import sys
import tempfile
import zlib
from struct import pack

PACKAGE = Path(__file__).resolve().parents[1]
PSD = PACKAGE.parent / "com.xengine.2d.psdimporter"
psd_bytes = runpy.run_path(str(PSD / "Tests~/fixture.py"))["psd_bytes"]


def sheet_bytes(index=0, sample=None):
    # Distinct blue and alpha channels expose wrong atlas regions. Red/green expose flips.
    def chunk(tag, data):
        return pack(">I", len(data)) + tag + data + pack(">I", zlib.crc32(tag + data))

    rows = b"".join(b"\x00" + b"".join(bytes((x * 63, y * 63, index * 16, 255 - index * 5))
                                       for x in range(4)) for y in range(4))
    size = 4
    if sample:
        size = 128
        rng = random.Random(sample)
        rows = b"".join(b"\x00" + b"".join(
            bytes(4) if sample == "Trim" and (x < 7 or y > 106)
            else rng.randbytes(3) + b"\xff" for x in range(size)) for y in range(size))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", pack(">2I5B", size, size, 8, 6, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def validate(root):
    home = root / "home"
    (home / "Library/Application Support").mkdir(parents=True)
    env = dict(os.environ, HOME=str(home), CFFIXED_USER_HOME=str(home), XENGINE_NPM_DISABLE="1",
               TMPDIR=str(root), TMP=str(root), TEMP=str(root))
    env.pop("XENGINE_PROJECT_ROOT", None)
    project = root / "AtlasGame"

    def cli(*args, cwd=project):
        proc = subprocess.run(["xengine", *args], cwd=cwd, env=env, text=True, capture_output=True, timeout=240)
        if proc.returncode:
            raise RuntimeError((args, proc.stdout[-1700:], proc.stderr[-1100:]))
        return json.loads(proc.stdout)

    def probe(expected, component="AtlasProbe"):
        cli("component", "add", "Checks", component)
        components = cli("component", "get", "Checks", component)["object"]["components"]
        result = next(c["values"]["Result"] for c in components if c["type"] == component)
        if not result.startswith(expected):
            raise AssertionError(result)
        print("PASS", component, result, flush=True)
        cli("component", "remove", "Checks", component)

    cli("create", project.name, cwd=root)
    packages = project / "Packages"
    for package in (PACKAGE, PSD, PACKAGE.parent / "com.xengine.2d.tilemap"):
        shutil.copytree(package, packages / package.name, ignore=shutil.ignore_patterns("bin", "obj", "Tests~"))
    editor = packages / PACKAGE.name / "Editor"
    asm = editor / "XEngine.2D.Sprite.Editor.asmdef"
    definition = json.loads(asm.read_text())
    definition["references"].extend(["XEngine.2D.PsdImporter.Editor", "XEngine.2D.Tilemap.Runtime"])
    asm.write_text(json.dumps(definition))
    for test in (PACKAGE / "Tests~").glob("*.cs"):
        shutil.copy(test, editor)
    shutil.copy(PSD / "Tests~/PsdChecks.cs", packages / PSD.name / "Editor")
    assets = project / "Assets"
    (assets / "AtlasSlice.png").write_bytes(sheet_bytes())
    (assets / "Lamp.png").write_bytes(sheet_bytes(2))
    (assets / "Lamp_Emission.png").write_bytes(sheet_bytes(3))
    (assets / "AtlasInputs").mkdir()
    for sample in ("Full", "Partial", "Trim", "Unused"):
        (assets / f"AtlasInputs/{sample}.png").write_bytes(sheet_bytes(sample=sample))
    shutil.copyfile(assets / "AtlasInputs/Full.png", assets / "AtlasInputs/Twin.png")
    (assets / "World").mkdir()
    for i in range(16):
        (assets / f"World/{i}.png").write_bytes(sheet_bytes(i))
    for name in ("Panel.psd", "Legacy.psd"):
        (assets / name).write_bytes(psd_bytes())
    (assets / "Legacy.psd.meta").write_text(json.dumps(dict(
        guid="90384a3c-7813-4ba7-a49e-de6ba0b72f98", importer="PsdLayerImporter", importerVersion=1)))
    opened = False
    try:
        cli("open", "--headless", "--graphics", "metal")
        opened = True
        cli("object", "create", "Checks")
        # Headless mode creates the requested GPU device on the first capture.
        cli("screenshot")
        probe("created")
        cli("scene", "save-as", "Scenes/Atlas.scene")
        cli("close", "--if-dirty", "save")
        opened = False
        for name in ("Panel.psd", "Legacy.psd"):
            (assets / name).write_bytes(psd_bytes(renamed=True))
        cli("open", "--headless", "--graphics", "metal")
        opened = True
        cli("scene", "open", "Scenes/Atlas.scene")
        cli("screenshot")
        probe("reopened")
        probe("ok", "AtlasBatchProbe")
    finally:
        if opened:
            cli("close", "--if-dirty", "save")
        log = project / "Logs/Editor.log"
        if log.exists():
            lines = log.read_text(errors="replace").splitlines()
            print("\n".join(x[:430] for x in [s for s in lines if "[error]" in s.lower() or
                "Exception:" in s or "Compiling shader pass Sprite" in s or "[Sprite Atlas]" in s][-22:]))


if __name__ == "__main__":
    base = None
    if sys.platform == "darwin":
        volume = Path("/Volumes/MacData")
        base = volume / "tmp"
        if not volume.is_mount() or not os.access(base, os.W_OK) or shutil.disk_usage(base).free < 2**30:
            raise RuntimeError("A writable /Volumes/MacData/tmp with 1 GiB free is required")
        parent = Path(os.environ.get("TMPDIR", "/")).resolve()
        if parent.is_relative_to(base) and os.access(parent, os.W_OK):
            base = parent
    with tempfile.TemporaryDirectory(prefix="xengine-atlas-game-", dir=base) as directory:
        validate(Path(directory))
