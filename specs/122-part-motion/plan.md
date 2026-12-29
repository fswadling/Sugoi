# Implementation Plan: Part-Authored Motion

**Branch**: `122-part-motion` | **Date**: 2026-12-29 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/122-part-motion/spec.md`

## Summary

Move environment-part motion out of cues and into a per-part authored motion definition
(`Slide` offset or `Swing` axis/degrees) stored on the environment layer, with the zone
owning a small compact list of active motions. Cues gain three simple authored operation
forms (`OpenPart`, `ClosePart`, `SetPartOpenness`) that only start a zone motion and wait
for its token; tokens come from a session-wide monotonic counter so a recreated zone
cannot alias an old wait. The cue state remains lightweight and never owns interpolation or
collision. The zone writes a live runtime pose overlay on the part (authored closed
transform stays immutable), drives the effective transform through
rendering/culling/picking/pane fade, and owns collision state: moving parts are
non-obstructing sensors while moving, solid again at completion/cancellation/reset,
stationary targets never enter the sensor state, and cross-type interruption starts from
the complete current transform. Swing angles are restricted to 0 < |degrees| < 180 to match
Slerp shortest-path rotation; non-finite durations are diagnostic no-ops. Part duplication
generates unique names and part renaming refuses collisions with live parts or retained
definitions; authoring a definition on an ambiguously named live part is refused, and
rename refusals propagate as `Result` errors through MCP. Body rebuild decisions compare
authored part/layer scales rather than decomposed world transforms, so rotation keeps body
identity. Motion definitions and cues persist in project format version 5 (a deliberate
breaking bump; the shipped Midori manifest is updated). Midori School's 20 door leaves get
definitions and 12 approach/leave triggers: each sliding bypass pair operates only one leaf
(the leaves are overlapping bypass panels that would swap if both moved), while genuinely
hinged double doors use `Parallel`. Acceptance explicitly tests traversing a sliding opening
after animation and solid collision restoration, and closing a leaf on an overlapping actor
before deciding whether obstruction detection is needed.

## Technical Context

**Language/Version**: F# on .NET 10 (`net10.0`; `DOTNET_ROLL_FORWARD=Major` available for
local test runs)

**Primary Dependencies**: existing `JoltPhysicsSharp` 2.22.0 / `JoltPhysics.Native`,
`Prime` 11.5.2, `SDL3-CS`, SDL3/ImGui native libs; no new packages. Jolt's
`BodyInterface.SetIsSensor`/`IsSensor` bindings are wrapped in `physics/Physics.fs`.

**Storage**: `project.manifest` at the launch directory, Prime s-syntax. `projectVersion`
moves from 4 to 5; `LayerDto` gains optional `PartMotions`; older v4 files are rejected by
the deliberate breaking change, the shipped manifest is updated, and v1 legacy conversion
still loads with empty motion maps.

**Testing**: xUnit (`test/Sugoi.Tests.fsproj`), headless/device-free; add
`test/PartMotionTests.fs` and extend existing zone/cue/project/selection/rendering/MCP
tests. Build with `dotnet build Sugoi.fsproj`; test with `dotnet test
test/Sugoi.Tests.fsproj --nologo`.

**Target Platform**: Linux desktop game/editor (SDL3 + ImGui + Jolt); headless logic is
device-free.

**Project Type**: single project with flat module layout (`core`, `physics`, `render`,
`audio`, `world`, `state`, `editor`, `screen`, `mcp`, `test`).

**Performance Goals**: Idle scenes/parts perform zero motion work and zero per-frame
allocation; motion update/collision synchronization scales with active motions (typically
1–2) rather than Midori's ~1,533 parts; no measurable frame-time regression on the target
scene. Full environment-batch refresh per runtime pose change is accepted for this version
and measured before any optimization.

**Constraints**: Authored definitions and runtime poses strictly separated; one definition
per part; swing `0 < |degrees| < 180`; finite durations only; no source asset changes; all
names exact/ordinal; missing/ambiguous/static targets are diagnostic no-ops; cue wait state
is internal and un-authorable; part names unique on duplicate, collision-free on rename, and
unambiguous when authoring a definition; session-wide motion tokens; one undo step per
accepted edit; no migration for v4; sliding bypass pairs operate one leaf each; body
identity preserved across translation/rotation (authored-scale comparison); all behaviour
fixed-timestamp headless-testable.

**Scale/Scope**: Midori School layer (~1,533 parts, 20 door leaves, 12 triggers, one or two
concurrent motions); new module `world/PartMotion.fs`; ~20 source/test files touched; one
manifest update.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Gate result |
|---|---|
| **I. Minimalism** | PASS — one new pure module (`world/PartMotion.fs`), one compact active-motion list per zone, one cue wait state, one undo command, reuse of existing `CueTree`/Inspector/Selection/MCP/Project patterns. No new dependencies, no scene graph, no separate door renderer. |
| **II. Fail Loudly** | PASS — authoring and project decode validate definitions and fail/refuse invalid data; invalid cue targets are explicitly defined expected no-ops reported through `Diagnostics`; stale motions/layers end quietly only on expected runtime teardown. |
| **III. Spec-First** | PASS — this spec (`specs/122-part-motion/spec.md`) and its clarifications govern all work. |
| **IV. Data-Oriented Architecture** | PASS — `[<Struct>]` definition/runtime pose/motion records, compact struct array of active motions, slot-map byref updates, no per-part object graphs; authored map on the layer is cold data. |
| **V. Minimise GC Pressure** | PASS — active-motion advance scans only the compact array; `effectiveTransform` is a struct flag check in existing per-part loops; waiting cues allocate nothing; array growth only on motion start; authoring/persistence allocations are cold. |
| **Narrative principles (N-I…N-V)** | Not applicable — the narrative subsystem is untouched. |

No violations; **Complexity Tracking** is not required.

Re-check after Phase 1 design: PASS (same results; no new abstractions beyond those listed).

## Project Structure

### Documentation (this feature)

```text
specs/122-part-motion/
├── plan.md                                   # This file
├── research.md                               # Phase 0 decisions and alternatives
├── data-model.md                             # Authored/runtime types, lifecycle, persistence
├── quickstart.md                             # Headless + manual validation guide
├── contracts/
│   ├── part-motion-runtime.md                # Targets, formulas, timing, collision, resets
│   ├── editor-authoring.md                   # Inspector, cue editor, MCP, undo commands
│   └── persistence-and-midori.md             # Format v5, round-trip matrix, Midori fixture
├── checklists/
│   └── requirements.md                       # Spec quality checklist (already passing)
└── tasks.md                                  # Phase 2 output (created by /speckit-tasks)
```

### Source Code (repository root)

```text
world/
├── Entity.fs               # PartMotionDefinition, PartRuntimePose, Prop.Runtime,
│                           #   EnvironmentLayer.PartMotions, effectiveTransform
├── PartMotion.fs           # NEW: validation, defaults, targetPose, interpolate,
│                           #   sameTransform, clamp01, unresolved helpers
├── EnvironmentLayer.fs     # unresolvedMotions helper (mirrors unresolvedPanes)
├── EnvironmentBatch.fs     # use effectiveTransform for props/parts, culling/count/fill
├── ZoneTemplate.fs         # LayerTemplate.PartMotions + layerTemplateOf/layerParts
├── Zone.fs                 # active-motion array, begin/advance/clear, resolution,
│                           #   setPartMotion, set/clear runtime pose, collision sensor,
│                           #   reset hooks (destroy/clear/link/placement/collision/delete)
├── Cue.fs                  # OpenPart/ClosePart/SetPartOpenness + PartMotionState
├── Project.fs              # PartMotionDto, LayerDto.PartMotions, projectVersion = 5
└── ScenarioZone.fs         # (uses layerTemplateOf; verify staging carry)
state/
├── CueEngine.fs            # advance motions at tick start; allocate session-wide token;
│                           #   begin/wait authored ops; diagnostics resolution
├── Command.fs              # PartMotionSet apply/undo/placeOf
├── GameplayState.fs        # NextPartMotionToken counter; swapZone clears outgoing motion;
│                           #   applyStaging copies PartMotions
└── (Undo.fs)               # content dispatch via Command; no new state-level case
physics/
└── Physics.fs              # setBodySensor/isBodySensor wrappers
editor/
├── Inspector.fs            # part Motion section (kind, offset/axis/degrees, validation)
├── CueTree.fs              # Parts kinds, labels, executing/children/placeOf, withLayer/
│                           #   withPart, bounded openness, numeric editors
├── CueEditor.fs            # layer/part choosers for the three ops
├── Selection.fs            # setPartMotion and renameRef (Result<bool,string>); ambiguous/rename refusal
├── Spawning.fs             # unique part duplicate name, apply-then-record definition Batch
└── Viewport.fs             # effectiveTransform for part wireframe and picking
screen/
└── GameplayScreen.fs       # applyModeTransition clears all zones' runtime poses/motions
mcp/
└── Tools.fs                # entityJson motion, set_part_motion tool, rename error propagation, cueReference
test/
├── Sugoi.Tests.fsproj      # add PartMotionTests.fs and updated compile list
├── PartMotionTests.fs      # NEW: math, validation, effective transform, resolution
└── (existing test files)   # TestSupport/Entity/EnvironmentLayer/Zone/Cue/CuePanel/
                            #   Project/ScenarioFork/GameplayState/Selection/Spawning/
                            #   EnvironmentBatch/Mcp literal + behavior updates
