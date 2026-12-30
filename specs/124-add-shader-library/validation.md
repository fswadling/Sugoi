# Validation · Project Shader Library (Spec 124)

## Baseline (recorded before the Spec 124 data/format change)

- The starting tree carried the Spec 123 inline-composition implementation and a format 6 `project.manifest`.
- The bundled project contained 196 window fade assignments (the reference inventory in
  `test/fixtures/midori-fades.txt`) and the eight environment models totalled 4,518 parts
  (Midori School 1,537; School Library 776; Midori Pool 646; Gymnasium 438; Art Room 403;
  Infirmary 290; Classroom 234; School Restrooms 194), which motivated layer-level shader inheritance.
- Baseline test run on the Spec 123 tree during this implementation: **1239/1239 passed** (0 failed;
  the two known allocation checks `EnvironmentBatchTests`/`GameplayStateTests` were green in that run).

## What was implemented

- `core/Surface.fs`: reference-based `ShaderAssignment`/`ParameterOverrides`/`Assignments`, the
  engine-owned `StaticDiagnostic` technique and fixed diagnostic material, no implicit PBR fallback.
- `core/ShaderLibrary.fs`: project definitions, validation/CRUD, reference rewriting, `pruneAssignments`,
  layer/part/slot/prop resolution chain and `requiredPrograms` including base lighting for fade definitions.
- `world/SurfaceResolver.fs`: library-aware slice resolution, per-submesh diagnostic for unresolvable
  selections, local assignment validation, layer-scope mixed eligibility with independent-child exclusion.
- `world/ShaderUses.fs`: use discovery, live/registered validation, shared-edit validation and atomic rewriting.
- `world/Project.fs`: format 7 (`Shaders` + `Scenarios`), mandatory selection/reference validation, atomic
  `pollExternalWith` (validate before advancing the persistence tracker).
- `world/Zone.fs`, `state/GameplayState.fs`, `state/Command.fs`, `state/Undo.fs`: layer shader selections,
  library commands, live resolution refresh and transient previews (`previewLayerSettings`, part/prop preview,
  shared-library preview), accepted-reload history/draft clearing.
- `editor/Selection.fs`, `editor/SurfaceEditor.fs`, `editor/Inspector.fs`, `editor/ShaderPanel.fs`,
  `editor/ScenarioPanel.fs`: shader selection, inheritance display, live drag previews, switch/clear pruning
  with inline warnings, Shader library CRUD and usage display, registration refusal for invalid scenes.
- `render/SurfaceBinding.fs`: `StaticDiagnostic` → existing cel opaque pipeline with fixed magenta material;
  no new shader source or SPIR-V binary was added or modified.
- `project.manifest`: converted to format 7 with `SchoolGlass` and `Standard` definitions, layer selections,
  and all 196 window assignments converted to explicit `SchoolGlass` overrides.
- `mcp/Tools.fs`: project resource encodes the shader library; `register_scenario` validates via the shared
  `ScenarioPanel.tryRegisterContents` path.

## Commands run (final tree)

```bash
DOTNET_ROLL_FORWARD=Major dotnet build Sugoi.fsproj -nologo
DOTNET_ROLL_FORWARD=Major dotnet build test/Sugoi.Tests.fsproj -nologo
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
```

Results:

- `Sugoi.fsproj` build: **succeeded, 0 warnings, 0 errors**.
- `test/Sugoi.Tests.fsproj` build: **succeeded, 0 warnings, 0 errors**.
- Full suite: **1277 passed, 0 failed, 0 skipped** (single run, serialized xunit collection; includes the
  warmed allocation checks in `EnvironmentBatchTests` and `GameplayStateTests`; the suite was rerun after
  each implementation-review pass).
- Focused runs of the new review-finding tests (layer-scope eligibility, pruning warnings, registration
  refusal, atomic reload, shared/layer/part preview, diagnostic vs inheritance): **all passed**.

## Success-criteria evidence (automated)

- **SC-001 / conversion:** `ProjectTests.the bundled Midori School manifest converts to format 7 preserving
  every fade direction` compares all 196 converted `SchoolGlass` assignments/overrides against
  `test/fixtures/midori-fades.txt`; `the shipped Midori manifest carries all 34 definitions and 20 triggers...`
  verifies the converted manifest decodes and carries its definitions, triggers and motions.
  **Not run:** side-by-side visual near/transition/far/interior capture comparison (requires a display session).
