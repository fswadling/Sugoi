# Research: In-Process MCP Editor Server

## D1 — Official MCP C# SDK + ASP.NET Core Streamable HTTP

**Decision**: use `ModelContextProtocol.AspNetCore` **2.5.0** (NuGet, verified to target `net10.0`;
it depends on `ModelContextProtocol`/`ModelContextProtocol.Core` 2.5.0 and adds the
`Microsoft.AspNetCore.App` framework reference). Host it in-process on Kestrel, explicitly bound to
`IPAddress.Loopback`, with the endpoint mapped at `/mcp` via `MapMcp("/mcp")`. Register the surface
programmatically with `AddMcpServer().WithHttpTransport()` and the SDK's
`WithListToolsHandler`/`WithCallToolHandler`/`WithListResourcesHandler`/`WithReadResourceHandler`
handlers.

**Rationale**: the protocol has session handling, Streamable HTTP semantics, content negotiation
and error envelopes that clients rely on; the official SDK is the lowest-risk way to remain
compatible and supports the project's target. Programmatic handlers keep the tool schema in one F#
table and avoid reflection/attribute discovery, which is awkward from F#. The SDK package brings
its own ASP.NET Core framework reference, so no separate dependency is needed.

**Alternatives considered**: a hand-rolled `HttpListener` JSON-RPC server (rejected — protocol
compliance, session/SSE edge cases and maintenance risk exceed the saved dependency); a stdio-only
server (rejected — the game already writes logs to stdout and the server must outlive an individual
client; an in-process HTTP endpoint fits a live editor); a separate external process (rejected — no
live state, no undo history, no scenario capture/fork).

## D2 — Local endpoint, opt-in, CLI parsing

**Decision**: `--mcp` starts the server on the default port **7317**; `--mcp=<port>` selects another
port (valid `1..65535`). `Program.fs` passes `argv` to `Shell.run`; `Shell` calls a pure
`Mcp.Server.parseArgs` helper (default port 7317; invalid port reported and server disabled). The host
binds only `127.0.0.1`. On successful start it prints
`MCP: listening on http://127.0.0.1:<port>/mcp`; a bind/start failure is reported through
`Diagnostics.reportf` and the game starts normally without a server. There is no authentication
(local deployment decision).

**Rationale**: default-off keeps the pre-feature game unchanged unless asked; loopback keeps the
surface local; explicit port parsing is a small pure function and easy to test. Reporting a busy
port and continuing preserves the frame loop's availability.

**Alternatives considered**: always-on (rejected — no opt-in, opens a listener for every run);
environment variable only (less discoverable than a flag); killing the game on bind failure
(rejected by FR-004).

## D3 — Two layers: `Service` (frame thread) and `Server` (transport)

**Decision**: split into:

- `mcp/Service.fs` — a reference object holding a `ConcurrentQueue<PendingCall>`, the timeout and the
  `pump` function; it knows `Tools`, `SharedState`, `byref<GameplayState>` and no ASP.NET types.
- `mcp/Server.fs` — the Kestrel/ASP.NET/SDK host; handlers translate MCP requests into `Service.submit`
  calls, await the result, and build MCP results. It never reads or mutates game state directly.
- `mcp/Tools.fs` — the tool/resource catalog and synchronous dispatch over live state; only called
  from `Service.pump`.
- `mcp/Wire.fs` — JSON parsing/encoding helpers and entity-ref/transform/state conversion.

**Rationale**: the game state (slot maps, physics handles, undo stack, ImGui/SDL) is single-threaded.
Transport handlers execute on thread-pool threads; touching state there races the frame loop. The
queue is the one synchronization point. Keeping `Service` free of ASP.NET makes all tool and queue
behaviour headlessly testable without starting a web host.

**Alternatives considered**: locking state access from transport threads (rejected — would have to
lock every read/mutation and still conflict with frame-time updates and ImGui); running tool logic
in the HTTP handler and posting commands (rejected — reads would also need synchronization and error
reporting would split).

## D4 — Queue, frame drain, timeout and at-most-once

**Decision**: each `Service.submit` creates a `PendingCall` with a `TaskCompletionSource<Outcome>`
and a mutable state: **0 = pending, 1 = cancelled, 2 = claimed/applying**. It enqueues and waits on
the TCS with a **5 s** default timeout (injectable shorter timeout for tests). `pump` drains the
queue on the frame thread:

1. If `canServe` is false, claim each pending call (CAS `0 -> 2`) and complete it with the structured
   edit-mode error; do nothing else.
2. If `canServe` is true, for each dequeued call CAS `0 -> 2`; if it loses (already cancelled) skip
   it; otherwise execute `Tools.invoke`, complete the TCS with the result/error, and continue.
