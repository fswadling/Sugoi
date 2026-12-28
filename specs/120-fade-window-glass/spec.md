# Feature Specification — Distance-based window glass

**Feature** `120-fade-window-glass` · **Created** 2026-12-28 · **Status** Draft

**Input** Hide distant room pop-in behind softly tinted architectural glass. Reveal the view as the camera approaches, independently of room loading.

## Clarifications

### Session 2026-12-28

- Q: How should the per-pane fade opt-in be authored and stored? → A: Per placed pane on the layer/scene: the layer stores which of its panes participate, usable on linked and editable layers alike; within a selected pane only its glass surface fades, leaving frames and other submeshes unchanged.
- Q: What geometry should the camera-to-pane distance be measured against? → A: The pane's oriented bounds box (local-space bounds transformed with the pane's placement); the closest point on that box, in metres.
- Q: How should the pane's appearance transition from its authored near look to its fully opaque far look? → A: Uniformly raise the pane's effective opacity from its authored near value to 100%, retaining its authored tint and texture; at 100%, albedo-texture alpha no longer lets the view through.
- Q: Which Midori panes should be opted into the fade as part of this feature? → A: All Midori architectural panes that bound rooms (room-facing windows and glazed door panes); pool water, cabinets, decorative/smoke/service glass and non-room-facing or exterior windows stay unselected.
- Q: What steady-state performance and update contract should the fade preserve? → A: Preserve existing contracts: a fixed camera with an unchanged scene performs no rebuilds or uploads; camera motion updates only selected panes' opacity data and leaves unselected instance data untouched (the existing spec 116 transparent ordering/re-staging remains unchanged); warmed-up per-frame evaluation and rendering allocate no managed memory.
- Q: If "inside" must come from the pane itself, how should each selected pane identify its interior side? → A: Each selected pane carries an authored inside direction or reference point; the camera is inside when it is on that side of the pane's plane. The editor may propose the initial side from room geometry at authoring time, but runtime uses only the pane's own reference.
- Q: How should the pane's opacity be interpolated between 6 m and 7 m? → A: A smooth easing curve with zero slope at both 6 m and 7 m (for example smoothstep), changing fastest near the middle.
- Q: Should the per-pane selection and its inside direction persist through project save/reopen, scenario capture/fork/restage, reset-to-source and undo/redo? → A: Persist with the owning layer through all of these; keep selections that resolve against the source and report unresolved ones instead of silently dropping them.
- Q: Should the fade use the current editor camera while editing, as well as the player camera during play? → A: Yes: use the current rendering camera in both editor and play (editor viewport camera while editing, player camera in play).
- Q: When the camera crosses between outside and inside while farther than 7 m from a pane, should the pane switch to its new opacity immediately or transition smoothly? → A: Switch immediately when the side changes; a distant pane clears or becomes opaque in one frame, with no temporal blending.

## User Scenarios & Testing

### User Story 1 — Approach a classroom window (P1)

As a player walking down the corridor, I want distant windows to hide changes in room contents and nearby windows to let me see inside.

**Why this priority** A sudden change in glass opacity would be as distracting as the room appearing.

**Independent test** Place a high-contrast object behind a classroom pane. Approach from 8 m to 1 m, then retrace the path.

**Acceptance scenarios**

1. Given a camera at least 7 m away outside the room, when the object appears or disappears, the player sees only softly tinted opaque glass across that pane.
2. Given a continuous approach from outside the room through the 7–6 m band, the view clears progressively. At 6 m and closer the pane has its original tint and 18% opacity.
3. When the camera retreats or reverses midway outside the room, the same distances produce the same opacity without a sudden switch.

### User Story 2 — Stay clear when viewed from inside (P1)

As a player inside a room, I want its windows to stay transparent at any distance, while outside the room I want distant windows to hide room contents.

**Why this priority** Interior views must stay usable: being far from a window inside a room must not make it opaque, and outside the fade must still hide room pop-in.

**Independent test** Hold the character still, view a selected pane from inside at 1 m and 8 m, then from outside at 1 m and 8 m, and repeat with the room absent.

**Acceptance scenarios**

1. Given the camera is inside the room the pane bounds, when it views the pane at any distance, the pane keeps its original tint and near opacity and never becomes opaque.
2. Given the camera is outside the room, the distance rule applies regardless of character position: opaque at 7 m and farther, clearing through the 7–6 m band, and at the authored near opacity at 6 m and closer.
3. At a fixed camera position, changing the room's loading state leaves the glass opacity unchanged. At close range the scenery behind it may change.
4. Passing two adjacent panes from outside at different distances reveals each independently. Turning in place leaves both opacities unchanged.

### User Story 3 — Preserve other transparent surfaces (P2)

As a scene author, I want to choose which windows obscure distant rooms so that water, props and decorative glass retain their appearance.

**Why this priority** The school uses transparency for several unrelated purposes.

**Independent test** Compare a designated window, a glazed sliding door, a cabinet, pool water and an unselected window at 1 m and 8 m from outside, and view the selected panes from inside.

**Acceptance scenarios**

1. When viewed from outside the room, only the selected window and door glass fade; when viewed from inside, they keep their authored near appearance. The cabinet, water, unselected glass, opaque panels and frames retain their existing appearance.
2. An open doorway stays clear at every distance. Moving a sliding pane moves the effect with the glass. Walking through the opening and against the closed pane gives the same collision results as before.

