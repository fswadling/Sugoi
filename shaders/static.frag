#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vWorldNormal;
layout(location = 2) in vec2 vUV;

layout(location = 0) out vec4 outColor;

#include "common/static-material.glsl"
#include "common/pbr.glsl"

void main() {
    vec4 sampled = sampleAlbedo(vUV);
    float alpha = sampledAlpha(sampled);
    float alphaMode = mat.uFactors.w;   // 0 opaque, 1 mask/cutout, 2 blend
    alphaCutout(alphaMode, alpha);
    vec3 albedo = albedoColor(sampled);

    vec3 N = surfaceNormal(vWorldPos, vWorldNormal, vUV);
    float roughness = surfaceRoughness(vUV);
    float metallic = surfaceMetallic(vUV);
    vec3 emissive = surfaceEmissive(vUV);

    vec3 color = pbrLighting(albedo, N, roughness, metallic, emissive, vWorldPos);
    color = pow(color, vec3(1.0 / 2.2));
    outColor = vec4(color, alphaMode > 1.5 ? alpha : 1.0);
}
