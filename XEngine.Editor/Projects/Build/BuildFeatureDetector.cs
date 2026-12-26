// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

using ImageMagick;

using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime.Capture;
using XEngine.Runtime.RHI;

namespace XEngine.Editor.Build;

/// <summary>Controls whether native FFmpeg video codecs and bindings are packaged into a Player.</summary>
public enum VideoCodecPackagingMode
{
    /// <summary>Ship video codecs only when the build includes VideoClip assets, VideoPlayer components, or script references.</summary>
    Auto = 0,
    /// <summary>Always package native video codecs (use when playing remotely downloaded videos without static references).</summary>
    Always = 1,
    /// <summary>Never package native video codecs.</summary>
    Never = 2,
}

/// <summary>Target desktop graphics backends compiled and packaged into a Desktop Player.</summary>
[Flags]
public enum DesktopGraphicsBackends
{
    /// <summary>Platform default single primary backend (Windows/Linux: Vulkan; macOS: Metal with Vulkan fallback).</summary>
    Auto = 0,
    Vulkan = 1 << 0,
    Direct3D12 = 1 << 1,
    Metal = 1 << 2,
    OpenGL = 1 << 3,
    WebGPU = 1 << 4,
    Direct3D11 = 1 << 5,
}

/// <summary>
/// Inspects collected build assets and user script assemblies to determine which optional heavy
/// runtime subsystems (FFmpeg video codecs, extra graphics backends) are required by a Player.
/// </summary>
internal static class BuildFeatureDetector
{
    private static readonly string[] s_videoExtensions = [".mp4", ".mov", ".m4v", ".webm", ".mkv"];
    private static readonly byte[] s_videoPlayerMarker = Encoding.UTF8.GetBytes("VideoPlayer");
    private static readonly byte[] s_videoClipMarker = Encoding.UTF8.GetBytes("VideoClip");
    private static readonly byte[] s_videoImageBindingMarker = Encoding.UTF8.GetBytes("VideoImageBinding");

    internal static bool ShouldIncludeVideoCodecs(
        VideoCodecPackagingMode mode,
        IReadOnlyCollection<Guid> collectedAssets,
        Project project,
        IReadOnlyList<ScriptCompiler.BuildAssembly>? buildAssemblies = null)
    {
        if (mode == VideoCodecPackagingMode.Always)
            return true;
        if (mode == VideoCodecPackagingMode.Never)
            return false;

        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db != null)
        {
            foreach (Guid guid in collectedAssets)
            {
                AssetEntry? entry = db.GetEntry(guid);
                if (entry == null)
                    continue;

                if (IsVideoAssetEntry(entry))
                    return true;

                // Scene / Prefab binary caches embed component type names (e.g. VideoPlayer, VideoClip).
                string ext = Path.GetExtension(entry.Path);
                if (ext.Equals(".scene", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    string cachePath = Path.Combine(project.CachePath, $"{guid}.asset");
                    if (FileContainsVideoMarker(cachePath))
                        return true;
                }
            }
        }

        if (buildAssemblies != null)
        {
            for (int i = 0; i < buildAssemblies.Count; i++)
            {
                // Built-in engine packages (such as XEngine.XGUI.Runtime containing VideoImageBinding)
                // reference VideoPlayer as optional UI glue; only treat them as video users when an
                // actual scene/prefab instantiates their component (caught above), not merely because
                // the UI package is installed.
                if (IsBuiltInEnginePackageAssembly(buildAssemblies[i].Name))
                    continue;
                if (AssemblyReferencesVideo(buildAssemblies[i].DllPath))
                    return true;
            }
        }

        return false;
    }

    internal static bool IsBuiltInEnginePackageAssembly(string? assemblyName) =>
        !string.IsNullOrWhiteSpace(assemblyName) &&
        assemblyName.StartsWith("XEngine.", StringComparison.OrdinalIgnoreCase);

    internal static DesktopGraphicsBackends FilterDesktopBackends(DesktopGraphicsBackends backends, BuildTarget platform)
    {
        if (platform != BuildTarget.Windows)
            backends &= ~(DesktopGraphicsBackends.Direct3D12 | DesktopGraphicsBackends.Direct3D11);
        if (platform != BuildTarget.MacOS)
            backends &= ~DesktopGraphicsBackends.Metal;
        return backends;
    }

    internal static DesktopGraphicsBackends ResolveDesktopBackends(
        DesktopBuildProfile profile,
        bool hasMetalCompiler)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var explicitSelection = FilterDesktopBackends(profile.GraphicsBackends, profile.Platform);
        if (!hasMetalCompiler)
            explicitSelection &= ~DesktopGraphicsBackends.Metal;
        if (explicitSelection != DesktopGraphicsBackends.Auto)
            return explicitSelection;

