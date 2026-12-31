#ifndef XENGINE_VIRTUAL_GEOMETRY_INSTANCE_HLSL
#define XENGINE_VIRTUAL_GEOMETRY_INSTANCE_HLSL

// Four float4 instance vectors packed by VirtualGeometryInstance.Pack.
// unitPosition is a decoded [0,1] position. The local normal is independent
// of the position quantization, including when a box has a zero extent.
void XEngineTransformVirtualGeometry(float4 center, float4 axisX, float4 axisY, float4 axisZ,
    float3 unitPosition, float3 normal, out float3 world, out float3 worldNormal)
{
    float3 scaled = (unitPosition - .5) * float3(axisX.w, axisY.w, axisZ.w);
    world = center.xyz + (axisX.xyz * scaled.x + axisY.xyz * scaled.y + axisZ.xyz * scaled.z);
    worldNormal = normalize(axisX.xyz * normal.x + axisY.xyz * normal.y + axisZ.xyz * normal.z);
}

// A layer pulls a coplanar decal towards the camera on a less-equal
// depth buffer. Express the offset in 24-bit depth units so that all
// passes preserve ordering at every zoom. Apply before rasterization.
float4 XEngineOffsetClipDepth(float4 clip, float units)
{
    clip.z -= units * (1.0 / 16777216.0) * clip.w;
    return clip;
}

#endif
