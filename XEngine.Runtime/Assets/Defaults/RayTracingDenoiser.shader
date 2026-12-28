Shader "XEngine/Ray Tracing Denoiser"

Variants
{
}

// FXC cannot unroll the nested filter kernels with per-sample early exits.
// Use loops on D3D11 and preserve unrolling on the other backends.

// Pass 0: Motion-compensated Temporal Reprojection + Variance Clamping + Disocclusion Rejection + Moments
Pass "TemporalAccumulate"
{
    SLANGPROGRAM
    Compute
    {
        struct DenoiserParams
        {
            float4 texSizeInvSize;   // xy = width, height; zw = 1/width, 1/height
            float4 temporalParams;   // x = minAlpha, y = maxHistory, z = depthThreshold, w = normalThreshold
            float4 filterParams;     // x = stepSize, y = phiColor, z = phiNormal, w = phiDepth
            float4 extraParams;      // x = clampSigma, y = resetHistory (1=reset), z = penumbraScale, w = 0
        };

        Texture2D<float4> _CurrentInput    : register(t0);
        Texture2D<float4> _HistoryInput    : register(t1);
        Texture2D<float4> _HistoryMoments  : register(t2);
        Texture2D<float4> _MotionDepth     : register(t3); // rg = motion UV delta, b = curr linear depth, a = hitDistance
        Texture2D<float4> _NormalRoughness : register(t4); // xyz = world normal, w = roughness
        Texture2D<float4> _PrevNormalDepth : register(t5); // xyz = prev world normal, w = prev linear depth
        StructuredBuffer<DenoiserParams> _Params : register(t6);

        RWTexture2D<float4> _OutAccum      : register(u0);
        RWTexture2D<float4> _OutMoments    : register(u1);

        float Luma(float3 c)
        {
            return dot(c, float3(0.2126, 0.7152, 0.0722));
        }

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            DenoiserParams p = _Params[0];
            uint w = (uint)p.texSizeInvSize.x;
            uint h = (uint)p.texSizeInvSize.y;
            if (tid.x >= w || tid.y >= h)
                return;

            int2 ip = int2(tid.xy);
            float4 curr = _CurrentInput.Load(int3(ip, 0));
            float4 md = _MotionDepth.Load(int3(ip, 0));
            float4 nr = _NormalRoughness.Load(int3(ip, 0));

            float currDepth = md.z;
            float3 currN = nr.xyz;
            float currNLen = length(currN);
            currN = currNLen > 1e-4 ? currN / currNLen : float3(0.0, 1.0, 0.0);

            // 3x3 neighborhood moments for variance clamping & low-history SVGF spatial variance fallback.
            float3 m1 = float3(0.0, 0.0, 0.0);
            float3 m2 = float3(0.0, 0.0, 0.0);
            float lumSum = 0.0;
            float lumSqSum = 0.0;
            float neighborCount = 0.0;

            #if defined(XENGINE_D3D11)
            [loop]
            #else
            [unroll]
            #endif
            for (int dy = -1; dy <= 1; dy++)
            {
                #if defined(XENGINE_D3D11)
                [loop]
                #else
                [unroll]
                #endif
                for (int dx = -1; dx <= 1; dx++)
                {
                    int2 sp = clamp(ip + int2(dx, dy), int2(0, 0), int2((int)w - 1, (int)h - 1));
                    float4 sMd = _MotionDepth.Load(int3(sp, 0));
                    float4 sNr = _NormalRoughness.Load(int3(sp, 0));
                    float3 sN = sNr.xyz;
                    float sNLen = length(sN);
                    sN = sNLen > 1e-4 ? sN / sNLen : currN;

                    float depthRel = abs(sMd.z - currDepth) / max(currDepth, 1e-3);
                    if (depthRel > p.temporalParams.z * 2.0 || dot(sN, currN) < p.temporalParams.w)
                        continue;

                    float3 sCol = _CurrentInput.Load(int3(sp, 0)).rgb;
                    float sLum = Luma(sCol);
                    m1 += sCol;
                    m2 += sCol * sCol;
                    lumSum += sLum;
                    lumSqSum += sLum * sLum;
                    neighborCount += 1.0;
                }
            }

            float invCount = 1.0 / max(neighborCount, 1.0);
            float3 mean3x3 = m1 * invCount;
            float3 std3x3 = sqrt(max(m2 * invCount - mean3x3 * mean3x3, float3(0.0, 0.0, 0.0)));
            float spatialVar = max(0.0, lumSqSum * invCount - (lumSum * invCount) * (lumSum * invCount));

            float2 currUv = (float2(tid.xy) + 0.5) * p.texSizeInvSize.zw;
            float2 prevUv = currUv - md.xy;
            bool validHistory = p.extraParams.y < 0.5
                && prevUv.x >= 0.0 && prevUv.x <= 1.0
                && prevUv.y >= 0.0 && prevUv.y <= 1.0
                && currDepth > 0.0;

            float3 accumRgb = curr.rgb;
            float accumA = curr.a;
            float currLum = Luma(curr.rgb);
            float outM1 = currLum;
            float outM2 = currLum * currLum;
            float outHistLen = 1.0;
            float outVar = spatialVar;

            if (validHistory)
            {
                int2 prevIp = clamp(int2(prevUv * p.texSizeInvSize.xy), int2(0, 0), int2((int)w - 1, (int)h - 1));
                float4 prevNd = _PrevNormalDepth.Load(int3(prevIp, 0));
                float prevDepth = prevNd.w;
                float3 prevN = prevNd.xyz;
                float prevNLen = length(prevN);
                prevN = prevNLen > 1e-4 ? prevN / prevNLen : float3(0.0, 1.0, 0.0);

                float depthDiff = abs(currDepth - prevDepth) / max(max(currDepth, prevDepth), 1e-3);
                float normalDot = dot(currN, prevN);

                if (prevDepth > 0.0 && depthDiff <= p.temporalParams.z && normalDot >= p.temporalParams.w)
                {
                    float4 histColor = _HistoryInput.Load(int3(prevIp, 0));
                    float4 histMom = _HistoryMoments.Load(int3(prevIp, 0));

                    float sigma = max(p.extraParams.x, 0.5);
                    float3 clampMin = max(float3(0.0, 0.0, 0.0), mean3x3 - std3x3 * sigma);
                    float3 clampMax = mean3x3 + std3x3 * sigma;
                    float3 clampedHist = clamp(histColor.rgb, clampMin, clampMax);

                    float prevLen = max(histMom.z, 0.0);
                    outHistLen = min(prevLen + 1.0, max(p.temporalParams.y, 1.0));
                    float alpha = max(p.temporalParams.x, 1.0 / outHistLen);

                    accumRgb = lerp(clampedHist, curr.rgb, alpha);
                    accumA = lerp(histColor.a, curr.a, alpha);

                    outM1 = lerp(histMom.x, currLum, alpha);
                    outM2 = lerp(histMom.y, currLum * currLum, alpha);
                    float tempVar = max(0.0, outM2 - outM1 * outM1);
                    outVar = outHistLen < 4.0 ? max(tempVar, spatialVar) : tempVar;
                }
            }

            _OutAccum[tid.xy] = float4(accumRgb, accumA);
            _OutMoments[tid.xy] = float4(outM1, outM2, outHistLen, outVar);
        }
    }
    ENDSLANG
}

