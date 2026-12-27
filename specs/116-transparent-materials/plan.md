# Implementation Plan: Alpha transparency for static materials

**Branch**: `116-transparent-materials` | **Date**: 2026-12-27 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `specs/116-transparent-materials/spec.md`

## Summary

Add opacity support for static environments and props (glTF environments and prop assets).
Each material is classified into one of three runtime modes — opaque, hard cutout (mask) or
alpha-blended — from its declared glTF alpha mode, base-colour alpha and albedo-texture alpha
content. Texture preparation records a small `AlphaClass` summary per prepared texture and
persists it in the derived texture cache (header v3); material resolution applies the
clarified effective-alpha rules (exactly opaque materials stay opaque, binary-alpha textures
with full factor alpha become cutouts, near-opaque partial alpha blends). Static instancing
splits blended primitives into a separate per-zone transparent buffer, sorts them back-to-front
by squared camera distance, and draws them in a new blended pipeline after opaque static
geometry and actors. Opaque and mask materials keep the existing depth-writing pipeline and
gather path; opaque-only scenes and fixed-camera steady state are unchanged and allocate
nothing. Midori School is the reference case (glass, windows, frosted doors, fences and
mislabeled opaque walls).

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`)

**Primary Dependencies**: Existing dependencies only — `SDL3-CS` (SDL_gpu), `System.Numerics`,
`Prime`, existing ImGui bindings and xUnit test stack. No new NuGet packages or native
libraries. `glslc` is used once to rebuild the existing `shaders/static.frag.spv` from the
edited GLSL source.

**Storage**: No authored project/scenario/manifest change. The derived texture cache
(`FFS_TEXTURE_CACHE`) moves from header format v2 to v3 to persist the texture alpha summary;
existing v2 entries miss and are cleaned/regenerated once using the existing cache rules.
Key material, atomic write protocol and cleanup scope are unchanged.

**Testing**: Headless xUnit tests over pure functions and device-free fixtures (zero/undefined
device handles follow the existing `TestSupport` pattern), including allocation assertions via
`TestSupport.assertAllocatesNothing`; manual visual and performance validation of Midori
School in [quickstart.md](./quickstart.md); shader compilation with `glslc`.

**Target Platform**: Desktop Linux x64 via SDL3 GPU (same as existing build); headless checks
require no GPU.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: Opaque-only scenes keep their existing draw calls, submitted triangles
and rendered pixels; fixed-camera clean frames rebuild and upload nothing and allocate nothing;
camera movement with transparency present reorders only transparent instances and never touches
opaque staging/buffers; no per-frame heap allocation in the steady state. On the reference
desktop, Midori School frame time stays within 5% of the pre-change same-machine measurement
(spec SC-005). Transparent sorting uses an in-place insertion sort over a reused struct array
(near-linear under normal camera motion via temporal coherence).

**Constraints**: Three runtime opacity modes (`Opaque`, `Mask`, `Blend`); exact effective-alpha
classification rules from the 2026-12-27 clarifications; cutouts discard below cutoff and write
depth; blended surfaces depth-test against opaque depth, do not write depth, and composite
back-to-front; mixed opaque/transparent primitives in one part split per primitive; transparent
order approximates each blended primitive by its bounds centre (intersecting/large surfaces
accepted); static environments/props only (actors and 2D UI unchanged); existing PBR shading,
MSAA and output colour space preserved; no new user-facing settings; malformed opacity
declarations fail loudly with asset/material diagnostics.

**Scale/Scope**: Active-zone capacities remain as existing (32 props, 64 actors, up to 512
environment parts per zone). Midori School has 91 materials (19 declared `BLEND`), including
factor-alpha glass, texture-alpha glass, binary cutouts, near-opaque glass and fully opaque
walls/frames. Transparent counts are bounded by live blended submesh instances and are
pre-sized from the content-dirty full-scene registration pass, matching the existing
culling/instancing capacity discipline.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Extends existing modules only (`core/Gltf.fs`, `core/TextureCompression.fs`, `render/Texture.fs`, `render/Gpu.fs`, `render/StaticMesh.fs`, `world/EnvironmentAsset.fs`, `world/EnvironmentBatch.fs`, `world/Assets.fs`, `world/Zone.fs`, `screen/GameplayScreen.fs`, `shaders/static.frag`); no new subsystem, source module, dependency or manifest kind. Reuses the existing static shader, instance buffer, gather/upload contract and cache header reserved byte. |
| II. Fail Loudly | PASS | Unknown `alphaMode` raises a `gltf:` error naming source path, material and value (loader surfaces it as `LoadFailed`); invalid pixel lengths raise `invalidArg`; no silent fallback modes or name-based guesses. Existing invalid-asset failure paths are unchanged. |
| III. Spec-First | PASS | Derived from `specs/116-transparent-materials/spec.md` and its two 2026-12-27 clarifications; decisions recorded in [research.md](./research.md), [data-model.md](./data-model.md) and [contracts/](./contracts/). |
| IV. Data-Oriented Architecture | PASS | `[<Struct>]` `TransparentInstance` and existing structs; flat arrays and slot-map scans; per-submesh bounds stored contiguously; mutable transparent batch state localized to the zone-owned batch; no object graphs or per-instance heap wrappers. |
| V. Minimise GC Pressure | PASS | Reused `TransparentItems` array, pre-sized grow-only transparent `InstanceBuffer`, in-place insertion sort, indexed loops with no closures/lists; camera-only movement rewrites staging only when order changes; clean frames allocate nothing and are asserted headlessly. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design adds only per-material classification values,
one derived-cache header field, a second static pipeline state, and reused struct/array batch
storage. No constitution violation appears after the contracts and data model are fixed.

## Project Structure

### Documentation (this feature)

```text
specs/116-transparent-materials/
├── spec.md                  # Feature specification (clarified 2026-12-27)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (D1–D9)
├── data-model.md            # Phase 1 entities, fields, invariants and transitions
├── contracts/
│   ├── material-alpha.md    # glTF alpha parsing, alpha summary, cache v3 and classification
│   ├── static-rendering.md  # Shader uniform/alpha, blended pipeline state and draw order
│   └── static-batch.md      # Transparent split, sorting, capacities, gather/upload/render
├── quickstart.md            # Headless and manual Midori School validation
├── checklists/
│   └── requirements.md      # Spec quality checklist (16/16)
└── tasks.md                 # Phase 2 output (/speckit-tasks — NOT created here)
```

### Source Code (repository root)

```text
core/
├── Gltf.fs                    # Add AlphaMode DU; parse alphaMode/alphaCutoff (default Opaque/0.5),
│                              #   fail loudly on unknown mode; extend Material
└── TextureCompression.fs      # Add AlphaClass + pure analyzeAlpha scan; PreparedTexture.Alpha;
│                              #   cache header v3 (version 3, byte 10 alpha code, byte 11 reserved 0),
│                              #   read/write round-trip and validation
render/
├── Texture.fs                 # Material gains AlphaMode + AlphaCutoff; pure effectiveAlphaMode
│                              #   classifier; makeMaterial parameters; defaultMaterial Opaque
├── Gpu.fs                     # Shared static pipeline builder; new StaticBlendPipeline
│                              #   (depth test on, depth write off, SrcAlpha/OneMinusSrcAlpha/Add);
│                              #   add to Gpu context create/destroy
└── StaticMesh.fs              # Pack (metallic, roughness, alphaCutoff, alphaModeCode) into uFactors
world/
├── EnvironmentAsset.fs        # Add Bounds : Gltf.Bounds to LoadedSubmesh
├── Assets.fs                  # advanceCursor fills LoadedSubmesh.Bounds; resolveMaterial resolves
│                              #   albedo prepared AlphaClass and applies effectiveAlphaMode/cutoff;
│                              #   actor makeMaterial calls pass Opaque/0.5
├── EnvironmentBatch.fs        # TransparentInstance struct; separate TransparentBuffer/items;
│                              #   per-submesh opaque/transparent split in registration, counting and
│                              #   filling; bounds-centre depth sort; runs; camera pos; upload flags;
│                              #   reset/release; renderTransparent; stats totals
└── Zone.fs                    # gatherStatic forwards camera position
screen/
└── GameplayScreen.fs          # Pass state.Camera.Position to gatherStatic; call renderTransparent
                               #   after actors and before gizmo/UI
