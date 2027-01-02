using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace XEngine.Editor;

/// <summary>A disk/index snapshot, never an importer or a source-file writer. Publication is a
/// same-volume directory move; the caller owns registration, import and notification afterwards.</summary>
internal sealed class AssetCopyTreeSnapshot
{
    internal readonly record struct Stamp(long Length, long Ticks, string Sha256);
    internal sealed record Member(AssetEntry Entry, Stamp? Source, Stamp CompanionStamp, string Companion);
    private readonly string _assetsRoot;
    internal string Root { get; }
    internal IReadOnlyList<Member> Members { get; }
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private AssetCopyTreeSnapshot(string assetsRoot, string root, List<Member> members)
    {
        _assetsRoot = assetsRoot;
        Root = root;
        Members = new ReadOnlyCollection<Member>(members);
    }

    internal static AssetCopyTreeSnapshot Capture(string assetsRoot, string root, IEnumerable<AssetEntry> index)
    {
        assetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetsRoot));
        string absolute = Resolve(assetsRoot, root);
        RequireOrdinaryPath(assetsRoot, absolute);
        if (!Directory.Exists(absolute)) throw new IOException("The source directory is missing.");
        var entries = SelectEntries(root, index);
        var disk = EnumerateTree(assetsRoot, root);
        RequireMembers(entries, disk);
        var members = new List<Member>(entries.Count);
        foreach (var entry in entries.Values)
        {
            string source = Resolve(assetsRoot, entry.Path);
            string meta = source + ".meta";
            string companion = ReadText(meta, out Stamp metaStamp);
            var document = Echo.EchoTextFormat.Read(companion, requireEndOfInput: true);
            if (document.TagType != Echo.EchoType.Compound
                || !document.TryGet("guid", out var id) || id.TagType != Echo.EchoType.String
                || !Guid.TryParse(id.StringValue, out Guid guid) || guid != entry.Guid
                || !document.TryGet("importer", out var importer) || importer.TagType != Echo.EchoType.String
                || importer.StringValue != entry.ImporterType)
                throw new InvalidDataException($"Companion identity/importer disagrees with the index: {entry.Path}");
            members.Add(new Member(CloneEntry(entry), entry.IsFolder ? null : Fingerprint(source), metaStamp, companion));
        }
        members.Sort((a, b) => StringComparer.Ordinal.Compare(a.Entry.Path, b.Entry.Path));
        var snapshot = new AssetCopyTreeSnapshot(assetsRoot, root, members);
        snapshot.ValidateSource(index);
        return snapshot;
    }

    internal void ValidateSource(IEnumerable<AssetEntry> index)
    {
        var entries = SelectEntries(Root, index);
        RequireMembers(entries, EnumerateTree(_assetsRoot, Root));
        if (entries.Count != Members.Count) throw new IOException("The source index membership changed.");
        foreach (var member in Members)
        {
            var expected = member.Entry;
            if (!entries.TryGetValue(expected.Path, out var current) || !SameEntry(expected, current))
                throw new IOException($"The source index changed: {expected.Path}");
            string source = Resolve(_assetsRoot, expected.Path);
            RequireOrdinaryPath(_assetsRoot, source);
            RequireOrdinaryPath(_assetsRoot, source + ".meta");
            if (Fingerprint(source + ".meta") != member.CompanionStamp
                || member.Source is { } stamp && Fingerprint(source) != stamp)
                throw new IOException($"The source or its companion changed: {expected.Path}");
        }
    }

    /// <summary>The transform must explicitly classify every non-folder source. Null means an
    /// approved raw-byte format, not an unknown format. No final Assets path is written here.</summary>
    internal Stage Prepare(string temporaryRoot, AssetCopyIdentityMap identities,
        Func<Member, string, byte[]?> sourceTransform, Func<Member, string> companionTransform)
    {
        ArgumentNullException.ThrowIfNull(sourceTransform);
        ArgumentNullException.ThrowIfNull(companionTransform);
        string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(temporaryRoot));
        if (IsWithin(_assetsRoot, temp)) throw new IOException("Copy staging must be outside Assets.");
        if (!string.Equals(Path.GetPathRoot(temp), Path.GetPathRoot(_assetsRoot), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Directory copy staging must use the same volume as Assets.");
        RequireOrdinaryPath(Path.GetPathRoot(temp)!, temp);
        Directory.CreateDirectory(temp);
        string container = Path.Combine(temp, "asset-copy-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(container) || File.Exists(container)) throw new IOException("Copy staging already exists.");
        Directory.CreateDirectory(container);
        var stage = new Stage(this, container);
        try
        {
            Directory.CreateDirectory(stage.Tree);
            foreach (var member in Members)
            {
                string destination = stage.PathFor(member);
                if (member.Entry.IsFolder) Directory.CreateDirectory(destination);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    string source = Resolve(_assetsRoot, member.Entry.Path);
                    RequireOrdinaryPath(_assetsRoot, source);
                    // Keep the read handle open while the adapter inspects this exact source.
                    using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (Fingerprint(source) != member.Source) throw new IOException("The source changed before staging.");
                    byte[]? transformed = sourceTransform(member, source);
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        if (transformed == null) input.CopyTo(output);
                        else output.Write(transformed);
                    }
                    if (transformed == null) stage.Expect(destination, member.Source!.Value.Length, member.Source.Value.Sha256);
                    else stage.Expect(destination, transformed.Length, Convert.ToHexString(SHA256.HashData(transformed)));
                    if (Fingerprint(source) != member.Source) throw new IOException("The source changed during staging.");
                }
                // Require a mapping even for empty folders, before accepting the adapter output.
                _ = identities.MapMain(member.Entry.Guid);
                string transformedCompanion = companionTransform(member);
                var copied = Echo.EchoTextFormat.Read(transformedCompanion, requireEndOfInput: true);
                if (copied.TagType != Echo.EchoType.Compound || !copied.TryGet("guid", out var id)
                    || id.TagType != Echo.EchoType.String || !Guid.TryParse(id.StringValue, out Guid copiedGuid)
                    || copiedGuid != identities.MapMain(member.Entry.Guid)
                    || !copied.TryGet("importer", out var importer) || importer.TagType != Echo.EchoType.String
                    || importer.StringValue != member.Entry.ImporterType)
                    throw new InvalidDataException("The staged companion has an incorrect mapped identity/importer.");
                byte[] meta = Utf8.GetBytes(transformedCompanion);
                using (var companion = new FileStream(destination + ".meta", FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    companion.Write(meta);
                stage.Expect(destination + ".meta", meta.Length, Convert.ToHexString(SHA256.HashData(meta)));
            }
            stage.Seal();
            return stage;
        }
        catch { stage.Dispose(); throw; }
    }

    internal sealed class Stage : IDisposable
    {
        private readonly AssetCopyTreeSnapshot _snapshot;
        private readonly string _container;
        private readonly Dictionary<string, Stamp> _stamps = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (long Length, string Hash)> _expected = new(StringComparer.OrdinalIgnoreCase);
        internal string Tree { get; }
        internal bool Published { get; private set; }
        internal string? Destination { get; private set; }
        internal Stage(AssetCopyTreeSnapshot snapshot, string container)
        { _snapshot = snapshot; _container = container; Tree = Path.Combine(container, "Tree"); }
        internal string PathFor(Member member) => Tree + member.Entry.Path[_snapshot.Root.Length..].Replace('/', Path.DirectorySeparatorChar);
        internal void Expect(string path, long length, string hash) => _expected.Add(path, (length, hash));

        internal void Seal()
        {
            foreach (var pair in _expected)
            {
                var stamp = Fingerprint(pair.Key);
                if (stamp.Length != pair.Value.Length || stamp.Sha256 != pair.Value.Hash)
                    throw new IOException("Staged bytes disagree with the planned output.");
                _stamps.Add(pair.Key, stamp);
            }
        }

        internal void Publish(string destinationRoot, IEnumerable<AssetEntry> currentIndex, Action validateDestination)
        {
            if (Published) throw new IOException("The copy was already published.");
            string target = Resolve(_snapshot._assetsRoot, destinationRoot);
            if (!string.Equals(Path.GetDirectoryName(target), Path.GetDirectoryName(Resolve(_snapshot._assetsRoot, _snapshot.Root)), StringComparison.OrdinalIgnoreCase)
                || IsWithin(Resolve(_snapshot._assetsRoot, _snapshot.Root), target))
                throw new IOException("A directory duplicate must be a new sibling of its source.");
            validateDestination();
            RequireOrdinaryPath(_snapshot._assetsRoot, target);
            RequireOrdinaryPath(_snapshot._assetsRoot, target + ".meta");
            _snapshot.ValidateSource(currentIndex);
            ValidateStage();
            if (Directory.Exists(target) || File.Exists(target) || Directory.Exists(target + ".meta") || File.Exists(target + ".meta"))
                throw new IOException("The destination or its companion is occupied.");
            bool companionMoved = false;
            try
            {
                // No overwrite. The companion reserves only its own name, never the tree name.
                File.Move(Tree + ".meta", target + ".meta");
                companionMoved = true;
                Directory.Move(Tree, target);
                Published = true;
                Destination = destinationRoot;
            }
            finally
            {
                // A competing tree survives. After a complete move, all published sources survive
                // any later index/import failure and are available for repair or retry.
                if (!Published && companionMoved)
                    try
                    {
                        RequireOrdinaryPath(_snapshot._assetsRoot, target + ".meta");
                        if (Fingerprint(target + ".meta") == _stamps[Tree + ".meta"]) File.Delete(target + ".meta");
                    }
                    catch (Exception ex) { Runtime.Debug.LogWarning("Could not remove an incomplete copied companion: " + ex.Message); }
            }
        }

        private void ValidateStage()
        {
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in _snapshot.Members)
            {
                string path = PathFor(member);
                expected.Add(path);
                if (member.Entry.IsFolder && !Directory.Exists(path)) throw new IOException("A staged folder is missing.");
                expected.Add(path + ".meta");
            }
            var actual = EnumerateTree(_container, "Tree");
            if (actual.Count != expected.Count) throw new IOException("The staged tree membership changed.");
            foreach (string relative in actual.Keys)
                if (!expected.Contains(Path.GetFullPath(Path.Combine(_container, relative)))) throw new IOException("An unexpected staged member exists.");
            foreach (var pair in _stamps)
                if (Fingerprint(pair.Key) != pair.Value) throw new IOException("A staged file changed.");
        }

        public void Dispose()
        {
            // Only this freshly created, private container is ever removed. Never recurse into
            // a published/competing destination or follow a link inserted into staging.
            try
            {
                if (Directory.Exists(_container))
                {
                    RequireOrdinaryPath(Path.GetPathRoot(_container)!, _container);
                    var pending = new Stack<string>();
                    pending.Push(_container);
                    while (pending.Count > 0)
                        foreach (string path in Directory.EnumerateFileSystemEntries(pending.Pop()))
                        {
                            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                                throw new IOException("A link appeared in copy staging; leaving it for inspection.");
                            if (Directory.Exists(path)) pending.Push(path);
                        }
                    Directory.Delete(_container, recursive: true);
                }
            }
            catch (Exception ex) { Runtime.Debug.LogWarning("Could not clean copy staging: " + ex.Message); }
        }
    }

    internal static string Resolve(string assetsRoot, string relative)
    {
        if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) || relative.Contains('\\') || relative.Contains(':'))
            throw new IOException("Only a canonical relative Assets path is allowed.");
        foreach (string segment in relative.Split('/'))
            if (segment.Length == 0 || segment is "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.'))
                throw new IOException("Invalid relative Assets path.");
        if (relative.Equals("Packages", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)
            || relative.StartsWith("@", StringComparison.Ordinal) || relative.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Select an ordinary source directory inside writable Assets.");
        string absolute = Path.GetFullPath(Path.Combine(assetsRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsWithin(assetsRoot, absolute) || absolute.Equals(assetsRoot, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The path leaves writable Assets.");
        return absolute;
    }

    private static bool IsWithin(string root, string path) => path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static void RequireOrdinaryPath(string root, string path)
    {
        root = Path.GetFullPath(root);
        path = Path.GetFullPath(path);
        if (!IsWithin(root, path)) throw new IOException("A copy path leaves its permitted root.");
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Copying through symbolic links or junctions is unsupported.");
        }
    }

    private static Dictionary<string, bool> EnumerateTree(string assetsRoot, string root)
    {
        string absolute = Resolve(assetsRoot, root);
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        Add(absolute, true);
        Add(absolute + ".meta", false);
        var pending = new Stack<string>();
        pending.Push(absolute);
        while (pending.Count > 0)
            foreach (string path in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                RequireOrdinaryPath(assetsRoot, path);
                bool directory = Directory.Exists(path);
                Add(path, directory);
                if (directory) pending.Push(path);
            }
        return result;

        void Add(string path, bool directory)
        {
            RequireOrdinaryPath(assetsRoot, path);
            if (!(directory ? Directory.Exists(path) : File.Exists(path))) throw new IOException("A tree member is missing: " + path);
            string relative = Path.GetRelativePath(assetsRoot, path).Replace('\\', '/');
            if (!result.TryAdd(relative, directory)) throw new IOException("Case-colliding tree members are unsupported.");
        }
    }

    private static Dictionary<string, AssetEntry> SelectEntries(string root, IEnumerable<AssetEntry> index)
    {
        var result = new Dictionary<string, AssetEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in index)
            if (entry.Path.Equals(root, StringComparison.OrdinalIgnoreCase) || entry.Path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                if (!result.TryAdd(entry.Path, entry)) throw new IOException("The index has duplicate paths.");
        if (!result.TryGetValue(root, out var rootEntry) || !rootEntry.IsFolder || rootEntry.Path != root)
            throw new IOException("The source folder is missing from the current index. Refresh and reselect it.");
        return result;
    }

    private static void RequireMembers(Dictionary<string, AssetEntry> entries, Dictionary<string, bool> disk)
    {
        if (disk.Count != entries.Count * 2) throw new IOException("The source tree has missing/unindexed members or orphan companions. Refresh it first.");
        foreach (var pair in entries)
            if (!disk.TryGetValue(pair.Key, out bool folder) || folder != pair.Value.IsFolder
                || !disk.TryGetValue(pair.Key + ".meta", out bool metaFolder) || metaFolder)
                throw new IOException("The disk and source index membership disagree: " + pair.Key);
    }

    private static string ReadText(string path, out Stamp stamp)
    {
        stamp = Fingerprint(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(input, Utf8, detectEncodingFromByteOrderMarks: true);
        string text = reader.ReadToEnd();
        if (Fingerprint(path) != stamp) throw new IOException("The companion changed while reading.");
        return text;
    }

    internal static Stamp Fingerprint(string path)
    {
        var before = new FileInfo(path);
        long length = before.Length, ticks = before.LastWriteTimeUtc.Ticks;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        string hash = Convert.ToHexString(SHA256.HashData(input));
        var after = new FileInfo(path);
        if (after.Length != length || after.LastWriteTimeUtc.Ticks != ticks)
            throw new IOException("A copy input changed while hashing.");
        return new Stamp(length, ticks, hash);
    }

    internal static AssetEntry CloneEntry(AssetEntry entry)
    {
        var children = new SubAssetEntry[entry.SubAssets.Length];
        for (int i = 0; i < children.Length; i++)
        {
            var child = entry.SubAssets[i];
            children[i] = new SubAssetEntry { Guid = child.Guid, Name = child.Name, StableSourceId = child.StableSourceId,
                TypeName = child.TypeName, Dependencies = (Guid[])child.Dependencies.Clone() };
        }
        return new AssetEntry { Guid = entry.Guid, Path = entry.Path, ImporterType = entry.ImporterType,
            SourceMetaImporterType = entry.SourceMetaImporterType,
            ImporterVersion = entry.ImporterVersion, LastModifiedTicks = entry.LastModifiedTicks,
            MetaFingerprint = entry.MetaFingerprint, PostprocessorHash = entry.PostprocessorHash, MainAssetTypeName = entry.MainAssetTypeName,
            Dependencies = (Guid[])entry.Dependencies.Clone(), Labels = (string[])entry.Labels.Clone(),
            SubAssets = children, IsFolder = entry.IsFolder, NeedsReimport = entry.NeedsReimport };
    }

    internal static bool SameEntry(AssetEntry a, AssetEntry b)
    {
        if (a.Guid != b.Guid || a.Path != b.Path || a.IsFolder != b.IsFolder || a.ImporterType != b.ImporterType
            || a.SourceMetaImporterType != b.SourceMetaImporterType
            || a.ImporterVersion != b.ImporterVersion || a.LastModifiedTicks != b.LastModifiedTicks
            || a.MetaFingerprint != b.MetaFingerprint || a.PostprocessorHash != b.PostprocessorHash || a.MainAssetTypeName != b.MainAssetTypeName
            || a.NeedsReimport != b.NeedsReimport || !a.Dependencies.AsSpan().SequenceEqual(b.Dependencies)
            || !a.Labels.AsSpan().SequenceEqual(b.Labels) || a.SubAssets.Length != b.SubAssets.Length) return false;
        for (int i = 0; i < a.SubAssets.Length; i++)
        {
            var x = a.SubAssets[i]; var y = b.SubAssets[i];
            if (x.Guid != y.Guid || x.Name != y.Name || x.StableSourceId != y.StableSourceId || x.TypeName != y.TypeName
                || !x.Dependencies.AsSpan().SequenceEqual(y.Dependencies)) return false;
        }
        return true;
    }
}
