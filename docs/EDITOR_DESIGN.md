# Editor Design

**Status**: Design. This document governs the editor's architecture, workspace,
interaction model, and undo model. It is a port of `ocaml-game`'s editor design
(`ocaml-game/docs/EDITOR_DESIGN.md` + the D-009…D-017/D-020/D-021 decisions) to
F#, adapted to the Sugoi roadmap and data model. It is built incrementally
across the editor phases of `docs/ROADMAP.md`.

## Purpose

The editor is a **scene/scenario authoring tool** for a narrative game: place
actors and props, lay waypoint paths, place triggers and wire them to cue
scripts, and assemble scenarios from zones and characters.

## Principles

1. **ImGui-native** — use ImGui's immediate-mode widgets (`InputText`,
   `DragFloat`, `InputFloat`, `Combo`, `ColorEdit`, `Checkbox`, `TreeNode`,
   list boxes, docking, context menus) instead of hand-rolled text buffers and
   pixel-magic layout. The reference's ~50 fixed byte-buffers + `editing` flags
   are the raylib limitation this removes.
2. **One docking workspace** — a single editor workspace with dockable panels,
   not the reference's fragmented `Shift+1..6` screens.
3. **Live-edit** — the editor and runtime share one live cue tree; backtick (`` ` ``)
   toggles between play and edit with no cloning.
4. **Undo everywhere** — every editor mutation of *scene* state is an undoable command, on **one**
   history for the gameplay state (`specs/048-unified-undo-stack`). A zone move, an add and a delete are
   steps on it too, which is what keeps an edit undoable after the developer has moved away from the zone
   it was made in. Session-scoped authoring state that is not a scene edit — the collider overlay's
   visualisation preference — is a direct write, and the zone registry (D-023)
   still is, though the per-zone reason it was given no longer applies.
5. **Data-oriented** — editor state is a small record (mode, selection, tool,
   camera, undo stack); no per-field text-buffer bloat.

## Workspace

A single editor workspace with a menu bar and dockable panels (ImGui docking):

| Panel | Dock | Purpose |
|-------|------|---------|
| **Viewport** | center | 3D scene, selection, gizmos, waypoint/trigger overlays |
| **Outliner** | left | hierarchical tree: Zone → Actors/Props/Waypoints/Triggers; tabs with Scenario and Zone Registry |
| **Inspector** | right | the single editing surface: the selected item's properties (entity / layer / scenario / zone entry); tabs with Cue, Advent and Miscellaneous |
| **Asset Browser** | bottom | actors/props spawn at the chosen anchor; clicking an environment adds an environment layer to the active zone |
| **Dialogue** | bottom | the dialogue state put on screen by hand — shown, kind, speaker, expression, text (spec 038) |
| **Songs** | bottom | the global music bed — add music assets, a row each with transport, a scrub, a weight and a loop toggle over one master (spec 087) |
| **Shaders** | right | the project shader library — list/create/edit/duplicate/rename/delete definitions, the per-program editors (Standard ground and channel rows, Window inside, Grass effect rows, read-only AnimeActor), Add/Remove grass conversion, map controls, default actor shader selector and live/saved/project usage display (specs 124/125/132); a tab beside the Inspector, with its usage list in a bounded scroll region |

The sub-editors are dockable windows/tabs opened from a **Window** menu, not
separate screens. Scenario and Zone Registry dock as tabs in
the **left** panel (alongside the Outliner) and are shown by default:

- **Advent** — the story milestones as an ordered **string set** (spec 082), edited by naming one and adding it or removing it (spec 055), docked on the **right**.
- **Shaders** (spec 124) docks on the **right** beside the Inspector so shared-definition edits keep the live scene visible; **Open in Shaders** selects the definition and queues focus for the panel, and the usage list scrolls within a fixed-height region.
- **Scenario** — the game's scenarios, one row each, named by hand: a text field + **Add** names one, **Delete**
  removes it, **Register** files the current scene's zones (each with its staging and its narrative entities) and the
  cue under it, **Clear** empties it but keeps the name, and **Fork** runs it — ensuring and restaging the
  scenario's zones, appending its entities and forking its cue, as one step on the one history (specs 070, 078, 079;
  a scenario is a plain string and the library is an ordered map since `specs/083-scenario-strings`).
- **Zone Registry** — **retired** (`specs/079-scenario-owned-zones`): a scenario owns its zones' staging, zones are
  addressed by **name**, and the store and its panel are gone. Clicking an environment in the Asset Browser
  **adds an environment layer** to the active zone as one `LayerAdd` step (spec 114); layer placement, settings,
  link, reset and removal live in the Inspector's layer subject when a layer is selected.

The **Cue** panel (spec 047) and the **Advent** panel (spec 055) are the exceptions among the
sub-editors: they dock as tabs beside the **Inspector** in the **right** column rather than in the
left, because what the Cue edits is a cue rather than a place in the scene and what the Advent edits
is a set of story facts rather than a place, and the right column is where the editing surfaces are.
The Cue presents the cue as a recursive tree list (D-013): nothing that is executing can be retuned,
replaced or removed, everything ahead of it can be edited, an addition is always taken, and its edits
are steps on the one undo history (D-010, `specs/049`). The Advent presents the milestones as a text field, an
**Add** and a list with a **Remove** per row, and an add or a removal is likewise a step on the one history
(D-011, `specs/055`, `specs/082`).

The **Miscellaneous** panel (spec 059) docks on the **right** too: it is the home for **game-wide runtime
tuning** — values that belong to no zone and no selection, so they cannot live in the Inspector. Its first
control is the screen **fade level**, a slider over 0..1 for the black overlay the gameplay screen draws
over the rendered game view. Unlike the Cue and Advent panels it writes the value **in place**, not as a
step on the history, because it is live screen state rather than an authored edit (the same class as the
Cast binding and the collider overlay, D-022). Its second control is the **Live reload** toggle (spec 096): with it
on (the default), an external edit to `project.manifest` — by the author in a text editor, or by a coding agent — is
picked up while editing, without a restart; it too writes transient editor state in place, not a step on the history.

The **Dialogue** panel (spec 038) docks by exception as a tab beside the **Asset Browser** at the
**bottom** rather than in the left column, because it is a line of text and wants the dock's width —
the 20 % left column would wrap it. Like Cast and the Zone Registry it writes the state it edits
directly rather than through the Inspector (D-011), since the dialogue state is runtime screen state
rather than a selection.

The **Songs** panel (spec 087) docks at the **bottom** too, a tab beside the Asset Browser and the
Dialogue: it is a wide, list-shaped surface — a picker and a row per song — rather than one selection,
so the right column (and certainly the 20 % left column) would wrap it. Its weight, master, loop and
row-set edits are `SetMix` steps on the one history (D-011); its transport and scrub are runtime and
record nothing.

The **Inspector** is the single editing surface (one selection → one Inspector):
list panels navigate/select/add/delete, and the Inspector shows the selected
item's settings. A trigger's cue is edited inline in the Inspector.
Cast, the Zone Registry and the Scenario panel are the three surfaces that
edit in place rather than through the Inspector (D-022, D-023, spec 070), because what they
edit — a slot, a place, a scenario — is not a selectable item: there is one for every look of
every member, one for every variant of every zone, and one for every declared scenario.

## Interaction model

- Backtick (`` ` ``) toggles edit mode; `Tab`/`Shift+Tab` move keyboard focus
  between widgets (`Enter`/`Space` activate). App shortcuts yield while a text
  field is being edited.
