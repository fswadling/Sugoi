module Assets

// Asset manager: scans the actors/environments/props subdirectories for s-syntax
// manifests and loads each asset into id-keyed collections — mirroring odin-game's
// `Asset_Manager`. Actors load via IQM; environments and props load via the scoped glTF
// parser into shared static submeshes.
//
// Environments are **loaded on demand** (spec 050) and **asynchronously** (spec 053): a request
// enqueues the asset, a worker reads/parses/decodes it off the render thread, and `pump` (once per
// frame, render thread) builds the GPU resources within a budget and installs the loaded unit. The
// whole loaded unit is held under a byte budget by an LRU over asset ids. Props and actors keep
// their eager, synchronous load; only environments are bounded and deferred.

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Numerics
open System.Threading.Tasks
open Prime
open EnvironmentAsset
open AssetLoad
open TextureCompression

// The per-asset load-timing line is opt-in (`FFS_LOAD_TIMING=1`): one line per asset build.
let private loadTiming =
    match Environment.GetEnvironmentVariable "FFS_LOAD_TIMING" with
    | null -> false
    | v -> v <> "" && v <> "0"

// The on-disk manifest shape (id/name/model, textures, optional portrait block and sway).
// Fields are named, so the SymbolicExpansion parser is robust to reordering, and an absent
// block parses to a `PortraitPaths` whose fields are empty strings.
[<SymbolicExpansion>]
type private Manifest =
    { Id : string
      Name : string
      Model : string
      Portraits : ActorAsset.PortraitPaths
      Textures : string
      Sway : Sway.SwayChain array }

// Metadata for one resident texture representation (spec 110): its exact byte cost, format and
// the material roles sharing it. `Roles` holds one entry per acquisition (duplicates allowed); the
// report renders the canonical distinct roles.
type TextureMeta =
    { Width : int
      Height : int
      MipLevels : int
      Format : TextureFormat
      Revision : string
      Bytes : int64
      Bypass : BypassReason option
      mutable Roles : MaterialRole list }

// A texture the loader created, with the number of loaded assets currently binding it.
type TextureEntry =
    { Texture : Texture.Texture
      Meta : TextureMeta
      mutable Refs : int }

// Texture decode/upload cache shared across every asset. The white placeholder and default
// material are device-wide; textures are cached by role-aware resident key and reference-counted,
// so a compatible map shared by several submeshes or assets is created once and freed only when
// no loaded asset binds it (spec 050 FR-018; spec 110 FR-007). `Version` increments whenever the
// table's content changes so the report cache can detect a rebuild without per-frame work.
type Loader =
    { Device : Gpu.Device
      White : Texture.Texture
      DefaultMaterial : Texture.Material
      Textures : Dictionary<ResidentKey, TextureEntry>
      // Project texture representations (spec 126), kept separate from the asset texture table and
      // its accounting/report. Released by Assets.release.
      ProjectTextures : Dictionary<ResidentKey, TextureEntry>
      mutable ProjectTextureBytes : int64
      // Exact sum of every resident entry's `Meta.Bytes` (actors, props and environments; each
      // distinct representation once). Separate from `AssetManager.ResidentBytes`, which is the
      // environment budget and deliberately excludes eagerly loaded actor/prop textures.
      mutable ResidentTextureBytes : int64
      mutable Version : int }

// Per-load GPU/texture timing (spec 105): one fresh pair per measured asset cursor, so one load's
// figures cannot leak into another. Creations outside a measured load pass `None`.
type LoadTiming =
    { Upload : Gpu.UploadStats
      Texture : Texture.TextureLoadStats }

// The resumable render-side build cursor for one decoded payload (one asset). The batch is created
// lazily (only the active cursor holds one, so peak staging is one buffer — research D3), and
// `Created`/`Keys`/the byte counters track exactly what has been made so a failure can roll it back.
type PendingUpload =
    { AssetId : AssetId
      ModelPath : ModelPath
      Payload : DecodedEnvironment
      Timing : LoadTiming
      mutable Batch : Gpu.UploadBatch option
      Created : ResizeArray<StaticMesh.StaticMesh>
      Keys : ResizeArray<ResidentKey * MaterialRole>
      MaterialCache : Dictionary<int, Texture.Material * (ResidentKey * MaterialRole) list * int64>
      Submeshes : ResizeArray<LoadedSubmesh>
      mutable NextSubmesh : int
      mutable SubmeshBytes : int64
      mutable TextureAdded : int64 }

// Cross-screen asset manager, mirroring odin-game's `Asset_Manager`. Lives on
// `SharedState` so every screen reaches the same loaded assets and GPU device.
type AssetManager =
    { Device : Gpu.Device
      Root : string
      // Panorama candidates discovered once at scan (spec 112): sorted assets-root-relative image
      // paths under <root>/skies; the Inspector picker lists exactly this array.
      Skies : string array
      // Panorama preparations running off the frame thread (spec 112), keyed by authored reference:
      // each task decodes, encodes, builds mips and writes the derived cache; the render thread
      // collects the outcome through `tryTakeSky` without blocking.
      SkyPreparations : Dictionary<string, Task<Result<PreparedTexture, string>>>
      Actors : Dictionary<AssetId, ActorAsset.ActorAsset>
      // The actor asset each declared `Name` resolves to, built once at scan (`specs/074`). A portrait
      // line's speaker is a plain string, resolved through this on the per-frame draw path, so no
      // enumeration runs per frame. The lowest `Id` wins a shared name (a name is a label).
      ActorsByName : Dictionary<string, ActorAsset.ActorAsset>
      Props : Dictionary<AssetId, EnvironmentAsset.EnvironmentAsset>
      Environments : Dictionary<AssetId, EnvironmentAsset.EnvironmentAsset>
      // Audio (spec 086): the discovered audio assets, and the mixer context they load/probe through.
      // The context is released in `release`, after every resident sound has been freed (FR-010).
      AudioAssets : Dictionary<AssetId, AudioAsset.AudioAsset>
      Audio : Audio.Context
      // Created on first use, so a headless scan (no assets, or no GPU) never allocates a texture.
      Loader : Lazy<Loader>
      // Residency of environment assets: the LRU order (head = most recently used) and the
      // actual bytes those loaded environments hold (parsed geometry plus GPU data).
      Cache : Lru.Lru
      mutable ResidentBytes : int64
      // Async loading (spec 053): the worker pool (lazy), the in-progress upload cursors, and the
      // durable pin set (never dropped from the pending set, never evicted) that seeds the pool.
      mutable Pool : LoadPool option
      mutable Uploads : Dictionary<AssetId, PendingUpload>
      mutable PinnedIds : HashSet<AssetId>
      // Derived name lists, built on first use and dropped whenever the dictionaries change. The
      // dictionaries remain the source of truth; the lists are immutable, so sharing them is safe.
      mutable ActorNamesCache : string list option
      mutable MusicNamesCache : string list option
      mutable SoundAssetsCache : AudioAsset.AudioAsset list option
      // Texture report cache (spec 110 FR-005): rebuilt only when the loader table's version changes.
      // `ReportGeneration` increments on each rebuild so the TSV dump is written only on change.
      mutable ReportRows : TextureReport.Row list option
      mutable ReportLines : string array option
      mutable ReportTotal : string option
      mutable ReportVersion : int
      mutable ReportGeneration : int
      mutable ReportWrittenGeneration : int }

// ── the residency budget ──

// Bound on environment residency. Bounds the *whole loaded unit* — parsed geometry plus GPU
// meshes and textures — so it caps process RAM as well as VRAM. Sized at 1 GiB to leave
// headroom for non-environment VRAM (scene targets, shadow map, UI, actors/props and driver
// overhead) while still holding a heavy environment; a single unit larger than the budget
// still loads because the incoming asset is protected.
[<Literal>]
let EnvironmentBudgetBytes : int64 = 1024L * 1024L * 1024L   // 1 GiB

// The per-frame GPU upload budget (ms) the pump is allowed (research D3; FR-003).
[<Literal>]
let UploadBudgetMs : float = 4.0

// ── scanning ──

