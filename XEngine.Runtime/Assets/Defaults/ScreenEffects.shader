Shader "Default/ScreenEffects"

Properties
{
    [HideInInspector] _GlitchMask ("Glitch Mask", Texture2D) = "white"
    [HideInInspector] _RadialBlurParams ("Center (xy), Sample Distance (z), Strength (w)", Vector4) = (0.5, 0.5, 1.0, 0.0)
    [HideInInspector] _ScreenFlashColor ("Flash Color (rgb), Amount (a)", Vector4) = (1.0, 1.0, 1.0, 0.0)
    [HideInInspector] _ScreenFadeParams ("Darkness (x), Grayscale (y), Letterbox (z)", Vector4) = (0.0, 0.0, 0.0, 0.0)
    [HideInInspector] _BcgParams ("Brightness (x), Contrast (y), Gamma (z), WrapGamma (w)", Vector4) = (1.0, 1.0, 1.0, 0.0)
    [HideInInspector] _BcgCoeffs ("Contrast Coeffs (rgb), Enabled (w)", Vector4) = (0.5, 0.5, 0.5, 0.0)
    [HideInInspector] _PhotoFilterParams ("Filter Color (rgb), Density (a)", Vector4) = (1.0, 1.0, 1.0, 0.0)
    [HideInInspector] _GlitchParams ("Intensity (x), Time (y), Scanlines (z), UseMask (w)", Vector4) = (0.0, 0.0, 24.0, 0.0)
    [HideInInspector] _GlitchDisplace ("RGB Horizontal Displace (xyz)", Vector4) = (0.02, -0.02, 0.01, 0.0)
    [HideInInspector] _TwirlParams ("Center (xy), AngleRad (z), Enabled (w)", Vector4) = (0.5, 0.5, 0.0, 0.0)
    [HideInInspector] _TwirlRadius ("Radius (xy)", Vector4) = (0.35, 0.35, 0.0, 0.0)
}

Variants
{
}

