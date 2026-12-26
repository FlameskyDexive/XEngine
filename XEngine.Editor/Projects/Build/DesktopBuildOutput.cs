// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

using XEngine.Editor.Projects.Settings;
using XEngine.Rosetta;

namespace XEngine.Editor.Build;

/// <summary>The specific player shown in the editor's overwrite prompt.</summary>
internal sealed record DesktopBuildOutput(string Folder, string Executable, string? Bundle)
{
    internal string PlayerPath => Path.Combine(Folder, Bundle ?? Executable);
    internal string RelativeExecutablePath => Bundle == null ? Executable : Path.Combine(Bundle, "Contents", "MacOS", Executable);

    internal static DesktopBuildOutput Resolve(BuildInvocationContext context)
    {
        var profile = context.GetPlatformProfile<DesktopBuildProfile>(typeof(DesktopBuildPipeline));
        var project = context.Project;
        string raw = context.Options.OutputDirectory;
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw, project.RootPath));
        // The compiler recreates BuildTempPath. Never stage an existing player there.
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (!DesktopBuildPipeline.IsUsableOutputDirectory(raw, folder))
            throw OutputError("build.invalid_output_dir", raw);
        if (folder.Equals(Path.TrimEndingDirectorySeparator(project.RootPath), comparison) ||
            folder.Equals(project.BuildTempPath, comparison) ||
            folder.StartsWith(project.BuildTempPath + Path.DirectorySeparatorChar, comparison))
            throw OutputError("build.reserved_output_dir", folder);
        return ForProfile(folder, project.Name, profile);
    }

    internal static DesktopBuildOutput ForProfile(string folder, string projectName, DesktopBuildProfile profile)
    {
        bool windows = profile.Platform == BuildTarget.Windows;
        bool mac = profile.Platform == BuildTarget.MacOS;
        string name = PlayerOutputName.Resolve(profile.OutputName, projectName, windows);
        if (projectName.IndexOfAny(['/', '\\', ':']) >= 0 || projectName is "." or ".." ||
            (!windows && name.Equals(DesktopPackageSizeReport.FileName, StringComparison.OrdinalIgnoreCase)))
            throw new IOException(Loc.Get("build.invalid_output_name"));

        return new(folder, windows ? name + ".exe" : name, mac ? name + ".app" : null);
    }

    // Only consider actual files directly in the two CoreCLR publish locations. Never
    // construct a filesystem path from untrusted entries in a previous build report.
    private static IEnumerable<string> CoreClrFiles(string folder)
    {
        foreach (string directory in new[] { folder, Path.Combine(folder, "runtimes") })
        {
            if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                continue;
            foreach (string path in Directory.GetFiles(directory))
            {
                string file = Path.GetFileName(path);
                // A renamed launcher still uses the original managed assembly name for these files.
                if (!file.Contains('\\') &&
                    (Path.GetExtension(file) is ".dll" or ".pdb" or ".so" ||
                     file.EndsWith(".deps.json", StringComparison.Ordinal) ||
                     file.EndsWith(".runtimeconfig.json", StringComparison.Ordinal)) &&
                    !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    yield return path;
            }
        }
    }

    private static string FileDigest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static SortedDictionary<string, string> InventoryCoreClrFiles(string folder)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in CoreClrFiles(folder))
            files.Add(Path.GetRelativePath(folder, path).Replace('\\', '/'), FileDigest(path));
        return files;
    }

    internal bool HasPlayer(string folder) => File.Exists(Path.Combine(folder, RelativeExecutablePath));

    internal bool RequiresOverwrite()
    {
        if (!Path.Exists(PlayerPath)) return false;
        if ((File.GetAttributes(PlayerPath) & FileAttributes.ReparsePoint) != 0 || !HasPlayer(Folder))
            throw OutputError("build.output_conflict", PlayerPath);
        return true;
    }

    private static IOException OutputError(string key, string path)
    {
        // Headless builds do not load the editor's locale providers.
        string message = Loc.Get(key, new { path });
        if (message == key)
            message = key == "build.output_conflict"
                ? $"Cannot overwrite existing build output '{path}' without confirmation."
                : $"Invalid desktop build output directory '{path}'.";
        return new IOException(message);
    }

    // Keep the managed assembly identity and its .deps/.runtimeconfig files intact. The .NET
    // apphost embeds the DLL path, so only the launcher needs to change before signing.
    internal void NameLauncher(string projectName, BuildTarget platform)
    {
        string original = projectName + (platform == BuildTarget.Windows ? ".exe" : "");
        if (original != Executable)
            File.Move(Path.Combine(Folder, original), Path.Combine(Folder, Executable));
    }

    internal Staging BeginStaging(BuildInvocationContext context, bool overwrite = true)
    {
        if (this != Resolve(context) || (overwrite && !RequiresOverwrite()))
            throw new IOException($"The selected player changed. Start the build again: {PlayerPath}");
        if (!overwrite && Path.Exists(PlayerPath))
            throw OutputError("build.output_conflict", PlayerPath);
        return new Staging(this, overwrite);
    }

    // Build on the same volume so the finished bundle or files can be renamed into place.
    // Never empty the selected folder, even when the user confirmed an overwrite.
    internal sealed class Staging : IDisposable
    {
        private readonly DesktopBuildOutput _output;
        private readonly bool _overwrite;
        private readonly string _root;
        private readonly Stack<(string Source, string Destination)> _moves = new();
        private bool _keepBackup;
        internal string Folder { get; }

        internal Staging(DesktopBuildOutput output, bool overwrite)
        {
            _output = output;
            _overwrite = overwrite;
            _root = Path.Combine(output.Folder, $".xengine-build-{Guid.NewGuid():N}");
            Folder = Directory.CreateDirectory(Path.Combine(_root, "new")).FullName;
        }

        internal void Publish()
        {
            if (!_output.HasPlayer(Folder) || (_overwrite && !_output.HasPlayer(_output.Folder)))
                throw new IOException($"Player changed or missing during build: {_output.PlayerPath}");

            try
            {
                if (_overwrite && _output.Bundle == null)
                    RetireOldRuntimeFiles();
                Merge(Folder, _output.Folder);
            }
            catch
            {
                _keepBackup = true;
                try
                {
                    while (_moves.TryPop(out var move))
                        Move(move.Destination, move.Source);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Could not restore all previous files. Backup retained at {_root}", ex);
                }
                _keepBackup = false;
                throw;
            }
        }

        private void RetireOldRuntimeFiles()
        {
            string report = DesktopPackageSizeReport.ResolveDestination(_output, overwrite: true);
            if (!File.Exists(Path.Combine(Folder, DesktopPackageSizeReport.FileName)) ||
                !File.Exists(report) || File.GetAttributes(report).HasFlag(FileAttributes.ReparsePoint))
                return;

            JsonDocument document;
            try { document = JsonDocument.Parse(File.ReadAllBytes(report)); }
            catch (JsonException) { return; }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("player", out var player) || player.ValueKind != JsonValueKind.String ||
                    player.GetString() is not { Length: > 0 } name ||
                    (_output.Executable != name && _output.Executable != name + ".exe") ||
                    !root.TryGetProperty("coreClrFiles", out var files) || files.ValueKind != JsonValueKind.Object)
                    return;

                foreach (string path in CoreClrFiles(_output.Folder))
                {
                    string relative = Path.GetRelativePath(_output.Folder, path);
                    if (!Path.Exists(Path.Combine(Folder, relative)) &&
                        files.TryGetProperty(relative.Replace('\\', '/'), out var hash) &&
                        hash.ValueKind == JsonValueKind.String && hash.GetString() == FileDigest(path))
                        MoveAndRecord(path, Path.Combine(_root, $"old-{_moves.Count}"));
                }
            }
        }

        private void Merge(string source, string destination)
        {
            foreach (string path in Directory.GetFileSystemEntries(source))
            {
                string name = Path.GetFileName(path);
                string target = Path.Combine(destination, name);
                bool report = source == Folder && name == DesktopPackageSizeReport.FileName;
                if (report)
                    target = DesktopPackageSizeReport.ResolveDestination(_output, _overwrite);
                // A signed .app is one unit. Flat players can share directories such as
                // Content with other files, even when building a new player.
                bool bundle = source == Folder && name == _output.Bundle;
                Install(path, target, bundle, replace: _overwrite && (bundle || report || _output.Bundle == null));
            }
        }

        private void Install(string source, string destination, bool bundle, bool replace)
        {
            if (Path.Exists(destination))
            {
                if (((File.GetAttributes(source) | File.GetAttributes(destination)) & FileAttributes.ReparsePoint) != 0 ||
                    Directory.Exists(source) != Directory.Exists(destination))
                    throw OutputError("build.output_conflict", destination);
                if (!bundle && Directory.Exists(destination))
                {
                    Merge(source, destination);
                    return;
                }

                if (!replace)
                    throw OutputError("build.output_conflict", destination);
                MoveAndRecord(destination, Path.Combine(_root, $"old-{_moves.Count}"));
            }
            MoveAndRecord(source, destination);
        }

        private void MoveAndRecord(string source, string destination)
        {
            Move(source, destination);
            _moves.Push((source, destination));
        }

        private static void Move(string source, string destination)
        {
            if (Directory.Exists(source)) Directory.Move(source, destination);
            else File.Move(source, destination);
        }

        public void Dispose()
        {
            if (_keepBackup) return;
            try { Directory.Delete(_root, recursive: true); }
            catch (Exception ex) { Runtime.Debug.LogWarning($"Could not clean build staging folder '{_root}': {ex.Message}"); }
        }
    }
}
