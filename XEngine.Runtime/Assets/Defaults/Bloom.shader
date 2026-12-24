Shader "Default/Bloom"

Properties
{
    [HideInInspector] _Threshold ("Threshold", Float) = 0.6
    [HideInInspector] _SoftKnee ("Soft Knee", Float) = 0.0
    [HideInInspector] _BloomClamp ("Clamp", Float) = 0.0
    [HideInInspector] _Intensity ("Intensity", Float) = 1.0
    [HideInInspector] _BloomTint ("Tint (rgb) + Composite Power (a)", Vector4) = (1.0, 1.0, 1.0, 1.0)
    [HideInInspector] _FlipY ("Flip Y", Float) = 0.0
}

Variants
{
}

Pass "Threshold"
{
    Tags { "RenderOrder" = "Opaque" }

    Blend Off
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM

    Vertex
    {
        layout (location = 0) in vec3 vertexPosition;
        layout (location = 1) in vec2 vertexTexCoord;

        out vec2 TexCoords;

        void main()
        {
            TexCoords = vertexTexCoord;
            gl_Position = vec4(vertexPosition, 1.0);
        }
    }

    Fragment
    {
        #include "XEngineCG"

        uniform sampler2D _MainTex;
        uniform float _Threshold;
        uniform float _SoftKnee;
        uniform float _BloomClamp;
        uniform float _FlipY;

        layout(location = 0) out vec4 FragColor;

        in vec2 TexCoords;

        void main()
        {
            vec2 uv = vec2(TexCoords.x, mix(TexCoords.y, 1.0 - TexCoords.y, _FlipY));
            vec4 base = texture(_MainTex, uv);
            vec3 color = base.rgb;
            if (_BloomClamp > 0.0)
                color = min(color, vec3(_BloomClamp));

            if (_SoftKnee > 0.0)
            {
                // Kino Bloom quadratic threshold on the max channel.
                float knee = max(_Threshold * _SoftKnee, 1e-5);
                float br = max(color.r, max(color.g, color.b));
                float rq = clamp(br - (_Threshold - knee), 0.0, 2.0 * knee);
                rq = (0.25 / knee) * rq * rq;
                FragColor = vec4(max(color * (max(rq, br - _Threshold) / max(br, 1e-5)), vec3(0.0)), base.a);
                return;
            }

            float luminance = dot(color, vec3(0.2126, 0.7152, 0.0722));
            float contribution = max(0.0, luminance - _Threshold);
            contribution /= max(luminance, 0.00001);

            FragColor = vec4(color * contribution, base.a);
        }
    }

    ENDGLSL

    SLANGPROGRAM

    Vertex
    {
        struct VSInput
        {
            float3 vertexPosition : POSITION;
            float2 vertexTexCoord : TEXCOORD0;
        };

        struct VSOutput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        VSOutput main(VSInput input)
        {
            VSOutput output;
            output.TexCoords = input.vertexTexCoord;
            output.position = float4(input.vertexPosition, 1.0);
            return output;
        }
    }

    Fragment
    {
        struct PSInput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        cbuffer BloomThresholdPS : register(b0)
        {
            float _Threshold;
            float _SoftKnee;
            float _BloomClamp;
            float _FlipY;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);

        float4 main(PSInput input) : SV_Target
        {
            float2 uv = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _FlipY));
            float4 baseColor = _MainTex.Sample(_MainTexSampler, uv);
            float3 color = baseColor.rgb;
            if (_BloomClamp > 0.0)
                color = min(color, _BloomClamp.xxx);
            if (_SoftKnee > 0.0)
            {
                float knee = max(_Threshold * _SoftKnee, 1e-5);
                float br = max(color.r, max(color.g, color.b));
                float rq = clamp(br - (_Threshold - knee), 0.0, 2.0 * knee);
                rq = (0.25 / knee) * rq * rq;
                return float4(max(color * (max(rq, br - _Threshold) / max(br, 1e-5)), 0.0.xxx), baseColor.a);
            }
            float luminance = dot(color, float3(0.2126, 0.7152, 0.0722));
            float contribution = max(0.0, luminance - _Threshold);
            contribution /= max(luminance, 0.00001);
            return float4(color * contribution, baseColor.a);
        }
    }

    ENDSLANG
}

