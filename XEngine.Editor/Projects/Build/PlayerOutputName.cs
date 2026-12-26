// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Editor.GUI;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Rosetta;

namespace XEngine.Editor.Build;

/// <summary>The editable part of a player filename. The target supplies its own extension.</summary>
internal static class PlayerOutputName
{
    internal static void Draw(Paper paper, string? value, Action<string> setName)
    {
        string name = WithoutExtension(string.IsNullOrWhiteSpace(value) ? Project.Current?.Name ?? "" : value);
        EditorGUI.SettingsRow(paper, "bld_output_name", Loc.Get("build.output_name"), () =>
            Origami.TextField(paper, "bld_output_name_v", name,
                v => setName(WithoutExtension(v))).Delayed().SelectAllOnFocus().Show(), separator: false);
    }

    // Also normalize names loaded from existing assets or supplied outside the editor.
    // Only strip known player suffixes so dotted names like Game.1.2 survive a target switch.
    private static string WithoutExtension(string value)
    {
        string name = value.Trim();
        while (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".aab", StringComparison.OrdinalIgnoreCase))
            name = name[..^4].TrimEnd();
        return name;
    }

    internal static string Resolve(string? value, string projectName, bool windowsTarget = false)
    {
        string name = WithoutExtension(string.IsNullOrWhiteSpace(value) ? projectName : value);
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.AsSpan().ContainsAnyInRange('\0', '\u001f') ||
            ((windowsTarget || OperatingSystem.IsWindows()) &&
                (name.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0 || IsWindowsDevice(name))))
            throw new IOException(Loc.Get("build.invalid_output_name"));
        return name;
    }

    private static bool IsWindowsDevice(string name)
    {
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && stem[..3] is "COM" or "LPT" && stem[3] is >= '1' and <= '9');
    }
}