3. The empty path is a single `ConcurrentQueue.TryDequeue` check with no closures and no heap
   allocation.

On timeout, `submit` attempts CAS `0 -> 1`. If it wins, the call is cancelled and returns a timeout
error; the pump will skip it even if it is later dequeued. If the CAS loses because the pump already
claimed the call (`state = 2`), the call is already being applied — `submit` awaits its completion
and returns the real result rather than reporting a timeout for an applied mutation.

`Shell` calls `pump` **before** `ScreenManager.update` each frame. A call enqueued just after a pump
is served on the next frame (≤ one frame at 60 fps). A stalled frame loop leaves the call pending;
the timeout bounds the client wait.

**Rationale**: the CAS state machine gives true at-most-once semantics, never applies a call the
client was told timed out, and handles the claim/timeout race without locks. The state check at pump
time enforces edit-only even if the client's view of the screen changed between submit and drain.

**Alternatives considered**: a plain lock + queue (rejected — more locking, and cancellation would
still race); applying on timeout (rejected — a timed-out client must not have state change
afterward); per-frame polling from a background thread (rejected — violates the frame-thread rule).

## D5 — Tool dispatch reuses editor write paths

**Decision**: every mutating tool calls the same editor/state helpers the panels call, after
validating the active zone, ref liveness, asset existence and input shape:

- spawn: `Spawning.spawnActor` / `spawnProp` / `spawnWaypoint` / `spawnTrigger` (after building the
  entity from `Spawning.baseEntity` and the supplied transform/name); these select the new entity as
  the editor does, so the tool reads the new ref from `state.Editor.Selection` (or returns it from
  the helper) and records one create step.
- entity properties: `Selection.renameRef`, `linkRef`, `updateTriggerRef`, `updateActorPhysicsRef`,
  `updateActorAvailabilityRef`, `deleteRef`, `duplicateRef`; transforms via `Undo.commit` of
  `Transform` (before = `Zone.tryEntityAt`), flags via a new `EntityFlags` command (D6).
  `deleteRef`/`duplicateRef`/`setFlags`/`Transform` cover environment parts through their epoch-scoped
  refs; part edits are scene-only and never captured by scenarios. Every mutating tool result carries
  `persisted:false` for scene edits (and `persisted:true` for scenario-library edits, D8).
- zones: `Undo.commit (ZoneMove ...)`, `(ZoneAdd ...)`, `(ZoneDelete ...)` mirroring the Outliner;
  environment via `Zone.loadEnvironment` + `Selection.dropStalePartSelection` + `Undo.commit
  (SetEnvironment ...)`; light/sky via `Selection.setLight`/`setSkydome`; player via
  `Selection.setPlayer` (and a `SetPlayer` step to clear).
- cue: `Undo.commit (SetCue (before, next))`; trigger cue via `Selection.updateTriggerRef`.
- advents: `AdventPanel.commit` with `OSet.add`/`OSet.remove` (trimmed, exact).
- scenarios: `ScenarioPanel.commit` for add/clear/delete/set contents, `ScenarioPanel.fork` for
  fork, `ScenarioRegistry.capture` + `ScenarioPanel.commit` for register, with the existing
  `ScenarioPanel.canFile` guard.

All are active-zone operations when the helper is active-zone-bound, so the tool's `zone` argument
must equal `state.ActiveZone` (otherwise a structured error and no change). Reads (`list_*`,
`get_*`) may inspect any present zone. Pre-validate every authoring error the engine's fail-fast
helpers would raise (empty rename, stale ref, active zone delete, capacity) and return `Error`;
do not call `invalidOp`/`failwith` paths from agent input.

**Rationale**: one write model, one undo history, identical rules and selection behaviour. The
editor panels are already exposed as headlessly drivable functions (`ScenarioPanel.commit/fork`,
`AdventPanel.commit`, `Selection.*`, `Spawning.*`); reusing them is less code and eliminates drift.

**Alternatives considered**: calling `Zone.spawn*`/mutating fields directly (rejected — bypasses
capacity/selection/body rebuild and risks untracked slot reuse that breaks undo); introducing a new
MCP command layer (rejected — duplication).

## D6 — `set_entity_flags` needs one new command

**Decision**: add `EntityFlags` to `state/Command.fs` carrying
`ZoneId : string * Ref : EntityRef * Before : EntityFlags * After : EntityFlags`, where
`EntityFlags` is `{ Enabled; Visible; Selectable; Draggable }`; add `Zone.captureFlags` and
`Zone.setFlags` dispatching over actor/prop/part/waypoint/trigger (like `setTransform`/`setName`),
and handle the case in `Command.placeOf`, `apply` and `undo`. The tool returns an error for the
environment kind and stale refs.