// Pass 1: Edge-Stopping Variance-Guided 5x5 A-Trous Wavelet Spatial Filter (SVGF)
Pass "ATrousFilter"
{
    SLANGPROGRAM
    Compute
    {
        struct DenoiserParams
        {
            float4 texSizeInvSize;
            float4 temporalParams;
            float4 filterParams;     // x = stepSize (1,2,4,8), y = phiColor, z = phiNormal, w = phiDepth
            float4 extraParams;
        };

        Texture2D<float4> _ColorInput    : register(t0);
        Texture2D<float4> _MomentsInput  : register(t1); // z = histLen, w = variance
        Texture2D<float4> _NormalDepth   : register(t2); // xyz = world normal, w = linear depth
        StructuredBuffer<DenoiserParams> _Params : register(t3);

        RWTexture2D<float4> _OutFiltered : register(u0);

        static const float kKernel1D[5] = { 0.0625, 0.25, 0.375, 0.25, 0.0625 };

        float Luma(float3 c)
        {
            return dot(c, float3(0.2126, 0.7152, 0.0722));
        }

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            DenoiserParams p = _Params[0];
            uint w = (uint)p.texSizeInvSize.x;
            uint h = (uint)p.texSizeInvSize.y;
            if (tid.x >= w || tid.y >= h)
                return;

            int2 ip = int2(tid.xy);
            float4 centerCol = _ColorInput.Load(int3(ip, 0));
            float4 centerNd = _NormalDepth.Load(int3(ip, 0));
            float4 centerMom = _MomentsInput.Load(int3(ip, 0));

            float centerDepth = centerNd.w;
            if (centerDepth <= 0.0)
            {
                _OutFiltered[tid.xy] = centerCol;
                return;
            }

            float3 centerN = centerNd.xyz;
            float cnLen = length(centerN);
            centerN = cnLen > 1e-4 ? centerN / cnLen : float3(0.0, 1.0, 0.0);
            float centerLum = Luma(centerCol.rgb);

            // 3x3 Gaussian variance smoothing (reduces isolated variance spikes).
            float filteredVar = max(centerMom.w, 0.0);
            {
                float vSum = filteredVar * 4.0;
                float wSum = 4.0;
                int2 offs[4] = { int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1) };
                [unroll]
                for (int k = 0; k < 4; k++)
                {
                    int2 vp = clamp(ip + offs[k], int2(0, 0), int2((int)w - 1, (int)h - 1));
                    vSum += max(_MomentsInput.Load(int3(vp, 0)).w, 0.0);
                    wSum += 1.0;
                }
                filteredVar = vSum / wSum;
            }

            int stepSize = max((int)(p.filterParams.x + 0.5), 1);
            float phiColor = max(p.filterParams.y, 0.05);
            float phiNormal = max(p.filterParams.z, 1.0);
            float phiDepth = max(p.filterParams.w, 1e-4);

            float lumScale = phiColor * sqrt(max(filteredVar, 1e-5)) + 1e-4;
            float depthScale = phiDepth * max(centerDepth, 0.05) * (float)stepSize;

            float3 sumCol = float3(0.0, 0.0, 0.0);
            float sumA = 0.0;
            float sumW = 0.0;

            #if defined(XENGINE_D3D11)
            [loop]
            #else
            [unroll]
            #endif
            for (int dy = -2; dy <= 2; dy++)
            {
                float ky = kKernel1D[dy + 2];
                #if defined(XENGINE_D3D11)
                [loop]
                #else
                [unroll]
                #endif
                for (int dx = -2; dx <= 2; dx++)
                {
                    int2 sp = ip + int2(dx, dy) * stepSize;
                    if (sp.x < 0 || sp.y < 0 || sp.x >= (int)w || sp.y >= (int)h)
                        continue;

                    float4 sCol = _ColorInput.Load(int3(sp, 0));
                    float4 sNd = _NormalDepth.Load(int3(sp, 0));
                    if (sNd.w <= 0.0)
                        continue;

                    float3 sN = sNd.xyz;
                    float snLen = length(sN);
                    sN = snLen > 1e-4 ? sN / snLen : centerN;

                    float wKernel = kKernel1D[dx + 2] * ky;
                    float wNormal = pow(saturate(dot(centerN, sN)), phiNormal);
                    float wDepth = exp(-abs(centerDepth - sNd.w) / max(depthScale, 1e-4));
                    float wLum = exp(-abs(centerLum - Luma(sCol.rgb)) / lumScale);

                    float weight = wKernel * wNormal * wDepth * wLum;
                    sumCol += sCol.rgb * weight;
                    sumA += sCol.a * weight;
                    sumW += weight;
                }
            }

            float invW = 1.0 / max(sumW, 1e-6);
            _OutFiltered[tid.xy] = float4(sumCol * invW, sumA * invW);
        }
    }
    ENDSLANG
}

