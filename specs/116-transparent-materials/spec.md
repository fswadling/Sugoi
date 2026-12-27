# Feature Specification: Alpha transparency for static materials

**Feature Branch**: `main` (feature directory `116-transparent-materials`)

**Created**: 2026-12-27

**Status**: Draft

**Input**: User description: "Add transparency support to Sugoi so static environment and prop materials such as the glass panes in Midori School render transparently. Materials may be fully opaque, hard alpha cutouts, or alpha-blended; opaque geometry must still occlude correctly and overlapping transparent surfaces must layer in the right order."

## Clarifications

### Session 2026-12-27

- Q: How should a blending-marked material whose alpha is almost, but not entirely, opaque — for example a texture whose alpha is 250–251 out of 255 (about 98%), as `glass02` uses — be classified? → A: Exact: only an effective alpha of exactly 1.0 (fully opaque base colour and texture) is classified opaque; any lower alpha blends.
- Q: When a material is marked for blending, has full base-colour alpha, and its albedo texture's alpha is strictly binary (every texel is either fully transparent or fully opaque), should it render as a hard cutout or through the blending path? → A: Automatically render it as a hard cutout: discard fully transparent texels, draw opaque texels solid, write depth, and do not blend-order it.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See through glass panes (Priority: P1)

As a player or designer walking through Midori School, I look through a classroom window, an interior glass pane or a frosted door and see the room, corridor or exterior behind it, with the glass's own tint and highlights still visible.

**Why this priority**: This is the core outcome. Today every glass pane renders as a solid, opaque block, which makes windows and glass doors look painted shut and hides the spaces behind them.

**Independent Test**: Load Midori School in the editor or in play and place the camera in front of one of the factor-alpha panes (for example `glass01_1.001` or `Classroom window glass`) and one of the texture-alpha panes (for example `glass01` or `window01`). Confirm the scene behind each pane is visible through it while an adjacent opaque wall remains solid.

**Acceptance Scenarios**:

1. **Given** a material whose base colour carries transparency below full opacity and no texture, **When** a surface using it is viewed, **Then** the scene behind is visible through it, tinted by its base colour, and its specular highlights remain visible.
2. **Given** a glass material with an albedo texture whose alpha varies across the image, **When** it is viewed, **Then** the amount seen through follows the texture's alpha (clear, tinted and frosted regions) and its surface colour comes from the texture.
3. **Given** a surface whose effective opacity is zero, **When** it is viewed, **Then** it contributes no visible colour; given full effective opacity, **Then** it renders opaque.
4. **Given** an opaque material, **When** it is viewed, **Then** it looks exactly as it does today.

---

### User Story 2 - Overlapping transparent surfaces layer correctly (Priority: P1)

As the camera moves around a room with several panes of glass at different depths, nearer panes layer over farther ones and over the scenery seen through them, without flickering, popping or a pane appearing in front of a wall it is actually behind.

**Why this priority**: Transparency that composites in the wrong order is worse than none: it flickers as the camera moves and breaks the sense of depth. Correct occlusion by opaque geometry is equally essential to keep walls solid.

**Independent Test**: Place the camera looking through two separated glass panes at different depths, with an actor and opaque walls nearby. Orbit the camera and pass between the panes. Confirm back-to-front compositing, stable order while moving, opaque walls hiding any glass behind them, actors visible through glass, and actors in front occluding glass.

**Acceptance Scenarios**:

1. **Given** two transparent surfaces at different distances from the camera along the same view ray, **When** both are drawn, **Then** the farther surface composites beneath the nearer one.
2. **Given** a camera moving around and through transparent surfaces, **When** each frame is drawn, **Then** their order follows the camera continuously with no visible popping or flicker.
3. **Given** an opaque wall between the camera and a glass pane, **When** the scene is drawn, **Then** the pane is not visible through the wall; **Given** the glass is between the camera and an opaque wall, **Then** the glass blends over that wall.
4. **Given** an actor behind glass, **When** viewed through it, **Then** the actor is visible and tinted by the glass; **Given** an actor in front of glass, **Then** the actor occludes the glass.
5. **Given** transparent surfaces outside the view or on a hidden environment layer, **When** the frame is drawn, **Then** they contribute no draw work and no statistics.

