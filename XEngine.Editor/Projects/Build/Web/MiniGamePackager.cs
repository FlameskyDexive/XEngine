// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

internal enum MiniGamePlatformKind
{
    WeChat = 0,
    Douyin = 1,
}

internal sealed record MiniGamePackOptions(
    MiniGamePlatformKind Platform,
    bool PreferBrotliOnly = false,
    string DeviceOrientation = "landscape",
    bool EnableIOSHighPerformanceMode = true,
    string? CdnBaseUrl = null,
    int DownloadTimeoutMs = MiniGamePlatformRegistry.DefaultMiniGameDownloadTimeoutMs,
    float MaxDevicePixelRatio = 2.0f,
    MiniGamePlatformDescriptor? Descriptor = null)
{
    internal MiniGamePlatformDescriptor ResolveDescriptor() =>
        Descriptor ?? MiniGamePlatformRegistry.Get(Platform);
}

/// <summary>
/// Unified code/subpackage packager for WeChat and Douyin mini-games from published <c>_framework</c>:
/// native wasm stays in <c>&lt;platform&gt;/wasm/</c> (main package, path instantiate);
/// ESM glue is rewritten to CommonJS and packed with Webcil assemblies into
/// <c>dotnet</c> / <c>dotnet2</c> / … code subpackages (&lt;= 3.5 MiB each).
/// </summary>
internal static class MiniGamePackager
{
    internal const long SubpackagePackBudgetBytes = WeChatMiniGamePackager.SubpackagePackBudgetBytes;
    internal const string FirstCodeSubpackage = WeChatMiniGamePackager.FirstCodeSubpackage;
    internal const string BootManifestFileName = WeChatMiniGamePackager.BootManifestFileName;
    internal const string AssemblyMapFileName = WeChatMiniGamePackager.AssemblyMapFileName;

    internal static WeChatPackageLayout Pack(
        string frameworkDirectory,
        string miniGameDirectory,
        MiniGamePackOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(frameworkDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(miniGameDirectory);
        ArgumentNullException.ThrowIfNull(options);
        if (!Directory.Exists(frameworkDirectory))
            throw new DirectoryNotFoundException("Published _framework was not found at " + frameworkDirectory);

        Directory.CreateDirectory(miniGameDirectory);
        int nativeCopied = WebPublishPlanner.CopyMiniGameRuntimeAliases(
            frameworkDirectory,
            miniGameDirectory,
            preferBrotliOnly: options.PreferBrotliOnly);
        ClearCodeSubpackages(miniGameDirectory);

        var jsModules = new List<string>();
        var assemblies = new List<string>();
        foreach (string file in Directory.EnumerateFiles(frameworkDirectory))
        {
            string name = Path.GetFileName(file);
            switch (WeChatMiniGamePackager.Classify(name))
            {
                case WeChatPackKind.JsModule:
                    jsModules.Add(file);
                    break;
                case WeChatPackKind.Assembly:
                    assemblies.Add(file);
                    break;
            }
        }

        jsModules.Sort(StringComparer.Ordinal);
        assemblies.Sort(StringComparer.Ordinal);

        var packs = new List<CodePack>();
        var first = new CodePack(FirstCodeSubpackage);
        packs.Add(first);
        var jsDestNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in jsModules)
        {
            string destName = WeChatMiniGamePackager.StableJsFileName(Path.GetFileName(file));
            if (!jsDestNames.Add(destName))
                continue;
            AddToPack(first, file, transformJs: true, destFileName: destName);
        }

        int packIndex = 0;
        foreach (string file in assemblies)
        {
            long size = new FileInfo(file).Length;
            if (packs[packIndex].Bytes > 0 &&
                packs[packIndex].Bytes + size > SubpackagePackBudgetBytes)
            {
                packIndex++;
                packs.Add(new CodePack(FirstCodeSubpackage + (packIndex + 1).ToString()));
            }

            AddToPack(packs[packIndex], file, transformJs: false);
        }

        var roots = new List<string>(packs.Count);
        int transformed = 0;
        int copiedAssemblies = 0;
        foreach (CodePack pack in packs)
        {
            string destDir = Path.Combine(miniGameDirectory, pack.Name);
            Directory.CreateDirectory(destDir);
            roots.Add(pack.Name + "/");
            foreach (PackFile entry in pack.Files)
            {
                string destName = string.IsNullOrEmpty(entry.DestFileName)
                    ? Path.GetFileName(entry.Source)
                    : entry.DestFileName;
                string dest = Path.Combine(destDir, destName);
                if (entry.TransformJs)
                {
                    string source = File.ReadAllText(entry.Source);
                    string relative = pack.Name + "/" + destName;
                    File.WriteAllText(dest, WeChatEsmCommonJs.ToCommonJs(
                        source,
                        WeChatEsmCommonJs.ImportMetaUrlFor(relative)));
                    transformed++;
                }
                else
                {
                    File.Copy(entry.Source, dest, overwrite: true);
                    copiedAssemblies++;
                }
            }
        }

        MiniGamePlatformDescriptor descriptor = options.ResolveDescriptor();
        bool hasBr = File.Exists(Path.Combine(miniGameDirectory, "wasm", "dotnet.native.wasm.br"));
        WriteBootManifest(miniGameDirectory, roots, hasBr ? "wasm/dotnet.native.wasm.br" : "wasm/dotnet.native.wasm", options, descriptor);
        WriteAssemblyMap(miniGameDirectory, packs);
        RewriteGameJson(miniGameDirectory, roots, options, descriptor);
        if (descriptor.RequiresSubpackageEntryJs)
            WriteSubpackageEntryJs(miniGameDirectory, roots);

        WebHostTemplates.WriteMiniGameHostFiles(
            miniGameDirectory,
            descriptor,
            options.CdnBaseUrl,
            options.MaxDevicePixelRatio);

        return new WeChatPackageLayout(nativeCopied, transformed, copiedAssemblies, roots);
    }

