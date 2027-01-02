#!/usr/bin/env python3
"""Check the 2D Feature release before publishing. Optionally inspect the actual npm archives."""
import argparse
import json
from pathlib import Path
import tarfile
import uuid


ROOT = Path(__file__).resolve().parents[1] / "Packages"
FEATURE = "com.xengine.feature.2d"
# These independent dependencies are consumed at their existing registry versions.
EXTERNAL = {"com.xengine.nodeplay", "com.xengine.camerarig"}
IMPORTERS = {".cs": "ScriptImporter", ".asmdef": "AssemblyDefinitionImporter"}


def manifests():
    packages = {}

    def visit(name, stack):
        if name in stack or not name.startswith("com.xengine.") or "/" in name or "\\" in name:
            raise ValueError(f"Invalid dependency path {stack + [name]}")
        if name not in packages:
            data = json.loads((ROOT / name / "package.json").read_text(encoding="utf-8-sig"))
            if data["name"] != name:
                raise ValueError(f"Name mismatch in {name}")
            for dep, version in data.get("dependencies", {}).items():
                if visit(dep, stack + [name]) != version:
                    raise ValueError(f"{name} requires {dep}@{version}, check the local version")
            packages[name] = data
        return packages[name]["version"]

    visit(FEATURE, [])
    return packages


def payload(root):
    for path in root.rglob("*"):
        rel = path.relative_to(root)
        if any(s.startswith(".") or s in {"bin", "obj", "Tests~", "__pycache__"} for s in rel.parts):
            continue
        if path.is_symlink():
            raise ValueError(f"Unexpected symlink {path}")
        if path.is_file():
            yield rel


def check_sources(name, seen, fix, errors):
    root = ROOT / name
    for rel in sorted(payload(root)):
        # Match PackageManager.IsUnderIgnoredPackageDir and EditorAssetBackend's doc exclusions.
        if any(s.endswith("~") for s in rel.parts[:-1]) and name != FEATURE:
            continue
        path = root / rel
        if rel.suffix.lower() == ".meta":
            meta = json.loads(path.read_text(encoding="utf-8-sig"))
            guid = uuid.UUID(meta["guid"])
            if not guid.int or guid in seen:
                errors.append(f"{path}: empty or duplicate GUID {guid} (also {seen.get(guid)})")
            seen[guid] = path
            asset = path.with_suffix("")
            importer = IMPORTERS.get(asset.suffix.lower())
            if not asset.exists() or (importer and (meta.get("importer"), meta.get("importerVersion")) != (importer, 1)):
                errors.append(f"{path}: missing asset or incorrect importer")
        elif rel.suffix.lower() != ".md" and rel.name.lower() not in {"package.json", "license", "license.txt"}:
            companion = Path(str(path) + ".meta")
            if companion.exists():
                continue
            importer = IMPORTERS.get(rel.suffix.lower())
            if fix and importer:
                identity = f"xengine://packages/{name}/{rel.as_posix()}"
                data = dict(guid=str(uuid.uuid5(uuid.NAMESPACE_URL, identity)), importer=importer, importerVersion=1)
                with companion.open("x", encoding="utf-8") as stream:
                    stream.write(json.dumps(data, indent=2) + "\n")
            else:
                errors.append(f"{name}/{rel}: missing .meta")


def check_archive(directory, name, manifest):
    def npm(key):
        return "@inxep/" + key.removeprefix("com.xengine.")

    expected = dict(manifest, name=npm(name))
    if "dependencies" in manifest:
        expected["dependencies"] = {npm(k): v for k, v in manifest["dependencies"].items()}
    archive = directory / f"inxep-{name.removeprefix('com.xengine.')}-{manifest['version']}.tgz"
    files = {"package/" + rel.as_posix(): ROOT / name / rel for rel in payload(ROOT / name)}
    with tarfile.open(archive, "r:gz") as tar:
        for member in tar:
            if not member.isfile() or member.name not in files:
                raise ValueError(f"{archive.name}: unexpected or duplicate entry {member.name}")
            source = files.pop(member.name)
            data = tar.extractfile(member).read()
            if member.name == "package/package.json":
                if json.loads(data) != expected:
                    raise ValueError(f"{archive.name}: invalid npm manifest or dependency pins")
            elif source.read_bytes() != data:
                raise ValueError(f"{archive.name}: changed {member.name}")
    if files:
        raise ValueError(f"{archive.name}: missing {', '.join(sorted(files))}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--fix-missing", action="store_true", help="Only create missing script and asmdef companions")
    parser.add_argument("--tarballs", type=Path, help="Directory of packed release candidates (without Tests~)")
    args = parser.parse_args()
    release = {k: v for k, v in manifests().items() if k not in EXTERNAL}
    if args.fix_missing:
        for name in release:
            check_sources(name, {}, True, [])
    seen, errors = {}, []
    for name in release:
        check_sources(name, seen, False, errors)
    if errors:
        raise SystemExit("\n".join(errors))
    if args.tarballs:
        for name, manifest in release.items():
            check_archive(args.tarballs, name, manifest)
    print(f"Checked {len(release)} packages, {len(seen)} unique GUIDs, "
          f"{len(release) if args.tarballs else 0} npm archives")


if __name__ == "__main__":
    main()
