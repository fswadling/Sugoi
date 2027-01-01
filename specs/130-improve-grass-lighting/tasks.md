# Tasks: Directional grass lighting

**Input**: Design documents from `/specs/130-improve-grass-lighting/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/rendering.md, quickstart.md

**Tests**: Headless F# shading-rule tests are included because `plan.md` and
`contracts/rendering.md` require them for the pure reference math in `core/Grass.fs`; shader
behaviour is accepted with the `quickstart.md` fixtures. Combined lighting-response tests use
fixed representative inputs so individual math helpers cannot all pass while the rendered grass
stays flat.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story. All shader edits must be followed by recompiling the affected checked-in SPIR-V binaries with `glslc -Ishaders "shaders/<file>" -o "shaders/<file>.spv"`.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `render/`, `shaders/`, `test/`, `docs/`.

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the baseline is green and record the reference conditions before editing.

- [X] T001 Verify the baseline: run the `quickstart.md` shader comparison and `dotnet build`/`dotnet test` on the unmodified tree so the grass/layered SPIR-V binaries and `GrassTests` are known-good, and confirm the Spec 129 reference machine/benchmark route (`specs/129-procedural-grass/quickstart.md`) and existing lawn settings (Variation 0.62, Curvature 0.32, default sun elevation 54.74°) for the later SC-006 and yaw acceptance runs.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Add the internal shading parameters and pure reference math that every story consumes.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 Add the internal `[<Struct>] GrassShading` record, `defaultShading` and `validateShading : GrassShading -> Result<unit, string>` to `core/Grass.fs` with the fields, defaults and invariants in `specs/130-improve-grass-lighting/data-model.md` (RootShadeSparse 0.78, RootShadeDense 0.40, TipLighten 1.18, Transmission 0.55, LeafGain 1.60, PerBladeLean 0.10, CurvatureLean 0.45, ClumpLean 0.45, BandLow 0.58, BandHigh 0.78, BandSoftness 0.06, DiffuseFloor 0.15, SlopeBias 3.00); add a module-init fail-fast guard (`do match validateShading defaultShading with Ok () -> () | Error message -> failwith message`) so invalid built-in defaults fail loudly at startup; leave `GrassEffect`, `WindSettings`, DTOs and manifest format untouched; use the flat guard-first style from `AGENTS.md`.
- [X] T003 Add the pure reference functions `rootShading`, `bladeShading`, `transmission`, `celBand`, `pbrDiffuse`, `lightingVector` and `lightingNormal` to `core/Grass.fs` matching the formulas in `contracts/rendering.md` and `data-model.md`; `lightingVector` returns the pre-normalisation `worldNormal * supportBias + lean` and `lightingNormal = normalize (lightingVector ...)`; implement the full geometry-coherent `lightingNormal` (signature: `GrassShading -> Vector3 -> float32 -> float32 -> float32 -> float32 -> float32 -> Vector2 -> float32 -> Vector3` for shading, worldNormal, variation, curvature, identity, identity2, clump, windDirection, windBendRatio) including both static clump/curvature lean and the wind-bend term; `pbrDiffuse` uses `DiffuseFloor`; keep everything allocation-free and pure, using the flat guard-first style; no authored/persistence changes.
- [X] T004 Extend `test/GrassTests.fs` with tests for `defaultShading` passing `validateShading` and for `validateShading` rejecting non-finite values and each invariant violation (sparse <= dense, tip <= root, negative transmission, out-of-range per-blade weight, negative curvature/clump lean, unordered/out-of-range band edges, zero/over-wide softness, out-of-range `DiffuseFloor`, negative `SlopeBias`).

**Checkpoint**: Foundation ready — `dotnet test test/Sugoi.Tests.fsproj` passes with the new parameters and validation tests.

---

## Phase 3: User Story 1 - Direct the light across a flat lawn (Priority: P1) 🎯 MVP

**Goal**: Sun direction/colour/ambient edits visibly shape a painted lawn: the grass lighting normal follows the blades' coherent geometry orientation and responds to sun yaw (clump patches brighten/darken), clumps dominate over subtle per-blade differences, cel bands remain readable, and blade shapes/placement/coverage/colour are unchanged.

**Independent Test**: Flat evenly painted lawn, uniform mid-green, varied blade lean, zone wind strength 0, white sun at 45° elevation and at the default ~54.7° elevation, ambient 0.15, close camera looking down 60°; rotate only sun yaw 0°/90°/180°/270°/360° (PBR and cel). Run with **both default grass settings (Variation 0.50, Curvature 0.25) and existing lawn settings (Variation 0.62, Curvature 0.32)**. Clumps reverse relative brightness in both settings and both styles, 0° = 360°, blade positions stay fixed; sun elevation/colour/ambient edits and undo/redo appear on grass within one displayed frame.

### Tests for User Story 1

- [X] T005 [P] [US1] Extend `test/GrassTests.fs` with (a) `lightingNormal` static tests: unit length; upward bias on level ground; slope normals remain upward/readable; geometry linkage — the horizontal lean direction matches the coherent clump forward/yaw generated from the same `grassClump` value, and changing `clump` rotates the lean direction; `variation = 0` with curvature > 0 still produces non-zero horizontal lean; lean magnitude increases monotonically with `variation` and with `curvature`; clump weight dominates per-blade identity and per-blade difference stays subtle; no view input; (b) combined lighting-response tests using fixed representative inputs and the reference functions (`lightingNormal`, `rootShading`, `bladeShading`, `pbrDiffuse`, `celBand`, ambient 0.15, white sun) for both PBR and cel: default grass settings (0.50/0.25) at 45° and 54.74° elevations show directional brightness/band response; existing lawn settings (0.62/0.32) at 45° and 54.74° show directional response with a non-zero fraction of representative clump samples changing cel band; opposing clump lean with reversed sun reverses brightness ordering; overhead sun with rotating yaw gives identical illumination; zero wind and fixed light give identical repeated results; `pbrDiffuse` has minimum equal to `DiffuseFloor` and the neutral-fixture lighting-function linear sunlit-to-shaded ratio (ambient 0.15, white sun, over the full ndl 0..1 range, excluding transmission and matching root/tip shading) is at least the required **3:1** threshold (defaults give 1.15 / 0.30 = 3.83:1), while rendered contrast is separately asserted in the controlled numerical yaw sweep over sampled clumps across the four fixtures to be at least 1.5:1 across the complete sweep (observed ~1.55–2.25:1); any within-view numeric check requires >= 1.3:1 in at least one cardinal view per fixture (observed per-fixture best 1.56/1.40/1.98/1.65; per-direction range 1.06–1.98), with the remaining cardinal views subject to qualitative visual inspection only — neither 1.5:1 nor 3:1 is asserted within a single view, nor 1.3:1 in every direction; (c) opposing-slope combined test: two opposing 30° slopes, zero variation, maximum curvature=1, zero wind and a 45° sun aligned with the curvature direction must give measurably different ndl and cel bands (away-facing slope lower than facing slope), with both normals upward.

### Implementation for User Story 1

- [X] T006 [P] [US1] Extend `shaders/common/grass.glsl` with a geometry-coherent lighting-normal helper implementing `contracts/rendering.md` steps 2–5: derive `clumpYaw`/`clumpWidth`/`clumpTilt`/`sideC`/`forwardC` using the existing `grassClump(localPos.xz)` and mean identity 0.5, combine `curvature * CurvatureLean` and `variation * (0.55 + 0.35 * clump) * ClumpLean` along the coherent horizontal direction, scale by `horizontalScale` and `LeafGain`, add the subtle `PerBladeLean` identity perturbation, apply the supporting bias `worldNormal * (1 + SlopeBias * length(worldNormal.xz))` before normalizing (so level-ground bias is 1 and slopes gain supporting weight; no independent world-space directional field; static lean only; wind term added in T017).
- [X] T007 [P] [US1] Update `render/Grass.fs` `pushUniforms`: grow vertex staging to 400 bytes and append the `lean` vec4 at offset 384 = `(CurvatureLean, ClumpLean, LeafGain, PerBladeLean)`, pack `densityScale` at offset 368 as `(1 / candidateDensity, 1 / Grass.MaxSupportedDensity, Grass.defaultShading.SlopeBias, 0)`; grow fragment staging to 80 bytes with `shading = (RootShadeSparse, RootShadeDense, Transmission, TipLighten)` and `banding = (BandLow, BandHigh, BandSoftness, DiffuseFloor)` from `Grass.defaultShading`; push 400-byte vertex and 80-byte fragment uniform data; no other draw/buffer changes.
- [X] T008 [US1] Update `shaders/grass.vert`: declare the new `lean` vec4 in `GrassDraw`, rename the location-1 output from `vWorldNormal` to `vShadeNormal` and compute it with the T006 helper from the existing `restDir`, local `clump`, `variation`, `curvature`, `identity`/`identity2`; add `layout(location = 9) out float vDensity` (normalised evaluated density via `densityScale.y`); set neutral values on the ineligible/unselected off-screen path (`vShadeNormal = (0, 1, 0)`, `vDensity = 0`); update stage comments to describe the geometry-linked lighting normal; keep blade geometry, root placement, selection, wind displacement and LOD bit-for-bit equivalent; recompile `shaders/grass.vert.spv`.
- [X] T009 [US1] Update `shaders/grass-pbr.frag` and `shaders/grass-cel.frag`: rename the location-1 input to `vShadeNormal`, grow the `GrassFragment` uniform block to 80 bytes with `shading` and `banding` lanes, and use `ndl = clamp(dot(normalize(vShadeNormal), L), 0, 1)` for the PBR response `DiffuseFloor + (1 - DiffuseFloor) * ndl` and the cel three-band response using the new `BandLow`/`BandHigh` thresholds (keeping hard steps until T018); do NOT declare or use `vDensity` until T012 (`vDensity` is consumed in T013); keep Surface/Tinted/Custom colour sources, `vClump`, far fade and ground output unchanged; recompile `shaders/grass-pbr.frag.spv` and `shaders/grass-cel.frag.spv`.
- [ ] T010 [US1] Execute the US1 / SC-001 / SC-002 acceptance walkthrough in `quickstart.md` in editor and playback for both PBR and cel: rotate sun yaw 0°/90°/180°/270°/360° for all four combinations — default grass settings and existing lawn settings at both 45° and default ~54.7° elevation — (clumps reverse relative brightness, 0° = 360°, blade positions unchanged), verify in each single view that rendered PBR sunlit and shaded clumps are visually distinguishable in all four fixtures against the visual references (if measuring numerically, require >= 1.3:1 in at least one cardinal view per fixture, remaining views qualitative; the >= 1.5:1 sweep and 3:1 lighting-function checks are headless-only), and verify elevation/colour/ambient edits plus undo/redo appear within one frame; record pass/fail evidence in the quickstart result table.

**Checkpoint**: User Story 1 works and is independently testable with the flat-lawn fixtures; sun yaw visibly shapes both styles even under the existing lawn's settings; grass geometry and colour are unchanged.

---

## Phase 4: User Story 2 - See depth and sunlight through the tips (Priority: P2)

**Goal**: Grass shows sheltered darker bases (darkening with local density), lighter exposed tips, and a warm tip transmission glow that is the only view-dependent term; ambient-only retains depth and zero sun removes highlights.

**Independent Test**: Still dense green meadow just above blade height with a low sun ahead of and behind the camera; inspect root-to-tip shading in both directions; ambient-only quarter turns; fixed low sun with a half camera orbit around two clumps; painted density gradient at 25/50/100% of a nominal density at two blade heights (PBR and cel).

### Tests for User Story 2

- [X] T011 [US2] Extend `test/GrassTests.fs` (append sequentially to the same file) with reference tests for `rootShading` (monotone decreasing in density, sparse > dense ordering, no height/distance/quality inputs), `bladeShading` (bases darker than tips at every density; sparse root lighter than dense root), and the scalar `transmission` factor (zero at root, zero when looking away, monotone in `t` and `toward`, decreasing in `ndl` via the `(2 - ndl)` backlit factor, equal to `2 * Transmission` at `bladeT = toward = 1, ndl = 0`); plus combined backlit-tip response tests at 10° sun elevation for representative clumps of the default and existing-lawn settings, asserting the sun-facing view has higher combined PBR/cel tip light and warmer channel balance than the sun-behind view; zero `uLightColor` removal remains a shader-level assertion verified in T014 and accepted in T015.

### Implementation for User Story 2

- [X] T012 [US2] Declare `layout(location = 9) in float vDensity` in `shaders/grass-pbr.frag` and `shaders/grass-cel.frag` (the `GrassFragment` uniform block and uniform push were already updated in T007/T009); recompile both fragment binaries.
- [X] T013 [US2] Implement density-driven root shading and tip lightening in `shaders/grass-pbr.frag` and `shaders/grass-cel.frag`: `shadeFactor = mix(mix(RootShadeSparse, RootShadeDense, clamp(vDensity, 0, 1)), TipLighten, clamp(vBladeT, 0, 1))` multiplying the ambient + direct light term, using the `vDensity` varying from the vertex stage (evaluated density only; no height/distance/quality term); recompile both fragment binaries.
- [X] T014 [US2] Implement the tip-weighted, view-dependent warm transmission in `shaders/grass-pbr.frag` and `shaders/grass-cel.frag`: `toward = clamp(dot(-V, L), 0, 1)`, `transmission = Transmission * toward * toward * t * t * (2 - ndl)`, `light = uAmbient + uLightColor * (diffuseTerm + warm * transmission)` with warm `(1.0, 0.85, 0.6)`; ensure the only camera/view dependence is in `transmission`, zero `uLightColor` removes direct and transmission, and ambient-only retains the root-to-tip depth; recompile both fragment binaries.
- [ ] T015 [US2] Execute the US2 / SC-003 / SC-007 acceptance walkthrough in `quickstart.md` in editor and playback for both PBR and cel (low sun at 10° front/back: sun-facing view must have warmer and brighter combined tips than sun-behind view for default and existing-lawn settings, plus ambient-only quarter turns, camera orbit clump pattern vs warm tip glow, zero sun colour; painted density gradient at 25%, 50% and 100% of the same nominal density, repeated at two blade heights, verifying bases darken progressively and root shading at each density is unchanged between heights; bare gradient end ground unchanged); also recheck in the low-sun views that single-view PBR sunlit/shaded clumps are visually distinguishable (if measured numerically, >= 1.3:1 in at least one cardinal view per fixture, remaining views qualitative) against the visual references; record pass/fail evidence in the quickstart result table.

**Checkpoint**: User Stories 1 and 2 both work independently; root/tip depth, density root shading, tip transmission and shaded/sunlit contrast behave in both styles.

---

## Phase 5: User Story 3 - Follow gusts across the meadow (Priority: P3)

**Goal**: Moving wind-bent grass carries sunlight highlights continuously across patches/surfaces, stops on zero-response/zero-wind grass, and cel grass keeps distinct brightness bands with softened transitions that do not flicker during motion.

**Independent Test**: Fixed camera with side lighting; a crossing gust over two adjacent painted surfaces plus an adjacent zero-wind-response strip for 10 s; track highlights across the join; verify cel bands stay distinct without flicker; set zone wind strength to 0 and observe no moving highlights (PBR and cel).

### Tests for User Story 3

- [X] T016 [US3] Extend `test/GrassTests.fs` (append sequentially to the same file) with `celBand` tests (three distinct band levels 0.45/0.70/1.00, continuous transitions with no discontinuity inside the soft edges, monotone in `ndl`) and combined wind-response tests against the full `lightingNormal` reference: non-zero wind bend changes the lighting normal for individual responsive blades and changes PBR combined illumination for representative blades relative to zero wind; for cel, a representative population of blades must cross brightness bands across a spread of gust bend values (an individual blade may remain in the same band, e.g. still ndl 0.932 and bend ndl 0.977 are both band 1.00, which is expected); zero wind strength/response leaves the normal and combined illumination unchanged; the wind contribution is identical in world space **before normalisation** across placements with differing static clump orientations (use `lightingVector`: the wind-only delta is identical for both placements, and their `lightingVector` difference equals their static difference; do NOT assert that normalised-normal differences equal static differences, because normalisation is nonlinear), and after normalisation each blade's `lightingNormal` responds continuously and deterministically to the shared gust; moving wind with fixed light changes PBR illumination for representative blades and moves a representative cel population across bands while zero-wind fixed-light lighting is perfectly stable.

### Implementation for User Story 3

- [X] T017 [P] [US3] Add the wind-bend term to the blade lighting normal in `shaders/common/grass.glsl` and `shaders/grass.vert`: add `vec3(windDir.x, 0, windDir.y) * (bend / max(bladeHeight, 1e-4))` using the same world-space gust/strength/response bend that moves the geometry (zero when strength or response is zero), so highlights follow the bend and stay continuous across adjoining patches/surfaces; keep geometry displacement unchanged; the pure `lightingNormal` mirror was already completed in T003; recompile the affected grass SPIR-V binaries.
- [X] T018 [US3] Add a shared softened cel-band helper to `shaders/common/grass.glsl` implementing `0.45 + 0.25 * smoothstep(BandLow - w, BandLow + w, ndl) + 0.30 * smoothstep(BandHigh - w, BandHigh + w, ndl)` with `w = BandSoftness` and the `BandLow`/`BandHigh` values from the `banding` uniform, and use it in `shaders/grass-cel.frag` in place of the hard steps; keep PBR smooth and both styles on the same normal/density/transmission inputs; recompile `shaders/grass-cel.frag.spv` and any affected grass binaries.
- [ ] T019 [US3] Execute the US3 / SC-004 acceptance walkthrough in `quickstart.md` in editor and playback for both PBR and cel (crossing gust highlight continuity, zero-response strip still, cel distinct bands with no flicker during the gust, wind strength 0 stops moving highlights, and a boundary inspection of two independently positioned adjoining meshes during a gust: continuous gust movement must not be confused with identical lighting across the seam, and any static lighting difference must match the visible blade-lean difference); record pass/fail evidence in the quickstart result table.

**Checkpoint**: All three user stories are independently functional; wind highlights and cel banding behave in both styles.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, regression, performance and final validation across stories.

- [X] T020 [P] Update `docs/RENDERING_NOTES.md` grass section with the Spec 130 lighting model (geometry-coherent lighting normal, density root shading, tip transmission, cel banding thresholds, PBR `DiffuseFloor`, `GrassShading` defaults, 400-byte vertex/80-byte fragment uniform layout and parameter push).
- [X] T021 [P] Run the full shader comparison (`glslc -Ishaders` for grass shaders plus layered/static unchanged-binary check) and `dotnet build`/`dotnet test` for `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj`; fix any regressions or flat-style diagnostics in touched files.
- [ ] T022 Execute the SC-005 / FR-006 / FR-007 regression walkthrough in `quickstart.md` in editor and playback: existing meadow unchanged, Surface/Tinted/Custom across PBR/cel agree on highlight placement and colour sources, quality/distance walk shows no new seams/rings/bands, grass disabled ground matches pre-change, slopes/overhead/edges/ambient behave; confirm the geometry-linked lean direction matches the clump lean visually, check opposing 30° slopes at maximum curvature remain readable under a 45° sun, and recheck single-view PBR sunlit/shaded distinguishability (if measured numerically, >= 1.3:1 in at least one cardinal view per fixture, remaining views qualitative) against the visual references; record evidence.
- [ ] T023 Run SC-006 with the existing PBR benchmark fixture (`state/Benchmark.fs` selects `Lighting = Surface.Pbr`): the Spec 129 route (`--benchmark-final`, quality High, 1920 × 1080, 100 × 100 m meadow at 400 blades/m², fixed 60 s traversal, reference machine), verifying at least 95% of frames within 1/60 s with no new draws/samplers/textures or per-frame allocations; record that performance acceptance is PBR-scoped (cel shares the same draw/pipeline cost pattern and is covered by visual/regression acceptance) in `docs/RENDERING_NOTES.md` and the quickstart table. Do not run the benchmark twice expecting a cel run; extend tooling only if cel-specific benchmarking is later required.
- [ ] T024 Complete the `quickstart.md` validation end-to-end and fill in every result-table row (SC-001–SC-007; SC-006 is PBR-scoped, all other criteria PBR and cel) with observed evidence.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — start immediately.
- **Foundational (Phase 2)**: Depends on Setup completion — blocks all user stories (T002 → T003 → T004).
- **User Stories (Phase 3+)**: All depend on Foundational completion.
  - US1 (Phase 3) establishes the shared vertex/varying/uniform plumbing (including the 80-byte fragment and 400-byte vertex uniforms); it can run immediately after Foundational.
  - US2 (Phase 4) adds `vDensity` consumption and the depth/transmission terms on top of US1's shaders and uniform block; it must follow US1's T009 (and T007/T008).
  - US3 (Phase 5) adds the wind term to the vertex lighting normal from US1 and the softened cel bands on top of US2's fragment shading; finish US1's T008 and US2's T014 before T017/T018 as listed. Its test task (T016) appends to `test/GrassTests.fs` after T011 so the shared test file stays conflict-free.
- **Polish (Phase 6)**: Depends on all desired user stories being complete. T021–T024 depend on T019; T020 can run in parallel with T021.

### User Story Dependencies

- **User Story 1 (P1)**: Starts after Foundational. No dependency on US2/US3.
- **User Story 2 (P2)**: Starts after US1's shared shader plumbing (T009) and T007/T008; independently testable with the low-sun/ambient/gradient fixtures.
- **User Story 3 (P3)**: Starts after US1's vertex lighting normal and US2's fragment lighting structure; independently testable with the gust/cel fixtures.

### Within Each User Story

- Tests (reference math) may be written after the reference functions exist and must fail/pass against the reference formulas before shader acceptance.
- Shader helper/common → vertex varyings/uniforms → fragment use → compile SPIR-V → visual acceptance.
- Each shader edit recompiles its checked-in `.spv` before acceptance.
- Story acceptance completes before moving to the next priority's acceptance.

### Parallel Opportunities

- T005 (static/combined `lightingNormal` tests), T006 (common GLSL helper) and T007 (render uniform packing) touch different files and can run in parallel.
- T011 (US2 reference tests) and T016 (US3 reference tests) both edit `test/GrassTests.fs`; append them sequentially (they are not `[P]`) so parallel story work never collides on that file, although either can be drafted once T003 exists. T017 (wind lighting normal) touches `grass.vert`/`grass.glsl`; T020 (docs) and T021 (verification commands) touch disjoint files and can run in parallel.
- Tasks without `[P]` that share `test/GrassTests.fs` (T005 → T011 → T016) must be applied in ID order.
- Within a phase, tasks without [P] share a file or depend on a prior task's symbols and should be done in ID order.

---

## Parallel Example: User Story 1

```bash
# After T002–T004 complete, these three can run together:
Task: "T005 [US1] Extend test/GrassTests.fs with static/combined lightingNormal tests"
Task: "T006 [US1] Extend shaders/common/grass.glsl with geometry-coherent lighting-normal helper"
Task: "T007 [US1] Update render/Grass.fs pushUniforms densityScale/lean/fragment lanes"
# Then sequential:
Task: "T008 [US1] Update shaders/grass.vert varyings/geometry-coherent lighting normal and recompile"
Task: "T009 [US1] Update grass-pbr.frag/grass-cel.frag diffuse response and recompile"
```

## Parallel Example: Across Stories

```bash
# After US1 completes, US2 shader work and its reference tests touch different files:
Task: "T012–T014 US2 fragment vDensity/root/transmission work"
Task: "T011 [US2] root/tip/transmission reference tests (append to test/GrassTests.fs)"
# After US3 prerequisites, shader work and reference tests touch different files:
Task: "T017 [US3] wind-bend lighting normal (shaders/grass.vert, shaders/common/grass.glsl)"
Task: "T016 [US3] celBand/wind combined reference tests (append to test/GrassTests.fs after T011)"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 (baseline) and Phase 2 (shading parameters/reference math).
2. Complete Phase 3 (US1): geometry-coherent lighting normal, varying/uniform plumbing, PBR `DiffuseFloor` response and cel threshold bands for both styles.
3. **STOP and VALIDATE**: run the flat-lawn yaw/elevation/colour/ambient/undo fixtures with both default and existing lawn settings at 45° and ~54.7° in editor and playback; confirm blade geometry/colour unchanged and PBR contrast matches the visual references.
4. This delivers the core "sun visibly shapes the grass" value with no persistence changes.

