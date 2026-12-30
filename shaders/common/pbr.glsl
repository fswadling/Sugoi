#ifndef PBR_GLSL
#define PBR_GLSL

// Shared GGX PBR lighting (spec 123): the functions and final direct/ambient/emissive sum from
// the original static PBR shader, evaluated once in linear space before the caller's output
// conversion.

const float PI = 3.14159265359;

float D_GGX(float NdotH, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float d = NdotH * NdotH * (a2 - 1.0) + 1.0;
    return a2 / (PI * d * d);
}

vec3 F_Schlick(float VdotH, vec3 F0) {
    return F0 + (1.0 - F0) * pow(1.0 - VdotH, 5.0);
}

float G_Smith(float NdotV, float NdotL, float roughness) {
    float k = (roughness + 1.0) * (roughness + 1.0) / 8.0;
    float g1 = NdotV / (NdotV * (1.0 - k) + k);
    float g2 = NdotL / (NdotL * (1.0 - k) + k);
    return g1 * g2;
}

vec3 pbrLighting(vec3 albedo, vec3 N, float roughness, float metallic, vec3 emissive, vec3 worldPos) {
    vec3 V = normalize(mat.uCameraPos.xyz - worldPos);
    vec3 L = normalize(mat.uLightDir.xyz);
    vec3 H = normalize(V + L);

    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    float NdotH = max(dot(N, H), 0.0);
    float VdotH = max(dot(V, H), 0.0);

    vec3 F0 = mix(vec3(0.04), albedo, metallic);
    vec3 F = F_Schlick(VdotH, F0);
    float D = D_GGX(NdotH, roughness);
    float G = G_Smith(NdotV, NdotL, roughness);
    vec3 specular = (D * F * G) / max(4.0 * NdotV * NdotL, 1e-4);

    vec3 kd = (1.0 - F) * (1.0 - metallic);
    vec3 direct = (kd * albedo / PI + specular) * mat.uLightColor.rgb * NdotL;
    vec3 ambient = albedo * mat.uAmbient.rgb;
    return direct + ambient + emissive;
}

#endif
