#ifndef LAYERED_MATERIAL_GLSL
#define LAYERED_MATERIAL_GLSL

// Layered material block and sampling (spec 127). Define LAYERED_CEL before including to omit
// the PBR-only roughness/metallic samplers.

layout(set = 3, binding = 0) uniform LayeredMaterialUniform {
    vec4 uBaseColor;
    vec4 uFactors;
    vec4 uEmissive;
    vec4 uBaseMode;      // x normal mode, y hasEmissive, z hasRoughness, w hasMetallic
    vec4 uBaseInfo;      // x isProjectBase, y tile metres
    vec4 uLayerMode[4];  // per channel: x normal mode, y hasEmissive, z hasRoughness, w hasMetallic
    vec4 uLayerTile[4];  // per channel: x tile metres, y enabled
    vec4 uLightDir;
    vec4 uLightColor;
    vec4 uAmbient;
    vec4 uCameraPos;
    vec4 uChannelRole;    // x/y/z/w = Red/Green/Blue/Alpha: 0 Blend, 1 Independent
    vec4 uRoughBinding;   // x mode, y channel index, z explicit zero, w constant/full
    vec4 uMetalBinding;   // x mode, y channel index, z explicit zero, w constant/full
} mat;

layout(set = 2, binding = 0) uniform sampler2D uBaseAlbedo;
layout(set = 2, binding = 1) uniform sampler2D uBaseNormal;
layout(set = 2, binding = 2) uniform sampler2D uBaseEmissive;
#ifndef LAYERED_CEL
layout(set = 2, binding = 3) uniform sampler2D uBaseRoughness;
layout(set = 2, binding = 4) uniform sampler2D uBaseMetallic;
layout(set = 2, binding = 5) uniform sampler2DArray uLayerAlbedo;
layout(set = 2, binding = 6) uniform sampler2DArray uLayerNormal;
layout(set = 2, binding = 7) uniform sampler2DArray uLayerEmissive;
layout(set = 2, binding = 8) uniform sampler2DArray uLayerRoughness;
layout(set = 2, binding = 9) uniform sampler2DArray uLayerMetallic;
layout(set = 2, binding = 10) uniform sampler2D uSplatMap;
#else
layout(set = 2, binding = 3) uniform sampler2DArray uLayerAlbedo;
layout(set = 2, binding = 4) uniform sampler2DArray uLayerNormal;
layout(set = 2, binding = 5) uniform sampler2DArray uLayerEmissive;
layout(set = 2, binding = 6) uniform sampler2D uSplatMap;
#endif

// Raw channel coverage at the clamped local-XZ UV; zero outside the paint footprint.
vec4 splatCoverage(vec2 uv) {
    vec2 clamped = clamp(uv, vec2(0.0), vec2(1.0));
    vec4 coverage = texture(uSplatMap, clamped);
    coverage *= step(0.0, uv.x) * step(uv.x, 1.0) * step(0.0, uv.y) * step(uv.y, 1.0);
    return coverage;
}

// Texture-blend weights use only channels that have an enabled texture layer and Blend role.
vec4 splatWeights(vec4 coverage) {
    vec4 enabled = vec4(
        step(0.5, mat.uLayerTile[0].y),
        step(0.5, mat.uLayerTile[1].y),
        step(0.5, mat.uLayerTile[2].y),
        step(0.5, mat.uLayerTile[3].y));
    vec4 blend = vec4(
        1.0 - clamp(mat.uChannelRole.x, 0.0, 1.0),
        1.0 - clamp(mat.uChannelRole.y, 0.0, 1.0),
        1.0 - clamp(mat.uChannelRole.z, 0.0, 1.0),
        1.0 - clamp(mat.uChannelRole.w, 0.0, 1.0));
    vec4 w = coverage * enabled * blend;
    float sum = w.r + w.g + w.b + w.a;
    if (sum > 1.0) w /= sum;
    return w;
}

vec4 splatWeights(vec2 uv) {
    return splatWeights(splatCoverage(uv));
}

float evalBinding(vec4 binding, float underlying, vec4 coverage) {
    int mode = int(binding.x + 0.5);
    if (mode == 0) return underlying;
    if (mode == 1) return binding.w;
    int channel = int(binding.y + 0.5);
    float w = clamp(channel == 0 ? coverage.r :
                    channel == 1 ? coverage.g :
                    channel == 2 ? coverage.b : coverage.a, 0.0, 1.0);
    float zero = mode == 3 ? underlying : binding.z;
    return mix(zero, binding.w, w);
}

