// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.PackageRegistry;

namespace XEngine.Editor.Projects.Packages;

public readonly record struct PackageOperationResult(bool Success, string Message)
{
    public static PackageOperationResult Ok(string message) => new(true, message);
    public static PackageOperationResult Fail(string message) => new(false, message);
}

/// <summary>Transactional manifest mutations used by the Package Manager UI.</summary>
public static class PackageOperations
{
    public static PackageOperationResult Install(Project project, string packageName, string specifier)
    {
        if (string.IsNullOrWhiteSpace(packageName) || string.IsNullOrWhiteSpace(specifier))
            return PackageOperationResult.Fail("Package name and version/source specifier are required.");

        return Mutate(project, packageName, manifest => manifest.Dependencies[packageName] = specifier,
            resolved => FindPackage(resolved, packageName) == null
                ? $"Package '{packageName}' was not present after resolution."
                : ValidateDependencyClosure(resolved),
            $"Installed {packageName}.", $"Package '{packageName}' could not be resolved from '{specifier}'.");
    }

    public static PackageOperationResult Remove(Project project, string packageName)
        => Remove(project, packageName, confirmedCustom: null);

    // The ordinary remove entry point must never move user-authored files. Only the
    // confirmation dialog supplies the specific embedded mount the user reviewed.
    internal static PackageOperationResult RemoveCustom(Project project, ResolvedPackage confirmed)
        => Remove(project, confirmed.Name, confirmed);

    private static PackageOperationResult Remove(Project project, string packageName, ResolvedPackage? confirmedCustom)
    {
        IReadOnlyList<ResolvedPackage> before = PackageManager.Resolve(project);
        ProjectPackageManifest manifest = ProjectPackageManifest.ReadOrDefault(
            Path.Combine(project.PackagesPath, "manifest.json"));
        List<string> blockers = BuildDependencyChains(before, manifest, packageName);
        if (blockers.Count != 0)
        {
            blockers.Sort(StringComparer.OrdinalIgnoreCase);
            return PackageOperationResult.Fail(
                $"Cannot remove '{packageName}'; required by {string.Join(", ", blockers)}.");
        }

        if (confirmedCustom != null)
        {
            var current = FindPackage(before, packageName);
            if (confirmedCustom.Source != PackageSource.Embed || current?.Source != PackageSource.Embed
                || current.ResolvedRoot != confirmedCustom.ResolvedRoot || current.Version != confirmedCustom.Version
                || current.SourceSpecifier != confirmedCustom.SourceSpecifier)
                return PackageOperationResult.Fail($"'{packageName}' changed. Refresh and try again.");

            string root = current.ResolvedRoot;
            if (Path.GetDirectoryName(root) != project.PackagesPath || !Directory.Exists(root)
                || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                return PackageOperationResult.Fail("Only a package folder directly under this project's Packages/ can be removed.");

            // Keep the edited tree out of package discovery and cache pruning, even on platforms
            // without recycle bin support. A failed resolve can move it back without copying.
            string backups = Path.Combine(project.LibraryPath, "RemovedPackages");
            string backup = Path.Combine(backups, $"{Path.GetFileName(root)}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}");
            bool moved = false;
            return Mutate(project, packageName, updated =>
                {
                    if (updated.Dependencies.GetValueOrDefault(packageName) != current.SourceSpecifier)
                        throw new IOException($"The reference to '{packageName}' changed. Refresh and try again.");
                    Directory.CreateDirectory(backups);
                    Directory.Move(root, backup);
                    moved = true;
                    updated.Dependencies.Remove(packageName);
                    updated.Testables.RemoveAll(name => name.Equals(packageName, StringComparison.OrdinalIgnoreCase));
                },
                resolved => FindPackage(resolved, packageName)?.Source == PackageSource.Embed
                    ? $"'{packageName}' is still embedded." : ValidateDependencyClosure(resolved),
                $"Moved the custom package to Library/RemovedPackages/{Path.GetFileName(backup)}.",
                $"Could not remove '{packageName}'.", removingCustom: true,
                rollback: () => { if (moved) Directory.Move(backup, root); });
        }

        return Mutate(project, packageName, manifest => manifest.Dependencies.Remove(packageName),
            ValidateDependencyClosure, $"Removed {packageName} from direct dependencies.",
            $"Could not remove '{packageName}'.");
    }

    public static PackageOperationResult Update(Project project, string packageName, string version)
        => Install(project, packageName, version);

    internal static bool CanCustomize(ResolvedPackage? package)
        => package?.Source is PackageSource.Registry or PackageSource.Git or PackageSource.BuiltIn;

    /// <summary>Turn the installed version into a writable project package without modifying
    /// the Editor installation, registry, or Git repository it came from.</summary>
    public static PackageOperationResult Customize(Project project, string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName) || packageName.StartsWith('.') || packageName.EndsWith('~')
            || packageName.AsSpan().ContainsAny('/', '\\', ':') || packageName != packageName.Trim())
            return PackageOperationResult.Fail("Expected a package name, not a path.");

