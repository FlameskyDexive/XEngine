#ifndef XENGINE_CG
#define XENGINE_CG

#include "ShaderVariables"

#define XENGINE_PI            3.14159265359
#define XENGINE_TWO_PI        6.28318530718
#define XENGINE_FOUR_PI       12.56637061436
#define XENGINE_INV_PI        0.31830988618
#define XENGINE_INV_TWO_PI    0.15915494309
#define XENGINE_INV_FOUR_PI   0.07957747155
#define XENGINE_HALF_PI       1.57079632679
#define XENGINE_INV_HALF_PI   0.636619772367

// Colors ===========================================================
// http://chilliant.blogspot.com.au/2012/08/srgb-approximations-for-hlsl.html?m=1
vec3 linearToGammaSpace(vec3 lin)
{
    return max(1.055 * pow(max(lin, vec3(0.0)), vec3(0.416666667)) - 0.055, 0.0);
}

// http://chilliant.blogspot.com.au/2012/08/srgb-approximations-for-hlsl.html?m=1
vec3 gammaToLinearSpace(vec3 gamma)
{
    return gamma * (gamma * (gamma * 0.305306011 + 0.682171111) + 0.012522878);
}

// Decode only authored color RGB stored in a non-sRGB texture. Hardware-sRGB and
// linear/HDR samples pass through exactly; alpha and data textures never enter here.
vec3 DecodeColorTexture(vec3 sampleColor, float srgbDecode)
{
    if (srgbDecode <= 0.0 || _ColorSpaceParams.x > 0.5) return sampleColor;
    vec3 low = sampleColor / 12.92;
    vec3 high = pow(max((sampleColor + 0.055) / 1.055, vec3(0.0)), vec3(2.4));
    return mix(high, low, lessThanEqual(sampleColor, vec3(0.04045)));
}

// Convert authored sRGB/gamma color (tints, vertex colors, un-tagged inputs) into the active
// working color space: identity in Gamma mode, gamma->linear in Linear mode.
vec3 XEngineToWorkingSpace(vec3 srgbColor)
{
    return _ColorSpaceParams.x > 0.5 ? srgbColor : gammaToLinearSpace(srgbColor);
}

// Decode a color texture sample into the active working space without double-decoding
// hardware-sRGB textures or linearizing in Gamma mode.
vec3 XEngineDecodeTextureColor(vec3 sampleColor, float srgbDecode)
{
    return DecodeColorTexture(sampleColor, srgbDecode);
}

// Convert premultiplied-alpha sRGB color to working space without over-darkening semi-transparent
// edges (avoids (rgb * a)^2.2 = rgb^2.2 * a^2.2 error in Linear mode; identity in Gamma mode).
vec3 XEnginePmaToWorkingSpace(vec3 pmaRgb, float alpha)
{
    if (_ColorSpaceParams.x > 0.5) return pmaRgb;
    if (alpha <= 1e-5) return vec3(0.0);
    return gammaToLinearSpace(pmaRgb / alpha) * alpha;
}
// ============================================================================

float linearizeDepth(float depth, float near, float far) 
{
    float z = depth * 2.0 - 1.0; // Back to NDC [-1,1] range
    return (2.0 * near * far) / (far + near - z * (far - near));
}

float linearizeDepthFromProjection(float depth) {
    return linearizeDepth(depth, _ProjectionParams.y, _ProjectionParams.z);
}

float getFovFromProjectionMatrix(mat4 proj)
{
    // proj[1][1] is M11, the Y scale
    // FOV = 2 * atan(1/M11)
    return 2.0 * atan(1.0 / proj[1][1]);
}

// ----------------------------------------------------------------------------

vec3 projectAndDivide(mat4 matrix, vec3 pos) {
    vec4 p = matrix * vec4(pos, 1.0);
    return p.xyz / p.w;
}

vec3 getScreenPos(vec2 tc, sampler2D depthSampler) {
	return vec3(tc, texture(depthSampler, tc).x);
}
vec3 getScreenPos(vec2 tc, float depth) {
	return vec3(tc, depth);
}

vec3 getScreenFromViewPos(vec3 viewPos) {
	vec3 p = projectAndDivide(XENGINE_MATRIX_P, viewPos);
	return p * 0.5 + 0.5;
}

