#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vWorldNormal;
layout(location = 2) in vec2 vImportedUV;
layout(location = 3) in vec2 vSplatUV;
layout(location = 4) in vec2 vMetric;

layout(location = 0) out vec4 outColor;

#include "common/layered-material.glsl"
#include "common/pbr.glsl"

void main() {
    vec4 coverage = splatCoverage(vSplatUV);
    vec4 w = splatWeights(coverage);
    float baseWeight = max(0.0, 1.0 - (w.r + w.g + w.b + w.a));
    vec3 Ngeo = normalize(vWorldNormal);

    vec2 bUV = baseUV(vImportedUV, vMetric);
    vec3 albedo = baseWeight * baseAlbedo(bUV);
    vec3 emissive = baseWeight * baseEmissive(bUV);
    float roughness = baseWeight * baseRoughness(bUV);
    float metallic = baseWeight * baseMetallic(bUV);
    vec3 N = Ngeo;
    if (mat.uBaseMode.x > 0.5) {
        vec3 tn = decodeNormalSample(texture(uBaseNormal, bUV).rgb, mat.uBaseMode.x);
        N = baseWeight * layeredTangentNormal(vWorldPos, Ngeo, bUV, tn, mat.uBaseInfo.x > 0.5);
    } else {
        N = baseWeight * Ngeo;
    }

    for (int c = 0; c < 4; c++) {
        float weight = (c == 0) ? w.r : (c == 1) ? w.g : (c == 2) ? w.b : w.a;
        if (mat.uLayerTile[c].y < 0.5) continue;
        vec2 uv = layerUV(c, vMetric);
        vec3 layerAlbedo = texture(uLayerAlbedo, vec3(uv, float(c))).rgb;
        albedo += weight * layerAlbedo;
        if (mat.uLayerMode[c].y > 0.5) {
            emissive += weight * texture(uLayerEmissive, vec3(uv, float(c))).rgb;
        }
        if (mat.uLayerMode[c].z > 0.5) {
            roughness += weight * clamp(texture(uLayerRoughness, vec3(uv, float(c))).r, 0.05, 1.0);
        } else {
            roughness += weight * 0.8;
        }
        if (mat.uLayerMode[c].w > 0.5) {
            metallic += weight * clamp(texture(uLayerMetallic, vec3(uv, float(c))).r, 0.0, 1.0);
        }
        if (mat.uLayerMode[c].x > 0.5) {
            vec3 tn = decodeNormalSample(texture(uLayerNormal, vec3(uv, float(c))).rgb, mat.uLayerMode[c].x);
            N += weight * layeredTangentNormal(vWorldPos, Ngeo, uv, tn, true);
        } else {
            N += weight * Ngeo;
        }
    }

    N = normalize(N);
    float total = max(baseWeight + w.r + w.g + w.b + w.a, 1e-5);
    roughness = clamp(roughness / total, 0.05, 1.0);
    metallic = clamp(metallic / total, 0.0, 1.0);

    // PBR scalar parameter bindings evaluate after texture blending and before lighting, including
    // at zero coverage without a paint map (constants, explicit zero, OriginalMaterial).
    roughness = clamp(evalBinding(mat.uRoughBinding, roughness, vSplatUV), 0.05, 1.0);
    metallic = clamp(evalBinding(mat.uMetalBinding, metallic, vSplatUV), 0.0, 1.0);

    vec3 color = pbrLighting(albedo, N, roughness, metallic, emissive, vWorldPos);
    color = pow(color, vec3(1.0 / 2.2));
    outColor = vec4(color, 1.0);
}
