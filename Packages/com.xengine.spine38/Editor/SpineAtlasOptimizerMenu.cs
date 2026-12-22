using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using XEngine.Editor;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.Runtime;
using Debug = XEngine.Runtime.Debug;

namespace XEngine.Spine38.Editor;

/// <summary>
/// Editor menu integration for <c>Tools/spine/optimize_spine_atlas.py</c>:
/// runs lossless Spine 3.8 atlas crop/repack optimization (Dry Run or Apply) on the active project's
/// <c>Assets/</c> tree and refreshes the <see cref="AssetDatabase"/> afterwards.
/// </summary>
internal static class SpineAtlasOptimizerMenu
{
    [MenuItem("Tools/Spine 3.8/Optimize Atlas Textures (Dry Run)", priority: 200, Icon = EditorIcons.Image)]
    public static void OptimizeDryRun() => RunOptimizer(dryRun: true);

    [MenuItem("Tools/Spine 3.8/Optimize Atlas Textures (Apply)", priority: 201, Icon = EditorIcons.Image)]
    public static void OptimizeApply() => RunOptimizer(dryRun: false);

    private static void RunOptimizer(bool dryRun)
    {
        string? assetsDir = Project.Current?.AssetsPath;
        if (string.IsNullOrEmpty(assetsDir) || !Directory.Exists(assetsDir))
        {
            Debug.LogWarning("[Spine38] No active project Assets folder found.");
            return;
        }

        string? scriptPath = FindOptimizerScript(Project.Current?.RootPath);
        if (scriptPath == null)
        {
            Debug.LogError("[Spine38] Cannot locate Tools/spine/optimize_spine_atlas.py.");
            return;
        }

        string targetDir = Directory.Exists(Path.Combine(assetsDir, "Spine"))
            ? Path.Combine(assetsDir, "Spine")
            : assetsDir;

        string pythonExe = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "py" : "python3";
        string args = $"\"{scriptPath}\" \"{targetDir}\" --disable-mipmaps"
            + (dryRun ? " --dry-run" : " --cleanup-unused-pages");

        Debug.Log($"[Spine38] Running atlas optimizer ({(dryRun ? "Dry Run" : "Apply")}): {targetDir}");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            using Process? proc = Process.Start(psi);
            if (proc == null)
            {
                Debug.LogError("[Spine38] Failed to start Python process for atlas optimizer.");
                return;
            }

            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();

            if (!string.IsNullOrWhiteSpace(stdout))
                Debug.Log("[Spine38] " + stdout.Trim());
            if (!string.IsNullOrWhiteSpace(stderr))
                Debug.LogWarning("[Spine38] " + stderr.Trim());

            if (proc.ExitCode != 0)
            {
                Debug.LogError($"[Spine38] Atlas optimizer exited with code {proc.ExitCode}.");
                return;
            }

            if (!dryRun)
            {
                EditorAssetBackend.Instance?.RefreshAll();
                Debug.Log("[Spine38] Atlas optimization applied and EditorAssetBackend refreshed.");
            }
        }
        catch (Exception ex)
        {
            Debug.LogError("[Spine38] Atlas optimizer failed: " + ex.Message);
        }
    }

    private static string? FindOptimizerScript(string? projectRoot)
    {
        string[] probeRoots =
        [
            projectRoot ?? "",
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        ];

        foreach (string start in probeRoots)
        {
            if (string.IsNullOrWhiteSpace(start) || !Directory.Exists(start))
                continue;
            DirectoryInfo? dir = new(start);
            for (int depth = 0; depth < 8 && dir != null; depth++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "Tools", "spine", "optimize_spine_atlas.py");
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }
}
