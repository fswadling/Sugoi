#version 450

// Grass fragment stage (spec 129), PBR layered ground binding (11 samplers). Follows the ground's
// blended albedo at the root, applies darker root / lighter tip shading, coherent supporting
// normal lighting and a warm backlight response, and fades into the ground at long range.

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vWorldNormal;
layout(location = 2) in vec2 vImportedUV;
layout(location = 3) in vec2 vSplatUV;
layout(location = 4) in vec2 vMetric;
layout(location = 5) in float vBladeT;
layout(location = 6) in float vDistanceFactor;
layout(location = 7) in vec4 vCoverage;
layout(location = 8) in float vClump;

layout(location = 0) out vec4 outColor;

// Uniform blocks are declared in binding order: SDL_gpu maps binding 0 to uniform slot 0 and
// binding 1 to slot 1, so the layered material precedes the grass parameters.
#include "common/layered-material.glsl"
#include "common/grass.glsl"

layout(set = 3, binding = 1) uniform GrassFragment {
    vec4 colourMode; // x mode: 0 surface, 1 tinted, 2 custom
    vec4 tint;
    vec4 custom;
    vec4 shading;    // x root darken, y tip lighten, z backlight
} grassParams;

void main() {
    // Coverage is a per-root value already evaluated in the vertex stage; every blade vertex
    // shares the same root, so the interpolated vCoverage equals a fresh splat sample.
    vec4 coverage = vCoverage;
    vec3 groundAlbedo = layeredGroundAlbedo(vImportedUV, vMetric, coverage);
    int mode = int(grassParams.colourMode.x + 0.5);
    vec3 base = mode == 2 ? grassParams.custom.rgb : (mode == 1 ? groundAlbedo * grassParams.tint.rgb : groundAlbedo);
    base *= vClump;

    // The root normal is already normalized in the vertex stage and constant across a blade.
    vec3 N = vWorldNormal;
    vec3 L = normalize(mat.uLightDir.xyz);
    vec3 V = normalize(mat.uCameraPos.xyz - vWorldPos);
    float diffuse = clamp(dot(N, L), 0.0, 1.0);
    float back = grassBacklight(V, L);
    vec3 ambient = mat.uAmbient.rgb;

    float rootTip = mix(0.55, 1.15, clamp(vBladeT, 0.0, 1.0));
    vec3 colour = base * rootTip * (ambient + mat.uLightColor.rgb * (0.35 + 0.65 * diffuse));
    colour += base * vec3(1.0, 0.85, 0.6) * (grassParams.shading.z * back * 0.35 * mat.uLightColor.rgb);
    colour = pow(max(colour, vec3(0.0)), vec3(1.0 / 2.2));

    // Far fade toward the supporting ground colour so grass merges without a sharp edge; the
    // ground colour is only evaluated once the fade has actually started (near blades keep full
    // detail and skip the extra gamma work).
    if (vDistanceFactor < 0.45) {
        vec3 ground = pow(max(groundAlbedo * (ambient + mat.uLightColor.rgb * 0.5), vec3(0.0)), vec3(1.0 / 2.2));
        colour = mix(ground, colour, smoothstep(0.0, 0.45, vDistanceFactor));
    }
    outColor = vec4(colour, 1.0);
}