---

### User Story 3 - Authored opacity is trusted (Priority: P2)

As an asset author, I rely on the material's opacity declarations being interpreted faithfully: cutout textures stay crisp, fully opaque walls remain solid even if the asset marks them for blending, and a glass-named material with no transparency stays opaque.

**Why this priority**: The shipped Midori School asset marks many fully opaque materials (walls, floors, window frames) for blending, while cutout materials (fencing, netting, patterned glass) rely on hard transparency. Treating all of those as blended would make solid walls lose depth and let glass bleed through them, and would waste work on surfaces that are not actually transparent.

**Independent Test**: Inspect a marked-for-blending but fully opaque wall (`corridor_wall02_1`, `wall02_1`), a cutout fence or net (`fence01_1`, `fence01_1_net`) and a glass-named opaque material (`glass01_1`, `glass01_1.002`). Confirm the wall stays solid and hides glass behind it, the cutout shows crisp transparent holes with no sorting artifacts, and the opaque glass remains solid.

**Acceptance Scenarios**:

1. **Given** a material declared for blending whose base colour and albedo texture are fully opaque, **When** it is rendered, **Then** it behaves as an opaque surface that writes depth and hides transparent geometry behind it, with no bleed-through.
2. **Given** a cutout material whose alpha is fully transparent or fully opaque per texel, **When** it is rendered, **Then** transparent texels are discarded and opaque texels are drawn solid, depth-correct and independent of blend order.
3. **Given** a cutout (`Mask`) material with an explicit alpha cutoff, **When** it is rendered, **Then** texels below the cutoff are discarded and texels at or above it are drawn opaque; when no cutoff is authored, the default cutoff is used.
4. **Given** a material declared opaque, **When** it is rendered, **Then** it stays opaque regardless of its name or any unused alpha values.
5. **Given** a malformed or unsupported opacity declaration in an asset, **When** the asset is loaded, **Then** the load reports an actionable asset-and-reason diagnostic instead of silently guessing.

---

### User Story 4 - No cost or regression for existing scenes (Priority: P3)

As a player or editor user working in scenes without transparency, I see the same image and the same performance as before, and camera movement does not start doing extra work.

**Why this priority**: Transparency is an addition; existing opaque content must not regress, and the existing optimisation contract (clean frames do no rebuild or upload work) must hold.

**Independent Test**: Compare an opaque-only scene before and after the change (draw calls, submitted triangles, pixels, fixed-camera steady-state behaviour), and move the camera across a scene mixing opaque and transparent geometry while watching CPU work and allocations.

**Acceptance Scenarios**:

1. **Given** a scene containing only opaque and cutout materials, **When** rendered, **Then** its draw calls, submitted triangles and visible image match the behaviour before this feature.
2. **Given** a fixed camera and an unchanged shared scene, **When** frames are drawn repeatedly, **Then** the scene is not rebuilt or re-uploaded and no heap allocation occurs in the steady state.
3. **Given** camera movement over a scene with transparency, **When** frames are drawn, **Then** only transparent instances are re-ordered; opaque instance data is not rebuilt or re-uploaded.
4. **Given** transparent and cutout surfaces are drawn, **When** frame statistics are reported, **Then** their draw calls and triangles are counted so totals match what was submitted.
5. **Given** the editor or play switches zones, toggles an environment layer, or reloads an environment, **When** transparency is present, **Then** no stale transparent instance from the previous state is drawn or retained.

---

### Edge Cases

