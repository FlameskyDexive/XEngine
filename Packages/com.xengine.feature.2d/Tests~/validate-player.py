"""Install 2D Feature and exercise its Beacon Keep sample. Run via validate-effects-mac.py beacon."""
import json
from pathlib import Path
import runpy
import shutil
import tempfile

feature = Path(__file__).resolve().parents[1]
battle = runpy.run_path(str(feature.parent / "com.xengine.2d.sprite/Tests~/validate-player.py"))
base = "Samples/2D Feature/Beacon Keep"


def prepare(project, root, cli):
    # Resolve a single dependency through the editor, then use the installed sample,
    # including its .meta files, exactly as the Package Manager Samples tab does.
    version = json.loads((feature / "package.json").read_text())["version"]
    path = project / "Packages/manifest.json"
    manifest = json.loads(path.read_text()) if path.exists() else {}
    manifest.setdefault("dependencies", {})[feature.name] = version
    path.write_text(json.dumps(manifest))
    cli("open", "--headless", "--graphics", "metal")
    try:
        cache = project / "Library/PackageCache" / f"{feature.name}@{version}"
        metadata = json.loads((cache / "package.json").read_text())
        sample, = [s for s in metadata["samples"] if s["displayName"] == "Beacon Keep"]
        source = (cache / sample["path"]).resolve()
        assert source.is_relative_to(cache.resolve()) and source.is_dir()
        assert (source / "Resources/BeaconKeep/Actors.png").is_file()
        assert (source / "Resources/BeaconKeep/Landmarks.png").is_file()
        assert (source / "Resources/BeaconKeep/Crossing.png").is_file()
        assert (source / "Resources/BeaconKeep/Twilight.png").is_file()
        destination = Path("Samples") / metadata["displayName"] / sample["displayName"]
        assert destination.as_posix() == base
        assert not (project / "Assets" / destination).exists()
    finally:
        cli("close", "--if-dirty", "save")
    shutil.copytree(source, project / "Assets" / destination)
    scenes = project / "Assets" / destination / "Scenes"
    for scene in scenes.glob("*.scene"):
        assert f'"AssetPath": "{base}/Scenes/{scene.name}"' in scene.read_text()
    print("PASS 2D Feature", version, "installed with Beacon Keep in Samples")
    # Reuse the new project's startup scene GUID in the fixture only.
    shutil.copyfile(scenes / "BeaconWorld.scene", project / "Assets/Scenes/SampleScene.scene")
    (project / "Assets/BattleCheck.cs").write_text("""using System;
using XEngine.Runtime;
using XEngine.Samples.BeaconKeep;
public sealed class BattleCheck : MonoBehaviour
{
    private int _ticks;
    private bool _resume;
    private BeaconWorld2D _world = null!;
    private BeaconKeep2D? _demo;
    public override void OnEnable()
    {
        _world = GetComponent<BeaconWorld2D>()!;
        if (_world is null || GetComponent<BeaconRenderer2D>() is null)
            throw new InvalidOperationException("Invalid scene");
        _resume = System.IO.File.Exists(new ProgressStore(System.IO.Path.Combine(Application.PersistentDataPath, "Samples", "BeaconKeep")).FileFor(0));
    }
    public override void Update()
    {
        if (++_ticks == 8)
        {
            if (GameResources.Load<XEngine.Runtime.Resources.Texture2D>("BeaconKeep/Landmarks") is not { Width: 1536, Height: 1024 })
                throw new InvalidOperationException("Missing landmarks in Player");
            if (GameResources.Load<XEngine.Runtime.Resources.Texture2D>("BeaconKeep/Crossing") is not { Width: 1536, Height: 1024 } ||
                GameResources.Load<XEngine.Runtime.Resources.Texture2D>("BeaconKeep/Twilight") is not { Width: 1536, Height: 1024 })
                throw new InvalidOperationException("Missing platform scenery in Player");
            _world.TravelToDungeon();
        }
        if (_demo == null && _world.Dungeon is { } run)
        {
            if (!run.Preview || run.TopDown || run.Slot != 0 || run.AutoPlay)
                throw new InvalidOperationException("Invalid dungeon entry");
            _demo = run;
            // Enable saves only in this isolated project to exercise both launches.
            run.Preview = false;
            run.AutoPlay = true;
        }
        if (_ticks == 2200)
        {
            if (_demo == null) throw new InvalidOperationException("Did not reach the dungeon");
            if (GameResources.Load<XEngine.Runtime.Resources.Texture2D>("BeaconKeep/Actors") is not { Width: 1254, Height: 1254 })
                throw new InvalidOperationException("Missing fighter sheet in Player");
            var flow = _demo.Flow!;
            if (flow.State != LevelState2D.Completed || flow.Data.Rank!=2 || flow.Data.Gold!=60 || flow.Data.Checkpoint!="Light beacon")
                throw new InvalidOperationException("Level failed "+flow.State+" "+flow.LastError+" "+flow.Data.Room);
            flow.SaveAsync().GetAwaiter().GetResult();
            if (_resume) { Console.WriteLine("LEVEL_RELOADED="+flow.Data.Gold); return; }
            var game = _demo.GetComponent<TwinArenas2D>()!;
            if (game.Arena.State != EncounterState2D.Won || game.Transitions != 1 || game.Arena.Admissions == 0)
                throw new InvalidOperationException("Encounter failed " + game.Arena.State + " / hits " + game.Contacts);
            Console.WriteLine("ARENA_WON=" + game.Contacts);
        }
    }
}
""")
    return project / "Assets/Editor"


def attach(cli, project):
    scenes = project / "Assets" / base / "Scenes"
    assert len(list(scenes.glob("*.scene"))) == 4
    for scene in sorted(scenes.glob("*.scene")):
        cli("scene", "open", base + "/Scenes/" + scene.name)
    cli("scene", "open", "Scenes/SampleScene.scene")
    cli("component", "add", "Beacon Camera", "BattleCheck")
    print("PASS fresh project opened all four scenes")


with tempfile.TemporaryDirectory(prefix="beacon-", dir=battle["base"]) as directory:
    battle["validate"](Path(directory), prepare, attach, ("ARENA_WON=",))
