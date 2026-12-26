// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace XEngine.Runtime.Backends.D3D11;

/// <summary>
/// Precompiled SM 5.0 DXBC fullscreen-triangle color blit shader embedded directly in the
/// runtime so <c>BlitFramebuffer</c> works in both Editor and offline-shader-only Players
/// without requiring any runtime shader compiler.
/// </summary>
internal sealed unsafe class D3D11BlitShader : IDisposable
{
    // Compiled with d3dcompiler_47 vs_5_0:
    // struct VSOutput { float4 position : SV_Position; float2 uv : TEXCOORD0; };
    // VSOutput main(uint id : SV_VertexID) {
    //   VSOutput o; float2 uv = float2((id << 1) & 2, id & 2);
    //   o.position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1); o.uv = uv; return o;
    // }
    private static readonly byte[] s_vsDxbc = Convert.FromBase64String(
        "RFhCQ9XhIwNujCNAC18WJukmUBsBAAAA4AIAAAUAAAA0AAAAoAAAANQAAAAsAQAARAIAAFJERUZkAAAAAAAAAAAAAAAAAAAAPAAAAAAF/v8AAQAAPAAAAFJEMTE8AAAAGAAAACAAAAAoAAAAJAAAAAwAAAAAAAAATWljcm9zb2Z0IChSKSBITFNMIFNoYWRlciBDb21waWxlciAxMC4xAElTR04sAAAAAQAAAAgAAAAgAAAAAAAAAAYAAAABAAAAAAAAAAEBAABTVl9WZXJ0ZXhJRABPU0dOUAAAAAIAAAAIAAAAOAAAAAAAAAABAAAAAwAAAAAAAAAPAAAARAAAAAAAAAAAAAAAAwAAAAEAAAADDAAAU1ZfUG9zaXRpb24AVEVYQ09PUkQAq6urU0hFWBABAABQAAEARAAAAGoIAAFgAAAEEhAQAAAAAAAGAAAAZwAABPIgEAAAAAAAAQAAAGUAAAMyIBAAAQAAAGgAAAIBAAAAjAAACxIAEAAAAAAAAUAAAAEAAAABQAAAAQAAAAoQEAAAAAAAAUAAAAAAAAABAAAHQgAQAAAAAAAKEBAAAAAAAAFAAAACAAAAVgAABTIAEAAAAAAAhgAQAAAAAAAyAAAPMiAQAAAAAABGABAAAAAAAAJAAAAAAABAAAAAwAAAAAAAAAAAAkAAAAAAgL8AAIA/AAAAAAAAAAA2AAAFMiAQAAEAAABGABAAAAAAADYAAAjCIBAAAAAAAAJAAAAAAAAAAAAAAAAAAAAAAIA/PgAAAVNUQVSUAAAABwAAAAEAAAAAAAAAAwAAAAEAAAAAAAAAAQAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==");

