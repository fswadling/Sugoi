# Implementation Plan: Trigger Event Cues

**Branch**: `121-trigger-event-cues` | **Date**: 2026-12-28 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/121-trigger-event-cues/spec.md`

## Summary

Replace a trigger's single authored `Cue` and separate `Interactable` flag with three explicit
event cues — **enter**, **exit**, and **interact** — each holding the existing `Cue` value with
`Fin` as the canonical empty/no-op cue (no option wrapper). A trigger becomes interactable
exactly when its interact cue is non-empty, so the separate flag and checkbox retire.

`Systems.updateTriggers` fires the enter cue on the rising edge, the exit cue only on a real
departure (enabled trigger + live player moving outside), and the interact cue once per interact
key press on the tracked nearest interactable trigger; every fired cue forks beside the running
cue through the existing `Cue.forkInto`. Occupancy is runtime-only; a runtime observed-player
field and `Systems.resetTriggers` clear it silently on player-designation changes, play
start/stop, and zone switches so no stale exit fires and a new session with the player inside is
a fresh entry.

The Inspector shows three stacked cue editors (`On enter`, `On exit`, `On interact`) with
independent per-event transient state and one undoable `TriggerSet` per accepted edit. Persistence
uses a clean `TriggerCuesDto`/`TriggerDto` replacement with no legacy compatibility path (no legacy
projects exist); the editor automation interface gains a required `event` selector for trigger cue
reads/writes, and `set_trigger` drops its interactable argument.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: Existing dependencies only — Prime symbolic expressions, ImGui,
System.Numerics and xUnit; no new NuGet packages or native libraries. No new cue ops, renderer
changes, physics changes or graphics work.

**Storage**: `project.manifest` s-syntax via Prime. `TriggerDto` replaces `Interactable`/`Cue`
with `Cues : TriggerCuesDto` (`Enter`, `Exit`, `Interact : Cue.Cue`); bump `projectVersion` to `4`
for the incompatible trigger DTO shape and update the repository `project.manifest` version line to
`4` (the manifest has no triggers; no legacy migration path is required). Scenario capture/fork/restage, zone delete/restore, trigger duplication and undo/redo
carry `TriggerState` automatically; no new file or cache format.

**Testing**: Headless xUnit using existing device-free `TestSupport` fixtures, updated trigger
fixtures and new coverage in `SystemsTests`, `CuePanelTests`, `ProjectTests`, `McpTests`,
`ZoneTests`, `SelectionTests`, `SpawningTests`, `ScenarioTests`, `ScenarioForkTests`,
`GameplayStateTests` and `EntityTests`; manual validation in [quickstart.md](./quickstart.md).
No GPU or window is required for the automated suite.

**Target Platform**: Desktop Linux/Windows/macOS via SDL3 GPU (existing build); headless tests
require no GPU or window.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: `Systems.updateTriggers` remains a single allocation-free scan over the
active zone's trigger slots, with no closures or managed allocations per play frame (SC-007);
the new per-trigger runtime fields are inline struct/primitive values and the editor state is
cold. Maintain the project's target frame rate with triggers present.

**Constraints**: `Fin` is the only empty cue (no `option`/`voption`, no separate enabled flag);
interactability is derived from a non-`Fin` interact cue; enter/exit fire for any enabled trigger
and are independent of the interact cue; exit fires only on real departure, never on disable,
player loss/change, play stop or zone switch; no cue runs in edit mode; no new cue operations and
no door/environment animation work. Trigger cue occupancy is never authored or persisted.

**Scale/Scope**: Existing trigger capacity (32 per zone) and containment rules are unchanged;
each trigger carries three cues instead of one; the editor draws three co-visible cue editors;
runtime adds one `Handle voption` per zone (`TriggerPlayer`) for designation-change detection and
a small per-event transient array in `EditorState`. No new source module, compile-order entry,
command variant or dependency.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Reuses `TriggerState`/`TriggerSet`/`Zone.captureTrigger`/`occupyTrigger`, `Cue.forkInto`, `CueTree`/`CueEditor.drawCue`, scenario capture and project codec. Removes the `Interactable` flag rather than keeping two sources of truth. No new module, command variant, cue op or editor panel; pure helpers and structs stay in existing `Entity`/`Systems` files. |
| II. Fail Loudly | PASS | Interactability is derived from the authored interact cue, making flag/cue contradiction unrepresentable; malformed or missing automation event selectors fail loudly naming accepted values; old trigger-shaped files fail decode rather than silently guessing (no migration by decision); `Fin` is the one empty-cue value. |
| III. Spec-First | PASS | Derived from `specs/121-trigger-event-cues/spec.md` and its 2026-12-28 clarifications; decisions recorded in [research.md](./research.md), [data-model.md](./data-model.md) and [contracts/](./contracts/). |
| IV. Data-Oriented Architecture | PASS | `TriggerCues`, `TriggerState`, `Trigger`, `TriggerDto`/DTOs and `TriggerCueEdit` remain flat structs/records; occupancy scan stays a direct slot-map span loop; per-event editor state is a flat three-element array; no object graph or per-trigger wrapper is introduced. |
| V. Minimise GC Pressure | PASS | `updateTriggers` continues to scan `zone.Triggers.Slots` by reference and forks only when an event cue is non-`Fin`; no closures, lists or allocations are added per frame. `resetTriggers` is a simple scan; editor/automation work is cold-path. Headless tests cover allocation-free trigger updates. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design adds only struct cue fields, one runtime per-zone
handle and a cold per-event editor state array; no dependency, module, command or per-frame
allocation violates the gates.

## Project Structure

### Documentation (this feature)

```text
specs/121-trigger-event-cues/
├── spec.md                  # Feature specification (clarified 2026-12-28)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (D1–D8)
├── data-model.md            # Phase 1 entities, fields, invariants, state transitions
├── contracts/
│   ├── trigger-events.md    # Runtime event rules, occupancy/reset and reference algorithm
│   ├── editor-authoring.md  # Stacked cue editors, per-event state, undo and tests
│   └── persistence-and-mcp.md # Trigger DTO shape, event selector and automation tool contract
├── quickstart.md            # Headless and manual validation for US1–US3 and SC-001–SC-008
├── checklists/
│   └── requirements.md      # Spec quality checklist (16/16)
└── tasks.md                 # Phase 2 output (/speckit-tasks — NOT created here)
```

### Source Code (repository root)

```text
world/
├── Entity.fs                  # Add `TriggerCues`/`noTriggerCues`, `TriggerEvent` + cue get/set
│                              #   helpers, derived `isTriggerInteractable`; replace
│                              #   `Interactable`/`Cue` with `Cues : TriggerCues` in `TriggerState`
├── Zone.fs                    # Add runtime `TriggerPlayer : Handle voption` to `Zone`
│                              #   (init/restore reset); update `defaultTrigger` to `noTriggerCues`;
│                              #   comments for derived interaction and occupancy
├── Systems.fs                 # Add `forkCue` (Fin no-op) and `resetTriggers`; rewrite
│                              #   `updateTriggers` for enter/exit edges, real-departure rule,
│                              #   designation-change clearing and derived interactable tracking;
│                              #   interaction helper reads `Cues.Interact`
└── Project.fs                 # Add `TriggerCuesDto`; replace `TriggerDto` fields with `Cues`;
                               #   conversions; bump `projectVersion = 4` and update
                               #   `project.manifest` version (no legacy migration)