/// Run one asset load; a failure is reported and the asset skipped, so one bad file does not deny the
/// rest (spec 080, US7). `kind` names the report (an asset or an audio asset).
let private loadOrReport (kind: string) (name: string) (load: unit -> 'T) : 'T option =
    try Some (load ())
    with e ->
        do Diagnostics.reportf "%s '%s': %s (skipped)" kind name e.Message
        None

let private readManifest (path: string) : Manifest =
    let stem = Path.GetFileNameWithoutExtension(path)
    let text = File.ReadAllText(path)
    let document = scvalue<Symbol> text
    let declaresMorphs =
        match document with
        | Symbols (fields, _) ->
            fields |> List.exists (function
                | Symbols ([(Atom (name, _) | Text (name, _)); _], _) -> name = "Morphs"
                | _ -> false)
        | _ -> false
    if declaresMorphs then
        failwithf "actor manifest '%s': the 'Morphs' field was removed; embed morphs in the IQM and delete the field" path
    let manifest = text |> scvalue<Manifest>
    let id = if String.IsNullOrEmpty manifest.Id then stem else manifest.Id
    let name = if String.IsNullOrEmpty manifest.Name then id else manifest.Name
    { manifest with Id = id; Name = name }

let private scanDir (root: string) (dir: string) : Manifest array =
    let full = Path.Combine(root, dir)
    if not (Directory.Exists(full)) then Array.empty else
    Directory.EnumerateFiles(full, "*.manifest", SearchOption.AllDirectories)
    |> Seq.choose (fun path ->
        try Some (readManifest path)
        with e ->
            do Diagnostics.reportf "asset '%s': %s (skipped)" (Path.GetFileNameWithoutExtension path) e.Message
            None)
    |> Seq.toArray

// The image extensions the panoramic picker scans under `skies/` (spec 112).
let private skyImageExtensions =
    set [ ".png"; ".jpg"; ".jpeg"; ".bmp"; ".tga"; ".webp" ]

let private isLink (info: FileSystemInfo) : bool =
    not (isNull (info.LinkTarget))

/// Discover images recursively under `<root>/textures`, excluding symbolic links, as sorted
/// assets-root-relative paths with `/`.
let discoverProjectTextures (root: string) : string array =
    let dir = Path.Combine(root, "textures")
    if not (Directory.Exists dir) then Array.empty else
    let found = ResizeArray<string>()
    let reportEnumerationFailure (directory: string) (ex: Exception) : unit =
        do Diagnostics.reportf "texture library: could not list '%s': %s" (Path.GetRelativePath(root, directory).Replace('\\', '/')) ex.Message
    let rec walk (directory: string) : unit =
        let mutable reported = false
        let reportOnce (ex: Exception) : unit =
            if not reported then
                reported <- true
                do reportEnumerationFailure directory ex
        let files =
            try Directory.GetFiles directory
            with ex ->
                do reportOnce ex
                Array.empty
        for file in files do
            let info = FileInfo file
            if not (isLink info) && skyImageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()) then
                found.Add(Path.GetRelativePath(root, file).Replace('\\', '/'))
        let subdirectories =
            try Directory.GetDirectories directory
            with ex ->
                do reportOnce ex
                Array.empty
        for sub in subdirectories do
            let info = DirectoryInfo sub
            if not (isLink info) then walk sub
    if not (isLink (DirectoryInfo dir)) then walk dir
    found |> Seq.sortWith (fun a b -> String.CompareOrdinal(a, b)) |> Seq.toArray