    // Compiled with d3dcompiler_47 ps_5_0:
    // Texture2D SourceTexture : register(t0); SamplerState SourceSampler : register(s0);
    // cbuffer BlitParams : register(b0) { float4 SourceRect; };
    // float4 main(float4 position : SV_Position, float2 uv : TEXCOORD0) : SV_Target {
    //   return SourceTexture.SampleLevel(SourceSampler, lerp(SourceRect.xy, SourceRect.zw, uv), 0);
    // }
    private static readonly byte[] s_psDxbc = Convert.FromBase64String(
        "RFhCQ2hG6TVhhaVDFqHzRGR/HHMBAAAAsAMAAAUAAAA0AAAAoAEAAPgBAAAsAgAAFAMAAFJERUZkAQAAAQAAAMQAAAADAAAAPAAAAAAF//8AAQAAPAEAAFJEMTE8AAAAGAAAACAAAAAoAAAAJAAAAAwAAAAAAAAAnAAAAAMAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAEAAACqAAAAAgAAAAUAAAAEAAAA/////wAAAAABAAAADQAAALgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAAAABAAAAU291cmNlU2FtcGxlcgBTb3VyY2VUZXh0dXJlAEJsaXRQYXJhbXMAq7gAAAABAAAA3AAAABAAAAAAAAAAAAAAAAQBAAAAAAAAEAAAAAIAAAAYAQAAAAAAAP////8AAAAA/////wAAAABTb3VyY2VSZWN0AGZsb2F0NACrqwEAAwABAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAADwEAAE1pY3Jvc29mdCAoUikgSExTTCBTaGFkZXIgQ29tcGlsZXIgMTAuMQBJU0dOUAAAAAIAAAAIAAAAOAAAAAAAAAABAAAAAwAAAAAAAAAPAAAARAAAAAAAAAAAAAAAAwAAAAEAAAADAwAAU1ZfUG9zaXRpb24AVEVYQ09PUkQAq6urT1NHTiwAAAABAAAACAAAACAAAAAAAAAAAAAAAAMAAAAAAAAADwAAAFNWX1RhcmdldACrq1NIRVjgAAAAUAAAADgAAABqCAABWQAABEaOIAAAAAAAAQAAAFoAAAMAYBAAAAAAAFgYAAQAcBAAAAAAAFVVAABiEAADMhAQAAEAAABlAAAD8iAQAAAAAABoAAACAQAAAAAAAAoyABAAAAAAAEaAIIBBAAAAAAAAAAAAAADmiiAAAAAAAAAAAAAyAAAKMgAQAAAAAABGEBAAAQAAAEYAEAAAAAAARoAgAAAAAAAAAAAASAAAjcIAAIBDVRUA8iAQAAAAAABGABAAAAAAAEZ+EAAAAAAAAGAQAAAAAAABQAAAAAAAAD4AAAFTVEFUlAAAAAQAAAABAAAAAAAAAAIAAAACAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");

    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11Buffer _paramsBuffer;
    private readonly ID3D11SamplerState _pointSampler;
    private readonly ID3D11SamplerState _linearSampler;
    private readonly ID3D11RasterizerState _rasterizerState;
    private readonly ID3D11DepthStencilState _depthStencilState;
    private readonly ID3D11BlendState _blendState;

    public D3D11BlitShader(ID3D11Device device)
    {
        _vertexShader = device.CreateVertexShader(s_vsDxbc);
        _pixelShader = device.CreatePixelShader(s_psDxbc);
        _paramsBuffer = device.CreateBuffer(new BufferDescription
        {
            ByteWidth = 16,
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ConstantBuffer,
            CPUAccessFlags = CpuAccessFlags.Write,
        });
        _pointSampler = device.CreateSamplerState(SamplerDescription.PointClamp);
        _linearSampler = device.CreateSamplerState(SamplerDescription.LinearClamp);
        _rasterizerState = device.CreateRasterizerState(new RasterizerDescription
        {
            CullMode = CullMode.None,
            FillMode = FillMode.Solid,
            FrontCounterClockwise = false,
            DepthClipEnable = true,
            ScissorEnable = true,
        });
        _depthStencilState = device.CreateDepthStencilState(DepthStencilDescription.None);
        _blendState = device.CreateBlendState(BlendDescription.Opaque);
    }

    public void Execute(
        ID3D11DeviceContext context,
        ID3D11ShaderResourceView sourceSrv,
        ID3D11RenderTargetView destinationRtv,
        int dstX,
        int dstY,
        int dstRight,
        int dstBottom,
        float u0,
        float v0,
        float u1,
        float v1,
        bool linear)
    {
        MappedSubresource mapped = context.Map(_paramsBuffer, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            float* ptr = (float*)mapped.DataPointer;
            ptr[0] = u0;
            ptr[1] = v0;
            ptr[2] = u1;
            ptr[3] = v1;
        }
        finally
        {
            context.Unmap(_paramsBuffer, 0);
        }

        context.OMSetRenderTargets(destinationRtv, null);
        context.OMSetDepthStencilState(_depthStencilState, 0);
        context.OMSetBlendState(_blendState, default(Color4), uint.MaxValue);
        context.RSSetState(_rasterizerState);
        context.RSSetViewport(dstX, dstY, dstRight - dstX, dstBottom - dstY, 0f, 1f);
        context.RSSetScissorRect(new Vortice.RawRect(dstX, dstY, dstRight, dstBottom));
        context.IASetInputLayout(null);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(_vertexShader);
        context.PSSetShader(_pixelShader);
        context.PSSetConstantBuffer(0, _paramsBuffer);
        context.PSSetShaderResource(0, sourceSrv);
        context.PSSetSampler(0, linear ? _linearSampler : _pointSampler);
        context.Draw(3, 0);
        context.PSSetShaderResource(0, null);
    }

    public void Dispose()
    {
        _blendState.Dispose();
        _depthStencilState.Dispose();
        _rasterizerState.Dispose();
        _linearSampler.Dispose();
        _pointSampler.Dispose();
        _paramsBuffer.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
    }
}
