// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

using XEngine.Echo;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.Projects.Scripting;

namespace XEngine.Editor.Packaging;

public sealed class PackageDependencyOptions
{
    public bool IncludeDependencies { get; set; } = true;
    public bool IncludeScriptDependencies { get; set; } = true;
    public bool IncludeAsmDefClosure { get; set; } = true;
    public bool IncludeFolderMetas { get; set; } = true;
    public bool IncludeEmptySelectedFolders { get; set; } = true;
}

public sealed class PackageDependencyNode
{
    public string Path { get; init; } = "";
    public Guid Guid { get; init; }
    public bool IsFolder { get; init; }
    public bool IsExplicit { get; set; }
    public PackageDependencyKind DependencyKind { get; set; } = PackageDependencyKind.Explicit;
    public string ImporterType { get; init; } = "";
    public int ImporterVersion { get; init; } = 1;
    public string MainAssetType { get; init; } = "";
    public long FileSize { get; init; }
    public List<string> Labels { get; init; } = new();
    public List<string> Dependencies { get; init; } = new();
    public List<PackageSubAssetRecord> SubAssets { get; init; } = new();
    public List<ResolvedCompanionFile> Companions { get; init; } = new();
    public List<string> Reasons { get; init; } = new();
}

public sealed class PackageDependencyCollection
{
    public List<PackageDependencyNode> Nodes { get; } = new();
    public List<PackageDependencyRecord> PackageDependencies { get; } = new();
    public List<PackageImporterRecord> ImportersUsed { get; } = new();
    public List<PackageTypeReference> ReferencedTypes { get; } = new();

    /// <summary>
    /// Additional .cs files in the same folder as auto-discovered default-assembly scripts,
    /// surfaced as optional hints in the Export UI so users can opt into helper classes.
    /// </summary>
    public List<string> DefaultAssemblySiblingScriptHints { get; } = new();
}

