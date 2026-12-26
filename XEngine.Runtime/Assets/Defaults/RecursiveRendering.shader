Shader "XEngine/Recursive Rendering"

Variants
{
    Variant("XENGINE_RT_HARDWARE")
    Variant("XENGINE_RT_COMPUTE")
}

// RT-5e: Iterative Multi-Bounce Recursive Rendering for mirrors and dielectric glass refraction
// (Snell's Law + Schlick Fresnel + Total Internal Reflection + Beer-Lambert absorption).
Pass "RayTracing"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct RecursiveRenderParams
        {
            float4 texSizeDepth;    // xy = width, height; z = maxDepth (1..8), w = rayLength
            float4 cameraPosMask;   // xyz = camera world pos, w = instanceMask
            float4 cameraRightFov;  // xyz = camera right, w = tanHalfFovY * aspect
            float4 cameraUpFov;     // xyz = camera up,    w = tanHalfFovY
            float4 cameraForward;   // xyz = camera forward, w = 0
            float4 lightDirInt;     // xyz = light dir TO light (Dir) or light pos (Point), w = light intensity
            float4 lightColorSky;   // rgb = light color, a = sky intensity
            float4 skyColorPad;     // rgb = sky color, a = lightType (0=Dir, 1=Point)
        };

        StructuredBuffer<RecursiveRenderParams> _Params : register(t0);
        RWTexture2D<float4> _OutColor                   : register(u0);

        float FresnelSchlick(float cosTheta, float f0)
        {
            float m = saturate(1.0 - cosTheta);
            float m2 = m * m;
            return f0 + (1.0 - f0) * (m2 * m2 * m);
        }

        float3 EvaluateDirect(XEngineRtHit hit, XEngineRtMaterial mat, RecursiveRenderParams p, uint mask)
        {
            bool isPoint = p.skyColorPad.a > 0.5;
            float3 L;
            float shadowMax = p.texSizeDepth.w;
            float atten = 1.0;
            if (isPoint)
            {
                float3 toL = p.lightDirInt.xyz - hit.WorldPosition;
                float distSq = dot(toL, toL);
                float dist = sqrt(max(distSq, 1e-6));
                L = toL / dist;
                shadowMax = max(dist - 0.015, 0.002);
                atten = 1.0 / (1.0 + 0.45 * distSq);
            }
            else
            {
                L = normalize(p.lightDirInt.xyz);
            }
            float ndotl = max(dot(hit.WorldNormal, L), 0.0);
            float vis = 0.0;
            if (ndotl > 0.0 && p.lightDirInt.w > 0.0)
            {
                XEngineRtRay sRay;
                sRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
                sRay.TMin = 0.001;
                sRay.Direction = L;
                sRay.TMax = shadowMax;
                vis = XEngineRtTraceAnyHit(sRay, XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, mask) ? 0.0 : 1.0;
            }
            float3 ambient = mat.albedoOpacity.rgb * p.skyColorPad.rgb * (p.lightColorSky.a * 0.25);
            float3 direct = mat.albedoOpacity.rgb * p.lightColorSky.rgb * (p.lightDirInt.w * atten * ndotl * vis);
            return mat.emissionAlphaCutoff.rgb + ambient + direct;
        }

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            RecursiveRenderParams p = _Params[0];
            uint w = (uint)p.texSizeDepth.x;
            uint h = (uint)p.texSizeDepth.y;
            if (tid.x >= w || tid.y >= h)
                return;

            float2 uv = (float2(tid.xy) + 0.5) / p.texSizeDepth.xy;
            float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
            float3 rayOrigin = p.cameraPosMask.xyz;
            float3 rayDir = normalize(
                p.cameraForward.xyz
                + p.cameraRightFov.xyz * (ndc.x * p.cameraRightFov.w)
                + p.cameraUpFov.xyz * (ndc.y * p.cameraUpFov.w));

            int maxDepth = clamp((int)(p.texSizeDepth.z + 0.5), 1, 8);
            float maxLen = max(p.texSizeDepth.w, 1.0);
            uint mask = max((uint)(p.cameraPosMask.w + 0.5), 1u);

            float3 radiance = float3(0.0, 0.0, 0.0);
            float3 throughput = float3(1.0, 1.0, 1.0);

            [loop]
            for (int depth = 0; depth < maxDepth; depth++)
            {
                XEngineRtRay ray;
                ray.Origin = rayOrigin;
                ray.TMin = 0.001;
                ray.Direction = rayDir;
                ray.TMax = maxLen;

                XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, mask);
                if (!hit.IsHit)
                {
                    float skyT = saturate(rayDir.y * 0.5 + 0.5);
                    float3 sky = lerp(p.skyColorPad.rgb * 0.45, p.skyColorPad.rgb * 1.15, skyT) * p.lightColorSky.a;
                    radiance += throughput * sky;
                    break;
                }

                XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
                float roughness = saturate(mat.roughnessMetallicIorTrans.x);
                float metallic = saturate(mat.roughnessMetallicIorTrans.y);
                float ior = max(mat.roughnessMetallicIorTrans.z, 1.01);
                float transmission = saturate(mat.roughnessMetallicIorTrans.w);

                // Dielectric glass refraction (Snell's law + Schlick Fresnel + TIR).
                if (transmission > 0.05)
                {
                    float eta = hit.FrontFace ? (1.0 / ior) : ior;
                    float cosI = clamp(dot(-rayDir, hit.WorldNormal), 0.0, 1.0);
                    float f0 = (1.0 - ior) / (1.0 + ior);
                    f0 = f0 * f0;
                    float fresnel = FresnelSchlick(cosI, f0);

                    float sin2T = eta * eta * max(0.0, 1.0 - cosI * cosI);
                    if (sin2T > 1.0)
                    {
                        // Total internal reflection.
                        rayOrigin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.003);
                        rayDir = reflect(rayDir, hit.WorldNormal);
                    }
                    else
                    {
                        // Subtle Fresnel specular reflection glint on glass entry.
                        if (hit.FrontFace && depth + 1 < maxDepth)
                        {
                            XEngineRtRay rRay;
                            rRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.003);
                            rRay.TMin = 0.001;
                            rRay.Direction = reflect(rayDir, hit.WorldNormal);
                            rRay.TMax = maxLen;
                            XEngineRtHit rHit = XEngineRtTraceClosestHit(rRay, XENGINE_RT_FLAG_NONE, mask);
                            float3 reflCol = rHit.IsHit
                                ? EvaluateDirect(rHit, XEngineRtGetMaterial(rHit.MaterialIndex), p, mask)
                                : p.skyColorPad.rgb * p.lightColorSky.a;
                            radiance += throughput * reflCol * fresnel;
                        }

                        // Refracted transmitted ray through medium (tinted by glass albedo).
                        float3 refrDir = normalize(eta * rayDir + (eta * cosI - sqrt(max(0.0, 1.0 - sin2T))) * hit.WorldNormal);
                        throughput *= lerp(float3(1.0, 1.0, 1.0), mat.albedoOpacity.rgb, hit.FrontFace ? 0.15 : 0.35) * (1.0 - fresnel * 0.5);
                        rayOrigin = hit.WorldPosition - hit.GeometricNormal * 0.004;
                        rayDir = refrDir;
                    }
                    continue;
                }

                // Mirror / highly glossy metallic surface -> bounce recursively!
                if (roughness < 0.15 && (metallic > 0.5 || roughness < 0.05) && depth + 1 < maxDepth)
                {
                    float cosI = clamp(dot(-rayDir, hit.WorldNormal), 0.0, 1.0);
                    float3 f0 = lerp(float3(0.04, 0.04, 0.04), mat.albedoOpacity.rgb, metallic);
                    float3 F = f0 + (1.0 - f0) * pow(1.0 - cosI, 5.0);

                    radiance += throughput * EvaluateDirect(hit, mat, p, mask) * (1.0 - metallic) * 0.35;
                    throughput *= F;
                    rayOrigin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
                    rayDir = reflect(rayDir, hit.WorldNormal);
                    continue;
                }

                // Diffuse / rough surface terminates path with direct shaded illumination.
                radiance += throughput * EvaluateDirect(hit, mat, p, mask);
                break;
            }

            _OutColor[tid.xy] = float4(radiance, 1.0);
        }
    }
    ENDSLANG
}