Pass "Downsample"
{
    Blend Off
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM

    Vertex
    {
        layout (location = 0) in vec3 vertexPosition;
        layout (location = 1) in vec2 vertexTexCoord;

        out vec2 TexCoords;

        void main()
        {
            TexCoords = vertexTexCoord;
            gl_Position = vec4(vertexPosition, 1.0);
        }
    }

    Fragment
    {
        #include "XEngineCG"

        uniform sampler2D _MainTex;
        uniform float _FlipY;

        layout(location = 0) out vec4 FragColor;

        in vec2 TexCoords;

        void main()
        {
            vec2 uv = vec2(TexCoords.x, mix(TexCoords.y, 1.0 - TexCoords.y, _FlipY));
            vec2 halfpixel = 0.5 / vec2(textureSize(_MainTex, 0));

            vec4 sum = texture(_MainTex, uv) * 4.0;
            sum += texture(_MainTex, uv - halfpixel);
            sum += texture(_MainTex, uv + halfpixel);
            sum += texture(_MainTex, uv + vec2(halfpixel.x, -halfpixel.y));
            sum += texture(_MainTex, uv - vec2(halfpixel.x, -halfpixel.y));

            FragColor = sum / 8.0;
        }
    }

    ENDGLSL

    SLANGPROGRAM

    Vertex
    {
        struct VSInput
        {
            float3 vertexPosition : POSITION;
            float2 vertexTexCoord : TEXCOORD0;
        };

        struct VSOutput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        VSOutput main(VSInput input)
        {
            VSOutput output;
            output.TexCoords = input.vertexTexCoord;
            output.position = float4(input.vertexPosition, 1.0);
            return output;
        }
    }

    Fragment
    {
        struct PSInput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        cbuffer BloomThresholdPS : register(b0)
        {
            float _Threshold;
            float _SoftKnee;
            float _BloomClamp;
            float _FlipY;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);

        float4 main(PSInput input) : SV_Target
        {
            uint width;
            uint height;
            _MainTex.GetDimensions(width, height);
            float2 halfpixel = 0.5 / float2(width, height);
            float2 uv = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _FlipY));

            float4 sum = _MainTex.Sample(_MainTexSampler, uv) * 4.0;
            sum += _MainTex.Sample(_MainTexSampler, uv - halfpixel);
            sum += _MainTex.Sample(_MainTexSampler, uv + halfpixel);
            sum += _MainTex.Sample(_MainTexSampler, uv + float2(halfpixel.x, -halfpixel.y));
            sum += _MainTex.Sample(_MainTexSampler, uv - float2(halfpixel.x, -halfpixel.y));
            return sum / 8.0;
        }
    }

    ENDSLANG
}

Pass "Upsample"
{
    Blend Additive
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM

    Vertex
    {
        layout (location = 0) in vec3 vertexPosition;
        layout (location = 1) in vec2 vertexTexCoord;

        out vec2 TexCoords;

        void main()
        {
            TexCoords = vertexTexCoord;
            gl_Position = vec4(vertexPosition, 1.0);
        }
    }

    Fragment
    {
        #include "XEngineCG"

        uniform sampler2D _MainTex;
        uniform float _FlipY;

        layout(location = 0) out vec4 FragColor;

        in vec2 TexCoords;

        void main()
        {
            vec2 uv = vec2(TexCoords.x, mix(TexCoords.y, 1.0 - TexCoords.y, _FlipY));
            vec2 halfpixel = 0.5 / vec2(textureSize(_MainTex, 0));

            vec4 sum = texture(_MainTex, uv + vec2(-halfpixel.x * 2.0, 0.0));
            sum += texture(_MainTex, uv + vec2(-halfpixel.x, halfpixel.y)) * 2.0;
            sum += texture(_MainTex, uv + vec2(0.0, halfpixel.y * 2.0));
            sum += texture(_MainTex, uv + vec2(halfpixel.x, halfpixel.y)) * 2.0;
            sum += texture(_MainTex, uv + vec2(halfpixel.x * 2.0, 0.0));
            sum += texture(_MainTex, uv + vec2(halfpixel.x, -halfpixel.y)) * 2.0;
            sum += texture(_MainTex, uv + vec2(0.0, -halfpixel.y * 2.0));
            sum += texture(_MainTex, uv + vec2(-halfpixel.x, -halfpixel.y)) * 2.0;

            FragColor = sum / 12.0;
        }
    }

    ENDGLSL

    SLANGPROGRAM

    Vertex
    {
        struct VSInput
        {
            float3 vertexPosition : POSITION;
            float2 vertexTexCoord : TEXCOORD0;
        };

        struct VSOutput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        VSOutput main(VSInput input)
        {
            VSOutput output;
            output.TexCoords = input.vertexTexCoord;
            output.position = float4(input.vertexPosition, 1.0);
            return output;
        }
    }

    Fragment
    {
        struct PSInput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        cbuffer BloomThresholdPS : register(b0)
        {
            float _Threshold;
            float _SoftKnee;
            float _BloomClamp;
            float _FlipY;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);

        float4 main(PSInput input) : SV_Target
        {
            uint width;
            uint height;
            _MainTex.GetDimensions(width, height);
            float2 halfpixel = 0.5 / float2(width, height);
            float2 uv = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _FlipY));

            float4 sum = _MainTex.Sample(_MainTexSampler, uv + float2(-halfpixel.x * 2.0, 0.0));
            sum += _MainTex.Sample(_MainTexSampler, uv + float2(-halfpixel.x, halfpixel.y)) * 2.0;
            sum += _MainTex.Sample(_MainTexSampler, uv + float2(0.0, halfpixel.y * 2.0));
            sum += _MainTex.Sample(_MainTexSampler, uv + float2(halfpixel.x, halfpixel.y)) * 2.0;
            sum += _MainTex.Sample(_MainTexSampler, uv + float2(halfpixel.x * 2.0, 0.0));
            sum += _MainTex.Sample(_MainTexSampler, uv + float2(halfpixel.x, -halfpixel.y)) * 2.0;
            sum += _MainTex.Sample(_MainTexSampler, uv + float2(0.0, -halfpixel.y * 2.0));
            sum += _MainTex.Sample(_MainTexSampler, uv + float2(-halfpixel.x, -halfpixel.y)) * 2.0;
            return sum / 12.0;
        }
    }

    ENDSLANG
}

