using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using XEngine.Editor.Build;

namespace XEngine.Editor.Projects.Scripting;

/// <summary>
/// The generated project is only part of the build plan. Ask MSBuild for the evaluated items
/// (including conditions, imports, linked sources and transitive ProjectReferences) during the
/// build we already run. Checking freshness must not require starting dotnet.
/// </summary>
internal sealed class ScriptBuildInputs
{
    // This global property follows ProjectReferences. Each project writes its own file because
    // MSBuild can build siblings in parallel. Capture before the SDK adds generated obj/*.cs.
    private const string CollectTarget = """
        <Project>
          <Target Name="XEngineCollectScriptInputs" BeforeTargets="PrepareForBuild">
            <WriteLinesToFile File="$(MSBuildThisFileDirectory)$([System.Guid]::NewGuid()).inputs"
                Lines="$(MSBuildProjectFullPath);$(DirectoryBuildPropsPath);$(DirectoryBuildTargetsPath);@(Compile->'%(FullPath)|%(RecursiveDir)')"
                Overwrite="true" />
          </Target>
        </Project>
        """;

    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly SortedSet<string> _files = new(Paths);
    private readonly SortedSet<string> _roots = new(Paths);

    private static string Manifest(Project project, string name) => Path.Combine(project.ScriptAssemblyPath, name + ".inputs");

    internal static ScriptBuildInputs Read(Project project, string name)
    {
        var inputs = new ScriptBuildInputs();
        string path = Manifest(project, name);
        if (!File.Exists(path)) return inputs;
        foreach (string entry in File.ReadLines(path))
        {
            if (!Path.IsPathFullyQualified(entry)) continue;
            if (Path.EndsInDirectorySeparator(entry)) inputs._roots.Add(entry);
            else inputs._files.Add(entry);
        }
        return inputs;
    }

    internal static (int exitCode, string stdout, string stderr) Build(Project project,
        ScriptCompiler.CompilationUnit unit, BuildProgress? progress, out bool inputsChanged)
    {
        string dir = Path.Combine(project.LibraryPath, "ScriptInputs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string target = Path.Combine(dir, "Collect.targets");
            File.WriteAllText(target, CollectTarget);
            var result = ScriptCompiler.RunDotnetCommand(
                $"build \"{unit.CsprojPath}\" --configuration Release -t:Rebuild -p:CustomAfterMicrosoftCommonTargets=\"{target}\"",
                project.RootPath, progress);
            var known = new HashSet<string>(unit.Scripts, Paths)
            {
                unit.CsprojPath, Path.Combine(project.RootPath, "Directory.Build.props"),
                Path.Combine(project.RootPath, "Directory.Build.targets")
            };
            var inputs = new ScriptBuildInputs();
            foreach (string report in Directory.EnumerateFiles(dir, "*.inputs"))
            {
                foreach (string line in File.ReadLines(report))
                {
                    int split = line.LastIndexOf('|');
                    string file = split < 0 ? line : line[..split];
                    if (!Path.IsPathFullyQualified(file) || known.Contains(file)) continue;
                    inputs._files.Add(file);
                    if (split < 0) continue;

                    // RecursiveDir is relative to the ** in the original Include. Remember its
                    // root too, otherwise adding a new file to the glob would never invalidate it.
                    string folder = Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar;
                    string relative = line[(split + 1)..];
                    if (folder.EndsWith(relative, StringComparison.Ordinal))
                        inputs._roots.Add(folder[..^relative.Length]);
                }
            }
            // Keep watching new sources even after a compiler error, so saving the fix retries.
            var previous = Read(project, unit.Name);
            if (result.exitCode != 0) inputs.UnionWith(previous);
            inputsChanged = !inputs._files.SetEquals(previous._files) || !inputs._roots.SetEquals(previous._roots);
            if (inputsChanged)
            {
                var entries = new List<string>(inputs._files);
                entries.AddRange(inputs._roots);
                File.WriteAllLines(Manifest(project, unit.Name), entries);
            }
            return result;
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private void UnionWith(ScriptBuildInputs other)
    {
        _files.UnionWith(other._files);
        _roots.UnionWith(other._roots);
    }

    internal void AppendStamp(StringBuilder stamp, Action<string> addFile)
    {
        foreach (string file in _files) addFile(file);
        // Use names only for membership changes. Edits to files excluded by MSBuild do not
        // invalidate the assembly. Never include generated output or follow symlink cycles.
        foreach (string root in _roots)
        {
            if (!Directory.Exists(root)) continue;
            var files = new List<string>(Sources(root));
            files.Sort(Paths);
            foreach (string path in files) stamp.Append(path).Append('\n');
        }
    }

    private static IEnumerable<string> Sources(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*.cs")) yield return file;
        foreach (var child in new DirectoryInfo(directory).EnumerateDirectories())
        {
            if (child.Name is "bin" or "obj" or ".git" || (child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            foreach (string file in Sources(child.FullName)) yield return file;
        }
    }

    private bool HasRecursiveParent(string path)
    {
        foreach (string parent in _roots)
            if (parent.Length < path.Length && Paths.Equals(parent, path[..parent.Length])) return true;
        return false;
    }

    internal static List<FileSystemWatcher> Watch(Project project, Action changed)
    {
        var inputs = new ScriptBuildInputs();
        foreach (string dll in ScriptCompiler.GetEditorAssemblyPaths(project))
            inputs.UnionWith(Read(project, Path.GetFileNameWithoutExtension(dll)));
        inputs._files.Add(Path.Combine(project.RootPath, "Directory.Build.props"));
        inputs._files.Add(Path.Combine(project.RootPath, "Directory.Build.targets"));

        var watchers = new List<FileSystemWatcher>();
        var roots = new HashSet<string>(inputs._roots, Paths);
        foreach (var file in inputs._files) roots.Add(Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar);
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            if (inputs.HasRecursiveParent(root)) continue;
            bool recursive = inputs._roots.Contains(root);
            bool Relevant(string path) => inputs._files.Contains(path) || (recursive && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
            void OnChange(object? sender, FileSystemEventArgs e)
            {
                if (Relevant(e.FullPath) || (e is RenamedEventArgs moved && Relevant(moved.OldFullPath))) changed();
            }
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = recursive,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                watcher.Changed += OnChange;
                watcher.Created += OnChange;
                watcher.Deleted += OnChange;
                watcher.Renamed += OnChange;
                watcher.Error += (_, _) => changed();
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                watcher?.Dispose();
                Runtime.Debug.LogWarning($"[ScriptCompiler] Cannot watch {root}: {ex.Message}. Use Assets > Refresh.");
            }
        }
        return watchers;
    }
}
