# Feature Specification: Embedded Morph Data in IQM Models

**Feature Branch**: `main` (feature directory `109-embedded-morph-data`)

**Created**: 2026-12-24

**Status**: Draft

**Input**: User description: "The current solution to animations with morphs makes extensive use of a sidecar file and feels inelegant. Our models are IQM files; actor metadata bound to the model should live inside the model file in a memory-read-optimised way."

## Clarifications

### Session 2026-12-24

- Q: What moves into the model file? → A: Only model-bound data: the morph controls and their per-vertex deformations, plus the automatic clip weight tracks. Actor identity, paths, portraits, texture configuration and sway chains stay in the actor manifest.
- Q: How should the data be stored in the model? → A: In the IQM v2 extension section, so the file remains a valid IQM and other readers ignore what they do not recognise.
- Q: What happens to the sidecar files and the legacy read path? → A: The sidecar system is replaced, not retained. Existing assets are migrated once from their IQM and sidecar pair to embedded models, after which the sidecar files, the manifest `Morphs` field and runtime sidecar loading are removed.
- Q: Should clip names, frame ranges and rates be copied into the embedded data? → A: No. They already live in the IQM animation table; automatic tracks are keyed to those clips.
- Q: Should the embedded morph data carry only the packed runtime library, or must it also preserve the authoring data needed to re-edit and repack morphs from the model alone? → A: Runtime-only packed library: control names and order, prepacked deformations and automatic tracks. Raw deltas and target tables remain source/intermediate data used only by conversion.
- Q: Should the authoring tools write the finished IQM with embedded morphs directly during export, or should one separate conversion step pack morph data into an existing IQM? → A: One shared conversion step: exporters emit raw morph intermediates as scratch, and a single converter embeds them into the IQM and writes the finished model. Intermediates are not required deliverables.
- Q: After the current cast is converted, should the legacy sidecar reader stay in the repository as a supported offline migration tool, or be removed once the conversion is done? → A: One-time migration: convert the current cast during this feature, then delete the legacy-format reading code. Old sidecar packs are unsupported afterwards and must be regenerated from source exports.
- Q: If a model contains more than one embedded morph block, should loading reject the model as invalid rather than choosing one? → A: Reject the model as invalid and report the asset and cause.
- Q: Should the embedded morph block carry a fingerprint of the model's geometry to detect a same-vertex-count edit, or is the model always regenerated as one unit with no fingerprint? → A: No fingerprint. Conversion writes geometry and morph data together, external rewrites that drop the extension yield a morphless model, and load validates structure and vertex count only.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Export one self-contained actor model (Priority: P1)

A character artist exports a model with facial expressions and an animated clothing correction. Conversion writes one IQM containing the geometry, motion, morph controls, deformations and automatic tracks. No separate morph manifest or data file is produced as a deliverable — any raw morph intermediate is scratch consumed by conversion — and checking the selection reports the same capacity and omission information as before.

**Why this priority** — A single artifact cannot drift from its model, and the author no longer has to install or track a pair of companion files alongside every character.

**Independent Test** — Convert an export with one automatic correction and several manual expressions, verify that only the model file is produced, then load it and inspect its controls and animation.

**Acceptance Scenarios**:

1. **Given** a validated source with automatic and manual controls, **when** the artist converts it, **then** one IQM is produced containing the model and its complete morph library, with automatic controls first and manual controls in selection order.
2. **Given** a source that exceeds the 128-control capacity or contains an invalid target range, **when** conversion is attempted, **then** it identifies the excess or invalid control and leaves the last valid model unchanged.
3. **Given** a source with no shape keys, **when** the artist converts it, **then** the model is valid, contains no morph library, and loads as an actor without morphs.

---

### User Story 2 - Play morphs with unchanged behaviour (Priority: P1)

A scene author loads a character whose morph data is embedded and plays seated and standing clips while directing expressions. Automatic garment corrections follow their clips, manual expressions layer over them, and cues and transitions behave as they did with sidecar assets.

**Why this priority** — Embedding must be an asset packaging change only; every existing direction, preview and gameplay behaviour has to stay identical.

**Independent Test** — Play Idle, SitDown, SitIdle and StandUp with a seating correction while crossfading an expression, including paused, fractional-frame and looping moments, and compare with the sidecar baseline.

**Acceptance Scenarios**:

