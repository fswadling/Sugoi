#version 450

layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;

// Per-instance transform rows from vertex slot 1 (InputRate.Instance), one Float4
// per row: four model rows then three normal-matrix rows. SDL_gpu / GLSL read the
// rows into mat columns; see docs/RENDERING_NOTES.md §7 for the no-transpose
// convention this preserves.
layout(location = 3) in vec4 aModel0;
layout(location = 4) in vec4 aModel1;
layout(location = 5) in vec4 aModel2;
layout(location = 6) in vec4 aModel3;
layout(location = 7) in vec4 aNormal0;
layout(location = 8) in vec4 aNormal1;
layout(location = 9) in vec4 aNormal2;

// Per-instance window fade parameters (spec 120), in pane-local coordinates.
layout(location = 10) in vec4 aFadeMin;   // xyz = local bounds min, w = enabled
layout(location = 11) in vec4 aFadeMax;   // xyz = local bounds max
layout(location = 12) in vec4 aFadeDir;   // xyz = pane-local inside direction

layout(location = 0) out vec3 vWorldPos;
layout(location = 1) out vec3 vWorldNormal;
layout(location = 2) out vec2 vUV;
layout(location = 3) out float vFade;

// Vertex-stage uniform slot 0 (set = 1 in SDL_gpu's convention). Shared by the
// whole static block; the per-instance data comes from the attributes above.
layout(set = 1, binding = 0) uniform PerDraw {
    mat4 viewProj;
    vec4 cameraPos;
} perDraw;

// 6 m (near authored appearance) to 7 m (fully opaque), smoothstep with zero
// slope at both ends. Inside the authored interior side always uses near opacity.
float computeFade(mat4 model, mat3 normalMatrix) {
    if (aFadeMin.w <= 0.5) return 0.0;

    vec3 localCenter = 0.5 * (aFadeMin.xyz + aFadeMax.xyz);
    vec3 localHalf = 0.5 * (aFadeMax.xyz - aFadeMin.xyz);
    vec3 centerW = (model * vec4(localCenter, 1.0)).xyz;

    vec3 insideW = normalMatrix * aFadeDir.xyz;
    float insideLen = length(insideW);
    if (insideLen <= 1e-6) return 0.0;
    insideW = insideW / insideLen;

    vec3 cam = perDraw.cameraPos.xyz;
    if (dot(cam - centerW, insideW) >= 0.0) return 0.0;

    // Closest point on the oriented local bounds box.
    vec3 d = cam - centerW;
    vec3 closest = centerW;
    vec3 ax = (model * vec4(localHalf.x, 0.0, 0.0, 0.0)).xyz;
    vec3 ay = (model * vec4(0.0, localHalf.y, 0.0, 0.0)).xyz;
    vec3 az = (model * vec4(0.0, 0.0, localHalf.z, 0.0)).xyz;
    float lx = length(ax);
    if (lx > 1e-6) { vec3 u = ax / lx; closest += u * clamp(dot(d, u), -lx, lx); }
    float ly = length(ay);
    if (ly > 1e-6) { vec3 u = ay / ly; closest += u * clamp(dot(d, u), -ly, ly); }
    float lz = length(az);
    if (lz > 1e-6) { vec3 u = az / lz; closest += u * clamp(dot(d, u), -lz, lz); }

    float dist = length(cam - closest);
    float t = clamp((dist - 6.0) / (7.0 - 6.0), 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

void main() {
    mat4 model = mat4(aModel0, aModel1, aModel2, aModel3);
    mat3 normalMatrix = mat3(aNormal0.xyz, aNormal1.xyz, aNormal2.xyz);
    vec4 world = model * vec4(aPosition, 1.0);
    vWorldPos = world.xyz;
    vWorldNormal = normalMatrix * aNormal;
    vUV = aUV;
    vFade = computeFade(model, normalMatrix);
    gl_Position = perDraw.viewProj * world;
}