/// <summary>
/// Builds a complete, deterministic dependency closure for a set of explicitly selected project assets.
/// Walks main dependencies, sub-asset dependencies, .meta GUID references, text companions/#include,
/// Echo <c>$type</c> script/asmdef references, and ancestor folder .metas while cleanly separating
/// read-only <c>Packages/&lt;name&gt;/</c> requirements into <see cref="PackageDependencyRecord"/> entries.
/// </summary>
public static partial class PackageDependencyCollector
{
    private static readonly HashSet<string> s_echoAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".prefab", ".scene", ".mat", ".asset", ".controller", ".overridecontroller",
        ".anim", ".motion", ".mask", ".avatar", ".transition", ".transitionlibrary",
        ".timeline", ".pipeline", ".renderer", ".volumeprofile", ".postprofile",
        ".shadergraph", ".vfx", ".nodeplay", ".buildprofile", ".navmesh",
        ".physicmaterial", ".physicmaterial2d", ".spriteatlas", ".preset"
    };

    private static readonly HashSet<string> s_engineCoreAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "XEngine.Runtime", "XEngine.Editor", "XEngine.Editor.UI", "XEngine.Editor.UI.Rendering",
        "Vector", "Echo", "Clay", "Drift", "Quill", "Paper", "Origami", "Scribe", "Photonic", "Rosetta",
        "mscorlib", "netstandard", "System", "System.Private.CoreLib", "System.Runtime", "System.Collections"
    };

    [GeneratedRegex(@"\b(?:class|struct|record|enum|interface)\s+([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.CultureInvariant)]
    private static partial Regex TypeDeclRegex();

    public static PackageDependencyCollection Collect(
        Project project,
        EditorAssetBackend db,
        IEnumerable<string> explicitPaths,
        PackageDependencyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(explicitPaths);
        options ??= new PackageDependencyOptions();

        var collection = new PackageDependencyCollection();
        string fullAssetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.AssetsPath));

        // 1. Discover UPM packages and assembly definitions across Assets/ and Packages/.
        IReadOnlyList<ResolvedPackage> resolvedPackages = PackageManager.Resolve(project);
        var packageByName = new Dictionary<string, ResolvedPackage>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < resolvedPackages.Count; i++)
            packageByName[resolvedPackages[i].Name] = resolvedPackages[i];

        List<AsmDefFile> allAsmDefs = AssemblyDefinitionDatabase.LoadAll(project);
        var asmDefByName = new Dictionary<string, AsmDefFile>(StringComparer.OrdinalIgnoreCase);
        var assemblyToPackage = new Dictionary<string, ResolvedPackage>(StringComparer.OrdinalIgnoreCase);
        var projectAsmDefs = new List<AsmDefFile>();

        for (int i = 0; i < allAsmDefs.Count; i++)
        {
            AsmDefFile asm = allAsmDefs[i];
            asmDefByName[asm.Name] = asm;

            ResolvedPackage? ownerPkg = FindOwningPackage(asm.FilePath, resolvedPackages);
            if (ownerPkg != null)
                assemblyToPackage[asm.Name] = ownerPkg;
            else if (IsInsideRoot(asm.FilePath, fullAssetsRoot))
                projectAsmDefs.Add(asm);
        }

        // Index every tracked Assets/ path once for fast lookup and folder expansion.
        string[] allDbPaths = db.GetAllAssetPaths();
        var trackedAssetsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var defaultAssemblyScripts = new List<string>(); // .cs files not owned by any project asmdef
        var allAssetsScriptsByShortName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < allDbPaths.Length; i++)
        {
            string p = allDbPaths[i].Replace('\\', '/');
            if (IsPackageLogicalPath(p)) continue;
            trackedAssetsSet.Add(p);

            if (p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                string absCs = Path.Combine(fullAssetsRoot, p.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(absCs) && AssemblyDefinitionDatabase.FindOwner(absCs, projectAsmDefs) == null)
                {
                    defaultAssemblyScripts.Add(p);
                    string shortName = Path.GetFileNameWithoutExtension(p);
                    if (!allAssetsScriptsByShortName.TryGetValue(shortName, out var list))
                    {
                        list = new List<string>();
                        allAssetsScriptsByShortName[shortName] = list;
                    }
                    list.Add(p);
                }
            }
        }

        // 2. State tracking for BFS.
        var nodesByPath = new Dictionary<string, PackageDependencyNode>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Path, bool IsExplicit, PackageDependencyKind Kind, string? Reason)>();
        var packageDepMap = new Dictionary<string, PackageDependencyRecord>(StringComparer.OrdinalIgnoreCase);
        var packageDepReasons = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var importerMap = new Dictionary<string, PackageImporterRecord>(StringComparer.Ordinal);
        var typeRefMap = new Dictionary<string, PackageTypeReference>(StringComparer.Ordinal);
        var includedAsmDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var siblingHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void RecordPackageDependency(string pkgName, string reason)
        {
            if (string.IsNullOrWhiteSpace(pkgName)) return;
            if (!packageDepMap.TryGetValue(pkgName, out var rec))
            {
                packageByName.TryGetValue(pkgName, out ResolvedPackage? pkg);
                string? ver = pkg?.Version;
                string? range = !string.IsNullOrWhiteSpace(ver) && SemanticVersion.TryParse(ver, out _)
                    ? "^" + ver
                    : null;
                rec = new PackageDependencyRecord
                {
                    Name = pkgName,
                    ExportedVersion = ver,
                    VersionRange = range
                };
                packageDepMap[pkgName] = rec;
                packageDepReasons[pkgName] = new HashSet<string>(StringComparer.Ordinal);
            }
            if (packageDepReasons[pkgName].Add(reason))
                rec.Reasons.Add(reason);
        }

        void EnqueueAssetOrPackage(string rawPath, bool isExplicit, PackageDependencyKind kind, string? reason)
        {
            string norm = rawPath.Replace('\\', '/').Trim('/');
            if (norm.Length == 0) return;

            if (IsPackageLogicalPath(norm))
            {
                if (TryExtractPackageName(norm, out string pkgName))
                    RecordPackageDependency(pkgName, reason ?? ("AssetRef:" + norm));
                return;
            }

            if (!PackagePathSafety.TryNormalizeAssetPath(norm, out string clean, out _))
                return;

            if (nodesByPath.TryGetValue(clean, out var existing))
            {
                if (isExplicit)
                {
                    existing.IsExplicit = true;
                    existing.DependencyKind = PackageDependencyKind.Explicit;
                }
                if (!string.IsNullOrEmpty(reason) && !existing.Reasons.Contains(reason))
                    existing.Reasons.Add(reason);
                return;
            }

            queue.Enqueue((clean, isExplicit, kind, reason));
        }

        void EnqueueAsmDefClosure(string asmName, string sourceReason)
        {
            if (!options.IncludeAsmDefClosure || !includedAsmDefs.Add(asmName)) return;

            if (assemblyToPackage.TryGetValue(asmName, out ResolvedPackage? pkg))
            {
                RecordPackageDependency(pkg.Name, sourceReason);
                return;
            }

            if (!asmDefByName.TryGetValue(asmName, out AsmDefFile? asm)) return;
            if (!IsInsideRoot(asm.FilePath, fullAssetsRoot)) return;

            string asmRel = Path.GetRelativePath(fullAssetsRoot, asm.FilePath).Replace('\\', '/');
            EnqueueAssetOrPackage(asmRel, false, PackageDependencyKind.ScriptDependency, sourceReason);

            // Include all scripts under this asmdef directory owned by it (nearest-ancestor rule).
            if (Directory.Exists(asm.Directory))
            {
                foreach (string csAbs in Directory.EnumerateFiles(asm.Directory, "*.cs", SearchOption.AllDirectories))
                {
                    if (AssemblyDefinitionDatabase.FindOwner(csAbs, projectAsmDefs) != asm) continue;
                    string csRel = Path.GetRelativePath(fullAssetsRoot, csAbs).Replace('\\', '/');
                    EnqueueAssetOrPackage(csRel, false, PackageDependencyKind.ScriptDependency, $"AsmDef:{asm.Name}");
                }
            }

            // Include explicitly referenced managed plugins (.dll) when present in Assets/.
            if (asm.Definition.PrecompiledReferences is { Count: > 0 })
            {
                for (int r = 0; r < asm.Definition.PrecompiledReferences.Count; r++)
                {
                    string dllName = asm.Definition.PrecompiledReferences[r];
                    for (int p = 0; p < allDbPaths.Length; p++)
                    {
                        string dbPath = allDbPaths[p];
                        if (IsPackageLogicalPath(dbPath)) continue;
                        if (string.Equals(Path.GetFileName(dbPath), dllName, StringComparison.OrdinalIgnoreCase))
                            EnqueueAssetOrPackage(dbPath, false, PackageDependencyKind.ScriptDependency, $"AsmDefPlugin:{asm.Name}");
                    }
                }
            }

            // Transitively follow asmdef References.
            for (int r = 0; r < asm.Definition.References.Count; r++)
                EnqueueAsmDefClosure(asm.Definition.References[r], $"AsmDefRef:{asm.Name}");
        }

        // 3. Seed explicit paths (expanding folders).
        foreach (string rawInput in explicitPaths)
        {
            if (string.IsNullOrWhiteSpace(rawInput)) continue;
            string cleanInput = rawInput.Replace('\\', '/').Trim('/');
            if (IsPackageLogicalPath(cleanInput)) continue;

            string absInput = Path.Combine(fullAssetsRoot, cleanInput.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(absInput))
            {
                string prefix = cleanInput.Length == 0 ? "" : cleanInput + "/";
                int matchedChildren = 0;
                for (int i = 0; i < allDbPaths.Length; i++)
                {
                    string p = allDbPaths[i].Replace('\\', '/');
                    if (IsPackageLogicalPath(p)) continue;
                    if (prefix.Length == 0 || p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        AssetEntry? childEntry = db.GetEntry(p);
                        if (childEntry != null && childEntry.IsFolder && !options.IncludeEmptySelectedFolders)
                            continue;
                        EnqueueAssetOrPackage(p, isExplicit: true, PackageDependencyKind.Explicit, reason: null);
                        matchedChildren++;
                    }
                }

                if (matchedChildren == 0 && options.IncludeEmptySelectedFolders && cleanInput.Length > 0)
                    EnqueueAssetOrPackage(cleanInput, isExplicit: true, PackageDependencyKind.Explicit, reason: null);
            }
            else if (File.Exists(absInput))
            {
                EnqueueAssetOrPackage(cleanInput, isExplicit: true, PackageDependencyKind.Explicit, reason: null);
            }
        }

        // 4. BFS expansion.
        string defaultGameAsm = project.Name + ".Game";
        string defaultEditorAsm = project.Name + ".Editor";

        while (queue.Count > 0)
        {
            var (relPath, isExplicit, kind, reason) = queue.Dequeue();
            if (!visited.Add(relPath))
            {
                if (nodesByPath.TryGetValue(relPath, out var existing))
                {
                    if (isExplicit)
                    {
                        existing.IsExplicit = true;
                        existing.DependencyKind = PackageDependencyKind.Explicit;
                    }
                    if (!string.IsNullOrEmpty(reason) && !existing.Reasons.Contains(reason))
                        existing.Reasons.Add(reason);
                }
                continue;
            }

            string absPath = Path.Combine(fullAssetsRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
            bool isDir = Directory.Exists(absPath);
            bool isFile = !isDir && File.Exists(absPath);
            if (!isDir && !isFile) continue;

            AssetEntry? entry = db.GetEntry(relPath);
            string metaPath = MetaFile.GetMetaPath(absPath);
            MetaFileData? meta = null;
            if (File.Exists(metaPath))
            {
                try { meta = MetaFile.Read(metaPath); } catch { }
            }

            Guid guid = entry?.Guid ?? meta?.Guid ?? Guid.Empty;
            string importerType = entry?.ImporterType ?? meta?.ImporterType ?? (isDir ? "DefaultImporter" : "");
            int importerVersion = entry?.ImporterVersion > 0
                ? entry.ImporterVersion
                : (meta?.ImporterVersion > 0 ? meta.ImporterVersion : 1);

            var node = new PackageDependencyNode
            {
                Path = relPath,
                Guid = guid,
                IsFolder = isDir,
                IsExplicit = isExplicit,
                DependencyKind = isExplicit ? PackageDependencyKind.Explicit : kind,
                ImporterType = importerType,
                ImporterVersion = importerVersion,
                MainAssetType = entry?.MainAssetTypeName ?? "",
                FileSize = isFile ? new FileInfo(absPath).Length : 0L
            };
            if (!string.IsNullOrEmpty(reason))
                node.Reasons.Add(reason);

            if (entry?.Labels is { Length: > 0 })
                node.Labels.AddRange(entry.Labels);
            else if (meta?.Labels is { Length: > 0 })
                node.Labels.AddRange(meta.Labels);

            if (entry?.SubAssets is { Length: > 0 })
            {
                for (int s = 0; s < entry.SubAssets.Length; s++)
                {
                    SubAssetEntry sub = entry.SubAssets[s];
                    node.SubAssets.Add(new PackageSubAssetRecord
                    {
                        Guid = sub.Guid.ToString(),
                        StableSourceId = sub.StableSourceId ?? "",
                        Name = sub.Name ?? "",
                        TypeName = sub.TypeName ?? ""
                    });
                }
            }

            nodesByPath[relPath] = node;

            // Record importer usage & owning package (if the importer comes from an optional UPM package).
            if (!isDir && !string.IsNullOrEmpty(importerType))
            {
                string? importerOwnerPkg = ResolveImporterOwnerPackage(importerType, assemblyToPackage);
                if (!importerMap.ContainsKey(importerType))
                {
                    var rec = new PackageImporterRecord
                    {
                        ImporterType = importerType,
                        ImporterVersion = importerVersion,
                        OwnerPackage = importerOwnerPkg
                    };
                    importerMap[importerType] = rec;
                    collection.ImportersUsed.Add(rec);
                }
                else if (importerMap[importerType].ImporterVersion < importerVersion)
                {
                    importerMap[importerType].ImporterVersion = importerVersion;
                }

                if (importerOwnerPkg != null)
                    RecordPackageDependency(importerOwnerPkg, $"Importer:{importerType}");
            }

            if (isDir) continue;

            // Always resolve companions for the asset itself (even when IncludeDependencies == false,
            // a .gltf without its .bin or .obj without .mtl is broken).
            CompanionResolutionResult compResult = PackageCompanionResolver.Resolve(
                fullAssetsRoot,
                absPath,
                p => trackedAssetsSet.Contains(p));
            node.Companions.AddRange(compResult.Companions);

            if (!options.IncludeDependencies) continue;

            // 4a. Tracked text-directive dependencies (.shader #include, .gltf URI texture, .obj .mtl).
            for (int c = 0; c < compResult.TrackedAssetDependencies.Count; c++)
            {
                string depPath = compResult.TrackedAssetDependencies[c];
                Guid depGuid = db.PathToGuid(depPath);
                if (depGuid != Guid.Empty && !node.Dependencies.Contains(depGuid.ToString()))
                    node.Dependencies.Add(depGuid.ToString());
                EnqueueAssetOrPackage(depPath, false, PackageDependencyKind.AssetDependency, $"Referenced by {relPath}");
            }

            // 4b. Main asset dependencies (AssetEntry + DependencyGraph).
            var seenDepGuids = new HashSet<Guid>();
            if (entry != null)
            {
                if (entry.Dependencies != null)
                {
                    for (int d = 0; d < entry.Dependencies.Length; d++)
                        seenDepGuids.Add(entry.Dependencies[d]);
                }

                foreach (Guid graphDep in db.Dependencies.GetDependencies(entry.Guid))
                    seenDepGuids.Add(graphDep);

                foreach (Guid depGuid in seenDepGuids)
                {
                    if (depGuid == Guid.Empty || depGuid == guid) continue;
                    string depGuidStr = depGuid.ToString();
                    if (!node.Dependencies.Contains(depGuidStr))
                        node.Dependencies.Add(depGuidStr);

                    string? depPath = db.GuidToPathIncludingSubAssets(depGuid);
                    if (depPath != null)
                        EnqueueAssetOrPackage(depPath, false, PackageDependencyKind.AssetDependency, $"Referenced by {relPath}");
                }

                // 4c. Sub-asset dependencies (e.g., Model sub-materials referencing external textures).
                if (entry.SubAssets != null)
                {
                    for (int s = 0; s < entry.SubAssets.Length; s++)
                    {
                        Guid[]? subDeps = entry.SubAssets[s].Dependencies;
                        if (subDeps == null) continue;
                        for (int d = 0; d < subDeps.Length; d++)
                        {
                            Guid subDep = subDeps[d];
                            if (subDep == Guid.Empty || subDep == guid) continue;
                            string subDepStr = subDep.ToString();
                            if (!node.Dependencies.Contains(subDepStr))
                                node.Dependencies.Add(subDepStr);

                            string? depPath = db.GuidToPathIncludingSubAssets(subDep);
                            if (depPath != null)
                                EnqueueAssetOrPackage(depPath, false, PackageDependencyKind.SubAssetDependency,
                                    $"SubAsset '{entry.SubAssets[s].Name}' in {relPath}");
                        }
                    }
                }
            }

            // 4d. .meta settings GUID references (e.g. avatarSourceGuid, materialRemaps, extractRemap).
            if (meta?.Settings != null)
            {
                var metaGuids = new HashSet<Guid>();
                CollectGuidsFromEcho(meta.Settings, metaGuids);
                foreach (Guid mg in metaGuids)
                {
                    if (mg == Guid.Empty || mg == guid) continue;
                    string? depPath = db.GuidToPathIncludingSubAssets(mg);
                    if (depPath != null)
                    {
                        string mgStr = mg.ToString();
                        if (!node.Dependencies.Contains(mgStr))
                            node.Dependencies.Add(mgStr);
                        EnqueueAssetOrPackage(depPath, false, PackageDependencyKind.MetaDependency, $"Meta setting in {relPath}");
                    }
                }
            }

            // 4e. Echo native asset $type inspection -> scripts, asmdefs, and UPM package types.
            string ext = Path.GetExtension(absPath);
            if (s_echoAssetExtensions.Contains(ext))
            {
                var referencedTypeNames = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    string text = File.ReadAllText(absPath);
                    EchoObject echo = EchoObject.ReadFromString(text);
                    CollectEchoTypeNames(echo, referencedTypeNames);
                }
                catch { /* skip unparsable text */ }

                foreach (string rawType in referencedTypeNames)
                {
                    (string fullType, string? asmName) = SplitTypeAndAssembly(rawType);
                    if (string.IsNullOrEmpty(fullType)) continue;
                    if (!string.IsNullOrEmpty(asmName) && IsEngineCoreAssembly(asmName)) continue;
                    if (string.IsNullOrEmpty(asmName) && (fullType.StartsWith("XEngine.Runtime.", StringComparison.Ordinal)
                        || fullType.StartsWith("XEngine.Vector.", StringComparison.Ordinal)
                        || fullType.StartsWith("System.", StringComparison.Ordinal)))
                        continue;

                    string? ownerUpmPkg = null;
                    bool definedInPackage = false;

                    if (!string.IsNullOrEmpty(asmName) && assemblyToPackage.TryGetValue(asmName, out ResolvedPackage? upmPkg))
                    {
                        ownerUpmPkg = upmPkg.Name;
                        RecordPackageDependency(upmPkg.Name, $"Type:{fullType}");
                    }
                    else if (options.IncludeScriptDependencies)
                    {
                        if (!string.IsNullOrEmpty(asmName) && asmDefByName.ContainsKey(asmName))
                        {
                            EnqueueAsmDefClosure(asmName, $"Type:{fullType} in {relPath}");
                            definedInPackage = true;
                        }
                        else if (string.IsNullOrEmpty(asmName)
                            || string.Equals(asmName, defaultGameAsm, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(asmName, defaultEditorAsm, StringComparison.OrdinalIgnoreCase))
                        {
                            string? scriptRel = FindDefaultAssemblyScript(fullType, fullAssetsRoot, allAssetsScriptsByShortName, defaultAssemblyScripts);
                            if (scriptRel != null)
                            {
                                EnqueueAssetOrPackage(scriptRel, false, PackageDependencyKind.ScriptDependency, $"Type:{fullType} in {relPath}");
                                definedInPackage = true;

                                // Record sibling scripts in the same folder as optional export hints.
                                string scriptDir = Path.GetDirectoryName(scriptRel)?.Replace('\\', '/') ?? "";
                                for (int i = 0; i < defaultAssemblyScripts.Count; i++)
                                {
                                    string cand = defaultAssemblyScripts[i];
                                    string candDir = Path.GetDirectoryName(cand)?.Replace('\\', '/') ?? "";
                                    if (!cand.Equals(scriptRel, StringComparison.OrdinalIgnoreCase)
                                        && candDir.Equals(scriptDir, StringComparison.OrdinalIgnoreCase))
                                    {
                                        siblingHints.Add(cand);
                                    }
                                }
                            }
                        }
                    }

                    if (!typeRefMap.TryGetValue(rawType, out var tref))
                    {
                        tref = new PackageTypeReference
                        {
                            FullName = rawType,
                            DefinedInPackage = definedInPackage,
                            OwnerUpmPackage = ownerUpmPkg
                        };
                        typeRefMap[rawType] = tref;
                        collection.ReferencedTypes.Add(tref);
                    }
                    else if (definedInPackage)
                    {
                        tref.DefinedInPackage = true;
                    }
                }
            }

            // 4f. If a .cs script itself was explicitly selected, include its owning .asmdef closure.
            if (options.IncludeScriptDependencies && options.IncludeAsmDefClosure
                && ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
            {
                AsmDefFile? ownerAsm = AssemblyDefinitionDatabase.FindOwner(absPath, projectAsmDefs);
                if (ownerAsm != null)
                    EnqueueAsmDefClosure(ownerAsm.Name, $"Script owner of {relPath}");
            }
            else if (options.IncludeScriptDependencies && options.IncludeAsmDefClosure
                && ext.Equals(".asmdef", StringComparison.OrdinalIgnoreCase))
            {
                for (int a = 0; a < projectAsmDefs.Count; a++)
                {
                    if (string.Equals(Path.GetFullPath(projectAsmDefs[a].FilePath), Path.GetFullPath(absPath), StringComparison.OrdinalIgnoreCase))
                    {
                        EnqueueAsmDefClosure(projectAsmDefs[a].Name, $"AsmDef:{projectAsmDefs[a].Name}");
                        break;
                    }
                }
            }
        }

        // 5. Add ancestor folder .meta nodes so folder GUIDs and labels survive export/import.
        if (options.IncludeFolderMetas)
        {
            var ancestorFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in nodesByPath.Keys)
            {
                string? dir = Path.GetDirectoryName(path)?.Replace('\\', '/');
                while (!string.IsNullOrEmpty(dir))
                {
                    if (!ancestorFolders.Add(dir)) break;
                    dir = Path.GetDirectoryName(dir)?.Replace('\\', '/');
                }
            }

            foreach (string folderRel in ancestorFolders)
            {
                if (nodesByPath.ContainsKey(folderRel)) continue;
                string folderAbs = Path.Combine(fullAssetsRoot, folderRel.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(folderAbs)) continue;

                string metaPath = MetaFile.GetMetaPath(folderAbs);
                AssetEntry? folderEntry = db.GetEntry(folderRel);
                MetaFileData? folderMeta = null;
                if (File.Exists(metaPath))
                {
                    try { folderMeta = MetaFile.Read(metaPath); } catch { }
                }

                Guid folderGuid = folderEntry?.Guid ?? folderMeta?.Guid ?? Guid.Empty;
                if (folderGuid == Guid.Empty) continue;

                var folderNode = new PackageDependencyNode
                {
                    Path = folderRel,
                    Guid = folderGuid,
                    IsFolder = true,
                    IsExplicit = false,
                    DependencyKind = PackageDependencyKind.FolderMeta,
                    ImporterType = folderEntry?.ImporterType ?? folderMeta?.ImporterType ?? "DefaultImporter",
                    ImporterVersion = folderEntry?.ImporterVersion > 0 ? folderEntry.ImporterVersion : 1,
                    FileSize = 0
                };
                if (folderEntry?.Labels is { Length: > 0 })
                    folderNode.Labels.AddRange(folderEntry.Labels);
                else if (folderMeta?.Labels is { Length: > 0 })
                    folderNode.Labels.AddRange(folderMeta.Labels);

                nodesByPath[folderRel] = folderNode;
            }
        }

        // 6. Finalize deterministic output order: folders first (top-down), then files alphabetically.
        collection.Nodes.AddRange(nodesByPath.Values);
        collection.Nodes.Sort((a, b) =>
        {
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        });

        collection.PackageDependencies.AddRange(packageDepMap.Values);
        collection.PackageDependencies.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        collection.ImportersUsed.Sort((a, b) => string.Compare(a.ImporterType, b.ImporterType, StringComparison.OrdinalIgnoreCase));
        collection.ReferencedTypes.Sort((a, b) => string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase));

        foreach (string hint in siblingHints)
        {
            if (!nodesByPath.ContainsKey(hint))
                collection.DefaultAssemblySiblingScriptHints.Add(hint);
        }
        collection.DefaultAssemblySiblingScriptHints.Sort(StringComparer.OrdinalIgnoreCase);

        return collection;
    }

    private static string? ResolveImporterOwnerPackage(string importerType, Dictionary<string, ResolvedPackage> assemblyToPackage)
    {
        try
        {
            var importer = EditorRegistries.CreateImporterByName(importerType);
            if (importer == null) return null;
            string? asmName = importer.GetType().Assembly.GetName().Name;
            if (!string.IsNullOrEmpty(asmName) && assemblyToPackage.TryGetValue(asmName, out ResolvedPackage? pkg))
                return pkg.Name;
        }
        catch { }
        return null;
    }

    private static ResolvedPackage? FindOwningPackage(string absolutePath, IReadOnlyList<ResolvedPackage> packages)
    {
        string full = Path.GetFullPath(absolutePath);
        for (int i = 0; i < packages.Count; i++)
            if (packages[i].Contains(full))
                return packages[i];
        return null;
    }

    private static bool IsInsideRoot(string absolutePath, string fullRoot)
    {
        string full = Path.GetFullPath(absolutePath);
        string prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPackageLogicalPath(string path)
        => path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase);

    private static bool TryExtractPackageName(string packageLogicalPath, out string packageName)
    {
        packageName = "";
        if (!IsPackageLogicalPath(packageLogicalPath)) return false;
        string rest = packageLogicalPath["Packages/".Length..];
        int slash = rest.IndexOf('/');
        packageName = slash >= 0 ? rest[..slash] : rest;
        return packageName.Length > 0;
    }

    private static bool IsEngineCoreAssembly(string assemblyName)
    {
        if (s_engineCoreAssemblies.Contains(assemblyName)) return true;
        return assemblyName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
            || assemblyName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase);
    }

    private static (string FullType, string? AssemblyName) SplitTypeAndAssembly(string rawType)
    {
        if (string.IsNullOrWhiteSpace(rawType)) return ("", null);
        // Handle generic brackets before splitting on top-level comma.
        int depth = 0;
        int commaIndex = -1;
        for (int i = 0; i < rawType.Length; i++)
        {
            char c = rawType[i];
            if (c == '[') depth++;
            else if (c == ']') depth--;
            else if (c == ',' && depth == 0)
            {
                commaIndex = i;
                break;
            }
        }

        if (commaIndex < 0)
            return (rawType.Trim(), null);

        string typePart = rawType[..commaIndex].Trim();
        string rest = rawType[(commaIndex + 1)..].Trim();
        int secondComma = rest.IndexOf(',');
        string asmPart = secondComma >= 0 ? rest[..secondComma].Trim() : rest;
        return (typePart, asmPart.Length > 0 ? asmPart : null);
    }

    private static string? FindDefaultAssemblyScript(
        string fullTypeName,
        string fullAssetsRoot,
        Dictionary<string, List<string>> scriptsByShortName,
        List<string> allDefaultScripts)
    {
        string shortName = fullTypeName;
        int genericTick = shortName.IndexOf('`');
        if (genericTick >= 0) shortName = shortName[..genericTick];
        int plus = shortName.LastIndexOf('+');
        if (plus >= 0) shortName = shortName[..plus]; // outer class for nested types
        int dot = shortName.LastIndexOf('.');
        if (dot >= 0) shortName = shortName[(dot + 1)..];
        if (shortName.Length == 0) return null;

        // Fast path: file name matches type name (<ShortName>.cs).
        if (scriptsByShortName.TryGetValue(shortName, out var matches) && matches.Count > 0)
            return matches[0];

        // Slow fallback: scan default-assembly .cs files for a matching type declaration.
        for (int i = 0; i < allDefaultScripts.Count; i++)
        {
            string rel = allDefaultScripts[i];
            string abs = Path.Combine(fullAssetsRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                string src = File.ReadAllText(abs);
                foreach (Match m in TypeDeclRegex().Matches(src))
                {
                    if (string.Equals(m.Groups[1].Value, shortName, StringComparison.Ordinal))
                        return rel;
                }
            }
            catch { }
        }

        return null;
    }

    private static void CollectGuidsFromEcho(EchoObject node, HashSet<Guid> guids)
    {
        if (node == null) return;
        if (node.TagType == EchoType.String)
        {
            if (Guid.TryParse(node.StringValue, out Guid g) && g != Guid.Empty)
                guids.Add(g);
        }
        else if (node.TagType == EchoType.Compound)
        {
            foreach (var kvp in node.Tags)
            {
                if (Guid.TryParse(kvp.Key, out Guid kg) && kg != Guid.Empty)
                    guids.Add(kg);
                CollectGuidsFromEcho(kvp.Value, guids);
            }
        }
        else if (node.TagType == EchoType.List && node.List != null)
        {
            for (int i = 0; i < node.List.Count; i++)
                CollectGuidsFromEcho(node.List[i], guids);
        }
    }

    private static void CollectEchoTypeNames(EchoObject node, HashSet<string> types)
    {
        if (node == null) return;
        if (node.TagType == EchoType.Compound)
        {
            if (node.TryGet("$type", out EchoObject? typeTag)
                && typeTag.TagType == EchoType.String
                && !string.IsNullOrWhiteSpace(typeTag.StringValue))
            {
                types.Add(typeTag.StringValue);
            }

            // StateMachineBehaviourSlot records managed behaviour types under "TypeName".
            if (node.TryGet("TypeName", out EchoObject? behType)
                && behType.TagType == EchoType.String
                && !string.IsNullOrWhiteSpace(behType.StringValue)
                && node.TryGet("Id", out _))
            {
                types.Add(behType.StringValue);
            }

            foreach (var kvp in node.Tags)
                CollectEchoTypeNames(kvp.Value, types);
        }
        else if (node.TagType == EchoType.List && node.List != null)
        {
            for (int i = 0; i < node.List.Count; i++)
                CollectEchoTypeNames(node.List[i], types);
        }
    }
}
