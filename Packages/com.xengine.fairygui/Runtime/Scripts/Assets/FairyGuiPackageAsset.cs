// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    /// <summary>
    /// Imported FairyGUI binary package (<c>.fui</c> or <c>*_fui.bytes</c>) produced by
    /// <c>FairyGuiPackageImporter</c>. Holds the package metadata, description bytes, and references
    /// to companion atlas textures so <see cref="UIPanel"/> / <see cref="UIPainter"/> and runtime
    /// scripts can load packages via <see cref="AssetRef{T}"/> as well as filesystem paths.
    /// </summary>
    public sealed class FairyGuiPackageAsset : ScriptableObject
    {
        public string PackageId = string.Empty;
        public string PackageName = string.Empty;
        public string SourcePath = string.Empty;
        public byte[] DescBytes = Array.Empty<byte>();
        public List<string> AtlasFileNames = new();
        public List<string> ComponentNames = new();
        public List<AssetRef<Texture2D>> AtlasTextures = new();

        /// <summary>
        /// Loads (or returns the already-loaded) <see cref="UIPackage"/> described by this asset.
        /// Prefers pre-imported <see cref="AtlasTextures"/> and falls back to sibling files next to
        /// <see cref="SourcePath"/> when running outside an imported asset database.
        /// </summary>
        public UIPackage? LoadIntoUIPackage()
        {
            if (!string.IsNullOrEmpty(PackageId))
            {
                UIPackage? existing = UIPackage.GetById(PackageId);
                if (existing != null)
                    return existing;
            }
            if (!string.IsNullOrEmpty(PackageName))
            {
                UIPackage? existing = UIPackage.GetByName(PackageName);
                if (existing != null)
                    return existing;
            }

            if (DescBytes != null && DescBytes.Length > 0)
            {
                string prefix = string.IsNullOrEmpty(SourcePath)
                    ? PackageName
                    : StripPackageSuffix(SourcePath);
                return UIPackage.AddPackage(DescBytes, prefix, ResolveResource);
            }

            if (!string.IsNullOrEmpty(SourcePath) && File.Exists(SourcePath))
                return UIPackage.AddPackage(SourcePath);

            return null;
        }

        private object? ResolveResource(string name, string extension, Type type, out DestroyMethod destroyMethod)
        {
            destroyMethod = DestroyMethod.None;

            string fileName = string.IsNullOrEmpty(extension) ? name : name + extension;
            string leaf = Path.GetFileName(fileName);

            if (type == typeof(Texture2D) || type == typeof(Texture))
            {
                for (int i = 0; i < AtlasFileNames.Count; i++)
                {
                    string atlasName = AtlasFileNames[i];
                    if (string.Equals(atlasName, leaf, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Path.GetFileNameWithoutExtension(atlasName), Path.GetFileNameWithoutExtension(leaf), StringComparison.OrdinalIgnoreCase))
                    {
                        if (i < AtlasTextures.Count && AtlasTextures[i].Res != null)
                            return AtlasTextures[i].Res;
                    }
                }
            }

            // Fallback to filesystem relative to SourcePath.
            if (!string.IsNullOrEmpty(SourcePath))
            {
                string? dir = Path.GetDirectoryName(SourcePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    string candidate = Path.Combine(dir, leaf);
                    if (!File.Exists(candidate) && !string.IsNullOrEmpty(extension))
                        candidate = Path.Combine(dir, Path.GetFileName(name) + extension);

                    if (File.Exists(candidate))
                    {
                        if (type == typeof(Texture2D) || type == typeof(Texture))
                        {
                            destroyMethod = DestroyMethod.Destroy;
                            return Texture2D.FromFile(candidate);
                        }
                        if (type == typeof(AudioClip))
                        {
                            destroyMethod = DestroyMethod.Destroy;
                            return new AudioClip(candidate, streamFromDisk: false);
                        }
                        if (type == typeof(byte[]))
                            return File.ReadAllBytes(candidate);
                    }
                }
            }

            return null;
        }

        private static string StripPackageSuffix(string path)
        {
            if (path.EndsWith("_fui.bytes", StringComparison.OrdinalIgnoreCase))
                return path[..^"_fui.bytes".Length];
            if (path.EndsWith(".fui", StringComparison.OrdinalIgnoreCase))
                return path[..^".fui".Length];
            return path;
        }
    }
}
