#ifndef CEL_COMMON_GLSL
#define CEL_COMMON_GLSL

// Shared cel body lighting (spec 123): the wrapped half-Lambert band ramp and the additive
// light colour. Actor face adjustments and the static-vs-actor cutout rules stay in their callers.

const float CEL_RAMP_THRESHOLD = 0.5;
const float CEL_RAMP_SOFTNESS = 0.05;

float celBand(vec3 N, vec3 L) {
    return smoothstep(CEL_RAMP_THRESHOLD - CEL_RAMP_SOFTNESS,
                      CEL_RAMP_THRESHOLD + CEL_RAMP_SOFTNESS,
                      dot(normalize(N), normalize(L)) * 0.5 + 0.5);
}

vec3 celLight(vec3 albedo, vec3 ambient, vec3 lightColor, float band) {
    return albedo * (ambient + lightColor * band);
}

#endif
