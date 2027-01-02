"""Check the two sample scripts against the teaching samples. Pass --sync to refresh them."""
import argparse
from pathlib import Path

package = Path(__file__).resolve().parents[1]
source = package / "Samples~/BeaconKeep"


def sync(update):
    # The two teaching samples remain usable separately. Isolate their types and menus
    # so importing the complete game alongside either earlier sample is safe.
    for pkg, folder, name in (("2d.encounters", "TwinArenas", "TwinArenas2D"),
                              ("2d.levels", "BeaconKeep", "BeaconKeep2D")):
        original = package.parent / ("com.xengine." + pkg) / "Samples~" / folder / (name + ".cs")
        body = original.read_text()
        header, marker, code = body.partition("/// <summary>")
        if not marker:
            raise ValueError(original)
        code = code.replace("Import Twin Arenas, then attach this component to an orthographic Renderer2D camera.",
                            "Open one of the included scenes to play.")
        code = code.replace('AddComponentMenu("Samples/', 'AddComponentMenu("Samples/Beacon Keep/')
        text = ("// Generated from " + original.relative_to(package.parent).as_posix() + " by Tests~/sync-beacon.py --sync\n"
                + header + "namespace XEngine.Samples.BeaconKeep;\n\n" + marker + code)
        target = source / "Scripts" / original.name
        if target.exists() and target.read_text() == text:
            continue
        if not update:
            raise SystemExit(f"{target} is stale. Run Tests~/sync-beacon.py --sync.")
        target.write_text(text)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sync", action="store_true")
    sync(parser.parse_args().sync)
