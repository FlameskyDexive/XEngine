// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.Backends.D3D12;

// Device-only passes have no material or scene dependency. Keep the exact HLSL and
// lookup identities shared between the desktop packager and unconfigured editor.
internal static class D3D12InternalShaders
{
    internal static ShaderCompileRequest CubemapMip() => new()
    {
        TargetBackend = GraphicsBackend.Direct3D12,
        Language = ShaderLanguage.Hlsl,
        VertexSource = "struct VSOutput { float4 position : SV_Position; }; VSOutput main(uint id : SV_VertexID) { VSOutput o; float2 uv = float2((id << 1) & 2, id & 2); o.position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1); return o; }",
        FragmentSource = "Texture2DArray SourceTexture : register(t0); cbuffer MipParams : register(b0) { uint Face; uint SourceWidth; uint SourceHeight; }; float4 main(float4 position : SV_Position) : SV_Target { uint2 p = uint2(position.xy) * 2; uint2 m = uint2(SourceWidth - 1, SourceHeight - 1); return 0.25 * (SourceTexture.Load(int4(min(p, m), Face, 0)) + SourceTexture.Load(int4(min(p + uint2(1, 0), m), Face, 0)) + SourceTexture.Load(int4(min(p + uint2(0, 1), m), Face, 0)) + SourceTexture.Load(int4(min(p + uint2(1, 1), m), Face, 0))); }",
        ShaderName = "Internal/D3D12CubemapMip",
        PassName = "Downsample",
    };

    internal static ShaderCompileRequest FramebufferBlit() => new()
    {
        TargetBackend = GraphicsBackend.Direct3D12,
        Language = ShaderLanguage.Hlsl,
        VertexSource = "struct VSOutput { float4 position : SV_Position; float2 uv : TEXCOORD0; }; VSOutput main(uint id : SV_VertexID) { VSOutput o; float2 uv = float2((id << 1) & 2, id & 2); o.position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1); o.uv = uv; return o; }",
        FragmentSource = "Texture2D SourceTexture : register(t0); SamplerState SourceSampler : register(s0); cbuffer BlitParams : register(b0) { float4 SourceRect; }; float4 main(float4 position : SV_Position, float2 uv : TEXCOORD0) : SV_Target { return SourceTexture.Sample(SourceSampler, lerp(SourceRect.xy, SourceRect.zw, uv)); }",
        ShaderName = "Internal/D3D12FramebufferBlit",
        PassName = "Blit",
    };

    internal static CompiledShaderBytecode Load(ShaderCompileRequest request)
    {
        if (ShaderArtifactRuntimeLibrary.IsConfigured)
        {
            return ShaderArtifactRuntimeLibrary.GetRequiredArtifact(
                request.ShaderName!, request.PassName!, request.TargetBackend, string.Empty).Bytecode;
        }

        IShaderCompiler compiler = ShaderCompilerFactory.GetCompiler(request.TargetBackend, request.ShaderName);
        ShaderCompileResult compiled = compiler.Compile(request);
        if (!compiled.Success)
            throw new InvalidOperationException($"Failed to compile {request.ShaderName}: {compiled.ErrorMessage}");

        return new CompiledShaderBytecode(
            ShaderLanguage.Hlsl,
            ShaderBytecodeFormat.Dxil,
            compiled.VertexBytecode!,
            compiled.FragmentBytecode!,
            compiled.BindingLayout);
    }
}
