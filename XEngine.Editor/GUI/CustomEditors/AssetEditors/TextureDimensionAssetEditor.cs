using System;
using System.Globalization;

using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Shared read-only Inspector surface for runtime texture targets that are not 2D imports.</summary>
internal abstract class TextureDimensionAssetEditor : AssetImporterEditor
{
    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: false,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: DimensionPreviewKind,
        ThumbnailKind: DimensionPreviewKind);

    protected abstract AssetPreviewKind DimensionPreviewKind { get; }
    protected abstract string DimensionName { get; }

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        id = $"{id}_{entry.Guid:N}";
        Origami.Header(paper, $"{id}_header", $"{EditorIcons.Image}  {DimensionName}").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();

        if (asset is not Texture && asset is not RenderTexture)
        {
            Origami.Label(paper, $"{id}_missing", $"{DimensionName} failed to load.").Show();
            return;
        }

        Origami.Label(paper, $"{id}_readonly",
            asset is RenderTexture
                ? "Runtime render target. Configure its owner or camera to change it."
                : "Runtime texture. Change dimensions and import settings in the source asset.")
            .TextColor(EditorTheme.Ink400).Show();

        EditorGUI.SectionHeader(paper, $"{id}_summary", DimensionName);
        if (asset is Texture texture)
        {
            InfoRow(paper, $"{id}_type", "Texture Type", texture.Type.ToString());
            InfoRow(paper, $"{id}_format", "Format", texture.ImageFormat.ToString());
            InfoRow(paper, $"{id}_mips", "Mip Maps", texture.IsMipmapped ? "Generated" : "None");
            InfoRow(paper, $"{id}_levels", "Mip Levels", MipLevels(texture).ToString(CultureInfo.InvariantCulture));
            InfoRow(paper, $"{id}_mipmappable", "Mipmapping", texture.IsMipmappable ? "Supported" : "Not supported");
            InfoRow(paper, $"{id}_filter", "Filter", $"{texture.MinFilter} / {texture.MagFilter}");
            InfoRow(paper, $"{id}_wrap", "Wrap", texture.WrapMode.ToString());
            InfoRow(paper, $"{id}_aniso", "Anisotropic Level", texture.AnisoLevel.ToString(CultureInfo.InvariantCulture));
            InfoRow(paper, $"{id}_mipbias", "Mip Bias", texture.MipBias.ToString("0.###", CultureInfo.InvariantCulture));
        }
        DrawDimensions(paper, id, asset!);
    }

    /// <summary>
    /// The editor preview deliberately uses a metadata card for non-2D targets. A GPU readback of a
    /// volume/array/cubemap would allocate a full staging image on every Inspector selection and is
    /// not available on all backends. The card still gives Unity's always-present preview pane a
    /// useful, deterministic subject while the Project thumbnail remains a type-specific card.
    /// </summary>
    public override bool HasPreview(EngineObject? asset) => asset is Texture or RenderTexture;

    public override void OnPreviewGUI(Paper paper, string id, EngineObject asset, float width, float height)
    {
        string title = asset switch
        {
            Texture3D => "Texture 3D slice preview",
            Texture2DArray => "Texture 2D Array layer preview",
            Cubemap => "Cubemap face preview",
            RenderTexture => "Render Texture preview",
            _ => DimensionName + " preview",
        };

        using (paper.Column($"{id}_dimension_preview").Width(width).Height(height)
            .BackgroundColor(EditorTheme.Neutral600).Padding(12, 12, 12, 12).Enter())
        {
            EditorGUI.SectionHeader(paper, $"{id}_title", title, first: true);
            Origami.Label(paper, $"{id}_subject",
                "The Inspector keeps the target's dimensions and sampler state visible here. "
                + "Pixel readback is intentionally deferred until a backend-independent slice viewer is available.")
                .TextColor(EditorTheme.Ink300).Show();
            DrawPreviewFacts(paper, id, asset);
        }
    }

    private static void DrawPreviewFacts(Paper paper, string id, EngineObject asset)
    {
        if (asset is Texture texture)
        {
            InfoRow(paper, $"{id}_format", "Format", texture.ImageFormat.ToString());
            InfoRow(paper, $"{id}_mips", "Mip Maps", texture.IsMipmapped ? "Generated" : "None");
            InfoRow(paper, $"{id}_sampler", "Sampler", $"{texture.MinFilter} / {texture.MagFilter}");
        }
        if (asset is RenderTexture target)
        {
            InfoRow(paper, $"{id}_target", "Target", $"{target.Width} × {target.Height}");
            InfoRow(paper, $"{id}_lifetime", "Lifetime", target.IsTransient ? "Transient" : "Persistent");
        }
    }

    protected abstract void DrawDimensions(Paper paper, string id, EngineObject asset);

    protected static void InfoRow(Paper paper, string id, string label, string value)
        => EditorGUI.Row(paper, id, label, () => paper.Box($"{id}_value").Height(EditorTheme.RowHeight)
            .Text(value, EditorTheme.DefaultFont!).TextColor(EditorTheme.Ink400)
            .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft));

    internal static int MipLevels(Texture texture)
    {
        if (!texture.IsMipmapped) return 1;
        uint longest = texture switch
        {
            Texture3D volume => Math.Max(volume.Width, Math.Max(volume.Height, volume.Depth)),
            Texture2DArray array => Math.Max(array.Width, array.Height),
            Cubemap cube => cube.Size,
            _ => 1,
        };
        int levels = 1;
        while (longest > 1)
        {
            longest >>= 1;
            levels++;
        }
        return levels;
    }

    internal static string StorageBytes(Texture texture)
    {
        try
        {
            long bytesPerTexel = Texture.GetBytesPerPixel(texture.ImageFormat);
            long total = texture switch
            {
                Texture3D volume => MippedStorage(volume.Width, volume.Height, volume.Depth, 1, 1,
                    MipLevels(volume), bytesPerTexel),
                Texture2DArray array => MippedStorage(array.Width, array.Height, 1, array.Layers, 1,
                    MipLevels(array), bytesPerTexel),
                Cubemap cube => MippedStorage(cube.Size, cube.Size, 1, 1, 6,
                    MipLevels(cube), bytesPerTexel),
                _ => 0,
            };
            return total == 0 ? "Unknown" : FormatBytes(total);
        }
        catch (OverflowException)
        {
            return "Too large to estimate";
        }
    }

    private static long MippedStorage(uint width, uint height, uint depth, uint layers, int faces,
        int levels, long bytesPerTexel)
    {
        long total = 0;
        for (int level = 0; level < Math.Max(1, levels); level++)
        {
            total = checked(total + (long)width * height * depth * layers * faces * bytesPerTexel);
            width = Math.Max(1u, width >> 1);
            height = Math.Max(1u, height >> 1);
            depth = Math.Max(1u, depth >> 1);
        }
        return total;
    }

    protected static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0.##} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024):0.##} MB",
        _ => $"{bytes / (1024d * 1024 * 1024):0.##} GB",
    };
}

