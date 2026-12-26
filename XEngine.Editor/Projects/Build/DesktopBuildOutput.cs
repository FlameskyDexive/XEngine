// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build;

/// <summary>The specific player shown in the editor's overwrite prompt.</summary>
internal sealed record DesktopBuildOutput(string Folder, string Executable, string? Bundle)
{
    internal string PlayerPath => Path.Combine(Folder, Bundle ?? Executable);

    internal static DesktopBuildOutput Resolve(BuildInvocationContext context)
    {
        var profile = context.GetPlatformProfile<DesktopBuildProfile>(typeof(DesktopBuildPipeline));
        var project = context.Project;
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.Options.OutputDirectory, project.RootPath));
        // The compiler recreates BuildTempPath. Never stage an existing player there.
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.IsNullOrWhiteSpace(context.Options.OutputDirectory) ||
            folder.Equals(Path.TrimEndingDirectorySeparator(project.RootPath), comparison) ||
            folder.Equals(project.BuildTempPath, comparison) ||
            folder.StartsWith(project.BuildTempPath + Path.DirectorySeparatorChar, comparison))
            throw new IOException(XEngine.Rosetta.Loc.Get("build.choose_empty_output"));
        string executable = project.Name + (profile.Platform == BuildTarget.Windows ? ".exe" : "");
        string? bundle = profile.Platform == BuildTarget.MacOS
            ? EditorRegistries.GetSettings<GeneralSettings>().ProductName + ".app" : null;
        if (Path.GetFileName(executable) != executable || (bundle != null && Path.GetFileName(bundle) != bundle))
            throw new IOException("Player names cannot contain directory separators.");
        return new(folder, executable, bundle);
    }

    internal bool HasPlayer(string folder)
    {
        string root = Bundle == null ? folder : Path.Combine(folder, Bundle, "Contents", "MacOS");
        return File.Exists(Path.Combine(root, Executable));
    }

    internal Staging BeginStaging(BuildInvocationContext context)
    {
        if (this != Resolve(context) || !HasPlayer(Folder))
            throw new IOException($"The selected player changed. Start the build again: {PlayerPath}");
        return new Staging(this);
    }

    // Build on the same volume so the finished bundle or files can be renamed into place.
    // Never empty the selected folder, even when the user confirmed an overwrite.
    internal sealed class Staging : IDisposable
    {
        private readonly DesktopBuildOutput _output;
        private readonly string _root;
        private readonly Stack<(string Source, string Destination)> _moves = new();
        private bool _keepBackup;
        internal string Folder { get; }

        internal Staging(DesktopBuildOutput output)
        {
            _output = output;
            _root = Path.Combine(output.Folder, $".xengine-build-{Guid.NewGuid():N}");
            Folder = Directory.CreateDirectory(Path.Combine(_root, "new")).FullName;
        }

        internal void Publish()
        {
            if (!_output.HasPlayer(Folder) || !_output.HasPlayer(_output.Folder))
                throw new IOException($"Player changed or missing during build: {_output.PlayerPath}");

            try
            {
                // A signed .app is one unit. Flat players share their folder with other
                // files, so replace only paths emitted by the new build.
                if (_output.Bundle is string bundle)
                {
                    Install(Path.Combine(Folder, bundle), _output.PlayerPath, bundle: true);
                    // The size report lives outside the signed bundle. Keep it in the same
                    // rollback transaction so an overwrite cannot leave the previous build's sizes.
                    string report = Path.Combine(Folder, DesktopPackageSizeReport.FileName);
                    if (File.Exists(report))
                        Install(report, Path.Combine(_output.Folder, DesktopPackageSizeReport.FileName), bundle: false);
                }
                else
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

        private void Merge(string source, string destination)
        {
            foreach (string path in Directory.GetFileSystemEntries(source))
                Install(path, Path.Combine(destination, Path.GetFileName(path)), bundle: false);
        }

        private void Install(string source, string destination, bool bundle)
        {
            if (Path.Exists(destination))
            {
                if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0 ||
                    Directory.Exists(source) != Directory.Exists(destination))
                    throw new IOException($"Cannot replace a link or mismatched output entry: {destination}");
                if (!bundle && Directory.Exists(destination))
                {
                    Merge(source, destination);
                    return;
                }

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
