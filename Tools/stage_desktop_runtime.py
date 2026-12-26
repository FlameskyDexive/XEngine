"""Ship the desktop Player assemblies used by DesktopRuntimePayloadBuilder."""
import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
# DesktopBuildProfile currently targets Linux x64 on either Linux editor host.
BACKENDS = {
    "win-x64": ("vk", "d3d12", "d3d11", "vk-d3d11", "d3d12-d3d11"),
    "linux-x64": ("vk",),
    "osx-x64": ("mtl", "vk"),
    "osx-arm64": ("mtl", "vk"),
}


def verify_payload(folder, backend, video):
    parts = set(backend.split("-"))
    expected = {
        "XEngine.Runtime.dll": True,
        "Silk.NET.Windowing.Glfw.dll": True,
        "Silk.NET.Vulkan.dll": "vk" in parts,
        "Vortice.Direct3D12.dll": "d3d12" in parts,
        "Vortice.Direct3D11.dll": "d3d11" in parts,
        "Vortice.DXGI.dll": ("d3d12" in parts) or ("d3d11" in parts),
        "FFmpeg.AutoGen.dll": video,
        "Silk.NET.OpenGL.dll": False,
        "XEngine.Slang.dll": False,
        "Unwrapper.dll": False,
    }
    for name, required in expected.items():
        if (folder / name).is_file() != required:
            raise RuntimeError(f"{'Missing' if required else 'Unexpected'} {name} in {folder}")


def stage(rid, destination):
    target = "linux-x64" if rid == "linux-arm64" else rid
    for backend in BACKENDS[target]:
        parts = set(backend.split("-"))
        for video in (False, True):
            key = f"{target}-{backend}-{'video' if video else 'novideo'}"
            print(f"Building desktop Player runtime {key}", flush=True)
            with tempfile.TemporaryDirectory(prefix="xengine-desktop-") as scratch:
                output = Path(scratch) / "publish"
                # Use publish to collect the runtime dependency closure without the
                # editor's build tools. IsDesktopPlayerBuild disables runtime compilers,
                # OpenGL, WebGPU and WebGL2 by default.
                subprocess.run([
                    "dotnet", "publish", "XEngine.Runtime/XEngine.Runtime.csproj",
                    "-c", "Release", "-r", target, "--self-contained", "false",
                    "-p:IsDesktopPlayerBuild=true",
                    f"-p:DesktopPlayerIntermediateRoot={Path(scratch).as_posix()}/obj/",
                    f"-p:XEngineIncludeVulkan={'vk' in parts}",
                    f"-p:XEngineIncludeD3D12={'d3d12' in parts}",
                    f"-p:XEngineIncludeD3D11={'d3d11' in parts}",
                    f"-p:XEngineIncludeMetal={'mtl' in parts}",
                    f"-p:XEngineIncludeVideo={video}",
                    "-p:GenerateDocumentationFile=false", "-p:XEngineEnableAnalyzers=false",
                    "-o", str(output), "--nologo", "-v:minimal",
                ], cwd=ROOT, check=True)

                # Players copy native libraries separately for their target platform.
                folder = destination / key
                folder.mkdir(parents=True, exist_ok=True)
                for dll in output.glob("*.dll"):
                    if dll.name != "glfw3.dll":
                        shutil.copy2(dll, folder)
                verify_payload(folder, backend, video)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", required=True, choices=[*BACKENDS, "linux-arm64"])
    parser.add_argument("--destination", type=Path, required=True)
    args = parser.parse_args()
    stage(args.rid, args.destination)
