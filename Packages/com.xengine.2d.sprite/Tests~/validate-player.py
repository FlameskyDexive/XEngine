"""Real project, desktop build and stand-alone battle. Run via validate-effects-mac.py player."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

base = Path(os.environ["TMPDIR"]).resolve()
volume = Path("/Volumes/MacData")
if not (volume.is_mount() and base.is_relative_to(volume / "tmp") and base.name.startswith("xengine-effects.")
        and os.access(base, os.W_OK) and shutil.disk_usage(base).free > 16 * 1024**3):
    raise SystemExit("Use validate-effects-mac.py player with 16 GiB free on MacData.")
packages = Path(__file__).resolve().parents[2]


def prepare_battle(project, root, cli):
    for name in ("2d.common", "2d.sprite", "2d.animation", "camerarig", "inputsystem", "gas", "2d.combat",
                 "2d.navigation", "nodeplay", "2d.encounters", "progression", "2d.levels"):
        pkg = packages / ("com.xengine." + name)
        shutil.copytree(pkg, project / "Packages" / pkg.name, dirs_exist_ok=True,
                        ignore=shutil.ignore_patterns("bin", "obj", "Tests~", "Samples~"))
    demo = packages / "com.xengine.2d.combat/Samples~/BladeAndSpark/BladeAndSpark2D.cs"
    shutil.copy(demo, project / "Assets")
    shutil.copy(packages / "com.xengine.2d.encounters/Samples~/TwinArenas/TwinArenas2D.cs", project / "Assets")
    shutil.copy(packages / "com.xengine.2d.levels/Samples~/BeaconKeep/BeaconKeep2D.cs", project / "Assets")
    # Keep the same 2D renderer and passes used by the offscreen Metal probe.
    renderer, = (project / "Assets/Settings/Pipeline").glob("*.renderer")
    renderer.write_text(renderer.read_text().replace('"Kind": 0L', '"Kind": 1L'))
    assert '"Kind": 1L' in renderer.read_text()
    (project / "Assets/BattleCheck.cs").write_text("""using System;
using XEngine.Runtime;
public sealed class BattleCheck : MonoBehaviour
{
    private int _ticks;
    private bool _resume;
    public override void Update()
    {
        ++_ticks;
        if (_ticks == 8 || _ticks == 25) InputInjector.Tap(KeyCode.J);
        if (_ticks == 75) InputInjector.Tap(KeyCode.L);
        if (_ticks == 120)
        {
            var demo = GetComponent<BladeAndSpark2D>()!;
            if (demo.Score < 1) throw new InvalidOperationException("No combat contact");
            Console.WriteLine("BATTLE_CONTACTS=" + demo.Score);
            Destroy(demo);
        }
        if (_ticks == 140)
        {
            var demo = GameObject.AddComponent<BeaconKeep2D>();
            demo.AutoPlay = true;
            demo.SaveDirectory = "__TEST_DATA__";
            _resume = System.IO.File.Exists(new ProgressStore(demo.SaveDirectory).FileFor(0));
        }
        if (_ticks == 1450)
        {
            var flow = GetComponent<BeaconKeep2D>()!.Flow!;
            if (flow.State != LevelState2D.Completed || flow.Data.Rank!=2 || flow.Data.Gold!=60 || flow.Data.Checkpoint!="Light beacon")
                throw new InvalidOperationException("Level failed "+flow.State+" "+flow.LastError+" "+flow.Data.Room);
            flow.SaveAsync().GetAwaiter().GetResult();
            if (_resume) { Console.WriteLine("LEVEL_RELOADED="+flow.Data.Gold); return; }
            var game = GetComponent<TwinArenas2D>()!;
            if (game.Arena.State != EncounterState2D.Won || game.Transitions != 1 || game.Arena.Admissions == 0)
                throw new InvalidOperationException("Encounter failed " + game.Arena.State + " / hits " + game.Contacts);
            Console.WriteLine("ARENA_WON=" + game.Contacts);
        }
    }
}
""".replace("__TEST_DATA__", str(root / "saves")))
    return project / "Packages/com.xengine.2d.combat/Editor"


def attach_battle(cli, project):
    cli("scene", "open", "Scenes/SampleScene.scene")
    cli("object", "create", "BattleEye")
    cli("component", "add", "BattleEye", "Camera")
    cli("component", "add", "BattleEye", "BladeAndSpark2D")
    cli("component", "add", "BattleEye", "BattleCheck")


def validate(root, prepare, attach, expected):
    project = root / "Battle"
    output = root / "player"
    (root / "Library/Application Support").mkdir(parents=True)
    env = dict(os.environ, HOME=str(root), CFFIXED_USER_HOME=str(root), TMPDIR=str(root),
               TMP=str(root), TEMP=str(root), XENGINE_NPM_DISABLE="1", NuGetAudit="false", UseSharedCompilation="false")
    env.pop("XENGINE_PROJECT_ROOT", None)

    # The enclosing validator owns the timeout and terminates the whole process group.
    def cli(*args, cwd=project):
        result = subprocess.run(["xengine", *args], cwd=cwd, env=env, text=True, capture_output=True)
        if result.returncode:
            raise RuntimeError((args, result.stdout[-3300:], result.stderr[-1300:]))
        data = json.loads(result.stdout)
        if data.get("succeeded") is False:
            raise RuntimeError((args, str(data)[-2500:]))
        return data

    cli("create", project.name, cwd=root)
    editor = prepare(project, root, cli)
    # Fixture only. Avoid compiling the 3D RT and lightmap bake kernels on this Metal toolchain.
    editor.mkdir(exist_ok=True)
    (editor / "BattleShaderPolicy.cs").write_text("""using System.Collections.Generic;
