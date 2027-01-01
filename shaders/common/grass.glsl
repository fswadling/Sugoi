#ifndef GRASS_GLSL
#define GRASS_GLSL

// Shared grass vertex/fragment helpers (spec 129): binding evaluation, blade orientation,
// deterministic variation and the world-space zone wind gust field.

struct GrassBinding {
    vec4 value; // x mode (0 constant, 1 painted), y channel index, z zero, w constant/full
};

float grassChannel(vec4 coverage, int channel) {
    return clamp(channel == 0 ? coverage.r :
                 channel == 1 ? coverage.g :
                 channel == 2 ? coverage.b : coverage.a, 0.0, 1.0);
}

float evalGrassBinding(vec4 binding, vec4 coverage) {
    int mode = int(binding.x + 0.5);
    if (mode == 0) return binding.w;
    return mix(binding.z, binding.w, grassChannel(coverage, int(binding.y + 0.5)));
}

float grassHash(vec3 p) {
    vec3 q = fract(p * vec3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yxz + 33.33);
    return fract((q.x + q.y) * q.z);
}

vec3 grassRestDirection(vec3 worldNormal) {
    vec3 up = vec3(0.0, 1.0, 0.0);
    vec3 direction = up + 0.35 * (worldNormal - up);
    float lengthSquared = dot(direction, direction);
    return lengthSquared <= 1e-12 ? up : direction * inversesqrt(lengthSquared);
}

// Deterministic world-space gust field: broad travelling waves plus smaller local movement.
float grassGust(vec2 worldXZ, vec2 direction, float speed, float time, float offset) {
    // The spatial frequency scales both terms so the wave travels at `speed` metres per second.
    float phase = (dot(worldXZ, direction) - speed * time) * 0.16 + offset;
    float broad = 0.55 + 0.45 * sin(phase);
    float local = 0.55 + 0.45 * sin(worldXZ.x * 1.7 + worldXZ.y * 1.3 + time * (1.4 + speed * 0.25) + offset * 2.0);
    return broad * 0.72 + local * 0.28;
}

// Low-frequency world-space clump field (0..1): neighbouring roots share the same value, so
// variation groups into coherent clumps instead of uncorrelated per-blade noise (FR-005).
float grassClump(vec2 worldXZ) {
    float a = sin(worldXZ.x * 2.1 + 1.7 * sin(worldXZ.y * 1.9));
    float b = sin(worldXZ.y * 2.7 + 1.9 * sin(worldXZ.x * 1.3 + 0.7));
    return 0.5 + 0.5 * (0.6 * a + 0.4 * b);
}

// Warm transmission seen through the blades when the view ray points toward the sun; independent
// of the supporting normal, which stays in charge of the coherent diffuse term.
float grassBacklight(vec3 viewToCamera, vec3 lightDirection) {
    float toward = clamp(dot(-viewToCamera, lightDirection), 0.0, 1.0);
    return toward * toward;
}

// Geometry-coherent blade lighting vector (spec 130): the static lean follows the same
// placement-relative clump yaw/tilt and curvature orientation the geometry uses (mean identity),
// and the wind term carries the world-space gust bend. SlopeBias strengthens the supporting
// normal on slopes; level ground has zero horizontal supporting component so its bias is 1.
vec3 grassLightingVector(
    vec3 worldNormal,
    vec3 restDir,
    float clump,
    float identity,
    float identity2,
    float variation,
    float curvature,
    vec4 leanParams, // x CurvatureLean, y ClumpLean, z LeafGain, w PerBladeLean
    float slopeBias,
    vec3 windLean) {
    float clumpYaw = variation * (0.25 + 0.5 * clump) * 6.2831853;
    float clumpWidth = 0.5 + 0.65 * (clump - 0.5);
    float clumpTilt = variation * (clumpWidth - 0.5) * 0.7;
    vec3 yawDir = vec3(cos(clumpYaw), 1e-4, sin(clumpYaw));
    vec3 side = normalize(cross(restDir, yawDir));
    vec3 forward = normalize(cross(side, restDir) + restDir * clumpTilt);
    vec3 horizontal = vec3(forward.x, 0.0, forward.z);
    float horizontalScale = length(horizontal);
    vec3 leanDir = horizontalScale > 1e-4 ? horizontal / horizontalScale : vec3(0.0, 0.0, 1.0);
    float leanMagnitude = curvature * leanParams.x + variation * (0.55 + 0.35 * clump) * leanParams.y;
    vec3 lean = leanDir * (leanMagnitude * horizontalScale * leanParams.z);
    lean += vec3(identity2 - 0.5, 0.0, identity - 0.5) * (leanParams.w * variation);
    lean += windLean;
    float supportBias = 1.0 + slopeBias * length(worldNormal.xz);
    return worldNormal * supportBias + lean;
}

vec3 grassLightingNormal(
    vec3 worldNormal,
    vec3 restDir,
    float clump,
    float identity,
    float identity2,
    float variation,
    float curvature,
    vec4 leanParams,
    float slopeBias,
    vec3 windLean) {
    return normalize(grassLightingVector(worldNormal, restDir, clump, identity, identity2,
        variation, curvature, leanParams, slopeBias, windLean));
}

// Softened cel grass bands (spec 130): distinct 0.45 / 0.70 / 1.00 levels with smoothstep edges.
float grassCelBand(float ndl, vec4 banding) {
    float n = clamp(ndl, 0.0, 1.0);
    float w = banding.z;
    return 0.45
        + 0.25 * smoothstep(banding.x - w, banding.x + w, n)
        + 0.30 * smoothstep(banding.y - w, banding.y + w, n);
}

#endif
