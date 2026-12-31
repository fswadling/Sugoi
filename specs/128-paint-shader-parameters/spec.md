# Feature Specification: Generalised painted shader parameters

**Feature Branch**: `128-paint-shader-parameters`

**Created**: 2026-12-31

**Status**: Draft

**Input**: Let authors use the existing four paint channels to vary numeric shader settings across a surface. Keep texture blending available alongside independent painted values. Give future shaders such as grass a common way to consume paint.

## Clarifications

### Session 2026-12-31

- Q: Which shader parameters should be paintable first? → A: Roughness and metallic on layered PBR surfaces.
- Q: What can a painted setting use at zero coverage? → A: Choose Original material where available or an explicit number.
- Q: Which channels should support painting towards a specific value? → A: Independent channels support a 0–100% target alongside strength and hardness. Blend channels retain proportional replacement.
- Q: What happens when a channel is temporarily removed? → A: Keep its values and last role (Blend or Independent). Dormant Independent values remain protected and dormant Blend weights still participate in proportional replacement.
- Q: What if converting Independent to Blend would exceed 100% combined Blend coverage? → A: Reject the entire change, identify the conflicting placements and preserve all paint exactly.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Paint a shader setting directly on a material (Priority: P1)

An artist wants patches of polished stone across an imported courtyard. They give the shared shader a channel named Polish, bind roughness to it and paint directly on the stone. They can see the result without creating a texture or leaving the editor.

**Why this priority** — A visible result on an ordinary imported material demonstrates that painted parameters work independently of texture layers.

**Independent Test** — Assign the same shader to two stone props. Under fixed lighting paint a stripe on one, change the roughness range and compare both props.

**Acceptance Scenarios**

1. **Given** an imported base with no texture layers, **when** the artist sets roughness to 0.8 at zero Polish and 0.2 at full Polish, **then** unpainted areas use 0.8, half coverage gives approximately 0.5 and full coverage gives 0.2. The base colour stays intact.
2. **Given** two placements with different coverage, **when** the artist changes the shared setting to a constant, **then** both use that value everywhere. Restoring the binding reveals each placement's original stripe pattern.
3. **Given** one channel driving roughness and metallic with different endpoints, **when** the artist paints or erases it, **then** both settings follow the same local coverage in their own ranges. The paint tool identifies both before the stroke.
4. **Given** Polish starts at Original material and reaches 0.2, **when** the artist changes the texture mix beneath a half-painted patch so its underlying roughness changes from 0.8 to 0.4, **then** the displayed roughness changes from 0.5 to 0.3 within 0.01. Erasing Polish completely reveals the current local roughness detail.

---

### User Story 2 - Combine independent controls and texture blending (Priority: P1)

An artist paints dirt and moss over a courtyard, then paints surface properties over either material. They can edit each property without disturbing the other or revealing the ground beneath.

**Why this priority** — The existing brush shares one coverage budget across all four channels. Independent controls need their full range even on a fully textured surface.

**Independent Test** — Use Red and Green for dirt and moss, Blue for Polish and Alpha for metallic. Overlap strokes of all four kinds on the same patch.

**Acceptance Scenarios**

1. **Given** full dirt coverage, **when** the artist paints both independent channels to 100%, **then** all three values remain at 100%. Erasing half of Blue leaves the other three channel values unchanged.
2. **Given** those values, **when** the artist paints moss at half strength, **then** dirt and moss each contribute half and both independent values remain unchanged.
3. **Given** two material slots sharing paint, **when** one uses Red for dirt and another uses Red as an independent control, **then** Sugoi rejects the conflicting assignment and identifies both slots. Compatible slots may use the same control for different settings.
4. **Given** a texture-only surface from Spec 127, **when** the author paints, disables a layer, paints another and restores the first, **then** proportional replacement includes dormant blend weights as before.
5. **Given** two patches at 20% and 80% on an Independent channel, **when** the author paints towards 40% at half strength, **then** the brush centre reaches 30% and 60% respectively, within one percentage point. Retracing in that stroke has no further effect. A new full-strength stroke brings both centres to 40%.
6. **Given** Blue holds an Independent Polish pattern and Red holds dirt, **when** the artist removes both channels from every slot, paints Green moss at full strength over part of the pattern and restores both channels, **then** every Blue value is unchanged. Red is zero at the brush centre and unchanged outside the stroke.

---

### User Story 3 - Reuse a shared shader without losing local paint (Priority: P2)

An author refines a shared definition across a scene, duplicates a prop, registers a scenario and later reopens it. Channel names and ranges remain shared while marks belong to individual placements.

**Why this priority** — Artists must be able to revise a shader without repainting existing work.

