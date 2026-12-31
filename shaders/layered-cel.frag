#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vWorldNormal;
layout(location = 2) in vec2 vImportedUV;
layout(location = 3) in vec2 vSplatUV;
layout(location = 4) in vec2 vMetric;

layout(location = 0) out vec4 outColor;

#define LAYERED_CEL
#include "common/layered-material.glsl"
#include "common/cel.glsl"

void main() {
    // Cel keeps Blend-only texture weighting and ignores the PBR roughness/metallic binding vectors.
    vec4 coverage = splatCoverage(vSplatUV);
    vec4 w = splatWeights(coverage);
    float baseWeight = max(0.0, 1.0 - (w.r + w.g + w.b + w.a));
    vec3 Ngeo = normalize(vWorldNormal);
    bool projectBase = mat.uBaseInfo.x > 0.5;
    vec2 bUV = baseUV(vImportedUV, vMetric);

    vec3 albedo = baseWeight * baseAlbedo(bUV);
    vec3 emissive = vec3(0.0);
    vec3 N = Ngeo;
    if (projectBase) {
        emissive += baseWeight * baseEmissive(bUV);
        if (mat.uBaseMode.x > 0.5) {
            vec3 tn = decodeNormalSample(texture(uBaseNormal, bUV).rgb, mat.uBaseMode.x);
            N = baseWeight * layeredTangentNormal(vWorldPos, Ngeo, bUV, tn, true);
        } else {
            N = baseWeight * Ngeo;
        }
    } else {
        N = baseWeight * Ngeo;
    }

    for (int c = 0; c < 4; c++) {
        float weight = (c == 0) ? w.r : (c == 1) ? w.g : (c == 2) ? w.b : w.a;
        if (mat.uLayerTile[c].y < 0.5) continue;
        vec2 uv = layerUV(c, vMetric);
        albedo += weight * texture(uLayerAlbedo, vec3(uv, float(c))).rgb;
        if (mat.uLayerMode[c].y > 0.5) {
            emissive += weight * texture(uLayerEmissive, vec3(uv, float(c))).rgb;
        }
        if (mat.uLayerMode[c].x > 0.5) {
            vec3 tn = decodeNormalSample(texture(uLayerNormal, vec3(uv, float(c))).rgb, mat.uLayerMode[c].x);
            N += weight * layeredTangentNormal(vWorldPos, Ngeo, uv, tn, true);
        } else {
            N += weight * Ngeo;
        }
    }

    N = normalize(N);
    float band = celBand(N, mat.uLightDir.xyz);
    vec3 color = celLight(albedo, mat.uAmbient.rgb, mat.uLightColor.rgb, band) + emissive;
    color = pow(color, vec3(1.0 / 2.2));
    outColor = vec4(color, 1.0);
}
