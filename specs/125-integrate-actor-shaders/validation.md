# Validation evidence · Actors in the Project Shader Library

Feature: `125-integrate-actor-shaders`

## T001 — Baseline (recorded from commit `11bdbc3`, before implementation)

- Baseline commit: `11bdbc3` (`git rev-parse --short HEAD` verified against the pre-edit tree).
- Baseline suite: 1,297 tests passing (full `test/Sugoi.Tests.fsproj` run before implementation).
- Baseline manifest: `project.manifest` format 7, with `SchoolGlass` (PBR window fade) and `Standard`
  (PBR imported) definitions, no default actor shader and no actors in Midori School.
- Baseline actor composition: fixed imported cel (`Surface.actorDefault`, `ActorCel` + `ActorOutline`).
- Fixture inventory checked: bundled `project.manifest`, `test/fixtures/midori-fades.txt`, and the
  existing ProjectTests/ShaderPanelTests fixtures were updated for format 8 where maintained.
- **SC-002 baseline images: not captured.** This session is headless (no SDL display/GPU session); the
  required front/side/back/vertical-sun baseline captures were not available before implementation and
  are not fabricated here. They remain pending in a GPU-capable session.

## T030 — Full build, tests, diff check and fixture checks

Commands run from the repository root:

```bash
export DOTNET_ROLL_FORWARD=Major DOTNET_TieredCompilation=0
dotnet build Sugoi.fsproj -nologo
dotnet build test/Sugoi.Tests.fsproj -nologo
dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
git diff --check
```

Results:

- `Sugoi.fsproj`: Build succeeded, 0 warnings, 0 errors.
- `test/Sugoi.Tests.fsproj`: Build succeeded, 0 warnings, 0 errors.
- Full test suite: **1,345 passed, 0 failed, 0 skipped** (baseline 1,297; +48 acceptance/regression tests including review corrections).
  `DOTNET_TieredCompilation=0` was used for the allocation-sensitive tests; an earlier run without it
  intermittently tripped a different existing allocation assertion due to JIT tiering, and each failed
  test passed alone and in the full run with tiering disabled. No allocation regression from this feature
  was observed.
- `git diff --check`: clean (exit 0).
- Bundled manifest check: `test/ProjectTests.fs` loads the checked-in `project.manifest` and verifies the
  Midori School fade directions. The manifest is format 8, adds the compatible `ActorStandard` definition
  and `DefaultActorShader ActorStandard`, and leaves the Midori School layout and actor set unchanged.
- Performance/statistics checks: existing warmed allocation tests pass; added coverage asserts no
  renderer rebuild/buffer change during appearance-only refresh, draw selection uses cached appearance
  without re-resolving the library, settings-only reload skips static slice resolution, and actor
  submission counts are 2 when outlines are enabled and 1 for outlines-off/diagnostic actors.

## T031 — Quickstart headless checks and SC-001–SC-007 evidence

The headless checks in `quickstart.md` are exercised by the suite:

| Area | Evidence (tests) |
|---|---|
| Format 8 round trips, settings/default/actor validation, old version rejection, fragments, startup default survival | `ProjectTests` (`compatible actor settings round-trip…`, `omitted compatible actor settings…`, `format 7 and invalid defaults…`, `scenario fragments preserve…`, `store snapshot includes the default and startup transfer…`) |
| Actor compatibility, settings transitions, resolution and required programs | `ShaderLibraryTests` (`actor compatibility…`, `compatible definitions require settings…`, `create edit duplicate and conversion…`, `actor and default references…`, `required programs cover…`) |
| Uses, default usage/cache, rename/delete, conversion warning/refusal, history refusal | `SelectionTests` (`actor uses identify live placements…`, `default usage formatting…`, `rename rewrites live saved actor references…`, `deletion and conversion refuse…`, `conversion warning identifies…`, `history refuses undoing…`, `history reports success empty and refusal…`) |
| Settings-only reload, static preview cancellation, default persistence, conversion undo | `ShaderPanelTests` (`settings-only external reload skips…`, `default changes persist one step…`, `actor settings toggle is one shared undoable persisted edit…`, `usage display lists live saved actor and project default references…`) |
| Default-aware spawn, no-default diagnostic, explicit override, duplication, restore/zone switch, registration refusal, draw-path cache | `SpawningTests` (`new actors receive the project default…`, `unassigned actors show the diagnostic…`, `restore and zone switches preserve…`, `resolved actor appearance drives draw selection…`) |
| All four face/outline combinations, face-less actor, animation/pose/morph preservation, appearance-only refresh, static cel invariance, frame statistics | `ActorTests` (`all face and outline combinations…`, `appearance-only refresh updates sharing actors…`), `CelTests` (`static cel technique and static required programs…`), `FrameStatsTests` (`actorSubmission counts two passes…`) |
| Native ImGui face/outline clicks, idle stability, undo/redo, live sharing, no idle writes | `ShaderPanelTests` (`native face and outline toggles update sharing actors undo redo and persist without idle writes`) |
| MCP actor authoring, registration/fragment refusals, explicit history outcomes | `McpTests` (`list_actor_shaders filters…`, `spawn_actor follows the default…`, `set_actor_shader validates…`, `registration and scenario fragments refuse…`, `MCP undo and redo report refusals…`) |

