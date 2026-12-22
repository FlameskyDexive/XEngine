// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using FairyGUI;
using FairyGUI.Utils;

using XEngine.Editor;
using XEngine.Editor.Importers;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.FairyGUI.Editor;

/// <summary>
/// Imports FairyGUI binary package descriptors (<c>.fui</c> always, and <c>.bytes</c> only when
/// named <c>*_fui.bytes</c> with a valid FairyGUI magic header <c>0x46475549</c>).
/// </summary>
[ImporterFor(".fui", ".bytes", Priority = 100)]
public sealed class FairyGuiPackageImporter : AssetImporter
{
    private const uint FairyMagic = 0x46475549u; // "FGUI"

    public override int Version => 1;

    public override bool CanImport(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath))
            return false;

        string ext = Path.GetExtension(absolutePath);
        if (ext.Equals(".fui", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!ext.Equals(".bytes", StringComparison.OrdinalIgnoreCase))
            return false;

        string fileName = Path.GetFileName(absolutePath);
        if (!fileName.EndsWith("_fui.bytes", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!File.Exists(absolutePath))
            return true;

        try
        {
            Span<byte> header = stackalloc byte[4];
            using FileStream fs = File.OpenRead(absolutePath);
            if (fs.Read(header) < 4)
                return false;
            uint magic = ((uint)header[0] << 24) | ((uint)header[1] << 16) | ((uint)header[2] << 8) | header[3];
            return magic == FairyMagic;
        }
        catch
        {
            return false;
        }
    }

    public override bool Import(ImportContext ctx)
    {
        if (!CanImport(ctx.AbsolutePath))
            return false;

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(ctx.AbsolutePath);
        }
        catch
        {
            return false;
        }

        if (bytes.Length < 12)
            return false;

        if (!TryParsePackageHeader(bytes, out string packageId, out string packageName,
                out List<string> atlasFiles, out List<string> componentNames))
        {
            return false;
        }

        List<AssetRef<Texture2D>> atlasTextures = new(atlasFiles.Count);
        string? dir = Path.GetDirectoryName(ctx.AbsolutePath);
        string fileStem = StripPackageSuffix(Path.GetFileName(ctx.AbsolutePath));

        for (int i = 0; i < atlasFiles.Count; i++)
        {
            string atlasFile = atlasFiles[i];
            if (string.IsNullOrEmpty(dir))
            {
                atlasTextures.Add(default);
                continue;
            }

            string candidate = Path.Combine(dir, atlasFile);
            if (!File.Exists(candidate) && !atlasFile.StartsWith(fileStem + "_", StringComparison.OrdinalIgnoreCase))
                candidate = Path.Combine(dir, fileStem + "_" + atlasFile);

            if (TryAddMetaDependency(candidate, ctx, nameof(Texture2D), out Guid guid))
                atlasTextures.Add(new AssetRef<Texture2D>(guid));
            else
                atlasTextures.Add(default);
        }

        FairyGuiPackageAsset asset = new()
        {
            Name = string.IsNullOrEmpty(packageName) ? fileStem : packageName,
            PackageId = packageId,
            PackageName = string.IsNullOrEmpty(packageName) ? fileStem : packageName,
            SourcePath = ctx.AbsolutePath,
            DescBytes = bytes,
            AtlasFileNames = atlasFiles,
            ComponentNames = componentNames,
            AtlasTextures = atlasTextures,
        };

        ctx.SetMainAsset(asset);
        return true;
    }

    internal static bool TryParsePackageHeader(
        byte[] bytes,
        out string packageId,
        out string packageName,
        out List<string> atlasFiles,
        out List<string> componentNames)
    {
        packageId = string.Empty;
        packageName = string.Empty;
        atlasFiles = new List<string>();
        componentNames = new List<string>();

        try
        {
            ByteBuffer buffer = new(bytes);
            if (buffer.ReadUint() != FairyMagic)
                return false;

            buffer.version = buffer.ReadInt();
            bool compressed = buffer.ReadBool();
            packageId = buffer.ReadString() ?? string.Empty;
            packageName = buffer.ReadString() ?? string.Empty;
            buffer.Skip(20);

            if (compressed)
            {
                byte[] buf = new byte[buffer.length - buffer.position];
                buffer.ReadBytes(buf, 0, buf.Length);
                byte[] inflated = InflateRaw(buf);
                int ver = buffer.version;
                buffer = new ByteBuffer(inflated) { version = ver };
            }

            bool ver2 = buffer.version >= 2;
            int indexTablePos = buffer.position;

            // Block 4: string table
            buffer.Seek(indexTablePos, 4);
            int strCount = buffer.ReadInt();
            string[] stringTable = new string[strCount];
            for (int i = 0; i < strCount; i++)
                stringTable[i] = buffer.ReadString() ?? string.Empty;
            buffer.stringTable = stringTable;

            // Block 1: package items
            buffer.Seek(indexTablePos, 1);
            int itemCount = buffer.ReadShort();
            for (int i = 0; i < itemCount; i++)
            {
                int nextPos = buffer.ReadInt();
                nextPos += buffer.position;

                PackageItemType type = (PackageItemType)buffer.ReadByte();
                _ = buffer.ReadS(); // id
                string? name = buffer.ReadS();
                _ = buffer.ReadS(); // path
                string? file = buffer.ReadS();
                bool exported = buffer.ReadBool();
                _ = buffer.ReadInt(); // width
                _ = buffer.ReadInt(); // height

                if (type == PackageItemType.Atlas && !string.IsNullOrEmpty(file))
                    atlasFiles.Add(file);
                else if (type == PackageItemType.Component && exported && !string.IsNullOrEmpty(name))
                    componentNames.Add(name);

                buffer.position = nextPos;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] InflateRaw(byte[] compressed)
    {
        using MemoryStream input = new(compressed);
        using System.IO.Compression.DeflateStream deflate = new(input, System.IO.Compression.CompressionMode.Decompress);
        using MemoryStream output = new();
        deflate.CopyTo(output);
        return output.ToArray();
    }

    private static string StripPackageSuffix(string fileName)
    {
        if (fileName.EndsWith("_fui.bytes", StringComparison.OrdinalIgnoreCase))
            return fileName[..^"_fui.bytes".Length];
        if (fileName.EndsWith(".fui", StringComparison.OrdinalIgnoreCase))
            return fileName[..^".fui".Length];
        return Path.GetFileNameWithoutExtension(fileName);
    }

    private static bool TryAddMetaDependency(string assetPath, ImportContext ctx, string role, out Guid guid)
    {
        guid = Guid.Empty;
        string metaPath = MetaFile.GetMetaPath(assetPath);
        if (!File.Exists(metaPath))
            return false;

        try
        {
            MetaFileData meta = MetaFile.Read(metaPath);
            if (meta.Guid == Guid.Empty)
                return false;
            guid = meta.Guid;
            ctx.AddDependency(guid, role);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
