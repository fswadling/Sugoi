# Feature Specification: In-Process MCP Editor Server

**Feature Branch**: `108-mcp-editor-server`

**Created**: 2026-12-23

**Status**: Draft

**Input**: User description: "As a next feature, I'd like to add an MCP for Sugoi" — an in-process, local Streamable HTTP MCP server that exposes the live editor for inspection and authoring, edit mode only, with s-syntax cue and scenario values and whole-scenario writes.

## Clarifications

### Session 2026-12-23

- Q: Where does the MCP server run? → A: **In process**, inside the running game, served over **Streamable HTTP** on loopback. There is no standalone/offline MCP server and no separate process to launch.
- Q: What is exposed? → A: **Edit mode only** — inspecting the live editor and authoring through the editor's own write paths. Playing the game, driving the player, and runtime control are out of scope.
- Q: How are cue and scenario values represented? → A: **s-syntax** — the project's symbolic-expression syntax, parsed and written by the project's existing codec. JSON is used only for MCP protocol framing.
- Q: Can an agent write a whole scenario? → A: **Yes** — read a scenario as s-syntax and install a whole scenario from s-syntax as one undoable step, alongside granular scene edits.
- Q: How much security is required? → A: **Local deployment only**; bind to loopback, with no authentication or encryption requirement.
- Q: How should entity rotations be represented in MCP arguments and results? → A: **Accept either a quaternion or Euler degrees on input; return both the exact quaternion and the Euler readout on read.** If both are supplied and disagree, the call errors.
- Q: What happens when a queued call cannot be served because the game stops producing frames? → A: **A bounded server-side wait of about five seconds** returns a structured timeout error and cancels the pending call, so it is never applied later.
- Q: What should reading a scenario return when it exists by name but has not been registered? → A: **Report it as unregistered with no contents** (`registered: false`), not an error and not an empty scenario; listing also reports registered state.
- Q: Should whole-scenario s-syntax be a bare contents fragment or a full project-file document? → A: **A bare scenario-contents fragment** (zones and cue); the scenario name is the tool argument, and versioning/order stay project-file concerns.
- Q: Should imported environment parts be exposed as editable entities? → A: **Yes, editable like the editor treats them** — list/read, transform, delete, duplicate and rename/flags — with edits scene-only and never captured into scenarios.
- Q: When an MCP edit targets a zone other than the active one, should it switch or mutate independently? → A: **Edits follow the editor: only the active zone is editable.** Entity and zone-setting mutations naming another zone are refused; the agent switches first. Scenario register/fork/contents edits and undo/redo keep their existing editor semantics.
- Q: How should the cue tools behave when the screen cue is still mid-run? → A: **Reading always succeeds and reports `executing`**; writes accept only authored (run-state-free) cues, and supplying one replaces a mid-run cue (resetting the run) as one undo step. Registering a scenario remains refused while executing.
- Q: Should the editor's selection follow an MCP spawn, duplicate or delete? → A: **Mirror the editor's selection behaviour**: spawning or duplicating selects the new entity, deleting the selected entity clears selection, and other entity edits leave selection and camera alone.
- Q: Should V1 also expose audio surfaces or camera/selection controls? → A: **No — stay limited to the listed tools** (world, entities, zones, cue, advents, scenarios, assets, diagnostics, history). Audio mix/sound audition, camera focus and explicit selection tools are out of scope; music remains authorable through cue s-syntax.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Inspect and edit the live editor (Priority: P1)

A coding agent connects to the running Sugoi editor and asks what is in the world: the active zone, its actors, props, waypoints and triggers, the scenario library, and the asset catalogue. It then makes an edit — spawns an actor, moves an entity, changes a trigger — and the change appears in the open editor at once, is reversed by `Ctrl+Z`, and is redone by `Ctrl+Y` like any other author action.

**Why this priority**: a structured, live, validated, undoable bridge to the editor is the feature; using the editor's real write paths is what makes agent edits safe and consistent with hand edits.

**Independent Test**: with a headless gameplay state (or a running game in edit mode), call the read tools, make a mutation, assert the editor state changed and one history step was recorded, then undo and assert it reverted.

**Acceptance Scenarios**:

1. **Given** the game is on the gameplay screen in edit mode, **When** an agent connects and lists tools/resources, **Then** it sees the documented editor tools and resources, and the state read reflects the live active zone, zones, selection, clock, advents and scenario library.
2. **Given** the same state, **When** the agent spawns an actor into a zone, **Then** the actor exists in that zone with an addressing reference, appears in the editor immediately, and the action is one step on the one undo history.
3. **Given** an edit made through the MCP, **When** undo is invoked through the MCP (or in the editor), **Then** the edit is reversed; a redo restores it.
4. **Given** an invalid edit (an unknown zone, a stale reference, a missing asset, or a full slot map), **When** the tool call is made, **Then** it returns a structured error and the world and history are unchanged.

---

### User Story 2 - Author a whole scenario in s-syntax (Priority: P1)

An agent reads an existing scenario as s-syntax, edits the text (moving a trigger, changing its cue, adding an actor), and installs the whole scenario back. The change is one undo step, is written to `project.manifest` automatically, and can be forked into the live scene for the author to inspect.

**Why this priority**: whole-scenario writes are the highest-leverage agent authoring operation, and the scenario library is the unit that persists.

**Independent Test**: read a registered scenario as s-syntax, round-trip it unchanged, modify it and install it, assert the library and the saved project file reflect the new contents, then fork it into a scene and assert the materialised entities and one undo step.

**Acceptance Scenarios**:

1. **Given** a registered scenario, **When** its contents are read, **Then** the result is a **bare contents fragment** in s-syntax that decodes to the same scenario contents, including staging, entities, waypoint chains and the cue.
2. **Given** edited scenario s-syntax, **When** the whole scenario is installed, **Then** the library is updated as one undo step, the scenario keeps its place in the authored order (or is added when absent), and the automatic persistence writes `project.manifest` without an explicit save.
3. **Given** malformed s-syntax, an unknown cue operation, or an out-of-range value, **When** it is installed, **Then** the call returns an error and the library and saved file are unchanged.
4. **Given** the current scene, **When** the agent registers it under an existing scenario name, **Then** the present zones and screen cue are captured into the library exactly as the Scenario panel's Register does; when the screen cue is mid-run the call is refused and nothing changes.
5. **Given** a registered scenario, **When** the agent forks it, **Then** its zones are ensured and its entities appended in the live scene as one undo step; a scenario whose target zone lacks room is refused with a structured error and no scene change.

---

### User Story 3 - Know the vocabulary and see failures (Priority: P2)

Before editing, an agent looks up the asset IDs, actor clips and morph names, sound and music IDs, and the cue vocabulary and s-syntax argument shapes. After an edit it checks the game's recent diagnostics if something did not take effect.

**Why this priority**: agents should not guess identifiers or cue syntax, and failures must be visible rather than silent.

**Independent Test**: call the asset and cue-reference reads against a headless asset catalogue and diagnostics sink and assert they return the discovered names and recent reports.

**Acceptance Scenarios**:

1. **Given** the game has discovered assets, **When** the agent lists assets, **Then** it receives actor IDs and names with clip, morph and portrait-expression names, plus environment, prop, sound and music IDs and human-facing names.
2. **Given** a cue reference request, **When** it is read, **Then** it describes the available cue operations and their s-syntax argument shapes, including which operations are run-state forms.
3. **Given** the game has reported non-fatal problems, **When** diagnostics are read, **Then** the recent reports and their counts are returned.

---

### User Story 4 - Local, opt-in, edit-mode only (Priority: P2)

The author starts the game with the MCP option enabled and connects a local agent. While playing the game, or on the main menu, the MCP refuses calls: it is an authoring surface, not a game controller. If the server cannot start, the game still runs and reports why.

**Why this priority**: the surface must never interfere with play or prevent the game from starting, and the agreed scope deliberately excludes gameplay control.

**Independent Test**: call a tool on the main menu and in play mode and assert structured refusal with no state change; start with the option off and assert no server; occupy the configured port and assert the game starts, reports the bind failure, and serves no tools.

**Acceptance Scenarios**:

