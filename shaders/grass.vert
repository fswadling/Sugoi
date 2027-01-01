#version 450

// Procedural grass blade vertex stage (spec 129). Vertex buffer slot 0 is the shared blade
// template (side = -1/1 across the blade, t = 0/1 along root to tip); slot 1 is the 16-byte root
// record (TriangleIndex, BaryU, BaryV, Priority). The descriptor storage buffer supplies the
// local clipped triangle; the vertex shader evaluates paint bindings, slope/distance selection,
// blade geometry, LOD and zone wind.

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
layout(location = 9) out float vDensity;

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
// (binding 0), then storage buffers (binding 1); set 1 holds vertex uniforms.
layout(set = 0, binding = 0) uniform sampler2D uPaintMap;

layout(set = 0, binding = 1) readonly buffer TriangleBuffer {
    TriangleDescriptor triangles[];
};

layout(set = 1, binding = 0) uniform GrassDraw {
    mat4 model;
    mat4 normalMatrix;
    mat4 viewProj;
    vec4 cameraPosTime;
    vec4 densityBinding;
    vec4 heightBinding;
    vec4 widthBinding;
    vec4 curvatureBinding;
    vec4 variationBinding;
    vec4 windResponseBinding;
    vec4 wind;
    vec4 quality;
    vec4 mapFootprint;
    vec4 maxExtents;
    vec4 densityScale; // x = 1 / candidate density, y = 1 / MaxSupportedDensity, z = SlopeBias
    vec4 lean;          // x CurvatureLean, y ClumpLean, z LeafGain, w PerBladeLean
    vec4 colourClump;   // x ClumpBrightness, y ClumpContrast, z ColourGrouping, w ColourPatchScale
} draw;

#include "common/grass.glsl"

vec4 sampleCoverage(vec2 uv) {
    vec2 clamped = clamp(uv, vec2(0.0), vec2(1.0));
    vec4 coverage = texture(uPaintMap, clamped);
    coverage *= step(0.0, uv.x) * step(uv.x, 1.0) * step(0.0, uv.y) * step(uv.y, 1.0);
    return coverage;
}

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

    // The paint map is sampled when at least one binding reads coverage or the ground has an
    // enabled texture layer (its blended albedo, including the far fade, needs the coverage);
    // otherwise constant bindings and a base-only ground ignore it entirely.
    vec4 coverage = vec4(0.0);
    if (draw.maxExtents.x > 0.5) coverage = sampleCoverage(splatUV);
    float density = evalGrassBinding(draw.densityBinding, coverage);
    float height = evalGrassBinding(draw.heightBinding, coverage);
    float width = evalGrassBinding(draw.widthBinding, coverage);
    float curvature = evalGrassBinding(draw.curvatureBinding, coverage);
    float variation = evalGrassBinding(draw.variationBinding, coverage);
    float windResponse = evalGrassBinding(draw.windResponseBinding, coverage);

    // Slope eligibility (draw-time from the transformed normal): upward faces only, 60 deg passes
    // at the default 60 limit and 61 deg fails; maxExtents.y is cos(maxSlope + 0.01 degrees), the
    // equivalent of the angle test without a per-vertex acos.
    bool eligible = worldNormal.y > 0.0 && worldNormal.y >= draw.maxExtents.y;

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
        vDensity = 0.0;
        gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
        return;
    }

    // Deterministic per-blade variation from the root identity, blended with the shared low-frequency
    // clump field so neighbours vary as coherent groups; variation = 0 leaves nominal shape.
    float identity = grassHash(localPos * 91.7 + vec3(priority * 37.0, float(descriptorIndex) * 13.0, 0.0));
    float identity2 = grassHash(localPos * 53.3 + vec3(priority * 11.0, float(descriptorIndex) * 7.0, 3.0));
    // Placement-relative clump coordinates so the pattern travels with the surface; wind stays world-space.
    float clump = grassClump(localPos.xz);
    float colourField = grassColourClump(localPos.xz, draw.colourClump.w);
    float colourClump = mix(clump, colourField, draw.colourClump.z);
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
    vec3 shadeNormal = grassLightingNormal(worldNormal, restDir, clump, identity, identity2,
        variation, curvature, draw.lean, draw.densityScale.z, windLean);

    vWorldPos = bladePos;
    vShadeNormal = shadeNormal;
    vImportedUV = localUV;
    vSplatUV = splatUV;
    vMetric = metric;
    vBladeT = t;
    vDistanceFactor = distanceFactor;
    vCoverage = coverage;
    // Colour contrast is centred on the noise midpoint and independent of blade variation, so average
    // brightness and contrast are adjusted without touching the blade shapes.
    vClump = draw.colourClump.x + draw.colourClump.y * (colourClump - 0.5);
    vDensity = clamp(density * draw.densityScale.y, 0.0, 1.0);
    gl_Position = draw.viewProj * vec4(bladePos, 1.0);
}