- Left-click selects (raycast); right-drag looks (pitch/yaw); right-drag + `WASD`
  flies (`Q`/`E` up/down). There is no scroll zoom: the wheel collides with
  scrolling in the editor's panels, so the camera is fly-only.
- Tools: `1` move, `2` rotate, `3` scale, `Q` snap toggle.
- Keyboard nudge: `Shift` + `W`/`A`/`S`/`D`/`Q`/`E` (camera-relative move/rotate/
  scale, held to repeat).
- `F` focus on selection, `Del` delete, `Ctrl+D` duplicate,
  `Ctrl+Z` / `Ctrl+Shift+Z` undo/redo, `Ctrl+Shift+C` clear the world (**Edit → Clear World**).

## Ownership (D-020, D-021)

The **gameplay screen owns the scene and camera**; the editor is a togglable
layer (`editing : bool`) that reads and mutates the gameplay screen's
scene/camera without owning them.

- `GameplayScreen` owns `zones`/`camera`/`editor`/`editing`.
- `EditorState` holds only transient editor UI state (selection, tool, undo
  stack, drag, mouse).
- Editor functions take the gameplay state and read/write it without owning it —
  this avoids a `GameplayScreen ↔ Editor` module cycle by splitting the data
  (`GameplayState`) from the behaviour (`GameplayScreen` / `Editor`).
- `Shell.fs` stays screen-agnostic: it calls `ScreenManager.update`/`draw` and
  presents the returned scene; `GameplayScreen` calls into `Editor`.
- The optional **MCP editor server** (`specs/108`, `docs/MCP.md`) is not a second editor. Its tool
  handlers run on the frame thread through the same write paths (`Spawning`, `Selection`,
  `ScenarioPanel`, `AdventPanel`, `Undo`), so they inherit the active-zone rule, selection parity and
  capacity/validation rules, and each accepted call is one step on the one undo history. It is
  edit-mode only; play, runtime, audio and camera controls are deliberately absent from its surface.

## Command / undo model (D-011)

Every editor mutation goes through a command with `apply`/`undo`, pushed onto an
undo stack. Commands store **values** (not closures):

- Every content command names the **place** it acts on (`specs/077-commands-carry-zone`), so a step acts on its own
  zone rather than whichever place is active, and a `Batch` may span places. `ZoneMove` remains a step because
  switching the active place is itself an edit the author can undo, not because undo depends on it.
- Entity commands store an `EntityRef` (kind, index, generation, and the
  layer `PartEpoch` for parts) so undo survives entity deletion and slot reuse.
  Restoring a deleted entity re-occupies its recorded slot via `Occupy`, which
  raises if the slot is taken. Each kind's entities live in their own slot map —
  actors, placed props, each environment layer's parts, waypoints, and triggers —
  and layer add/remove/reset either appends/compacts the ordered layer array or
  replaces a layer value in place, so a recorded slot is free when undo runs. That
  rests on no untracked `Add` ever reusing a recorded slot, so entity creation is
  funnelled through `editor/Spawning.fs`, which pairs every `Zone.spawn*` with the
  command that reverses it; `AssetBrowser`/`Selection` must not call `Zone.spawn*`
  directly, and `Zone` checks the slot is free before building resources. A part
  ref's epoch ties it to its owning layer, so a part command applied while a
  different layer (or a reset layout) is in place is a no-op (a delete or transform)
  or fails loudly (a restore, which the LIFO order makes unreachable) rather than
  acting on the wrong part. Layer removal/reset and undo/redo drop stale part or
  layer selections, so the Inspector never shows a dangling subject.
- A create or delete carries the kind's **own authored value**: a record of its
  own holding the authored state and nothing the engine rebuilds, so no step has to
  clear a derived body or renderer to make it storable — a payload cannot hold one.
  There is deliberately no kind-agnostic create/delete payload, so undo restores
  every authored property of a kind rather than only the ones all kinds share, and a
  field added to a kind is either carried automatically or fails the build until it
  is classified as authored, derived, or runtime. Recording an entity is reading
  that value, and producing a live entity from it happens in one place per kind
  (`Zone.occupy*`/`spawn*`, which rebuild the body and renderer). A payload's **type** is defined where the
  thing it describes is — `ActorState`/`PropState`/`EnvironmentLayer` in `world/Entity.fs`, `LightSettings` in
  `render/Texture.fs`, the whole of a zone's contents (`ZoneContents`, with `captureZone`/`occupyZone`) in
  `world/Zone.fs` — so the `Command` union names them rather than owning them.