1. **Given** the game started without the MCP option, **When** no server is running, **Then** the game behaves exactly as before and no listener is opened.
2. **Given** the game is in play mode or on the main menu, **When** any tool or resource is requested, **Then** the call returns a structured error and changes nothing.
3. **Given** the MCP option is enabled, **When** the game starts and the port is available, **Then** the endpoint is reachable only on loopback and the game reports its listening address.
4. **Given** the configured port is already in use, **When** the game starts, **Then** the failure is reported and the game continues without an MCP endpoint.

### Edge Cases

- A tool call arrives while the game is on the main menu, in play mode, or between frames → it receives a structured refusal (or is served on the next edit-mode frame), never an indefinite hang and never a mutation.
- The game stops producing frames while a call is queued → after the bounded wait the call returns a structured timeout error and is cancelled; if the game resumes later, the cancelled call is not applied.
- An entity reference belongs to a deleted slot, a reused slot, a different environment epoch, or a different zone → the call errors and nothing changes.
- Environment parts are imported from the environment asset → their edit/duplicate/delete are scene-only and never captured into scenarios; switching or restaging the environment makes their references stale.
- An entity or zone-setting mutation names a zone other than the active one → refused with a structured error and no change; the agent switches to that zone first. Scenario register/fork/contents operations and undo/redo keep their editor semantics (a fork may ensure and stage other zones without switching).
- Two entities in the same zone share a name → listing returns both with distinct references; name-based lookup returns an ambiguity error rather than choosing one.
- An edit would exceed a zone's fixed capacity, or add a duplicate/blank scenario name, or register a mid-run cue → the existing editor rule refuses it and the MCP reports the refusal with no change.
- A whole-scenario write is based on stale contents because the author edited the scenario in the panel, or an external writer changed `project.manifest` — last writer wins, exactly as with external file editing; the MCP does not merge.
- A scenario is named but not registered → reading it reports `registered: false` with no contents; it is distinguishable from a registered scenario whose contents are empty.
- A cue containing a run-state (`…State`) operation is supplied as an authored cue → rejected, because an authored value must be able to round-trip through the project file and be registered.
- The screen cue is mid-run when read (edit mode after play) → the read succeeds and reports `executing: true`; writing a valid authored cue replaces it and resets the run; registering a scenario stays refused.
- A transform write supplies both a quaternion and Euler degrees that disagree → rejected with a structured error and no change; supplying only one form is sufficient.
- A tool call is made concurrently from two MCP clients → both are serialised on the frame thread; neither sees a half-applied other call.
- The server's transport connection closes mid-call, or a client never reads its response → the game remains healthy and the queued call is still applied once if it was drained, or dropped cleanly if not.
- The user runs an external edit to `project.manifest` and an MCP scenario write in the same interval → the existing content-compare feedback loop prevents the game's own write from being reloaded; the next external change is picked up as before.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The game MUST provide an in-process Model Context Protocol server over **Streamable HTTP**, enabled by an explicit launch option and **disabled by default**, listening only on loopback with a configurable port and a documented default. No separate process or external server is required.
- **FR-002**: The server MUST implement MCP session and discovery behaviour (initialisation, tool listing, tool invocation, resource listing and reading) so a standard MCP client can connect, discover the editor surface, and call it. Transport-level failures MUST NOT affect the game.
- **FR-003**: Every tool and resource read MUST execute on the game's frame thread, serialised in arrival order, against the live editor state; no gameplay or editor data may be read or mutated from a transport thread. A pending call MUST be served before that frame's screen update. When no call is pending, the per-frame cost MUST be a single queue check with no allocation.
- **FR-004**: A tool call MUST be answered within one frame while frames are running. A call made when the gameplay screen is not active, or when play mode is active, MUST return a structured error and change nothing. A call that cannot be served within a fixed bounded wait of about **five seconds** (for example because the frame loop has stalled) MUST return a structured timeout error, and its pending call MUST be cancelled so it is never applied afterward. A failed server start (for example a busy port) MUST be reported and the game MUST continue without a server.
- **FR-005**: Only **edit mode** is exposed. There MUST be no tool to enter play mode, drive the player, simulate, advance play time, or otherwise control gameplay. All tools and resources are unavailable outside the gameplay screen's edit mode.
- **FR-006**: Read tools MUST expose the live editor state — screen/mode, active zone, selection, clock (day, weekday, period), fade, adventure flags, dialogue/cue summary, undo and redo depth — the present zones and their entities (with staging, environment, light, skydome and player), the scenario library, the asset catalogue, recent diagnostics, and a summary of the undo history.
- **FR-007**: Entity-addressed reads and writes MUST use stable references returned by the listing/reading tools, scoped by zone, so a deleted or reused slot is detected. Names are labels and may be used only as a lookup; an ambiguous name MUST be reported as an error rather than resolved by an arbitrary choice. A stale reference, absent zone, or absent entity MUST error without changing state.
- **FR-008**: Zone operations MUST list and read any present zone, add a zone (making it active, as the Outliner does), switch the active zone, delete an inactive zone (refusing the active zone), and set the **active** zone's environment, light and skydome (refusing another zone; switch first). Each mutation MUST mirror the editor's existing rules and be one step on the one undo history.
- **FR-009**: Entity operations MUST support spawning actors, props, waypoints and triggers with explicit placement and asset IDs; deleting, renaming, transforming, duplicating and flag-editing entities of every editable kind, **including imported environment parts**; setting actor physics and availability; setting trigger shape, prompt, availability and trigger cue; linking waypoints; and designating a zone's player. Entity mutations MUST apply only to the **active zone**, matching the editor: a reference or zone naming any other zone MUST be refused with a structured error and no change, and the agent MUST switch zones first. Mutations MUST mirror the editor's selection behaviour: spawning or duplicating selects the new entity, deleting the selected entity clears selection, and other entity edits leave selection and camera untouched. Transform inputs MUST accept rotation as **either** a quaternion or Euler degrees (pitch, yaw, roll), and transform results MUST include **both** the exact quaternion and the Euler readout; supplying both forms with conflicting values MUST be rejected. Environment-part edits are scene-only and MUST NOT be captured into a scenario; a part reference is scoped by its environment epoch and becomes stale when the environment changes. Each mutation MUST use the editor's existing validation and capacity rules and be one step on the one undo history.
- **FR-010**: Cue operations MUST read and write the screen cue and a trigger's authored cue as **s-syntax**. Reading a cue MUST succeed even while it is mid-run and report whether it is `executing`; reading MUST NOT fail solely because the cue is running. A supplied cue MUST be parsed and validated by the same codec as the project file; malformed text and cues containing run-state operations MUST be rejected without changing state. A valid authored cue supplied as the screen cue MUST replace a mid-run cue (reset the run) as one step on the one undo history, while registering a scenario with a mid-run cue remains refused (FR-012). Each accepted cue edit MUST be one step on the one undo history.
- **FR-011**: Adventure-flag operations MUST list, add and remove named flags, each mutation one step on the one undo history, matching the Advent panel's exact-name rules.
- **FR-012**: Scenario operations MUST list scenarios and read one, add a scenario (trimmed, blank and duplicate refused), clear a registered scenario while keeping its name, delete a scenario, **register** the current scene (all present zones and the screen cue) under an existing name (refused while the cue is mid-run, exactly as the Register control), **fork** a scenario into the live scene (one undo step; a capacity refusal changes nothing), and **set whole scenario contents** from s-syntax (one undo step, creating the entry if absent or replacing its contents in place if present). Reading a named-but-unregistered scenario MUST succeed and report `registered: false` with no contents — never an error and never an empty scenario; listing MUST report each scenario's registered state.
- **FR-013**: A scenario read MUST return the scenario's **bare contents fragment** in s-syntax — its zones (staging, narrative entities, waypoint chains by index) and its cue — not a full project-file document; the scenario name is supplied as the tool argument. Supplying that text back unchanged MUST produce identical contents, and authored scenario order is preserved by the library. A malformed or out-of-range fragment MUST be rejected with no change to the library or saved file.
- **FR-014**: The game MUST remain the only writer of `project.manifest`: no MCP tool may write files directly. Scenario-library edits made through the MCP MUST be persisted by the existing automatic persistence (including undo/redo of them), and live-scene edits MUST be persisted only when captured into a scenario, with tool results making clear which kind of change occurred. Existing external-edit live reload MUST continue to work.
- **FR-015**: The asset catalogue read MUST report discovered asset IDs and human-facing names; for actors it MUST also report animation clip names, morph names and portrait expressions; and it MUST report environment, prop, sound and music IDs. It is read-only.
- **FR-016**: The server MUST expose a cue reference resource/tool that describes the cue vocabulary and each operation's s-syntax argument shape, including the run-state forms, so an agent can author cues without reading engine source.
- **FR-017**: Diagnostics MUST be readable through the server (recent reports and total count). Authoring failures returned to a tool caller are structured tool errors and MUST NOT be added as repeating game diagnostics; existing game reports remain visible.
- **FR-018**: Every mutating tool MUST apply exactly one step to the one undo history (or no step on refusal), and undo/redo tools MUST traverse the same history as the editor's shortcuts. A read or resource request MUST NOT change state or history.
- **FR-019**: Authoring and tool errors — bad arguments, unknown assets/zones, stale or ambiguous references, capacity refusals, invalid s-syntax, mid-run registration, wrong mode — MUST return a structured error, leave state unchanged, and never terminate or crash the game. Internal invariant failures remain programming errors under the project's fail-loudly rule and are not silently converted into success.
- **FR-020**: Tool calls MUST be serialised and each result MUST reflect the state immediately after that call; calls from concurrent clients MUST not interleave or observe a partially applied call. A disconnect, timeout, or abandoned call MUST NOT corrupt state or leave a stuck queue, and a call cancelled by timeout MUST NOT be applied if it had not yet drained.
- **FR-021**: The server MUST NOT expose arbitrary code execution, file-system reads/writes, player input, or gameplay/runtime control. It exposes only the editor's authoring and inspection surface, limited to the tools and resources listed in **MCP Tool Surface (V1)**: audio mix editing, sound audition, camera focus and explicit selection tools are out of scope.
- **FR-022**: The project MUST build with **0 warnings** and the headless suite MUST pass, with tool-dispatch, undo, scenario round-trip/persistence, refusal/error-path, edit-mode gate and loopback protocol tests among them.
- **FR-023**: Documentation MUST describe the startup option and default port, the edit-mode-only scope, the tool/resource surface, the s-syntax cue and scenario formats, and the persistence distinction between scene edits and scenario edits.