vec2 baseUV(vec2 importedUV, vec2 metric) {
    return mat.uBaseInfo.x > 0.5 ? metric / max(mat.uBaseInfo.y, 1e-4) : importedUV;
}

vec2 layerUV(int channel, vec2 metric) {
    return metric / max(mat.uLayerTile[channel].x, 1e-4);
}

vec3 decodeNormalSample(vec3 sampleValue, float mode) {
    if (mode > 1.5) {
        vec2 xy = sampleValue.rg * 2.0 - 1.0;
        return vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy))));
    }
    return sampleValue * 2.0 - 1.0;
}


// Imported base tangent frame matches static-material.glsl exactly (no signed determinant).
// Project base and project layer normals use the signed-determinant texture-material convention.
vec3 layeredTangentNormal(vec3 worldPos, vec3 N, vec2 uv, vec3 tn, bool signedFrame) {
    vec3 dp1 = dFdx(worldPos);
    vec3 dp2 = dFdy(worldPos);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);
    if (!signedFrame) {
        vec3 T = normalize(dp1 * duv2.y - dp2 * duv1.y);
        vec3 B = normalize(dp2 * duv1.x - dp1 * duv2.x);
        T = normalize(T - N * dot(N, T));
        B = cross(N, T);
        return normalize(T * tn.x + B * tn.y + N * tn.z);
    }
    float det = duv1.x * duv2.y - duv2.x * duv1.y;
    if (abs(det) < 1e-8) return N;
    float detSign = det < 0.0 ? -1.0 : 1.0;
    vec3 solvedT = (dp1 * duv2.y - dp2 * duv1.y) * detSign;
    vec3 solvedB = (dp2 * duv1.x - dp1 * duv2.x) * detSign;
    if (length(solvedT) < 1e-8 || length(solvedB) < 1e-8) return N;
    vec3 T = normalize(solvedT - N * dot(N, solvedT));
    if (length(T) < 0.5) return N;
    vec3 B = cross(N, T);
    if (dot(B, solvedB) < 0.0) B = -B;
    return normalize(T * tn.x + B * tn.y + N * tn.z);
}

vec3 baseAlbedo(vec2 uv) {
    vec3 sampleValue = texture(uBaseAlbedo, uv).rgb;
    return mat.uBaseInfo.x > 0.5 ? sampleValue : sampleValue * mat.uBaseColor.rgb;
}

vec3 baseEmissive(vec2 uv) {
    if (mat.uBaseInfo.x > 0.5) {
        return mat.uBaseMode.y > 0.5 ? texture(uBaseEmissive, uv).rgb : vec3(0.0);
    }
    return mat.uBaseMode.y > 0.5 ? texture(uBaseEmissive, uv).rgb * mat.uEmissive.rgb : mat.uEmissive.rgb;
}

// Blended ground albedo at a sample before lighting: base weight plus texture-layer weights
// (spec 129). Used by grass to follow the supporting ground colour without changing ground output.
vec3 layeredGroundAlbedo(vec2 importedUV, vec2 metric, vec4 coverage) {
    vec4 w = splatWeights(coverage);
    float baseWeight = max(0.0, 1.0 - (w.r + w.g + w.b + w.a));
    vec2 bUV = baseUV(importedUV, metric);
    vec3 albedo = baseWeight * baseAlbedo(bUV);
    for (int c = 0; c < 4; c++) {
        float weight = (c == 0) ? w.r : (c == 1) ? w.g : (c == 2) ? w.b : w.a;
        if (mat.uLayerTile[c].y < 0.5) continue;
        vec2 uv = layerUV(c, metric);
        albedo += weight * texture(uLayerAlbedo, vec3(uv, float(c))).rgb;
    }
    return albedo;
}

#ifndef LAYERED_CEL
float baseRoughness(vec2 uv) {
    if (mat.uBaseInfo.x > 0.5) {
        return mat.uBaseMode.z > 0.5 ? clamp(texture(uBaseRoughness, uv).r, 0.05, 1.0) : 0.8;
    }
    return clamp(mat.uFactors.y * (mat.uBaseMode.z > 0.5 ? texture(uBaseRoughness, uv).g : 1.0), 0.05, 1.0);
}

float baseMetallic(vec2 uv) {
    if (mat.uBaseInfo.x > 0.5) {
        return mat.uBaseMode.w > 0.5 ? clamp(texture(uBaseMetallic, uv).r, 0.0, 1.0) : 0.0;
    }
    return mat.uFactors.x * (mat.uBaseMode.z > 0.5 ? texture(uBaseRoughness, uv).b : 1.0);
}
#endif

#endif
