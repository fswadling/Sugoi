#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vWorldNormal;
layout(location = 2) in vec2 vUV;

layout(location = 0) out vec4 outColor;

#include "common/texture-material.glsl"
#include "common/pbr.glsl"

void main() {
    vec3 albedo = textureAlbedo(vUV);
    vec3 N = textureNormal(vWorldPos, vWorldNormal, vUV);
    float roughness = textureRoughness(vUV);
    float metallic = textureMetallic(vUV);
    vec3 emissive = textureEmissive(vUV);
    vec3 color = pbrLighting(albedo, N, roughness, metallic, emissive, vWorldPos);
    color = pow(color, vec3(1.0 / 2.2));
    outColor = vec4(color, 1.0);
}