### SC-001–SC-007 status

- **SC-001** — Verified headlessly: per-actor references survive duplication, capture/restore, zone
  switch and undo/redo; `ProjectTests` verifies saved actor references round-trip; MCP tests verify
  assignment through the tool path. Source assets are unchanged.
- **SC-002** — Headless logic verified: all four settings combinations select expected appearance flags
  and `ActorCel`/outline draw selection, face-less actors retain independent settings, static cel is
  invariant, and runtime pose/animation/morph state is preserved. **Visual/GPU comparison against
  pre-implementation front/side/back/vertical-sun images is pending** because no baseline captures were
  available in this headless session; no visual match is claimed.
- **SC-003** — Headless/native verification passed: toggling a shared setting updates exactly actors
  sharing the definition, leaves an independently assigned actor and static slice unchanged, and
  preserves animation clip/frame, pose, morph weights, transform and renderer buffers. GPU frame-display
  observation is pending with the visual session.
- **SC-004** — Verified headlessly: live/saved/default uses are discoverable with repeated-name
  placement identity, rename rewrites all references, deletion/conversion report contexts, invalid
  reloads leave state/file intact, and local assignments remain absent from disk until registration.
- **SC-005** — Verified by `ShaderLibraryTests.required programs cover…`: empty, PBR-only, outlines-off,
  outlines-on, mixed and duplicated libraries produce the expected distinct technique sets including
  `ActorCel`/`ActorOutline`, excluding diagnostic.
- **SC-006** — Verified by headless and native ImGui tests: selected actor to definition focus via
  `openDefinition`/usage display, shared setting toggles, undo/redo, no-op unchanged controls, and four
  idle frames producing no additional history entries or writes.
- **SC-007** — Verified by `McpTests`: compatible filtering and default reporting, omitted/explicit/
  invalid spawn behavior, actor JSON shader/null, reassignment validation/undo/local persistence and
  side-effect-free refusal.

## Review corrections (post-implementation review)

1. **Conversion-warning allocations** — `editor/ShaderUsage.fs` now owns the shared `ShaderUsageCache`
   usage discovery and caches fully formatted conversion-warning lines keyed by definition and the
   existing library/default/scenarios/undo/zone-count inputs. `SurfaceEditor.drawComposition` reads the
   cached lines instead of traversing project uses twice per frame. Regression test
   `ShaderPanelTests.cached conversion warning lines allocate nothing and refresh from cached uses`
   asserts zero allocations on cache hits and invalidation when the default changes.
2. **Undo/redo missing actor targets** — `state/Undo.fs` now validates the target zone and actor
   generation for `ActorShaderSet` before mutation; missing targets return `HistoryRefused` and leave
   both stacks untouched. Covered by `SelectionTests.history refuses shader assignment undo and redo
   when the actor is gone` and `McpTests.MCP undo and redo refuse a shader assignment whose actor no
   longer exists`.
3. **Explicit JSON null shader** — `mcp/Tools.fs` reads `shader` via `rawProp`, rejecting an explicitly
   supplied null or non-string as `'shader' must be a string` before spawning, while omission still
   follows the default. Covered in `McpTests.spawn_actor follows the default accepts an explicit shader
   and rejects invalid choices`.
4. **Diagnostic draw allocation** — `Mesh.draw` takes a `Material voption` and `ActorRender` selects the
   diagnostic material through allocation-free `materialOverrideFor`; the fixed diagnostic light path
   is unchanged. Regression test `ActorTests.diagnostic material override choice allocates nothing per
   draw` covers the choice with zero allocations.