- The camera moves into, through or between two glass panes; panes behind the camera are culled and never ordered or drawn.
- One mesh or placed part contains both an opaque frame and a transparent glass primitive; the two must be handled independently rather than giving the whole part one behaviour.
- The same glass geometry is placed many times; each placement is ordered by its own position relative to the camera.
- Very large glass surfaces or intersecting panes: ordering by object position is approximate for geometry that crosses itself or spans the view; correct ordering is guaranteed for separated surfaces, not for intersecting ones.
- Base-colour alpha and albedo-texture alpha are combined multiplicatively; an alpha of zero in either makes the texel invisible, and a material without an albedo texture behaves as texture alpha of one.
- A `BLEND`-marked material with a fully opaque texture or factor; a near-opaque `BLEND`-marked material such as `glass02` (alpha 250–251 of 255), which blends at its authored alpha rather than being treated as opaque; a `BLEND`-marked material with binary transparency; a material with factor alpha zero and a textured colour; a submesh with no material (existing fallback stays opaque).
- Alpha cutoff at its extremes (zero or one) and an unspecified cutoff.
- An unknown or differently-cased opacity declaration in an asset file.
- Multisampled edges of transparent and cutout surfaces remain anti-aliased like opaque geometry.
- Assets evicted or reloaded while visible, and transparent instances on hidden or off-camera layers.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Static geometry (environment parts and props) MUST support three opacity behaviours — opaque, hard cutout, and alpha-blended translucency — driven by the asset material's declared opacity mode, cutoff, base-colour alpha and albedo-texture alpha.
- **FR-002**: Blended surfaces MUST be drawn after all opaque scene geometry (static and animated), depth-tested against opaque depth and MUST NOT write depth, so opaque geometry occludes them regardless of draw order while blended surfaces never hide one another by depth.
- **FR-003**: Blended surfaces MUST composite back-to-front relative to the camera so overlapping transparent surfaces layer correctly, and the order MUST update as the camera moves without observable popping.
- **FR-004**: Cutout (`Mask`) materials MUST discard texels below their alpha cutoff and draw all other texels as opaque, depth-writing surfaces, including when the cutoff is not specified (default 0.5). They MUST NOT depend on blend ordering. A blending-marked material with full base-colour alpha whose albedo-texture alpha is strictly binary (only fully transparent or fully opaque texels) MUST be treated as a cutout rather than a blend.
- **FR-005**: Opacity classification MUST use effective opacity, where effective alpha is the base-colour alpha clamped to the range [0, 1] multiplied by the albedo-texture alpha. A material declared for blending whose effective alpha is exactly 1.0 (both factors fully opaque after clamping) MUST render on the opaque path and write depth. Any other blending-marked material MUST blend, except a material with full base-colour alpha and strictly binary albedo alpha, which MUST use the cutout path (FR-004). A material declared opaque MUST remain opaque. Classification MUST NOT infer transparency from material names.
- **FR-006**: For blended and cutout materials, effective alpha MUST combine base-colour alpha with albedo-texture alpha; absent albedo texture contributes alpha one. Fully transparent and fully opaque results MUST render as invisible and opaque respectively.
- **FR-007**: Transparency and cutouts MUST apply to every placed instance from environments, environment layers and props, honouring placement transforms, layer visibility and camera culling. Off-screen and hidden pieces MUST be excluded from transparent draw work and statistics.
- **FR-008**: A placed part or mesh containing both opaque and non-opaque primitives MUST split per primitive so opaque primitives keep depth writing and transparent primitives are ordered independently.
- **FR-009**: Existing opaque rendering MUST be unchanged in appearance, draw calls and submitted triangles; a scene with no blended materials MUST perform no transparent-pass work, and the existing contract that a clean fixed-camera frame rebuilds and uploads nothing and allocates nothing MUST continue to hold.
- **FR-010**: Frame statistics MUST include blended and cutout submissions in draw-call and triangle totals alongside opaque geometry.
- **FR-011**: Malformed or unsupported opacity declarations MUST be reported as an actionable asset-load diagnostic naming the asset and reason; silent guessing is prohibited.
- **FR-012**: Transparency MUST behave consistently in the editor and in play, across zone switches, environment-layer visibility changes and asset reload/eviction, with no stale transparent state surviving a transition.
- **FR-013**: The blended pass MUST preserve the existing multisample anti-aliasing and colour-space appearance of the scene, so glass edges are anti-aliased and its colour matches the same material rendered opaquely at full opacity.
- **FR-014**: Actor rendering (cel shading with its existing cutout behaviour) and the 2D interface layer MUST remain unchanged; this feature applies to static environment and prop geometry.

### Key Entities