/// Discover panorama candidates under `<root>/skies` recursively, as sorted assets-root-relative paths
/// with `/` separators (spec 112). A missing folder is the expected first use and yields an empty array.
let discoverSkies (root: string) : string array =
    let dir = Path.Combine(root, "skies")
    if not (Directory.Exists dir) then Array.empty else
    Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
    |> Seq.filter (fun path -> skyImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
    |> Seq.map (fun path -> Path.GetRelativePath(root, path).Replace('\\', '/'))
    |> Seq.sortWith (fun a b -> String.CompareOrdinal(a, b))
    |> Seq.toArray

/// Resolve an assets-root-relative panorama reference to its canonical absolute path. Empty, absolute
/// and root-escaping references are rejected; a missing file is reported later by validation/acquire.
let resolveSkyReference (root: string) (reference: string) : Result<string, string> =
    if String.IsNullOrWhiteSpace reference then Error "panorama reference is empty" else
    if Path.IsPathRooted reference then
        Error (sprintf "panorama reference '%s' must be relative to the assets root" reference)
    else

    let rootFull = Path.GetFullPath root
    let full = Path.GetFullPath(Path.Combine(rootFull, reference))
    let comparison = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
    let prefix = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + string Path.DirectorySeparatorChar
    if full.StartsWith(prefix, comparison) then Ok full else
    Error (sprintf "panorama reference '%s' escapes the assets root" reference)

/// Validate a panorama reference against the project's assets root: resolves it and runs the readable
/// exact-2:1 check (FR-003). CPU-only (no GPU device); the picker and headless tests share this.
let validateSkyReference (manager: AssetManager) (reference: string) : Result<unit, string> =
    match resolveSkyReference manager.Root reference with
    | Error message -> Error message
    | Ok path -> Skydome.validateFile path |> Result.map ignore

// ── texture / material loading ──

let private createLoader (device: Gpu.Device) : Loader =
    let white = Texture.solid device 255uy 255uy 255uy 255uy
    { Device = device
      White = white
      DefaultMaterial = Texture.defaultMaterial white (Vector4(0.9f, 0.9f, 0.9f, 1.0f))
      Textures = Dictionary<ResidentKey, TextureEntry>()
      ProjectTextures = Dictionary<ResidentKey, TextureEntry>()
      ProjectTextureBytes = 0L
      ResidentTextureBytes = 0L
      Version = 0 }

// Reuse a compatible resident entry, accumulating the role for reporting; None when absent.
let private acquireExistingTexture (loader: Loader) (key: ResidentKey) (role: MaterialRole) : Texture.Texture option =
    match loader.Textures.TryGetValue key with
    | true, entry ->
        entry.Refs <- entry.Refs + 1
        entry.Meta.Roles <- role :: entry.Meta.Roles
        loader.Version <- loader.Version + 1
        Some entry.Texture
    | false, _ -> None

// Acquire a prepared texture by its resident key: reuse a compatible entry (accumulating the role
// for reporting), or create the GPU texture from the prepared representation. Returns the texture
// with the bytes newly made resident (0 when already resident).
let private acquireTexture (loader: Loader) (batch: Gpu.UploadBatch) (prepared: PreparedTexture) (role: MaterialRole) (stats: Texture.TextureLoadStats option) : Texture.Texture * int64 =
    let key = prepared.Key
    match acquireExistingTexture loader key role with
    | Some texture -> texture, 0L
    | None ->
    let t = Texture.createFromPrepared batch loader.Device prepared stats
    let meta : TextureMeta =
        { Width = prepared.Width
          Height = prepared.Height
          MipLevels = prepared.MipLevels
          Format = prepared.Format
          Revision = key.Revision
          Bytes = prepared.Bytes
          Bypass = prepared.Bypass
          Roles = [ role ] }
    loader.Textures.[key] <- { Texture = t; Meta = meta; Refs = 1 }
    loader.ResidentTextureBytes <- loader.ResidentTextureBytes + t.Bytes
    loader.Version <- loader.Version + 1
    t, t.Bytes

// Release a texture: decrement its refcount, retract the released role when other users remain,
// and free it (returning the bytes freed) at zero.
let private releaseTexture (loader: Loader) (key: ResidentKey) (role: MaterialRole) : int64 =
    match loader.Textures.TryGetValue key with
    | false, _ -> 0L
    | true, entry ->

    entry.Refs <- entry.Refs - 1
    if entry.Refs > 0 then
        match List.tryFindIndex (fun r -> r = role) entry.Meta.Roles with
        | None -> failwithf "texture release: role %A was not acquired for '%s'" role key.Path
        | Some index ->
            entry.Meta.Roles <- List.removeAt index entry.Meta.Roles
            loader.Version <- loader.Version + 1
            0L
    else
    do loader.Textures.Remove key |> ignore
    loader.ResidentTextureBytes <- loader.ResidentTextureBytes - entry.Meta.Bytes
    do Texture.release entry.Texture
    loader.Version <- loader.Version + 1
    entry.Meta.Bytes

// Prepare a panoramic sky on the CPU (worker-safe): resolve the reference, prepare through the shared
// derived cache (decode + BC7 encode + mips + cache write on a miss), and validate exact 2:1 on the
// prepared dimensions. Missing/corrupt/aspect failures return an error reason; never throws.
let prepareSkyWith (cacheDir: string option) (manager: AssetManager) (reference: string) : Result<PreparedTexture, string> =
    try
        match resolveSkyReference manager.Root reference with
        | Error message -> Error message
        | Ok path ->
        let prepared = Texture.prepareWith cacheDir path Display
        match Skydome.validateDimensions prepared.Width prepared.Height with
        | Error message -> Error message
        | Ok () -> Ok prepared
    with error -> Error (Skydome.unreadableReason error.Message)

// Acquire an already-prepared panorama as a display-role resident (spec 112 FR-010), reusing a
// compatible entry or uploading on the render thread. Returns a resident or an error reason.
let acquirePreparedSky (manager: AssetManager) (prepared: PreparedTexture) : Result<Skydome.Resident, string> =
    try
        let loader = manager.Loader.Value
        match acquireExistingTexture loader prepared.Key MaterialRole.Sky with
        | Some texture -> Ok { Key = prepared.Key; Texture = texture }
        | None ->
        let batch = Gpu.beginUpload loader.Device None
        try
            let texture, _ = acquireTexture loader batch prepared MaterialRole.Sky None
            do Gpu.finishUpload batch
            Ok { Key = prepared.Key; Texture = texture }
        with error ->
            do Gpu.abortUpload batch
            Error (Skydome.unreadableReason error.Message)
    with error -> Error (Skydome.unreadableReason error.Message)

/// Acquire a panoramic sky texture synchronously (tests and synchronous callers).
let acquireSkyWith (cacheDir: string option) (manager: AssetManager) (reference: string) : Result<Skydome.Resident, string> =
    match prepareSkyWith cacheDir manager reference with
    | Error message -> Error message
    | Ok prepared -> acquirePreparedSky manager prepared

/// Acquire a panorama using the default derived cache directory.
let acquireSky (manager: AssetManager) (reference: string) : Result<Skydome.Resident, string> =
    acquireSkyWith None manager reference

let private startSkyPreparation (manager: AssetManager) (reference: string) : Task<Result<PreparedTexture, string>> =
    Task.Run(fun () -> prepareSkyWith None manager reference)

/// Begin (or reuse) an off-thread preparation of `reference`. Decoding, BC7 encoding, mip generation
/// and cache writes can take tens of seconds for a 4096×2048 source, so the frame thread must not run
/// them (spec 112 FR-010): the outcome is collected by `tryTakeSky` on the render thread.
let requestSky (manager: AssetManager) (reference: string) : unit =
    if not (manager.SkyPreparations.ContainsKey reference) then
        manager.SkyPreparations.[reference] <- startSkyPreparation manager reference

/// Take a completed sky preparation when one is ready: None while still running or never requested.
/// The entry is removed on take; a failure comes back as an Error reason for one diagnostic.
let tryTakeSky (manager: AssetManager) (reference: string) : Result<PreparedTexture, string> option =
    match manager.SkyPreparations.TryGetValue reference with
    | false, _ -> None
    | true, task ->
        if not task.IsCompleted then None else
        manager.SkyPreparations.Remove reference |> ignore
        if task.IsFaulted || task.IsCanceled then
            let message =
                if isNull task.Exception then "sky preparation failed"
                else task.Exception.GetBaseException().Message
            Some (Error (Skydome.unreadableReason message))
        else
            Some task.Result

/// Wait for a pending sky preparation to finish, if one is running (synchronous test/offline seam).
let awaitSky (manager: AssetManager) (reference: string) : unit =
    match manager.SkyPreparations.TryGetValue reference with
    | true, task -> task.Wait()
    | false, _ -> ()

/// Release a sky residency acquired by `acquireSky`/`acquireSkyWith`: decrement the loader refcount and
/// free the shared GPU texture at zero (other users of the same source remain resident).
let releaseSky (manager: AssetManager) (resident: Skydome.Resident) : unit =
    if manager.Loader.IsValueCreated then
        releaseTexture manager.Loader.Value resident.Key MaterialRole.Sky |> ignore

// The actor path: prepare a texture (decoding inline on a cache miss) and hold it for the process
// (actors are never evicted). It is not part of an asset build, so it runs in its own one-shot batch.
let private loadTexture (loader: Loader) (path: TextureKey) (role: MaterialRole) : Texture.Texture * ResidentKey =
    let prepared = Texture.prepare path (interpretationOf role)
    let batch = Gpu.beginUpload loader.Device None
    try
        let t, _ = acquireTexture loader batch prepared role None
        do Gpu.finishUpload batch
        t, prepared.Key
    with _ ->
        // The batch owns staging buffers; release them if the load failed.
        do Gpu.abortUpload batch
        reraise ()

// Acquire a prepared project texture in the separate project table (render thread).
let acquireProjectRepresentation (manager: AssetManager) (prepared: PreparedTexture) (role: MaterialRole) : Result<Texture.Texture * ResidentKey, string> =
    try
        let loader = manager.Loader.Value
        match loader.ProjectTextures.TryGetValue prepared.Key with
        | true, entry ->
            entry.Refs <- entry.Refs + 1
            entry.Meta.Roles <- role :: entry.Meta.Roles
            loader.Version <- loader.Version + 1
            Ok (entry.Texture, prepared.Key)
        | false, _ ->
            let batch = Gpu.beginUpload loader.Device None
            let mutable created = None
            try
                let texture = Texture.createFromPrepared batch loader.Device prepared None
                created <- Some texture
                let meta : TextureMeta =
                    { Width = prepared.Width; Height = prepared.Height; MipLevels = prepared.MipLevels
                      Format = prepared.Format; Revision = prepared.Key.Revision; Bytes = prepared.Bytes
                      Bypass = prepared.Bypass; Roles = [ role ] }
                do Gpu.finishUpload batch
                loader.ProjectTextures.[prepared.Key] <- { Texture = texture; Meta = meta; Refs = 1 }
                loader.ProjectTextureBytes <- loader.ProjectTextureBytes + texture.Bytes
                loader.Version <- loader.Version + 1
                Ok (texture, prepared.Key)
            with ex ->
                do Gpu.abortUpload batch
                match created with
                | Some texture -> Texture.release texture
                | None -> ()
                Error ex.Message
    with ex -> Error ex.Message

let releaseProjectRepresentation (manager: AssetManager) (key: ResidentKey) (role: MaterialRole) : unit =
    if manager.Loader.IsValueCreated then
        let loader = manager.Loader.Value
        match loader.ProjectTextures.TryGetValue key with
        | false, _ -> ()
        | true, entry ->
            entry.Refs <- entry.Refs - 1
            if entry.Refs <= 0 then
                loader.ProjectTextures.Remove key |> ignore
                loader.ProjectTextureBytes <- loader.ProjectTextureBytes - entry.Meta.Bytes
                do Texture.release entry.Texture
            else
                match List.tryFindIndex (fun r -> r = role) entry.Meta.Roles with
                | Some index -> entry.Meta.Roles <- List.removeAt index entry.Meta.Roles
                | None -> ()
            loader.Version <- loader.Version + 1

// Build a runtime PBR material from a parsed glTF material, resolving its texture URIs against
// the glTF file's directory. Returns the material, the resident keys it acquired (in order) and
// the bytes newly made resident, so an eviction can release exactly what a load acquired.
let private resolveMaterial (loader: Loader) (batch: Gpu.UploadBatch) (preparedOf: TextureKey -> MaterialRole -> PreparedTexture) (gltfDir: string) (m: Gltf.Material) (stats: Texture.TextureLoadStats option) : Texture.Material * (ResidentKey * MaterialRole) list * int64 =
    // Track each acquire as it happens so a later failure can undo the partial work; on success the
    // keys/bytes are handed back for the caller's own rollback and eventual release (FR-018).
    let acquired = ResizeArray<ResidentKey * MaterialRole>()
    let mutable added = 0L
    let tex (r: Gltf.TextureRef option) (role: MaterialRole) : Texture.Texture option =
        match r with
        | None -> None
        | Some rr ->

        let path = Path.Combine(gltfDir, rr.Uri)
        let prepared = preparedOf path role
        let t, delta = acquireTexture loader batch prepared role stats
        do acquired.Add (prepared.Key, role)
        added <- added + delta
        Some t

    try
        let albedo = tex m.AlbedoTexture MaterialRole.Albedo
        let albedoAlpha =
            match m.AlbedoTexture with
            | None -> None
            | Some rr -> Some (preparedOf (Path.Combine(gltfDir, rr.Uri)) MaterialRole.Albedo).Alpha
        let normal = tex m.NormalTexture MaterialRole.Normal
        let metallicRoughness = tex m.MetallicRoughnessTexture MaterialRole.MetallicRoughness
        let emissive = tex m.EmissiveTexture MaterialRole.Emissive
        let alphaMode = Texture.effectiveAlphaMode m albedoAlpha
        let material =
            Texture.makeMaterial loader.White m.BaseColor m.Metallic m.Roughness m.Emissive albedo normal metallicRoughness emissive alphaMode m.AlphaCutoff m.DoubleSided
        { material with PaneFinish = m.PaneFinish }, List.ofSeq acquired, added
    with _ ->
        // A missing/corrupt texture partway through, or a failed material build, must not leak the
        // acquires already made: release them (per occurrence, matching the acquires) and reraise.
        for (key, role) in acquired do releaseTexture loader key role |> ignore
        reraise ()

// ── actor asset loading / resolution ──

// Load one actor asset (parse + upload). Raises on a malformed or unsupported asset or a model exceeding
// the GPU bone palette; the caller reports and skips (spec 080, US7). The actor's IQM meshes each name an
// albedo texture (their `Material` string); these become per-submesh PBR materials sharing one combined
// vertex/index buffer. A failure after any resource was acquired releases it before raising, so a skipped
// asset leaves none (F-09).
let private loadActorAsset (loader: Lazy<Loader>) (root: string) (manifest: Manifest) : ActorAsset.ActorAsset =
    let id = manifest.Id
    if String.IsNullOrEmpty manifest.Model then
        failwithf "asset manager: actor asset '%s' has no model path" id

    // Validate the same bytes we decode before acquiring textures or GPU resources.
    let iqmBytes = File.ReadAllBytes(Path.Combine(root, manifest.Model))
    let model = Iqm.decode iqmBytes
    if model.Joints.Length > Gpu.BonesMax then
        failwithf "iqm: model has %d joints, exceeding BonesMax %d" model.Joints.Length Gpu.BonesMax
    let vertexCount = model.Positions.Length / 3
    let embeddedMorphs =
        try ActorAsset.parseEmbeddedMorphs iqmBytes model
        with ex -> failwithf "asset '%s' model '%s': %s" id manifest.Model ex.Message

    let loader' = loader.Value
    let actorDir = Path.GetDirectoryName(Path.Combine(root, manifest.Model))
    // A declared texture root is root-relative, like the model and portrait paths; an absent one keeps
    // the model's own directory as the default (F-04).
    let declaredTextures =
        if String.IsNullOrEmpty manifest.Textures then ""
        else Path.Combine(root, manifest.Textures)
    let textureDir = ActorAsset.textureDirectory actorDir declaredTextures
    let fallback = Texture.defaultMaterial loader'.White (Vector4(0.85f, 0.75f, 0.65f, 1.0f))
    let diagnosticMaterial = Texture.defaultMaterial loader'.White Surface.diagnosticBaseColor
    let actorModel = Actor.createModel model
    let normals = Option.defaultWith (fun () -> Array.zeroCreate<float32> (vertexCount * 3)) model.Normals
    let uvs = Option.defaultWith (fun () -> Array.zeroCreate<float32> (vertexCount * 2)) model.Uvs
    let boneIds = Option.defaultWith (fun () -> Array.zeroCreate<byte> (vertexCount * 4)) model.BlendIndices
    let boneWeights = Option.defaultWith (fun () -> Array.zeroCreate<byte> (vertexCount * 4)) model.BlendWeights

    // ── everything below acquires resources; a failure rolls every acquisition back ──
    let acquiredTextures = ResizeArray<ResidentKey * MaterialRole>()
    let mutable createdMesh : Mesh.Mesh option = None
    let mutable createdMorphBuffer : Gpu.Buffer option = None
    let loadTracked (path: TextureKey) (role: MaterialRole) : Texture.Texture =
        let t, key = loadTexture loader' path role
        do acquiredTextures.Add (key, role)
        t
    try

    let submeshes : Mesh.Submesh array =
        if model.Meshes.Length = 0 then
            [| { FirstIndex = 0
                 IndexCount = model.Triangles.Length
                 Material = fallback
                 IsFace = false } |]
        else

        model.Meshes
        |> Array.map (fun mesh ->
            let albedo =
                if String.IsNullOrEmpty mesh.Material then None
                else Some (loadTracked (Path.Combine(textureDir, mesh.Material)) MaterialRole.Albedo)
            { FirstIndex = mesh.FirstTriangle * 3
              IndexCount = mesh.NumTriangles * 3
              Material = Texture.makeMaterial loader'.White (Vector4(1.0f, 1.0f, 1.0f, 1.0f)) 0.0f 0.8f Vector3.Zero albedo None None None Gltf.Opaque 0.5f false
              IsFace = Mesh.isFaceMeshName mesh.Name })

    // Actor bounds from the model's positions, for the capsule collider.
    if model.Positions.Length = 0 then failwithf "iqm: actor '%s' has no positions" id
    let mutable minV = Vector3(Single.PositiveInfinity, Single.PositiveInfinity, Single.PositiveInfinity)
    let mutable maxV = Vector3(Single.NegativeInfinity, Single.NegativeInfinity, Single.NegativeInfinity)
    for i in 0 .. model.Positions.Length / 3 - 1 do
        let x = model.Positions.[i * 3]
        let y = model.Positions.[i * 3 + 1]
        let z = model.Positions.[i * 3 + 2]
        minV <- Vector3(min minV.X x, min minV.Y y, min minV.Z z)
        maxV <- Vector3(max maxV.X x, max maxV.Y y, max maxV.Z z)
    let actorBounds : Gltf.Bounds = { Min = minV; Max = maxV }

    // The outline's averaged extrusion directions, derived once from the geometry (spec 041).
    let smoothNormals = Iqm.smoothNormals model.Positions normals
    let mesh = Mesh.create loader'.Device model.Positions normals uvs boneIds boneWeights smoothNormals model.Triangles submeshes None
    createdMesh <- Some mesh

    // Morph targets: the embedded IQM payload (spec 109). Uploaded once and shared by every
    // instance of the asset; no sidecar files are read.
    let morphs =
        match embeddedMorphs with
        | None -> None
        | Some embedded ->
        let buffer = Gpu.createStorageBufferSlice loader'.Device iqmBytes embedded.GeometryOffset embedded.GeometryLength None
        createdMorphBuffer <- Some buffer
        let actorMorphs : ActorAsset.ActorMorphs =
            { Names = embedded.Names
              Count = embedded.Count
              Playback = embedded.Playback
              EntryBase = embedded.EntryBase
              Buffer = buffer }
        Some actorMorphs

    // Portraits: a declared set must be complete (a partial set is a broken asset, FR-006);
    // declaring none is legal and simply means the character cannot speak a portrait line.
    // Loaded once through the shared texture cache, so nothing is re-read per line (FR-010).
    let portraits =
        let declared = ActorAsset.portraitValues manifest.Portraits
        let isUnset (_, path: string) = String.IsNullOrEmpty path
        if declared |> List.forall isUnset then None else

        do ActorAsset.requireComplete manifest.Portraits
        let loadPortrait (path: string) = loadTracked (Path.Combine(root, path)) MaterialRole.Portrait
        let loaded : ActorAsset.ActorPortraits =
            { Neutral = loadPortrait manifest.Portraits.Neutral
              Happy = loadPortrait manifest.Portraits.Happy
              Sad = loadPortrait manifest.Portraits.Sad
              Angry = loadPortrait manifest.Portraits.Angry
              Surprised = loadPortrait manifest.Portraits.Surprised }
        Some loaded

    // Sway chains (spec 091): `Sway.resolveAll` holds the policy and words the failures; the actor's
    // id is here, so the reporting is here. A chain that cannot resolve is dropped, never the
    // character (FR-009, FR-012).
    let swayChains =
        let struct (defs, messages) = Sway.resolveAll model manifest.Sway
        for message in messages do
            do Diagnostics.reportf "asset '%s': %s" id message
        defs

    let motionBounds =
        match embeddedMorphs with
        | Some embedded -> ActorBounds.precompute model (Some embedded.VertexMargins)
        | None -> ActorBounds.precompute model None

    { Id = id
      Name = manifest.Name
      ModelPath = manifest.Model
      Bounds = actorBounds
      MotionBounds = motionBounds
      Mesh = mesh
      Model = actorModel
      Morphs = morphs
      Portraits = portraits
      SwayChains = swayChains
      DiagnosticMaterial = diagnosticMaterial }

    with _ ->
        match createdMorphBuffer with
        | Some buffer -> do Gpu.releaseBuffer loader'.Device buffer
        | None -> ()
        match createdMesh with
        | Some mesh -> do Mesh.release mesh
        | None -> ()
        for (key, role) in acquiredTextures do do releaseTexture loader' key role |> ignore
        reraise ()

// Scan the actors directory, loading each asset through `loadActorAsset`; a failure is reported and the asset
// skipped, so one bad file does not deny the rest (spec 080, US7).
let private loadActors (loader: Lazy<Loader>) (root: string) : Dictionary<AssetId, ActorAsset.ActorAsset> =
    let actors = Dictionary<AssetId, ActorAsset.ActorAsset>()
    for manifest in scanDir root "actors" do
        match loadOrReport "asset" manifest.Id (fun () -> loadActorAsset loader root manifest) with
        | Some asset -> actors.[asset.Id] <- asset
        | None -> ()
    actors

// The name index (`specs/074`): each declared `Name` to the actor asset that answers it. Built once, so a
// portrait line's speaker resolves on the per-frame draw path without enumerating. Sorted by `Id`, so a
// name two assets share resolves to the lowest `Id` — deterministic regardless of scan order. Public so
// `Assets.scan` and the headless fixture share one rule.
let indexByName (actors: Dictionary<AssetId, ActorAsset.ActorAsset>) : Dictionary<string, ActorAsset.ActorAsset> =
    let byName = Dictionary<string, ActorAsset.ActorAsset>()
    for asset in actors.Values |> Seq.sortBy (fun a -> a.Id) do
        if not (byName.ContainsKey asset.Name) then byName.[asset.Name] <- asset
    byName

/// The discovered actor names, sorted and de-duplicated — what a speaker chooser offers (`specs/074`).
let actorNames (manager: AssetManager) : string list =
    match manager.ActorNamesCache with
    | Some names -> names
    | None ->

    let names = manager.Actors.Values |> Seq.map (fun a -> a.Name) |> Seq.distinct |> Seq.sort |> List.ofSeq
    manager.ActorNamesCache <- Some names
    names

/// Drop the derived name lists after the dictionaries change. The next accessor rebuilds once.
let invalidateNameCaches (manager: AssetManager) : unit =
    manager.ActorNamesCache <- None
    manager.MusicNamesCache <- None
    manager.SoundAssetsCache <- None

// ── texture report (spec 110 FR-005) ──

let private textureReportPath =
    match Environment.GetEnvironmentVariable "FFS_TEXTURE_REPORT" with
    | null | "" -> None
    | path -> Some path

let private ensureTextureReport (manager: AssetManager) : TextureReport.Row list =
    let version = if manager.Loader.IsValueCreated then manager.Loader.Value.Version else -1
    if manager.ReportVersion <> version || manager.ReportRows.IsNone then
        let rows =
            if not manager.Loader.IsValueCreated then []
            else
                let loader = manager.Loader.Value
                [ for KeyValue(key, entry) in loader.Textures do
                    let row : TextureReport.Row =
                        { Path = key.Path
                          Roles = TextureReport.canonicalRoles entry.Meta.Roles
                          Width = entry.Meta.Width
                          Height = entry.Meta.Height
                          MipLevels = entry.Meta.MipLevels
                          Format = entry.Meta.Format
                          Revision = entry.Meta.Revision
                          Bytes = entry.Meta.Bytes
                          Bypass = entry.Meta.Bypass }
                    yield row ]
                |> TextureReport.sort
        let total = rows |> List.fold (fun acc (row: TextureReport.Row) -> acc + row.Bytes) 0L
        manager.ReportRows <- Some rows
        manager.ReportLines <- Some (TextureReport.formatLines rows |> List.toArray)
        manager.ReportTotal <- Some (sprintf "Total resident texture bytes: %d" total)
        manager.ReportVersion <- version
        manager.ReportGeneration <- manager.ReportGeneration + 1
    match manager.ReportRows with
    | Some rows -> rows
    | None -> []

/// The sorted resident-texture report rows (one row per distinct resident representation).
let textureReport (manager: AssetManager) : TextureReport.Row list =
    ensureTextureReport manager

/// The cached formatted lines the editor's Texture report section draws.
let textureReportLines (manager: AssetManager) : string array =
    ignore (ensureTextureReport manager)
    match manager.ReportLines with
    | Some lines -> lines
    | None -> [||]

/// The cached total-bytes line the editor's Texture report section draws.
let textureReportTotal (manager: AssetManager) : string =
    ignore (ensureTextureReport manager)
    match manager.ReportTotal with
    | Some total -> total
    | None -> ""

let private writeReportRows (manager: AssetManager) (path: string) : bool =
    try
        let rows = ensureTextureReport manager
        File.WriteAllText(path, TextureReport.formatTsv rows)
        true
    with error ->
        Diagnostics.reportf "texture report: %s" error.Message
        false

/// Write the machine-readable TSV dump to an explicit path.
let writeTextureReport (manager: AssetManager) (path: string) : unit =
    ignore (writeReportRows manager path)

/// Flush the TSV dump when `FFS_TEXTURE_REPORT` names a path, only if the resident table changed
/// since the last flush (spec 110 contracts/texture-report.md).
let flushTextureReport (manager: AssetManager) : unit =
    match textureReportPath with
    | Some path ->
        ignore (ensureTextureReport manager)
        if manager.ReportGeneration <> manager.ReportWrittenGeneration && writeReportRows manager path then
            manager.ReportWrittenGeneration <- manager.ReportGeneration
    | None -> ()

// ── static (environment/prop) asset loading ──

// Bounds over a contiguous submesh range (one part's geometry).
let private submeshRangeBounds (submeshes: Gltf.Submesh array) (first: int) (count: int) : Gltf.Bounds =
    let mutable minV = Vector3(Single.PositiveInfinity, Single.PositiveInfinity, Single.PositiveInfinity)
    let mutable maxV = Vector3(Single.NegativeInfinity, Single.NegativeInfinity, Single.NegativeInfinity)
    for i in first .. first + count - 1 do
        let positions = submeshes.[i].Positions
        for v in 0 .. positions.Length / 3 - 1 do
            let x = positions.[v * 3]
            let y = positions.[v * 3 + 1]
            let z = positions.[v * 3 + 2]
            minV <- Vector3(min minV.X x, min minV.Y y, min minV.Z z)
            maxV <- Vector3(max maxV.X x, max maxV.Y y, max maxV.Z z)
    { Min = minV; Max = maxV }

// The prepared texture for a material path and role: the payload's prepared value, or a loud
// failure if the worker did not produce it (a bug, since `decodeEnvironment` prepares every use
// any material references).
let private preparedProvider (payload: DecodedEnvironment) (path: TextureKey) (role: MaterialRole) : PreparedTexture =
    let useKey = { Path = path; Interpretation = interpretationOf role }
    match payload.Textures.TryGetValue useKey with
    | true, prepared -> prepared
    | false, _ -> failwithf "environment '%s': prepared texture for '%s' (%A) is missing" payload.AssetId path role

// Resolve the material at `index` once per cursor (`MaterialCache`), so a material shared by several
// submeshes is resolved — and its textures acquired — once (spec 050 FR-018).
let private materialFor (loader: Loader) (cursor: PendingUpload) (batch: Gpu.UploadBatch) (preparedOf: TextureKey -> MaterialRole -> PreparedTexture) (gltfDir: string) (index: int) (stats: Texture.TextureLoadStats option) : Texture.Material * (ResidentKey * MaterialRole) list * int64 =
    match cursor.MaterialCache.TryGetValue index with
    | true, (material, _, _) -> material, [], 0L
    | false, _ ->
    let material, keys, added =
        if index < 0 || index >= cursor.Payload.Model.Materials.Length then loader.DefaultMaterial, [], 0L
        else resolveMaterial loader batch preparedOf gltfDir cursor.Payload.Model.Materials.[index] stats
    cursor.MaterialCache.[index] <- (material, keys, added)
    material, keys, added

// Advance a cursor: build the GPU mesh for the next submesh and resolve its material, until the
// whole asset is built or the deadline passes. Returns the loaded unit when complete (`finishUpload`
// has then run), else None so the caller keeps the cursor for the next frame.
let private advanceCursor (loader: Loader) (device: Gpu.Device) (cursor: PendingUpload) (includeParts: bool) (deadline: int64) : EnvironmentLoaded option =
    let model = cursor.Payload.Model
    let gltfDir = Path.GetDirectoryName cursor.ModelPath
    let preparedOf = preparedProvider cursor.Payload
    let batch =
        match cursor.Batch with
        | Some b -> b
        | None ->
        let b = Gpu.beginUpload device (Some cursor.Timing.Upload)
        cursor.Batch <- Some b
        b
    while cursor.NextSubmesh < model.Submeshes.Length && Stopwatch.GetTimestamp() < deadline do
        let s = model.Submeshes.[cursor.NextSubmesh]
        let mesh = StaticMesh.create batch device s.Positions s.Normals s.Uvs s.Indices
        do cursor.Created.Add mesh
        let vertexCount = s.Positions.Length / 3
        // The unit's bytes: the retained geometry (RAM) plus the uploaded buffers (VRAM).
        let cpuBytes = int64 (s.Positions.Length + s.Normals.Length + s.Uvs.Length + s.Indices.Length) * 4L
        let gpuBytes = int64 (vertexCount * 32) + int64 (s.Indices.Length * 4)
        cursor.SubmeshBytes <- cursor.SubmeshBytes + cpuBytes + gpuBytes
        let material, ks, added = materialFor loader cursor batch preparedOf gltfDir s.Material (Some cursor.Timing.Texture)
        cursor.TextureAdded <- cursor.TextureAdded + added
        for k in ks do cursor.Keys.Add k
        do cursor.Submeshes.Add
            { LoadedSubmesh.Positions = s.Positions
              Normals = s.Normals
              Uvs = s.Uvs
              Indices = s.Indices
              MaterialIndex = s.Material
              Mesh = mesh
              Material = material
              Bounds = Gltf.boundsOfPositions s.Positions }
        cursor.NextSubmesh <- cursor.NextSubmesh + 1
    if cursor.NextSubmesh < model.Submeshes.Length then None else

    let parts =
        if not includeParts then Array.empty else
        model.Parts
        |> Array.map (fun p ->
            { EnvironmentPart.Name = p.Name
              HierarchyPath = p.HierarchyPath
              World = p.World
              Bounds = submeshRangeBounds model.Submeshes p.SubmeshIndex p.SubmeshCount
              SubmeshIndex = p.SubmeshIndex
              SubmeshCount = p.SubmeshCount })
    Gpu.finishUpload batch
    Some
        { EnvironmentLoaded.Submeshes = cursor.Submeshes.ToArray()
          Parts = parts
          Bounds = model.Bounds
          Materials = model.Materials
          SubmeshBytes = cursor.SubmeshBytes
          TextureKeys = cursor.Keys.ToArray()
          Revision = EnvironmentAsset.newRevision () }

let private newCursor (assetId: AssetId) (modelPath: ModelPath) (payload: DecodedEnvironment) : PendingUpload =
    { AssetId = assetId
      ModelPath = modelPath
      Payload = payload
      Timing = { Upload = Gpu.createUploadStats (); Texture = Texture.createLoadStats () }
      Batch = None
      Created = ResizeArray()
      Keys = ResizeArray()
      MaterialCache = Dictionary()
      Submeshes = ResizeArray()
      NextSubmesh = 0
      SubmeshBytes = 0L
      TextureAdded = 0L }

// The per-asset load line (opt-in via `FFS_LOAD_TIMING=1`): the worker's queue-wait/parse/decode and
// the render-side creation/staging/copy/submit. The GPU figures come from this cursor's own timing
// object (spec 105), so one load's figures cannot carry into another.
let private printLoad (timing: LoadTiming) (name: string) (payload: DecodedEnvironment) : unit =
    if loadTiming then
        let ms (t: int64) = float t / float Stopwatch.Frequency * 1000.0
        let t = timing.Texture
        let g = timing.Upload
        do printfn "load %-12s | queue-wait %6.1f | parse %6.1f | decode %7.1f | tex-create %6.1fms x%d | stage %6.1fms x%d | memcpy %6.1fms x%d | submit %6.1fms x%d"
            name (ms payload.QueueNs) (ms payload.ParseNs) (ms payload.DecodeNs)
            (ms t.CreateNs) t.Creates (ms g.StageNs) g.StageBuffers (ms g.MemcpyNs) g.Copies (ms g.SubmitNs) g.Submissions

// Roll a cursor back: abort its batch and release everything it made. Used on failure and on a drop.
let private releaseCursor (loader: Loader) (cursor: PendingUpload) : unit =
    match cursor.Batch with
    | Some batch -> do Gpu.abortUpload batch
    | None -> ()
    cursor.Batch <- None
    for mesh in cursor.Created do StaticMesh.release mesh
    for (key, role) in cursor.Keys do releaseTexture loader key role |> ignore
    do cursor.Created.Clear()
    do cursor.Keys.Clear()

// The eager (props/actors) build: decode on the render thread and advance the cursor to completion.
// A failure part-way rolls the cursor back before raising, so a skipped asset leaves no mesh, texture
// or staging buffer behind (F-09).
let private buildSync (loader: Loader) (device: Gpu.Device) (modelPath: ModelPath) (includeParts: bool) : EnvironmentLoaded * int64 =
    match AssetLoad.decodeEnvironment "" modelPath with
    | LoadFailed (_, msg) -> failwithf "asset '%s': %s" modelPath msg
    | Decoded payload ->
    let cursor = newCursor "" modelPath payload
    try

    match advanceCursor loader device cursor includeParts Int64.MaxValue with
    | None -> failwithf "asset '%s': the build did not complete" modelPath
    | Some loaded ->
    do printLoad cursor.Timing (Path.GetFileNameWithoutExtension modelPath) payload
    loaded, cursor.TextureAdded

    with _ ->
        do releaseCursor loader cursor
        reraise ()


// The ids evictable this pass, in eviction order: the LRU order walked from the tail with the
// protected ids removed. Pure, so the policy (tail-first, the environment in use exempt) is
// asserted headlessly; the caller releases them and stops at the budget on the actual freed bytes.
let evictionCandidates (order: AssetId list) (protectedIds: AssetId list) : AssetId list =
    [ for id in List.rev order do
        if not (List.contains id protectedIds) then yield id ]

// A fresh, unloaded environment asset: manifest metadata only, so startup reads no model file.
let private metadataOnly (id: string) (name: string) (modelPath: string) (localBounds: Gltf.Bounds option) : EnvironmentAsset.EnvironmentAsset =
    { Id = id
      Name = name
      ModelPath = modelPath
      Orientation = Quaternion.Identity
      LocalBounds = localBounds
      Residency = NotLoaded }

// ── residency ──

// Unload an asset: release its meshes and acquired textures (freeing each texture at refcount
// zero), subtract its bytes and drop the whole unit (its geometry becomes collectable), then
// remove it from the cache. A not-loaded asset is a no-op.
let releaseEnvironment (manager: AssetManager) (assetId: AssetId) : unit =
    let asset = manager.Environments.[assetId]
    match asset.Residency with
    | NotLoaded | Loading | Failed _ -> ()
    | Resident loaded ->

    for sub in loaded.Submeshes do StaticMesh.release sub.Mesh
    let mutable freed = 0L
    for (key, role) in loaded.TextureKeys do freed <- freed + releaseTexture manager.Loader.Value key role
    manager.ResidentBytes <- manager.ResidentBytes - loaded.SubmeshBytes - freed
    asset.Residency <- NotLoaded
    do Lru.remove manager.Cache assetId


let private ensurePool (manager: AssetManager) : LoadPool =
    match manager.Pool with
    | Some pool -> pool
    | None ->
    let pool = AssetLoad.createPool AssetLoad.loadWorkers AssetLoad.LoadQueueCapacity AssetLoad.decodeEnvironment
    do AssetLoad.setPinned pool.Queue (manager.PinnedIds |> Seq.toList)
    manager.Pool <- Some pool
    pool

// Request that an environment become resident. De-duplicated and bounded; returns immediately — never
// loads on the calling thread (FR-001/FR-004). The pin set is owned by the gameplay layer
// (`setPinned`, narrowed to the active environment every frame), so a request never adds to it.
let requestEnvironment (manager: AssetManager) (assetId: AssetId) : unit =
    let asset = manager.Environments.[assetId]
    match asset.Residency with
    | Resident _ -> Lru.touch manager.Cache assetId
    | _ ->
    let pool = ensurePool manager
    let dropped = AssetLoad.request pool.Queue assetId asset.ModelPath
    asset.Residency <- Loading
    // A dropped request may never start (or its payload is discarded); its residency must not stay
    // `Loading` (VR-011).
    for droppedId in dropped do
        match manager.Environments.TryGetValue droppedId with
        | true, a when a.Residency = Loading -> a.Residency <- NotLoaded
        | _ -> ()

// Replace the pin set (the durable home is the manager; the pool mirrors it). An unchanged set is a
// no-op, so the per-update caller neither allocates nor takes the pool's lock (F-15).
let setPinned (manager: AssetManager) (pinnedIds: AssetId list) : unit =
    let unchanged =
        manager.PinnedIds.Count = List.length pinnedIds
        && List.forall (fun id -> manager.PinnedIds.Contains id) pinnedIds
    if unchanged then () else

    do manager.PinnedIds.Clear()
    for p in pinnedIds do manager.PinnedIds.Add p |> ignore
    match manager.Pool with
    | None -> ()
    | Some pool ->
    do AssetLoad.setPinned pool.Queue pinnedIds


// Install a completed build: mark it resident, account its bytes, touch the LRU, leave the pending
// set, then evict LRU tails over budget using the bytes each release actually frees.
let private settle (manager: AssetManager) (pool: LoadPool) (assetId: AssetId) (loaded: EnvironmentLoaded) (textureAdded: int64) : unit =
    let asset = manager.Environments.[assetId]
    asset.Residency <- Resident loaded
    manager.ResidentBytes <- manager.ResidentBytes + loaded.SubmeshBytes + textureAdded
    do Lru.touch manager.Cache assetId
    do AssetLoad.endUpload pool.Queue assetId
    do AssetLoad.makeResident pool.Queue assetId
    do manager.Uploads.Remove assetId |> ignore
    do AssetLoad.releaseSlot pool   // the cursor is done: its payload is now resident
    let pins = manager.PinnedIds |> Seq.toList
    for victim in evictionCandidates (Lru.keys manager.Cache) pins do
        if manager.ResidentBytes > EnvironmentBudgetBytes then releaseEnvironment manager victim

let private resetIfLoading (manager: AssetManager) (assetId: AssetId) : unit =
    match manager.Environments.TryGetValue assetId with
    | true, asset when asset.Residency = Loading -> asset.Residency <- NotLoaded
    | _ -> ()

let private failAsset (manager: AssetManager) (assetId: AssetId) (message: string) : unit =
    match manager.Environments.TryGetValue assetId with
    | true, asset -> asset.Residency <- Failed message
    | false, _ -> ()

// Render thread, once per frame. Drain decoded payloads, advance the in-progress builds within the
// budget (sequentially), and settle what lands. Discards payloads for assets no longer wanted.
let pump (manager: AssetManager) (budgetMs: float) : unit =
    let finish () =
        flushTextureReport manager
    match manager.Pool with
    | None -> finish ()
    | Some pool ->

    let mutable draining = true
    while draining do
        match AssetLoad.tryTakeReady pool with
        | None -> draining <- false
        | Some outcome ->
        match outcome with
        | LoadFailed (assetId, message) ->
            if AssetLoad.isPending pool.Queue assetId then
                do Diagnostics.reportf "environment load failed: %s: %s" assetId message
                do failAsset manager assetId message
            // The claim is released here (the id leaves the wanted set whether it failed or was
            // dropped). `makeResident` clears the claim, `Pending` and `Uploading`.
            do AssetLoad.makeResident pool.Queue assetId
            do AssetLoad.releaseSlot pool   // the decode's slot is no longer needed

        | Decoded payload ->

        if AssetLoad.isPending pool.Queue payload.AssetId then
            if manager.Uploads.ContainsKey payload.AssetId then
                // Defensive: a second payload for an id already uploading. The claim is held
                // from claim until resident, so this cannot normally happen; discard it rather
                // than overwrite (and leak) the cursor in progress.
                do Diagnostics.reportf "environment load: duplicate payload for '%s' discarded" payload.AssetId
                do AssetLoad.releaseSlot pool
            else
                // The payload becomes a cursor, which holds its slot until it settles; the
                // claim is held through the upload, so this id is never decoded a second time.
                manager.Uploads.[payload.AssetId] <- newCursor payload.AssetId manager.Environments.[payload.AssetId].ModelPath payload
        else
            // No longer wanted: discard the decoded payload, release the claim and the slot.
            do resetIfLoading manager payload.AssetId
            do AssetLoad.makeResident pool.Queue payload.AssetId
            do AssetLoad.releaseSlot pool

    if manager.Uploads.Count > 0 then
        let deadline = Stopwatch.GetTimestamp() + int64 (budgetMs / 1000.0 * float Stopwatch.Frequency)
        // Advance any cursor already holding a batch first, so one staging buffer at a time is
        // enforced regardless of dictionary enumeration order (VR-008).
        let ids =
            manager.Uploads
            |> Seq.map (fun kv -> kv.Key, (match kv.Value.Batch with Some _ -> 0 | None -> 1))
            |> Seq.sortBy snd
            |> Seq.map fst
            |> Seq.toArray
        for assetId in ids do
            if manager.Uploads.ContainsKey assetId then
                if not (AssetLoad.isPending pool.Queue assetId) then
                    // Dropped while queued/decoding: discard the cursor, releasing what it made.
                    do releaseCursor manager.Loader.Value manager.Uploads.[assetId]
                    do manager.Uploads.Remove assetId |> ignore
                    do AssetLoad.makeResident pool.Queue assetId
                    do AssetLoad.releaseSlot pool
                    do resetIfLoading manager assetId
                elif Stopwatch.GetTimestamp() < deadline then
                    do AssetLoad.beginUpload pool.Queue assetId
                    let cursor = manager.Uploads.[assetId]
                    try
                        match advanceCursor manager.Loader.Value manager.Device cursor true deadline with
                        | None -> ()
                        | Some loaded ->
                        do settle manager pool assetId loaded cursor.TextureAdded
                        do printLoad cursor.Timing (Path.GetFileNameWithoutExtension cursor.ModelPath) cursor.Payload

                    with e ->
                        do releaseCursor manager.Loader.Value cursor
                        do manager.Uploads.Remove assetId |> ignore
                        do AssetLoad.makeResident pool.Queue assetId
                        do AssetLoad.releaseSlot pool
                        do failAsset manager assetId e.Message
    finish ()

let isEnvironmentResident (manager: AssetManager) (assetId: AssetId) : bool =
    let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
    if manager.Environments.TryGetValue(assetId, &asset) then EnvironmentAsset.isResident asset
    else false

// The readout predicates (FR-007/FR-008). Allocation-free: they read `Residency` only.
let isLoading (manager: AssetManager) (assetId: AssetId) : bool =
    let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
    if manager.Environments.TryGetValue(assetId, &asset) then
        match asset.Residency with Loading -> true | _ -> false
    else false

let hasFailed (manager: AssetManager) (assetId: AssetId) : bool =
    let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
    if manager.Environments.TryGetValue(assetId, &asset) then
        match asset.Residency with Failed _ -> true | _ -> false
    else false

/// The failure reason for a failed environment asset, if any (spec 114 FR-012).
let environmentFailure (manager: AssetManager) (assetId: AssetId) : string option =
    let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
    if manager.Environments.TryGetValue(assetId, &asset) then
        match asset.Residency with
        | Failed message -> Some message
        | _ -> None
    else None

/// Evict non-pinned LRU residents while over the environment budget. Used when the active
/// protection set narrows or ends; pinned sources are never victims.
let evictOverBudget (manager: AssetManager) : unit =
    let pins = manager.PinnedIds |> Seq.toList
    for victim in evictionCandidates (Lru.keys manager.Cache) pins do
        if manager.ResidentBytes > EnvironmentBudgetBytes then releaseEnvironment manager victim

// ── audio (spec 086) ──

// The opt-in per-asset line (`FFS_AUDIO_DEBUG=1`), mirroring `FFS_LOAD_TIMING` (spec 053).
let private audioDebug =
    match Environment.GetEnvironmentVariable "FFS_AUDIO_DEBUG" with
    | null -> false
    | v -> v <> "" && v <> "0"

let private audioManifestPaths (root: string) : string array =
    let dir = Path.Combine(root, "audio")
    if not (Directory.Exists dir) then Array.empty
    else Directory.EnumerateFiles(dir, "*.manifest", SearchOption.AllDirectories) |> Seq.toArray

// Load or probe one audio asset from its manifest. A malformed manifest, a missing source file or an
// unknown class is an **authoring error** and raises, so the caller reports and skips (the asset is
// not added). A source that cannot be decoded is a runtime failure: it is caught here, reported, and
// the asset is built `Failed` so it still appears (FR-008).
let private loadAudioAsset (audio: Audio.Context) (root: string) (manifestPath: string) : AudioAsset.AudioAsset =
    let stem = Path.GetFileNameWithoutExtension manifestPath
    let manifest = File.ReadAllText manifestPath |> scvalue<AudioAsset.Manifest>
    let id = if String.IsNullOrEmpty manifest.Id then stem else manifest.Id
    let name = if String.IsNullOrEmpty manifest.Name then id else manifest.Name
    if String.IsNullOrEmpty manifest.File then
        failwithf "audio asset '%s' names no source file" id
    let classOf =
        match manifest.Kind with
        | "Music" -> AudioAsset.Music
        | "Sound" -> AudioAsset.Sound
        | other -> failwithf "audio asset '%s' has an invalid class '%s' (expected Music or Sound)" id other
    let sourcePath = Path.GetFullPath(Path.Combine(root, manifest.File))
    let residency =
        try
            match classOf with
            | AudioAsset.Sound -> AudioAsset.Resident (audio.LoadSound sourcePath)
            | AudioAsset.Music ->
                do audio.Probe sourcePath
                AudioAsset.Reference
        with e ->
            do Diagnostics.reportf "audio asset '%s': %s" id e.Message
            AudioAsset.Failed e.Message
    { Id = id; Name = name; Path = sourcePath; Class = classOf; Residency = residency }

// One opt-in line per audio asset: id, class, resulting residency.
let private reportAudio (asset: AudioAsset.AudioAsset) : unit =
    let classText = match asset.Class with AudioAsset.Music -> "Music" | AudioAsset.Sound -> "Sound"
    let residencyText =
        match asset.Residency with
        | AudioAsset.Resident _ -> "resident"
        | AudioAsset.Reference -> "reference"
        | AudioAsset.Failed message -> "failed: " + message
    do printfn "audio %-14s | %-5s | %s" asset.Id classText residencyText

// ── audio readouts (spec 086) ──

/// The audio asset for an id (asserts presence).
let audioAsset (manager: AssetManager) (assetId: AssetId) : AudioAsset.AudioAsset =
    manager.AudioAssets.[assetId]

/// Whether the asset's sound is decoded into memory (`Resident`). Absent ids are false.
let isAudioResident (manager: AssetManager) (assetId: AssetId) : bool =
    match manager.AudioAssets.TryGetValue assetId with
    | true, asset -> AudioAsset.isResident asset
    | false, _ -> false

/// Whether the asset's load/probe failed.
let hasAudioFailed (manager: AssetManager) (assetId: AssetId) : bool =
    match manager.AudioAssets.TryGetValue assetId with
    | true, asset -> (match asset.Residency with AudioAsset.Failed _ -> true | _ -> false)
    | false, _ -> false

/// The discovered music assets' ids, sorted — the song panel's picker (spec 087): `Kind = Music`
/// (spec 086). A failed music asset is still listed: it is a row the author may fix later.
let musicNames (manager: AssetManager) : string list =
    match manager.MusicNamesCache with
    | Some names -> names
    | None ->

    let names =
        [ for KeyValue (id, asset) in manager.AudioAssets do if asset.Class = AudioAsset.Music then id ]
        |> List.sort
    manager.MusicNamesCache <- Some names
    names

/// The discovered sound assets (spec 089), sorted by name — the sound panel's rows: `Kind = Sound`
/// (spec 086). Each carries its id (to play), its name (to show) and its residency (resident =
/// playable, failed = listed and marked). A failed sound is still listed: it is a row the author may
/// fix later.
let soundAssets (manager: AssetManager) : AudioAsset.AudioAsset list =
    match manager.SoundAssetsCache with
    | Some assets -> assets
    | None ->

    let assets =
        [ for KeyValue (_, asset) in manager.AudioAssets do if asset.Class = AudioAsset.Sound then asset ]
        |> List.sortBy (fun asset -> asset.Name)
    manager.SoundAssetsCache <- Some assets
    assets

// Scan all asset kinds into the manager. Actors and props load eagerly; environments are recorded
// from their manifests only, their models loaded on request (spec 053); audio loads eagerly (sounds
// into memory, music as a probed reference, spec 086).
let scan (root: string) (device: Gpu.Device) (audio: Audio.Context) : AssetManager =
    let loader = lazy (createLoader device)

    let props = Dictionary<AssetId, EnvironmentAsset.EnvironmentAsset>()
    for manifest in scanDir root "props" do
        let loaded =
            loadOrReport "asset" manifest.Id (fun () ->
                if String.IsNullOrEmpty manifest.Model then
                    failwithf "asset manager: prop asset '%s' has no model path" manifest.Id
                let asset = metadataOnly manifest.Id manifest.Name (Path.Combine(root, manifest.Model)) None
                let loaded, _ = buildSync loader.Value device asset.ModelPath false
                asset.Residency <- Resident loaded
                asset)
        match loaded with
        | Some asset -> props.[asset.Id] <- asset
        | None -> ()

    let environments = Dictionary<AssetId, EnvironmentAsset.EnvironmentAsset>()
    for manifest in scanDir root "environments" do
        let loaded =
            loadOrReport "asset" manifest.Id (fun () ->
                if String.IsNullOrEmpty manifest.Model then
                    failwithf "asset manager: environment asset '%s' has no model path" manifest.Id
                let modelPath = Path.Combine(root, manifest.Model)
                let asset = metadataOnly manifest.Id manifest.Name modelPath None
                try
                    { asset with LocalBounds = Some (Gltf.loadBounds modelPath) }
                with e ->
                    do Diagnostics.reportf "asset '%s': %s" manifest.Id e.Message
                    { asset with Residency = Failed e.Message })
        match loaded with
        | Some asset -> environments.[asset.Id] <- asset
        | None -> ()

    let actors = loadActors loader root
    let actorsByName = indexByName actors

    // Audio (spec 086): sounds decode into memory, music is probed and kept as a path. A malformed
    // manifest or an authoring error is reported and skipped; a decode failure marks the asset failed.
    let audioAssets = Dictionary<AssetId, AudioAsset.AudioAsset>()
    for manifestPath in audioManifestPaths root do
        let name = Path.GetFileNameWithoutExtension manifestPath
        match loadOrReport "audio asset" name (fun () -> loadAudioAsset audio root manifestPath) with
        | Some asset ->
            audioAssets.[asset.Id] <- asset
            if audioDebug then do reportAudio asset
        | None -> ()

    let manager =
        { Device = device
          Root = root
          Skies = discoverSkies root
          SkyPreparations = Dictionary()
          Actors = actors
          ActorsByName = actorsByName
          Props = props
          Environments = environments
          AudioAssets = audioAssets
          Audio = audio
          Loader = loader
          Cache = Lru.create ()
          ResidentBytes = 0L
          Pool = None
          Uploads = Dictionary<AssetId, PendingUpload>()
          PinnedIds = HashSet<AssetId>()
          ActorNamesCache = None
          MusicNamesCache = None
          SoundAssetsCache = None
          ReportRows = None
          ReportLines = None
          ReportTotal = None
          ReportVersion = -1
          ReportGeneration = 0
          ReportWrittenGeneration = -1 }
    flushTextureReport manager
    manager

// Release the GPU resources the manager loaded. The pool is stopped first (FR-011), so no worker is
// live while the device is torn down; an in-flight cursor is rolled back with the rest.
let release (manager: AssetManager) : unit =
    match manager.Pool with
    | Some pool ->
        do AssetLoad.stopPool pool
        manager.Pool <- None
    | None -> ()
    for KeyValue (_, cursor) in manager.Uploads do releaseCursor manager.Loader.Value cursor
    do manager.Uploads.Clear()
    do manager.SkyPreparations.Clear()
    do invalidateNameCaches manager

    let releaseAsset (asset: EnvironmentAsset.EnvironmentAsset) : unit =
        match asset.Residency with
        | Resident loaded ->
            for sub in loaded.Submeshes do StaticMesh.release sub.Mesh
            asset.Residency <- NotLoaded
        | NotLoaded | Loading | Failed _ -> ()

    for KeyValue (_, asset) in manager.Environments do releaseAsset asset
    for KeyValue (_, asset) in manager.Props do releaseAsset asset
    // The loader is created on first use; a manager that never loaded a texture has none to free.
    if manager.Loader.IsValueCreated then
        for KeyValue (_, entry) in manager.Loader.Value.Textures do Texture.release entry.Texture
        do manager.Loader.Value.Textures.Clear()
        for KeyValue (_, entry) in manager.Loader.Value.ProjectTextures do Texture.release entry.Texture
        do manager.Loader.Value.ProjectTextures.Clear()
        manager.Loader.Value.ProjectTextureBytes <- 0L
        manager.Loader.Value.ResidentTextureBytes <- 0L
        do Texture.release manager.Loader.Value.White
    for KeyValue (_, actor) in manager.Actors do
        do Mesh.release actor.Mesh
        match actor.Morphs with
        | None -> ()
        | Some morphs ->
        do Gpu.releaseBuffer actor.Mesh.Device morphs.Buffer

    // Audio (spec 086): free every resident sound before releasing the mixer it belongs to (FR-010).
    for KeyValue (_, asset) in manager.AudioAssets do
        match asset.Residency with
        | AudioAsset.Resident handle -> manager.Audio.FreeSound handle
        | AudioAsset.Reference | AudioAsset.Failed _ -> ()
    do manager.AudioAssets.Clear()
    do Audio.release manager.Audio

// Create the per-instance renderer for an actor asset id (the asset is already loaded at
// startup).
let createActorRender (manager: AssetManager) (assetId: AssetId) : ActorRender.ActorRender =
    let asset = manager.Actors.[assetId]
    ActorRender.create manager.Device asset

// Create the per-instance renderer for a placed prop asset id (already loaded): the whole model,
// identity orientation.
let createPropRender (manager: AssetManager) (assetId: AssetId) : EnvironmentRender.EnvironmentRender =
    let asset = manager.Props.[assetId]
    EnvironmentRender.create asset Quaternion.Identity 0 (EnvironmentAsset.submeshes asset).Length (EnvironmentAsset.bounds asset)

// Create the per-instance renderer for one environment part: the part's submesh range, with the
// environment's authored orientation and the matching part's local bounds.
let createPartRender (manager: AssetManager) (environmentAssetId: AssetId) (submeshIndex: int) (submeshCount: int) : EnvironmentRender.EnvironmentRender =
    let asset = manager.Environments.[environmentAssetId]
    let part =
        EnvironmentAsset.parts asset
        |> Array.tryFind (fun p -> p.SubmeshIndex = submeshIndex && p.SubmeshCount = submeshCount)
    match part with
    | None -> failwithf "environment part: asset '%s' has no part for submeshes %d..%d" environmentAssetId submeshIndex (submeshIndex + submeshCount - 1)
    | Some p -> EnvironmentRender.create asset asset.Orientation submeshIndex submeshCount p.Bounds
