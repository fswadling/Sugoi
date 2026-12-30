#version 450

layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;

// Per-instance transform rows from vertex slot 1 (InputRate.Instance).
layout(location = 3) in vec4 aModel0;
layout(location = 4) in vec4 aModel1;
layout(location = 5) in vec4 aModel2;
layout(location = 6) in vec4 aModel3;
layout(location = 7) in vec4 aNormal0;
layout(location = 8) in vec4 aNormal1;
layout(location = 9) in vec4 aNormal2;

// Per-instance window fade parameters (spec 123), in placement-local coordinates.
layout(location = 10) in vec4 aFadeMin;   // xyz = local bounds min, w = enabled
layout(location = 11) in vec4 aFadeMax;   // xyz = local bounds max
layout(location = 12) in vec4 aFadeDir;   // xyz = local inside direction

layout(location = 0) out vec3 vWorldPos;
layout(location = 1) out vec3 vWorldNormal;
layout(location = 2) out vec2 vUV;
layout(location = 3) out float vFade;

layout(set = 1, binding = 0) uniform PerDraw {
    mat4 viewProj;
    vec4 cameraPos;
} perDraw;

#define WINDOW_VERTEX
#include "common/window.glsl"

void main() {
    mat4 model = mat4(aModel0, aModel1, aModel2, aModel3);
    mat3 normalMatrix = mat3(aNormal0.xyz, aNormal1.xyz, aNormal2.xyz);
    vec4 world = model * vec4(aPosition, 1.0);
    vWorldPos = world.xyz;
    vWorldNormal = normalMatrix * aNormal;
    vUV = aUV;
    vFade = computeWindowFade(model, normalMatrix);
    gl_Position = perDraw.viewProj * world;
}
