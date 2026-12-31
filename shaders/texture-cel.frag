#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vWorldNormal;
layout(location = 2) in vec2 vUV;

layout(location = 0) out vec4 outColor;

#define TEXTURE_CEL
#include "common/texture-material.glsl"
#include "common/cel.glsl"

void main() {
    vec3 albedo = textureAlbedo(vUV);
    vec3 N = textureNormal(vWorldPos, vWorldNormal, vUV);
    float band = celBand(N, mat.uLightDir.xyz);
    vec3 color = celLight(albedo, mat.uAmbient.rgb, mat.uLightColor.rgb, band) + textureEmissive(vUV);
    color = pow(color, vec3(1.0 / 2.2));
    outColor = vec4(color, 1.0);
}