### Edge Cases

- Stopping at either boundary or moving back and forth across it must produce no flicker.
- A camera jump uses the destination distance and side immediately. Rapid movement can still reveal an unloaded room.
- Crossing from outside to inside, or back, switches rules immediately; a distant pane clears or becomes opaque in one frame, and inside the room distance never changes opacity.
- Looking along a wall from beside a wide pane should reveal that pane even if its centre is farther away.

## Requirements

### Functional Requirements

- **FR-001** Scene authors must be able to opt individual architectural panes into the fade on a per-placed-pane basis, stored with the layer in the scene so linked and editable layers alike can select panes and different placements can choose differently; each selected pane also carries its authored inside direction. Within a selected pane only its glass surface fades; its frames and other submeshes, and all existing unselected surfaces, must remain unchanged.
- **FR-002** Each selected pane must use the shortest straight-line distance from the active camera to its glass surface, measured against the selected placed part's oriented bounds box (the part's local-space bounds transformed with its placement, including any frame), in metres. The active camera is the current rendering camera in both editing and play. The whole pane fades uniformly.
- **FR-003** When the camera is outside the pane's authored interior side, at 6 m or closer preserve the authored near appearance (18% opacity for Midori). At 7 m or farther, the pane's effective opacity must be 100%, retaining its authored colour and texture as the soft tint, with albedo-texture alpha no longer letting the view through.
- **FR-004** When the camera is outside the pane's authored interior side, between 6 m and 7 m, the pane's effective opacity must follow a smooth monotonic easing curve from the authored near value to 100%, with zero slope at both 6 m and 7 m and the fastest change near the middle, reaching the same value on approach and retreat.
- **FR-005** Apply the fade only when the camera is outside the pane's authored interior side. A selected pane's authored inside direction identifies its interior side, and the camera is inside when it lies on that side of the pane's plane. When the camera is inside, the pane must always keep its authored near appearance at every distance. Character position remains irrelevant, and both rules apply regardless of layer visibility and loading state; no dependence on room loading or layer bounds is required.
- **FR-006** Keep existing room loading and unloading behaviour, collision, window positions and open gaps unchanged.
- **FR-007** Preserve the existing steady-state contracts: when the camera and scene are unchanged, a frame must cause no fade-driven rebuild or upload; during camera motion only selected panes' opacity data may change, without fade-driven rebuilds or re-uploads of unselected instance data; after warm-up, per-frame fade evaluation must allocate no managed memory. Existing transparent ordering and re-staging behavior from spec 116 remains unchanged.
- **FR-008** Per-pane selections and their inside directions must persist with the owning layer through project save and reopen, scenario capture, forking, restaging, resetting to source and undo/redo. A selection whose pane still resolves against the source must be preserved; an unresolved selection must be reported rather than silently dropped.

### Key Entities

- **Selected pane** — A physical window or glazed door panel selected on its owning layer for the fade, with a normal close-up appearance, a current position and an authored inside direction.
- **Active camera** — The camera rendering the current frame: the editor viewport camera while editing and the player camera during play.

## Success Criteria

### Measurable Outcomes

- **SC-001** In ten changes between a furnished and empty room viewed from outside at 7 m and 8 m, no contents appear through selected glass.
- **SC-002** Measurements from outside the room at 0.1 m intervals from 6 m to 7 m show ten successive increases from 18% to 100% opacity for a Midori pane; values agree within one percentage point on the return path. From inside the room, the pane stays at its near opacity at 0.1 m intervals across the same range.
- **SC-003** During five slow passes along the classroom frontage from the corridor, a reviewer observes no abrupt switch or flicker. At 1 m, the same classroom details remain visible as before.
- **SC-004** In the mixed scene from Story 3 viewed from outside and inside, zero unselected surfaces change opacity. Repeating the same player route produces the same room loading and unloading points as before.
- **SC-005** Over 600 warmed-up frames of camera motion along the classroom frontage, fade evaluation introduces zero managed allocations per frame; a fixed camera with an unchanged scene produces zero fade-driven uploads, and camera motion updates only selected panes' opacity data without fade-driven re-uploading of unselected instances (existing spec 116 transparent ordering/re-staging remains unchanged).
- **SC-006** After saving and reopening, capturing, forking, restaging, resetting to source and undoing or redoing a zone, every selected pane and its inside direction match the authored state exactly, with zero silently dropped or duplicated selections; an unresolved selection is reported.

## Assumptions

- Midori's room-facing windows and glazed doors are the first use case: all architectural panes bounding rooms are opted in, while pool water, cabinets, decorative/smoke/service glass and non-room-facing or exterior windows stay unselected. The fade distances are fixed for this feature.
- Existing glass transparency and proximity streaming remain available. The current 4 m loading threshold measures player proximity to room bounds. It does not guarantee that a room is ready when the camera reaches a window. Existing spec 116 transparent ordering/re-staging remains unchanged. The one-directional rule uses each selected pane's authored inside direction and does not depend on layer bounds; the editor may derive the initial direction from room geometry at authoring time.
- Selected windows obscure the view only from outside the room; from inside the room they keep their authored near appearance at every distance. Concealing changes through open doors, delaying the reveal until rooms load and changing streaming settings are outside scope.
