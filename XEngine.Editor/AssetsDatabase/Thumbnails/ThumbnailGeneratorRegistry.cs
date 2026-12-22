using System;

using XEngine.Editor.GUI;
using XEngine.Runtime.Rendering;
using XEngine.Animation;
using XEngine.Animation.Humanoid;
using XEngine.Runtime.Audio;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Video;

namespace XEngine.Editor.Thumbnails;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class CustomThumbnailGeneratorAttribute : Attribute
{
    public Type TargetType { get; }
    public CustomThumbnailGeneratorAttribute(Type targetType) => TargetType = targetType;
}

public interface IThumbnailGenerator
{
    /// <summary>True for linear-light RGB pixels. Existing image/custom generators return display RGB.</summary>
    bool PixelsAreLinearRgb => false;
    byte[]? Generate(EngineObject asset, string? sourceFilePath);
}

// ================================================================
//  Built-in thumbnail generators
// ================================================================

[CustomThumbnailGenerator(typeof(Texture2D))]
internal class Texture2DThumbnailGenerator : IThumbnailGenerator
{
    public byte[]? Generate(EngineObject asset, string? sourceFilePath)
        => ThumbnailGenerator.GenerateForTextureFile(sourceFilePath);
}

[CustomThumbnailGenerator(typeof(Sprite))]
internal class SpriteThumbnailGenerator : IThumbnailGenerator
{
    public byte[]? Generate(EngineObject asset, string? sourceFilePath)
        => ThumbnailGenerator.GenerateForSprite((Sprite)asset);
}

/// <summary>Use the shared type icon at the requested UI scale. No per-asset pixels,
/// dependency loads or disk cache are needed for metadata-only assets.</summary>
internal abstract class TypeIconThumbnailGenerator : IThumbnailGenerator
{
    public byte[]? Generate(EngineObject asset, string? sourceFilePath) => null;
}

[CustomThumbnailGenerator(typeof(Texture3D))]
internal sealed class Texture3DThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(Texture2DArray))]
internal sealed class Texture2DArrayThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(Cubemap))]
internal sealed class CubemapThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(RenderTexture))]
internal sealed class RenderTextureThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(Material))]
internal class MaterialThumbnailGenerator : IThumbnailGenerator
{
    public bool PixelsAreLinearRgb => true;
    public byte[]? Generate(EngineObject asset, string? sourceFilePath)
        // Unity's RenderStaticPreview always draws the sphere, whatever shape the Inspector shows.
        => ThumbnailGenerator.GenerateFor3D(p => p.SetupForMaterial((Material)asset, MaterialPreviewShape.Sphere));
}

[CustomThumbnailGenerator(typeof(Mesh))]
internal class MeshThumbnailGenerator : IThumbnailGenerator
{
    public bool PixelsAreLinearRgb => true;
    public byte[]? Generate(EngineObject asset, string? sourceFilePath)
        => ThumbnailGenerator.GenerateFor3D(p => p.SetupForMesh((Mesh)asset));
}

[CustomThumbnailGenerator(typeof(PrefabAsset))]
internal class PrefabAssetThumbnailGenerator : IThumbnailGenerator
{
    public bool PixelsAreLinearRgb => true;
    public byte[]? Generate(EngineObject asset, string? sourceFilePath)
        => ThumbnailGenerator.GenerateFor3D(p => p.SetupForPrefab((PrefabAsset)asset));
}

[CustomThumbnailGenerator(typeof(Shader))]
internal sealed class ShaderThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(ShaderGraphAsset))]
internal sealed class ShaderGraphThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(AudioClip))]
internal sealed class AudioClipThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(FontAsset))]
internal sealed class FontAssetThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(AnimationClip))]
internal sealed class AnimationClipThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(AnimatorController))]
internal sealed class AnimatorControllerThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(Scene))]
internal sealed class SceneThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(SpriteAtlas))]
internal sealed class SpriteAtlasThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(AudioMixer))]
internal sealed class AudioMixerThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(VideoClip))]
internal sealed class VideoClipThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(PhysicsMaterial))]
internal sealed class PhysicsMaterialThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(PhysicsMaterial2D))]
internal sealed class PhysicsMaterial2DThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(Avatar))]
internal sealed class AvatarThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(AvatarMask))]
internal sealed class AvatarMaskThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(BlendTree))]
internal sealed class BlendTreeThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(AnimatorOverrideController))]
internal sealed class AnimatorOverrideControllerThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(TransitionAsset))]
internal sealed class TransitionAssetThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(TransitionLibraryAsset))]
internal sealed class TransitionLibraryThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(Preset))]
internal sealed class PresetThumbnailGenerator : TypeIconThumbnailGenerator { }

[CustomThumbnailGenerator(typeof(InputActionMap))]
internal sealed class InputActionMapThumbnailGenerator : TypeIconThumbnailGenerator { }