Pass "Composite"
{
    Blend Off
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM

    Vertex
    {
        layout (location = 0) in vec3 vertexPosition;
        layout (location = 1) in vec2 vertexTexCoord;

        out vec2 TexCoords;

        void main()
        {
            TexCoords = vertexTexCoord;
            gl_Position = vec4(vertexPosition, 1.0);
        }
    }

    Fragment
    {
        #include "XEngineCG"

        uniform sampler2D _MainTex;
        uniform sampler2D _BloomTex;
        uniform float _Intensity;
        uniform vec4 _BloomTint;
        uniform float _FlipY;

        layout(location = 0) out vec4 FragColor;

        in vec2 TexCoords;

        void main()
        {
            vec2 uv = vec2(TexCoords.x, mix(TexCoords.y, 1.0 - TexCoords.y, _FlipY));
            vec4 originalColor = texture(_MainTex, uv);
            vec3 bloomColor = texture(_BloomTex, uv).rgb * _Intensity;
            if (abs(_BloomTint.a - 1.0) > 1e-4)
                bloomColor = pow(max(bloomColor, vec3(0.0)), vec3(_BloomTint.a));

            vec3 finalColor = originalColor.rgb + bloomColor * _BloomTint.rgb;

            FragColor = vec4(finalColor, originalColor.a);
        }
    }

    ENDGLSL

    SLANGPROGRAM

    Vertex
    {
        struct VSInput
        {
            float3 vertexPosition : POSITION;
            float2 vertexTexCoord : TEXCOORD0;
        };

        struct VSOutput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        VSOutput main(VSInput input)
        {
            VSOutput output;
            output.TexCoords = input.vertexTexCoord;
            output.position = float4(input.vertexPosition, 1.0);
            return output;
        }
    }

    Fragment
    {
        struct PSInput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        cbuffer BloomCompositePS : register(b0)
        {
            float _Intensity;
            float _FlipY;
            float _BloomCompositePad1;
            float _BloomCompositePad2;
            float4 _BloomTint;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);
        Texture2D _BloomTex : register(t1);
        SamplerState _BloomTexSampler : register(s1);

        float4 main(PSInput input) : SV_Target
        {
            float2 uv = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _FlipY));
            float4 originalColor = _MainTex.Sample(_MainTexSampler, uv);
            float3 bloomColor = _BloomTex.Sample(_BloomTexSampler, uv).rgb * _Intensity;
            if (abs(_BloomTint.a - 1.0) > 1e-4)
                bloomColor = pow(max(bloomColor, 0.0.xxx), _BloomTint.aaa);
            return float4(originalColor.rgb + bloomColor * _BloomTint.rgb, originalColor.a);
        }
    }

    ENDSLANG
}

