"""Stage the build SDK for a target RID, verifying Microsoft's release SHA-512."""
import argparse
import hashlib
import json
import pathlib
import tarfile
import tempfile
import urllib.request
import zipfile


def stage(rid, version, destination):
    parts = version.split(".")
    channel = f"{parts[0]}.{parts[1]}" if len(parts) >= 2 else "11.0"
    metadata_url = f"https://builds.dotnet.microsoft.com/dotnet/release-metadata/{channel}/releases.json"
    with urllib.request.urlopen(metadata_url, timeout=60) as response:
        metadata = json.load(response)
    candidates = [sdk for release in metadata["releases"]
                  for sdk in release.get("sdks", [release.get("sdk", {})])
                  if sdk.get("version") == version]
    files = [item for sdk in candidates for item in sdk["files"]
             if item["rid"] == rid and item["url"].endswith((".zip", ".tar.gz"))]
    if not files:
        raise RuntimeError(f"No SDK {version} archive for {rid}")
    item = files[0]
    destination = pathlib.Path(destination)
    destination.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as temp:
        archive = pathlib.Path(temp) / "sdk.archive"
        digest = hashlib.sha512()
        with urllib.request.urlopen(item["url"], timeout=120) as response, archive.open("wb") as output:
            while chunk := response.read(1024 * 1024):
                digest.update(chunk)
                output.write(chunk)
        if digest.hexdigest().lower() != item["hash"].lower():
            raise RuntimeError("SDK SHA-512 mismatch")
        if item["url"].endswith(".zip"):
            with zipfile.ZipFile(archive) as payload:
                payload.extractall(destination)
        else:
            with tarfile.open(archive) as payload:
                payload.extractall(destination, filter="data")
    host = destination / ("dotnet.exe" if rid.startswith("win-") else "dotnet")
    if not host.is_file() or not (destination / "sdk" / version).is_dir():
        raise RuntimeError("Incomplete SDK payload")
    (destination / "xengine-sdk.json").write_text(json.dumps({
        "version": version, "rid": rid, "url": item["url"], "sha512": item["hash"]
    }, indent=2), encoding="utf-8")
    print(f"Verified and staged .NET SDK {version} for {rid}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--destination", required=True)
    args = parser.parse_args()
    stage(args.rid, args.version, args.destination)
