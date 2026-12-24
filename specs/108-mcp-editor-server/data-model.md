# Data Model: In-Process MCP Editor Server

## No new persistent data

The feature adds no fields to the project file or to `GameplayState`/`SharedState`. Authored cue and
scenario values continue to be the existing `Cue.Cue` / `ScenarioContents` types, and the scenario
library remains `ScenarioRegistry.Registry` on `GameplayState.Scenarios`. Nothing new is persisted;
the existing `Project.persistFrame`/`pollExternal` pair remains the only file writer/watcher.

## Runtime objects (owned in-process, created only when enabled)

### `Mcp.Service`

A reference object created by `Shell.run` when the host is enabled (never module-level state):

```text
Service
  Queue        : ConcurrentQueue<PendingCall>
  TimeoutMs    : int                    # 5000 production; tests may use a shorter value
  Submit       : Request -> Task<Outcome>
  Pump         : canServe:bool -> SharedState -> byref<GameplayState> -> unit
```

### `PendingCall` / call state

```text
PendingCall
  Request : { Kind: Tool | Resource; Name: string; Arguments: string }   # raw JSON object text
  Tcs     : TaskCompletionSource<Outcome>
  State   : mutable int    # 0 pending | 1 cancelled | 2 claimed/applying

Outcome = Ok of json:string | Error of message:string
```

State transitions use `Interlocked.CompareExchange`:

- `0 -> 2` by `pump` when it dequeues and claims the call.
- `0 -> 1` by `submit` on timeout; a call cancelled before claim is skipped when pumped.
- If timeout loses to a claim (`state = 2`), `submit` awaits the TCS and returns the actual outcome.
- `pump` with `canServe = false` claims and completes calls with a structured edit-mode error.

### MCP host (`Mcp.Server`)

A host handle created in `Shell.run` when `--mcp` is enabled; owns the `WebApplication` (Kestrel on
`IPAddress.Loopback`, endpoint `/mcp`) and exposes `Stop()`. The SDK's server info is `sugoi`; the
transport capabilities are tools and resources. No game state is stored in the host; every stateful
request is submitted to the `Service`.

## Codec additions (`world/Project.fs`)

The existing private DTO conversions (`ContentsDto`, `toContentsDto`, `ofContentsDto`) and Prime's
symbolic codec gain four public helpers:

```fsharp
let encodeContents (contents : ScenarioContents) : string
let tryDecodeContents (text : string) : Result<ScenarioContents, string>   // catches parse errors
let encodeCue (cue : Cue.Cue) : string
let tryDecodeCue (text : string) : Result<Cue.Cue, string>
```

- A scenario fragment is the **bare contents** (`Zones` + `Cue`); it carries no name and no project
  version. The project file remains the only document with `Version` and ordered `Scenarios`.
- A cue string is the symbolic encoding of one `Cue.Cue` value, including `…State` forms if present
  in a read (they are rejected as tool inputs by the tool layer).
- `Project.encode`/`decode` are unchanged in behaviour; the new helpers share their conversions.

## Entity flags command (`world/Zone.fs`, `state/Command.fs`)

To keep `set_entity_flags` undoable like every other edit:

```fsharp
[<Struct>]
type EntityFlags =
    { Enabled : bool; Visible : bool; Selectable : bool; Draggable : bool }

// Entity.Entity already holds these as its base flags; helpers read/write them by kind.
Zone.captureFlags (zone : Zone) (ref : EntityRef) : EntityFlags
Zone.setFlags (zone : Zone) (ref : EntityRef) (flags : EntityFlags) : unit

// New command case (placeOf -> Some zone; apply/undo -> setFlags):
| EntityFlags of ZoneId : string * Ref : EntityRef * Before : EntityFlags * After : EntityFlags
```

`Environment` is not addressable; a stale ref or the environment kind is an authoring error at the
tool layer, never a fail-fast path.

## Wire shapes (authoritative details in [contracts/mcp-editor.md](./contracts/mcp-editor.md))

Ownership: `mcp/Wire.fs` owns value codecs and JSON helpers; `mcp/Tools.fs` builds the result/error
envelope (`{ "ok": true, ... }` / `{ "ok": false, "error": ... }`); `Mcp.Service` carries the
`Ok`/`Error` outcome; `Mcp.Server` maps it to a text content block with `isError`.

- **Entity ref** — string `<kind>:<index>:<generation>:<epoch>`, kind in
  `actor|prop|part|waypoint|trigger`; every call carries the `zone` separately. Decoding checks shape;
  the tool resolves it against the named zone and rejects stale refs.
- **Transform** — result:
  `{ position:{x,y,z}, rotation:{ quaternion:{x,y,z,w}, eulerDegrees:{pitch,yaw,roll} }, scale:{x,y,z} }`.
  Input may supply `rotation.quaternion` or `rotation.eulerDegrees`; both with conflicting values is
  an error; neither leaves rotation unchanged (identity on spawn). Euler conversion matches the
  engine's `eulerDegrees` convention.
- **Availability** — `"Always"` or `{ "days": [weekday names], "periods": [period names] }` using
  `Clock.weekdayName`/`Clock.periodName`; unknown names are errors.
- **Actor physics** — `{ mobility: "Dynamic"|"Kinematic"|"NoPhysics", mass, friction, restitution,
  gravityFactor }` with the existing ranges (`minMass`…`maxGravityFactor`) validated.
- **Entity kinds** — actor (`assetId`, `showCollider` read-only debug flag, `physics`, `availability`),
  prop (`assetId`, `submeshIndex`, `submeshCount`), part (environment-derived, `assetId` absent),
  waypoint (`next`), trigger (`radius`, `height`, `interactable`, `prompt`, `cue`, `availability`); all
  share `name`, `transform` and the four base flags. `showCollider` is readable but is not a spawn/edit
  argument (it is an existing direct-write debug preference, not a one-step command).
- **Cue** — s-syntax string; read result includes `{ cue: "<s-syntax>", executing: bool }`.
- **Scenario** — read result `{ name, registered, contents?: "<s-syntax>" }`; write input is the bare
  contents fragment string; unregistered reads have no contents.

## Validation rules

- Every mutation names a zone that equals `state.ActiveZone`; reads may name any present zone.
- Entity refs must resolve alive in that zone; parts also require the matching environment epoch;
  absent/ambiguous names are errors.
- One accepted mutation = exactly one history step; refusals/no-ops add zero steps.
- Every mutation result states `persisted` — `false` for live-scene edits (including parts, cue and
  advent edits), `true` for scenario-library edits (including their undo/redo); reads/resources never
  alter state or history.
- Cue inputs with `CueTree.executing` = true are rejected; reads may report `executing: true`.
- `register_scenario` requires an existing scenario name and `ScenarioPanel.canFile state.Cue`.
- `set_scenario_contents` requires a trimmed non-empty name; existing entries keep their library
  position; absent names are appended; a malformed fragment leaves library and file unchanged.
- Tool calls are served only when the gameplay screen is active and `Editing = true`; otherwise the
  pump completes them with a structured error and no state change.
- All queue/tool failures are `Error` results or MCP `isError` results; internal invariant failures
  remain fail-loud programming errors.