- **SC-002 / sharing, layer inheritance and local edits:** `ShaderLibraryTests` precedence/inheritance cases;
  `EnvironmentLayerTests` resolution/inheritance/diagnostic cases; `SelectionTests` part/prop/part-flip and
  layer-switch pruning cases; `ShaderPanelTests` shared preview and accepted-reload draft clearing.
  **Not run:** interactive Shaders/Inspector viewing to confirm live on-screen appearance changes.
- **SC-003 / library safety:** `ShaderPanelTests.definition create duplicate rename and delete commit undo and
  persist` (atomic rename of live + registered references, delete refusal/success with undo);
  `an edit invalidating an explicit override is refused with no partial change`;
  `SelectionTests.registration validates mandatory selections and references but allows unavailable targets`;
  `McpTests.register_scenario refuses an unselected layer and leaves the manifest unchanged`.
  **Not run:** interactive multi-scenario editor session.
- **SC-004 / round trips and persistence:** `ProjectTests.reference assignments survive two round trips with
  slot precedence and explicit defaults`; `an assignment for a missing part remains authored and round-trips`;
  format-7 round-trip and old-version rejection tests; `ShaderPanelTests` persistence after library edits.
- **SC-005 / editor workflow (separate inheritance cases):** `ShaderLibraryTests` parameter-only precedence
  and explicit-selection independence; `SelectionTests.switching a part to a shader without a fade warns and
  prunes the override in one step` and `layer shader switch prunes incompatible part overrides with a warning
  in one step` (resetting a pruned override returns the scope to complete inheritance).
  **Not run:** manual Inspector/Shader panel interaction and `quickstart.md` editor steps.
- **SC-006 / required behaviours:** `ShaderLibraryTests.requiredPrograms includes base lighting for fading
  definitions and is invariant` (all four combinations → four techniques; `SchoolGlass` only → window + base;
  duplicate/rename invariant; `StaticDiagnostic` excluded).
- **Review finding regression coverage added:**
  - Layer fade eligibility: `ZoneTests.layer fade eligibility accepts a mixed scope excludes independent
    children and rejects opaque`.
  - Fade-only library base technique: `ShaderLibraryTests` fading-only case.
  - Atomic rejected external reload and accepted reload clearing: `ProjectTests.a rejected external reload
    keeps the file and tracker untouched while an accepted one clears history`.
  - Live parameter previews: `ZoneTests.layer preview re-resolves inheriting parts without changing authored
    settings`; `SelectionTests.part parameter preview updates the live slice without history and restore
    returns to authored`; shared preview + draft clear (`ShaderEdit` and `SurfaceEdit`):
    `ShaderPanelTests.shared definition preview updates live uses without history and accepted reload clears
    the draft` and the accepted-reload assertions in `ProjectTests`.
  - Diagnostic vs inheritance table: `EnvironmentLayerTests.only unresolvable selections receive the
    diagnostic technique while inherited scopes and parameter overrides resolve`.
  - Registration refusal / unavailable target acceptance: `SelectionTests` and `McpTests` tests above.
  - Pruning warnings: `ShaderLibraryTests.pruning removes only overrides incompatible with a shader switch
    and reports them`, plus the two `SelectionTests` switch tests.

## Implementation-review fixes (post-signoff pass)

All nine findings from the implementation review were fixed and covered by regression tests:

1. **Unloaded layer fade switch crash** — `SurfaceResolver` geometry eligibility now guards
   non-resident/cleared renderers (`submeshesIfResident`) and defers validation; live and registered
   layer validation skips unavailable parts. Test: `ZoneTests.switching an unloaded layer to a fading
   shader defers validation without crashing` (also edits the shared definition while unloaded).
2. **MCP `set_scenario_contents` invalid references** — validates the proposed registry with
   `ShaderUses.validateRegistry` before committing. Test: `McpTests.set_scenario_contents rejects a
   scenario whose shader reference cannot be reopened` (registry and manifest unchanged).
3. **Pending write retry overwriting rejected external edits** — `Project.Store.RetryBlocked` blocks
   passive retries after a rejected/unreadable external change, and a retry also compares the current
   file text with `LastText` before writing; a deliberate new author edit clears the block. Test:
   `ProjectTests.a pending write retry does not overwrite a rejected external edit` (retry before and
   after the poll rejected, then deliberate edit written).
