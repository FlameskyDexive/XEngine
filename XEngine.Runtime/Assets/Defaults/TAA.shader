Shader "Default/TAA"

Variants
{
}

Properties
{
}

Pass "Resolve"
{
    Tags { "RenderOrder" = "Opaque" }

    Blend Off
    Cull None
    ZTest Off
    ZWrite Off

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

        layout(location = 0) out vec4 OutputColor;

        in vec2 TexCoords;

        uniform sampler2D _MainTex;          // Current frame (jittered)
        uniform sampler2D _HistoryTex;       // Previous frame (resolved)
        uniform sampler2D _MotionVectorsTex; // Screen-space motion vectors
        uniform sampler2D _CameraDepthTexture;

        uniform vec2 _Resolution;
        uniform vec2 _Jitter;               // Current frame jitter in pixels
        uniform float _HistoryValid;        // 0 or 1
        uniform float _BlendFactor;         // Feedback weight (0.9-0.97 typical)
        uniform float _MotionScale;         // Scale for motion-based rejection
        uniform float _Sharpness;           // Sharpening amount (0-1)

        // Catmull-Rom bicubic sampling for history (reduces blurriness)
        vec4 SampleHistoryCatmullRom(sampler2D tex, vec2 uv, vec2 texelSize)
        {
            vec2 position = uv * _Resolution;
            vec2 center = floor(position - 0.5) + 0.5;
            vec2 f = position - center;
            vec2 f2 = f * f;
            vec2 f3 = f2 * f;

            // Catmull-Rom weights
            vec2 w0 = f2 - 0.5 * (f3 + f);
            vec2 w1 = 1.5 * f3 - 2.5 * f2 + 1.0;
            vec2 w2 = -1.5 * f3 + 2.0 * f2 + 0.5 * f;
            vec2 w3 = 0.5 * (f3 - f2);

            // Optimized to 4 bilinear taps by grouping pairs
            vec2 w12 = w1 + w2;
            vec2 tc12 = (center + w2 / w12) * texelSize;
            vec2 tc0 = (center - 1.0) * texelSize;
            vec2 tc3 = (center + 2.0) * texelSize;

            vec4 result =
                (texture(tex, vec2(tc12.x, tc0.y))  * w12.x +
                 texture(tex, vec2(tc0.x,  tc0.y))  * w0.x  +
                 texture(tex, vec2(tc3.x,  tc0.y))  * w3.x) * w0.y  +
                (texture(tex, vec2(tc12.x, tc12.y)) * w12.x +
                 texture(tex, vec2(tc0.x,  tc12.y)) * w0.x  +
                 texture(tex, vec2(tc3.x,  tc12.y)) * w3.x) * w12.y +
                (texture(tex, vec2(tc12.x, tc3.y))  * w12.x +
                 texture(tex, vec2(tc0.x,  tc3.y))  * w0.x  +
                 texture(tex, vec2(tc3.x,  tc3.y))  * w3.x) * w3.y;

            return max(result, vec4(0.0));
        }

        // YCoCg color space for better neighborhood clamping
        vec3 RGBToYCoCg(vec3 rgb)
        {
            return vec3(
                 0.25 * rgb.r + 0.5 * rgb.g + 0.25 * rgb.b,
                 0.5  * rgb.r                - 0.5  * rgb.b,
                -0.25 * rgb.r + 0.5 * rgb.g - 0.25 * rgb.b
            );
        }

        vec3 YCoCgToRGB(vec3 ycocg)
        {
            return vec3(
                ycocg.x + ycocg.y - ycocg.z,
                ycocg.x            + ycocg.z,
                ycocg.x - ycocg.y - ycocg.z
            );
        }

        // Tonemap/inverse for stable blending in HDR
        vec3 Tonemap(vec3 c)
        {
            return c / (1.0 + luminance(c));
        }

        vec3 InverseTonemap(vec3 c)
        {
            return c / max(1.0 - luminance(c), 1e-6);
        }

        // Find closest depth in 3x3 neighborhood for motion vector sampling
        vec2 GetClosestMotionVector(vec2 uv, vec2 texelSize)
        {
            float closestDepth = 1.0;
            vec2 closestUV = uv;

            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    vec2 sampleUV = uv + vec2(float(x), float(y)) * texelSize;
                    float depth = texture(_CameraDepthTexture, sampleUV).r;
                    if (depth < closestDepth)
                    {
                        closestDepth = depth;
                        closestUV = sampleUV;
                    }
                }
            }

            return texture(_MotionVectorsTex, closestUV).rg;
        }

        void main()
        {
            vec2 texelSize = 1.0 / _Resolution;

            // Unjitter the current sample position
            vec2 unjitteredUV = TexCoords;

            // Sample current color (from jittered render)
            vec3 currentColor = texture(_MainTex, TexCoords).rgb;

            // If no valid history, just output current frame
            if (_HistoryValid < 0.5)
            {
                OutputColor = vec4(currentColor, 1.0);
                return;
            }

            // Get motion vector from closest depth neighbor (reduces edge artifacts)
            vec2 motionVector = GetClosestMotionVector(TexCoords, texelSize);

            // Reproject to find history UV
            vec2 historyUV = TexCoords - motionVector;

            // Check if reprojection is within screen bounds
            bool validReproject = historyUV.x >= 0.0 && historyUV.x <= 1.0 &&
                                  historyUV.y >= 0.0 && historyUV.y <= 1.0;

            if (!validReproject)
            {
                OutputColor = vec4(currentColor, 1.0);
                return;
            }

            // Sample history with Catmull-Rom for sharpness
            vec3 historyColor = SampleHistoryCatmullRom(_HistoryTex, historyUV, texelSize).rgb;

            // Neighborhood clamping in YCoCg space (variance clip)
            // Sample 3x3 neighborhood of current frame
            vec3 m1 = vec3(0.0);
            vec3 m2 = vec3(0.0);

            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    vec3 s = RGBToYCoCg(Tonemap(texture(_MainTex, TexCoords + vec2(float(x), float(y)) * texelSize).rgb));
                    m1 += s;
                    m2 += s * s;
                }
            }

            // Variance-based AABB clip
            m1 /= 9.0;
            m2 /= 9.0;
            vec3 sigma = sqrt(max(m2 - m1 * m1, vec3(0.0)));

            // Tighter clamping when motion is detected
            float motionLength = length(motionVector * _Resolution);
            float gammaScale = mix(1.0, 0.5, saturate(motionLength * _MotionScale));

            vec3 aabbMin = m1 - gammaScale * sigma;
            vec3 aabbMax = m1 + gammaScale * sigma;

            // Clip history to AABB
            vec3 historyYCoCg = RGBToYCoCg(Tonemap(historyColor));
            vec3 clippedHistory = clamp(historyYCoCg, aabbMin, aabbMax);
            historyColor = InverseTonemap(YCoCgToRGB(clippedHistory));

            // Adaptive blend factor: reduce history weight with fast motion
            float blendFactor = _BlendFactor;
            blendFactor = mix(blendFactor, 0.0, saturate(motionLength * 0.1));

            // Blend in tonemapped space for HDR stability
            vec3 currentTM = Tonemap(currentColor);
            vec3 historyTM = Tonemap(historyColor);
            vec3 result = InverseTonemap(mix(currentTM, historyTM, blendFactor));

            // Optional sharpening (negative lobe)
            if (_Sharpness > 0.0)
            {
                vec3 blur = vec3(0.0);
                blur += texture(_MainTex, TexCoords + vec2(-texelSize.x, 0.0)).rgb;
                blur += texture(_MainTex, TexCoords + vec2( texelSize.x, 0.0)).rgb;
                blur += texture(_MainTex, TexCoords + vec2(0.0, -texelSize.y)).rgb;
                blur += texture(_MainTex, TexCoords + vec2(0.0,  texelSize.y)).rgb;
                blur *= 0.25;

                result += (result - blur) * _Sharpness;
                result = max(result, vec3(0.0));
            }

            OutputColor = vec4(result, 1.0);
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
        #include "XEngineCG"

        struct PSInput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        cbuffer TAAResolvePS : register(b2)
        {
            float2 _Resolution;
            float2 _Jitter;
            float _HistoryValid;
            float _BlendFactor;
            float _MotionScale;
            float _Sharpness;
            float _FastResolve;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);
        Texture2D _HistoryTex : register(t1);
        SamplerState _HistoryTexSampler : register(s1);
        Texture2D _MotionVectorsTex : register(t2);
        SamplerState _MotionVectorsSampler : register(s2);
        Texture2D _CameraDepthTexture : register(t3);
        SamplerState _CameraDepthSampler : register(s3);

        float Luminance(float3 color)
        {
            return dot(color, float3(0.2126, 0.7152, 0.0722));
        }

        float3 RGBToYCoCg(float3 rgb)
        {
            return float3(0.25 * rgb.r + 0.5 * rgb.g + 0.25 * rgb.b,
                0.5 * rgb.r - 0.5 * rgb.b,
                -0.25 * rgb.r + 0.5 * rgb.g - 0.25 * rgb.b);
        }

        float3 YCoCgToRGB(float3 ycocg)
        {
            return float3(ycocg.x + ycocg.y - ycocg.z,
                ycocg.x + ycocg.z,
                ycocg.x - ycocg.y - ycocg.z);
        }

        float3 Tonemap(float3 color)
        {
            return color / (1.0 + Luminance(color));
        }

        float3 InverseTonemap(float3 color)
        {
            return color / max(1.0 - Luminance(color), 0.000001);
        }

        // Reprojection can discard entire lanes. History is a single-mip render target,
        // so use explicit LOD throughout (implicit derivatives are invalid here in WGSL).
        float4 SampleHistoryCatmullRom(float2 uv, float2 texelSize)
        {
            float2 position = uv * _Resolution;
            float2 center = floor(position - 0.5) + 0.5;
            float2 f = position - center;
            float2 f2 = f * f;
            float2 f3 = f2 * f;
            float2 w0 = f2 - 0.5 * (f3 + f);
            float2 w1 = 1.5 * f3 - 2.5 * f2 + 1.0;
            float2 w2 = -1.5 * f3 + 2.0 * f2 + 0.5 * f;
            float2 w3 = 0.5 * (f3 - f2);
            float2 w12 = w1 + w2;
            float2 tc12 = (center + w2 / w12) * texelSize;
            float2 tc0 = (center - 1.0) * texelSize;
            float2 tc3 = (center + 2.0) * texelSize;
            if (_FastResolve > 0.5)
            {
                // The four corner lobes have very small weights. Renormalize the
                // cross so that a constant field remains constant on every subpixel.
                float k = w12.x * w12.y;
                float4 sum = _HistoryTex.SampleLevel(_HistoryTexSampler, tc12, 0) * k;
                sum += (_HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc0.x, tc12.y), 0) * w0.x +
                        _HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc3.x, tc12.y), 0) * w3.x) * w12.y;
                sum += (_HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc12.x, tc0.y), 0) * w0.y +
                        _HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc12.x, tc3.y), 0) * w3.y) * w12.x;
                return max(sum / (w12.x + w12.y - k), 0.0);
            }
            float4 result =
                (_HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc12.x, tc0.y), 0) * w12.x +
                 _HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc0.x, tc0.y), 0) * w0.x +
                 _HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc3.x, tc0.y), 0) * w3.x) * w0.y +
                (_HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc12.x, tc12.y), 0) * w12.x +
                 _HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc0.x, tc12.y), 0) * w0.x +
                 _HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc3.x, tc12.y), 0) * w3.x) * w12.y +
                (_HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc12.x, tc3.y), 0) * w12.x +
                 _HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc0.x, tc3.y), 0) * w0.x +
                 _HistoryTex.SampleLevel(_HistoryTexSampler, float2(tc3.x, tc3.y), 0) * w3.x) * w3.y;
            return max(result, 0.0);
        }

        float2 GetClosestMotionVector(float2 uv, float2 texelSize)
        {
            float closestDepth = _CameraDepthTexture.SampleLevel(_CameraDepthSampler, uv, 0).r;
            float2 centerMotion = _MotionVectorsTex.SampleLevel(_MotionVectorsSampler, uv, 0).rg;
            if (closestDepth < 0.999999)
                return centerMotion;
            float2 closestUV = uv;
            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    float2 sampleUV = uv + float2(x, y) * texelSize;
                    float depth = _CameraDepthTexture.SampleLevel(_CameraDepthSampler, sampleUV, 0).r;
                    if (depth < closestDepth)
                    {
                        closestDepth = depth;
                        closestUV = sampleUV;
                    }
                }
            }
            return _MotionVectorsTex.SampleLevel(_MotionVectorsSampler, closestUV, 0).rg;
        }

        float4 main(PSInput input) : SV_Target
        {
            float2 texelSize = 1.0 / _Resolution;
            // Offscreen targets are indexed from the raster origin. The fullscreen
            // quad's UV origin changes with the API's viewport orientation.
            float2 uv = input.position.xy * texelSize;
            float ySign = sign(ddy(input.TexCoords.y));
            float3 currentColor = _MainTex.SampleLevel(_MainTexSampler, uv, 0).rgb;
            if (_HistoryValid < 0.5)
                return float4(currentColor, 1.0);

            float2 motionVector = GetClosestMotionVector(uv, texelSize);
            // Motion is the difference of two non-jittered clip positions.
            motionVector.y *= ySign;
            float2 historyUV = uv - motionVector;
            bool validReproject = historyUV.x >= 0.0 && historyUV.x <= 1.0 && historyUV.y >= 0.0 && historyUV.y <= 1.0;
            if (!validReproject)
                return float4(currentColor, 1.0);

            float3 historyColor = SampleHistoryCatmullRom(historyUV, texelSize).rgb;
            // Reconstruct the current pixel at the unjittered sample point. Use
            // the same nine taps for the variance bounds and the reconstruction.
            float2 subpixel = _Jitter * float2(1.0, ySign);
            float3 filtered = 0.0;
            float filterWeight = 0.0;
            float3 firstMoment = 0.0;
            float3 secondMoment = 0.0;
            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    if (_FastResolve > 0.5 && x != 0 && y != 0) continue;
                    float2 delta = float2(x, y) - subpixel;
                    float radius2 = dot(delta, delta);
                    float window = saturate(1.0 - 0.42 * radius2);
                    float w = (1.0 - radius2) * window * window;
                    w = max(w, 0.0) + 0.20 * min(w, 0.0);
                    float3 s = Tonemap(_MainTex.SampleLevel(_MainTexSampler, uv + float2(x, y) * texelSize, 0).rgb);
                    filtered += s * w;
                    filterWeight += w;
                    float3 yc = RGBToYCoCg(s);
                    firstMoment += yc;
                    secondMoment += yc * yc;
                }
            }
            float taps = _FastResolve > 0.5 ? 5.0 : 9.0;
            firstMoment /= taps;
            secondMoment /= taps;
            float3 sigma = sqrt(max(secondMoment - firstMoment * firstMoment, 0.0));
            float motionLength = length(motionVector * _Resolution);
            // Catmull-Rom has negative lobes next to a very bright HDR sample.
            // A negative luminance close to -1 would invert the tonemap.
            float3 old = RGBToYCoCg(Tonemap(max(0.0, historyColor)));
            float velocity = saturate(motionLength * _MotionScale);
            float response = sqrt(velocity);
            float gammaScale = lerp(3.15, 1.14, response);
            float3 extent = gammaScale * sigma + lerp(0.010, 0.00035, velocity);
            float3 lo = firstMoment - extent;
            float3 hi = firstMoment + extent;
            // A subpixel line can disappear from the whole 3x3 footprint for
            // one jitter phase. Only grow the rejection bounds when a nearby
            // sample supports the missing contrast. Never blur the output or
            // carry that extra support into disocclusions during fast motion.
            [branch]
            if (_FastResolve < 0.5 && motionLength < 2.0 &&
                (old.x < lo.x || old.x > hi.x))
            {
                float3 lower = firstMoment;
                float3 upper = firstMoment;
                float2 edge = texelSize * 0.5;
                [unroll]
                for (int i = 0; i < 4; ++i)
                {
                    float2 offset = float2((i & 1) == 0 ? -1.5 : 1.5,
                                           (i & 2) == 0 ? -1.5 : 1.5);
                    float2 sampleUV = clamp(uv + offset * texelSize, edge, 1.0 - edge);
                    float3 tap = _MainTex.SampleLevel(_MainTexSampler, sampleUV, 0).rgb;
                    float3 yc = RGBToYCoCg(Tonemap(tap));
                    lower = min(lower, yc);
                    upper = max(upper, yc);
                }
                float confidence = 0.88 * (1.0 - smoothstep(0.06, 2.0, motionLength));
                lo = min(lo, lerp(firstMoment, lower, confidence));
                hi = max(hi, lerp(firstMoment, upper, confidence));
            }
            float3 clipped = clamp(old, lo, hi);
            // A moving silhouette can disagree with the reprojected surface.
            // Keep valid fast-moving detail and reject inconsistent history.
            float rejection = saturate(abs(old.x - clipped.x) / (0.021 + sigma.x));
            float blendFactor = _BlendFactor * (1.0 - 0.44 * response) * (1.0 - 0.84 * rejection);
            float3 current = filtered / max(1e-4, filterWeight);
            current += (current - YCoCgToRGB(firstMoment)) * _Sharpness * (0.72 + 0.16 * response);
            float3 result = lerp(current, max(YCoCgToRGB(clipped), 0.0), blendFactor);
            return float4(InverseTonemap(max(result, 0.0)), 1.0);
        }
    }

    ENDSLANG
}