    private static void ClearCodeSubpackages(string miniGameDirectory)
    {
        foreach (string dir in Directory.GetDirectories(miniGameDirectory))
        {
            string name = Path.GetFileName(dir);
            if (!name.StartsWith("dotnet", StringComparison.Ordinal) ||
                !WebPackageSizeReport.IsMiniGameSubpackageRelative(name))
            {
                continue;
            }

            foreach (string file in Directory.GetFiles(dir))
            {
                string fileName = Path.GetFileName(file);
                if (fileName is ".keep" or ".gitkeep")
                    continue;
                File.Delete(file);
            }
        }
    }

    private static void AddToPack(CodePack pack, string file, bool transformJs, string? destFileName = null)
    {
        pack.Files.Add(new PackFile(file, transformJs, destFileName));
        pack.Bytes += new FileInfo(file).Length;
    }

    private static void WriteAssemblyMap(string miniGameDirectory, IReadOnlyList<CodePack> packs)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var subpackages = new List<object>(packs.Count);
        foreach (CodePack pack in packs)
        {
            subpackages.Add(new
            {
                name = pack.Name,
                root = pack.Name + "/",
            });
            foreach (PackFile entry in pack.Files)
            {
                string destName = string.IsNullOrEmpty(entry.DestFileName)
                    ? Path.GetFileName(entry.Source)
                    : entry.DestFileName;
                string rel = pack.Name + "/" + destName;
                files[destName] = rel;
                string? unhashed = WeChatMiniGamePackager.StripAssemblyFingerprint(destName);
                if (unhashed is not null)
                    files.TryAdd(unhashed, rel);
            }
        }