**Independent Test** — Paint a prop and a placed environment part, register them, edit the shared definition, change only the live paint and reopen the registered scenario.

**Acceptance Scenarios**

1. **Given** a painted channel, **when** the author renames it, rebinds a parameter to a different channel and then undoes both edits, **then** no samples move or change and the original appearance returns.
2. **Given** a registered scene, **when** the author edits a shared range and paints a new unregistered mark, **then** reopening shows the saved range applied to registered coverage only.
3. **Given** a duplicate, **when** the author paints it, cancels a subsequent stroke and undoes the completed stroke, **then** the duplicate again matches the source and the source has remained unchanged.
4. **Given** an invalid external edit, **when** reload fails, **then** the author sees the offending definition and setting and can continue editing the last accepted scene with its history intact.
5. **Given** a shared shader with a valid live placement and a registered placement with 100% Red dirt and 80% Independent Blue at the same point, **when** the author converts Blue to Blend, **then** Sugoi reports the registered placement and Blue, rejects the edit everywhere and leaves the shader, all paint and history unchanged. If the combined coverage is exactly 100% or less at every sample and all slots agree, the conversion succeeds without changing samples.

### Edge Cases

- No map, unpainted points and points outside the map supply zero coverage. Zero coverage uses the chosen number or the current local material value. Reset Paint returns every painted parameter to that endpoint.
- A painted setting may decrease as coverage increases. Equal endpoints give a uniform result. Erasure always reduces coverage, even for a decreasing range.
- All four channels may be independent. A fifth distinct channel cannot be added. Multiple settings may read one channel without consuming additional channels.
- A declared control temporarily unused by every slot retains its values. It cannot be painted until it has a consumer again.
- Changing the role of an occupied channel can make a previously valid mix exceed the blend budget. The author must see the conflict before any paint is lost.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** A shared shader definition MUST support up to four named channels identified by Red, Green, Blue and Alpha. Each declaration specifies Blend or Independent. Names MUST be nonblank and unique within the definition after trimming and ignoring case. Renaming a label MUST preserve channel identity, bindings and paint.
- **FR-002** Each numeric setting that a shader exposes for painting MUST offer the same choices in the shared shader editor and project manifest. Constant supplies one value everywhere. Painted selects a declared channel and a numeric full-coverage endpoint. At zero coverage authors MUST be able to choose an explicit number or, for settings with an underlying material value, Original material. Multiple settings MAY read the same channel, including a Blend channel. Reading a channel MUST NOT modify its coverage or role.
- **FR-003** At coverage w between zero and one, a painted value MUST equal the zero endpoint plus w times the difference between the full and zero endpoints. Both directions and equal endpoints MUST work. Every constant and numeric endpoint MUST be finite and within the setting's allowed range. Missing channel references and unsupported settings MUST be rejected.
- **FR-004** Layered surfaces with physically based lighting MUST expose optional roughness (0.05–1) and metallic (0–1) settings, each supporting both Constant and Painted sources. Both MUST support Original material. At each point this means the current value after texture blending and before parameter overrides and lighting. It MUST follow changes to the underlying material without repainting. Removing the override restores the original material response. Both imported and project texture bases MUST work without any additional texture layer. Existing cel surfaces retain their texture blending and do not expose these two settings.
- **FR-005** A texture layer MUST use a Blend channel. At each sample the combined Blend coverage MUST be at most 100%. Each Independent channel MUST allow 0–100% regardless of every other value. Texture contributions and the remaining base share MUST use only the Blend channels with enabled textures in that slot. A scalar binding reads the channel's actual coverage even where that slot has no corresponding texture.
- **FR-006** For effective brush strength s, painting a Blend channel MUST multiply all Blend weights by (1 − s) and add s to the chosen weight. For an Independent channel with target t, painting MUST move only its stroke-start value w to w + s(t − w), with t and s expressed as fractions from zero to one. Erasing MUST multiply only the selected value by (1 − s). Preserve Spec 127's strongest influence per stroke, brush footprint, continuous drag, single target and cancellation rules.
- **FR-007** One part or prop MUST retain one four-channel map shared by its effective material slots. Resolve channel roles across those slots after inheritance and overrides. All declarations for a given channel on that target MUST agree on role. Different labels and ranges across slots are allowed. A slot with no declaration does not impose a role.
- **FR-008** Removing the last declaration of a channel on a target MUST preserve its samples and last role on that map. While dormant, Independent samples MUST remain unchanged by other strokes and Blend samples MUST continue to participate in proportional replacement. Restoring the same role MUST expose the remaining samples. Undeclared channels on new maps and all channels on existing texture-only maps start as Blend. A declaration or assignment may change a role only when all affected samples remain valid. A change MUST preserve every stored value. If converting Independent to Blend would take any sample above 100% combined Blend coverage, Sugoi MUST reject the whole change across all uses, identify the channel and each conflicting placement, and leave the definition, assignments, paint and history unchanged. Unavailable or damaged paint retains its reference and requires validation before use.
- **FR-009** The paint tool MUST list consumed channels by name and colour identity, show their role and identify affected slots, textures, settings and endpoint choices, displaying Original material when selected. For Independent channels only, the brush MUST offer a target coverage of 0–100% (default 100%) alongside strength and hardness. The target sets channel coverage before any parameter mapping. Changes apply from the next stroke. Erase always targets zero without changing the selected paint target value. Before a Blend stroke it MUST explain which other weights can decrease. An unused channel MUST NOT be offered as an active brush choice. Switching to Constant MUST leave previously authored paint available.
- **FR-010** Valid binding edits MUST update every visible use by the next displayed frame without repainting or restarting. Brush feedback MUST follow the same timing. The editor's live preview and normal scene playback (rendering the same surface under identical lighting) MUST agree. Changes to one placement's paint MUST leave other placements untouched.
- **FR-011** Channel declarations, roles, bindings, endpoint choices, ranges and constants MUST round-trip through the shared shader library and the project's symbolic manifest. Shared edits and effective strokes MUST each support undo and redo on the existing history. Undoing a role change MUST restore the previous role. Rejected edits, misses and cancellations MUST create no history entry or project write.
- **FR-012** Preserve Spec 127's placement mapping, independent duplication, streaming, Reset Paint, Retry Load and registration rules for both channel roles. Registration MUST capture the placement's values, mapping and any dormant roles needed to resume painting. Shared shader saves MUST leave registered samples intact. Validate shared changes against affected live and registered targets, including targets outside the active zone.
- **FR-013** Invalid edits, assignments and external reloads MUST report the definition, channel or setting and relevant target or slots, preserving accepted work and history. A project opened with unresolved data MUST identify the problem and retain the original references for repair. Never silently discard, rescale or reinterpret invalid paint to make it fit.
- **FR-014** Existing texture-only definitions without explicit channel declarations MUST retain their appearance and brush behaviour. Their texture channels use Blend and default to the channel colour names. Actors, glass and surfaces without painted settings MUST retain their existing behaviour.

