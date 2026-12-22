using System;
using System.Collections.Generic;
using XEngine.Animation.Humanoid;
using XEngine.Echo;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>
/// One bounded hierarchy snapshot per selected imported Prefab/version. No live hierarchy,
/// resource pins, disk IO or per-frame deserialization are retained. Publication replaces the
/// Prefab object; a changed serialized tree also invalidates the snapshot.
/// </summary>
internal sealed class ModelRigRootOptions
{
    private readonly PrefabAsset _source;
    private readonly EchoObject? _data;
    private readonly Dictionary<string, string> _labels = new(StringComparer.Ordinal);
    public string[] Paths { get; } = Array.Empty<string>();
    public string? RootName { get; }
    public string? Error { get; }
    public bool IsCurrent => !_source.IsDisposed && ReferenceEquals(_source.GameObjectData, _data);

    public bool Matches(PrefabAsset? source) => ReferenceEquals(source, _source) && IsCurrent;

    public ModelRigRootOptions(PrefabAsset source)
    {
        _source = source;
        _data = source.GameObjectData;
        try
        {
            // Instantiate only at this cold boundary: Echo reference definitions can be inline
            // in components, so walking raw Children tags would silently omit referenced nodes.
            using var root = source.Instantiate();
            if (root == null) { Error = "The imported model has no hierarchy. Reimport it to refresh root nodes."; return; }
            RootName = root.Name;
            using var descriptor = Avatar.BuildGeneric(root.Transform);
            Paths = new string[descriptor.GenericSkeleton.Count + 1];
            Paths[0] = "";
            for (int i = 0; i < descriptor.GenericSkeleton.Count; i++)
                Paths[i + 1] = descriptor.GenericSkeleton[i].Path;
            BuildLabels();
        }
        catch (Exception ex) { Error = "Root nodes are unavailable: " + ex.Message; }
    }

    public bool Contains(string path)
    {
        for (int i = 0; i < Paths.Length; i++) if (Paths[i] == path) return true;
        return false;
    }

    public bool TryMapLegacyFlattenedPath(string path, out string currentPath)
    {
        if (Contains(path))
        {
            currentPath = path;
            return true;
        }

        string? rootName = RootName;
        if (!string.IsNullOrEmpty(rootName))
        {
            if (string.Equals(path, rootName, StringComparison.Ordinal) && Contains("."))
            {
                currentPath = ".";
                return true;
            }

            string prefix = rootName + "/";
            if (path.StartsWith(prefix, StringComparison.Ordinal))
            {
                string suffix = path[prefix.Length..];
                if (Contains(suffix))
                {
                    currentPath = suffix;
                    return true;
                }
            }
        }

        currentPath = path;
        return false;
    }

    public string GetLabel(string path) => _labels.TryGetValue(path, out string? label) ? label : path;

    private void BuildLabels()
    {
        // Search and stored values keep the complete path. Visible rows start at the bone
        // name and include only enough parents to distinguish duplicate names. Compute at
        // the snapshot boundary so opening/filtering the menu never allocates these strings.
        var names = new string[Paths.Length];
        var counts = new Dictionary<string, int>(Paths.Length, StringComparer.Ordinal);
        for (int i = 0; i < Paths.Length; i++)
        {
            string path = Paths[i];
            names[i] = path[(path.LastIndexOf('/') + 1)..];
            counts.TryGetValue(names[i], out int count);
            counts[names[i]] = count + 1;
        }
        for (int i = 0; i < Paths.Length; i++)
        {
            string path = Paths[i];
            if (path.Length == 0) { _labels[path] = "None"; continue; }
            if (path == ".") { _labels[path] = "Model Root (.)"; continue; }
            int start = path.LastIndexOf('/') + 1;
            if (counts[names[i]] > 1)
            {
                while (start > 0)
                {
                    bool duplicate = false;
                    ReadOnlySpan<char> suffix = path.AsSpan(start);
                    for (int j = 0; j < Paths.Length; j++)
                    {
                        if (j == i || names[j] != names[i]) continue;
                        string other = Paths[j];
                        int boundary = other.Length - suffix.Length;
                        if (boundary >= 0 && (boundary == 0 || other[boundary - 1] == '/')
                            && other.AsSpan().EndsWith(suffix, StringComparison.Ordinal))
                        { duplicate = true; break; }
                    }
                    if (!duplicate) break;
                    start = start <= 1 ? 0 : path.LastIndexOf('/', start - 2) + 1;
                }
            }
            _labels[path] = path[start..];
        }
    }
}