        File.WriteAllText(
            Path.Combine(miniGameDirectory, AssemblyMapFileName),
            JsonSerializer.Serialize(
                new { subpackages, files },
                new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void WriteBootManifest(
        string miniGameDirectory,
        IReadOnlyList<string> roots,
        string nativeWasmRelative,
        MiniGamePackOptions options,
        MiniGamePlatformDescriptor descriptor)
    {
        string first = Path.Combine(miniGameDirectory, FirstCodeSubpackage);
        Directory.CreateDirectory(first);
        File.WriteAllText(
            Path.Combine(first, BootManifestFileName),
            JsonSerializer.Serialize(
                new
                {
                    platform = descriptor.DisplayName,
                    platformId = descriptor.Id,
                    nativeWasm = nativeWasmRelative,
                    loader = FirstCodeSubpackage + "/dotnet.js",
                    importMetaUrl = WeChatEsmCommonJs.ImportMetaUrlFor(FirstCodeSubpackage + "/dotnet.js"),
                    codeSubpackages = roots,
                    cdnBaseUrl = options.CdnBaseUrl ?? string.Empty,
                },
                new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void RewriteGameJson(
        string miniGameDirectory,
        IReadOnlyList<string> codeRoots,
        MiniGamePackOptions options,
        MiniGamePlatformDescriptor descriptor)
    {
        string path = Path.Combine(miniGameDirectory, "game.json");
        int timeoutMs = options.DownloadTimeoutMs > 0 ? options.DownloadTimeoutMs : descriptor.DefaultDownloadTimeoutMs;
        JsonObject root;
        if (File.Exists(path))
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
        }
        else
        {
            string fallback = descriptor.SubTarget == WebSubTarget.Douyin
                ? WebHostTemplates.CreateDouyinGameJson(options.DeviceOrientation, options.EnableIOSHighPerformanceMode, timeoutMs)
                : WebHostTemplates.CreateWeChatGameJson(options.DeviceOrientation, options.EnableIOSHighPerformanceMode, timeoutMs);
            root = JsonNode.Parse(fallback) as JsonObject ?? new JsonObject();
        }

        if (!string.IsNullOrWhiteSpace(options.DeviceOrientation))
            root["deviceOrientation"] = options.DeviceOrientation;
        root["enableIOSHighPerformanceMode"] = options.EnableIOSHighPerformanceMode;
        if (root["networkTimeout"] is JsonObject netTimeout)
            netTimeout["downloadFile"] = timeoutMs;

        var subpackages = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string codeRoot in codeRoots)
        {
            string name = codeRoot.TrimEnd('/');
            if (!seen.Add(name))
                continue;
            subpackages.Add(new JsonObject
            {
                ["name"] = name,
                ["root"] = name.EndsWith('/') ? name : name + "/",
            });
        }

        if (seen.Add("cdn"))
        {
            subpackages.Add(new JsonObject
            {
                ["name"] = "cdn",
                ["root"] = "cdn/",
            });
        }

        root["subpackages"] = subpackages;
        if (root["workers"] is JsonValue workers &&
            workers.TryGetValue(out string? workersPath) &&
            string.IsNullOrWhiteSpace(workersPath))
        {
            root.Remove("workers");
        }

        File.WriteAllText(
            path,
            root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void WriteSubpackageEntryJs(string miniGameDirectory, IReadOnlyList<string> codeRoots)
    {
        string stub = WebHostTemplates.CreateWeChatSubpackageGameJs();
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cdn" };
        foreach (string codeRoot in codeRoots)
        {
            string name = codeRoot.TrimEnd('/', '\\');
            if (!string.IsNullOrEmpty(name))
                dirs.Add(name);
        }

        foreach (string name in dirs)
        {
            string destDir = Path.Combine(miniGameDirectory, name);
            Directory.CreateDirectory(destDir);
            File.WriteAllText(Path.Combine(destDir, "game.js"), stub);
        }
    }

    private sealed class CodePack
    {
        internal CodePack(string name)
        {
            Name = name;
        }

        internal string Name { get; }
        internal long Bytes { get; set; }
        internal List<PackFile> Files { get; } = new();
    }

    private readonly record struct PackFile(string Source, bool TransformJs, string? DestFileName);
}