1. **Given** an embedded actor with up to 128 controls, **when** the Inspector and cues list its controls, **then** automatic controls are read-only, every manual control is addressable by name, and the controls appear once in the expected order.
2. **Given** a clip with automatic tracks, **when** it is played, paused, sped up, looped or blended with another clip, **then** correction weights and posed surfaces and outlines match the prior sidecar behaviour within the existing tolerances.
3. **Given** two instances of one embedded actor, **when** one sits and the other walks, **then** their weights remain independent, and rebuilding one actor resets only its temporary manual edits.
4. **Given** a manual cue or crossfade aimed at an automatic control, **when** it runs, **then** the existing ownership diagnostic is reported and no weight changes.

---

### User Story 3 - Migrate the existing cast without source files (Priority: P1)

A developer converts the repository's existing morph-bearing actors — manual and animated — from their current IQM and sidecar pairs to embedded models. No Blender or glTF source is needed because the IQM and sidecar together hold every control, deformation and track. After migration the actor manifests no longer name sidecars and the sidecar files are deleted; every converted actor loads and plays as before.

**Why this priority** — The sidecar system is being replaced, not supported alongside the new format. Existing assets must survive that removal.

**Independent Test** — Run migration over the current cast actors, confirm each produces a single embedded model with no sidecar files or manifest `Morphs` fields, then compare controls, weights and appearance against the pre-migration assets.

**Acceptance Scenarios**:

1. **Given** an existing IQM paired with a manual v1 or animated v2 morph sidecar, **when** migration runs, **then** it validates the pair (identity where the version carries it, mesh ranges, controls, clips and samples) and writes an embedded model whose library matches the sidecar's controls, deformations and tracks.
2. **Given** a morph-bearing actor manifest that names a sidecar, **when** migration succeeds, **then** its `Morphs` field is removed and the sidecar files are deleted, while `Id`, `Name`, `Model`, `Portraits`, `Textures` and `Sway` remain unchanged.
3. **Given** a corrupt, truncated or mismatched IQM and sidecar pair, **when** migration runs, **then** it reports the asset and cause without replacing the model or deleting the sidecar files.
4. **Given** a model with no morphs, **when** migration runs, **then** the model is left unchanged and remains valid.

---

### User Story 4 - Load morph data directly from the model (Priority: P2)

The engine loads an embedded actor from its model file alone. It reads the morph tables in place and passes the stored deformation block to graphics memory without rebuilding it, while an ordinary model with no embedded data still loads normally.

**Why this priority** — Removing the sidecar is only a win if loading also stops parsing, converting and repacking the data on every asset load.

**Independent Test** — Load a fixed embedded actor and compare the files opened, the deformation bytes uploaded and the temporary data created against the sidecar baseline.

**Acceptance Scenarios**:

1. **Given** an actor with embedded morph data, **when** it is loaded, **then** no morph companion file is opened, no symbolic metadata is parsed, no raw delta table is expanded, no deformation repack runs and no per-clip sample block is copied; the uploaded deformation bytes equal the stored block.
2. **Given** a model with no extension, an unrelated extension, or an extension this build does not recognise, **when** it is loaded, **then** it loads as an actor without morphs rather than failing.
3. **Given** an embedded morph block with a bad version, malformed tables or inconsistent counts, **when** it is loaded, **then** loading that actor reports the asset and cause and leaves all other actors available.

### Edge Cases

