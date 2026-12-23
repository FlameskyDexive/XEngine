#!/bin/sh
set -eu

# MSBuild records absolute output paths. Mixing a symlink and its target in one
# project graph can make incremental cleanup remove a dependency's ref DLL.
root="$(CDPATH= cd -P "$(dirname "$0")/.." && pwd -P)"
logs="$root/Build/Logs"
mkdir -p "$logs"
build_log="$logs/vulkan-build.log"
run_log="$logs/vulkan-editor.log"

# Keep compiler and NuGet diagnostics available without flooding the terminal.
(
    cd -P "$root"
    dotnet build XEngine.Editor/XEngine.Editor.csproj -c Debug --nologo --tl:off
) >"$build_log" 2>&1 || {
    status=$?
    awk 'tolower($0) ~ /: (error |错误 )|not found|failed to/ && !seen[$0]++ {print; if (++n == 15) exit}' "$build_log" >&2
    printf 'XEngine 构建失败，完整日志见 %s\n' "$build_log" >&2
    exit "$status"
}

# GLFW loads Vulkan by name before the engine opens its own Vulkan context.
for prefix in "${HOMEBREW_PREFIX:-/opt/homebrew}" /usr/local; do
    driver="$prefix/etc/vulkan/icd.d/MoltenVK_icd.json"
    if [ -f "$prefix/lib/libvulkan.1.dylib" ] && [ -f "$driver" ]; then
        export DYLD_FALLBACK_LIBRARY_PATH="$prefix/lib:${DYLD_FALLBACK_LIBRARY_PATH:-/usr/local/lib:/usr/lib}"
        if [ -z "${VK_DRIVER_FILES:-}" ] && [ -z "${VK_ICD_FILENAMES:-}" ]; then
            export VK_DRIVER_FILES="$driver"
        fi
        break
    fi
done

# Keep the project picker and any child editor processes on Vulkan.
export XENGINE_NO_HUB_HANDOFF=1
export XENGINE_GRAPHICS_BACKEND=vulkan
editor="$root/Build/Editor/Debug/net10.0/XEngine.Editor"
# Command-line tools and the stdio server need their normal input/output streams.
for arg in "$@"; do
    case "$arg" in
        --help|-help|-h|--hub-info|--hub-command|--serve|--buildmode|-build|-b|--refresh-assets|\
        --import-android-toolchain|--resolve-android-toolchain|--verify-android-toolchain-lock|\
        --import-harmonyos-bundle|--resolve-harmonyos-sdk|--install-platform-tools)
            exec "$editor" "$@" ;;
    esac
done

"$editor" "$@" >"$run_log" 2>&1 || {
    status=$?
    grep -iE 'Unhandled exception|error:|^Exception|^dyld|not found|Permission denied' "$run_log" | head -8 >&2
    printf 'XEngine 异常退出（%s），完整日志见 %s\n' "$status" "$run_log" >&2
    exit "$status"
}
