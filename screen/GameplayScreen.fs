module GameplayScreen

// Gameplay screen: hosts the editor workspace and the 3D scene (grid + actor
// meshes). Input is gathered once by the engine and delivered via `Frame`; this
// screen consumes it (no per-screen input system).

open System
open System.Numerics
open SDL3
open Screen
open Entity
open Texture

let private updateAspectRatio (width: float32, height: float32) (state: byref<GameplayState.GameplayState>) : unit =
    let aspect = if height > 0.0f then width / height else state.Camera.Aspect
    state.Camera.Aspect <- aspect

// Re-sync the camera aspect on switch-in so the grid and picking agree
// immediately. Input edge detection is engine-owned now, so there's no
// per-screen input state left to re-sync.
let activate (_shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let size = ImGui.displaySize()
    do updateAspectRatio (size.x, size.y) &state

// Clear trigger occupancy and interaction tracking when the edit/play mode changes (spec 121):
// stopping play fires no exit cue, and starting/resuming play with the player inside counts as a
// fresh entry. Kept separate from `update` so the transition rule is assertable headlessly.
let applyModeTransition (wasEditing: bool) (state: byref<GameplayState.GameplayState>) : unit =
    if wasEditing <> state.Editing then
        // Leaving editing cancels any uncommitted shader gesture (local or shared preview plus drafts)
        // before play begins, restoring the committed library and resolved surfaces.
        if wasEditing && not state.Editing then
            if state.Editor.PaintStroke.IsSome then PaintTool.cancelStroke &state
            do GameplayState.cancelShaderPreviews &state
        // Every edit/play boundary clears runtime poses and active motions in all zones.
        for KeyValue (_, zone) in state.Zones do
            do Zone.clearZonePartMotions zone state.Physics
        do Systems.resetTriggers (GameplayState.activeZone state)
        state.InteractableTrigger <- ValueNone

// The per-frame actor step: blend each actor's pose, and while playing advance its clocks and its sway.
// The alive scan reads the map's slot span, then each payload is written through, so nothing is rebuilt.
//
// It runs in *both* modes — an actor must be posed while it is being placed in the editor — and it runs
// last in `update`, after every system and cue op that sets a clip weight or moves an actor, so the
// blend sees this frame's weights and the sway this frame's positions (spec 091, research D1).
let private simulateActors (dt: float32) (playing: bool) (zone: Zone.Zone) : unit =
    let slots = zone.Actors.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if not slot.Alive then () else
        let actor = &slot.Value
        let transform = actor.State.Base.Transform
        do ActorRender.simulate &actor.Renderer dt playing (Entity.modelMatrix transform) transform.Rotation


// Advance non-render logic: refresh the camera aspect from the frame's window size, then hand the
// frame's input to the editor (which owns the edit/play toggle, shortcuts, nudge, interaction, and
// camera). The editor does not simulate, so it stays passive: the animation clock, the dialogue
// tick and the player systems run only while playing. The play chain and the physics step
// therefore also run only while playing; each player system no-ops without a live bound player, so a
// play session with no player still advances the world but drives no character. The one step that runs
// in both modes is the actor step (spec 091), and it runs last — see its own comment.
let update (shared: SharedState.SharedState) (frame: Frame) (state: byref<GameplayState.GameplayState>) : ScreenTransition =
    do updateAspectRatio (frame.WindowW, frame.WindowH) &state
    let zone = GameplayState.activeZone state
    let wasEditing = state.Editing
    let transition = Editor.update shared frame &state
    do applyModeTransition wasEditing &state

    // Async environment loading (spec 053/114/118): on the render thread, evaluate the active zone's
    // per-frame proximity streaming, refresh its distinct layer-source pin set (never dropped, never
    // evicted), drain decoded payloads and advance the budgeted GPU build, then reconcile the active
    // zone's layers. Runs every frame, in edit and play alike; pinning rebuilds only when the zone or
    // its layer membership/wanted state changes.
    do GameplayState.updateLayerStreaming shared &state frame.Dt
    do GameplayState.refreshPinned shared &state
    do Assets.pump shared.Assets Assets.UploadBudgetMs
    do Zone.reconcileLayers state.ActiveZone (GameplayState.activeZone state) state.Physics shared.Assets

    if not state.Editing then
        let playTime = state.PlayTime + float frame.Dt
        // The dialogue tick: while playing only, so the editor's SPACE is its own. Gated on a text
        // field having focus too, because the editor's fields take the same keys (FR-003). The same
        // play time feeds the cue below, so a timeout and a cue wait share one clock.
        do Systems.updateDialogue (Input.isPressed Input.Key.Space frame.Input) (ImGui.wantTextInput()) playTime &state.Dialogue
        do Systems.playerInput state.Physics zone frame.Input frame.Dt
        do Physics.step state.Physics frame.Dt
        do Systems.syncActors state.Physics zone
        do Systems.updateTriggers zone &state.InteractableTrigger &state.Cue
        // Interaction (spec 058, spec 121): the tracked interactable trigger's authored interact cue runs on
        // the press edge of the interact key — not on entry, and not once per frame while held.
        if Input.isPressed Input.Key.E frame.Input then
            do Systems.forkTriggerInteractCue zone state.InteractableTrigger &state.Cue
        do Systems.cameraFollow zone &state.Follow &state.Camera
        do Systems.animate zone frame.Input
        // The cue advances last (research D5), on play time: an op's effect is what the next frame's
        // systems see, and the clock is frozen while the editor is open, so Play resumes a cue rather
        // than leaping it forward (FR-002). There is no start — the first play tick begins whatever
        // cue is set.
        state.PlayTime <- playTime
        CueEngine.tick shared &state playTime

    // The actor step last, on the *current* active zone (a cue may have switched place this frame): the
    // blend then sees the weights the systems and the cue set, and the sway the positions
    // `Systems.syncActors` wrote. It sits outside the play gate so an actor is also posed while editing
    // (spec 091, research D1).
    do simulateActors frame.Dt (not state.Editing) (GameplayState.activeZone state)

    // Keep every present zone's panoramic residency in line with its settings (spec 112): a reference
    // change acquires/releases through the shared loader; rotation/brightness edits are no-ops here.
    for KeyValue (name, zone) in state.Zones do
        do Zone.reconcileSky name zone shared.Assets

    // Shared grass wind clock advances in both editing and playback (spec 129).
    state.GrassWindTime <- state.GrassWindTime + frame.Dt

    // Persist the scenario library if it changed (spec 095 FR-005): one reference comparison, so a write happens
    // only on an author action — an add, clear, register or delete, or the undo/redo of one. A failed write is
    // retried at a bounded interval rather than once per frame (spec 098 FR-003).
    do Project.persistFrameWith state.Project (float frame.Dt) state.Textures state.Shaders state.DefaultActorShader state.Scenarios

    // Pick up an external edit to the project file (spec 096): only while editing, and only when live reload is
    // on, and at most once per interval — so actual play performs no file I/O.
    if Project.pollEnabled state.Editing state.Editor.LiveReload && state.Editor.PaintStroke.IsNone then
        let current = state
        let reloaded =
            Project.pollExternalWithTextures state.Project (float frame.Dt) (fun textures library defaultActorShader registry ->
                GameplayState.validateExternalReloadWith textures library defaultActorShader registry shared.Assets current)

        match reloaded with
        | Some snapshot -> GameplayState.acceptExternalReloadWith shared.Assets snapshot.Textures snapshot.Shaders snapshot.DefaultActorShader snapshot.Scenarios &state
        // `open Screen` brings `ScreenTransition.None` into scope, so the option's empty case is matched
        // with a wildcard rather than the ambiguous `None`.
        | _ -> ()

    transition

// The prompt of the nearest interactable trigger the player is inside, or "" for nothing to show.
// `Systems.updateTriggers` (spec 029) already chose that trigger; this reads its authored text. An
// explicit match, not `ValueOption.bind`, so nothing closes over `zone` and nothing allocates
// (FR-010); the text is used as authored, not trimmed (FR-002). A dialogue line takes the screen
// (FR-012), and the prompt is a play-mode read-out, so it is silent while editing (FR-001).
let private promptText (state: GameplayState.GameplayState) (zone: Zone.Zone) : string =
    if state.Editing || state.Dialogue.Shown then "" else
    match state.InteractableTrigger with
    | ValueNone -> ""
    | ValueSome triggerRef ->
    match Zone.tryTriggerAt zone triggerRef with
    | ValueSome trigger -> trigger.State.Prompt
    | ValueNone -> ""


// The fade overlay for a `width` × `height` view at `level`: no overlay at 0, so the pre-feature frame is
// unchanged, otherwise a full-view black quad at alpha `level`. Pure, so the no-op and the full coverage are
// assertable headlessly.
let fadeOverlay (width: float32) (height: float32) (level: float32) : struct (Ui.Rect * Vector4) voption =
    if level <= 0.0f then ValueNone
    else ValueSome (struct ({ X = 0.0f; Y = 0.0f; W = width; H = height }, Vector4(0.0f, 0.0f, 0.0f, level)))

let draw (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : ScreenTransition =
    let transition = Editor.draw shared &state
    do Viewport.drawGrid &state
    // The game's 2D layer's batch is built here, where the screen state is mutable, and
    // uploaded/drawn in `renderScene` (the `DebugDraw` pattern). Its two consumers compose: the
    // dialogue panel, then the interact prompt below it. With nothing shown the batch stays empty,
    // so the frame is the pre-feature frame (FR-003, FR-009).
    let viewport = ImGui.displaySize()
    do Ui.beginBatch &state.Ui viewport.x viewport.y
    do DialogueRender.draw shared.Assets viewport.x viewport.y &state.Ui state.Dialogue
    do PromptRender.draw (promptText state (GameplayState.activeZone state)) viewport.x viewport.y &state.Ui

    // The fade (spec 059) is the last thing in the layer's batch, so it covers the dialogue and prompt
    // above, and — the layer being drawn inside the scene pass — it stays under the editor's ImGui panels
    // (FR-002, FR-008). At level 0 nothing is emitted, so the frame is unchanged (FR-003).
    match fadeOverlay viewport.x viewport.y state.Fade with
    | ValueSome (struct (overlay, colour)) -> Ui.rect &state.Ui overlay colour
    | ValueNone -> ()

    if state.Editing then
        do Viewport.buildLines &state
        PaintTool.buildOverlay &state
    else
        // Editor overlays only accumulate while editing; clear the markers/gizmo so a
        // switch to play mode doesn't linger them. (The grid's own accumulator is
        // emptied by `Viewport.drawGrid` on the same switch, spec 093.)
        state.GizmoDraw <- DebugDraw.clear state.GizmoDraw

    transition

// Render the 3D scene: upload the grid + gizmo line vertices (copy passes; the
// grid's accumulator is empty while playing, spec 093), then begin the scene render
// pass (clearing color + depth), draw the grid, the props (placed assets + imported
// environment parts), the actors, and finally the gizmo/marker lines (depth-tested so
// they are occluded by geometry in front of them).
/// Cancel an affected stroke, release/invalidate its GPU paint binding and restore the pre-stroke
/// paint after a texture creation/upload failure. History is untouched.
let handlePaintFailure (state: byref<GameplayState.GameplayState>) (store: PaintStore.PaintStore) (key: string) (map: SplatMap.PaintMapId) (reason: string) : unit =
    PaintTool.handlePaintFailure &state store key map reason

let private syncPaintStore (state: byref<GameplayState.GameplayState>) (zone: Zone.Zone) : unit =
    match state.PaintStore with
    | Some store ->
        let activeStroke = state.Editor.PaintStroke
        let isActiveStroke (targetKey: string) (mapId: SplatMap.PaintMapId) =
            match activeStroke with
            | Some stroke -> stroke.Key = targetKey && stroke.Map = mapId
            | _ -> false
        let live = System.Collections.Generic.HashSet<string>()
        let failures = ResizeArray<string * SplatMap.PaintMapId * string>()
        let requirements = PaintRequirements.cached zone
        for target in requirements.Targets do
            live.Add(PaintStore.paintKeyOf target.Key target.Map) |> ignore
            if not (isActiveStroke target.Key target.Map) then
                match PaintStore.syncPaint store target.Key target.Map target.Data with
                | Ok () -> ()
                | Error reason -> failures.Add((target.Key, target.Map, reason))
        for (key, mapId, reason) in failures do handlePaintFailure &state store key mapId reason
        match activeStroke with
        | Some stroke ->
            match stroke.Draft with
            | Some draft when stroke.PendingMaxX >= stroke.PendingMinX && stroke.PendingMaxZ >= stroke.PendingMinZ ->
                let minX, minZ, maxX, maxZ = stroke.PendingMinX, stroke.PendingMinZ, stroke.PendingMaxX, stroke.PendingMaxZ
                match PaintStore.syncPaintRegion store stroke.Key stroke.Map draft minX minZ maxX maxZ with
                | Ok () ->
                    stroke.PendingMinX <- System.Int32.MaxValue
                    stroke.PendingMinZ <- System.Int32.MaxValue
                    stroke.PendingMaxX <- -1
                    stroke.PendingMaxZ <- -1
                | Error reason -> handlePaintFailure &state store stroke.Key stroke.Map reason
            | _ -> ()
        | _ -> ()
        let stale = ResizeArray<string>()
        for KeyValue (key, _) in store.Paints do
            if not (live.Contains key) then stale.Add key
        for key in stale do PaintStore.removePaint store key
        match PaintStore.refreshLayered store zone.Library state.Textures state.TextureStore requirements.Pairs with
        | Ok () -> ()
        | Error reasons ->
            for reason in reasons do
                do Diagnostics.reportf "paint store: %s" reason
    | _ -> ()

let renderScene (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (pass: ScenePass) : unit =
    // ── per-frame buffers ──
    // Gather the static instances (CPU), then upload every per-frame buffer in copy
    // passes before the render pass.
    let zone = GameplayState.activeZone state
    do syncPaintStore &state zone
    let viewProjection = Camera.viewProjection state.Camera
    let layeredView = match state.PaintStore with Some store -> store.Layered | _ -> PaintStore.emptyLayeredView
    let frustumOpt =
        if state.Editor.FrustumCulling then ValueSome (Camera.frustum viewProjection)
        else ValueNone
    // Gather only when the static scene or retained membership changed; upload only what was gathered (FR-005/FR-009).
    let gathered = Zone.gatherStatic shared.Gpu.Device zone frustumOpt state.Camera.Position layeredView
    if gathered then do EnvironmentBatch.upload shared.Gpu.Device zone.Batch pass.Cmd
    state.DebugDraw <- DebugDraw.upload state.DebugDraw pass.Cmd
    state.GizmoDraw <- DebugDraw.upload state.GizmoDraw pass.Cmd
    do Ui.upload state.Ui pass.Cmd

    // Actor visibility pass (spec 113): decide before the copy pass so rejected actors pay no
    // bone/morph transfer or draws; CPU simulation already ran in `update` and keeps advancing.
    let mutable actorEligible = 0
    let mutable actorRetained = 0
    let mutable actorCulled = 0
    let mutable actorUncertain = 0
    let mutable actorDrawCalls = 0
    let mutable actorTriangles = 0
    let actorSlots = zone.Actors.Slots
    for i in 0 .. actorSlots.Length - 1 do
        let slot = &actorSlots.[i]
        if slot.Alive then
            let actor = &slot.Value
            actorEligible <- actorEligible + 1
            let decision =
                Culling.decideActor frustumOpt actor.Renderer.Asset.MotionBounds actor.Renderer.Pose actor.Renderer.PosedModel ActorRender.outlineWidth
            let mutable renderer = actor.Renderer
            match decision with
            | Culling.Retain ->
                actorRetained <- actorRetained + 1
                renderer.Culled <- false
            | Culling.RetainUncertain ->
                actorRetained <- actorRetained + 1
                actorUncertain <- actorUncertain + 1
                renderer.Culled <- false
            | Culling.Cull ->
                actorCulled <- actorCulled + 1
                renderer.Culled <- true
            if not renderer.Culled then
                let struct (draws, tris) = FrameStats.actorSubmission (ActorRender.outlineEnabled renderer.Appearance) renderer.Asset.Mesh.Submeshes
                actorDrawCalls <- actorDrawCalls + draws
                actorTriangles <- actorTriangles + tris
            actor.Renderer <- renderer

    let batch = zone.Batch
    state.FrameStats <-
        { Parts = { Eligible = batch.PartEligible; Retained = batch.PartRetained; Culled = batch.PartCulled }
          Props = { Eligible = batch.PropEligible; Retained = batch.PropRetained; Culled = batch.PropCulled }
          Actors = { Eligible = actorEligible; Retained = actorRetained; Culled = actorCulled }
          UncertainRetained = batch.Uncertain + actorUncertain
          DrawCalls = batch.DrawCalls + actorDrawCalls
          SubmittedTriangles = batch.SubmittedTriangles + actorTriangles
          FrameTimeMs = 0.0f
          Fps = 0.0f }

    // Grass patch residency: always uses the true camera frustum (never the editor debug toggle)
    // and the global runtime quality, gathering before the scene pass.
    let grassFrustum = Camera.frustum viewProjection
    let benchmarkConfig : Benchmark.PresetConfig =
        match state.GrassBenchmark with
        | Some preset -> Benchmark.configOf preset state.GrassQuality
        | _ ->
            { GrassQuality = state.GrassQuality
              UsesWind = true
              UsesDistanceLod = true
              UsesPriorityPrefix = true
              UsesQualityUi = true
              QualityParams = Grass.qualityParams state.GrassQuality }
    let grassWind =
        if benchmarkConfig.UsesWind then zone.Wind
        else { zone.Wind with Strength = 0.0f }
    let interactiveSource, interactiveBounds, interactiveBrush =
        match PaintTool.activeStrokeRegion state with
        | Some (key, bounds, brush) -> Some key, Some bounds, brush
        | _ -> (Option<string>.None), (Option<Grass.GrassBounds>.None), (Option<Vector3>.None)
    do Zone.gatherGrass shared.Gpu.Device zone (ValueSome grassFrustum) state.Camera.Position benchmarkConfig.GrassQuality grassWind interactiveSource interactiveBounds interactiveBrush

    // Upload each retained actor's bone palette (copy pass) before the render pass.
    for i in 0 .. actorSlots.Length - 1 do
        let slot = &actorSlots.[i]
        if slot.Alive && not slot.Value.Renderer.Culled then
            do ActorRender.upload slot.Value.Renderer pass.Cmd

    // ── scene pass ──
    let mutable depthTarget = pass.DepthTarget
    let scenePass = SDL.BeginGPURenderPass(pass.Cmd, ReadOnlySpan<SDL.GPUColorTargetInfo>(pass.ColorTargets), 1u, &depthTarget)

    // The scene's one sun, resolved from the active zone's authored settings (spec 043) instead of
    // a constant, so a zone lights its own scene.
    let light = Texture.toLight zone.Light

    // The zone's sky (spec 092, spec 112): a camera-centred dome drawn first, depth-less, so the grid and
    // geometry drawn after it overwrite it. Procedural uses the unchanged gradient/sun; Panoramic draws
    // only a loaded resident matching the current reference, never a different image (FR-009).
    let sky = zone.Skydome
    match sky.Mode, zone.SkyResidency with
    | Skydome.Procedural, _ ->
        do Skydome.draw state.Skydome scenePass pass.Cmd shared.Gpu.SkydomePipeline state.Camera sky light
    | Skydome.Panoramic, Skydome.Loaded (reference, resident) when sky.Panorama = Some reference ->
        do Skydome.drawPanoramic state.Skydome scenePass pass.Cmd shared.Gpu.SkydomePanoramicPipeline state.Camera sky resident
    | _ -> ()

    do DebugDraw.draw state.DebugDraw viewProjection pass.Cmd scenePass

    let cameraPos = state.Camera.Position

    // Static scene: props (placed assets + imported environment parts) batched into
    // one instanced draw per distinct submesh, then the animated actors.
    do EnvironmentBatch.render zone.Batch scenePass pass.Cmd (ProjectTextures.bindingView state.TextureStore) layeredView shared.Gpu.StaticPipelines viewProjection light cameraPos

    let actorPipelines = shared.Gpu.ActorPipelines
    for i in 0 .. actorSlots.Length - 1 do
        let slot = &actorSlots.[i]
        if slot.Alive && not slot.Value.Renderer.Culled then
            let a = &slot.Value
            let model = Entity.modelMatrix a.State.Base.Transform
            do ActorRender.draw a.Renderer scenePass pass.Cmd actorPipelines viewProjection model light

    // Procedural grass after opaque environment/props and actors, before transparent geometry. The
    // shared blade template is built only when a patch will draw, and a failed allocation/upload
    // skips grass with a diagnostic instead of terminating the frame loop.
    if zone.Grass.DrawList.Length > 0 then
        let template =
            try Ok(GrassRender.templateFor shared.Gpu.Device)
            with ex -> Error ex.Message
        match template with
        | Error message ->
            do Diagnostics.reportf "grass: blade template unavailable (%s); grass skipped" message
        | Ok template ->
            do Zone.drawGrass zone scenePass pass.Cmd shared.Gpu.GrassPipelines template layeredView viewProjection light cameraPos benchmarkConfig.QualityParams benchmarkConfig.UsesPriorityPrefix grassWind state.GrassWindTime

    // Blended static geometry after all opaque geometry and actors: depth-tested against opaque
    // depth, no depth write, sorted back-to-front by EnvironmentBatch.
    do EnvironmentBatch.renderTransparent zone.Batch scenePass pass.Cmd shared.Gpu.StaticPipelines viewProjection light cameraPos

    // Editor markers + gizmos, depth-tested against the meshes drawn above.
    do DebugDraw.draw state.GizmoDraw viewProjection pass.Cmd scenePass

    // The game's 2D layer last: blended, depth-less, so it sits on top of the scene and is
    // never occluded (FR-011). No-op when nothing is shown.
    do Ui.draw state.Ui pass.Cmd scenePass

    do SDL.EndGPURenderPass(scenePass)