4. **External reload eligibility gap** — `GameplayState.validateExternalReload` now runs the same
   affected-use `ShaderUses.validateLibraryChange` policy as shared edits plus full resident-registered
   eligibility (`validateRegistryEligibility`). Tests: `ProjectTests.external reload validates fade
   eligibility for resident live and registered targets` (including an incoming scenario assignment
   change with an unchanged library) and `ShaderPanelTests.shared edit refuses a fade on a resident
   registered opaque target`.
5. **Layer drag lost intermediate value** — added `EditorState.LayerShaderEdit` and
   `Inspector.layerShaderDraft`; the layer drag retains its draft across frames and commits the
   draft's final value on release. Test: `SelectionTests.layer shader draft retains the in-progress
   direction and clears only stale or other-layer drafts`.
6. **Eligibility including independently overridden slots** — part, target and layer eligibility
   count only inheriting submeshes (excluding independently selected slots at part and layer scope).
   Tests: `EnvironmentLayerTests.whole-scope fade eligibility excludes independently selected material
   slots` and `ZoneTests.layer fade eligibility excludes parts whose blended slot is independently
   selected`.
7. **Unassigned prop blocking unrelated edits** — shared-edit validation computes changed definitions
   and validates only affected chains/targets; `requireSelection` is false for library edits. Test:
   `ShaderPanelTests.an unassigned prop does not block unrelated definition edits`.
8. **Override-removal warnings shown before choosing** — added `Selection.switchWarnings` and
   `Selection.layerSwitchWarnings`; Inspector layer/part/prop shader choices render the affected
   override count alongside the choice and list the warnings in a tooltip before immediate commit.
   Test: `SelectionTests.switch warnings are calculated before committing without changing state`.
9. **Usage discovery allocations and preview invalidation** — `editor/ShaderPanel.fs` caches all uses
   on `EditorState.ShaderUsageCache` (keyed by library/scenarios/undo-stack reference and zone count);
   `Zone.refreshSurfacesChanged` re-resolves only placements whose effective definition changed.
   Tests: `ShaderPanelTests.usage discovery caches until authored state changes` and
   `shared preview re-resolves only placements using the changed definition`.

One warmed allocation check (`GameplayStateTests.mixed loaded and unloaded layers reconcile...`) showed
a transient failure on a full-suite run and passed when rerun and on the final full-suite run; this is
the known tiered-JIT flake noted in the baseline.

## Second implementation-review fixes

1. **Undo after streaming crash** — `Zone.setLayerSettingsWith` no longer throws on geometry eligibility
   mismatch (Selection still refuses new invalid edits before committing), so undo can restore a
   historical selection accepted while unavailable; `reportUnresolvedPartSurfaces` now validates the
   layer's current selection with `SurfaceResolver.validateLayerEligibilityCurrent` and reports deferred
   incompatibility once the layout attaches. Test: `SelectionTests.undoing a shader change after
   streaming restores an incompatible selection with a diagnostic`.
2. **Discarded preview surviving accepted reload** — `GameplayState.acceptExternalReload` now refreshes
   every live zone's slices after replacing the library, clearing any uncommitted local preview even
   when definitions are unchanged. Test: `ShaderPanelTests.accepted external reload restores an
   outstanding local layer preview`.
3. **Explicit fade on an inherited-fade opaque slot** — `SurfaceResolver.validateEligibility` now
   validates a fade whenever a scope becomes an independent selection (inherited fade -> explicit
   fade), not only when the fade first appeared. Test: `EnvironmentLayerTests.an explicit fading slot
   on an opaque material is rejected even when the parent fades` (slot and whole scopes).
4. **Invalid intermediate direction previews** — Inspector part/prop previews validate `Inside` before
   previewing, and `Selection.previewLayerSettings`/`previewPartAssignments`/`previewPropAssignments`
   reject invalid intermediate assignments, retaining the last valid appearance. Test extended in
   `SelectionTests.part parameter preview updates the live slice without history and restore returns to
   authored`.
5. **Per-frame usage formatting allocations** — `ShaderUsageCache` also caches the formatted lines for
   the selected definition, invalidated with the usage cache or a selection change. Test extended in
   `ShaderPanelTests.usage discovery caches until authored state changes` (formatted lines returned by
   reference equality on repeat calls).

## Third implementation-review fixes

Validation paths were consolidated around one eligibility rule in `world/SurfaceResolver.fs`:

- **Local child edits revalidate parent scopes** — `Selection.setLayerSettings` now validates the layer's
  proposed settings with `SurfaceResolver.validateLayerEligibilityFor` whenever its shader or part surfaces
  change, and `validateEligibility` rechecks an explicit whole fade when slot shader ownership changes.
  A part/slot explicitly selecting a non-fade definition can no longer leave a fading parent covering only
  opaque geometry. Test: `SelectionTests.a child shader selection cannot invalidate its fading parent layer`.
- **Unavailable geometry vs known incompatibility** — explicit slot fades on a missing material slot defer
  instead of being refused; `validateTargetEligibilityForRange` and local `validateEligibility` share the
  same rule. Shared-edit validation now uses effective-definition affected checks and scope-specific target
  validation, so independent children are excluded from unrelated parent edits. Test: `ShaderPanelTests.a
  missing material slot with an independent fade does not block parent edits or reloads` (the outdated
  missing-slot refusal expectation in `EnvironmentLayerTests` was updated to deferral).
- **Parameter-only overrides are not fade targets** — whole/slot eligibility only evaluates explicit shader
  selections; a parameter-only override inherits the parent fade scope, consistently across editing,
  registration and reload. Test: `SelectionTests.a parameter-only override on an opaque slot validates
  consistently across editing registration and reload`.
- **Explicit success results for shader naming** — `Selection.createShaderDefinition`,
  `duplicateShaderDefinition`, `renameShaderDefinition`, `deleteShaderDefinition` and
  `editShaderDefinition` return `bool`; the Shaders panel only selects/clears on success. Test:
  `ShaderPanelTests.failed shader naming operations return false and leave the library unchanged`.
- **Final display-string caching** — `ShaderUsageCache` caches the formatted header and indented usage
  lines (`usageDisplayCached`); the panel draws cached strings directly with no per-line `sprintf`. Test
  extended in `ShaderPanelTests.usage discovery caches until authored state changes`.

## Fourth implementation-review fixes

1. **Ambiguous parts produce incorrect eligibility** — `SurfaceResolver.liveLayerRangesFor` and
   `ShaderUses` live/template validation now resolve part assignments through the same unique-part
   lookup as rendering (`EnvironmentLayer.buildPartLookup`/`assignmentsAt`; template key counts), so an
   ambiguous override is retained for recovery but ignored for parent eligibility and target geometry.
   Tests: `SelectionTests.ambiguous part overrides do not affect layer fade eligibility`,
   `ShaderPanelTests.an ambiguous unresolved fade does not block an unrelated external reload` and
   `ShaderPanelTests.ambiguous part references in a registered scenario are ignored for reload
   eligibility`.
2. **Shared parameter drag committing an intermediate** — `editor/SurfaceEditor.fs` now retains the
   draft (even invalid) across the gesture (`shaderDraft`), previews only valid values, and on invalid
   release reports and clears without committing; invalid edits leave library and history unchanged.
   Test: `ShaderPanelTests.shared shader draft retains invalid intermediates and clears only stale or
   other-definition drafts`.
3. **Usage entries indistinguishable across repeated layers** — `ShaderUses.usesInLayer` now includes
   the layer name in every part usage owner (`layer '<name>' part '<part>' ...`). Test:
   `ShaderPanelTests.usage entries distinguish repeated environment layers by layer name`.

## Fifth implementation-review fixes

1. **Shader names could corrupt the saved manifest** — `ShaderLibrary.validateName` refuses nonblank,
   trimmed names containing double quotes or control characters; wired into `validateDefinition`,
   `tryCreate`, `tryDuplicate`, `tryRename` and `ofList`, so create/duplicate/rename fail before any
   library or history change and valid awkward names still round-trip. Tests:
   `ShaderLibraryTests.shader definition names reject characters that cannot round-trip through manifest S-syntax`,
   `ShaderPanelTests.failed shader naming operations return false and leave the library unchanged`,
   `ProjectTests.shader names with spaces brackets semicolons and backslashes round-trip through the manifest`.
2. **Deferred eligibility diagnostics disagreed with reload/registration** — `unresolvedAssignments` and
   `unresolvedPartSurfaces` moved from `world/EnvironmentLayer.fs` into `world/SurfaceResolver.fs` and reuse
   `validateWholeFadeTarget`/`validateSlotFadeTarget` and the unique-part lookup: independently selected
   children are excluded, parameter-only overrides inherit their parent, and missing material slots and
   invalid bounds are still reported. Test:
   `EnvironmentLayerTests.deferred eligibility excludes independently selected children and accepts parameter-only overrides`.
   Callers updated in `world/Zone.fs`, `test/EnvironmentLayerTests.fs` and `test/SelectionTests.fs`.
3. **Inspector did not fully expose parameter ownership** — `Inspector.shaderOwnership` classifies a
   nearest-first labelled scope chain into separate `Selection` (explicit here / inherited from a named
   scope) and `Parameters` (definition default / inherited from a named scope / local override) sources,
   shown for layers, parts/whole and material slots; the layer subject also gained **Open in Shaders**.
   Test: `SelectionTests.shader ownership reports selection source and parameter source separately`.

## Sixth implementation-review fixes

1. **Shader names that still corrupted the manifest** — `ShaderLibrary.validateName` now checks the actual
   Prime manifest codec round trip (`scstring` → `scvalue<Symbol>` → `symbolToValue<string>`) instead of
   enumerating hazards, so names such as `#1`, `;Glass` and `#ff` that Parse as numbers or comments are
   rejected alongside quotes and control characters. Tests: the accepted/rejected name battery in
   `ShaderLibraryTests.shader definition names reject characters that cannot round-trip through manifest S-syntax`;
   `ProjectTests.shader name acceptance agrees with the actual manifest round trip`;
   `ProjectTests.registered assignments using special-character shader names round-trip` (layer and prop
   assignments using `A B`, `Glass;Edge`, `#Glass` and `A[B]` are saved and reloaded intact).
