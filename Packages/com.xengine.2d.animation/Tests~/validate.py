"""Exercise the two editor packages and real Aseprite assets with the XEngine CLI."""
import json
import os
from pathlib import Path
import shutil
import subprocess
from struct import pack
import sys
import tempfile
import zlib

PACKAGE = Path(__file__).resolve().parents[1]
ASE = PACKAGE.parent / "com.xengine.2d.aseprite"
sys.path.insert(0, str(ASE / "Tests~"))
from fixture import aseprite_bytes, long_aseprite_bytes


def sheet_bytes():
    """Four opaque cells, each two pixels square."""
    def chunk(tag, payload):
        return pack(">I", len(payload)) + tag + payload + pack(">I", zlib.crc32(tag + payload))

    pixels = b"".join(b"\x00" + b"".join(bytes([x * 63, y * 63, 100, 255]) for x in range(4)) for y in range(4))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", pack(">2I5B", 4, 4, 8, 6, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b""))


def validate(root):
    home = root / "home"
    (home / "Library/Application Support").mkdir(parents=True)
    env = dict(os.environ, HOME=str(home), CFFIXED_USER_HOME=str(home), XENGINE_NPM_DISABLE="1",
               TMPDIR=str(root), TMP=str(root), TEMP=str(root))
    env.pop("XENGINE_PROJECT_ROOT", None)
    project = root / "SpriteGame"

    def cli(*args, cwd=project):
        proc = subprocess.run(["xengine", *args], cwd=cwd, env=env, text=True, capture_output=True, timeout=180)
        if proc.returncode:
            raise RuntimeError((args, proc.stdout, proc.stderr))
        return json.loads(proc.stdout)

    def probe():
        cli("component", "add", "Checks", "SpriteAuthoringProbe")
        components = cli("component", "get", "Checks", "SpriteAuthoringProbe")["object"]["components"]
        return next(c["values"]["Result"] for c in components if c["type"] == "SpriteAuthoringProbe")

    def actor():
        return {c["type"] for c in cli("object", "get", "Hero")["object"]["components"]}

    cli("create", project.name, cwd=root)
    for package in (PACKAGE, ASE, PACKAGE.parent / "com.xengine.2d.tilemap"):
        shutil.copytree(package, project / "Packages" / package.name, ignore=shutil.ignore_patterns("bin", "obj", "Tests~"))
    editor = project / "Packages" / PACKAGE.name / "Editor"
    for name in ("SpriteEditorChecks.cs", "EditorProbe.cs"):
        shutil.copy(PACKAGE / "Tests~" / name, editor)
    shutil.copy(ASE / "Tests~/AsepriteChecks.cs", editor)
    shutil.copy(PACKAGE / "Tests~/SpritePlaybackProbe.cs", project / "Assets")
    hero = project / "Assets/Hero.aseprite"
    hero.write_bytes(aseprite_bytes())
    (project / "Assets/Long.aseprite").write_bytes(long_aseprite_bytes())
    (project / "Assets/Sheet.png").write_bytes(sheet_bytes())
    (project / "Assets/Stand.ase").write_bytes(aseprite_bytes(tagged=False))
    opened = False
    try:
        cli("open", "--headless", "--graphics", "metal")
        opened = True
        cli("object", "create", "Hero")
        cli("object", "create", "Checks")
        before = probe()
        assert before.startswith("saved "), before
        bound = {"Animator2D", "SpriteRenderer"}
        assert bound <= actor() and "Animator" not in actor() and "AnimatorDriver2D" not in actor(), actor()
        # The CLI wraps component creation and the binding performed in OnEnable in one transaction.
        cli("undo")
        assert not bound.intersection(actor()), actor()
        cli("redo")
        assert bound <= actor() and "Animator" not in actor() and "AnimatorDriver2D" not in actor(), actor()
        cli("component", "remove", "Checks", "SpriteAuthoringProbe")
        assert not list((project / "Assets").rglob("*.controller")), "unexpected controller file"
        print("PASS PNG, Aseprite, Animator2D inspector preview, scrubbing, restored sprite, undo and redo", before)
        cli("component", "add", "Hero", "SpritePlaybackProbe")
        cli("scene", "save-as", "Scenes/Animation.scene")
        cli("close", "--if-dirty", "save")
        opened = False
        hero.write_bytes(aseprite_bytes(first_ms=90))
        cli("open", "--headless", "--graphics", "metal")
        opened = True
        cli("scene", "open", "Scenes/Animation.scene")
        after = probe()
        assert after == "reloaded " + before.split()[1], after
        print("PASS source reimport, stable keys, editable copy, clip drop, default action and scene reload")
        cli("component", "remove", "Checks", "SpriteAuthoringProbe")
        cli("play")
        try:
            for _ in range(20):
                components = cli("component", "get", "Hero", "SpritePlaybackProbe")["object"]["components"]
                values = next(c["values"] for c in components if c["type"] == "SpritePlaybackProbe")
                if all(values[key] for key in ("SawIdle", "SawEmpty", "SawChange")):
                    break
            else:
                raise AssertionError(values)
            print("PASS Play mode, reimported Idle, blank frames and sprite changes")
        finally:
            cli("stop")
    except Exception:
        log = project / "Logs/Editor.log"
        if log.exists():
            lines = log.read_text(errors="replace").splitlines()
            print("\n".join(x[:400] for x in [s for s in lines if "error" in s.lower() or "Exception" in s][-16:]))
            print("\n".join(s[:300] for s in lines[-6:]))
        raise
    finally:
        if opened:
            cli("close", "--if-dirty", "save")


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
    with tempfile.TemporaryDirectory(prefix="xengine-animation-", dir=base) as directory:
        validate(Path(directory))