- **Static material**: the opacity declaration (opaque, cutout or blend), alpha cutoff, base colour including alpha, albedo texture including alpha, and other surface maps for an environment or prop.
- **Submesh**: a contiguous geometry range referencing one static material.
- **Placed static instance**: an environment part or prop with a world placement, a submesh range and local bounds, which may mix opaque and non-opaque submeshes.
- **Transparent instance**: a blended submesh placement, its world placement/bounds and its camera-relative ordering key.
- **Scene draw order**: the sequence of opaque geometry, animated actors, blended geometry, editor markers and 2D layer within a frame, together with the camera state.
- **Frame statistics**: committed draw calls and triangles for opaque, cutout and blended static geometry, plus culling counts.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In Midori School, every material authored with partial alpha — the factor-alpha panes `glass01_1.001`, `glass01_1.005` and `Classroom window glass`, and the texture-alpha panes `glass01`, `door01` and `window01` — shows the scenery behind it from a fixed viewpoint, while an alpha of zero is invisible and an alpha of one is opaque.
- **SC-002**: With two transparent panes at different depths, 100% of sampled camera positions composite them back-to-front; a 360° orbit and a pass through panes show zero order-dependent popping; actors behind glass remain visible and actors in front occlude it.
- **SC-003**: All blending-marked materials whose effective alpha is fully opaque in Midori School (`corridor_wall02*`, `wall02_1`, `window01_1*` and similar) remain opaque, write depth, and show zero bleed-through of glass behind them; near-opaque blending-marked materials such as `glass02` blend according to their authored alpha; cutout materials (`fence01_1`, `fence01_1_net`, `glass01_2.001`, `glass01_1.004`) show crisp transparent holes with no blend-order dependence; opaque glass-named materials remain solid.
- **SC-004**: Opaque-only reference scenes match their pre-change draw calls, submitted triangles and rendered pixels; fixed-camera clean frames perform zero rebuilds/uploads and zero allocations; a camera sweep over an opaque-only scene performs no extra work.
- **SC-005**: On the reference desktop, Midori School frame time stays within 5% of the pre-change measurement on the same machine, and camera movement with transparency present re-orders only transparent instances, with no per-frame allocation in steady state.
- **SC-006**: Headless checks cover material classification (opaque, cutout, blend, opaque-marked blend, malformed declaration), back-to-front ordering and camera-driven re-ordering, culling and mixed-primitive splitting, statistics, reset/transition cleanup and steady-state allocation, and all pass alongside the existing suite.

## Assumptions

- Source assets are glTF 2.0 environments and props; the material's alpha mode, alpha cutoff, base-colour factor alpha and albedo-texture alpha are authoritative for opacity. Static geometry is already rendered double-sided, so per-material double-sided flags need no separate handling.
- Effective-opacity classification requires inspecting albedo-texture alpha content: a material marked for blending whose base colour and texture are fully opaque is rendered opaque, and binary (fully transparent or fully opaque) texture alpha with full factor alpha is rendered as a hard cutout.
- The shipped Midori School environment is the reference case: 91 materials, 19 declared for blending, of which 3 use factor alpha, 3 use texture alpha, 4 are binary cutouts and several are mislabeled opaque; a number of glass-named materials are authored fully opaque and will remain so.
- Scope is static environment and prop geometry only. Animated actors keep their cel-shaded alpha-cutout rendering, and the 2D interface layer is untouched.
- Glass keeps the existing physically based shading (tinted diffuse/specular) with standard source-over blending in the existing output colour space; refraction, transmission, frosted roughness effects, screen-space reflections and order-independent transparency are out of scope.
- Ordering uses each placed transparent instance's bounds centre relative to the camera; this is accepted as accurate for separated panes and approximated for intersecting or very large surfaces.
- No new user-facing setting or editor control is introduced; opacity behaviour is automatic from asset data. Existing environment memory/eviction policy is unchanged.
- If prepared texture metadata is extended to carry alpha classification, the derived texture cache may invalidate once on upgrade; existing cache keying, atomic writes, corruption handling and pruning rules remain as specified.
- Terminology: “cutout” and “masked” refer to the same hard-alpha behaviour (`Mask`), while “blend” refers to alpha-blended translucency.
- Existing opaque-scene behaviour, actor and UI rendering, camera culling and frame-statistics contracts remain binding; this feature supersedes the transparency deferral recorded in the PBR lighting spec (012).
