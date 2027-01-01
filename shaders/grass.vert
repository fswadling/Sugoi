#version 450

// Procedural grass blade vertex stage (spec 129/132). Vertex buffer slot 0 is the shared blade
// template (side = -1/1 across the blade, t = 0/1 along root to tip); slot 1 is the 16-byte root
// record (TriangleIndex, BaryU, BaryV, Priority). The descriptor storage buffer supplies the
// local clipped triangle; the vertex shader evaluates the 21 paint bindings at the undeformed root
// UV, slope/distance selection, blade geometry, LOD and zone wind, and carries the resolved
// shading controls to the fragment stage as a flat vector.

layout(location = 0) in vec2 aBlade;
layout(location = 1) in vec4 aRoot;

layout(location = 0) out vec3 vWorldPos;
layout(location = 1) out vec3 vShadeNormal;
layout(location = 2) out vec2 vImportedUV;
layout(location = 3) out vec2 vSplatUV;
layout(location = 4) out vec2 vMetric;
layout(location = 5) out float vBladeT;
layout(location = 6) out float vDistanceFactor;
layout(location = 7) out vec4 vCoverage;
layout(location = 8) out float vClump;
layout(location = 9) flat out vec4 vShading; // x root shade, y TipLighten, z Transmission, w DiffuseFloor

struct TriangleDescriptor {
    vec4 p0;
    vec4 p1;
    vec4 p2;
    vec4 normal;
    vec4 uv0;
    vec4 uv1;
    vec4 uv2;
};

// Vertex-stage resource layout (SDL_gpu SPIR-V convention): set 0 holds samplers first
// (binding 0), then storage buffers (binding 1); set 1 holds vertex uniforms. The paint sampler is
// a 2D array: layer zero is always the primary map, consumed extras follow in canonical order.
layout(set = 0, binding = 0) uniform sampler2DArray uPaintMaps;

layout(set = 0, binding = 1) readonly buffer TriangleBuffer {
    TriangleDescriptor triangles[];
};

layout(set = 1, binding = 0) uniform GrassDraw {
    mat4 model;
    mat4 normalMatrix;
    mat4 viewProj;
    vec4 cameraPosTime;
    // 21 binding descriptors in uniform order: x mode (0 constant, 1 painted), y packed
    // 4 * slice + channel (-1 missing coverage), z zero endpoint, w constant/full endpoint.
    vec4 densityBinding;
    vec4 heightBinding;
    vec4 widthBinding;
    vec4 curvatureBinding;
    vec4 variationBinding;
    vec4 windResponseBinding;
    vec4 maxSlopeBinding;
    vec4 clumpBrightnessBinding;
    vec4 clumpContrastBinding;
    vec4 colourGroupingBinding;
    vec4 colourPatchScaleBinding;
    vec4 rootShadeSparseBinding;
    vec4 rootShadeDenseBinding;
    vec4 tipLightenBinding;
    vec4 transmissionBinding;
    vec4 leafGainBinding;
    vec4 perBladeLeanBinding;
    vec4 curvatureLeanBinding;
    vec4 clumpLeanBinding;
    vec4 diffuseFloorBinding;
    vec4 slopeBiasBinding;
    vec4 wind;
    vec4 quality;
    vec4 mapFootprint;
    vec4 maxExtents;   // x paint flag, y constant slope cosine, z metric UV flag, w eligibility slice mask
    vec4 densityScale; // x = 1 / candidate density, y = 1 / MaxSupportedDensity, z appearance slice mask
} draw;

#include "common/grass.glsl"

// ── paint-array sampling ──

// Raw channel coverage of one paint-array slice at the clamped root UV; zero outside the paint
// footprint.
vec4 samplePaintSlice(vec2 uv, int slice) {
    vec2 clamped = clamp(uv, vec2(0.0), vec2(1.0));
    vec4 coverage = texture(uPaintMaps, vec3(clamped, float(slice)));
    coverage *= step(0.0, uv.x) * step(uv.x, 1.0) * step(0.0, uv.y) * step(uv.y, 1.0);
    return coverage;
}