**Rationale**: the shared base flags are authored state but the editor currently writes them only
through kind-specific or direct paths; a generic flags command keeps the MCP's `set_entity_flags`
undoable and consistent with every other edit. It is also useful groundwork for any future flags UI.
Trigger `Enabled` already has a trigger command path; the generic flags command covers all four base
flags uniformly and preserves the trigger's own authored fields.

**Alternatives considered**: a direct write without undo (rejected — violates one-step undo);
refusing flags other than trigger enabled (rejected — FR-009 requires flag editing of every editable
kind).

## D7 — Entity references and transforms (JSON)

**Decision**:

- **Entity refs** are opaque strings returned by reads: `<kind>:<index>:<generation>:<epoch>`
  (`kind` = `actor|prop|part|waypoint|trigger`). Every tool call names the zone separately. Decode
  validates the shape and `Zone.isAlive` / `partsFor`; a stale or wrong-zone ref returns a structured
  error. Names are only lookup inputs (`get_entity`/list filters) and an ambiguous name errors.
- **Transform JSON**: results always contain
  `{position:{x,y,z}, rotation:{quaternion:{x,y,z,w}, eulerDegrees:{pitch,yaw,roll}}, scale:{x,y,z}}`.
  Inputs accept `rotation.quaternion` or `rotation.eulerDegrees`; supplying both with conflicting
  values is an error; supplying neither leaves rotation unchanged (identity for a spawn).
- **Euler convention** matches the engine's existing `Entity.eulerDegrees` convention (degrees);
  convert input with the matching `Quaternion.CreateFromYawPitchRoll` (yaw, pitch, roll) and add a
  round-trip test over representative rotations. The Inspector's rotation readout uses the same
  convention.
- **Availability JSON**: `"Always"` or `{ "days": [...], "periods": [...] }`, with names from
  `Clock.weekdayName`/`Clock.periodName`; converting unknown names errors.
- **Physics JSON**: `{ mobility: "Dynamic"|"Kinematic"|"NoPhysics", mass, friction, restitution,
  gravityFactor }`, with the existing range checks (`min*`/`max*`) surfaced as tool errors.
  **Trigger/actor/prop/waypoint** fields map directly to their authored records; cues are s-syntax
  strings (D8). `ShowCollider` is a read-only debug flag on an actor (existing editor direct write),
  so it appears in reads but is not a spawn/edit argument.

**Rationale**: refs are stable across slot reuse and environment epochs; transforms are readable and
exact simultaneously; JSON names stay consistent with the engine's enum spellings.

**Alternatives considered**: names as primary entity handles (rejected by spec FR-007 — duplicates
are legal); Euler-only output (loses exact rotation); quaternion-only input (noisier for agents).

## D8 — s-syntax codec additions and scenario semantics

**Decision**: add to `world/Project.fs`:

- `encodeContents : ScenarioContents -> string` and `tryDecodeContents : string -> Result<ScenarioContents, string>`
  using the existing private `ContentsDto` conversions and `PrettyPrinter`/`scvalue`.
- `encodeCue : Cue.Cue -> string` and `tryDecodeCue : string -> Result<Cue.Cue, string>` using
  Prime's symbolic codec on the existing `Cue.Cue` type.

The scenario fragment is the **bare contents** (`Zones` + `Cue`), never a project-file wrapper
(`Version`/`Scenarios`/name stay project-file/tool-argument concerns). `set_scenario_contents`
applies it via one `SetScenario` step (creating an absent name at the end, replacing an existing
entry in place, preserving order). An unregistered scenario reads as `registered:false` with no
contents. The cue read reports `executing` from `CueTree.executing`; input cues that are executing /
contain `…State` operations are rejected for `set_cue` and `set_trigger_cue`; a valid authored cue
replaces a mid-run screen cue and resets the run. `register_scenario` reuses `ScenarioPanel.canFile`
and refuses a mid-run cue.

**Rationale**: one codec boundary, no second syntax; the same value types round-trip identically to
the project file; run-state values are intentionally un-authorable (they carry live slot handles and
cannot be persisted, per spec 095 FR-018 and spec 046).

**Alternatives considered**: a JSON cue AST (rejected — duplicates the authoring syntax and drifts
from the project file); embedding a full project document in each call (rejected in clarify — name,
version and order are library concerns).

## D9 — JSON protocol and result envelope