2. **Switching fading definitions bypassed eligibility** — `SurfaceResolver.validateLayerEligibilityFor`
   only exempts override edits to the same already-accepted definition; `validateEligibility` also
   revalidates an explicit whole fade when its selected definition changes. Historical assignments still
   restore through undo because undo uses the Zone setters. Tests:
   `EnvironmentLayerTests.switching between fading definitions revalidates known geometry` (part and prop),
   `SelectionTests.switching an incompatible loaded layer to another fade definition is refused`.

## Seventh implementation-review fixes

1. **Suggested window direction inaccessible** — the Inspector's part/prop surface scope now offers
   **Use suggested direction**, using the existing geometry-based `suggestedInside` proposal and committing
   a local inside override through `commitOverride` (the undoable assignment path), leaving inherited or
   explicit shader selections unchanged. Test:
   `SelectionTests.a suggested direction commits as a local override preserving the shared layer selection`.
2. **ImGui label sequences in shader names** — `ShaderLibrary.validateName` refuses names containing `##`
   (including `###`), since ImGui treats it as the display/id separator that truncates labels and can share
   widget ids; accepted names can no longer interfere with selection controls. Tests extended in
   `ShaderLibraryTests.shader definition names reject characters that cannot round-trip through manifest S-syntax`,
   `ProjectTests.shader name acceptance agrees with the actual manifest round trip` and
   `ShaderPanelTests.failed shader naming operations return false and leave the library unchanged`.