// Pass 2: Penumbra-Aware Edge-Stopping Soft Shadow Filter (RT-5a Shadows)
Pass "ShadowFilter"
{
    SLANGPROGRAM
    Compute
    {
        struct DenoiserParams
        {
            float4 texSizeInvSize;
            float4 temporalParams;
            float4 filterParams;     // x = stepSize, y = phiVis, z = phiNormal, w = phiDepth
            float4 extraParams;      // z = penumbraScale
        };

        Texture2D<float4> _ShadowInput   : register(t0); // r = visibility, g = hitDistance (0 if miss)
        Texture2D<float4> _NormalDepth   : register(t1); // xyz = world normal, w = linear depth
        StructuredBuffer<DenoiserParams> _Params : register(t2);

        RWTexture2D<float4> _OutShadow   : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            DenoiserParams p = _Params[0];
            uint w = (uint)p.texSizeInvSize.x;
            uint h = (uint)p.texSizeInvSize.y;
            if (tid.x >= w || tid.y >= h)
                return;

            int2 ip = int2(tid.xy);
            float4 center = _ShadowInput.Load(int3(ip, 0));
            float4 centerNd = _NormalDepth.Load(int3(ip, 0));
            float centerDepth = centerNd.w;
            if (centerDepth <= 0.0)
            {
                _OutShadow[tid.xy] = center;
                return;
            }

            float3 centerN = centerNd.xyz;
            float cnLen = length(centerN);
            centerN = cnLen > 1e-4 ? centerN / cnLen : float3(0.0, 1.0, 0.0);

            // Modulate filter stride smoothly by occluder distance (sharp contact shadows, soft far penumbra).
            float penumbraScale = max(p.extraParams.z, 0.25);
            float hitDist = center.g;
            float radiusFactor = hitDist > 0.0 ? clamp(hitDist * penumbraScale, 0.5, 3.0) : 1.5;
            int stepSize = max((int)(p.filterParams.x * radiusFactor + 0.5), 1);

            float phiNormal = max(p.filterParams.z, 8.0);
            float depthScale = max(p.filterParams.w, 0.02) * max(centerDepth, 0.05) * (float)stepSize;

            float sumVis = 0.0;
            float sumDist = 0.0;
            float sumW = 0.0;

            #if defined(XENGINE_D3D11)
            [loop]
            #else
            [unroll]
            #endif
            for (int dy = -2; dy <= 2; dy++)
            {
                #if defined(XENGINE_D3D11)
                [loop]
                #else
                [unroll]
                #endif
                for (int dx = -2; dx <= 2; dx++)
                {
                    int2 sp = ip + int2(dx, dy) * stepSize;
                    if (sp.x < 0 || sp.y < 0 || sp.x >= (int)w || sp.y >= (int)h)
                        continue;

                    float4 sVal = _ShadowInput.Load(int3(sp, 0));
                    float4 sNd = _NormalDepth.Load(int3(sp, 0));
                    if (sNd.w <= 0.0)
                        continue;

                    float3 sN = sNd.xyz;
                    float snLen = length(sN);
                    sN = snLen > 1e-4 ? sN / snLen : centerN;

                    float gDist2 = float(dx * dx + dy * dy);
                    float wSpatial = exp(-gDist2 * 0.25);
                    float wNormal = pow(saturate(dot(centerN, sN)), phiNormal);
                    float wDepth = exp(-abs(centerDepth - sNd.w) / max(depthScale, 1e-4));

                    float weight = wSpatial * wNormal * wDepth;
                    sumVis += sVal.r * weight;
                    sumDist += sVal.g * weight;
                    sumW += weight;
                }
            }

            float invW = 1.0 / max(sumW, 1e-6);
            _OutShadow[tid.xy] = float4(sumVis * invW, sumDist * invW, center.b, 1.0);
        }
    }
    ENDSLANG
}