**Decision**: MCP protocol messages, tool arguments and responses use `System.Text.Json` (BCL);
authored cue/scenario values remain s-syntax strings inside the JSON. The **result/error envelope is
owned by `mcp/Tools.fs`** (with `mcp/Service.fs` carrying the `Outcome`); `mcp/Wire.fs` owns only
value codecs and JSON helpers. Each tool result is a text content block containing a JSON object:
success `{ "ok": true, ...payload }`, failure
`{ "ok": false, "error": "<message>" }` with `isError = true`. Tool schema metadata is a static
catalog of names/descriptions/JSON parameter schemas. Mutating tools return the affected ref/summary
and whether the change is in the persisted scenario library or scene-only (FR-014). Reads return
stable refs, not live handles. `get_history` produces step labels (union case name + place via
`Command.placeOf`, no large payloads) without walking into cue/zone contents. Resources are:

- `sugoi://state` — editor/world summary JSON;
- `sugoi://project` — current scenario library as project-file s-syntax (`Project.encode`);
- `sugoi://assets` — asset catalogue JSON;
- `sugoi://diagnostics` — recent reports JSON;
- `sugoi://cue-reference` — the cue vocabulary/argument-shape guide.

**Rationale**: text-content JSON is simple, inspectable by every MCP client, and avoids binding the
tool schema to F# reflection. Keeping authored s-syntax as a string respects the project rule that
human-authored data uses Prime's symbolic syntax.

**Alternatives considered**: typed SDK tool attributes with reflection over F# records (rejected —
fragile, less control over JSON names and union encodings); `structuredContent` only (less portable
across clients).

## D10 — Asset catalogue and cue reference content

**Decision**: build the catalogue from the live `AssetManager`: `list_assets` reports an id and
human-facing `Name` for every kind — actors (clips from `Actor.Model.Model.Anims`, all morph names
plus the manual/cue-addressable subset, portrait expressions when `Portraits` is `Some`),
environments, props, music (`Assets.musicNames`) and sounds (`Assets.soundAssets`); `get_asset`
returns the same entry for one kind/id. The cue reference is
a maintained text resource/table that lists every cue operation and its s-syntax argument shape,
including the `…State` run forms; it is checked in the source (not invented from reflection) so the
wording and examples are useful. A test asserts it mentions the cue vocabulary's authored cases.

**Rationale**: agents need valid asset identifiers and clip/morph names before authoring; listing
all morph names alongside the manual cue-addressable subset lets an agent see the whole library while
choosing only keys a cue can address. Cue syntax is richer than a union-field dump; curated text is
clearer and can carry examples.

**Alternatives considered**: reflection-generated cue reference (rejected — raw case/field names
without argument guidance); asset reads from disk (rejected — the game already owns the scanned
catalogue, including load failures).

## D11 — Edit-mode gate, no runtime control, and graceful transport failures

**Decision**: `Shell` computes `canServe = manager.Active = ScreenKind.Gameplay && manager.Gameplay.Editing`
at pump time; when false every queued tool/resource call is completed with a structured error and no
state change. Discovery (`tools/list`, `resources/list`, `initialize`) is served by the SDK; calls that
need state always go through the queue. There are no tools for play/inputs/clock advance/audio. A
transport disconnect or abandoned request can leave the call to time out/cancel; the pump still applies
at most once (if already claimed) and never corrupts state. The host is stopped in `Shell` teardown
before GPU teardown.

**Rationale**: the mode gate at the frame thread is race-free and enforces "edit mode only" even if
the author toggles play while a request is in flight. Discovery remaining available lets clients
describe the server even on the main menu while every stateful call is refused.

**Alternatives considered**: gating in the HTTP handler (rejected — stale by the time it is pumped);
stopping the HTTP host when not editing (rejected — connection churn and clients lose discovery).

## D12 — Headless verification and documentation

**Decision**: tests use `TestSupport.headlessShared`/`headlessState`/`withTempDir`; `McpTests` covers
tool dispatch, refusal/error paths, one-step undo/redo, active-zone/selection semantics, environment
parts (including stale epochs), cue authored/executing behaviour, scenario write/register/fork plus
persistence and round-trip (including negative name cases), and service queue/timeout/cancel/
edit-gate/concurrent-submit/abandoned-call behaviour. The idle pump is asserted with
`assertAllocatesNothing` and a queued call is served on the next pump. A loopback protocol test starts
the real host on a free port with a manually pumped service and drives `initialize`, `tools/list`,
**`tools/call` (e.g. state read + spawn/undo)** and `resources/list`/`resources/read` with the SDK's
`McpClient`/`HttpClientTransport`, plus a closed-client/abandoned-call check; a port-conflict test
asserts a reported failure and no host. `ProjectTests` adds fragment/cue s-syntax round-trips.
Documentation updates: `docs/MCP.md` (new), `README.md`, `docs/ARCHITECTURE.md`,
`docs/EDITOR_DESIGN.md`.

**Rationale**: the layer split makes almost all behaviour testable with no GPU; the loopback test
proves the transport binding without a game window. The project's rule is headless verification
(constitution N-V).