using XEngine.Editor.Build;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
public sealed class BattleShaderPolicy : IPreprocessShaders
{
    private static readonly HashSet<System.Guid> Keep = new()
    {
        BuiltInAssets.GuidFor(DefaultShader.Sprite), BuiltInAssets.GuidFor(DefaultShader.SpriteLit),
        BuiltInAssets.GuidFor(DefaultShader.Particle), BuiltInAssets.GuidFor(DefaultShader.Blit),
        BuiltInAssets.GuidFor(DefaultShader.Light2D), BuiltInAssets.GuidFor(DefaultShader.Shadow2D),
        BuiltInAssets.GuidFor(DefaultShader.SpriteMask), BuiltInAssets.GuidFor(DefaultShader.Invalid)
    };
    public int CallbackOrder => 0;
    public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
    {
        if (!Keep.Contains(snippet.ShaderAssetGuid)) data.Clear();
    }
}
""")
    opened = False
    try:
        cli("open", "--headless", "--graphics", "metal")
        opened = True
        attach(cli, project)
        cli("scene", "save")
        cli("close", "--if-dirty", "save")
        opened = False
        print("PASS project compiled and saved", flush=True)
        # The CLI rebuilds the same generated projects. Keep Player intermediates
        # separate from the editor session to avoid stale or locked compiler outputs.
        env["BaseIntermediateOutputPath"] = str(root / "player-obj") + os.sep
        cli("build", "--project", str(project), "--output", str(output), "--platform", "desktop")
        candidates = [p for p in output.rglob("*") if p.is_file() and os.access(p, os.X_OK) and
                      (p.parent.name == "MacOS" or (not p.suffix and p.parent == output))]
        if len(candidates) != 1:
            raise AssertionError(("Player executable", candidates, list(output.iterdir())[:18]))
        print("PASS built desktop player", candidates[0].name, flush=True)
        # Count gameplay frames after scene load.
        data = cli("run-headless", "--project", str(project), "--player", str(candidates[0]),
                   "--max-seconds", "12", "--max-frames", "50000", "--seed", "1", "--fixed-delta", "0.016666667", "--stop-on-error")
        if not all(marker in json.dumps(data) for marker in expected):
            raise AssertionError(data)
        print("PASS stand-alone Player three rooms and two-wave boss victory")
        again = cli("run-headless", "--project", str(project), "--player", str(candidates[0]),
                    "--max-seconds", "12", "--max-frames", "50000", "--seed", "1", "--fixed-delta", "0.016666667", "--stop-on-error")
        if "LEVEL_RELOADED=60" not in json.dumps(again):
            raise AssertionError(again)
        print("PASS independent second launch restores checkpoint, gold and rank")
    finally:
        if opened:
            cli("close", "--if-dirty", "save")
        for log in (project / "Logs").glob("*.log"):
            lines = log.read_text(errors="replace").splitlines()
            print("\n".join(s[:450] for s in [x for x in lines if "error" in x.lower() or "Exception:" in x][-12:]))


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="battle-", dir=base) as directory:
        validate(Path(directory), prepare_battle, attach_battle, ("BATTLE_CONTACTS=", "ARENA_WON="))
