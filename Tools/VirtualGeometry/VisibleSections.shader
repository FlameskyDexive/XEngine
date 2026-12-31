Shader "Validation/Visible Sections"

Variants
{
}

Pass "Standard"
{
    Tags { "RenderOrder" = "Opaque" }
    Cull None
    ZTest Lequal
    ZWrite On
    SLANGPROGRAM
    Vertex
    {
        StructuredBuffer<uint4> _VgSections : register(t1);
        struct Output
        {
            float4 position : SV_Position;
            nointerpolation uint2 label : TEXCOORD0;
        };
        Output main(uint vertex : SV_VertexID)
        {
            uint id = vertex >> 16;
            uint kind = _VgSections[id].y;
            uint i = vertex & 65535u;
            Output o;
            o.position = float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, kind == 1 ? .75 : .25, 1);
            o.label = uint2(kind, id);
            return o;
        }
    }
    Fragment
    {
        struct Input
        {
            float4 position : SV_Position;
            nointerpolation uint2 label : TEXCOORD0;
        };
        float4 main(Input i) : SV_Target
        {
            if (i.label.x == 3 && i.position.x < 48) discard;
            return i.label.x == 1 ? float4(1,0,0,1) : float4(0,1,0,1);
        }
    }
    ENDSLANG
}
Pass "Prepass"
{
    Tags { "LightMode" = "Prepass" }
    Cull None
    ZTest Lequal
    ZWrite On
    SLANGPROGRAM
    Vertex
    {
        StructuredBuffer<uint4> _VgSections : register(t1);
        struct Output
        {
            float4 position : SV_Position;
            nointerpolation uint2 label : TEXCOORD0;
        };
        Output main(uint vertex : SV_VertexID)
        {
            uint id = vertex >> 16;
            uint kind = _VgSections[id].y;
            uint i = vertex & 65535u;
            Output o;
            o.position = float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, kind == 1 ? .75 : .25, 1);
            o.label = uint2(kind, id);
            return o;
        }
    }
    Fragment
    {
        struct Input
        {
            float4 position : SV_Position;
            nointerpolation uint2 label : TEXCOORD0;
        };
        struct Output
        {
            float4 normal : SV_Target0;
            float4 motion : SV_Target1;
        };
        Output main(Input i)
        {
            if (i.label.x == 3 && i.position.x < 48) discard;
            Output o;
            o.normal = float4(.5,.5,1,1);
            o.motion = 0;
            return o;
        }
    }
    ENDSLANG
}
Pass "VisibleSections"
{
    Tags { "LightMode" = "VisibleSections" }
    Cull None
    ZTest Lequal
    ZWrite On
    SLANGPROGRAM
    Vertex
    {
        StructuredBuffer<uint4> _VgSections : register(t1);
        StructuredBuffer<uint4> _VgPageHeader : register(t14);
        struct Output
        {
            float4 position : SV_Position;
            nointerpolation uint2 label : TEXCOORD0;
        };
        Output main(uint vertex : SV_VertexID)
        {
            uint id = vertex >> 16;
            uint kind = _VgSections[id].y;
            uint i = vertex & 65535u;
            Output o;
            o.position = float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, kind == 1 ? .75 : .25, 1);
            o.label = uint2(kind, id | (_VgPageHeader[0].w & 0xffff0000u));
            return o;
        }
    }
    Fragment
    {
        struct Input
        {
            float4 position : SV_Position;
            nointerpolation uint2 label : TEXCOORD0;
        };
        struct Output
        {
            float4 normal : SV_Target0;
            float4 motion : SV_Target1;
            float4 coverage : SV_Target2;
        };
        Output main(Input i)
        {
            if (i.label.x == 3 && i.position.x < 48) discard;
            Output o;
            o.normal = float4(.5,.5,1,1);
            o.motion = 0;
            uint id = i.label.y;
            o.coverage = float4(float3(id & 255u, (id >> 8) & 255u, (id >> 16) & 255u)/255.,1);
            return o;
        }
    }
    ENDSLANG
}