state/
├── EditorState.fs             # Replace single trigger-cue transient fields with per-event
│                              #   `TriggerCueEdit` array + `TriggerCueRef`; init with buffers
├── GameplayState.fs           # `swapZone` resets outgoing/incoming trigger occupancy and clears
│                              #   `InteractableTrigger`; `Command`/`Undo` unchanged (whole state)
└── Command.fs / Undo.fs       # Unchanged: `TriggerSet` carries the full `TriggerState`
screen/
└── GameplayScreen.fs          # Capture `wasEditing` around `Editor.update`; reset active-zone
                               #   triggers + prompt ref on play/edit transition; interact call
                               #   uses the interact event cue; prompt text logic unchanged
editor/
├── CueEditor.fs               # Generalise inline trigger drawing to per-event cues with distinct
│                              #   id prefixes; reset all event states on trigger change; commit
│                              #   one `TriggerSet` via `Selection.updateTriggerRef`
├── Inspector.fs               # Remove Interactable checkbox; draw three stacked labelled
│                              #   editors (`On enter`, `On exit`, `On interact`)
└── Selection.fs               # Unchanged commit helper; update trigger edits use `withEventCue`
mcp/
├── Wire.fs                    # `triggerJson` emits `cues { enter, exit, interact }`; removes
│                              #   `interactable` and single `cue`
└── Tools.fs                   # Required `event` selector for `get_cue`/`set_trigger_cue`; remove
                               #   `interactable` from `set_trigger`; `containsExecutingCue` checks
                               #   all three cues; tool definitions, descriptions and reference text
docs/
├── ARCHITECTURE.md            # Document trigger event cues, derived interactability and reset
└── MCP.md                     # Update tool tables (`event` selector, `set_trigger` arguments) and
                               #   trigger JSON shape; note no legacy compatibility
project.manifest               # Bump version line 3 -> 4 (no trigger data to change)
test/
├── SystemsTests.fs            # Event edge/fork/reset/designation/interactable coverage
├── CuePanelTests.fs           # Per-event editor state isolation/reset and one-step undo
├── ProjectTests.fs            # TriggerCuesDto round-trip, scenarios/forks preserve cues
├── McpTests.fs                # Per-event get/set cue, errors, triggerJson, set_trigger shape
├── EntityTests.fs             # TriggerState/TriggerCues shape and derived interactability
├── ZoneTests.fs               # Default trigger shape, capture/occupy/copy with cues
├── SelectionTests.fs          # TriggerSet undo and integrated trigger edits
├── SpawningTests.fs           # Spawn/duplicate/delete carry three cues, Triggered runtime-only
├── ScenarioTests.fs           # Scenario capture and serialization of trigger cues
├── ScenarioForkTests.fs       # Capture/fork/restage preserve all event cues
└── GameplayStateTests.fs      # Zone switch/restore resets occupancy; no stale exit/fresh entry
```

**Structure Decision**: Existing flat cluster layout (`core` → `render`/`audio` → `world` →
`state` → `editor` → `screen` → `Shell`) with no new module or `.fsproj` compile entry. The
authored cue model belongs beside `TriggerState` in `world/Entity.fs`; runtime event rules stay in
`world/Systems.fs`; state/editor/automation extensions stay in their existing modules; tests
extend the existing headless suites.

## Complexity Tracking

No Constitution Check violations. No added project, dependency, module or command variant; the
only new runtime data is one per-zone observed-player handle and the existing trigger occupancy
bit, and the editor's per-event state is cold-path UI scaffolding.
