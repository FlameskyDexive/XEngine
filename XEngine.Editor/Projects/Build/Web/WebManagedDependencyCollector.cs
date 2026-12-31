// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;

namespace XEngine.Editor.Build.Web;

internal sealed record WebManagedAssemblyInput(
    string Name,
    string SourcePath,
    string Role);

/// <summary>
/// Collects user script assemblies and managed plugins eligible for <see cref="BuildPlatforms.Web"/>
/// and rejects forbidden desktop / editor / runtime-compiler assemblies.
/// </summary>
internal static class WebManagedDependencyCollector
{
    private static readonly string[] s_forbiddenPrefixes =
    [
        "XEngine.Editor",
        "XEngine.Slang",
        "ImageMagick",
        "Magick.NET",
        "FFmpeg.AutoGen",
        "Silk.NET.GLFW",
        "Silk.NET.Input",
        "Silk.NET.OpenAL",
        "Silk.NET.Vulkan",
        "Silk.NET.Windowing",
        "Vortice.",
    ];

    internal static IReadOnlyList<WebManagedAssemblyInput> Collect(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var selected = new Dictionary<string, WebManagedAssemblyInput>(StringComparer.OrdinalIgnoreCase);

        List<ScriptCompiler.BuildAssembly> userAssemblies = ScriptCompiler.GetBuildAssemblies(
            project,
            BuildPlatforms.Web);
        for (int i = 0; i < userAssemblies.Count; i++)
        {
            ScriptCompiler.BuildAssembly assembly = userAssemblies[i];
            AddIfAllowed(selected, new WebManagedAssemblyInput(
                assembly.Name,
                assembly.DllPath,
                "user-assembly"));
        }

        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<PluginInfo> plugins = PluginScanner.ScanAll(project);
        for (int i = 0; i < plugins.Count; i++)
        {
            PluginInfo plugin = plugins[i];
            if (!plugin.IsManaged)
                continue;

            string name = GetAssemblyName(plugin.AbsolutePath);
            if (!plugin.AppliesToBuild(BuildPlatforms.Web))
            {
                excluded.Add(name);
                continue;
            }
            AddIfAllowed(selected, new WebManagedAssemblyInput(
                name,
                plugin.AbsolutePath,
                "managed-plugin"));
        }

        foreach (ScriptCompiler.BuildAssembly assembly in userAssemblies)
            CollectScriptDependencies(assembly.DllPath, selected, excluded);

        var result = new List<WebManagedAssemblyInput>(selected.Values);
        result.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
        return result;
    }

    // ProjectReference and PackageReference entries introduced by Directory.Build.props
    // must survive ILLink and be available to the Mono AOT compiler. The shared script
    // folder also contains the editor and desktop engine, so use each game's .deps.json.
    private static void CollectScriptDependencies(
        string source,
        Dictionary<string, WebManagedAssemblyInput> selected,
        HashSet<string> excluded)
    {
        string manifest = Path.ChangeExtension(source, ".deps.json");
        if (!File.Exists(manifest))
            return;
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        JsonElement root = document.RootElement;
        JsonElement libraries = root.GetProperty("libraries");
        string target = root.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        string directory = Path.GetDirectoryName(source)!;
        foreach (JsonProperty library in root.GetProperty("targets").GetProperty(target).EnumerateObject())
        {
            if (!libraries.TryGetProperty(library.Name, out JsonElement definition) ||
                definition.GetProperty("type").GetString() is not ("project" or "package") ||
                !library.Value.TryGetProperty("runtime", out JsonElement runtime))
                continue;
            foreach (JsonProperty asset in runtime.EnumerateObject())
            {
                string file = Path.GetFileName(asset.Name);
                string name = Path.GetFileNameWithoutExtension(file);
                if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    selected.ContainsKey(name) || excluded.Contains(name))
                    continue;
                AddIfAllowed(selected, new(name, Path.Combine(directory, file), "script-dependency"));
            }
        }
    }

    internal static bool IsForbidden(string assemblyName)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
            return false;

        for (int i = 0; i < s_forbiddenPrefixes.Length; i++)
        {
            if (assemblyName.StartsWith(s_forbiddenPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return assemblyName.Equals("dxcompiler", StringComparison.OrdinalIgnoreCase)
            || assemblyName.Equals("dxil", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddIfAllowed(
        Dictionary<string, WebManagedAssemblyInput> selected,
        WebManagedAssemblyInput input)
    {
        if (IsForbidden(input.Name))
        {
            throw new InvalidDataException(
                $"Web/MiniGame managed closure contains forbidden desktop/editor assembly '{input.Name}'.");
        }

        if (!File.Exists(input.SourcePath))
        {
            throw new FileNotFoundException(
                $"Required Web/MiniGame managed assembly '{input.Name}' was not found.",
                input.SourcePath);
        }

        string identity = GetAssemblyName(input.SourcePath);
        if (!selected.ContainsKey(identity))
            selected.Add(identity, input with { Name = identity, SourcePath = Path.GetFullPath(input.SourcePath) });
    }

    private static string GetAssemblyName(string path) =>
        AssemblyName.GetAssemblyName(path).Name
        ?? throw new InvalidDataException($"Managed assembly has no identity: {path}");
}