## Eighth implementation-review fixes

1. **Uncommitted shader previews survived entering Play mode** — `GameplayState.cancelShaderPreviews`
   restores the committed project library (via `restoreShaderLibrary`), refreshes every live zone's
   authored resolved surfaces, and clears `SurfaceEdit`/`ShaderEdit`/`LayerShaderEdit`;
   `GameplayScreen.applyModeTransition` invokes it when leaving editing mode (`wasEditing && not Editing`).
   Tests: `ShaderPanelTests.leaving editing mode cancels local shader previews and clears shader drafts`
   and `ShaderPanelTests.leaving editing mode restores the committed shader library after a shared preview`.
2. **Shader rows could collide with editor widget IDs** — definition rows in `editor/ShaderPanel.fs` and
   the shader combo rows in `editor/Inspector.fs` now each push/pop their own ImGui ID scope by
   definition name, so a shader named `New shader name` or otherwise matching another label cannot collide
   with that widget's ID. No new name restrictions were added.

## Ninth implementation-review fixes

1. **Duplicating during a shader drag left a stale preview** — `Editor` now cancels outstanding shader
   previews (`GameplayState.cancelShaderPreviews`) before shortcuts that change selection or history
   (delete, duplicate, undo/redo, clear world), and the Inspector's stale-draft branches also restore
   previews instead of clearing the draft alone. Test:
   `SelectionTests.duplicating during a shader preview cancels the preview before selecting the copy`.