shaders/
├── static.frag                # Sample albedo alpha, mask discard, output alpha for Blend / 1.0 otherwise
└── static.frag.spv            # Recompiled with glslc (CopyShaders target unchanged)
test/
├── TestSupport.fs             # loadedSubmesh/residentAssetFromModel: real opaque Texture.Material
│                              #   (never Unchecked.defaultof) and submesh bounds from positions
├── GltfTests.fs               # alphaMode/alphaCutoff parsing, defaults, unknown-mode diagnostic
├── TextureCompressionTests.fs # analyzeAlpha cases; PreparedTexture.Alpha cache round-trip/v2 miss
├── TextureCacheCleanupTests.fs# v2/legacy header invalidation still cleans as stale
├── AssetsTests.fs             # material classification through resolveMaterial where feasible
├── EnvironmentBatchTests.fs   # transparent split, sort, camera reorder, culling/layers, runs,
│                              #   reset, stats, allocation/return contract; update gatherStatic calls
└── ZoneTests.fs               # updated gatherStatic call signature if touched
```

**Structure Decision**: Keep the existing flat domain-cluster layout and one-directional
compile order. `Gltf.AlphaMode` lives beside `Gltf.Material` in `core/Gltf.fs`;
`AlphaClass` and `analyzeAlpha` live in `core/TextureCompression.fs` beside the prepared-pixel
and cache types; runtime material classification (`effectiveAlphaMode`) lives in
`render/Texture.fs` because that module owns `Texture.Material` and is compiled after `Gltf`
and `TextureCompression`. Transparent batching stays in the existing zone-owned
`world/EnvironmentBatch.fs`; no new F# modules or `.fsproj` compile-order entries are added.
Shader source and compiled SPIR-V keep their existing names.

## Complexity Tracking

No constitution violations. The second pipeline state and separate transparent buffer are the
smallest changes that satisfy depth-correct blending, back-to-front ordering and the unchanged
opaque/zero-allocation contract; simpler alternatives (treating every `BLEND` as blended,
re-sorting every frame, or mixing transparent instances into the opaque buffer) were rejected in
[research.md](./research.md) and [contracts/](./contracts/).