### Key Entities

- **Channel declaration** — a shared name and painting role (Blend or Independent) for one of the four fixed channels.
- **Scalar binding** — a single numeric setting's constant value or channel and two endpoints. The zero endpoint can inherit the underlying material value.
- **Paint target** — a placed part or prop whose material slots share coverage and compatible channel roles.
- **Placement paint** — spatial samples, mapping and retained channel roles for one target. Shared definitions determine how each slot uses those samples.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** An artist can paint a visible roughness variation on an imported surface entirely in the editor with zero extra texture assets. At 0%, 50% and 100% coverage the 0.8–0.2 range yields 0.8, 0.5 and 0.2 within 0.01. A simultaneous 0–1 binding yields 0, 0.5 and 1 within 0.01.
- **SC-002** A four-channel test reaches 100% dirt, 100% Polish and 100% metallic simultaneously. After a 50% moss stroke, texture shares are within one percentage point of 50% each. Both independent values remain exact. Painting and erasing either independent channel leaves all three other channels and all samples outside the brush unchanged. A full-strength brush centre reaches a 40% target from either direction within one percentage point. Painting at the existing target produces no history entry.
- **SC-003** An author can identify every consumer of a selected channel before painting a two-slot target. A conflicting role, invalid endpoint, missing binding reference and over-budget reassignment each leave zero changed samples, assignments or history entries.
- **SC-004** Across two placements, a range edit and a stroke each appear by the next displayed frame. Ten completed strokes followed by ten undos and ten redos reproduce all four final channel values exactly. A cancelled stroke contributes zero changes.
- **SC-005** After duplication, a zone round trip, registration and reopening, all registered samples and bindings match the expected saved state. No unregistered mark appears. A texture-only Spec 127 reference scene retains its original appearance and proportional replacement behaviour under both lighting choices.

## Assumptions

- This builds on the shared shader library, static surface eligibility, texture resources, paint tools and scenario registration from Specs 124, 126 and 127. It keeps one RGBA map per target and the existing local XZ projection.
- Future shader types can expose suitable numeric settings using the same authoring rules. Arbitrary shader source editing, colour and vector bindings, additional maps, grass generation, water and actor painting are outside this feature.