Pass "Downsample13"
{
    Blend Off
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM

    Vertex
    {
        layout (location = 0) in vec3 vertexPosition;
        layout (location = 1) in vec2 vertexTexCoord;

        out vec2 TexCoords;

        void main()
        {
            TexCoords = vertexTexCoord;
            gl_Position = vec4(vertexPosition, 1.0);
        }
    }

    Fragment
    {
        #include "XEngineCG"

        uniform sampler2D _MainTex;
        uniform float _FlipY;

        layout(location = 0) out vec4 FragColor;

        in vec2 TexCoords;

        void main()
        {
            // Jimenez 2014 13-tap box (Kino DownsampleBox13Tap).
            vec2 uv = vec2(TexCoords.x, mix(TexCoords.y, 1.0 - TexCoords.y, _FlipY));
            vec2 t = 1.0 / vec2(textureSize(_MainTex, 0));
            vec4 A = texture(_MainTex, uv + t * vec2(-1.0, -1.0));
            vec4 B = texture(_MainTex, uv + t * vec2( 0.0, -1.0));
            vec4 C = texture(_MainTex, uv + t * vec2( 1.0, -1.0));
            vec4 D = texture(_MainTex, uv + t * vec2(-0.5, -0.5));
            vec4 E = texture(_MainTex, uv + t * vec2( 0.5, -0.5));
            vec4 F = texture(_MainTex, uv + t * vec2(-1.0,  0.0));
            vec4 G = texture(_MainTex, uv);
            vec4 H = texture(_MainTex, uv + t * vec2( 1.0,  0.0));
            vec4 I = texture(_MainTex, uv + t * vec2(-0.5,  0.5));
            vec4 J = texture(_MainTex, uv + t * vec2( 0.5,  0.5));
            vec4 K = texture(_MainTex, uv + t * vec2(-1.0,  1.0));
            vec4 L = texture(_MainTex, uv + t * vec2( 0.0,  1.0));
            vec4 M = texture(_MainTex, uv + t * vec2( 1.0,  1.0));
            vec4 o = (D + E + I + J) * 0.125;
            o += (A + B + G + F) * 0.03125;
            o += (B + C + H + G) * 0.03125;
            o += (F + G + L + K) * 0.03125;
            o += (G + H + M + L) * 0.03125;
            FragColor = o;
        }
    }

    ENDGLSL

    SLANGPROGRAM

    Vertex
    {
        struct VSInput
        {
            float3 vertexPosition : POSITION;
            float2 vertexTexCoord : TEXCOORD0;
        };

        struct VSOutput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        VSOutput main(VSInput input)
        {
            VSOutput output;
            output.TexCoords = input.vertexTexCoord;
            output.position = float4(input.vertexPosition, 1.0);
            return output;
        }
    }

    Fragment
    {
        struct PSInput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        cbuffer BloomThresholdPS : register(b0)
        {
            float _Threshold;
            float _SoftKnee;
            float _BloomClamp;
            float _FlipY;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);

        float4 Tap(float2 uv) { return _MainTex.Sample(_MainTexSampler, uv); }

        float4 main(PSInput input) : SV_Target
        {
            uint width;
            uint height;
            _MainTex.GetDimensions(width, height);
            float2 t = 1.0 / float2(width, height);
            float2 uv = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _FlipY));
            float4 A = Tap(uv + t * float2(-1.0, -1.0));
            float4 B = Tap(uv + t * float2( 0.0, -1.0));
            float4 C = Tap(uv + t * float2( 1.0, -1.0));
            float4 D = Tap(uv + t * float2(-0.5, -0.5));
            float4 E = Tap(uv + t * float2( 0.5, -0.5));
            float4 F = Tap(uv + t * float2(-1.0,  0.0));
            float4 G = Tap(uv);
            float4 H = Tap(uv + t * float2( 1.0,  0.0));
            float4 I = Tap(uv + t * float2(-0.5,  0.5));
            float4 J = Tap(uv + t * float2( 0.5,  0.5));
            float4 K = Tap(uv + t * float2(-1.0,  1.0));
            float4 L = Tap(uv + t * float2( 0.0,  1.0));
            float4 M = Tap(uv + t * float2( 1.0,  1.0));
            float4 o = (D + E + I + J) * 0.125;
            o += (A + B + G + F) * 0.03125;
            o += (B + C + H + G) * 0.03125;
            o += (F + G + L + K) * 0.03125;
            o += (G + H + M + L) * 0.03125;
            return o;
        }
    }

    ENDSLANG
}
