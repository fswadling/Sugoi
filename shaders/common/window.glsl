#ifndef WINDOW_GLSL
#define WINDOW_GLSL

// Shared window-fade modifier (spec 123): the oriented 6-7 m vertex fade and the fragment
// alpha/colour/roughness mix toward the optional finish. Define WINDOW_VERTEX in a vertex
// shader (with aFadeMin/aFadeMax/aFadeDir and perDraw in scope) or WINDOW_FRAGMENT in a
// fragment shader (with vFade and mat in scope).

#ifdef WINDOW_VERTEX
// 6 m (near authored appearance) to 7 m (fully opaque), smoothstep with zero slope at both ends.
// Inside the authored interior side always uses near opacity.
float computeWindowFade(mat4 model, mat3 normalMatrix) {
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
#endif

#ifdef WINDOW_FRAGMENT
float windowAlpha(float alpha) {
    return mix(alpha, 1.0, clamp(vFade, 0.0, 1.0));
}

bool windowFinishActive() {
    return vFade > 0.0 && mat.uPaneFinish.w >= 0.0;
}

vec3 windowFinishColor(vec3 albedo) {
    return windowFinishActive() ? mix(albedo, mat.uPaneFinish.rgb, vFade) : albedo;
}

float windowFinishRoughness(float roughness) {
    return windowFinishActive() ? mix(roughness, max(mat.uPaneFinish.w, 0.05), vFade) : roughness;
}
#endif

#endif