// Pass 3: Fast Bilateral Scalar Ambient Occlusion Filter (RT-5b RTAO)
Pass "AoFilter"
{
    SLANGPROGRAM
    Compute
    {
        struct DenoiserParams
        {
            float4 texSizeInvSize;
            float4 temporalParams;
            float4 filterParams;     // x = stepSize, y = phiAo, z = phiNormal, w = phiDepth
            float4 extraParams;
        };

        Texture2D<float4> _AoInput       : register(t0);
        Texture2D<float4> _NormalDepth   : register(t1);
        StructuredBuffer<DenoiserParams> _Params : register(t2);

        RWTexture2D<float4> _OutAo       : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            DenoiserParams p = _Params[0];
            uint w = (uint)p.texSizeInvSize.x;
            uint h = (uint)p.texSizeInvSize.y;
            if (tid.x >= w || tid.y >= h)
                return;

            int2 ip = int2(tid.xy);
            float4 center = _AoInput.Load(int3(ip, 0));
            float4 centerNd = _NormalDepth.Load(int3(ip, 0));
            float centerDepth = centerNd.w;
            if (centerDepth <= 0.0)
            {
                _OutAo[tid.xy] = center;
                return;
            }

            float3 centerN = centerNd.xyz;
            float cnLen = length(centerN);
            centerN = cnLen > 1e-4 ? centerN / cnLen : float3(0.0, 1.0, 0.0);

            int stepSize = max((int)(p.filterParams.x + 0.5), 1);
            float phiAo = max(p.filterParams.y, 0.15);
            float phiNormal = max(p.filterParams.z, 16.0);
            float depthScale = max(p.filterParams.w, 0.02) * max(centerDepth, 0.05) * (float)stepSize;

            float sumAo = 0.0;
            float sumW = 0.0;

            #if defined(XENGINE_D3D11)
            [loop]
            #else
            [unroll]
            #endif
            for (int dy = -2; dy <= 2; dy++)
            {
                #if defined(XENGINE_D3D11)
                [loop]
                #else
                [unroll]
                #endif
                for (int dx = -2; dx <= 2; dx++)
                {
                    int2 sp = ip + int2(dx, dy) * stepSize;
                    if (sp.x < 0 || sp.y < 0 || sp.x >= (int)w || sp.y >= (int)h)
                        continue;

                    float4 sVal = _AoInput.Load(int3(sp, 0));
                    float4 sNd = _NormalDepth.Load(int3(sp, 0));
                    if (sNd.w <= 0.0)
                        continue;

                    float3 sN = sNd.xyz;
                    float snLen = length(sN);
                    sN = snLen > 1e-4 ? sN / snLen : centerN;

                    float gDist2 = float(dx * dx + dy * dy);
                    float wSpatial = exp(-gDist2 * 0.22);
                    float wNormal = pow(saturate(dot(centerN, sN)), phiNormal);
                    float wDepth = exp(-abs(centerDepth - sNd.w) / max(depthScale, 1e-4));
                    float wVal = exp(-abs(center.r - sVal.r) / phiAo);

                    float weight = wSpatial * wNormal * wDepth * wVal;
                    sumAo += sVal.r * weight;
                    sumW += weight;
                }
            }

            float filtered = sumAo / max(sumW, 1e-6);
            _OutAo[tid.xy] = float4(filtered, filtered, filtered, 1.0);
        }
    }
    ENDSLANG
}