- A command may be **several mutations that were one gesture** (`Batch`): applied forwards,
  reversed backwards, so one command stays one undo step for a gesture that has to replace a
  zone's layers and every prop standing in it at once (`specs/035-zone-template-props`, `specs/114-environment-layers`).
  It is not a transaction: the commands inside carry their own payloads and are commands that
  already exist, so a batch says nothing a sequence of commands could not — only that they
  were one action.
- One step can span the whole world: **Clear World** (`specs/084`) retires every zone and installs a fresh **start**
  place, and resets the running cue, as one `Batch` — a state-level `ZonesClear` (carrying each zone's name and
  `ZoneContents`, and the active place) paired with a `SetCue` to empty. Like a zone add/delete or a cue edit it is
  carried by `Undo`, not the zone-level runner, and it reuses the delete-time teardown (`Zone.release` plus
  reference-assessed layer-source release). The camera and the scenario library are untouched.
- Non-entity surfaces (scenario, advent flags, cue root) store
  **name-keyed before/after snapshots** of the immutable map/set entry. The cue's has landed
  (`specs/049-cue-on-one-history`): its edits are `SetCue` steps — before/after cue values — on the one history,
  pruned on the way into play (D-010). The adventure flags' has landed too (`specs/055-advent-flags`): its edits are
  `Advent` steps — the set before and after the edit — on the same history, carried by `state/Undo.fs` because the
  set is not a zone's. The scenario's has landed too (`specs/083-scenario-strings`, `specs/098`): its register, clear
  and delete edits are `SetScenario` steps on the same history.
  The surfaces expected
  to need one are not among them: the zone registry (D-023) is a direct write, because it is not a scene edit and re-making an entry by hand
  costs less than the stack would. The Inspector's actor animation and morph
  sections (`specs/036`, `specs/037`) are a third: an actor's animation slots and
  its morph weights are runtime state on its renderer, which a command payload may
  not hold, so their add/remove/weight edits are direct writes too — and, like the
  rest of the runtime, are not persisted. The Dialogue panel (`specs/038`) is a
  fourth: the dialogue state is runtime screen state, not a scene edit and never
  persisted, so its shown flag, kind, speaker, expression and text are written
  directly — the panel records no command and stores nothing beyond the state.
- Property edits are per-kind rather than generic: `Transform` and `Rename` cover
  the properties every kind shares, and a kind with an editable property of its own
  has its own command for it (`TriggerSet` for a trigger's volume and prompt, `Link`
  for a waypoint's link). A kind-specific edit is recorded by that kind's command, so
  a new kind brings its own rather than widening a shared one.
- Continuous edits (gizmo/slider drag) coalesce into a single undo step by
  merging consecutive commands with the same key.

`Command.apply`/`undo` take one zone plus the physics world and the asset manager as **values**, so
`Command` depends on neither state container — avoiding a `Command → GameplayState → EditorState →
Command` module cycle. The state-level runner resolves a content command's named place to its zone
(`Command.placeOf`) before delegating, so `Command` still names no state container. (The advent flags live on `SharedState`; the zone registry
and the physics world live on `GameplayState`; `Command` reads none of them directly.) The
**history** is one, on the gameplay state:
`state/Undo.fs`, compiled after `GameplayState`, carries the state-level runners and the steppers,
because a step may be a zone move, an add, a delete or a cue edit, which only the state can carry out
(`specs/048-unified-undo-stack`, `specs/049-cue-on-one-history`). The `Command` *type* stays where it is — moving it would be that cyclic
edge — and only the runners moved.

## Live-edit and the cue's undo (D-010)

A cue is one immutable **value** (`world/Cue.fs`) that *is* its own run: advancing it
returns the next value, and the cue on the screen shrinks as it runs, down to `Fin`. So
"live-edit" is not about keeping a mutable runtime in step with a template — there is no
mutable runtime to fall out of step with, and no template beside it.

Undo targets the **cue** (`specs/046`); there is no separate run to keep off a stack. The cue's edits ride the
one history on the gameplay state (`specs/048-unified-undo-stack`) as `SetCue` steps, each carrying the cue
before the edit and after it — the same before/after value snapshot every zone-level command already uses, and a
snapshot is one reference because a cue is immutable. The panel needed a history of its own only while the stacks
were per zone and a cue spans zones; with one history that reason is gone, so the second history, its field and
its two Undo/Redo controls went with it (`specs/049-cue-on-one-history`).

On the way into play the cue's **steps** are pruned from both sides of the history — the cue advances while
playing, so a step recorded against it could no longer be applied cleanly — while every zone step stays. That is
what keeps `specs/048`'s property that a scene edit made before a play is still undoable after it. `Ctrl+Z`,
`Ctrl+Y` and the Edit menu are the entry points (`specs/049`); the panel draws no control of its own.

The earlier template/runtime framing — an immutable `Cue_Op` template, a mutable
`CueState` runtime, and a `state_map` — was measured and retired; the note is
`docs/CUE_MODEL_DECISION.md` and the engine is `specs/046`.

## Cue editor (D-013)

The cue editor presents the recursive cue tree as a recursive **tree list**
(indented `TreeNode`s), not a node graph — a graph would misrepresent a
structure that is a recursive union — and, while it runs, a cue value that
shrinks, rather than a mutable node per op (`specs/046`).
The interaction has landed (`specs/047`) as select, per-node properties, add and remove: a
row per container with its children indented beneath it, and nothing that is executing retuned,
replaced or removed, so an edit never disturbs what is running — save that a `Sequence`
always takes a child on its queue, since a queue's tail lies ahead of the running op.
**Reorder is not in that cut**: the reference names it, and it is the obvious
addition to make next.

Every dropdown in the cue editor — the op **kind**, the character, place, advent, waypoint, trigger and
clip/morph choosers — is **filterable** (`specs/068-autocomplete-cue-combos`): open it and type, and the list
narrows to names containing the text (case-insensitively); **Enter** takes the top match and dismisses the
dropdown. The advent chooser (`specs/082`) also accepts a name that matches no current milestone, so a cue may
name an advent before it is added; typing it does not add it to the set. The grouped kind list shows **flat**
while a filter is entered and its groups when it is cleared. A
pick is the same edit as before — one step on the one history — so this changes how an option is *found*, not
what choosing it writes.

## Cast panel (D-022, retired)

D-022 once described the **Cast panel**: a tree that assigned an actor asset to each member-and-look
*slot* in place, with a Spawn control that placed a bound slot's actor. `specs/074-retire-cast` retired it.
The look vocabulary, the slot → actor asset binding, the panel and the roster all left the game: the closed
`Character` union that briefly lived in the removed narrative engine is gone, and a portrait line's speaker — like
a cue's actor — is a plain **string**, resolved to her actor asset by name (the asset manager's name index).
Placing an actor is the Asset Browser's job, which already named an asset directly, so the panel's
"assign directly, place undoably" split is gone with it. The reasons recorded below are kept for history.

