#version 450

layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;

layout(location = 3) in vec4 aModel0;
layout(location = 4) in vec4 aModel1;
layout(location = 5) in vec4 aModel2;
layout(location = 6) in vec4 aModel3;
layout(location = 7) in vec4 aNormal0;
layout(location = 8) in vec4 aNormal1;
layout(location = 9) in vec4 aNormal2;
layout(location = 10) in vec4 aData0; // x = origin X, y = origin Z, z = extent X, w = extent Z

layout(location = 0) out vec3 vWorldPos;
layout(location = 1) out vec3 vWorldNormal;
layout(location = 2) out vec2 vImportedUV;
layout(location = 3) out vec2 vSplatUV;
layout(location = 4) out vec2 vMetric;

layout(set = 1, binding = 0) uniform PerDraw {
    mat4 viewProj;
    vec4 cameraPos;
} perDraw;

void main() {
    mat4 model = mat4(aModel0, aModel1, aModel2, aModel3);
    mat3 normalMatrix = mat3(aNormal0.xyz, aNormal1.xyz, aNormal2.xyz);
    vec4 world = model * vec4(aPosition, 1.0);
    vWorldPos = world.xyz;
    vWorldNormal = normalMatrix * aNormal;
    vImportedUV = aUV;

    vec2 origin = aData0.xy;
    vec2 extent = max(aData0.zw, vec2(1e-6));
    vSplatUV = (aPosition.xz - origin) / extent;

    vec3 X = model[0].xyz;
    vec3 Z = model[2].xyz;
    vec3 u = X;
    float ul = length(u);
    if (ul < 1e-6) u = vec3(1.0, 0.0, 0.0); else u = u / ul;
    vec3 v = Z - dot(Z, u) * u;
    float vl = length(v);
    if (vl < 1e-6) {
        vec3 alt = cross(u, vec3(0.0, 1.0, 0.0));
        if (length(alt) < 1e-6) alt = cross(u, vec3(1.0, 0.0, 0.0));
        v = normalize(alt);
    } else {
        v = v / vl;
    }
    vec3 d = aPosition.x * X + aPosition.z * Z;
    vMetric = vec2(dot(d, u), dot(d, v));

    gl_Position = perDraw.viewProj * world;
}