// Single-pass combat & 2D camera screen filters: Twirl distortion, RGB Glitch (mask or scanlines),
// RadialBlur (10 taps along the center ray), Brightness/Contrast/Gamma & PhotoFilter (Colorful FX
// formulas with Gamma/Linear color-space handling), hit flash, dark screen, grayscale and letterbox.
// Every effect is an exact no-op at its neutral default value.
Pass "ScreenEffects"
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
        uniform sampler2D _MainTex;
        uniform sampler2D _GlitchMask;
        uniform vec4 _RadialBlurParams;
        uniform vec4 _ScreenFlashColor;
        uniform vec4 _ScreenFadeParams;
        uniform vec4 _BcgParams;
        uniform vec4 _BcgCoeffs;
        uniform vec4 _PhotoFilterParams;
        uniform vec4 _GlitchParams;
        uniform vec4 _GlitchDisplace;
        uniform vec4 _TwirlParams;
        uniform vec4 _TwirlRadius;

        layout(location = 0) out vec4 FragColor;

        in vec2 TexCoords;

        void main()
        {
            vec2 uv = vec2(TexCoords.x, mix(TexCoords.y, 1.0 - TexCoords.y, _ScreenFadeParams.w));

            if (_TwirlParams.w > 0.5)
            {
                vec2 offset = uv - _TwirlParams.xy;
                vec2 radius = max(_TwirlRadius.xy, vec2(1e-4));
                vec2 scaled = offset / radius;
                float lenSq = dot(scaled, scaled);
                if (lenSq < 1.0)
                {
                    float percent = 1.0 - sqrt(lenSq);
                    float theta = percent * percent * _TwirlParams.z;
                    float s = sin(theta);
                    float c = cos(theta);
                    uv = _TwirlParams.xy + vec2(offset.x * c - offset.y * s, offset.x * s + offset.y * c);
                }
            }

            vec4 source = texture(_MainTex, uv);
            vec3 color = source.rgb;

            if (_GlitchParams.x > 0.0)
            {
                float maskVal;
                if (_GlitchParams.w > 0.5)
                {
                    maskVal = texture(_GlitchMask, uv).r;
                }
                else
                {
                    float band = floor(uv.y * max(_GlitchParams.z, 1.0) + _GlitchParams.y * 7.0);
                    float h = fract(sin(band * 127.1 + _GlitchParams.y * 311.7) * 43758.5453);
                    maskVal = h * 2.0 - 1.0;
                }
                float strength = maskVal * _GlitchParams.x;
                vec2 uvR = clamp(uv + vec2(_GlitchDisplace.x * strength, 0.0), vec2(0.0), vec2(1.0));
                vec2 uvG = clamp(uv + vec2(_GlitchDisplace.y * strength, 0.0), vec2(0.0), vec2(1.0));
                vec2 uvB = clamp(uv + vec2(_GlitchDisplace.z * strength, 0.0), vec2(0.0), vec2(1.0));
                color = vec3(
                    texture(_MainTex, uvR).r,
                    texture(_MainTex, uvG).g,
                    texture(_MainTex, uvB).b);
            }

            if (_RadialBlurParams.w > 0.0)
            {
                vec2 center = vec2(_RadialBlurParams.x, mix(_RadialBlurParams.y, 1.0 - _RadialBlurParams.y, _ScreenFadeParams.w));
                vec2 dir = center - uv;
                float dist = length(dir);
                dir = dir / max(dist, 1e-4) * _RadialBlurParams.z;
                vec3 sum = texture(_MainTex, clamp(uv - dir * 0.01, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv - dir * 0.02, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv - dir * 0.03, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv - dir * 0.05, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv - dir * 0.08, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv + dir * 0.01, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv + dir * 0.02, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv + dir * 0.03, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv + dir * 0.05, vec2(0.0), vec2(1.0))).rgb;
                sum += texture(_MainTex, clamp(uv + dir * 0.08, vec2(0.0), vec2(1.0))).rgb;
                color = mix(color, sum * 0.1, clamp(_RadialBlurParams.w * (dist - 0.05), 0.0, 1.0));
            }

            bool doBcg = _BcgCoeffs.w > 0.5;
            bool doPhoto = _PhotoFilterParams.a > 0.0;
            if (doBcg || doPhoto)
            {
                bool wrapGamma = _BcgParams.w > 0.5;
                if (wrapGamma)
                    color = pow(max(color, vec3(0.0)), vec3(1.0 / 2.2));

                if (doBcg)
                {
                    color *= _BcgParams.x;
                    color = (color - _BcgCoeffs.rgb) * _BcgParams.y + _BcgCoeffs.rgb;
                    color = pow(clamp(color, vec3(0.0), vec3(1.0)), vec3(max(_BcgParams.z, 1e-4)));
                }

                if (doPhoto)
                {
                    float pfLum = dot(color, vec3(0.299, 0.587, 0.114));
                    vec3 pfColor = mix(vec3(0.0), _PhotoFilterParams.rgb, clamp(pfLum * 2.0, 0.0, 1.0));
                    pfColor = mix(pfColor, vec3(1.0), clamp((pfLum - 0.5) * 2.0, 0.0, 1.0));
                    color = mix(color, pfColor, clamp(pfLum * _PhotoFilterParams.a, 0.0, 1.0));
                }

                if (wrapGamma)
                    color = pow(max(color, vec3(0.0)), vec3(2.2));
            }

            color = mix(color, _ScreenFlashColor.rgb, clamp(_ScreenFlashColor.a, 0.0, 1.0));
            color *= clamp(1.0 - _ScreenFadeParams.x, 0.0, 1.0);
            float luma = dot(color, vec3(0.3, 0.59, 0.11));
            color = mix(color, vec3(luma), clamp(_ScreenFadeParams.y, 0.0, 1.0));
            if (_ScreenFadeParams.z > 0.0)
                color *= step(abs(0.5 - TexCoords.y), 0.5 - _ScreenFadeParams.z);

            FragColor = vec4(color, source.a);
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

        cbuffer ScreenEffectsPS : register(b0)
        {
            float4 _RadialBlurParams;
            float4 _ScreenFlashColor;
            float4 _ScreenFadeParams;
            float4 _BcgParams;
            float4 _BcgCoeffs;
            float4 _PhotoFilterParams;
            float4 _GlitchParams;
            float4 _GlitchDisplace;
            float4 _TwirlParams;
            float4 _TwirlRadius;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);
        Texture2D _GlitchMask : register(t1);
        SamplerState _GlitchMaskSampler : register(s1);

        float3 Tap(float2 uv) { return _MainTex.Sample(_MainTexSampler, saturate(uv)).rgb; }

        float4 main(PSInput input) : SV_Target
        {
            float2 uv = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _ScreenFadeParams.w));

            if (_TwirlParams.w > 0.5)
            {
                float2 offset = uv - _TwirlParams.xy;
                float2 radius = max(_TwirlRadius.xy, float2(1e-4, 1e-4));
                float2 scaled = offset / radius;
                float lenSq = dot(scaled, scaled);
                if (lenSq < 1.0)
                {
                    float percent = 1.0 - sqrt(lenSq);
                    float theta = percent * percent * _TwirlParams.z;
                    float s = sin(theta);
                    float c = cos(theta);
                    uv = _TwirlParams.xy + float2(offset.x * c - offset.y * s, offset.x * s + offset.y * c);
                }
            }

            float4 source = _MainTex.Sample(_MainTexSampler, uv);
            float3 color = source.rgb;

            if (_GlitchParams.x > 0.0)
            {
                float maskVal;
                if (_GlitchParams.w > 0.5)
                {
                    maskVal = _GlitchMask.Sample(_GlitchMaskSampler, uv).r;
                }
                else
                {
                    float band = floor(uv.y * max(_GlitchParams.z, 1.0) + _GlitchParams.y * 7.0);
                    float h = frac(sin(band * 127.1 + _GlitchParams.y * 311.7) * 43758.5453);
                    maskVal = h * 2.0 - 1.0;
                }
                float strength = maskVal * _GlitchParams.x;
                float2 uvR = saturate(uv + float2(_GlitchDisplace.x * strength, 0.0));
                float2 uvG = saturate(uv + float2(_GlitchDisplace.y * strength, 0.0));
                float2 uvB = saturate(uv + float2(_GlitchDisplace.z * strength, 0.0));
                color = float3(
                    _MainTex.Sample(_MainTexSampler, uvR).r,
                    _MainTex.Sample(_MainTexSampler, uvG).g,
                    _MainTex.Sample(_MainTexSampler, uvB).b);
            }

            if (_RadialBlurParams.w > 0.0)
            {
                float2 center = float2(_RadialBlurParams.x, lerp(_RadialBlurParams.y, 1.0 - _RadialBlurParams.y, _ScreenFadeParams.w));
                float2 dir = center - uv;
                float dist = length(dir);
                dir = dir / max(dist, 1e-4) * _RadialBlurParams.z;
                float3 sum = Tap(uv - dir * 0.01) + Tap(uv - dir * 0.02) + Tap(uv - dir * 0.03)
                    + Tap(uv - dir * 0.05) + Tap(uv - dir * 0.08)
                    + Tap(uv + dir * 0.01) + Tap(uv + dir * 0.02) + Tap(uv + dir * 0.03)
                    + Tap(uv + dir * 0.05) + Tap(uv + dir * 0.08);
                color = lerp(color, sum * 0.1, saturate(_RadialBlurParams.w * (dist - 0.05)));
            }

            bool doBcg = _BcgCoeffs.w > 0.5;
            bool doPhoto = _PhotoFilterParams.a > 0.0;
            if (doBcg || doPhoto)
            {
                bool wrapGamma = _BcgParams.w > 0.5;
                if (wrapGamma)
                    color = pow(max(color, float3(0.0, 0.0, 0.0)), float3(1.0 / 2.2, 1.0 / 2.2, 1.0 / 2.2));

                if (doBcg)
                {
                    color *= _BcgParams.x;
                    color = (color - _BcgCoeffs.rgb) * _BcgParams.y + _BcgCoeffs.rgb;
                    float g = max(_BcgParams.z, 1e-4);
                    color = pow(clamp(color, float3(0.0, 0.0, 0.0), float3(1.0, 1.0, 1.0)), float3(g, g, g));
                }

                if (doPhoto)
                {
                    float pfLum = dot(color, float3(0.299, 0.587, 0.114));
                    float3 pfColor = lerp(float3(0.0, 0.0, 0.0), _PhotoFilterParams.rgb, saturate(pfLum * 2.0));
                    pfColor = lerp(pfColor, float3(1.0, 1.0, 1.0), saturate((pfLum - 0.5) * 2.0));
                    color = lerp(color, pfColor, saturate(pfLum * _PhotoFilterParams.a));
                }

                if (wrapGamma)
                    color = pow(max(color, float3(0.0, 0.0, 0.0)), float3(2.2, 2.2, 2.2));
            }

            color = lerp(color, _ScreenFlashColor.rgb, saturate(_ScreenFlashColor.a));
            color *= saturate(1.0 - _ScreenFadeParams.x);
            float luma = dot(color, float3(0.3, 0.59, 0.11));
            color = lerp(color, luma.xxx, saturate(_ScreenFadeParams.y));
            if (_ScreenFadeParams.z > 0.0)
                color *= step(abs(0.5 - input.TexCoords.y), 0.5 - _ScreenFadeParams.z);

            return float4(color, source.a);
        }
    }

    ENDSLANG
}