5. **Actor creation/deletion history safety** — `state/Undo.fs` now pre-validates `ActorCreate` and
   `ActorDelete` in both directions: removing requires the recorded actor generation to be live, while
   restoring requires the recorded slot to be free. Missing actors and slots reused by gameplay return
   `HistoryRefused` without touching either stack instead of throwing or silently claiming a change.
   Covered by `SpawningTests.actor creation history refuses missing actors and occupied slots` and
   `SpawningTests.actor deletion history validates the live target and free slot in both directions`.
6. **Conversion warning readability** — cached conversion warnings now render as a short summary line
   followed by one cached usage line per affected actor/default use, so narrow panels do not clip the
   settings-removal message or all usage context. Caching behavior and zero-allocation hits are preserved
   and covered by the updated `ShaderPanelTests` cache/usage assertions.

7. **Dependent batch validation** — `state/Undo.fs` validates `Batch` commands sequentially against a
   shallow projected state (zone presence plus actor slot occupancy and generation), so a fork's
   `ZonePresent` is visible to its dependent `ActorCreate`/waypoint/trigger commands on redo. The
   real scene is untouched until the whole step is accepted. Covered by
   `ScenarioForkTests.redoing a fork that creates a zone with an actor succeeds`.
8. **Warning width** — `SurfaceEditor` draws cached warning lines inside ImGui text wrapping
   (`pushTextWrapPos(0.0f)`/`popTextWrapPos`), so long warnings wrap to the docked panel width while
   keeping the cached, allocation-free per-frame path.

9. **ZonePresent preconditions and redo** — projected history validation now refuses applying
   `ZonePresent` when the target zone already exists (for example after gameplay recreated it), instead
   of projecting an empty replacement and letting actor restoration throw. Covered by
   `ScenarioForkTests.redoing an editor fork refuses when gameplay already recreated the target zone`.
10. **Gameplay actors preserved on zone removal** — undoing a `ZonePresent` now checks the projected
    zone for actors remaining after the batch's recorded actor creations are reversed; if gameplay-created
    actors remain, the undo is refused with their context and both stacks stay intact. Covered by
    `ScenarioForkTests.undoing an editor fork refuses to delete gameplay-created actors in the created zone`.
11. **Zone incarnation identity** — every `Zone` now has a monotonic `Instance` id recorded by
    `ZoneAdd`, `ZonePresent`, `ZoneStage`, `ActorCreate`, `ActorDelete`, `ActorShaderSet` and inside
    `ZoneContents`. Projected validation refuses a history step whose recorded incarnation no longer
    matches the live zone, so a zone recreated by gameplay cannot alias old actor refs. Covered by
    `ScenarioForkTests.undoing an editor fork refuses when gameplay replaced the zone with another incarnation`.
12. **Centralised destructive zone validation** — undoing or redoing `ZoneAdd`, `ZoneDelete`,
    `ZonesClear` and `ZonePresent` now compares the projected zone's actors against the exact set the
    recorded operation is entitled to remove (and refuses missing or unexpected actors, unknown zones,
    and already-present zones) before any mutation, leaving both stacks intact. Covered by
    `GameplayStateTests.undoing a zone add refuses to remove gameplay-created actors`,
    `GameplayStateTests.redoing a zone delete refuses to remove gameplay-created actors`, and
    `GameplayStateTests.undoing a clear refuses to remove gameplay-created actors`.

Full suite after these corrections: build 0 warnings/0 errors; 1,345 passed; `git diff --check` clean.

## Editor, GPU and manual checks

The following quickstart items require an SDL3 display/GPU session and were **not run** in this
headless environment:

- `dotnet run --project Sugoi.fsproj --no-build` and startup/manual editor checks.
- T001/T031 SC-002 baseline and comparison image captures under front, side, back and vertical sunlight.
- Live GPU observation of face lighting, outlines, cutouts, silhouette, and diagnostic visibility in a
  dark scene (the fixed diagnostic material/lighting path and draw flags are covered headlessly).
- Manual MCP/editor walkthrough in the running application (all tool and editor paths are covered by
  headless and native ImGui tests).

No discrepancies were observed in the headless build, full suite, or native ImGui interaction tests.