- A model with no extension, an unrelated extension or an unknown extension name is an ordinary morphless model.
- A model carrying more than one embedded morph block is invalid.
- An embedded library with zero controls is valid and equivalent to having no morphs; a missing automatic count or track data is invalid when automatic controls are declared.
- Duplicate, blank or whitespace-only control names, more than 128 controls, an automatic count outside the control count, out-of-order or out-of-bounds offset tables, a vertex count disagreeing with the model, and non-finite or out-of-range weights are invalid.
- Clip tracks must match the model's animation clips, frame counts and automatic count; missing tracks for a clip, or tracks for a clip that does not exist, are invalid.
- An external IQM tool that rewrites a model may drop the unknown extension; the result must load as a morphless model rather than a corrupt actor.
- Stale embedded data whose vertex count disagrees with a changed model must be rejected; re-exporting the model must regenerate its morph data alongside it.
- A single-frame clip holds its value, a looping clip interpolates from its last frame to its first, and a non-looping clip holds its endpoint, as before.
- A migration that cannot validate an IQM and sidecar pair must leave the source model and sidecars intact; a partially written model must never replace a valid asset.
- An actor manifest that still declares `Morphs` after migration must fail loudly rather than having the field ignored.
- One malformed actor must not deny the rest of the cast.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** — A converted actor model MUST be self-contained for morphs: its IQM file MUST carry the ordered morph control names (automatic controls first), the automatic control count, the position and normal deformation for every control over the affected vertices in the packed runtime form, and each animation clip's automatic weight track. Raw authoring deltas and target tables MUST NOT be embedded; editing and repacking use source exports. Loading, inspecting, cueing and playing the actor MUST NOT require any morph companion file.
- **FR-002** — Embedded morph data MUST use the IQM v2 extension mechanism. The model MUST remain a valid IQM v2 file whose geometry, skeleton, animations, extension bookkeeping, alignment and declared file size are correct. A reader that does not recognise the extension MUST still load the geometry and animations unchanged.
- **FR-003** — The embedded data MUST carry its own format version. Clip names, frame ranges, rates and order MUST come from the IQM animation table and MUST NOT be duplicated in the embedded data. Automatic tracks MUST be associated with those clips and cover their frame counts and the declared automatic control count. Assets with no morph library or no automatic controls MUST remain valid.
- **FR-004** — The actor manifest MUST remain the home of actor identity, paths and non-model configuration: `Id`, `Name`, `Model`, `Portraits`, `Textures` and `Sway`. The `Morphs` field and the sidecar concept MUST be removed; a manifest that declares a morph sidecar MUST fail loudly rather than being ignored.
- **FR-005** — Loading an embedded morph model MUST NOT open a morph companion file, parse symbolic metadata text, expand raw deltas into a temporary full float table, repack the deformations into a second representation, or copy each clip's weight block. Deformation data MUST reach graphics memory as stored; control names and tables MUST be read from the file's layout; clip tracks MUST reference the stored sample block.
- **FR-006** — All morph behaviour of specs 036, 037, 106 and 107 MUST be preserved: 0 through 128 controls, read-only automatic weights, clamped per-instance manual weights, cue ownership rules, crossfades, sampling at the current skeletal position including speed, pauses, fractional frames, looping and endpoints, cel and outline agreement, independent instances and rebuilt actors resetting temporary edits.
- **FR-007** — Embedded data MUST be validated independently at load before use: version, presence of at most one embedded morph block, table alignment and bounds, control count at most 128 with non-empty unique names, automatic count, vertex count consistency, monotonic offset table with in-bounds records, track coverage matching the model's clips and frame counts, and finite sample values within the valid weight range. Failures MUST name the asset and cause; unrelated actors MUST remain available.
- **FR-008** — The sidecar system MUST be replaced, not retained alongside the new format. Migration MUST convert every existing morph-bearing actor (manual v1 and animated v2) once using only its existing IQM and sidecar pair, without source authoring files, producing equivalent controls, automatic/manual split, deformations and tracks. Migration MUST validate the source pair before writing and MUST leave the model and sidecars untouched on failure. On success the actor manifest's `Morphs` field and both sidecar files MUST be removed. Once the current cast is converted, the legacy sidecar reading code MUST be deleted: runtime loading and conversion MUST NOT read `.morphs` or `.morphs.bin` files or accept a manifest `Morphs` field.
- **FR-009** — A single shared conversion step MUST serve every authoring path, writing the finished IQM from the base model and raw morph intermediates; exporters MAY emit intermediates as scratch, but the finished model is the only required output. Conversion MUST derive the embedded data from the exact IQM being written in one operation and retain prior authoring checks: automatic and manual control selection, exact-zero pair omission, normal-only retention, the 128-control limit, duplicate and blank names, target ranges within the corresponding IQM meshes without overlaps, finite deformations, and clip/sample consistency. Failures MUST identify the asset and offending control or clip and MUST leave the last valid output unchanged.
- **FR-010** — Freshly exported models with no morph data and models whose extension was dropped by another IQM tool MUST remain valid morphless models. Re-exporting a model MUST regenerate its morph data in the same operation. No geometry fingerprint is stored: load rejects structural inconsistency such as a mismatched vertex count, and geometry changed while preserving the extension is unsupported without regeneration.
- **FR-011** — Shared deformation and playback guarantees MUST remain: one deformation upload per loaded asset, independent weights per instance, no duplicated deformation bytes for a second instance, unweighted controls skipping deformation reads, and no recurring morph allocations in warm playback.
- **FR-012** — Authoring, manifest, format and conversion documentation MUST describe the single-file workflow, the one-time migration of existing assets, what remains in the actor manifest, and how to regenerate an actor; instructions describing the sidecar workflow MUST be removed.