The cast panel was a tree that assigns **in place**: each member is a collapsible node, and
under her one row per look, each row naming the look and holding the actor asset bound to
that slot. An earlier shape — a list of members, each selected and then edited in the
Inspector — is rejected for two reasons: a *slot* (a member and a look) is not a selectable
item in the one-selection model, so the Inspector would need a second notion of what is
being edited; and binding every slot through a two-step round trip each is worse than
doing it in the list, which is where a member's other looks are visible for comparison.

This was why the binding is neither undoable nor routed through the command system at all. The reason given
was that the undo stacks were per zone (`GameplayState.UndoByZone`), swapped on a zone switch so an
edit's undo always applied to the zone it was recorded in — and the cast binding outlives
every zone, so an assignment parked in one zone's stack was unreachable from every
other, and was discarded outright when that zone was deleted. **That reason is gone**
(`specs/048-unified-undo-stack`: one history, no swap), and the binding has since been retired outright.
Assigning to it was a
direct write, like the collider overlay's visualisation preference, both of which the code
treats as binding actions rather than scene edits. (A zone's player designation used to be
cited here as a third; it is neither project-scoped nor, since
`specs/045-undoable-player-designation`, a direct write — D-025.) A project-scoped stack is a
real gap, but it is a gap for the *editable* surfaces that do not yet ride the one history (the
scenario, and the cue root); the adventure flags, which used to be named here, have landed as an
`Advent` step on that history (`specs/055-advent-flags`). The zone registry, which since `specs/034-zone-registry` does
exist, answered the same way (D-023).

Assigning was not the panel's only act. A slot with an asset bound could also **place** it: the panel's
Spawn control created an actor in the active zone, drawn with that asset and named for the member,
through `editor/Spawning.fs` — the one place the editor creates entities, which is what paired the
create with the command that reverses it and selects what it made (`specs/033-cast-spawn`). So the
panel assigned directly and placed undoably, side by side in one panel, and the difference between
them was exactly the difference between a binding and a scene edit.

## Zone registry panel (D-023, retired)

The Zone Registry and its panel are **retired** (`specs/079-scenario-owned-zones`); the paragraph below
is kept only as history for the staging record. Each zone's staging is now an ordered `Layers` array of
`LayerTemplate` values (linked layers persist placement/settings/link only; editable layers persist their
parts) plus the zone's light, sky and placed props (`specs/114-environment-layers`). Scene forks and the
`ZoneStage`/`ZonePresent` step replace the whole layer set as one undo step — there is no append path and
no single-slot `SetEnvironment` step. `LayerAdd`, `LayerRemove` and `LayerReset` are state-level commands
so source pinning and residency are reassessed on apply and undo; placement, rename, settings and link
changes are zone-level commands.

## Lighting section (D-024)

A zone's sun — pitch, yaw, colour and ambient — is edited in the **Inspector**, not in a panel of
its own (`specs/043-zone-light-settings`). The Inspector's subject is the selection; a zone is not a
selectable entity in that model, so rather than add a second notion of what is being edited, the
active zone is the Inspector's **fallback subject**: it shows the selected entity when there is one,
and the zone's lighting when there is not. The two can therefore never be shown together, and no
state has to be kept in step. A zone is brought up by clicking its row in the Outliner's Zones list:
the click goes through `GameplayState.selectZone`, so it switches when it is another zone and drops
the entity selection when it is the zone already in use — the second case being what a plain switch,
which no-ops on the active zone, would leave showing.

A light change is **undoable, one step per committed change** — a deliberate departure from
`odin-game`, whose sliders write the live zone directly. This follows the rule that an authored
change is reversible; the controls commit when released or left (`isItemDeactivatedAfterEdit`), as
the Inspector's trigger fields do, so one drag is one step and two changes are two steps. The edit
is pushed through `Selection.setLight`, which records a `SetLight` command against the zone.

Unlike the zone registry (D-023), which is deliberately a direct write,
this is a *zone's own* setting rather than project-scoped state, so it lives on the zone and its undo
rides the zone's own stack — which is why it is a command at all. The same command is what an
**instantiate** uses: a registration records the light with the environment and the props, and
putting a registered zone back sets its light inside the one `Batch` that already replaces the
environment, so one Ctrl+Z restores the previous light along with everything else (spec 035 FR-005).

## Player designation (D-025)

