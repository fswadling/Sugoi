# Feature Specification: Camera frustum culling

**Feature Branch**: `main` (feature directory `113-camera-frustum-culling`)

**Created**: 2026-12-26

**Status**: Draft

**Input**: Skip rendering objects outside the camera's viewing volume in editor and gameplay. Cover environment parts, placed props and animated actors. Preserve instancing and simulation, and provide editor diagnostics for comparison.

## Clarifications

### Session 2026-12-26

- Q: How should an animated actor's camera-visibility bound be established so that a visible extended limb, hair, clothing, morph or outline is never wrongly rejected? → A: Compute a conservative bound each frame from the actor's current pose (bone/skinning transforms) plus precomputed margins for morphs, sway and outline; retain and report "uncertain" if an enclosure cannot be established.
- Q: Where should the editor's culling toggle and frame statistics live, and should they be visible during play as well as editing? → A: Both in the editor's Miscellaneous panel as one section, visible only while editing.
- Q: When the diagnostics report "frame time" and "FPS", what should each measure for the completed frame? → A: Frame time measures the completed frame's CPU work across the loop's phases — input, update, UI panel building, ImGui rendering, command-buffer acquisition, scene recording and submit — excluding pacing sleep; FPS is the actual rate from that same frame's wall-clock interval.
- Q: When an actor is fully rejected by culling, should its CPU-side animation pose blending and morph evaluation keep running every frame, or be skipped while it is off screen? → A: Continue all CPU-side animation, pose blending, morph evaluation and sway simulation every frame; skip only GPU uploads and draws for rejected actors.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Render only scenery that could be seen (Priority: P1)

As a player or level designer, I want looking away from a busy street to reduce rendering work while keeping everything in view intact.

**Why this priority**: Every live static instance currently contributes work, even when a whole block lies behind the camera.

**Independent Test**: Place repeated desks and separate props inside, outside and across the camera boundary. Move the camera through the room, then move the objects with the camera fixed. Compare the rendered scene and submissions with culling disabled.

**Acceptance Scenarios**:

1. **Given** ten instances of one mesh with six wholly behind the camera and four in view, **When** the scene renders, **Then** the shared draw includes exactly four instances. Turning away from all ten removes that draw.
2. **Given** a wall with an off-screen origin and a visible edge, **When** the camera moves along the wall, **Then** the wall stays visible until its enclosing box is wholly outside a viewing plane.
3. **Given** a stationary camera, **When** a designer moves, rotates, scales, adds, removes or undoes an edit to a prop or imported part, **Then** the next rendered frame reflects the change.
4. **Given** an unchanged scene, **When** a camera move keeps the same static instances in view, **Then** their existing instance data is reused. A change of visible membership updates the draw even when the count stays constant.

---

### User Story 2 - Keep animated characters continuous (Priority: P1)

As a player, I want a character who walks out of view to keep acting and to reappear at the correct point in the performance.

**Why this priority**: A visible hand, outline or moving strand of hair can extend beyond a character's resting pose. Incorrect rejection would interrupt the performance.

**Independent Test**: Play a repeatable sequence with a seated character, a standing gesture, blended movement, facial and clothing morphs and hair sway. Sweep the camera across the silhouette, leave the character off screen for several seconds and return. Compare with an unculled run at identical simulation times.

**Acceptance Scenarios**:

1. **Given** only an extended limb, hair, clothing or outline intersects the view, **When** the pose changes, **Then** every visible portion renders throughout the motion.
2. **Given** a fully rejected actor, **When** gestures, cues and physics advance, **Then** simulation continues without actor draws or per-frame bone and morph uploads for that actor.
3. **Given** the actor returns to view after a camera cut or movement, **When** the first visible frame renders, **Then** it uses the current pose, expressions and sway with no stale frame or animation restart.

---

### User Story 3 - Compare rendering work in the editor (Priority: P2)

As a scene author, I want to toggle culling and inspect frame statistics so I can measure the benefit and diagnose disappearing objects.

**Why this priority**: Fewer submitted instances may still share the same draw. Separate counts show which work was actually saved.

**Independent Test**: Freeze a scene with known object and triangle counts, toggle culling, then switch to an empty zone and back. Compare counters and scene images.

**Acceptance Scenarios**:

1. **Given** a mixture of scenery and actors, **When** the author toggles culling off, **Then** the next frame submits all otherwise eligible objects, reports zero culled objects and preserves the visible scene.
2. **Given** an empty view, **When** the author changes zones, **Then** the counters describe the current frame only. The sky, editor overlays and interface still render.
3. **Given** a temporary diagnostic override, **When** the author saves and reopens the project in a fresh session, **Then** culling defaults to enabled and authored scene data is unchanged.

### Edge Cases