project.manifest            # version 5, Midori PartMotions + modified triggers
docs/
├── ARCHITECTURE.md         # layer/part, cue, collision, persistence notes
├── PROJECT_STRUCTURE.md    # PartMotion.fs and manifest version notes
└── RENDERING_NOTES.md      # moving-door environment-batch measurement note
```

**Structure Decision**: Keep the existing flat F# module layout and clusters. `world/PartMotion.fs`
is a small pure module compiled after `world/Entity.fs` (which holds the types) and before
`world/EnvironmentLayer.fs`/`world/EnvironmentBatch.fs`/`world/Zone.fs`. `world/Cue.fs` is
compiled before `Entity.fs` and therefore only gains string/float cases and a lightweight
state case; no new module is added for cues. Runtime ownership (motions, poses, collision)
stays with `Zone.fs`; `CueEngine.fs` only calls it. Tests stay flat under `test/`, one
module per new source module.

## Implementation Touch-points and Ordering

1. **Pure model and math** — `Entity.fs` (`PartMotionDefinition`, `PartRuntimePose`,
   `Prop.Runtime`, `EnvironmentLayer.PartMotions`, `effectiveTransform`),
   `PartMotion.fs` (pure helpers, swing range validation),
   `EnvironmentLayer.fs` (`unresolvedMotions`), `ZoneTemplate.fs`
   (`LayerTemplate.PartMotions`). Compile-order insertion follows
   `docs/PROJECT_STRUCTURE.md`.
2. **Zone motion runtime and collision** — `Zone.fs` (`ActivePartMotion` with session token,
   array helpers, `tryResolvePartMotion`, `beginPartMotion`, `advancePartMotions`,
   `hasActiveMotion`, `partMotionActiveForRef`, clear/restore variants, `setPartMotion`,
   effective-pose body sync, authored-scale body rebuild decisions in `setMeshTransform`/
   `setLayerPlacement`, layer lifecycle hooks) and `physics/Physics.fs` sensor wrappers.
   Update `EnvironmentBatch.fs`, `Viewport.fs`, `Selection.setPaneFade` to read effective
   poses.
3. **Cues and play transitions** — `Cue.fs` cases; `CueEngine.fs` tick-start motion advance,
   session token allocation, resolve/begin/wait/no-op diagnostics including finite-duration
   checks; `GameplayState.fs` token counter, swap/staging hooks;
   `GameplayScreen.applyModeTransition` all-zone clear. All headless.
4. **Authoring and automation** — `Command.fs` `PartMotionSet`; `Selection.fs`
   `setPartMotion` (with ambiguous-live-name refusal) and `renameRef : Result<bool, string>`
   collision refusal; `Zone.setName` rename map move; `Spawning.duplicate` unique part name,
   apply-then-record definition, and batch; `Inspector.fs` Motion section and rename result
   reporting; `CueTree.fs`/`CueEditor.fs` cue kinds, choosers, labels, locking; `mcp/Tools.fs`
   part JSON, `set_part_motion`, rename error propagation, cue reference.
5. **Persistence and fixture** — `Project.fs` DTO/version 5; update `project.manifest`
   (version 5, all 20 definitions, 12 triggers: one leaf per sliding bypass pair and
   `Parallel` for genuinely hinged double doors per `contracts/persistence-and-midori.md`);
   update existing test manifests/fixtures and compile-error-guided
   `Prop`/`LayerTemplate` literals.
6. **Tests and docs** — add `PartMotionTests.fs`, extend existing headless tests and
   `test/Sugoi.Tests.fsproj`; update `docs/ARCHITECTURE.md`/`docs/PROJECT_STRUCTURE.md`/
   `docs/RENDERING_NOTES.md` (moving-door measurement); update direct `Zone.setLayerLink`
   test call sites with the `Physics.World` argument; run the full suite and validate
   Midori manually per `quickstart.md`.

## Complexity Tracking

No Constitution Check violations; no complexity exceptions requested.