### MCP Tool Surface (V1)

The surface is grouped below; exact request/response schemas belong to the plan. Every write is one undo step. Entity and zone-setting writes act on the **active zone** (call `switch_zone` first to edit another); scenario operations and `undo`/`redo` keep the editor's cross-zone semantics.

| Area | Read | Write |
|---|---|---|
| Editor | `get_state`, `get_diagnostics`, `get_history` | `undo`, `redo` |
| Assets & reference | `list_assets`, `get_asset`, `get_cue_reference` | — |
| Zones | `list_zones`, `get_zone` | `add_zone`, `switch_zone`, `delete_zone`, `set_zone_environment`, `set_zone_light`, `set_zone_skydome` |
| Entities | `list_entities`, `get_entity` | `spawn_actor`, `spawn_prop`, `spawn_waypoint`, `spawn_trigger`, `delete_entity`, `duplicate_entity`, `rename_entity`, `set_transform`, `set_entity_flags`, `set_actor_physics`, `set_availability`, `set_trigger`, `link_waypoint`, `set_player` |
| Cue | `get_cue` | `set_cue`, `set_trigger_cue` |
| Adventure flags | `list_advents` | `add_advent`, `remove_advent` |
| Scenarios | `list_scenarios`, `get_scenario` | `add_scenario`, `clear_scenario`, `delete_scenario`, `register_scenario`, `fork_scenario`, `set_scenario_contents` |

