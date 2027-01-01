# Tasks: Configurable grass colour contrast

**Input**: Design documents from `/specs/131-grass-colour-contrast/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/rendering.md, contracts/authoring.md, quickstart.md

**Tests**: Headless F# tests are included because `plan.md`, `data-model.md` and `contracts/` require them for the pure contrast model, its reference mirror, the manifest format 13 rules and the shared-definition edit semantics; GPU-only behaviour is accepted with the `quickstart.md` fixtures. All shader edits must be followed by recompiling the affected checked-in SPIR-V binaries with `glslc -Ishaders "shaders/<file>" -o "shaders/<file>.spv"`.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `render/`, `shaders/`, `world/`, `editor/`, `test/`, `docs/`.

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the baseline is green and capture the pre-change references before editing.

- [ ] T001 Verify the baseline and capture pre-change references: run the `quickstart.md` shader comparison, `dotnet build Sugoi.fsproj`, `dotnet build test/Sugoi.Tests.fsproj` and `dotnet test test/Sugoi.Tests.fsproj` on the unmodified tree; capture matched pre-change views of the default and bundled-lawn grass definitions in both lighting styles (for SC-001); confirm the Spec 129 reference machine and PBR benchmark route (`specs/129-procedural-grass/quickstart.md`) and note that a duplicated second grass definition is the paired fixture for SC-002.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Add the authored contrast record, defaults, ranges, validation and reference mirror that every story consumes.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 Add `[<Struct>] GrassContrast` and `defaultContrast` to `core/Grass.fs` per `specs/131-grass-colour-contrast/data-model.md` §1: fields `ClumpBrightness` 0.88, `ClumpContrast` 0.24, `ColourGrouping` 0.6, `ColourPatchScale` 0.18, `WarmTint = Vector3(1.0f, 0.85f, 0.6f)`, `Shading = defaultShading`; add the range constants (`clumpBrightnessRange 0.5..1.25`, `clumpContrastRange 0..0.75`, `colourGroupingRange 0..1`, `colourPatchScaleRange 0.02..1.0`, `warmTintRange 0..1`, plus the shading/shaping ranges in the table); keep `GrassShading`/`defaultShading` field names and defaults unchanged; flat guard-first style from `AGENTS.md`.
- [X] T003 Add `validateContrast : GrassContrast -> Result<unit, string>` (finite and in-range for every colour clump field and every `WarmTint` component, then delegate to `validateShading`), add the upper bounds to `validateShading` (`RootShadeSparse/RootShadeDense <= 1`, `TipLighten <= 3`, `Transmission <= 2`, `LeafGain <= 8`, `CurvatureLean/ClumpLean <= 2`, `BandLow/BandHigh <= 0.99`, `DiffuseFloor <= 0.95`, `SlopeBias <= 8`) keeping every existing ordering invariant, add the module-init fail-fast guard for `defaultContrast`, add the pure reference mirror `clumpColour (contrast: GrassContrast) (colourClump: float32) (variation: float32)` = `mix 1.0 (brightness + contrast * colourClump) variation` to `core/Grass.fs`, and add `Contrast : GrassContrast` to `GrassEffect` with `defaultEffect` setting `Contrast = defaultContrast` and `validateEffect` calling `validateContrast effect.Contrast` (update any `GrassEffect` construction/equality in the same file that the new field breaks).
- [X] T004 Extend `test/GrassTests.fs` for the foundational model: `defaultContrast` passes `validateContrast` and equals the documented constants (0.88, 0.24, 0.6, 0.18, (1.00, 0.85, 0.60) and the 13 `defaultShading` fields); `validateContrast` rejects non-finite and each out-of-range colour clump/tint value and each extended `validateShading` upper bound; `clumpColour` is the identity at `variation = 0`, uniform across clumps at `ClumpContrast = 0`, monotone in `ClumpContrast`, and meets the SC-002 ratios from the mirror (minimum contrast extremes equal within 5%; maximum contrast ratio at least 1.4); changing `Contrast` leaves `candidateLatticeDensity`, selection thresholds and binding evaluation unchanged (FR-008); fix existing tests whose `GrassEffect` literals or `defaultEffect` assertions need the new field.

**Checkpoint**: Foundation ready — `dotnet test test/Sugoi.Tests.fsproj` passes with the authored record, its validation and mirror tests; nothing rendered has changed yet.

---

## Phase 3: User Story 1 - Tune how strongly grass clumps differ in colour (Priority: P1) 🎯 MVP

**Goal**: The four clump colour contrast values are editable in the Shaders panel's Grass section, drive the vertex stage through a new uniform lane, preview live, commit one undo step with reset support, and appear identically in every placement of the shared definition while a differently configured definition stays unchanged.

**Independent Test**: Two grass definitions side by side (one edited, one at defaults) with equal light, height and density, wind off: contrast at minimum makes the edited surface's neighbouring clumps uniformly coloured, raising it increases the brightness difference monotonically to at least 1.4× at the maximum, with the unedited definition never changing; repeat for Surface, Tinted and Custom colour.

### Implementation for User Story 1

- [X] T005 [P] [US1] Update `shaders/common/grass.glsl`: give `grassColourClump` a patch-scale argument (`grassColourClump(vec2 worldXZ, float scale)` multiplying `worldXZ * scale`), keep its fixed offset `(23.7, 11.3)` and seed `19.0`, and leave `grassClump` at its fixed 0.21 frequency; no other helper changes.
- [X] T006 [US1] Update `shaders/grass.vert` per `contracts/rendering.md`: add the `colourClump` vec4 to the `GrassDraw` block (byte 400 = `ClumpBrightness, ClumpContrast, ColourGrouping, ColourPatchScale`); compute `colourField = grassColourClump(localPos.xz, draw.colourClump.w)`, `colourClump = mix(clump, colourField, draw.colourClump.z)` and `vClump = mix(1.0, draw.colourClump.x + draw.colourClump.y * colourClump, variation)`; keep blade geometry, root placement, selection, LOD and wind unchanged; recompile `shaders/grass.vert.spv`.
- [X] T007 [US1] Update `render/Grass.fs` `pushUniforms`: grow `vertexStaging` to 416 bytes, write the new vertex lane at byte 400 = `(ClumpBrightness, ClumpContrast, ColourGrouping, ColourPatchScale)` from `effect.Contrast`, switch `densityScale.z` (byte 368 offset 8) to `effect.Contrast.Shading.SlopeBias` and the `lean` lane (byte 384) to `effect.Contrast.Shading` `(CurvatureLean, ClumpLean, LeafGain, PerBladeLean)`, and push `416u` vertex bytes; leave the fragment lanes on `Grass.defaultShading` until T011; no other draw or buffer changes.
- [X] T008 [US1] Add the colour contrast editor controls to `drawGrass` in `editor/SurfaceEditor.fs`: a **Colour contrast** group with four drag rows (average brightness 0.5–1.25, contrast 0–0.75, patch scale 0.02–1, shape grouping 0–1) using `dragBindingValue` and `commitGrass`/`previewGrass` so dragging previews and release commits one undo step, plus a **Reset contrast to defaults** button committing `{ effect with Contrast = Grass.defaultContrast }` in one undo step that does nothing when the contrast already equals the defaults; draw the rows regardless of the Enabled checkbox; follow the existing grass-row labels showing names and ranges.
- [ ] T009 [US1] Run the US1 / SC-002 acceptance walkthrough in `quickstart.md` for both PBR and cel: paired definitions, contrast 0 → uniform clumps, monotone rise to the 1.4× ratio at maximum, brightness/patch scale/grouping effects, all three colour modes, the unedited definition unchanged, the two-zone/env-part propagation step, and the quickstart's SC-001 pre-change comparison check; record pass/fail evidence in the result table.

**Checkpoint**: User Story 1 works and is independently testable; colour contrast is authored per definition and the pre-change look is unchanged at defaults.

---

## Phase 4: User Story 2 - Tune the shading contrast from dark roots to luminous tips (Priority: P2)

**Goal**: Root/tip shading, transmission strength and backlight tint, the smooth diffuse floor, the banded thresholds/softness and the lighting-shaping lean/slope values are editable in the same Grass section and drive the fragment and vertex stages through the authored record.

**Independent Test**: With a still meadow and a low sun, change each shading contrast and lighting-shaping control in turn and confirm the described region (bases, tips, backlit tips, shaded grass, band edges, lean ordering) moves in the predicted direction within one displayed frame in both styles.

### Implementation for User Story 2

- [X] T010 [P] [US2] Update `shaders/grass-pbr.frag` and `shaders/grass-cel.frag` per `contracts/rendering.md`: add the `warmTint` vec4 at byte 80 to the `GrassFragment` block and replace the literal `vec3 warm = vec3(1.0, 0.85, 0.6)` with `vec3 warm = grassParams.warmTint.rgb`; keep the shading/banding equations, colour modes, far fade and gamma unchanged; recompile `shaders/grass-pbr.frag.spv` and `shaders/grass-cel.frag.spv`.
- [X] T011 [US2] Update `render/Grass.fs` `pushUniforms`: switch the fragment `shading` lane (byte 48) and `banding` lane (byte 64) from `Grass.defaultShading` to `effect.Contrast.Shading`, grow `fragmentStaging` to 96 bytes, write the new lane at byte 80 = `(WarmTint.r, WarmTint.g, WarmTint.b, 0)`, and push `96u` fragment bytes; leave `Grass.defaultShading` itself in place (it stays the source of `defaultContrast` and the reference math) — only the `pushUniforms` reads are replaced.
- [X] T012 [US2] Add the remaining editor controls to `drawGrass` in `editor/SurfaceEditor.fs`: a **Shading contrast** group (sparse root shade 0.01–1, dense root shade 0.01–1, tip lighten 1–3, transmission 0–2, backlight colour via `ImGui.colorEdit3` 0–1, minimum direct light 0–0.95, band low 0.01–0.99, band high 0.01–0.99, band softness 0.001–half the band spacing) and a **Lighting shaping** group (curvature lean 0–2, clump lean 0–2, leaf gain 0.01–8, per-blade lean 0–0.5, slope bias 0–8), all as drag rows through `dragBindingValue` and `commitGrass`/`previewGrass`; the backlight colour uses the same preview/commit pattern as the existing tint and custom colour pickers; rows show names and ranges and draw regardless of the Enabled checkbox and under both lighting styles.
- [ ] T013 [US2] Run the US2 / SC-003 acceptance walkthrough in `quickstart.md` for both PBR and cel: sparse/dense root shade direction with ground unchanged, tip lighten, transmission at minimum removing the glow, backlight colour changing only glowing tips, band thresholds/softness (cel) and minimum direct light (PBR), curvature/clump lean raising the sun- versus away-leaning brightness difference with no blade moving, slope bias brightening only the slope's sunny side, lean minimum behaviour, and editing while grass is disabled; record pass/fail evidence in the result table.

**Checkpoint**: User Stories 1 and 2 both work independently; every contrast and lighting-shaping value is authored and live.

---

## Phase 5: User Story 3 - Trust that the change is safe to share and reopen (Priority: P3)

**Goal**: Contrast and lighting-shaping values round-trip through `project.manifest` format 13, format 12 opens with defaults, invalid or missing newer-format values are refused naming the definition and setting, and editing never rebuilds or moves grass.

**Independent Test**: Save/reopen edited values; open a format 12 project and compare against pre-change captures; duplicate a definition; register a scenario; feed out-of-range, missing-block and missing-field manifests.

### Implementation for User Story 3

- [X] T014 [US3] Update `world/Project.fs` per `contracts/authoring.md`: bump `projectVersion` to 13; add `GrassShadingDto` (13 required floats) and `GrassContrastDto` (`ClumpBrightness`, `ClumpContrast`, `ColourGrouping`, `ColourPatchScale`, `WarmTint : Vec3Dto`, `Shading : GrassShadingDto`); add `Contrast : GrassContrastDto option` to `GrassDto`; extend `toGrassDto`/`ofGrassDto` (encode always writes `Some`, decode maps `None` to `Grass.defaultContrast` for version 12 and refuses it for version 13 with a message naming the definition, threading the definition name into the grass conversion); accept `Version 12` and `Version 13` in `ofProject` and reject others with the unsupported-version message; keep all other DTOs unchanged.
- [X] T015 [US3] Update the bundled `project.manifest` to format 13 with the grass definition's `Contrast` block at the documented defaults (generate it from `Project.encode` to guarantee field/format agreement), and update any test fixture project text that must stay at format 12 (intentional legacy fixtures) or move to format 13.
- [X] T016 [US3] Extend `test/GrassIntegrationTests.fs` and update `test/ProjectTests.fs`: format 13 round-trips edited contrast and shading values; a format 12 text loads with `Grass.defaultContrast`; a format 13 text missing the `Contrast` block is refused naming the definition; a `GrassContrastDto` or `GrassShadingDto` missing one field is refused naming the definition and setting; an out-of-range value is refused naming the definition and setting; the version gate rejects format 11 and writes format 13; fix existing DTO literals and version expectations (`Version = 12` records, the "format 11 rejected / format 12 required" test).
- [X] T017 [US3] Add shared-definition edit tests in `test/ShaderLibraryTests.fs` / `test/SelectionTests.fs`: a contrast or lighting-shaping edit through the global edit helper produces one undo step and restores on undo/redo; a contrast-violating composition (e.g. `ClumpContrast` out of range or `TipLighten` below its root) is refused with a diagnostic naming the definition and setting and leaves the definition, history and project unchanged; committing a value equal to the current one creates no history entry and no project write; reset restores every contrast/default value in one step and is a no-op at defaults while leaving enablement, bindings, slope, colour mode, tint and custom colour unchanged; duplicating a definition carries its contrast; renaming preserves it.
- [ ] T018 [US3] Run the US3 acceptance walkthrough in `quickstart.md` for SC-004, SC-005 and SC-007 for both styles where relevant (drag release = one step; equal-value no-op; reset and undo; save/reopen; duplicate; registered scenario; rename; invalid value / missing block / missing field refusal with the last accepted scene and history usable; format 12 opens with defaults and saves 13); record pass/fail evidence in the result table.

**Checkpoint**: All three stories work independently; values persist and legacy projects open unchanged.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, regression checks and the final acceptance sweep across all criteria.

- [X] T019 [P] Update `docs/RENDERING_NOTES.md` (grass section: contrast and lighting-shaping values are authored on the shared definition, the two new uniform lanes, format 13); update `docs/PROJECT_STRUCTURE.md` (manifest format 12 → 13 note and any affected module comments).
- [ ] T020 Run the final validation sweep per `quickstart.md`: shader compilation comparison for the three grass shaders (recompiled binaries match; layered/static binaries unchanged), full `dotnet test` suite, bundled manifest open/verify, the SC-001 post-change capture comparison against T001 references, and the SC-006 check (contrast edits leave blade count/positions/selection/resident data unchanged, edited look appears by the next displayed frame, PBR benchmark retains ≥ 95% of frames within 1/60 s); record all results.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — can start immediately.
- **Foundational (Phase 2)**: Depends on Setup completion — BLOCKS all user stories (T002 → T003 → T004; T004 needs both T002 and T003).
- **User Stories (Phase 3–5)**: All depend on Foundational completion.
  - US1 and US2 both edit `render/Grass.fs` and `editor/SurfaceEditor.fs`, so they run in priority order (US1 → US2); their shader files are independent (`shaders/common/grass.glsl` + `grass.vert` vs `grass-pbr.frag` + `grass-cel.frag`).
  - US3 depends on Foundational and on the authoring surface existing; it can start after Phase 2 but its T016/T017 checks are only meaningful once T007 and T011 have wired the uniforms.
- **Polish (Phase 6)**: Depends on all desired user stories being complete.

### User Story Dependencies

- **User Story 1 (P1)**: After Foundational; no dependencies on other stories.
- **User Story 2 (P2)**: After Foundational; touches the same two files as US1 (`render/Grass.fs`, `editor/SurfaceEditor.fs`) so complete US1 first.
- **User Story 3 (P3)**: After Foundational; touches `world/Project.fs`, fixtures and tests, disjoint from US1/US2 implementation files but validates their values end to end.

### Within Each User Story

- Foundational: record (T002) → validation/mirror/effect fields (T003) → tests (T004).
- US1: `grass.glsl` (T005) → `grass.vert` + recompile (T006) → uniform push (T007) → editor rows (T008) → walkthrough (T009).
- US2: fragment shaders + recompile (T010) → uniform push (T011) → editor rows (T012) → walkthrough (T013).
- US3: codec (T014) → manifest/fixtures (T015) → tests (T016, T017) → walkthrough (T018).

### Parallel Opportunities

- T005 (`shaders/common/grass.glsl`) and T010 (`shaders/grass-pbr.frag`, `shaders/grass-cel.frag`) touch disjoint shader files and can be written in parallel.
- T002 (record/defaults) is a single task; T012 (editor shading rows) is independent of T014 (codec) and can run beside it.
- T019 (docs) can run beside any late task; T016 and T017 touch different test files and can run in parallel.

---

## Parallel Example: User Story 1 shader work

```bash
# Independent shader edits for US1 and US2 (disjoint files):
Task: "Update shaders/common/grass.glsl patch-scale argument (T005)"
Task: "Add warmTint lane to shaders/grass-pbr.frag and shaders/grass-cel.frag (T010)"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup (baseline + pre-change captures).
2. Complete Phase 2: Foundational (authored record, validation, mirror, tests).
3. Complete Phase 3: User Story 1 (vertex lane, editor colour contrast rows, reset, walkthrough).
4. **STOP and VALIDATE**: run US1's independent test and the quickstart SC-001/SC-002 checks.
5. Demo with the clump contrast controls working per definition.

### Incremental Delivery

1. Complete Setup + Foundational → the model exists and validates; rendering unchanged.
2. Add US1 → clump colour contrast authored, live and reversible (MVP).
3. Add US2 → shading contrast and lighting shaping authored in the same section.
4. Add US3 → format 13 persistence, legacy defaults, invalid-file refusal and edit semantics tested.
5. Polish → docs, shader binary comparison and full acceptance sweep.

---

## Notes

- [P] tasks = different files, no dependencies.
- [Story] label maps a task to its user story for traceability.
- Every shader edit recompiles its checked-in `.spv`; the layered/static binaries must stay unchanged.
- Defaults must be byte-for-byte the removed constants; SC-001 compares against T001 captures.
- Record pass/fail evidence for every `quickstart.md` criterion in the result table.
