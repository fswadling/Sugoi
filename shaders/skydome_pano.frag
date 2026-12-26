#version 450

// The panoramic skydome fragment stage (spec 112): an equirectangular sky
// sampled by the camera-centred world direction. Shares skydome.vert.spv's
// sphere and rotation-only view-projection; no sun, gradient or lighting.

layout(location = 0) in vec3 vLocalPos;

layout(location = 0) out vec4 outColor;

// Fragment samplers are set = 2 in SDL_gpu's convention.
layout(set = 2, binding = 0) uniform sampler2D uPanorama;

// Fragment uniform slot 0 (set = 3 in SDL_gpu's convention).
layout(set = 3, binding = 0) uniform SkyPanoUniform {
    vec4 uTransform; // x = rotationRadians, y = brightness, z/w unused
} sky;

const float PI = 3.14159265358979323846;

void main() {
    vec3 d = normalize(vLocalPos);

    float lat = clamp(d.y, -1.0, 1.0);
    float v = 0.5 - asin(lat) / PI;

    // Positive rotation moves landmarks clockwise viewed from above: subtract
    // it from the longitude. At rotation 0 the image centre faces -Z.
    float lon = atan(d.x, -d.z) - sky.uTransform.x;
    // The poles have no horizontal direction; keep a deterministic longitude
    // so top and bottom remain distinct samples.
    if (length(d.xz) < 1e-6) {
        lon = -sky.uTransform.x;
    }
    float u = 0.5 + lon / (2.0 * PI);

    vec3 color = texture(uPanorama, vec2(u, clamp(v, 0.0, 1.0))).rgb * sky.uTransform.y;

    // Encode to gamma at the output, as every other scene shader does.
    outColor = vec4(pow(color, vec3(1.0 / 2.2)), 1.0);
}