vec3 getNDCFromScreenPos(vec3 screenPos) {
	return screenPos * 2.0 - 1.0;
}

vec3 getViewFromScreenPos(vec3 screenPos) {
	return projectAndDivide(XENGINE_MATRIX_I_P, getNDCFromScreenPos(screenPos));
}

vec3 getViewPos(vec2 tc, sampler2D depthSampler) {
	return getViewFromScreenPos(getScreenPos(tc, depthSampler));
}
vec3 getViewPos(vec2 tc, float depth) {
	return getViewFromScreenPos(getScreenPos(tc, depth));
}

// ----------------------------------------------------------------------------
// Math Utilities

#define saturate(x) clamp(x, 0.0, 1.0)
#define rcp(x) (1.0 / (x))
#define max0(x) max(x, 0.0)

// Min/Max of vector components
float minOf(vec2 v) { return min(v.x, v.y); }
float minOf(vec3 v) { return min(v.x, min(v.y, v.z)); }
float minOf(vec4 v) { return min(v.x, min(v.y, min(v.z, v.w))); }
float maxOf(vec2 v) { return max(v.x, v.y); }
float maxOf(vec3 v) { return max(v.x, max(v.y, v.z)); }
float maxOf(vec4 v) { return max(v.x, max(v.y, max(v.z, v.w))); }

// Squared dot product
float sdot(vec2 x) { return dot(x, x); }
float sdot(vec3 x) { return dot(x, x); }
float sdot(vec4 x) { return dot(x, x); }

// Square function
float sqr(float x) { return x * x; }
vec2 sqr(vec2 x) { return x * x; }
vec3 sqr(vec3 x) { return x * x; }
vec4 sqr(vec4 x) { return x * x; }

// Linear step with saturation
float linearstep(float a, float b, float x) {
	return saturate((x - a) / (b - a));
}

// Fast approximations for trigonometric functions
float fastSign(float x) {
	return x >= 0.0 ? 1.0 : -1.0;
}

// Fast acos approximation using polynomial
float fastAcos(float x) {
	float y = abs(x);
	float p = -0.0187293 * y + 0.0742610;
	p = p * y - 0.2121144;
	p = p * y + 1.5707288;
	p = p * sqrt(1.0 - y);
	return x >= 0.0 ? p : XENGINE_PI - p;
}

// Extract diagonal from matrix
vec2 diagonal2(mat4 m) { return vec2(m[0].x, m[1].y); }
vec3 diagonal3(mat4 m) { return vec3(m[0].x, m[1].y, m[2].z); }

// Trigonometric utilities
vec2 cossin(float x) { return vec2(cos(x), sin(x)); }

// ----------------------------------------------------------------------------
// Color Utilities

// Luminance calculation (Rec. 709 coefficients)
float luminance(vec3 color) {
	return dot(color, vec3(0.2126, 0.7152, 0.0722));
}

// ----------------------------------------------------------------------------
// Random Number Generation

uint triple32(uint x) {
	// https://nullprogram.com/blog/2018/07/31/
	x ^= x >> 17;
	x *= 0xed5ad4bbu;
	x ^= x >> 11;
	x *= 0xac4c1b51u;
	x ^= x >> 15;
	x *= 0x31848babu;
	x ^= x >> 14;
	return uint(x);
}

struct NoiseGenerator {
	uint currentNum;
};

NoiseGenerator createNoiseGenerator(vec4 glFragCoord) {
    // Create seed from pixel coordinates
    uint x = uint(glFragCoord.x);
    uint y = uint(glFragCoord.y);
    uint seed = triple32(x + y * uint(_ScreenParams.x));
	return NoiseGenerator(seed);
}

NoiseGenerator createNoiseGenerator(vec4 glFragCoord, uint frameIndex) {
    // Create seed from pixel coordinates + frame index for temporal variation
    uint x = uint(glFragCoord.x);
    uint y = uint(glFragCoord.y);
    uint seed = triple32(x + y * uint(_ScreenParams.x) + frameIndex * 1973u);
	return NoiseGenerator(seed);
}

uint randNext(inout NoiseGenerator gen)
{
    gen.currentNum = triple32(gen.currentNum);
    return gen.currentNum;
}