Resources: `sugoi://state`, `sugoi://project` (the current library as s-syntax), `sugoi://assets`, `sugoi://diagnostics`, `sugoi://cue-reference`.

### Key Entities *(include if feature involves data)*

- **MCP server**: the in-process local endpoint, its sessions, its pending-call queue and its frame-thread drain.
- **Tool call**: one agent request for a read or mutation, answered as a structured result or error and applied at most once.
- **Entity reference**: the stable, zone-scoped handle (kind, slot index, generation, environment epoch) used to address an entity across calls.
- **Scenario contents in s-syntax**: the textual, round-trippable authored representation of one scenario's **bare contents** (zones and cue), matching the project file's codec; the scenario name is the tool argument and the project file retains versioning and authored order.
- **Cue reference**: the generated or documented description of cue operations and argument shapes offered to agents.
- **Undo history**: the one history shared by hand edits and MCP edits, with summaries for inspection.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: An agent connected to the running editor can inspect the world, make a scene edit, undo and redo it, read a scenario, install an edited scenario, and fork it — with 0 restarts, 0 manual save actions, and every change visible in the editor and reflected in `project.manifest` where applicable. (FR-001–FR-014)
- **SC-002**: Every accepted mutating call adds exactly 1 undo step and every refused call adds 0; in 0 cases does a refused call change world state, the scenario library, the saved file, or the history. (FR-007–FR-013, FR-018, FR-019)
- **SC-003**: A scenario read → unchanged write round-trips to identical contents for every scenario shape — staging, actor physics/availability, chained waypoints, trigger cues, scenario cue and authored order — with 0 differences. (FR-012, FR-013)
- **SC-004**: Scenario-library changes made through the MCP are on disk after the next persist, including the undo or redo of such a change, with 0 direct file writes by the MCP; scene edits are reported as unpersisted until registered. (FR-014, FR-018)
- **SC-005**: In 0 cases does a call made in play mode, on the main menu, or without the launch option change state or expose the surface; 0 gameplay-control tools exist. (FR-004, FR-005, FR-021)
- **SC-006**: With no pending calls, the MCP adds 0 allocations per frame and a single queue check; a call is answered within 1 frame while editing. (FR-003, FR-004)
- **SC-007**: A busy port or failed server start produces 1 reported failure and 0 disruption to game start, play or editing. (FR-004, FR-019)
- **SC-008**: The project builds with **0 warnings**, the full headless suite passes, and the new tests include the tool-dispatch, undo/error, scenario/persistence, edit-mode-gate and loopback protocol cases. (FR-022)
- **SC-009**: Documentation states the option, port, edit-only scope, tool/resource surface, s-syntax formats and persistence behaviour. (FR-023)

