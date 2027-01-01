#version 450

// Grass fragment stage (spec 129/130), PBR layered ground binding (11 samplers). Follows the
// ground's blended albedo at the root, applies density-driven root/tip shading and a softened
// directional response to the geometry-coherent lighting normal, adds tip-weighted warm
// transmission that is the only view-dependent term, and fades into the ground at long range.

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vShadeNormal;
layout(location = 2) in vec2 vImportedUV;
layout(location = 3) in vec2 vSplatUV;
layout(location = 4) in vec2 vMetric;
layout(location = 5) in float vBladeT;
layout(location = 6) in float vDistanceFactor;
layout(location = 7) in vec4 vCoverage;
layout(location = 8) in float vClump;
layout(location = 9) in float vDensity;

layout(location = 0) out vec4 outColor;

// Uniform blocks are declared in binding order: SDL_gpu maps binding 0 to uniform slot 0 and
// binding 1 to slot 1, so the layered material precedes the grass parameters.
#include "common/layered-material.glsl"
#include "common/pbr.glsl"
#include "common/grass.glsl"

layout(set = 3, binding = 1) uniform GrassFragment {
    vec4 colourMode; // x mode: 0 surface, 1 tinted, 2 custom
    vec4 tint;
    vec4 custom;
    vec4 shading;    // x root sparse, y root dense, z transmission, w tip lighten
    vec4 banding;    // x band low, y band high, z band softness, w diffuse floor
    vec4 warmTint;   // rgb backlight transmission colour
} grassParams;

void main() {
    // Coverage is a per-root value already evaluated in the vertex stage; every blade vertex
    // shares the same root, so the interpolated vCoverage equals a fresh splat sample.
    vec4 coverage = vCoverage;
    vec3 groundAlbedo = layeredGroundAlbedo(vImportedUV, vMetric, coverage);
    int mode = int(grassParams.colourMode.x + 0.5);
    vec3 base = mode == 2 ? grassParams.custom.rgb : (mode == 1 ? groundAlbedo * grassParams.tint.rgb : groundAlbedo);
    base *= vClump;

    vec3 N = normalize(vShadeNormal);
    vec3 L = normalize(mat.uLightDir.xyz);
    vec3 V = normalize(mat.uCameraPos.xyz - vWorldPos);
    float ndl = clamp(dot(N, L), 0.0, 1.0);
    float diffuse = grassParams.banding.w + (1.0 - grassParams.banding.w) * ndl;

    float t = clamp(vBladeT, 0.0, 1.0);
    float rootShade = mix(grassParams.shading.x, grassParams.shading.y, clamp(vDensity, 0.0, 1.0));
    float shadeFactor = mix(rootShade, grassParams.shading.w, t);

    // Warm transmission is the only view-dependent term and is weighted toward backlit blades.
    float toward = clamp(dot(-V, L), 0.0, 1.0);
    float transmission = grassParams.shading.z * toward * toward * t * t * (2.0 - ndl);
    vec3 warm = grassParams.warmTint.rgb;
    // The layered PBR ground divides its direct light by PI (pbrLighting); scaling the grass sun
    // term the same way makes blades at nominal shading as bright as the ground they grow from.
    vec3 light = mat.uAmbient.rgb + mat.uLightColor.rgb * (diffuse + warm * transmission) / PI;
    vec3 colour = base * shadeFactor * light;
    colour = pow(max(colour, vec3(0.0)), vec3(1.0 / 2.2));

    // Far fade toward the supporting ground colour so grass merges without a sharp edge; the
    // ground colour is only evaluated once the fade has actually started (near blades keep full
    // detail and skip the extra gamma work).
    if (vDistanceFactor < 0.45) {
        vec3 ground = pow(max(groundAlbedo * (mat.uAmbient.rgb + mat.uLightColor.rgb * 0.5), vec3(0.0)), vec3(1.0 / 2.2));
        colour = mix(ground, colour, smoothstep(0.0, 0.45, vDistanceFactor));
    }
    outColor = vec4(colour, 1.0);
}