2. **Duplicating a configured prop reported a false shader error** — `Spawning.duplicate` now spawns the
   prop through `Zone.spawnPropStateWith` with the complete copied `PropState` (assignments included),
   instead of spawning an empty prop and assigning surfaces afterwards. Test:
   `SpawningTests.duplicating a prop copies its shader assignments without a false diagnostic`.

## Tenth implementation-review fixes

1. **Critical: idle shader controls generated edits every frame** — the root cause was P/Invoke boolean
   marshalling: cimgui returns a one-byte C++ bool, while .NET's default Boolean marshalling read a
   four-byte BOOL, so idle `isItemDeactivatedAfterEdit()`/`dragFloat()` returned true. Every boolean
   return and boolean/byref parameter in `render/ImGui.fs` and `render/ImGuiSdl3.fs` now uses
   `UnmanagedType.I1`. `ShaderLibrary.tryEdit` returns the existing library when the composition is
   unchanged, and `Selection.editShaderDefinition` skips history/persistence for that no-op. Added
   `ImGui.getIO()` so tests can set up a real frame. Native regression tests:
   `ShaderPanelTests.idle Inspector and Shaders frames preserve assignments undo depth and persistence`
   (draws four real ImGui frames through the bundled libcimgui, asserting undo depth, authored
   assignments, library identity and that no manifest is rewritten) and
   `ShaderPanelTests.editing a shader definition to its existing composition records nothing`.

## Eleventh implementation-review fixes

1. **Cancelled shader gestures could still commit on mouse release** — `ImGui.cancelActiveInteraction`
   clears the active widget via `igClearActiveID` when a context exists, and `cancelShaderPreviews`
   (plus accepted external reloads) invokes it, so a held mouse can no longer drive or commit a
   cancelled drag. Surface drag scopes now include the target entity/layer/epoch/scope in their ImGui
   ID, layer shader controls push a layer-scoped ID, and the Inspector/layer/shared release handlers
   commit only when a draft owned by the current target (or a same-frame edit) is active, otherwise
   restoring the committed preview. `ImGui.getIO`, `currentContext`, `getItemRectMin/Max` and `getStyle`
   were added for native interaction tests. Tests:
   `ShaderPanelTests.duplicating during a native shader drag does not commit the cancelled gesture` and
   `ShaderPanelTests.undoing during a native shader drag does not commit on release or clear redo`
   drive real mouse press/move/release events through the bundled libcimgui.

## Twelfth implementation-review fixes

1. **Uncommitted shader previews survived returning to the main menu** — the Escape handler in
   `Editor.handleShortcuts` now calls `cancelShaderGesture` before requesting the `MainMenu`
   transition, restoring committed library/surfaces and clearing drafts and the active interaction.
   Test: `ShaderPanelTests.Escape cancels local and shared shader previews before returning to the main menu`.

## Thirteenth implementation-review fixes

1. **Shaders panel obscured the viewport by default** — `native/cimgui_sdl3.cpp` now docks `Shaders`
   in the right column beside the Inspector, and `editor/ShaderPanel.fs` renders its usage list in a
   fixed-height (220 px) scrollable child region so large use counts no longer grow the floating window
   over the live preview. Added the `cimgui_is_window_docked` shim / `ImGui.isWindowDocked` binding.
   Test: `ShaderPanelTests.the default dock layout docks the Shaders panel beside the Inspector`.
2. **Open in Shaders did not focus the panel** — both Inspector buttons now use
   `Inspector.openDefinition`, setting `SelectedShader` and `PendingFocus = Some "Shaders"`. Test:
   `ShaderPanelTests.opening a definition selects it and queues focus for the Shaders panel`.

## Deferred / not verified in this environment

- The manual `quickstart.md` editor and visual checks (items 1–10) were **not** executed: no SDL3 display
  session/GPU was available. `ShaderPanel.draw`/`Inspector.draw` ImGui frame code and the rendered magenta
  diagnostic appearance were not exercised interactively; the diagnostic technique/material mapping is
  covered through resolver/binding tests and slice assertions.
- No shader sources or SPIR-V binaries were rebuilt or modified; the Spec 123 binaries are assumed unchanged
  by construction (git diff shows no `shaders/` changes).
- No commit was created; all changes remain in the working tree.