### Incremental Delivery

1. Setup + Foundational → parameters and validation green.
2. US1 → yaw-responsive, geometry-linked clump lighting (MVP), test independently.
3. US2 → density root shading, tip lightening, warm view-dependent transmission, ambient/zero-sun invariants; test independently.
4. US3 → wind-following highlights and softened cel banding; test independently.
5. Polish → docs, regression, PBR-scoped SC-006 performance rerun and full quickstart results.
6. Each story adds visible behaviour without breaking previous stories or ground/other surfaces.

---

## Notes

- [P] tasks = different files, no dependency on each other.
- All extensions to `test/GrassTests.fs` append to the same file and are sequenced T005 → T011 → T016 (only T005 is `[P]` within its phase).
- Every shader edit must recompile its `.spv` with `glslc -Ishaders` and be byte-compared in T021; layered/static binaries must stay unchanged.
- No authored settings, DTO, manifest format, editor, paint, wind or quality changes are permitted in any task (FR-007).
- Do not change blade geometry, root placement, selection, wind displacement or LOD (FR-001); only the lighting inputs/outputs change.
- The lighting lean direction MUST follow the actual coherent blade geometry orientation and curvature (mean identity yaw/tilt from the shared clump field), not an independent directional field; curvature lean exists even at `variation = 0`.
- Cel yaw acceptance MUST pass with both default grass settings and existing lawn settings (Variation 0.62, Curvature 0.32) at 45° and ~54.7° elevation; combined-response tests are required, not only per-helper tests.
- Keep both PBR and cel fragment shaders on the same lighting normal/density/transmission inputs; only the diffuse response differs (smooth floor ramp vs softened bands).
- SC-006 performance acceptance is PBR-scoped using the existing `Benchmark.fs` PBR fixture; cel is covered by visual/regression acceptance rather than a second benchmark run.
- Commit after each task or logical group; stop at each story checkpoint to validate independently.
