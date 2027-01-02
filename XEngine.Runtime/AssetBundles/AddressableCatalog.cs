// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

namespace XEngine.Runtime.AssetBundles;

/// <summary>A validated, unpublished catalog pinned to its source and the release it was fetched against.</summary>
public sealed class AddressableCatalog
{
    internal AssetPackage Origin { get; }
    internal PackageManifest Manifest { get; }
    internal byte[] Bytes { get; }
    internal IRemoteService Remote { get; }
    internal IDownloadBackend Backend { get; }

    internal AddressableCatalog(AssetPackage origin, PackageManifest manifest, byte[] bytes,
        IRemoteService remote, IDownloadBackend backend)
    {
        Origin = origin;
        Manifest = manifest;
        Bytes = bytes;
        Remote = remote;
        Backend = backend;
    }

    /// <summary>Version advertised by the channel and confirmed by the manifest.</summary>
    public string Version => Manifest.PackageVersion;

    /// <summary>Number of bundles in the complete release, including reusable content.</summary>
    public int BundleCount => Manifest.BundleList.Count;
}

public sealed partial class AddressablePackage
{
    private static void ValidateToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100 || token is "." or ".." ||
            token.AsSpan().IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-") >= 0)
            throw new InvalidDataException("Invalid package or version identifier.");
    }

    private string ReadVersion(string dir)
    {
        string path = Path.Combine(dir, PackageFileNames.VersionFile(_name));
        if (new FileInfo(path).Length > 256) throw new InvalidDataException("Oversized version file.");
        string version = File.ReadAllText(path).Trim();
        ValidateToken(version);
        return version;
    }

    private byte[] ReadManifest(string dir, string version)
    {
        string path = Path.Combine(dir, PackageFileNames.ManifestFile(_name, version));
        if (new FileInfo(path).Length is < PackageManifestConsts.MinFileSize or > PackageManifestConsts.MaxFileSize)
            throw new InvalidDataException("Invalid manifest size.");
        return File.ReadAllBytes(path);
    }

    private PackageManifest ParseCatalog(string version, byte[] bytes, bool builtin)
    {
        if (!builtin && !_verifyCatalog(version, bytes))
            throw new InvalidDataException($"Untrusted catalog for '{_name}' version '{version}'.");
        var manifest = PackageManifestSerializer.Deserialize(bytes);
        if (manifest == null || manifest.PackageName != _name || manifest.PackageVersion != version ||
            !manifest.EnableAddressable || (manifest.BuildTarget != AssetBundlePlatform.Any && manifest.BuildTarget != _platform))
            throw new InvalidDataException($"Invalid addressable manifest for '{_name}' version '{version}'.");

        int count = manifest.BundleList.Count;
        // Every key must round-trip to this exact row. This catches duplicates using the
        // same case rules as loads, without building a second set of catalog indexes.
        foreach (var bundle in manifest.BundleList)
        {
            string file = bundle.FileName;
            if (string.IsNullOrWhiteSpace(bundle.BundleName) ||
                !manifest.TryGetBundleByName(bundle.BundleName, out var named) || named != bundle ||
                !file.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) ||
                file.AsSpan().IndexOfAny("/\\:\0") >= 0 ||
                !manifest.TryGetBundleByFileName(file, out var stored) || stored != bundle ||
                !bundle.BundleGuid.IsValid || !manifest.TryGetBundleByGuid(bundle.BundleGuid, out var byId) || byId != bundle ||
                !bundle.FileHash.IsValid || bundle.FileSize < AssetBundle.HeaderLength || bundle.IsEncrypted)
                throw new InvalidDataException($"Invalid or duplicate bundle '{file}'.");
            CheckDependencies(bundle.DependentBundleIds);
        }

        foreach (var asset in manifest.AssetList)
        {
            if (string.IsNullOrWhiteSpace(asset.Address) || asset.AssetGuid == Guid.Empty ||
                !manifest.TryGetAssetByAddress(asset.Address, out var named) || named != asset ||
                !manifest.TryGetAssetByGuid(asset.AssetGuid, out var byId) || byId != asset ||
                (uint)asset.BundleId >= (uint)count)
                throw new InvalidDataException($"Invalid or duplicate asset '{asset.Address}'.");
            CheckDependencies(asset.DependentBundleIds);
        }
        if (ProbeAddress != null && !manifest.TryGetAssetByAddress(ProbeAddress, out _))
            throw new InvalidDataException($"Required address '{ProbeAddress}' is missing.");
        return manifest;

        void CheckDependencies(int[] dependencies)
        {
            foreach (int dependency in dependencies)
                if ((uint)dependency >= (uint)count)
                    throw new InvalidDataException($"Out-of-range dependency {dependency}.");
        }
    }
}
