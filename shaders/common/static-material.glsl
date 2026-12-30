#ifndef STATIC_MATERIAL_GLSL
#define STATIC_MATERIAL_GLSL

// Shared static material block and sampling (spec 123). Define WINDOW_SURFACE before including
// to append the finish vector at offset 128; define CEL_SURFACE to declare only the albedo
// sampler and omit the PBR map samplers.

layout(set = 3, binding = 0) uniform MaterialUniform {
    vec4 uBaseColor;    // rgb + alpha
    vec4 uFactors;      // x = metallic, y = roughness, z = alpha cutoff, w = alpha mode (0 opaque, 1 mask, 2 blend)
    vec4 uEmissive;     // rgb emissive
    vec4 uFlags;        // x = hasAlbedo, y = normal mode (0 none, 1 full RGB, 2 BC5 two-component), z = hasMetallicRoughness, w = hasEmissive
    vec4 uLightDir;     // xyz toward the sun
    vec4 uLightColor;   // xyz
    vec4 uAmbient;      // xyz
    vec4 uCameraPos;    // xyz
#ifdef WINDOW_SURFACE
    vec4 uPaneFinish;   // linear RGB and roughness at full fade, w < 0 disables the override
#endif
} mat;

layout(set = 2, binding = 0) uniform sampler2D uAlbedoMap;
#ifndef CEL_SURFACE
layout(set = 2, binding = 1) uniform sampler2D uNormalMap;
layout(set = 2, binding = 2) uniform sampler2D uMetallicRoughnessMap;
layout(set = 2, binding = 3) uniform sampler2D uEmissiveMap;
#endif

vec4 sampleAlbedo(vec2 uv) {
    return mat.uFlags.x > 0.5 ? texture(uAlbedoMap, uv) : vec4(1.0);
}

float sampledAlpha(vec4 sampled) {
    return sampled.a * mat.uBaseColor.a;
}

void alphaCutout(float alphaMode, float alpha) {
    if (alphaMode > 0.5 && alphaMode < 1.5 && alpha < mat.uFactors.z) discard;
}

vec3 albedoColor(vec4 sampled) {
    return sampled.rgb * mat.uBaseColor.rgb;
}

#ifndef CEL_SURFACE
float surfaceRoughness(vec2 uv) {
    return clamp(mat.uFactors.y * (mat.uFlags.z > 0.5 ? texture(uMetallicRoughnessMap, uv).g : 1.0), 0.05, 1.0);
}

float surfaceMetallic(vec2 uv) {
    return mat.uFactors.x * (mat.uFlags.z > 0.5 ? texture(uMetallicRoughnessMap, uv).b : 1.0);
}

vec3 surfaceEmissive(vec2 uv) {
    return mat.uFlags.w > 0.5
        ? texture(uEmissiveMap, uv).rgb * mat.uEmissive.rgb
        : mat.uEmissive.rgb;
}

vec3 surfaceNormal(vec3 worldPos, vec3 worldNormal, vec2 uv) {
    vec3 N = normalize(worldNormal);
    if (mat.uFlags.y <= 0.5) return N;

    // Derivative-based tangent frame (assets carry no TANGENT attribute).
    vec3 tn;
    if (mat.uFlags.y > 1.5) {
        // BC5 stores R/G only; reconstruct the tangent-space Z component.
        vec2 xy = texture(uNormalMap, uv).rg * 2.0 - 1.0;
        tn = vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy))));
    } else {
        tn = texture(uNormalMap, uv).rgb * 2.0 - 1.0;
    }
    vec3 dp1 = dFdx(worldPos);
    vec3 dp2 = dFdy(worldPos);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);
    vec3 T = normalize(dp1 * duv2.y - dp2 * duv1.y);
    vec3 B = normalize(dp2 * duv1.x - dp1 * duv2.x);
    T = normalize(T - N * dot(N, T));
    B = cross(N, T);
    return normalize(T * tn.x + B * tn.y + N * tn.z);
}
#endif

#endif