### Key Entities *(include if feature involves data)*

- **Embedded morph library** — The ordered controls, automatic count, packed deformations and per-clip automatic tracks carried inside a model file.
- **Packed deformation block** — The per-vertex records consumed by the vertex stage, with exact-zero changes omitted and normal-only changes retained, stored in the model rather than rebuilt at load. Raw authoring deltas and target tables are not part of it.
- **Automatic weight track** — One clip's frame-aligned sequence of automatic control weights, associated with the model's own animation clip.
- **Actor manifest** — The actor's identity and configuration entry point (`Id`, `Name`, `Model`, `Portraits`, `Textures`, `Sway`); it declares no morph sidecar.
- **Legacy morph companion** — The pre-existing morph manifest and data pair, consumed only by the one-time migration and removed from the repository after the current cast is converted.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** — Every morph-bearing cast actor converts to one IQM with no morph sidecar files. Loading it exposes the same control names, automatic/manual split and ordering as the previous export; sampled automatic weights agree within 0.0001, and posed surfaces and outlines match. Models without morphs load unchanged.
- **SC-002** — For a fixed embedded asset, loading opens only the model file, performs no metadata text parse, allocates no temporary raw-delta table, performs no deformation repack and uploads a deformation block whose bytes equal the stored block. Models with an unrelated unknown extension or no extension load successfully as morphless actors.
- **SC-003** — Every existing morph-bearing cast actor migrates from its IQM and sidecar pair to a single embedded model without source authoring files. Its control names, ordering, automatic/manual split, sampled weights within 0.0001 and posed surfaces and outlines match the pre-migration assets; sidecar files and manifest `Morphs` fields are gone, and no runtime path reads a morph sidecar.
- **SC-004** — Every corruption class — unsupported version, duplicate embedded morph blocks, truncated or misaligned tables, out-of-bounds offsets, wrong vertex or track counts, duplicate or blank names, more than 128 controls, non-finite or out-of-range weights, missing tracks, a manifest declaring `Morphs` and a corrupt or mismatched migration input — fails loudly naming the asset and cause without reading outside the valid file or damaging the source, while all other actors load normally.
- **SC-005** — At 128 controls, the overlap test's weights and posed vertex changes agree with independent calculations within 0.0001 in both passes, a second instance is unchanged, clearing manual weights restores the unmodified pose, zero deformation bytes are duplicated between instances, and warm playback over 1,000 frames allocates no morph state.
- **SC-006** — Models carrying the extension remain valid IQM v2 files: declared size, alignment and offsets verify, and a reader unaware of the extension loads the geometry and animation unchanged. Models rewritten without the extension load as morphless actors rather than failing.

## Assumptions

- Only model-bound data moves into the model. Identity, paths, portraits, texture configuration and sway chains remain in the actor manifest; embedding sway chains is out of scope.
- The IQM v2 extension list is the chosen carrier. Only Sugoi and its authoring tools interpret the payload; unknown extensions are skipped.
- New exports use the embedded format exclusively, and the sidecar runtime path is removed rather than retained. Existing assets are migrated once from their IQM and sidecar pairs; the legacy reader is then deleted and old sidecar packs must be regenerated from source exports.
- Assets are regenerated by conversion tooling from source; packed data is not hand edited, and re-exporting a model regenerates its morph data in the same operation. Migration from existing IQM and sidecar pairs needs no source authoring files.
- The model is not a round-trip morph-authoring source. Raw deltas and target tables stay in source exports or conversion intermediates; the embedded data serves runtime loading and inspection only.
- The shared conversion step is the sole writer of embedded morph data; Blender and glTF exporters may keep raw morph intermediates as scratch and are not required to delete them, but those intermediates are not part of the shipped asset.
- Geometry and morph data are written together as one build artifact; no geometry fingerprint is stored. External tools that modify geometry while preserving the extension are unsupported and must regenerate the model.
- Existing limits and semantics from specs 036, 037, 106 and 107 remain in force, including 128 controls, timing, blending, ownership, preview/gameplay parity and allocation guarantees.
- This feature removes sidecar work at load; any measured performance improvement is acceptance evidence rather than a promised hardware speedup.
