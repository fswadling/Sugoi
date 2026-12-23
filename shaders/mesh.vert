#version 450

const int BONES_MAX = 205;
const int BONES_INFLUENCE_MAX = 4;
const int MORPHS_MAX = 128;

layout(location = 0) in vec3  aPosition;
layout(location = 1) in vec3  aNormal;
layout(location = 2) in vec2  aUV;
layout(location = 3) in uvec4 aBoneIds;
layout(location = 4) in vec4  aBoneWeights;
// The outline's averaged extrusion direction (spec 041): the per-vertex normal averaged across
// coincident vertices, so the hull does not gap at the model's hard edges.
layout(location = 5) in vec3  aSmoothNormal;

layout(location = 0) out vec3 vWorldPos;
layout(location = 1) out vec3 vWorldNormal;
layout(location = 2) out vec2 vUV;

// Vertex-stage uniform slot 0 (set = 1 in SDL_gpu's convention).
layout(set = 1, binding = 0) uniform PerDraw {
    mat4 viewProj;
    mat4 model;
    mat4 normalMatrix;
} perDraw;

// Vertex-stage uniform slot 1 (spec 107): 128 physical weight lanes followed by uvec4 metadata
// (count, activity, sparse entry base B in words, zero) — 528 bytes total.
layout(set = 1, binding = 1) uniform MorphWeights {
    vec4 weights[32];
    uvec4 metadata;
} morphWeights;

// Vertex-stage uniform slot 2 (set = 1 in SDL_gpu's convention): the outline extrusion, pushed per
// pass. x = world-space width (0 = no offset), yzw unused.
layout(set = 1, binding = 2) uniform OutlineParams {
    vec4 uOutline;
} outline;

// Vertex-stage storage buffer slot 0 (set = 0 in SDL_gpu's convention).
layout(set = 0, binding = 0) readonly buffer Bones {
    mat4 bones[];
} bone;

// Vertex-stage storage buffer slot 1 (spec 107): V+1 offsets counting entries relative to B,
// padded to B = 4 * ceil((V+1)/4) words, then 8-word records (control index, three position
// float bits, three normal float bits, zero padding). Record i is at B + 8i.
layout(set = 0, binding = 1) readonly buffer Morphs {
    uint morphData[];
} morph;

void main() {
    // Displace by this vertex's sparse morph records before the bones pose it.
    vec3 position = aPosition;
    vec3 normal = aNormal;
    vec3 smoothNormal = aSmoothNormal;
    uint count = min(morphWeights.metadata.x, uint(MORPHS_MAX));
    uint activity = morphWeights.metadata.y;
    uint base = morphWeights.metadata.z;
    if (activity != 0u && count > 0u) {
        uint v = uint(gl_VertexIndex);
        uint start = morph.morphData[v];
        uint finish = morph.morphData[v + 1u];
        for (uint i = start; i < finish; ++i) {
            uint w = base + 8u * i;
            uint control = morph.morphData[w];
            float weight = morphWeights.weights[control / 4u][control % 4u];
            vec3 dp = vec3(uintBitsToFloat(morph.morphData[w + 1u]),
                           uintBitsToFloat(morph.morphData[w + 2u]),
                           uintBitsToFloat(morph.morphData[w + 3u]));
            vec3 dn = vec3(uintBitsToFloat(morph.morphData[w + 4u]),
                           uintBitsToFloat(morph.morphData[w + 5u]),
                           uintBitsToFloat(morph.morphData[w + 6u]));
            position += dp * weight;
            normal += dn * weight;
            smoothNormal += dn * weight;
        }
    }

    mat4 boneBlended = mat4(0.0);
    for (int i = 0; i < BONES_INFLUENCE_MAX; ++i) {
        int boneId = min(int(aBoneIds[i]), BONES_MAX - 1);
        boneBlended += bone.bones[boneId] * aBoneWeights[i];
    }

    mat4 modelBone = perDraw.model * boneBlended;
    vec4 world = modelBone * vec4(position, 1.0);
    vWorldPos = world.xyz;
    // Inverse-transpose of the model transform for non-uniform scale, composed
    // with the (rigid) bone rotation. Bones are rotation+translation, so their
    // inverse-transpose is the rotation itself.
    vWorldNormal = mat3(perDraw.normalMatrix) * mat3(boneBlended) * normal;
    vUV = aUV;
    vec4 clip = perDraw.viewProj * world;

    // The outline hull (spec 041): a fixed world-space shell, so it shrinks with distance exactly like
    // the actor (perspective) — a physical ink line, not a constant-pixel overlay. The cel surface
    // pushes width 0, so this is inert for it.
    if (outline.uOutline.x > 0.0) {
        vec3 worldDir = normalize(mat3(perDraw.normalMatrix) * mat3(boneBlended) * smoothNormal);
        world.xyz += worldDir * outline.uOutline.x;
        clip = perDraw.viewProj * world;
    }

    gl_Position = clip;
}
