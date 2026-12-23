# Implementation Plan: Animated Morph Targets

**Branch** — main · **Spec Kit feature** — 106-animated-morph-targets · **Date** — 2026-12-23 · [Spec](spec.md)

**Input** — specs/106-animated-morph-targets/spec.md including all four clarifications.

## Summary

Export evaluated clothing corrections alongside IQM skeletal frames. Preserve the prepared base, group controls by verified linkage and matching timing, and convert to a validated v2 companion. Sample from Sugoi’s existing skeletal windows in preview and gameplay. Manual facial cues retain ownership of their selected expressions. Keep the existing limit of eight logical morphs and both actor render passes.

## Technical Context

| Area | Decision |
|---|---|
| Language and version | F# on .NET 10, Python 3 converter and Blender Python exporter. Exercise the saved cast with Blender 5.1 and preserve the add-on’s legacy 4.1 action path. Resolve companions by exact clip and object identity under the [binding contract](contracts/morph-sidecar.md#action-binding). |
| Dependencies | Existing Prime symbolic records, IQM reader, SDL3 GPU, ImGui, Blender dependency graph and standard libraries. No new package or service. |
| Storage | Unchanged IQM and actor manifest, versioned .morphs and .morphs.bin plus export-only JSON and binary. |
| Testing | xUnit in test/Sugoi.Tests.fsproj, Python unittest, Blender background fixtures, cast reference comparison and editor visual checks. |
| Platform | Existing Sugoi desktop editor and game. Linux is the local validation host. No native, shader or platform changes. |
| Performance | Reuse the existing pose windows. Zero additional steady-state allocations across 1,000 warmed samples. Read and upload shared geometry once. |
| Constraints | Artist bakes permanent adjustments. All animated and driven keys included. Group at 0.0001 on stored binary32 samples. The equal-count geometry fixture has a separate 0.1 mm positional tolerance. No playback, cue vocabulary, asset discovery or persistence changes. |
| Scale | Eight controls after grouping, independent of eight animation slots. Four source actors, four ordinary actions and 1,352 reference frames. |

## Constitution Check

| Principle | Before research | After design |
|---|---|---|
| I. Minimalism | Pass. Extend the two existing tools and morph path. | Pass. One v2 variant, full small sample blocks, existing shader and clocks. |
| II. Fail loudly | Pass. Invalid authoring and mismatched pairs need diagnostics. | Pass. Validate before publication and upload. Preserve asset isolation and cue feedback. |
| III. Spec first | Pass. Feature 106 is active and clarified. | Pass. Design and verification precede implementation. |
| IV. Data-oriented design | Pass. Separate shared tracks from instance state. | Pass. Indexed frame-major arrays, pooled windows and renderer-owned output. |
| V. GC pressure | Pass. No extra work that grows with elapsed playback. | Pass by design. SC-005 remains a required measurement before acceptance. |

The narrative rule system and event history are unchanged. Cue integration preserves the existing ownership and diagnostics boundaries. No constitutional exceptions.

## Project Structure

### Documentation (this feature)

- [Research](research.md) records alternatives and evidence.
- [Data model](data-model.md) defines identity, grouping, validation and lifetimes.
- [Sidecar contract](contracts/morph-sidecar.md) specifies the artist workflow, interchange and loader boundary.
- [Quickstart](quickstart.md) describes execution and acceptance against [reference weights](seated-reference.csv).
- [Tasks](tasks.md) orders implementation by story.

### Source Code (repository root)

| Paths | Responsibility |
|---|---|
| tools/iqm_export_with_morphs.py | Keep the add-on installable as one file. Discover dependencies, evaluate surfaces and weights, restore artist state and publish matched files. |
| tools/morphs_to_sugoi.py | Verify IQM and intermediate, retain required groups, select manual expressions and verify the staged v2 geometry ranges and payloads against the export evidence before publication. |
| world/Actor.fs | Define resolved track types and sample inside the shared pose window traversal. Keep the existing blendPose entry for skeleton-only callers. |
| world/ActorAsset.fs, world/Assets.fs | Decode versions and validate on load, attach resolved tracks to shared morphs and preserve release on failure. |
| world/ActorRender.fs | Own scratch, guard manual access and combine automatic and manual values in the existing 48-byte payload. |
| Sugoi.fsproj, editor/Inspector.fs | Only for Debug with SugoiMorphValidation=true, append SUGOI_MORPH_VALIDATION to the existing compilation constants and expose a local IQM frame selector in the selected actor’s Animations panel. Use the existing integer drag control, clamp edits to the clip bounds, and change only the live held slot’s Frame while editing. No writes on display, no persistent setting, playback command or new clock. |
| editor/Inspector.fs, editor/CueEditor.fs, state/CueEngine.fs | Display read-only corrections, filter manual choices and reject invalid cue endpoints before writes. |
| test/ActorTests.fs, test/CueTests.fs, test/CuePanelTests.fs, test/TestSupport.fs | Device-free playback, conversion boundary, ownership, compatibility and allocation checks. |
| tools/tests/test_morphs.py, tools/tests/blender_morphs.py, tools/tests/check_cast.py | New small test utilities for conversion, Blender fixtures and real cast comparisons. |

**Structure decision** — Respect Sugoi.fsproj order from Actor through Sway, ActorAsset and ActorRender. Use the existing test modules. Keep the active CPU and GPU contracts for v1. No new global mutable state. Stage cast tests away from tracked game assets.

## Delivery and gates

1. **Phase 0** — Research resolved the sampling, ownership, vertex mapping, clip identity and compatibility questions. Use the current v1 assets and reference CSV as baselines.
2. **Phase 1** — Freeze the interchange and playback contracts above. Validate the proof case using Akane’s linked skirt, waistcoat, edging and buttons. The first playable increment uses a correction-only non-player export. Compare each intermediate member and the final packed control to the same Akane rows, verify the four pieces’ target ranges and payloads, and inspect the specified frames in the opt-in validation build. Manual filtering follows in US2 and cue validation in US4.
3. **Implementation sequence** — Complete export safety and full-cast checks, blended playback and manual cue safeguards. Verify all five success criteria including the [fixed camera and frame matrix](quickstart.md#visual-comparison-matrix) before delivery. A comparison failure on a reference outfit blocks acceptance. Retain the separate capacity and one-shot playback work for later.
