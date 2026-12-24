# Quickstart: In-Process MCP Editor Server

## Prerequisites

- .NET 10 SDK and the existing native libraries (`native/`), run from the repository root.
- The game built once (`dotnet build`).
- An MCP-capable client that supports Streamable HTTP (or a client bridge).

## Automated (headless)

```bash
dotnet build
dotnet test
```

Expected: a clean build with **0 warnings** and the full headless suite green, no device opened.
The new tests cover:

- **Tool dispatch** — reads (state, zones, entities, assets, diagnostics, history) and mutations
  (spawn/transform/rename/flags/duplicate/delete, zones, light/sky/environment, player, cue, advents,
  scenarios) against a headless `GameplayState`/`SharedState`.
- **Undo/redo** — every accepted mutation adds exactly one step; undo reverses it and redo restores
  it; refused calls add zero steps and change nothing.
- **Addressing** — ref round-trip, stale ref, wrong zone, ambiguous name and active-zone-only errors.
- **Cue/scenario s-syntax** — fragment/cue codec round-trips; malformed input leaves library and
  file; unregistered scenario reads `registered:false`; mid-run cue reads `executing:true` and
  authored set replaces it; registration refuses mid-run.
- **Persistence** — scenario set/clear/delete/register and their undo/redo land in
  `project.manifest` in a temp directory; scene edits report `persisted:false`; no direct file write
  by MCP.
- **Service/queue** — pump before frame update, serialisation order, edit-mode gate drain, 5 s-style
  timeout with cancel-before-apply, timeout-vs-claim race returns the real result, and idle pump
  allocates 0 bytes (`assertAllocatesNothing`).
- **Loopback protocol** — start the real host on a free loopback port, drive `initialize`,
  `tools/list`, `tools/call`, `resources/list` and `resources/read` with the SDK client while
  manually pumping a headless service; a port-conflict start reports and returns no host.

## Manual

1. **Start with MCP enabled**:

   ```bash
   dotnet run -- --mcp          # default port 7317
   # or
   dotnet run -- --mcp=7399
   ```

   The console prints `MCP: listening on http://127.0.0.1:<port>/mcp`. Without the flag, no listener
   is opened and nothing changes.

2. **Point a client at it**:

   ```json
   {
     "mcpServers": {
       "sugoi": { "url": "http://127.0.0.1:7317/mcp" }
     }
   }
   ```

3. **Inspect and edit while editing**: enter **Play** from the main menu (the workspace opens in edit
   mode). Call `get_state`, `list_zones`, `get_zone`, `list_assets`; spawn an entity with
   `spawn_actor` (for example `{ "zone": "start", "assetId": "akane", "name": "Akane" }`) and watch
   it appear and become selected; call `undo` and `redo`.
4. **Author a scenario**: `list_scenarios` → `get_scenario` for a registered entry (s-syntax) → edit
   and call `set_scenario_contents` → confirm the Scenario panel and `project.manifest` changed
   automatically with no explicit save → `fork_scenario` to materialise it into the scene, or `undo`.
5. **Edit mode only**: press the backtick key to enter play mode and repeat any call — it returns a
   structured edit-mode error and changes nothing. Return to edit mode and it works again.
6. **Active-zone rule**: create a second zone (`add_zone`), switch with `switch_zone`; an entity or
   zone-setting mutation naming a non-active zone errors, while reads of any present zone work.
7. **Busy port**: with the game already listening on 7317, start a second instance with `--mcp`; it
   reports the bind failure and runs normally without an MCP endpoint.

## References

- Contract: [contracts/mcp-editor.md](./contracts/mcp-editor.md)
- Data model: [data-model.md](./data-model.md)
- Design decisions: [research.md](./research.md)
- Implementation plan: [plan.md](./plan.md)
