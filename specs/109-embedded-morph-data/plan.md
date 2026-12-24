# Implementation Plan: Embedded Morph Data in IQM Models

**Branch**: `109-embedded-morph-data` | **Date**: 2026-12-24 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/109-embedded-morph-data/spec.md`

## Summary

Move actor morph data out of the `.morphs` + `.morphs.bin` sidecar pair and into the IQM v2 extension list. The shared Python converter validates raw authoring input, packs the same sparse deformation block the vertex shader already reads, and appends the extension while preserving the base IQM unchanged. The runtime reads names, clip tables, the packed deformation block and flat sample block directly, uploads the deformation slice as stored and samples one flat weight array. Existing cast assets are migrated once from their current IQM and sidecar pairs; the manifest `Morphs` field, sidecar files, legacy reader and old tests are then removed. Actor identity, paths, portraits, texture configuration and sway remain in the manifest. No shader, binding or per-frame interface changes.

## Technical Context

**Language/Version**: F# on .NET 10, Python 3. Existing Prime, SDL3 GPU and ImGui interfaces. No new runtime dependencies.

**Primary Dependencies**: Existing `Iqm`, `Gpu`, `Actor`, `ActorRender`, `ActorAsset` and `Assets` modules; Python standard library (`struct`, `hashlib`, `argparse`, `unittest`) and existing authoring scripts. No third-party packages.

**Storage**: IQM v2 file extension carrying one Sugoi morph payload (name `SUGM`, payload version 1); actor manifest remains s-syntax. Existing sidecars are read only by a temporary migration tool and deleted after migration. No new persistent store.

**Testing**: xUnit headless (`dotnet test`), Python `unittest` (`python3 -m unittest discover -s tools/tests`), and one-time migration verification against the current Akane/Natsuki/Rei/Shinji assets. No GPU capture or shader recompilation is needed because the vertex layout, shader and bindings are unchanged. Existing allocation tests continue to cover warm playback.

**Target Platform**: Linux desktop development host; desktop game/editor as configured for the repository.

**Project Type**: Desktop game with an in-engine editor.

**Performance Goals**: Loading an actor opens only its model file, performs no sidecar read, no symbolic metadata parse, no raw-delta expansion, no deformation repack and no per-clip sample copy. The deformation block uploads as an IQM byte slice; the flat automatic sample block is decoded once; warm playback allocates no morph state.

**Constraints**: IQM v2 compatibility and 4-byte minimum alignment (16-byte payload section alignment); at most 128 controls; finite position/normal delta bits; sample weights in [0,1]; no geometry fingerprint or cross-file hash; at most one embedded morph block; one shared conversion step writes the finished model atomically; legacy sidecar reading code is removed after migration; manifest declares no `Morphs` field; build and tests must stay warning-free.

**Scale/Scope**: Four current morph-bearing actors (Akane and Shinji manual v1; Natsuki and Rei animated v2); large models up to tens of megabytes; up to 128 controls; converter changes in `tools/morphs_to_sugoi.py` plus a temporary migration script; runtime changes in `core/Iqm.fs`, `world/ActorAsset.fs`, `world/Assets.fs`, `world/Actor.fs`, `world/ActorRender.fs` and `render/Gpu.fs`; documentation in `tools/README.md`, `assets/README.md`, `README.md`.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

- **I. Minimalism** — PASS. The feature deletes the sidecar manifest model, its parser/validation/packing code and the manifest field rather than adding a second format. One shared converter reuses the existing packer logic; the IQM extension format is a fixed set of tables, and no new F# module is needed.
- **II. Fail Loudly** — PASS. Conversion rejects invalid sources before atomic replacement; loading validates the extension header, tables, names, clip coverage and sample ranges and reports the asset and cause; one bad actor is isolated by the existing scan path. Stale geometry without regeneration is explicitly unsupported.
- **III. Spec-First** — PASS. This is `specs/109-embedded-morph-data`; FR-001 through FR-012 are traced in the plan and validation guide.
- **IV. Data-Oriented Architecture** — PASS. The packed sparse record layout and flat sample block stay contiguous; `MorphPlayback` references one flat sample array plus clip offsets rather than an array of copied per-clip arrays. The CPU reads tables directly.
- **V. Minimise GC Pressure** — PASS. The hot playback loop reads flat arrays with no allocations; load-time allocations shrink (no symbolic parse, no float-array expansion, no repack, no per-clip copies). Existing `assertAllocatesNothing` tests stay in place.
- **Narrative subsystem (N-I…N-V)** — N/A. No narrative engine, cue history or rules change; cue control names and ownership remain identical.

No violations. Complexity Tracking is empty.

## Project Structure

### Documentation (this feature)

Phase 0 [research](research.md) records the decisions and alternatives. Phase 1 defines the [data model](data-model.md), the [IQM extension contract](contracts/iqm-morph-extension.md), the [conversion contract](contracts/morph-conversion.md) and the [validation guide](quickstart.md). Phase 2 uses [tasks](tasks.md).

### Source Code (repository root)

1. **Shared converter and format** — `tools/morphs_to_sugoi.py` becomes the single conversion step: read `morphs.json`/`morphs.bin` plus the base IQM, validate the existing v1/v2 source rules, build the sparse geometry block and flat automatic sample block, append the IQM extension atomically and verify it by reading back. Remove `.morphs`/`.morphs.bin` output modes and the `--bin-out` flag; keep `--morphs`, `--automatic-only`, `--list-morphs` and `--force` semantics as documented in the conversion contract. The raw-intermediate exporters (`iqm_export_with_morphs.py`, `gltf_to_iqm.py`, `extract_gltf_morphs.py`) keep producing the base IQM and scratch intermediates; update their help/docs so the finished model is the converter's output. Add contract tests for packing/extension layout in the new `tools/tests/test_embedded_iqm.py`, CLI conversion, read-back, atomic replacement, diagnostics and no-sidecar tests in `tools/tests/test_morphs.py`, and update `tools/tests/blender_morphs.py` and `check_cast.py` to the embedded output.

2. **Runtime loading** — `core/Iqm.fs` gains a bounded walk of the IQM extension list that returns named extension slices without changing `Iqm.Model`. `world/ActorAsset.fs` adds an embedded-payload reader that validates the header, names, clip coverage, geometry offsets/records and sample values, returning names, `EntryBase`, a geometry slice descriptor and flat `MorphPlayback` data; the legacy morph types/parser remain temporarily alongside it until the cast migration and final removal. `world/Assets.fs` gains the embedded load path, using embedded data when present and retaining the legacy sidecar path only for the current assets until migration, parses embedded morph data after `Iqm.decode`, uploads the geometry slice through a new offset/length overload in `render/Gpu.fs`, and keeps the existing rollback/cleanup rules. After the cast migration and verification, the legacy parser, `Manifest.Morphs` field/sidecar path and legacy tests are removed and a manifest declaring `Morphs` fails loudly. `world/Actor.fs` changes `MorphPlayback` to a flat `float32[]` sample block plus clip offsets and updates `blendWithMorphs` indexing; `world/ActorRender.fs` and callers adapt to the new playback shape. `core/Iqm.fs` extension lookup and `ActorAsset` validation share one bounds-checked path; unknown extensions are skipped and multiple Sugoi blocks fail.

3. **Tests and fixtures** — update `test/TestSupport.fs` and `test/ActorTests.fs` (packing/manifest tests become payload parser/packing fixtures and flat playback tests), `test/AssetsTests.fs` (embedded invalid-payload isolation and legacy `Morphs` rejection), `test/CueTests.fs`, `test/McpTests.fs` and `test/IqmTests.fs` extension walking. Preserve the 128-control overlap, ownership, allocation and correctness assertions; replace sidecar equality baselines with embedded payload comparisons. Update `tools/tests` fixture expectations and remove tests for deleted sidecar code.

4. **One-time migration and removal** — add a temporary `tools/migrate_morph_sidecars.py` (not shipped as runtime code) that reads each current IQM plus its `.morphs`/`.morphs.bin`, validates v1 structural rules or v2 identities/ranges/clips/samples, reuses the converter packer, atomically embeds the extension, removes `Morphs` from the actor manifest and deletes both sidecars on success. Run it over `assets/actors/{Akane,Shinji,Natsuki,Rei}`, verify controls/weights/appearance, then delete the migration script, its legacy-format tests, the legacy sidecar reader/parser, the manifest `Morphs` field/sidecar support and all remaining legacy reading code and old sidecar tests. Update `README.md`, `assets/README.md` and `tools/README.md` for the single-file workflow and migration record; remove sidecar instructions and ignore rules that only served them.

5. **Validation** — follow [quickstart.md](quickstart.md): Python and .NET suites, embedded payload read-back checks, malformed-payload isolation, current-cast migration comparison, legacy `Morphs` failure, no per-clip sample copies and warm allocation checks. No shader compilation, GPU capture or performance-hardware run is required because `shaders/mesh.vert` and the storage-buffer/binding layout are untouched.

## Complexity Tracking

No constitutional exceptions. The converter absorbs the packing logic that previously lived in `ActorAsset.buildMorphGeometry`; the runtime parser validates a fixed set of tables without repacking. The only new runtime cost is a linear structural check of the packed records/blocks; it allocates no temporary arrays and is smaller than the removed sidecar parse, float expansion and repack.