// The CPU resolves which paint-array slices each stage needs into two uniform bitmasks
// (maxExtents.w eligibility, densityScale.z appearance), so every required slice is sampled once
// per vertex invocation into `samples[slice]` and bindings read it directly. Constants never
// sample and a missing slice (-1) returns the zero endpoint without reading the array. The
// evaluation is a macro rather than a function because an array parameter would be copied at each
// of the 21 call sites.
#define EVAL_GRASS_BINDING(binding) \
    (int((binding).x + 0.5) == 0 ? (binding).w : \
     ((binding).y < -0.5 ? (binding).z : \
      mix((binding).z, (binding).w, \
        clamp(((int((binding).y + 0.5) % 4) == 0 ? samples[int((binding).y + 0.5) / 4].r : \
               (int((binding).y + 0.5) % 4) == 1 ? samples[int((binding).y + 0.5) / 4].g : \
               (int((binding).y + 0.5) % 4) == 2 ? samples[int((binding).y + 0.5) / 4].b : \
               samples[int((binding).y + 0.5) / 4].a), 0.0, 1.0))))

void main() {
    int descriptorIndex = int(aRoot.x + 0.5);
    TriangleDescriptor tri = triangles[descriptorIndex];
    float b0 = clamp(aRoot.y, 0.0, 1.0);
    float b1 = clamp(aRoot.z, 0.0, 1.0);
    float b2 = max(0.0, 1.0 - b0 - b1);
    float priority = aRoot.w;

    vec3 localPos = tri.p0.xyz * b0 + tri.p1.xyz * b1 + tri.p2.xyz * b2;
    vec2 localUV = tri.uv0.xy * b0 + tri.uv1.xy * b1 + tri.uv2.xy * b2;
    vec4 world = draw.model * vec4(localPos, 1.0);
    vec3 worldNormal = normalize((draw.normalMatrix * vec4(tri.normal.xyz, 0.0)).xyz);

    vec2 origin = draw.mapFootprint.xy;
    vec2 extent = max(draw.mapFootprint.zw, vec2(1e-6));
    vec2 splatUV = (localPos.xz - origin) / extent;

    // Metric matches layered.vert: local XZ projected onto the model's transformed basis. Only
    // evaluated when the layered material needs metric-space UVs (project base or enabled layers).
    vec2 metric = vec2(0.0);
    if (draw.maxExtents.z > 0.5) {
        vec3 X = draw.model[0].xyz;
        vec3 Z = draw.model[2].xyz;
        vec3 u = X;
        float ul = length(u);
        u = ul < 1e-6 ? vec3(1.0, 0.0, 0.0) : u / ul;
        vec3 v = Z - dot(Z, u) * u;
        float vl = length(v);
        if (vl < 1e-6) {
            vec3 alt = cross(u, vec3(0.0, 1.0, 0.0));
            if (length(alt) < 1e-6) alt = cross(u, vec3(1.0, 0.0, 0.0));
            v = normalize(alt);
        } else {
            v = v / vl;
        }
        vec3 d = localPos.x * X + localPos.z * Z;
        metric = vec2(dot(d, u), dot(d, v));
    }

    // ── root controls and eligibility ──
    // Density and the maximum slope decide eligibility, so both are resolved at the undeformed root
    // UV before rejection. The eligibility mask carries the primary layer (when the paint flag is
    // set: its coverage also reaches the fragment stage for the ground albedo and the far fade) and
    // the slices the two rejection controls read; nothing else is sampled for a rejected blade.
    vec4 samples[24];
    uint remaining = uint(draw.maxExtents.w + 0.5);
    while (remaining != 0u) {
        int slice = findLSB(remaining);
        samples[slice] = samplePaintSlice(splatUV, slice);
        remaining &= remaining - 1u;
    }
    vec4 coverage = draw.maxExtents.x > 0.5 ? samples[0] : vec4(0.0);
    float density = EVAL_GRASS_BINDING(draw.densityBinding);

    // Slope eligibility (draw-time from the transformed normal): upward faces only. A constant limit
    // reuses the precomputed cos(limit + 0.01 degrees) in maxExtents.y; a painted limit interpolates
    // degrees at the root and converts them, so it never rejects on the constant cutoff.
    float maxSlopeCosine = draw.maxExtents.y;
    if (int(draw.maxSlopeBinding.x + 0.5) == 1) {
        maxSlopeCosine = cos(radians(EVAL_GRASS_BINDING(draw.maxSlopeBinding) + 0.01));
    }
    bool eligible = worldNormal.y > 0.0 && worldNormal.y >= maxSlopeCosine;

    vec3 cameraPos = draw.cameraPosTime.xyz;
    float windTime = draw.cameraPosTime.w;
    float distanceToCamera = distance(cameraPos, world.xyz);
    float distanceFactor = clamp(1.0 - smoothstep(draw.quality.x, draw.quality.y, distanceToCamera), 0.0, 1.0);
    float threshold = clamp(density * draw.densityScale.x, 0.0, 1.0) * draw.quality.z * distanceFactor;
    bool selected = priority < threshold;

    if (!eligible || !selected) {
        vWorldPos = vec3(0.0);
        vShadeNormal = vec3(0.0, 1.0, 0.0);
        vImportedUV = vec2(0.0);
        vSplatUV = splatUV;
        vMetric = metric;
        vBladeT = 0.0;
        vDistanceFactor = 0.0;
        vCoverage = coverage;
        vClump = 1.0;
        vShading = vec4(0.0, 1.0, 0.0, 0.0);
        gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
        return;
    }

    // ── selected-blade controls ──
    // Only surviving blades sample the appearance-only slices (slices shared with eligibility are
    // already in `samples`), then resolve their controls at the same root UV; constants never
    // sample.
    remaining = uint(draw.densityScale.z + 0.5);
    while (remaining != 0u) {
        int slice = findLSB(remaining);
        samples[slice] = samplePaintSlice(splatUV, slice);
        remaining &= remaining - 1u;
    }
    float height = EVAL_GRASS_BINDING(draw.heightBinding);
    float width = EVAL_GRASS_BINDING(draw.widthBinding);
    float curvature = EVAL_GRASS_BINDING(draw.curvatureBinding);
    float variation = EVAL_GRASS_BINDING(draw.variationBinding);
    float windResponse = EVAL_GRASS_BINDING(draw.windResponseBinding);
    float clumpBrightness = EVAL_GRASS_BINDING(draw.clumpBrightnessBinding);
    float clumpContrast = EVAL_GRASS_BINDING(draw.clumpContrastBinding);
    float colourGrouping = EVAL_GRASS_BINDING(draw.colourGroupingBinding);
    float colourPatchScale = EVAL_GRASS_BINDING(draw.colourPatchScaleBinding);
    float rootShadeSparse = EVAL_GRASS_BINDING(draw.rootShadeSparseBinding);
    float rootShadeDense = EVAL_GRASS_BINDING(draw.rootShadeDenseBinding);
    float tipLighten = EVAL_GRASS_BINDING(draw.tipLightenBinding);
    float transmission = EVAL_GRASS_BINDING(draw.transmissionBinding);
    float leafGain = EVAL_GRASS_BINDING(draw.leafGainBinding);
    float perBladeLean = EVAL_GRASS_BINDING(draw.perBladeLeanBinding);
    float curvatureLean = EVAL_GRASS_BINDING(draw.curvatureLeanBinding);
    float clumpLean = EVAL_GRASS_BINDING(draw.clumpLeanBinding);
    float diffuseFloor = EVAL_GRASS_BINDING(draw.diffuseFloorBinding);
    float slopeBias = EVAL_GRASS_BINDING(draw.slopeBiasBinding);
    // Density-mixed root shade: sparse at low density, dense where blades crowd.
    float densityFactor = clamp(density * draw.densityScale.y, 0.0, 1.0);
    float rootShade = mix(rootShadeSparse, rootShadeDense, densityFactor);

    // ── blade shape ──

    // Deterministic per-blade variation from the root identity, blended with the shared low-frequency
    // clump field so neighbours vary as coherent groups; variation = 0 leaves nominal shape.
    float identity = grassHash(localPos * 91.7 + vec3(priority * 37.0, float(descriptorIndex) * 13.0, 0.0));
    float identity2 = grassHash(localPos * 53.3 + vec3(priority * 11.0, float(descriptorIndex) * 7.0, 3.0));
    // Placement-relative clump coordinates so the pattern travels with the surface; wind stays world-space.
    float clump = grassClump(localPos.xz);
    float colourField = grassColourClump(localPos.xz, colourPatchScale);
    float colourClump = mix(clump, colourField, colourGrouping);
    float clumpHeight = mix(identity, clump, 0.65);
    float clumpWidth = mix(identity2, clump, 0.65);
    float heightScale = mix(1.0, 0.6 + clumpHeight * 0.8, variation);
    float widthScale = mix(1.0, 0.7 + clumpWidth * 0.6, variation);
    float yaw = mix(0.0, mix(identity, clump, 0.5) * 6.2831853, variation);
    float tilt = mix(0.0, (clumpWidth - 0.5) * 0.7, variation);

    float bladeHeight = height * heightScale;
    float bladeWidth = width * widthScale;
    // Continuous LOD: compensate apparent coverage while thinning and shrink at the far end.
    float thinning = clamp(1.0 / sqrt(max(distanceFactor, 1e-4)), 1.0, 3.0);
    bladeWidth *= thinning;
    bladeHeight *= mix(0.45, 1.0, distanceFactor);

    vec3 restDir = grassRestDirection(worldNormal);
    vec3 side = normalize(cross(restDir, vec3(cos(yaw), 0.0, sin(yaw)) + vec3(0.0, 1e-4, 0.0)));
    vec3 forward = normalize(cross(side, restDir) + restDir * tilt);

    float t = clamp(aBlade.y, 0.0, 1.0);
    float sideSign = aBlade.x;

    // Curvature bends the spine progressively toward the tip; zero curvature is straight.
    vec3 curveOffset = forward * (curvature * bladeHeight * 0.45 * t * t);

    // Zone wind: shared world-space gusts, rooted displacement (zero at the root), scaled by zone
    // strength and per-root response; zero strength or response stops all motion.
    vec2 windDirection = normalize(draw.wind.xy + vec2(1e-6));
    float strength = max(0.0, draw.wind.w);
    float gust = grassGust(world.xz, windDirection, draw.wind.z, windTime, 0.0);
    float localFlutter = sin(windTime * 7.0 + identity * 6.2831853);
    vec3 windVec = vec3(windDirection.x, 0.0, windDirection.y);
    vec2 secondaryPos = world.xz * 0.42 - windDirection * (windTime * (0.8 + draw.wind.z * 0.2)) + vec2(11.3, 7.7);
    float secondary = grassValueNoise(secondaryPos, 41.0) * 2.0 - 1.0;
    float bend = (0.22 * gust + 0.06 * secondary) * bladeHeight * strength * windResponse;
    vec3 windOffset = windVec * (bend * t * t);
    vec3 flutter = windVec * (0.02 * bladeHeight * localFlutter * strength * windResponse * t * t * t);

    float taper = 1.0 - 0.85 * t;
    vec3 bladePos = world.xyz
        + restDir * (bladeHeight * t)
        + curveOffset
        + side * (bladeWidth * 0.5 * sideSign * taper)
        + windOffset
        + flutter;

    // Geometry-coherent lighting normal (spec 130): static lean follows the clump/rest/curvature
    // orientation of the blade geometry; the wind term is the world-space gust bend.
    vec3 windLean = vec3(windDirection.x, 0.0, windDirection.y) * (bend / max(bladeHeight, 1e-4));
    vec4 leanParams = vec4(curvatureLean, clumpLean, leafGain, perBladeLean);
    vec3 shadeNormal = grassLightingNormal(worldNormal, restDir, clump, identity, identity2,
        variation, curvature, leanParams, slopeBias, windLean);

    vWorldPos = bladePos;
    vShadeNormal = shadeNormal;
    vImportedUV = localUV;
    vSplatUV = splatUV;
    vMetric = metric;
    vBladeT = t;
    vDistanceFactor = distanceFactor;
    vCoverage = coverage;
    // Colour contrast is centred on the noise midpoint and independent of blade variation, so average
    // brightness and contrast are adjusted without touching the blade shapes. The density-mixed root
    // shade and the remaining shading controls travel flat to the fragment stage; no grass control
    // map is sampled per fragment.
    vClump = clumpBrightness + clumpContrast * (colourClump - 0.5);
    vShading = vec4(rootShade, tipLighten, transmission, diffuseFloor);
    gl_Position = draw.viewProj * vec4(bladePos, 1.0);
}