[CustomAssetEditor(typeof(Texture3D))]
internal sealed class Texture3DAssetEditor : TextureDimensionAssetEditor
{
    protected override AssetPreviewKind DimensionPreviewKind => AssetPreviewKind.Texture3D;
    protected override string DimensionName => "Texture 3D";

    protected override void DrawDimensions(Paper paper, string id, EngineObject asset)
    {
        Texture3D volume = (Texture3D)asset;
        InfoRow(paper, $"{id}_size", "Size", $"{volume.Width} × {volume.Height} × {volume.Depth}");
        InfoRow(paper, $"{id}_storage", "Storage", StorageBytes(volume));
    }
}

[CustomAssetEditor(typeof(Cubemap))]
internal sealed class CubemapAssetEditor : TextureDimensionAssetEditor
{
    protected override AssetPreviewKind DimensionPreviewKind => AssetPreviewKind.Cubemap;
    protected override string DimensionName => "Cubemap";

    protected override void DrawDimensions(Paper paper, string id, EngineObject asset)
    {
        Cubemap cubemap = (Cubemap)asset;
        InfoRow(paper, $"{id}_size", "Face Size", $"{cubemap.Size} × {cubemap.Size}");
        InfoRow(paper, $"{id}_faces", "Faces", "6");
        InfoRow(paper, $"{id}_levels", "Mip Levels", cubemap.MipLevels.ToString());
        InfoRow(paper, $"{id}_storage", "Storage", StorageBytes(cubemap));
    }
}

[CustomAssetEditor(typeof(Texture2DArray))]
internal sealed class Texture2DArrayAssetEditor : TextureDimensionAssetEditor
{
    // The shared preview kind currently renders the representative 3D texture surface; the
    // Inspector still keeps the array's layer count and sampler facts distinct in its metadata.
    protected override AssetPreviewKind DimensionPreviewKind => AssetPreviewKind.Texture3D;
    protected override string DimensionName => "Texture 2D Array";

    protected override void DrawDimensions(Paper paper, string id, EngineObject asset)
    {
        Texture2DArray array = (Texture2DArray)asset;
        InfoRow(paper, $"{id}_size", "Size", $"{array.Width} × {array.Height}");
        InfoRow(paper, $"{id}_layers", "Layers", array.Layers.ToString());
        InfoRow(paper, $"{id}_storage", "Storage", $"{array.Width} × {array.Height} × {array.Layers}");
        InfoRow(paper, $"{id}_bytes", "Estimated Bytes", StorageBytes(array));
    }
}

[CustomAssetEditor(typeof(RenderTexture))]
internal sealed class RenderTextureAssetEditor : TextureDimensionAssetEditor
{
    protected override AssetPreviewKind DimensionPreviewKind => AssetPreviewKind.RenderTexture;
    protected override string DimensionName => "Render Texture";

    protected override void DrawDimensions(Paper paper, string id, EngineObject asset)
    {
        RenderTexture target = (RenderTexture)asset;
        InfoRow(paper, $"{id}_size", "Size", $"{target.Width} × {target.Height}");
        InfoRow(paper, $"{id}_attachments", "Color Attachments", (target.InternalTextures?.Length ?? 0).ToString(CultureInfo.InvariantCulture));
        InfoRow(paper, $"{id}_format", "Color Format", target.InternalTextures is { Length: > 0 } ? target.InternalTextures[0].ImageFormat.ToString() : "None");
        InfoRow(paper, $"{id}_samples", "Samples", target.SampleCount.ToString());
        InfoRow(paper, $"{id}_depth", "Depth Attachment", target.HasDepthAttachment ? "Enabled" : "None");
        InfoRow(paper, $"{id}_transient", "Lifetime", target.IsTransient ? "Transient" : "Persistent");
    }
}
