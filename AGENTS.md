# AGENTS.md

## Guiding Documents

These docs are the source of truth for the project; consult them before making
structural or large changes:

- `docs/ARCHITECTURE.md` — the target data model (slot map, entities, zones,
  cues/scenarios, persistence) and F# port decisions.
- `docs/PROJECT_STRUCTURE.md` — the target directory layout and `.fsproj`
  compile order. New modules go in their domain cluster (`core`/`render`/
  `screen`/`editor`) and are inserted at the correct point in the compile list.
- `docs/ROADMAP.md` — the phase-by-phase plan (working-at-each-step).
- `docs/EDITOR_DESIGN.md` — the editor workspace, interaction model, and
  command/undo model.

## Code Style

- Minimalism is favoured. Write only what is needed.
- Avoid unnecessary functions. Abide by the rule of three: introduce a
  function for reuse only when there are three call sites that need it, or
  when it is an obvious orchestrator function (e.g. a top-level `update`
  function that delegates to smaller systems).
- Avoid just-in-case fallbacks unless they are part of an expected use case.
- Prefer exceptions/asserts over silently returning defaults for unexpected
  behaviour or state. Use `Result`/`Option` for *expected* failure paths and
  `failwith`/`invalidOp`/`assert` for programming bugs.
- Prefer a flat indentation style that reads top-to-bottom, left-to-right. Use
  early-return guard clauses so the happy path stays at a single indentation
  level. A guard that escapes is written with `then` handling the failure and
  the continuation at the same indentation as the `if`, using a bare `else`:

  ```fsharp
  if not (Sdl.Init()) then
      eprintfn "init failed"
      1
  else
  let window = Sdl.CreateWindow(...)
  if window = IntPtr.Zero then
      eprintfn "create failed"
      1
  else
  // happy path, flat
  ...
  ```

- `match` is used the same way for early returns: let the escape cases `raise`
  or return, bind the successful value, and continue flat. In `Result`/`Option`
  guard chains, order the failing arms (`Error`/`None`) before the success arm
  so the success continuation can stay aligned with the arm, and keep the
  patterns disjoint:

  ```fsharp
  let value =
      match tryParse input with
      | Some v -> v
      | None -> failwith "bad input"

  // continue flat using value
  ```

  ```fsharp
  match getString args "zone" with
  | Error message -> fail message
  | Ok zoneName ->
  match requireActiveZone state zoneName with
  | Error message -> fail message
  | Ok zone ->
  // happy path, flat
  ...
  ```

  Where F#'s offside rule requires a non-final arm's body to be indented (a
  branch with sibling arms), indent only that branch and flatten the guard
  chain inside it.

- Keep a single blank line between top-level declarations.
- Formatting-only changes must not alter behaviour.

- Bind before matching. Prefer binding a call's result to a variable, then
  `match`ing the variable, over matching an inline call:

  ```fsharp
  // prefer
  let result = Sdl.CreateWindow(title, w, h)
  match result with
  | Ok window -> ...
  | Error e -> ...

  // avoid
  match Sdl.CreateWindow(title, w, h) with
  | Ok window -> ...
  | Error e -> ...
  ```

- F# compiles files in the order they are listed in the `.fsproj`; a file can
  only reference symbols defined in earlier files. Keep dependencies
  one-directional.
- Record fields start with a capital letter (PascalCase): `{ Active : …; Transition : … }`, never `{ active : … }`.
- Prefer `[<Struct>]` records (and struct tuples) for hot-path data created and
  consumed every frame. Reserve classes for long-lived, shared state.
- This is primarily a data-driven project. Favour mutable data structures that
  keep related data contiguous for cache performance (arrays,
  structs-of-arrays, `Span`), and don't be afraid of simple imperative,
  procedural code on the hot path.
- Impure functions that return `unit` are fine; call them with `do` rather than
  forcing a value. Functional style (and the garbage collector) are welcome off
  the hot path, but per-frame code should avoid unnecessary allocations.
- Serialize human-authored data (asset manifests, text config) with Prime's
  symbolic-expression syntax (`scvalue`/`scstring`) rather than JSON. It maps
  F# records/unions/maps directly, supports `;` comments, and matches Nu's
  conventions. Mark manifest records `[<SymbolicExpansion>]` for named fields.
- Use intention-block comments. Annotate a logical block with a short comment
  stating its *intent* (what it accomplishes / why), not a restatement of the
  code. Use the `// ── … ──` banner style so sections are easy to scan.

## Spec-Driven Development

This project uses Spec Kit ("speckit"). New features start as a spec in
`specs/<NNN>-<name>/spec.md`, then move through plan, tasks, implement, and
converge. Before writing engine code, check the active feature directory in
`.specify/feature.json` (or `SPECIFY_FEATURE_DIRECTORY`).
