#ifndef TEXTURE_MATERIAL_GLSL
#define TEXTURE_MATERIAL_GLSL

// Shared texture-surface material block and sampling (spec 126). Define TEXTURE_CEL before including
// to omit the PBR-only roughness/metallic samplers.

layout(set = 3, binding = 0) uniform TextureMaterialUniform {
    vec4 uMode;       // x = normal mode (0/1/2), y = hasEmissive, z = hasRoughness, w = hasMetallic
    vec4 uPad0;
    vec4 uPad1;
    vec4 uPad2;
    vec4 uLightDir;
    vec4 uLightColor;
    vec4 uAmbient;
    vec4 uCameraPos;
} mat;

layout(set = 2, binding = 0) uniform sampler2D uAlbedoMap;
layout(set = 2, binding = 1) uniform sampler2D uNormalMap;
layout(set = 2, binding = 2) uniform sampler2D uEmissiveMap;
#ifndef TEXTURE_CEL
layout(set = 2, binding = 3) uniform sampler2D uRoughnessMap;
layout(set = 2, binding = 4) uniform sampler2D uMetallicMap;
#endif

vec3 textureAlbedo(vec2 uv) {
    return texture(uAlbedoMap, uv).rgb;
}

vec3 textureEmissive(vec2 uv) {
    return mat.uMode.y > 0.5 ? texture(uEmissiveMap, uv).rgb : vec3(0.0);
}

#ifndef TEXTURE_CEL
float textureRoughness(vec2 uv) {
    return mat.uMode.z > 0.5 ? clamp(texture(uRoughnessMap, uv).r, 0.05, 1.0) : 0.8;
}

float textureMetallic(vec2 uv) {
    return mat.uMode.w > 0.5 ? clamp(texture(uMetallicMap, uv).r, 0.0, 1.0) : 0.0;
}
#endif

vec3 textureNormal(vec3 worldPos, vec3 worldNormal, vec2 uv) {
    vec3 N = normalize(worldNormal);
    if (mat.uMode.x < 0.5) return N;

    vec3 tn;
    if (mat.uMode.x > 1.5) {
        vec2 xy = texture(uNormalMap, uv).rg * 2.0 - 1.0;
        tn = vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy))));
    } else {
        tn = texture(uNormalMap, uv).rgb * 2.0 - 1.0;
    }

    vec3 dp1 = dFdx(worldPos);
    vec3 dp2 = dFdy(worldPos);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);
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

#endif