uvec2 randNext2(inout NoiseGenerator gen) { return uvec2(randNext(gen), randNext(gen)); }
uvec3 randNext3(inout NoiseGenerator gen) { return uvec3(randNext2(gen), randNext(gen)); }
uvec4 randNext4(inout NoiseGenerator gen) { return uvec4(randNext3(gen), randNext(gen)); }

float randNextF(inout NoiseGenerator gen) { return float(randNext(gen)) / float(0xffffffffu); }
vec2 randNext2F(inout NoiseGenerator gen) { return vec2(randNext2(gen)) / float(0xffffffffu); }
vec3 randNext3F(inout NoiseGenerator gen) { return vec3(randNext3(gen)) / float(0xffffffffu); }
vec4 randNext4F(inout NoiseGenerator gen) { return vec4(randNext4(gen)) / float(0xffffffffu); } 

// Simple hash-based random for per-pixel variation
float hash1(vec2 p) {
	vec3 p3 = fract(vec3(p.xyx) * 443.897);
	p3 += dot(p3, p3.zyx + 19.19);
	return fract((p3.x + p3.y) * p3.z);
}

vec2 hash2(vec2 p) {
	vec3 p3 = fract(vec3(p.xyx) * vec3(443.897, 441.423, 437.195));
	p3 += dot(p3, p3.yzx + 19.19);
	return fract((p3.xx + p3.yz) * p3.zy);
}

// ----------------------------------------------------------------------------
// Sampling Utilities

// Sample cosine-weighted hemisphere around a normal
vec3 SampleCosineHemisphere(vec3 normal, vec2 xy) {
	float phi = XENGINE_TWO_PI * xy.x;
	float cosTheta = xy.y * 2.0 - 1.0;
	float sinTheta = sqrt(saturate(1.0 - cosTheta * cosTheta));
	vec3 hemisphere = vec3(cossin(phi) * sinTheta, cosTheta);

	vec3 cosineVector = normalize(normal + hemisphere);
	return cosineVector * fastSign(dot(cosineVector, normal));
}

// ----------------------------------------------------------------------------
// Depth Utilities

// Convert screen-space depth to view-space depth
float ScreenToViewDepth(float depth) {
	float z = depth * 2.0 - 1.0; // Back to NDC
	return -XENGINE_MATRIX_P[3].z / (XENGINE_MATRIX_P[2].z + z);
}

// ----------------------------------------------------------------------------
// Reprojection Utilities

// Reproject current screen position to previous frame using motion
vec3 Reproject(vec2 screenUV, float depth, mat4 prevViewProj) {
	// Get current view space position
	vec3 viewPos = getViewPos(screenUV, depth);

	// Transform to world space
	vec4 worldPos = XENGINE_MATRIX_I_V * vec4(viewPos, 1.0);

	// Transform to previous frame's clip space
	vec4 prevClip = prevViewProj * worldPos;

	// Perspective divide
	vec3 prevNDC = prevClip.xyz / prevClip.w;

	// Convert to screen space [0,1]
	vec3 prevScreen = prevNDC * 0.5 + 0.5;

	return prevScreen;
}

// Check if reprojection is valid (no disocclusion)
bool IsReprojectionValid(vec2 prevUV, float currentDepth, float prevDepth, vec3 currentNormal, vec3 prevNormal) {
	// Out of screen
	if (prevUV.x < 0.0 || prevUV.x > 1.0 || prevUV.y < 0.0 || prevUV.y > 1.0)
		return false;

	// Depth discontinuity check
	float depthDiff = abs(currentDepth - prevDepth);
	if (depthDiff > 0.01)
		return false;

	// Normal discontinuity check
	float normalDot = dot(currentNormal, prevNormal);
	if (normalDot < 0.9)
		return false;

	return true;
}

// Normal Mapping ===========================================================

// Apply a tangent-space normal map to a world-space normal.
// If tangents are available (HAS_TANGENTS), constructs a TBN matrix and transforms
// the sampled normal. Otherwise returns the interpolated world normal as-is.
//
// Usage:
//   vec3 worldNormal = ApplyNormalMap(normalTex, uv, vNormal, vTangent, vBitangent);
//
// For shaders without normal maps, just use normalize(vNormal) directly.
vec3 ApplyNormalMap(sampler2D normalTex, vec2 uv, vec3 normal, vec3 tangent, vec3 bitangent)
{
#ifdef HAS_TANGENTS
    mat3 TBN = mat3(normalize(tangent), normalize(bitangent), normalize(normal));
    vec3 normalTS = texture(normalTex, uv).rgb * 2.0 - 1.0;
    return normalize(TBN * normalTS);
#else
    return normalize(normal);
#endif
}