        return profile.Platform switch
        {
            BuildTarget.MacOS => hasMetalCompiler ? DesktopGraphicsBackends.Metal : DesktopGraphicsBackends.Vulkan,
            BuildTarget.Linux => DesktopGraphicsBackends.Vulkan,
            _ => DesktopGraphicsBackends.Vulkan,
        };
    }

    internal static GraphicsBackend ResolvePrimaryDesktopBackend(DesktopGraphicsBackends backends, BuildTarget platform)
    {
        GraphicsBackend[] order = ResolveDesktopBackendFallbackOrder(backends, platform);
        return order.Length > 0 ? order[0] : GraphicsBackend.Vulkan;
    }

    internal static GraphicsBackend[] ResolveDesktopBackendFallbackOrder(DesktopGraphicsBackends backends, BuildTarget platform)
    {
        var list = new List<GraphicsBackend>(4);
        if (platform == BuildTarget.MacOS && backends.HasFlag(DesktopGraphicsBackends.Metal))
            list.Add(GraphicsBackend.Metal);
        if (backends.HasFlag(DesktopGraphicsBackends.Vulkan))
            list.Add(GraphicsBackend.Vulkan);
        if (platform == BuildTarget.Windows && backends.HasFlag(DesktopGraphicsBackends.Direct3D12))
            list.Add(GraphicsBackend.Direct3D12);
        if (platform == BuildTarget.Windows && backends.HasFlag(DesktopGraphicsBackends.Direct3D11))
            list.Add(GraphicsBackend.Direct3D11);
        if (backends.HasFlag(DesktopGraphicsBackends.WebGPU))
            list.Add(GraphicsBackend.WebGPU);
        if (backends.HasFlag(DesktopGraphicsBackends.OpenGL))
            list.Add(GraphicsBackend.OpenGL);
        if (list.Count == 0)
            list.Add(GraphicsBackend.Vulkan);
        return list.ToArray();
    }

    internal static bool IsVideoNativeLibrary(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return false;
        return fileName.StartsWith("avcodec", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("avformat", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("avfilter", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("avutil", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("swscale", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("swresample", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libavcodec", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libavformat", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libavfilter", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libavutil", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libswscale", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libswresample", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("FFmpeg-", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsWebGpuNativeLibrary(string fileName) =>
        !string.IsNullOrEmpty(fileName) &&
        (fileName.StartsWith("wgpu_native", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("libwgpu_native", StringComparison.OrdinalIgnoreCase));

    /// <summary>Native libraries that are editor-only or obsolete and must never enter Players.</summary>
    internal static bool IsObsoleteOrEditorOnlyNativeLibrary(string fileName) =>
        !string.IsNullOrEmpty(fileName) &&
        (fileName.StartsWith("Magick.Native-", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("soft_oal", StringComparison.OrdinalIgnoreCase) ||
         fileName.Equals("OpenAL32.dll", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("libopenal", StringComparison.OrdinalIgnoreCase));

    private static bool IsVideoAssetEntry(AssetEntry entry)
    {
        if (string.Equals(entry.ImporterType, "VideoImporter", StringComparison.OrdinalIgnoreCase) ||
            (entry.MainAssetTypeName?.Contains("VideoClip", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return true;
        }

        string ext = Path.GetExtension(entry.Path);
        for (int i = 0; i < s_videoExtensions.Length; i++)
        {
            if (ext.Equals(s_videoExtensions[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool FileContainsVideoMarker(string path)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
            return bytes.IndexOf(s_videoPlayerMarker) >= 0 ||
                bytes.IndexOf(s_videoClipMarker) >= 0 ||
                bytes.IndexOf(s_videoImageBindingMarker) >= 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool AssemblyReferencesVideo(string dllPath)
    {
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
            return false;
        try
        {
            using FileStream stream = File.OpenRead(dllPath);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return false;
            MetadataReader reader = pe.GetMetadataReader();
            foreach (TypeReferenceHandle handle in reader.TypeReferences)
            {
                TypeReference typeRef = reader.GetTypeReference(handle);
                string ns = reader.GetString(typeRef.Namespace);
                if (ns.Equals("XEngine.Runtime.Video", StringComparison.Ordinal) ||
                    ns.StartsWith("FFmpeg.AutoGen", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Produces compact, deterministic PNG launcher icons for mobile exports instead of copying the
/// uncompressed 1.39 MB high-res editor splash PNG verbatim into every APK and HAP.
/// </summary>
internal static class MobileBrandingIcon
{
    internal const int DefaultLauncherEdge = 256;
    private static byte[]? s_cachedDefaultPng;

    internal static byte[] GetDefaultLauncherPng()
    {
        if (s_cachedDefaultPng != null)
            return s_cachedDefaultPng;

        using Stream? source = typeof(MobileBrandingIcon).Assembly
            .GetManifestResourceStream("XEngine.Editor.Resources.xengine.png");
        if (source == null)
            throw new InvalidOperationException("Missing embedded XEngine launcher icon.");

        using var image = new MagickImage(source);
        image.ColorType = ColorType.TrueColorAlpha;
        byte[] rgba = image.GetPixels().ToByteArray(PixelMapping.RGBA)
            ?? throw new InvalidOperationException("Embedded launcher icon exposes no pixels.");
        byte[] resized = DesktopBranding.Resample(rgba, checked((int)image.Width), checked((int)image.Height), DefaultLauncherEdge);
        s_cachedDefaultPng = PngEncoder.Encode(resized, DefaultLauncherEdge, DefaultLauncherEdge);
        return s_cachedDefaultPng;
    }
}