## Assumptions

- **Local, single-user deployment.** The endpoint binds loopback and runs only while the game is running. Authentication, encryption, remote access and multi-user access control are deliberately out of scope.
- **The game remains the authority and the sole writer.** MCP acts on the live `GameplayState`/`SharedState` through the editor's write paths; `project.manifest` is still written only by the existing persistence and watched only by the existing live reload. Offline scenario editing stays a file-and-live-reload workflow.
- **Edit mode only, authoring only.** Runtime play, player input, cue execution stepping, clock advancing and gameplay debugging are out of scope; the clock and other runtime values are merely readable as part of the editor state. A future runtime surface would be a separate, explicitly gated feature.
- **One call, one step.** A tool call is one author action and one undo step, never a multi-step transaction or an implicit batch; an agent composes multiple calls when it needs a complex change.
- **s-syntax for authored values.** Cue and scenario payloads use the project's symbolic-expression codec so they share one syntax with the project file; protocol framing is JSON by MCP necessity.
- **Existing editor rules are inherited, not duplicated.** Capacity limits, trimmed/exact names, mid-run-cue registration refusal, slot generation checks, fork capacity pre-checks and scenario ordering are the same rules the panels and commands already enforce.
- **Active-zone editing mirrors the editor.** Entity and zone-setting edits operate on the active zone only; other zones are switched to first. Selection follows spawn/duplicate/delete as the editor does. Cross-zone scenario operations (register, fork, whole contents) and undo/redo retain their existing editor behaviour.
- **Tool errors are expected user-reachable failures.** An agent supplying bad input is a tool error like an author clicking an unavailable control; programming bugs in the engine remain fail-loudly failures.
- **V1 scope is the listed editor surface.** World/zone/entity/cue/advent/scenario authoring, asset and diagnostics reads, and history are in scope. Audio mix/sound audition, camera control and explicit selection tools are out of scope; music remains authorable through cue s-syntax.
- **The MCP core is headlessly testable.** Tool dispatch and the frame drain are separable from the HTTP transport, so the suite exercises them without a GPU or window; the protocol host is tested on loopback.
- **The exact MCP client dependency and its transport binding are implementation choices** for the plan, as long as the endpoint speaks standard MCP Streamable HTTP and the build adds no runtime requirement beyond the local game process.