- Test every side of the viewing volume, including near and far planes, a box containing the camera, a box surrounding the whole view and boxes touching a plane. An object can intersect the view even when none of its corners is inside it.
- Include mirrored and non-uniform scales, rotated parents, imported axis corrections and meshes with offset origins.
- Resizing the viewport, changing field of view or clipping distances, switching cameras and teleporting must update visibility immediately.
- An environment arriving asynchronously, a removed instance replaced in the same slot and consecutive frames with no visible objects must never reuse stale draws.
- When a reliable enclosure cannot be established for a valid pose, keep the object and expose that conservative decision in diagnostics. Existing invalid-asset errors still apply.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Sugoi MUST enable CPU-side camera frustum culling by default for the active zone's imported environment parts, placed props and actors in editor and gameplay, before submitting their rendering work.
- **FR-002**: Each eligible object MUST be tested independently against the current camera's six viewing planes using a conservative world-space bounding box enclosing its rendered geometry. Reject a box only when wholly outside at least one plane. Retain touching, intersecting and uncertain cases with allowance for rounding.
- **FR-003**: Visibility MUST reflect the camera, projection, viewport, active zone, loaded content, transforms and poses used for that same frame. A newly visible object MUST render on the first applicable frame.
- **FR-004**: Static rendering MUST preserve grouping by shared submesh and relative order within each group. Submit only retained instances and omit empty groups. An object with several submeshes counts once for visibility.
- **FR-005**: Preserve zone-owned batching and existing static scene invalidation. Camera-only changes MUST NOT rebuild unchanged static geometry or re-upload unchanged instance data when membership is identical. A changed membership MUST take effect even if the total is unchanged.
- **FR-006**: Actor bounds MUST be derived each frame from the actor's current pose with precomputed margins covering skinning, animation blends, morphs, secondary motion and outlines. CPU-side animation, pose blending, morph evaluation and secondary motion MUST continue to advance while an actor is rejected. Rejected actors MUST skip surface and outline draws and per-frame pose and morph transfers. Re-entry MUST use current simulation state.
- **FR-007**: Culling MUST leave animation time, cues, physics, collisions, picking, selection, undo history, asset residency and saved data unchanged. Skies, user interface and debug or editor overlays remain governed by their existing rules.
- **FR-008**: The editor MUST provide a session-only toggle and display frame time, FPS, eligible, retained and culled counts separately for parts, props and actors, overall percentage culled, scene draw calls and submitted triangles. Frame time MUST measure the completed frame's CPU work across the loop's phases (input, update, UI panel building, ImGui rendering, command-buffer acquisition, scene recording and submit) excluding pacing sleep; FPS MUST be the actual rate from that same frame's wall-clock interval. The toggle and statistics MUST sit together in the Miscellaneous panel and be visible only while editing. Report uncertain retained objects separately as a subset. Zero eligible objects yields 0% culled.
- **FR-009**: Statistics MUST describe the same completed frame. Count only scene geometry draws, including actor outlines. Count triangles once per submitted instance per pass. Exclude sky, overlays and interface. Disabling culling MUST restore the previous submission behaviour without changing unrelated visibility rules.
- **FR-010**: After warm-up within established scene capacity, visibility evaluation and filtering MUST introduce no recurring managed allocations, including during camera motion. Preserve existing zone resource release and headless operation.

### Key Entities

- **Camera frustum** — the volume enclosed by the active view's left, right, top, bottom, near and far planes.
- **Eligible object** — one otherwise drawable environment part, placed prop or actor in the active zone.
- **Visibility decision** — the current frame's choice to reject or retain an object. Retention means potentially visible, including objects hidden behind other geometry.
- **Frame statistics** — the object counts and submitted work used to compare the same scene with culling on and off.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Matched editor and gameplay captures show zero missing visible geometry or outlines across the six plane tests, transformed props, camera cuts, viewport changes, zone changes and actor re-entry. Compare at identical simulation times with overlays excluded.
- **SC-002**: In a controlled scene of 400 identical single-submesh parts with 300 clearly outside and 100 fully inside, culling reduces submitted static triangles by exactly 75% while retaining one shared draw. Facing away from all 400 yields zero static draws.
- **SC-003**: Across 300 consecutive fully rejected frames an animated actor produces zero draws and zero bone or morph uploads. At re-entry its animation, morph values and gameplay events match the unculled reference at the same simulation time.
- **SC-004**: Over 1,000 warmed-up frames with a moving camera and fixed scene capacity, culling introduces zero recurring managed allocations. During a separate 300-frame camera sweep with unchanged membership and transforms there are zero static instance uploads.
- **SC-005**: In each diagnostic fixture, eligible equals retained plus culled for each category. Reported draws and triangles match independent submission counts with culling both enabled and disabled. Record comparative frame times for all-visible, partially visible and empty views on the same machine.
- **SC-006**: Headless checks reproduce all boundary and membership decisions, including replacing one visible instance with another at equal count. A save and reload preserves authored content and a new session starts with culling enabled.

## Assumptions

- This extends features 018 and 020. The camera may now change static visibility independently of authored edits. The unchanged-data upload optimisation still applies.
- The first version tests whole objects. A large mesh spanning the view may be submitted in full. Existing project assets and formats require no conversion.
- Occlusion culling, spatial partitioning, level of detail, streaming, zone capacity changes and reducing simulation frequency are outside scope.
- The controlled fixture fits the current import capacity. Actual frame-time gains depend on scene composition and hardware. No fixed FPS improvement is assumed.