Which of a zone's actors is the avatar is a **zone's own** setting, held as `Zone.Player` — and
`docs/ARCHITECTURE.md` already says so ("the player designation and the undo history are held per
It was nonetheless listed among the direct writes that *outlive a zone* (principle 4),
and that grouping was wrong: those are project-scoped surfaces, which have no zone to be undone in,
where this one lives on the zone and has one.

So it is a command like the zone's light (D-024): `Selection.setPlayer` records one `SetPlayer` step on
the active zone's own stack, so a designation is one Ctrl+Z, and undoing a re-designation restores the
*previous actor* rather than no player at all. Binding the actor who already is the player records
nothing, so the control can be pressed twice without leaving an empty step behind.

The Inspector's **layer subject** (`SelectedLayer`, spec 114) shows a layer's name, source, state/link/part counts,
the required explicit **Shader** selection inherited by its parts (inside direction, flip and reset shown
only when the resolved definition is a `Window`, an **Open in Shaders** control and separate
**Selection**/**Parameters** source lines), the
resolved/unresolved status (child shader-ownership changes revalidate the parent layer selection), placement
(translated/Euler-rotated/uniform-scaled, validated), independent
Visible/Collision settings, a Streaming mode combo (`Manual` with its Loaded checkbox, or `Proximity` with
load/unload distance and dwell seconds; invalid proximity values are refused and keep the previous settings), Make
Editable and Reset to Source controls, and Remove. A layer inside-direction drag retains a
`LayerShaderEdit` draft across frames, previews inheriting parts live and commits the draft's final
`LayerSettingsSet` step on release.
Placed edits commit as `LayerTransform`/`LayerSettingsSet` steps. A linked layer's parts are read-only in the entity
subject. The per-layer readout distinguishes `Unloaded (disabled)` for Manual disabled from `Unloaded (proximity)` for
an out-of-range Proximity layer; the Outliner lists layers in zone order with nested part rows and shows each zone's
aggregate environment status (counting only currently wanted layers).

The Inspector's actor section also reads the designation back — the action is drawn disabled and
labelled when the selected actor already is the player. Nothing in the editor showed it before, which
would have left an undo with no visible effect; the reference's properties panel reads its own
**"Player Locomotion"** checkbox back the same way. The action is still only *setting*: the reference's
checkbox can also clear the designation, and this one does not (spec 045 FR-008).

## Trigger cues, inline (D-026)

A trigger **owns three authored event cues** — enter, exit and interact — edited **inline in the Inspector** and
drawn through the same control as the Cue panel (`editor/CueTree.fs`). The three cue editors are stacked and visible
at once (`On enter`, `On exit`, `On interact`), each with its own node selection and text-edit state, distinct from
the Cue panel's, reset when the selected trigger changes, so a selection or line typed for one trigger or event is
never applied to another (`specs/121-trigger-event-cues`). The fields live on the trigger's authored state, so each
accepted edit is one `TriggerSet` step on the one history and needs no command of its own (D-011); they carry no
resource, so they ride the trigger's own create/delete/duplicate too.

When an event fires, its cue is **forked** into the screen's running cue — it runs beside it rather than replacing
it (`docs/ARCHITECTURE.md`, `specs/046`). The authored value is never consumed, so the same event fires again later.
Enter fires on the rising edge of "player inside" for any enabled trigger; exit fires only on a real departure (the
player moves outside while the trigger is still enabled and a live player exists); interact fires on the interact
key for the nearest trigger whose interact cue is non-`Fin`, not on entry (`specs/058-trigger-cue`). There is no
separate interactable flag or checkbox: a trigger is interactable exactly when its interact cue is non-`Fin`.
Occupancy is runtime-only and clears silently on disable, player-designation change, play stop and zone switch.

## Waypoint authoring (D-027)

Waypoint **creation is one control**, not a button per anchor. The Outliner's `Add Waypoint` button opens a
menu of the anchor palette — origin, editor camera, and the designated player (`specs/099-waypoint-authoring`).
`editor/Spawning.fs` owns that palette, so a new anchor is added once and both the creation and extend menus
gain a row. Each new waypoint gets an anchor-informed automatic name (`Origin 1`, `Camera 2`, `Player 1`) using
the lowest free number for that prefix; rename frees the number. The player anchor reads the player actor's
**current authored transform** — set by playing or by editing — so a never-played actor is still a valid
source. Every anchor uses unit scale: a waypoint is a point, not a copy of the actor or camera.

Chain editing is a **property of the selected waypoint in the Inspector**, not a per-row Outliner control. The
`Next` picker lists `(end)` and the zone's other live waypoints; `Add Next` uses the same anchor palette to
create and link a waypoint. `Add Next` **inserts** before an existing next, so extending a middle waypoint
preserves the tail (`A -> N -> B`). Creation and link-and-create reuse `WaypointCreate` and `LinkSpawn`, so each
is one step on the one history; `Link` covers retargeting and ending the chain.

## Trigger authoring (D-028)

Trigger creation uses the **same anchor palette** as waypoint creation (`specs/099-waypoint-authoring`
introduced it; the type is now the shared `SpawnAnchor`). The Outliner's `Add Trigger` button opens one menu of origin, editor camera, and
designated player (`specs/100-trigger-anchors`). The anchor supplies the cylinder base position only:

- **Origin** — the world origin.
- **Camera** — the editor camera's **exact position**, with no ground projection. A trigger created above the
  floor may float; the author can resize or move it.
- **Player** — the player actor's authored feet position **lowered by 0.1 m**, so she is inside the volume at
  the moment of creation even with small ground unevenness. Available only with a live designation.

Every anchor uses the existing default radius and height, identity rotation, and unit scale. New triggers get an
anchor-informed automatic name (`Origin 1`, `Camera 1`, `Player 1`) using the lowest free number for that prefix,
as waypoints do. Triggers have no chain or extend gesture, so the Inspector keeps only the existing volume, prompt,
Enabled and three event cue controls. Creation reuses `TriggerCreate`, so each is one step on the one history.

## Asset spawn anchors (D-029)

Actors and placed props can be spawned at the same anchors as waypoints and triggers (`specs/101-actor-prop-anchors`).
The Asset Browser has **one shared `Spawn at` control** above the Actors and Props sections, defaulting to Origin;
clicking an asset keeps its one-click spawn but uses the selected anchor. The shared anchor vocabulary now lives in
`EditorState`, with the selected value in `EditorState.SpawnAt` (transient: not undoable, not persisted).

- **Origin** — zero position, identity rotation, the previous behaviour.
- **Camera** — the camera's **exact position** and **horizontal yaw only** (no pitch/roll), so actors stay upright
  and props are not tilted. A vertical view gives identity yaw. The object may float above the floor.
- **Player** — the player actor's authored feet position and rotation. It requires a live designation; overlap is
  allowed and the object can be dragged away.

Spawns keep the asset's name, use unit scale, retain the asset binding and kind-specific defaults, and reuse
`spawnActor`/`spawnProp`, so each is selected and one `ActorCreate`/`PropCreate` step on the one history. The
`Player` option and the asset buttons are disabled when the anchor is unavailable; the buttons also disable at
kind capacity. Environments are loaded, not spawned, and ignore the selector.

## Selection and gizmos (D-012, D-015, D-016)

- M5/early editor uses a **minimal raycast** (screen-ray → sphere/box) for
  selection; accurate collider/BVH picking lands with physics.
- The viewport renders entities as **debug-draw markers** (spheres/boxes/
  wireframes) until full model/PBR rendering arrives; a `DebugDraw` line/wireframe
  primitive is shared by gizmos, waypoint arrows, and trigger overlays.
- Translate/rotate/scale gizmos are present from the start; axis picking reuses
  the raycast work.

## ImGui binding scope (D-017)

Bind **just enough** ImGui for the editor's needs — docking plus core widgets
(text, buttons, `TreeNode`, `CollapsingHeader`, `Combo`, `DragFloat`,
`InputText`, `Checkbox`, `ColorEdit`) — not the full surface. `render/ImGui.fs`
already provides the minimal `ig*` layer; grow it per milestone.

## Morph selection and filtering (spec 107)

The Inspector's Morphs section exposes every control in the actor's library by name.
Automatic controls (the automatic prefix produced by spec 106) are read-only and show
their current effective weight; manual controls show an editable weight when held and
an Add control when unheld. A reused search field filters by case-insensitive control
name, an ownership selector narrows to All, Manual or Automatic, and an independent
Active toggle keeps only controls whose current effective weight is greater than
zero. Filtering changes only row visibility, so hidden edits remain intact; when no
rows match the section offers Clear filters.

The Inspector's filter predicate (`Inspector.morphMatches`) is pure and shared with the
tests. Manual cue pickers continue to read the actor asset's manual names directly, so
Inspector filters never affect authored cue choices.

Selection and conversion happen outside the editor. The Blender exporter reports the
required automatic count and a manual allowance of `128 - required` before manual-key
eligibility, retaining every optional candidate. The converter (`--list-morphs` and
conversion) validates every source first, skips and reports exact-empty manual keys,
and reports required, selected and remaining counts (with any excess) even when an
oversized default is requested. `--morphs` selects an ordered subset; `--automatic-only`
excludes all manual names, including on manual-only exports; an explicitly selected
empty manual key is reported and skipped. Failed conversion preserves prior outputs,
and the default selection keeps all usable manual controls. Trial imports use separate
output directories and manifest paths; playback and preview show the combined automatic
and manual weights through the same renderer path.

## Surface programs and the shader library (specs 123/124/125/132)

The Inspector edits one surface target at a time: a standalone prop (`PropState.Surfaces`)
or an environment layer part (`LayerSettings.PartSurfaces`, keyed by exact part name and
submesh range, linked and editable layers alike), with the layer's own required `Shader`
selection above them. A scope is **explicit** when an assignment is stored there and
**inherited** otherwise; a part or slot with no selection inherits its layer/parent
selection and may store parameter-only overrides. The Inspector reports the shader **Selection** source
(explicit here or inherited from the named scope) separately from the **Parameters** source (definition
default, inherited from the named scope, or local override) for layers, parts/whole and material slots,
so an explicit selection with shared defaults is distinguishable from one carrying local overrides.
There is no implicit PBR default: an
unselected layer or standalone prop, or an unknown definition reference, renders the
engine-owned diagnostic `StaticDiagnostic` presentation; the Inspector reports it as
missing and offers direct definition access. **Override** copies the effective selection and
overrides into the scope, **Clear override** returns it to inheritance, and stored values equal to
the parent are preserved rather than collapsed.

The **Shaders** panel manages the project library: list, create, edit, duplicate, rename and delete
`ShaderDefinition` values and see every live and registered use. A definition carries exactly one
program (spec 132), so the create row offers a program picker — **Standard**, **Window**, **Grass**,
**AnimeActor** — beside the name field and Create, and the created definition opens immediately. The
editing area renders only the selected definition's program through `editor/SurfaceEditor.fs`:
**Standard** shows the ground editor (base Imported or project texture with tile metres; the four
primary channel rows, each a role `Unused` / `Blend` / `Independent` with an active name, a texture
picker where `Blend` and tile metres where a texture is set; roughness and metallic mapping rows as a
constant value or a painted map/channel source with endpoints and `OriginalMaterial`; plus the map
controls) and an **Add grass** button; **Window** shows the inside-direction X/Y/Z rows with a flip
and reset control; **Grass** shows the same ground editor plus the grass rows (enabled checkbox, one
Constant/Painted row for each of the 21 scalar settings — density, height, width, curvature,
variation, wind response, maximum slope, the four colour-contrast bindings and the ten shading
bindings — each with an active map/channel picker and zero/full endpoints, colour mode with
tint/custom pickers, the backlight warmth picker and Reset contrast to defaults) and a **Remove
grass** button; **AnimeActor** shows a read-only note with no face-lighting, outline or other control.
There is no lighting-model selector, no expression or modifier stack and no cel band rows.
**Add grass** and **Remove grass** are the only conversions: they route through `editor/Selection.fs`
to the library's in-place `Standard ↔ Grass` conversion as one undo step, keeping the definition's
name, ground, channel definitions, bindings and paint (removing grass discards only the grass
effect; disabling the effect is not a conversion). Map controls rename the primary map (it cannot be
removed) and add, rename, reorder and remove extra maps, each extra showing four
`Unused`/independent lane rows; removal is disabled while any consumer blocks it and lists those
consumers. Switching a Painted scalar back to Constant proposes the zero endpoint and refuses a
switch that would break a range or ordering rule atomically, naming the conflicting bindings.
Each definition row gets its own ImGui ID scope (`pushId`/`popId`) so authored names
cannot collide with other widget labels such as the creation field. Usage discovery and its final display strings (header and indented lines) are cached on
`EditorState.ShaderUsageCache` until the selected definition or a relevant authored input (library,
default actor shader, scenarios, undo stack, zone count) changes, and shared previews re-resolve only placements whose
effective definition changed. Actor and project-default uses are discovered alongside scenery uses with
live/saved origin, scenario, zone and actor placement identity, so repeated actor names stay distinct.
The Shaders panel offers a project-default selector listing `AnimeActor` definitions only (including
none); the Actor Inspector shows the selected definition or unassigned diagnostic state and an Open
in Shaders action that distinguishes local placement assignment from shared editing, and its actor
assignment picker likewise lists `AnimeActor` definitions only. New actors receive an explicit
reference to the current default when set (never retroactively),
duplicating a placement copies its reference, and cue-created actors follow the same default rule. Shader library commands return an explicit success result, so a failed
create/rename/duplicate never changes the panel's selected definition or clears its input. Definition
names are validated by round-tripping through the manifest S-syntax codec before committing, so a name
that would make the saved project unreadable (such as `#1` or `;Glass`) is refused, and `##` is refused
because ImGui label separators are reserved. Rename rewrites every reference atomically; delete is refused while any
use remains; edits that would invalidate an explicit override or known target are refused
as a whole with no partial change, while unrelated existing authoring errors (for example an
unassigned prop) do not block editing a different definition. Shared definition edits and undo/redo
persist through the project file, while local placement edits stay live until scenario registration.
Registration validates mandatory layer/prop selections, actor shader references (unassigned, unknown or
incompatible actors are refused with zone/actor placement context) and unknown names, allowing valid
references to temporarily unavailable geometry; `set_scenario_contents` validates the proposed registry
against the library before committing. Local actor assignments enter the manifest only on registration;
library/default/settings edits persist immediately. Undo/redo validates candidate library/default/actor
state against current live (including gameplay-created) actors, the default and saved uses before applying;
`tryUndoHistory`/`tryRedoHistory` return explicit success, empty-history and refusal outcomes (with thin
unit-returning wrappers for existing callers), and a refused step leaves the scene and both stacks intact.
Destructive zone steps (`ZoneAdd`, `ZonePresent`, `ZoneDelete`, `ZonesClear`) record the zone incarnation and
actor set they are entitled to remove; undo/redo refuses if gameplay replaced the zone or spawned actors the
step did not create.

The program editors live in `editor/SurfaceEditor.fs` (shared by the Shaders panel and the
Inspector's definition views): a `Ground` is one base, four channel definitions, map controls and
optional roughness/metallic bindings, and a `Grass` definition adds the effect rows to that same
ground editor. A `Window` inside direction offers **Flip inside**, which negates the direction, and
**Use suggested direction**, which applies the geometry-derived pane proposal as a local inside
override without changing the shader selection; the per-assignment inside-override row appears only
when the resolution of that assignment lands on a `Window` definition. Static assignment pickers
(layer, prop, part and material slot) offer `Standard`, `Window` and `Grass` definitions only; actor
pickers offer `AnimeActor` definitions only. A drag previews valid intermediate values live through
`Zone.previewLayerSettings`/`previewPartAssignments`/`previewPropAssignments` or
`GameplayState.previewShaderLibrary` without touching authored state, history or persistence,
keeping its draft on `EditorState.SurfaceEdit`/`ShaderEdit`/`LayerShaderEdit` keyed by
scope/owner/parameter/history, and commits one undo step on release; undo restores the original
appearance. Leaving editing mode (entering Play) cancels any in-progress shader gesture: the committed
project library and resolved live surfaces are restored and all three shader drafts are cleared.
Shortcuts that change selection or history (delete, duplicate, undo/redo, clear world), Escape returning
to the main menu, and stale-draft disposals in the Inspector cancel outstanding shader previews through
the same path first, so an uncommitted preview never outlives its draft. Cancellation also clears ImGui's active interaction
(`igClearActiveID` when a context exists) so a still-held mouse cannot keep driving the cancelled
widget; shader drag widgets scope their ImGui IDs by target entity/layer/definition, and a release
commits only when it belongs to the active draft for that scope. Duplicating a prop spawns the copy from the complete
copied state, so its assignments and diagnostics are valid from creation. Intermediate values are validated before previewing, so an invalid value retains the
last valid appearance instead of showing the diagnostic material; invalid drafts are still retained
until release, where they report and leave the library and history unchanged. Usage entries name the
owning environment layer so repeated layers of the same asset remain distinguishable. Before a shader choice is committed, candidate part/prop/layer choices calculate the
overrides that would be removed and show the warning alongside the choice (label and tooltip);
the choice still commits immediately and prunes now-incompatible overrides, while an explicit
selection remains independent of its parent until cleared.

Window fade is eligible only on `Gltf.Blend` submeshes. Layer-scope eligibility evaluates the
effective inheriting scope (mixed layer eligible if at least one inheriting submesh supports the
fade; opaque/masked submeshes render as ordinary static geometry; independently selected children
excluded; entirely opaque known scope rejected). Invalid or no-op edits are reported to
`Diagnostics` and produce no
history entry. Existing unresolved slots never block removing another slot or editing an unrelated
slot; only a newly introduced ineligible fade is refused. A scope shows the resolved
**Effective** definition/parameters and, when it differs, the **Authored** line too. Ambiguous part
keys (same name and submesh range) refuse surface edits with a diagnostic and inherit the layer
selection rather than binding to either part.

Every committed edit is one undo step: `LayerSettingsSet` for a layer or layer part (copied
`PartSurfaces` array, including linked layers), `PropSurfacesSet` for a standalone prop,
`ActorShaderSet` for one actor's local reference, `SetDefaultActorShader` for the project default,
`SetShaderLibrary` for program/settings edits and conversions and `ShaderRename` for rename (which also carries the
previous/next default alongside the rewritten library/scenarios). Undo/redo restores the whole assignments
value, and duplicate copies the assignment under the new part key. Explicit part deletion removes
its owned entry and captures it with `PartDelete`, so undo restores both; a source asset that
temporarily loses a part keeps the entry unresolved. Unresolved entries — missing or ambiguous — stay
authored, are exposed in the Inspector for removal and are reported by activation/source refresh,
including missing material slots carrying parameter-only overrides. A linked layer whose source
layout has not materialised yet (`SourceRevision = 0`) shows a pending-validation message instead of
offering removal. Renaming, duplicating or deleting one of two ambiguous twins keeps the authored key
until the remaining target resolves uniquely; a duplicate copies only the source's effective
assignments. An accepted external reload clears undo history and active edit drafts; a rejected one
leaves the running project, persistence tracking and external file untouched.

The Inspector's **Paint** section selects a paint map above the four channel rows and preserves the
selection by stable map ID (an extra map's label includes a short ID suffix so equal names on
different maps cannot be confused). It shows the target's union of slot declarations with slot labels
for ambiguous names, each channel's resolved definition (role and name, Blend texture where
present), its consumers (texture layer, scalar mapping or grass setting with endpoints) and its
declared/offered status; an `Unused` channel is shown as unbound and offers no consumer, and declares
**no** paint role, so the map's retained (possibly dormant) role is untouched and a shared map with
`Blend` on one slot and `Unused` on another stays valid and unchanged. Each gesture locks the
target, map and channel, cancels an unfinished stroke when the selection or map changes, and commits
one history entry covering all changed lanes of that map; erase, reset and damaged-map Retry Load
are scoped to the selected map ID, and another map's dormant or damaged entry is left alone and
remains recoverable. Brush size/strength, painting, erasing, target boundaries, undo/redo, reset,
recovery, streaming and registration keep their behaviour per map, and no shared-definition edit or
conversion rewrites paint samples.

An inline format-14 example (layer selection, whole part assignment and slot override; the
definition programs and the sparse map-keyed paint sets are described in `docs/ARCHITECTURE.md`):

```text
[LayerSettings
 [[Visible True]
  [Collision True]
  [Streaming [Manual True]]
  [Shader [[Shader [Some SchoolGlass]] [Overrides [[Inside None]]]]]
  [PartSurfaces
   [[[Name "window01_1"]
     [SubmeshIndex 2]
     [SubmeshCount 1]
     [Assignments
      [[Whole
        [Some [[Shader [Some SchoolGlass]]
               [Overrides [[Inside [Some [[X 0] [Y 0] [Z -1]]]]]]]]]
       [Slots []]]]]]]]
```

Slot overrides are stored by the asset's numeric glTF material index
(`Slots = [[[MaterialIndex 3] [Assignment [[Shader [Some Standard]] [Overrides [[Inside None]]]]]]]`).
Re-exporting an asset can renumber material indices, so after a re-export review every
slot row in the Inspector (a slot no longer present is labelled `slot not present in
this target`) and remove or re-author stale slot assignments.

## Phasing (mapped to `docs/ROADMAP.md`)

- **Phase 2b** — workspace shell (docking, viewport, Outliner, Inspector, Asset
  Browser) plus the `DebugDraw` line primitive and editor camera.
- **Phase 2c** — selection, gizmo movement, spawn, delete, duplicate.
- **Phase 2d** — command/undo core.
- **Phase 6** — accurate physics raycast picking (replaces the minimal raycast).
- **Phase 9** — the cue engine (`specs/046`, done: one type that is the vocabulary and
  the run, shrinking to `Fin`), then the cue editor as a dockable window (recursive tree
  list); its edits are steps on the one undo history (`specs/049`).
- **Phase 10** — waypoints/triggers/advent as dockable panels; trigger→cue
  wiring inline in the Inspector.
- **Phase 11** — scenario editor (library + cue + scene tabs).
- **Phase 12** — zone registry editor. *(retired `specs/079-scenario-owned-zones`: a zone is named and its
  staging rides with the scenario that authors it, so the registry and its editor are gone)*

## Module map

Per `docs/PROJECT_STRUCTURE.md`. `EditorState`/`Command` live in `state/`; the
rest are in `editor/`.

| Module | Responsibility |
|---|---|
| `Editor` | orchestration: docking workspace, keyboard shortcuts, camera/gizmo interaction |
| `Spawning` | single entity-creation surface; pairs each spawn with its reversing command |
| `Selection` | selection edits (delete / duplicate / rename) + stale-part-selection cleanup |
| `EditorState` | selection + transient UI state |
| `Outliner` | hierarchical entity list |
| `Inspector` | single editing surface for the selection (and the active zone's environment and lighting when nothing is selected) |
| `Viewport` | 3D viewport + transform gizmo |
| `AdventPanel` / `AssetBrowser` | docked list panels |
| `MiscPanel` | the right-docked Miscellaneous panel: game-wide runtime tuning (the fade level and, since spec 096, the Live reload toggle) |
| `CueEditor` / `CueTree` | the cue panel (right column, beside the Inspector) + the shared recursive cue-tree control |
| `ScenarioPanel` | the scenario panel (add/delete · register / clear / fork) |
| `Command` | undoable editor commands |
| `Raycast` | screen-ray picking math |

Outside the editor cluster, the local MCP server lives in `mcp/`: `Wire` (JSON/ref/transform
codecs), `Tools` (catalog, dispatch, resources), `Service` (frame-thread queue and timeout) and
`Server` (loopback Streamable HTTP host). `Shell` owns the service/host lifecycle and pumps the queue
once per frame while editing.