// Encode a world-space normal to view-space [0,1] range for the depth-normals pre-pass.
vec4 EncodeViewNormal(vec3 worldNormal)
{
    vec3 viewNormal = normalize(mat3(XENGINE_MATRIX_V) * worldNormal);
    return vec4(viewNormal * 0.5 + 0.5, float(_RenderingLayerMask) / 255.0);
}

vec3 DecodeViewNormal(vec4 encoded)
{
    vec3 viewNormal = encoded.xyz * 2.0 - 1.0;
    return normalize(mat3(XENGINE_MATRIX_I_V) * viewNormal);
}

// LOD dither cross-fade (see XEngineCG.hlsl). Fragment shaders:
//   if (!XEngineLodDitherVisible(_LodFade, gl_FragCoord.xy)) discard;
float XEngineBayer4x4(vec2 pixel)
{
    ivec2 p = ivec2(pixel) & 3;
    int idx = p.y * 4 + p.x;
    float b = 0.0;
    if (idx == 0) b = 0.0; else if (idx == 1) b = 8.0; else if (idx == 2) b = 2.0; else if (idx == 3) b = 10.0;
    else if (idx == 4) b = 12.0; else if (idx == 5) b = 4.0; else if (idx == 6) b = 14.0; else if (idx == 7) b = 6.0;
    else if (idx == 8) b = 3.0; else if (idx == 9) b = 11.0; else if (idx == 10) b = 1.0; else if (idx == 11) b = 9.0;
    else if (idx == 12) b = 15.0; else if (idx == 13) b = 7.0; else if (idx == 14) b = 13.0; else b = 5.0;
    return (b + 0.5) / 16.0;
}

bool XEngineLodDitherVisible(float lodFade, vec2 pixel)
{
    if (lodFade == 0.0)
        return true;
    float threshold = XEngineBayer4x4(pixel);
    float f = abs(lodFade);
    return lodFade > 0.0 ? (threshold < f) : (threshold >= 1.0 - f);
}

// Shadow-caster pancake depth clamp for orthographic directional cascades: flattens upstream
// casters that lie past the near clip plane onto the near plane instead of clipping them out.
vec4 ApplyShadowPancakeClamp(vec4 clipPos)
{
    vec4 origin = XENGINE_MATRIX_P * vec4(0.0, 0.0, 0.0, 1.0);
    if (abs(origin.w) > 0.5)
        clipPos.z = max(clipPos.z, -clipPos.w);
    return clipPos;
}

// Camera-centered sky dome: drop view translation so the mesh is not a world-space sphere.
// Perspective already fills the far plane. Ortho maps a unit dome to a tiny NDC circle
// (P scales by 2/orthoSize). Scale XY well past the NDC corners so a coarse sphere
// tessellation still covers the rectangle (mesh radius ~0.95, inscribed-polygon chords).
vec4 TransformSkyboxClip(vec3 objectPos)
{
    vec3 viewDir = mat3(XENGINE_MATRIX_V) * objectPos;
    vec4 clip = XENGINE_MATRIX_P * vec4(viewDir, 1.0);
    vec4 origin = XENGINE_MATRIX_P * vec4(0.0, 0.0, 0.0, 1.0);
    if (abs(origin.w) > 0.5)
    {
        clip.x = viewDir.x * 4.0 * origin.w;
        clip.y = viewDir.y * 4.0 * origin.w;
    }
    clip.z = clip.w;
    // Ortho flattens the dome along view Z, so with ZTest Off the behind-camera hemisphere
    // lands on the same pixels as the sky and submission order decides each pixel.
    // Perspective is safe (w = -viewZ hardware-clips it); here push those verts past the
    // far plane so the clipper removes them.
    if (abs(origin.w) > 0.5 && viewDir.z > 0.0)
        clip.z = 2.0 * abs(clip.w) + 1.0;
    return clip;
}

// ----------------------------------------------------------------------------


#endif
