using System;
using System.IO;
using System.Linq;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Harness;

/// <summary>Where the engine's shippable pieces (CLI, skills) were found.</summary>
public sealed record EngineLayout(
    string EngineRoot,
    /// <summary>Directory containing the per-skill folders (each with a SKILL.md).</summary>
    string SkillsSource,
    /// <summary>How the offline CLI should be invoked from this layout (dev: dotnet + repo dll;
    /// shipped: the self-contained tools/xengine-cli binary).</summary>
    CliInvocation Cli,
    /// <summary>Optional directory containing built-in game-development Workflow Packs
    /// (dev: <c>cli/packs/</c>; shipped: <c>harness/packs/</c>).</summary>
    string? PacksSource = null);

/// <summary>How to spawn `xengine-cli serve` for an MCP client config.</summary>
public sealed record CliInvocation(string Command, string[] BaseArgs)
{
    public string[] ServeArgs(string projectRoot) =>
        [.. BaseArgs, "serve", "--project", projectRoot, "--editor-mode", "auto",
            .. OperatingSystem.IsMacOS() ? new[] { "--graphics", "metal" } : Array.Empty<string>()];
}

/// <summary>
/// Locates the engine installation relative to a starting directory, in either layout:
/// <list type="bullet">
/// <item>Engine-repo (dev): up-walk finds <c>XEngine.sln</c> + <c>Tools/</c>; skills live in
/// <c>cli/skills/</c>; the CLI runs via <c>dotnet Tools/XEngine.Ai.Host/bin/Debug/net11.0/xengine-cli.dll</c>
/// (the canonical Debug path — the dll may not exist yet on a fresh clone, the wiring still points there).</item>
/// <item>Shipped install: a directory holding <c>harness/skills/</c> (release zips place it at the
/// install root next to the editor, with the CLI under <c>tools/</c>).</item>
/// </list>
/// Note the edition is NOT inferred here: the harness installed INTO a game project is always the
/// user-edition harness (the engine repository itself carries its own engine-dev AGENTS.md/.mcp.json).
/// </summary>
public static class EngineLocator
{
    /// <summary>
    /// Locates the engine layout for a project: prefer the running process's base directory (a dev editor/
    /// CLI running from the repo, or a shipped install where the process sits next to harness/).
    /// </summary>
    public static EngineLayout? LocateFromProject(string projectRoot, string? explicitEngineRoot)
    {
        if (explicitEngineRoot is not null) return Describe(explicitEngineRoot);
        return Locate(AppContext.BaseDirectory) ?? Locate(projectRoot);
    }

    /// <summary>Locates the engine layout by up-walking from <paramref name="startDir"/>
    /// (typically the editor/CLI process base directory, or the project root).</summary>
    public static EngineLayout? Locate(string startDir)
    {
        DirectoryInfo? dir = new DirectoryInfo(Path.GetFullPath(startDir));
        while (dir is not null)
        {
            EngineLayout? layout = Describe(dir.FullName);
            if (layout is not null) return layout;
            dir = dir.Parent;
        }
        return null;
    }

    public static string? FindEditor(string? engineRoot = null)
    {
        string? root = engineRoot != null ? Path.GetFullPath(engineRoot) : Locate(AppContext.BaseDirectory)?.EngineRoot;
        if (root == null) return null;
        string exe = OperatingSystem.IsWindows() ? "XEngine.Editor.exe" : "XEngine.Editor";
        foreach (string sub in new[] { "XEngine.app/Contents/MacOS", "", "Build/Editor/Debug/net11.0", "Build/Editor/Release/net11.0", "Build/Editor/Debug/net10.0", "Build/Editor/Release/net10.0" })
        {
            string candidate = Path.Combine(root, sub, exe);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Recognizes an engine layout at exactly <paramref name="candidateRoot"/>, or null.</summary>
    public static EngineLayout? Describe(string candidateRoot)
    {
        if (!Directory.Exists(candidateRoot)) return null;
        candidateRoot = Path.GetFullPath(candidateRoot);

        // Dev layout: the engine repository itself.
        if (File.Exists(Path.Combine(candidateRoot, "XEngine.sln"))
            && Directory.Exists(Path.Combine(candidateRoot, "Tools")))
        {
            string devSkills = Path.Combine(candidateRoot, "cli", "skills");
            if (!Directory.Exists(devSkills)) return null;
            string devDll = Path.Combine(candidateRoot, "Tools", "XEngine.Ai.Host", "bin", "Debug", "net11.0", "xengine-cli.dll");
            string release = Path.Combine(candidateRoot, "Tools", "XEngine.Ai.Host", "bin", "Release", "net11.0", "xengine-cli.dll");
            if (File.Exists(release) && (!File.Exists(devDll) || AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}")))
                devDll = release;
            string exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            string? dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
            if (!File.Exists(dotnet))
                dotnet = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                    .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, exe)).FirstOrDefault(File.Exists);
            string devPacks = Path.Combine(candidateRoot, "cli", "packs");
            return new EngineLayout(candidateRoot, devSkills, new CliInvocation(dotnet ?? exe, [devDll]),
                Directory.Exists(devPacks) ? devPacks : null);
        }

        // Shipped layout: harness/skills at the install root, CLI under tools/.
        string skills = Path.Combine(candidateRoot, "harness", "skills");
        if (!Directory.Exists(skills)) return null;
        string cliExe = Path.Combine(candidateRoot, "tools", OperatingSystem.IsWindows() ? "xengine-cli.exe" : "xengine-cli");
        string shippedPacks = Path.Combine(candidateRoot, "harness", "packs");
        return new EngineLayout(candidateRoot, skills,
            new CliInvocation(cliExe, []),
            Directory.Exists(shippedPacks) ? shippedPacks : null);
    }
}