        ResolvedPackage? package = FindPackage(PackageManager.Resolve(project), packageName);
        if (package == null || !CanCustomize(package))
            return PackageOperationResult.Fail($"'{packageName}' is not an installed registry, Git or built-in package.");

        string destination = Path.Combine(project.PackagesPath, package.Name);
        if (Path.Exists(destination))
            return PackageOperationResult.Fail($"'{package.LogicalRoot}' already exists. No files were replaced.");

        // Stage outside the watched Packages/ tree. Directory.Move publishes the complete package
        // in one step and refuses to overwrite a folder created during the copy.
        string staging = Path.Combine(project.TempPath, $"custom-{Guid.NewGuid():N}");
        bool published = false;
        try
        {
            CopyEditablePackage(new DirectoryInfo(package.ResolvedRoot), staging);
            var metadata = PackageJson.Read(Path.Combine(staging, "package.json"));
            if (metadata?.Name != package.Name || metadata.Version != package.Version)
                return PackageOperationResult.Fail($"The installed package '{package.Name}' changed. Refresh and try again.");

            return Mutate(project, package.Name, manifest =>
                {
                    Directory.Move(staging, destination);
                    published = true;
                    manifest.Dependencies[package.Name] = "embed:" + package.Name;
                },
                resolved => FindPackage(resolved, package.Name) is { Source: PackageSource.Embed } embedded
                    && embedded.ResolvedRoot == destination
                    ? ValidateDependencyClosure(resolved)
                    : $"Could not mount '{package.LogicalRoot}'.",
                $"Custom package ready in {package.LogicalRoot}.", $"Could not customize '{package.Name}'.",
                customizedRoot: package.ResolvedRoot,
                rollback: () => { if (published) Directory.Move(destination, staging); });
        }
        catch (Exception ex)
        {
            return PackageOperationResult.Fail($"Could not customize '{package.Name}': {ex.Message}");
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static void CopyEditablePackage(DirectoryInfo source, string destination)
    {
        if ((source.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Cannot embed linked directory '{source.FullName}'.");
        Directory.CreateDirectory(destination);
        foreach (var item in source.EnumerateFileSystemInfos())
        {
            // A nested Git worktree would prevent the project repository from tracking edits.
            if (item.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            string target = Path.Combine(destination, item.Name);
            if (item is DirectoryInfo directory)
                CopyEditablePackage(directory, target);
            else if (item is FileInfo file)
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Cannot embed linked file '{file.FullName}'.");
                file.CopyTo(target).IsReadOnly = false;
            }
        }
    }

    private static PackageOperationResult Mutate(Project project, string packageName, Action<ProjectPackageManifest> mutation,
        Func<IReadOnlyList<ResolvedPackage>, string?> validate, string successMessage, string failureMessage,
        string? customizedRoot = null, bool removingCustom = false, Action? rollback = null)
    {
        string manifestPath = Path.Combine(project.PackagesPath, "manifest.json");
        string lockPath = PackageLockFile.GetPath(project);
        byte[]? previousManifest = ReadIfPresent(manifestPath);
        byte[]? previousLock = ReadIfPresent(lockPath);

        bool manifestWritten = false;
        try
        {
            ProjectPackageManifest manifest = ProjectPackageManifest.ReadForEdit(manifestPath);
            if (!removingCustom && EmbeddedPackage.Exists(project.PackagesPath, packageName, manifest.Dependencies.GetValueOrDefault(packageName)))
                return PackageOperationResult.Fail($"'{packageName}' is a custom package. Edit it in Packages/ instead.");
            mutation(manifest);
            manifest.Write(manifestPath);
            manifestWritten = true;
            PackageManager.Invalidate();
            IReadOnlyList<ResolvedPackage> resolved = PackageManager.Resolve(project);
            string? validationError = validate(resolved);
            if (validationError == null && (customizedRoot != null || removingCustom))
            {
                var locked = PackageLockFile.Read(project);
                var embedded = locked?.Packages.Find(p => p.Name == packageName && p.Source == "embed");
                if (locked == null || locked.ManifestHash != PackageLockFile.ComputeManifestHash(manifestPath)
                    || (removingCustom ? embedded != null : embedded?.ResolvedPath != "Packages/" + packageName))
                    validationError = "Could not save the package change to packages-lock.json.";
            }
            if (validationError == null)
            {
                // Only retire the old cache after the new mount and lock are both valid.
                if (!removingCustom) PackageCachePruner.Prune(project, customizedRoot);
                return PackageOperationResult.Ok(successMessage);
            }
            failureMessage += " " + validationError;
        }
        catch (Exception ex)
        {
            failureMessage += " " + ex.Message;
        }

        rollback?.Invoke();
        if (manifestWritten)
        {
            Restore(manifestPath, previousManifest);
            Restore(lockPath, previousLock);
            PackageManager.Invalidate();
            _ = PackageManager.Resolve(project);
        }
        return PackageOperationResult.Fail(failureMessage);
    }

    /// <summary>
    /// Returns an error when two resolved packages declare a mutual exclusion via
    /// <see cref="ResolvedPackage.Conflicts"/>. Either side listing the other is enough.
    /// </summary>
    internal static string? FindPackageConflict(IReadOnlyList<ResolvedPackage> packages)
    {
        for (int i = 0; i < packages.Count; i++)
        {
            ResolvedPackage left = packages[i];
            for (int j = i + 1; j < packages.Count; j++)
            {
                ResolvedPackage right = packages[j];
                if (DeclaresConflict(left, right.Name) || DeclaresConflict(right, left.Name))
                    return $"'{left.Name}' conflicts with '{right.Name}'.";
            }
        }

        return null;
    }

    private static bool DeclaresConflict(ResolvedPackage package, string otherName)
    {
        List<string> conflicts = package.Conflicts;
        for (int i = 0; i < conflicts.Count; i++)
        {
            if (string.Equals(conflicts[i], otherName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string? ValidateDependencyClosure(IReadOnlyList<ResolvedPackage> packages)
    {
        string? conflict = FindPackageConflict(packages);
        if (conflict != null)
            return conflict;

        var byName = new Dictionary<string, ResolvedPackage>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < packages.Count; i++)
            byName[packages[i].Name] = packages[i];

        for (int i = 0; i < packages.Count; i++)
        {
            ResolvedPackage package = packages[i];
            foreach (KeyValuePair<string, string> dependency in package.DependencySpecifiers)
            {
                if (!byName.TryGetValue(dependency.Key, out ResolvedPackage? resolvedDependency))
                    return $"'{package.Name}' requires missing package '{dependency.Key}'.";

                VersionRange? range = VersionRange.TryParse(dependency.Value);
                if (range != null
                    && SemanticVersion.TryParse(resolvedDependency.Version, out SemanticVersion resolvedVersion)
                    && !range.Value.Satisfies(resolvedVersion))
                {
                    return $"'{package.Name}' requires '{dependency.Key}' {dependency.Value}, "
                        + $"but {resolvedDependency.Version} was resolved.";
                }
            }
        }

        return null;
    }

    private static List<string> BuildDependencyChains(IReadOnlyList<ResolvedPackage> packages,
        ProjectPackageManifest manifest, string target)
    {
        var byName = new Dictionary<string, ResolvedPackage>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < packages.Count; i++)
            byName[packages[i].Name] = packages[i];

        var chains = new List<string>();
        var seenChains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in manifest.Dependencies.Keys)
        {
            if (string.Equals(root, target, StringComparison.OrdinalIgnoreCase)
                || !byName.ContainsKey(root))
                continue;

            var path = new List<string> { root };
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
            FindDependencyChains(root, target, byName, path, visiting, chains, seenChains);
        }
        return chains;
    }

    private static void FindDependencyChains(string current, string target,
        IReadOnlyDictionary<string, ResolvedPackage> packages, List<string> path,
        HashSet<string> visiting, List<string> chains, HashSet<string> seenChains)
    {
        if (!packages.TryGetValue(current, out ResolvedPackage? package))
            return;
        foreach (string dependency in package.DependencySpecifiers.Keys)
        {
            path.Add(dependency);
            if (string.Equals(dependency, target, StringComparison.OrdinalIgnoreCase))
            {
                string chain = string.Join(" -> ", path);
                if (seenChains.Add(chain))
                    chains.Add(chain);
            }
            else if (visiting.Add(dependency))
            {
                FindDependencyChains(dependency, target, packages, path, visiting, chains, seenChains);
                visiting.Remove(dependency);
            }
            path.RemoveAt(path.Count - 1);
        }
    }

    private static ResolvedPackage? FindPackage(IReadOnlyList<ResolvedPackage> packages, string name)
    {
        for (int i = 0; i < packages.Count; i++)
        {
            if (string.Equals(packages[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return packages[i];
        }
        return null;
    }

    private static byte[]? ReadIfPresent(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static void Restore(string path, byte[]? content)
    {
        if (content == null)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }

        string temporaryPath = path + ".rollback";
        File.WriteAllBytes(temporaryPath, content);
        File.Move(temporaryPath, path, overwrite: true);
    }
}
