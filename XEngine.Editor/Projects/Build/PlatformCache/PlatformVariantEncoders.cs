// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.AssetBundles.PlatformVariants;
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build.PlatformCache;

/// <summary>
/// Derives platform-specific texture payloads (Android ASTC/ETC2 when encoders are available,
/// plus BuildProfile max-size downgrades) from the base <c>Library/cache/{guid}.asset</c>.
/// </summary>
public sealed class TextureVariantEncoder : IPlatformArtifactEncoder
{
    private readonly Lazy<AndroidTextureEncoderDescriptor?> _astcEncoder =
        new(static () => AndroidTexturePayloadEncoder.DiscoverEncoder());
    private readonly Lazy<AndroidTextureEncoderDescriptor?> _etc2Encoder =
        new(static () => AndroidTexturePayloadEncoder.DiscoverEtc2Encoder());

    public PlatformAssetKind AssetKind => PlatformAssetKind.Texture;

    public bool CanHandle(AssetEntry entry)
    {
        if (entry == null) return false;
        return string.Equals(entry.MainAssetTypeName, "Texture2D", StringComparison.Ordinal)
            || string.Equals(entry.MainAssetTypeName, "XEngine.Runtime.Resources.Texture2D", StringComparison.Ordinal)
            || string.Equals(entry.ImporterType, "TextureImporter", StringComparison.Ordinal);
    }

    public string GetEncoderIdentity(PlatformCacheTargetSpec target)
    {
        if (target.TargetPlatform is BuildTarget.Android or BuildTarget.Web)
        {
            TextureVariantFormat fmt = target.TextureSettings.Format;
            if (fmt is TextureVariantFormat.ASTC or TextureVariantFormat.ASTC_Mobile)
            {
                AndroidTextureEncoderDescriptor? enc = _astcEncoder.Value;
                if (enc != null)
                    return $"{enc.Id}:{enc.Version}:{enc.Sha256}";
                return "astcenc:missing|" + BuildTexturePayloadDowngrader.EncoderIdentity;
            }
            if (fmt is TextureVariantFormat.ETC2_RGB or TextureVariantFormat.ETC2_RGBA)
            {
                AndroidTextureEncoderDescriptor? enc = _etc2Encoder.Value;
                if (enc != null)
                    return $"{enc.Id}:{enc.Version}:{enc.Sha256}";
                return "etc2comp:missing|" + BuildTexturePayloadDowngrader.EncoderIdentity;
            }
        }

        return BuildTexturePayloadDowngrader.EncoderIdentity;
    }

    public PlatformEncodeResult Encode(in PlatformEncodeContext context)
    {
        TexturePlatformSettings settings = context.Target.TextureSettings;

        if (context.Target.TargetPlatform is BuildTarget.Android or BuildTarget.Web
            && settings.Format is TextureVariantFormat.ASTC
                or TextureVariantFormat.ASTC_Mobile
                or TextureVariantFormat.ETC2_RGB
                or TextureVariantFormat.ETC2_RGBA)
        {
            AndroidTextureEncoderDescriptor? astc = _astcEncoder.Value;
            AndroidTextureEncoderDescriptor? etc2 = _etc2Encoder.Value;
            bool needAstc = settings.Format is TextureVariantFormat.ASTC or TextureVariantFormat.ASTC_Mobile;
            if (needAstc && astc == null || !needAstc && etc2 == null)
            {
                // Still apply max-size downgrade if requested, and surface MissingTool diagnostic.
                if (settings.MaxTextureSize > 0
                    && BuildTexturePayloadDowngrader.TryRewrite(context.SourcePayload, settings, out byte[] resized))
                {
                    return new PlatformEncodeResult(
                        PlatformEncodeOutcome.EncodedBlob,
                        resized,
                        needAstc ? "astcenc unavailable; cached resized RGBA32." : "etc2comp unavailable; cached resized RGBA32.");
                }
                return new PlatformEncodeResult(
                    PlatformEncodeOutcome.MissingTool,
                    Diagnostic: needAstc ? "Android ASTC encoder (astcenc) not found." : "Android ETC2 encoder (EtcTool) not found.");
            }

            if (AndroidTexturePayloadEncoder.TryEncodeSingleForCache(
                    context.Project,
                    context.Entry,
                    context.SourcePayload,
                    settings,
                    astc,
                    etc2,
                    out byte[] encodedPayload,
                    out string? error))
            {
                return new PlatformEncodeResult(PlatformEncodeOutcome.EncodedBlob, encodedPayload);
            }

            if (!string.IsNullOrEmpty(error))
                return new PlatformEncodeResult(PlatformEncodeOutcome.Failed, Diagnostic: error);
        }

        if (settings.MaxTextureSize <= 0)
            return new PlatformEncodeResult(PlatformEncodeOutcome.PassThroughBase);

        if (BuildTexturePayloadDowngrader.TryRewrite(context.SourcePayload, settings, out byte[] rewritten))
            return new PlatformEncodeResult(PlatformEncodeOutcome.EncodedBlob, rewritten);

        return new PlatformEncodeResult(PlatformEncodeOutcome.PassThroughBase);
    }
}

/// <summary>
/// Derives compact-upload mesh payloads when <see cref="PlatformCacheTargetSpec.CompressMeshVertexData"/>
/// is enabled. When disabled, records <see cref="PlatformEncodeOutcome.PassThroughBase"/>.
/// </summary>
public sealed class MeshVariantEncoder : IPlatformArtifactEncoder
{
    public const string EncoderIdentity = "mesh-vertex-compress:v1";

    public PlatformAssetKind AssetKind => PlatformAssetKind.Mesh;

    public bool CanHandle(AssetEntry entry)
    {
        if (entry == null) return false;
        return string.Equals(entry.MainAssetTypeName, "Mesh", StringComparison.Ordinal)
            || string.Equals(entry.MainAssetTypeName, "XEngine.Runtime.Resources.Mesh", StringComparison.Ordinal);
    }

    public string GetEncoderIdentity(PlatformCacheTargetSpec target)
        => target.CompressMeshVertexData ? EncoderIdentity : "mesh-passthrough:v1";

    public PlatformEncodeResult Encode(in PlatformEncodeContext context)
    {
        if (!context.Target.CompressMeshVertexData)
            return new PlatformEncodeResult(PlatformEncodeOutcome.PassThroughBase);

        try
        {
            byte[] transformed = BuildMeshVertexCompression.Transform(context.SourcePayload);
            if (ReferenceEquals(transformed, context.SourcePayload))
                return new PlatformEncodeResult(PlatformEncodeOutcome.PassThroughBase);
            return new PlatformEncodeResult(PlatformEncodeOutcome.EncodedBlob, transformed);
        }
        catch (Exception ex)
        {
            return new PlatformEncodeResult(PlatformEncodeOutcome.Failed, Diagnostic: ex.Message);
        }
    }
}
