module PanoramicSkydomeTests

// Headless verification for panoramic skydomes (spec 112, FR-011): discovery/resolution,
// exact-2:1 validation through a decoder seam, shared residency/release and zone reconciliation.
// No GPU device is required: the derived texture cache is seeded and the loader is given a fake
// resident entry, so preparation hits the cache and acquisition reuses the entry without creating
// a GPU texture.

open System
open System.Collections.Generic
open System.IO
open System.Numerics
open Xunit
open Prime
open Cue
open ScenarioRegistry
open ScenarioZone
open TestSupport
open TextureCompression

// Pre-feature DTOs without the new sky fields, proving a legacy project decodes by the
// `Enabled` flag (spec 112 FR-001). Kept in a nested module so its labels do not collide.
module LegacySkyDtos =
    [<SymbolicExpansion>]
    type SkydomeDto = { Enabled : bool; Zenith : Project.Vec3Dto; Horizon : Project.Vec3Dto }

    [<SymbolicExpansion>]
    type TemplateDto =
        { AssetId : string
          Base : Project.EntityDto
          Orientation : Project.QuatDto
          Light : Project.LightDto
          Skydome : SkydomeDto
          Parts : Project.PropDto array
          Props : Project.PropDto array }

    [<SymbolicExpansion>]
    type StagingDto =
        { Environment : TemplateDto option
          Light : Project.LightDto
          Skydome : SkydomeDto
          Props : Project.PropDto array }

    [<SymbolicExpansion>]
    type ZoneDto =
        { Staging : StagingDto
          Actors : Project.ActorDto array
          Waypoints : Project.WaypointDto array
          Triggers : Project.TriggerDto array }

    [<SymbolicExpansion>]
    type ContentsDto = { Zones : Map<string, ZoneDto>; Cue : Cue.Cue }

    [<SymbolicExpansion>]
    type EntryDto = { Name : string; Contents : ContentsDto option }

    [<SymbolicExpansion>]
    type ProjectDto = { Version : int; Scenarios : EntryDto array }

// ── helpers ──

let private loaderWith (items: (ResidentKey * Assets.TextureEntry) list) : Assets.Loader =
    let textures = Dictionary<ResidentKey, Assets.TextureEntry>()
    for (key, entry) in items do textures.[key] <- entry
    { Device = IntPtr.Zero
      White = Unchecked.defaultof<Texture.Texture>
      DefaultMaterial = Unchecked.defaultof<Texture.Material>
      Textures = textures
      ResidentTextureBytes = items |> List.sumBy (fun (_, entry) -> entry.Meta.Bytes)
      Version = 0 }

let private cacheEntry (prepared: PreparedTexture) (refs: int) : Assets.TextureEntry =
    { Texture = Unchecked.defaultof<Texture.Texture>
      Meta =
        { Width = prepared.Width
          Height = prepared.Height
          MipLevels = prepared.MipLevels
          Format = prepared.Format
          Revision = prepared.Key.Revision
          Bytes = prepared.Bytes
          Bypass = prepared.Bypass
          Roles = List.replicate refs MaterialRole.Sky }
      Refs = refs }

let private managerWith (root: string) (loader: Assets.Loader) : Assets.AssetManager =
    let baseManager = TestSupport.manager IntPtr.Zero (Dictionary()) (Dictionary()) (Dictionary())
    let lazyLoader = lazy loader
    let forced = lazyLoader.Value
    ignore forced
    { baseManager with Root = root; Skies = Assets.discoverSkies root; Loader = lazyLoader }

let private seedSky (root: string) (cacheDir: string) (reference: string) (width: int) (height: int) : ResidentKey * PreparedTexture =
    let source = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar))
    Directory.CreateDirectory(Path.GetDirectoryName source) |> ignore
    File.WriteAllBytes(source, [| 1uy; 2uy; 3uy; 4uy |])
    let path = Path.GetFullPath source
    let revision = revisionOfFile path
    let key : ResidentKey = { Path = path; Revision = revision; Interpretation = Display }
    let prepared = preparePixels key width height (Array.zeroCreate<byte> (width * height * 4))
    do storeCache cacheDir prepared
    key, prepared

let private withTextureCache (cacheDir: string) (run: unit -> 'T) : 'T =
    let previous = Environment.GetEnvironmentVariable "FFS_TEXTURE_CACHE"
    Environment.SetEnvironmentVariable("FFS_TEXTURE_CACHE", cacheDir)
    try run ()
    finally Environment.SetEnvironmentVariable("FFS_TEXTURE_CACHE", previous)

/// Finish the render-thread side of a queued sky preparation once its background preparation lands.
let private finishSky (zoneName: string) (zone: Zone.Zone) (manager: Assets.AssetManager) (reference: string) : unit =
    do Assets.awaitSky manager reference
    do Zone.reconcileSky zoneName zone manager

/// Reconcile a sky reference to its terminal state: queue preparation, await it, and upload it.
let private reconcileSkyNow (zoneName: string) (zone: Zone.Zone) (manager: Assets.AssetManager) (reference: string) : unit =
    do Zone.reconcileSky zoneName zone manager
    finishSky zoneName zone manager reference

// ── US1: discovery, resolution and validation ──

[<Fact>]
let ``discoverSkies finds supported images recursively sorted and ignores other files`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let skies = Path.Combine(root, "skies")
        Directory.CreateDirectory(Path.Combine(skies, "nested")) |> ignore
        File.WriteAllText(Path.Combine(skies, "b.PNG"), "x")
        File.WriteAllText(Path.Combine(skies, "nested", "a.jpg"), "x")
        File.WriteAllText(Path.Combine(skies, "notes.txt"), "x")
        Assert.Equal<string array>([| "skies/b.PNG"; "skies/nested/a.jpg" |], Assets.discoverSkies root)
        Assert.Empty(Assets.discoverSkies (Path.Combine(dir, "missing"))))

[<Fact>]
let ``resolveSkyReference rejects empty absolute and escaping references`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        Directory.CreateDirectory(Path.Combine(root, "skies")) |> ignore
        Assert.True((Assets.resolveSkyReference root "").IsError)
        Assert.True((Assets.resolveSkyReference root "   ").IsError)
        let absolute = Path.GetFullPath(Path.Combine(root, "skies", "a.png"))
        Assert.True((Assets.resolveSkyReference root absolute).IsError)
        Assert.True((Assets.resolveSkyReference root "../outside.png").IsError)
        match Assets.resolveSkyReference root "skies/a.png" with
        | Ok path -> Assert.Equal(Path.GetFullPath(Path.Combine(root, "skies", "a.png")), path)
        | Error message -> failwith message)

[<Fact>]
let ``2:1 validation accepts exact pairs and rejects every other ratio`` () =
    Assert.Equal(Ok (), Skydome.validateDimensions 2 1)
    Assert.Equal(Ok (), Skydome.validateDimensions 4 2)
    Assert.Equal(Ok (), Skydome.validateDimensions 4096 2048)
    for (width, height) in [ (3, 1); (2049, 1024); (1, 2); (0, 0) ] do
        match Skydome.validateDimensions width height with
        | Ok () -> failwithf "%dx%d should not be exactly 2:1" width height
        | Error message ->
            Assert.Contains("2:1", message)
            Assert.Contains("expected a readable 2:1 image", message)

[<Fact>]
let ``validateWith reports unreadable and non-2:1 sources`` () =
    let decoded width height : Texture.DecodedImage =
        { Width = width; Height = height; Pixels = Array.zeroCreate (width * height * 4); DecodeNs = 0L }
    Assert.Equal(Ok (4, 2), Skydome.validateWith (fun _ -> decoded 4 2) "ok.png")
    match Skydome.validateWith (fun _ -> decoded 3 1) "wide.png" with
    | Error message -> Assert.Contains("expected a readable 2:1 image", message)
    | Ok _ -> failwith "a 3:1 image must fail validation"
    match Skydome.validateWith (fun _ -> raise (IOException "cannot read")) "broken.png" with
    | Error message ->
        Assert.Contains("not a readable image", message)
        Assert.Contains("expected a readable 2:1 image", message)
    | Ok _ -> failwith "an unreadable image must fail validation"

// ── US1: residency sharing, release and reconciliation ──

[<Fact>]
let ``compatible sky acquires share one resident and releasing one keeps the other`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let key, prepared = seedSky root cacheDir "skies/city.png" 8 4
        let loader = loaderWith [ key, cacheEntry prepared 0 ]
        let manager = managerWith root loader
        let first = Assets.acquireSkyWith (Some cacheDir) manager "skies/city.png"
        let second = Assets.acquireSkyWith (Some cacheDir) manager "skies/city.png"
        match first, second with
        | Ok a, Ok b ->
            Assert.Equal(a.Key, b.Key)
            Assert.Equal(2, loader.Textures.[key].Refs)
            Assert.Equal(2, List.length loader.Textures.[key].Meta.Roles)
            do Assets.releaseSky manager a
            Assert.Equal(1, loader.Textures.[key].Refs)
            Assert.True(loader.Textures.ContainsKey key)
            do Assets.releaseSky manager b
            Assert.False(loader.Textures.ContainsKey key)
            Assert.Equal(0L, loader.ResidentTextureBytes)
        | Error message, _ | _, Error message -> failwith message)

[<Fact>]
let ``acquireSky rejects a non-2:1 panorama without acquiring it`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let key, prepared = seedSky root cacheDir "skies/wide.png" 12 4
        let loader = loaderWith [ key, cacheEntry prepared 0 ]
        let manager = managerWith root loader
        match Assets.acquireSkyWith (Some cacheDir) manager "skies/wide.png" with
        | Error message -> Assert.Contains("2:1", message)
        | Ok _ -> failwith "a non-2:1 panorama must not be acquired"
        Assert.Equal(0, loader.Textures.[key].Refs))

[<Fact>]
let ``acquireSky reports a missing reference as an error`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        Directory.CreateDirectory(Path.Combine(root, "skies")) |> ignore
        let manager = managerWith root (loaderWith [])
        match Assets.acquireSkyWith (Some cacheDir) manager "skies/missing.png" with
        | Error message -> Assert.False(String.IsNullOrWhiteSpace message)
        | Ok _ -> failwith "a missing panorama must fail to acquire")

[<Fact>]
let ``zone reconcile shares a reference keeps it on layout edits and releases on change`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let keyA, preparedA = seedSky root cacheDir "skies/a.png" 8 4
        let keyB, preparedB = seedSky root cacheDir "skies/b.png" 8 4
        let loader = loaderWith [ keyA, cacheEntry preparedA 0; keyB, cacheEntry preparedB 0 ]
        let manager = managerWith root loader
        let zone = Zone.create ()
        zone.Skydome <- { Skydome.defaultSettings with Mode = Skydome.Panoramic; Panorama = Some "skies/a.png" }
        withTextureCache cacheDir (fun () ->
            do reconcileSkyNow "start" zone manager "skies/a.png"
            match zone.SkyResidency with
            | Skydome.Loaded (reference, resident) ->
                Assert.Equal("skies/a.png", reference)
                Assert.Equal(keyA, resident.Key)
                Assert.Equal(1, loader.Textures.[keyA].Refs)
            | other -> failwithf "expected Loaded a, got %A" other
            // Layout edits (rotation/brightness) keep the same resident and add no acquire.
            zone.Skydome <- { zone.Skydome with Rotation = 33.0f; Brightness = 0.5f }
            do Zone.reconcileSky "start" zone manager
            Assert.Equal(1, loader.Textures.[keyA].Refs)
            // Reference change releases A and acquires B.
            zone.Skydome <- { zone.Skydome with Panorama = Some "skies/b.png" }
            do reconcileSkyNow "start" zone manager "skies/b.png"
            match zone.SkyResidency with
            | Skydome.Loaded (reference, resident) ->
                Assert.Equal("skies/b.png", reference)
                Assert.Equal(keyB, resident.Key)
                Assert.False(loader.Textures.ContainsKey keyA)
                Assert.Equal(1, loader.Textures.[keyB].Refs)
            | other -> failwithf "expected Loaded b, got %A" other
            // Leaving Panoramic releases B and does not retry or acquire.
            zone.Skydome <- { zone.Skydome with Mode = Skydome.Procedural }
            do Zone.reconcileSky "start" zone manager
            Assert.Equal(Skydome.Unloaded, zone.SkyResidency)
            Assert.Empty(loader.Textures)))

[<Fact>]
let ``a failed reference is retained without retry and clears when leaving panoramic`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        Directory.CreateDirectory(Path.Combine(root, "skies")) |> ignore
        let manager = managerWith root (loaderWith [])
        let zone = Zone.create ()
        zone.Skydome <- { Skydome.defaultSettings with Mode = Skydome.Panoramic; Panorama = Some "skies/missing.png" }
        withTextureCache cacheDir (fun () ->
            do reconcileSkyNow "start" zone manager "skies/missing.png"
            match zone.SkyResidency with
            | Skydome.Failed (reference, reason) ->
                Assert.Equal("skies/missing.png", reference)
                Assert.False(String.IsNullOrWhiteSpace reason)
            | other -> failwithf "expected Failed, got %A" other
            let failed = zone.SkyResidency
            do Zone.reconcileSky "start" zone manager
            Assert.Equal(failed, zone.SkyResidency)
            zone.Skydome <- { zone.Skydome with Mode = Skydome.Disabled }
            do Zone.reconcileSky "start" zone manager
            Assert.Equal(Skydome.Unloaded, zone.SkyResidency)))

// ── US3: persistence, legacy mapping, changed source and recovery ──

let private panoramicSky (reference: string) (rotation: float32) (brightness: float32) : Skydome.Settings =
    { Skydome.defaultSettings with
        Mode = Skydome.Panoramic
        Panorama = Some reference
        Rotation = rotation
        Brightness = brightness
        Zenith = Vector3(0.1f, 0.2f, 0.3f)
        Horizon = Vector3(0.4f, 0.5f, 0.6f) }

let private scenarioZoneWith (staging: ZoneTemplate.ZoneStaging) : ScenarioZone =
    { Staging = staging
      Actors = [||]
      Waypoints = [||]
      Triggers = [||] }

let private envLessStaging (sky: Skydome.Settings) : ZoneTemplate.ZoneStaging =
    { Environment = None; Light = Texture.defaultLight; Skydome = sky; Props = [||] }

let private legacyZone (enabled: bool) : LegacySkyDtos.ZoneDto =
    { Staging =
        { Environment = None
          Light = { Pitch = 30.0f; Yaw = 45.0f; Color = { X = 1.0f; Y = 0.5f; Z = 0.25f }; Ambient = 0.2f }
          Skydome = { Enabled = enabled; Zenith = { X = 0.1f; Y = 0.2f; Z = 0.3f }; Horizon = { X = 0.4f; Y = 0.5f; Z = 0.6f } }
          Props = [||] }
      Actors = [||]
      Waypoints = [||]
      Triggers = [||] }

let private withCleanDiagnostics (run: unit -> unit) : unit =
    Diagnostics.clear ()
    try run ()
    finally Diagnostics.clear ()

[<Fact>]
let ``legacy project skies without a mode map enabled to procedural and disabled to disabled`` () =
    let legacy : LegacySkyDtos.ProjectDto =
        { Version = 1
          Scenarios =
            [| { Name = "Legacy"
                 Contents = Some { Zones = Map.ofList [ "on", legacyZone true; "off", legacyZone false ]; Cue = Fin } } |] }
    let text = PrettyPrinter.prettyPrintValue legacy PrettyPrinter.defaultPrinter
    let reloaded = Project.decode text
    let zones = (Option.get (tryContents "Legacy" reloaded)).Zones
    let onSky = (Map.find "on" zones).Staging.Skydome
    let offSky = (Map.find "off" zones).Staging.Skydome
    Assert.Equal(Skydome.Procedural, onSky.Mode)
    Assert.Equal(Skydome.Disabled, offSky.Mode)
    for sky in [ onSky; offSky ] do
        Assert.Equal(Vector3(0.1f, 0.2f, 0.3f), sky.Zenith)
        Assert.Equal(Vector3(0.4f, 0.5f, 0.6f), sky.Horizon)
        Assert.Equal(None, sky.Panorama)
        Assert.Equal(0.0f, sky.Rotation)
        Assert.Equal(1.0f, sky.Brightness)

[<Fact>]
let ``all sky fields round-trip through project save and scenario staging`` () =
    let sharedSky = panoramicSky "skies/city.png" 135.0f 0.5f
    let otherSky = panoramicSky "skies/other.png" 270.0f 1.5f
    let start = scenarioZoneWith (envLessStaging sharedSky)
    let template : ZoneTemplate.ZoneTemplate =
        { AssetId = "island-env"
          Base = entity "island"
          Orientation = Quaternion.Identity
          Light = Texture.defaultLight
          Skydome = otherSky
          Parts = [||]
          Props = [||] }
    let islandStaging : ZoneTemplate.ZoneStaging =
        { Environment = Some template; Light = Texture.defaultLight; Skydome = otherSky; Props = [||] }
    let contents : ScenarioContents =
        { Zones = Map.ofList [ "start", start; "island", scenarioZoneWith islandStaging ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    let reloaded = Project.decode (Project.encode registry)
    let zones = (Option.get (tryContents "Intro" reloaded)).Zones
    let reloadedStart = (Map.find "start" zones).Staging.Skydome
    let reloadedIsland = (Map.find "island" zones).Staging
    Assert.Equal(sharedSky, reloadedStart)
    Assert.Equal(otherSky, reloadedIsland.Skydome)
    Assert.Equal(otherSky, (Option.get reloadedIsland.Environment).Skydome)
    // The live capture carries the same full value into staging too.
    let live = Zone.create ()
    live.Skydome <- sharedSky
    Assert.Equal(sharedSky, (ScenarioZone.captureStaging live).Skydome)

[<Fact>]
let ``a changed source is used on the next project load rather than the old revision`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let reference = "skies/city.png"
        let source = Path.Combine(root, "skies", "city.png")
        Directory.CreateDirectory(Path.GetDirectoryName source) |> ignore
        do File.WriteAllBytes(source, [| 1uy; 2uy; 3uy; 4uy |])
        let oldRevision = revisionOfFile source
        let oldKey : ResidentKey = { Path = Path.GetFullPath source; Revision = oldRevision; Interpretation = Display }
        let oldPrepared = preparePixels oldKey 8 4 (Array.zeroCreate<byte> (8 * 4 * 4))
        do storeCache cacheDir oldPrepared
        // A new project load sees the edited bytes and prepares them under a new revision.
        do File.WriteAllBytes(source, [| 9uy; 8uy; 7uy; 6uy |])
        let newRevision = revisionOfFile source
        let newKey : ResidentKey = { Path = Path.GetFullPath source; Revision = newRevision; Interpretation = Display }
        let newPrepared = preparePixels newKey 8 4 (Array.zeroCreate<byte> (8 * 4 * 4))
        do storeCache cacheDir newPrepared
        Assert.NotEqual(oldRevision, newRevision)
        let loader = loaderWith [ oldKey, cacheEntry oldPrepared 0; newKey, cacheEntry newPrepared 0 ]
        let manager = managerWith root loader
        match Assets.acquireSkyWith (Some cacheDir) manager reference with
        | Ok resident ->
            Assert.Equal(newKey, resident.Key)
            Assert.Equal(newRevision, resident.Key.Revision)
        | Error message -> failwith message)

[<Fact>]
let ``a missing active reference fails once with a diagnostic naming zone and reference`` () =
    withCleanDiagnostics (fun () ->
        withTempDir (fun dir ->
            let root = Path.Combine(dir, "assets")
            let cacheDir = Path.Combine(dir, "cache")
            Directory.CreateDirectory(Path.Combine(root, "skies")) |> ignore
            let manager = managerWith root (loaderWith [])
            let zone = Zone.create ()
            zone.Skydome <- { Skydome.defaultSettings with Mode = Skydome.Panoramic; Panorama = Some "skies/missing.png" }
            withTextureCache cacheDir (fun () ->
                do reconcileSkyNow "start" zone manager "skies/missing.png"
                match zone.SkyResidency with
                | Skydome.Failed (reference, reason) ->
                    Assert.Equal("skies/missing.png", reference)
                    Assert.Contains("expected a readable 2:1 image", reason)
                | other -> failwithf "expected Failed, got %A" other
                let reports = Diagnostics.recent ()
                Assert.Equal(1, List.length reports)
                let report = List.head reports
                Assert.Contains("sky 'start'", report.Message)
                Assert.Contains("skies/missing.png", report.Message)
                Assert.Contains("expected a readable 2:1 image", report.Message)
                Assert.Equal(1, report.Count)
                do Zone.reconcileSky "start" zone manager
                let again = Diagnostics.recent ()
                Assert.Equal(1, List.length again)
                Assert.Equal(1, (List.head again).Count))))

[<Fact>]
let ``a corrupt active reference fails with the readable-image diagnostic`` () =
    withCleanDiagnostics (fun () ->
        withTempDir (fun dir ->
            let root = Path.Combine(dir, "assets")
            let cacheDir = Path.Combine(dir, "cache")
            let source = Path.Combine(root, "skies", "corrupt.png")
            Directory.CreateDirectory(Path.GetDirectoryName source) |> ignore
            do File.WriteAllBytes(source, [| 1uy; 2uy; 3uy; 4uy |])
            let manager = managerWith root (loaderWith [])
            let zone = Zone.create ()
            zone.Skydome <- { Skydome.defaultSettings with Mode = Skydome.Panoramic; Panorama = Some "skies/corrupt.png" }
            withTextureCache cacheDir (fun () ->
                do reconcileSkyNow "corrupt" zone manager "skies/corrupt.png"
                match zone.SkyResidency with
                | Skydome.Failed (_, reason) ->
                    Assert.Contains("not a readable image", reason)
                    Assert.Contains("expected a readable 2:1 image", reason)
                | other -> failwithf "expected Failed, got %A" other
                let reports = Diagnostics.recent ()
                Assert.Equal(1, List.length reports)
                Assert.Contains("sky 'corrupt'", (List.head reports).Message)
                Assert.Contains("skies/corrupt.png", (List.head reports).Message))))

[<Fact>]
let ``an incorrect-aspect active reference fails with the 2:1 diagnostic`` () =
    withCleanDiagnostics (fun () ->
        withTempDir (fun dir ->
            let root = Path.Combine(dir, "assets")
            let cacheDir = Path.Combine(dir, "cache")
            let key, prepared = seedSky root cacheDir "skies/wide.png" 12 4
            let loader = loaderWith [ key, cacheEntry prepared 0 ]
            let manager = managerWith root loader
            let zone = Zone.create ()
            zone.Skydome <- { Skydome.defaultSettings with Mode = Skydome.Panoramic; Panorama = Some "skies/wide.png" }
            withTextureCache cacheDir (fun () ->
                do reconcileSkyNow "aspect" zone manager "skies/wide.png"
                match zone.SkyResidency with
                | Skydome.Failed (_, reason) ->
                    Assert.Contains("2:1", reason)
                    Assert.Contains("expected a readable 2:1 image", reason)
                | other -> failwithf "expected Failed, got %A" other
                let reports = Diagnostics.recent ()
                Assert.Equal(1, List.length reports)
                Assert.Contains("sky 'aspect'", (List.head reports).Message)
                Assert.Contains("skies/wide.png", (List.head reports).Message))))

[<Fact>]
let ``a valid replacement reference restores a failed sky`` () =
    withCleanDiagnostics (fun () ->
        withTempDir (fun dir ->
            let root = Path.Combine(dir, "assets")
            let cacheDir = Path.Combine(dir, "cache")
            let key, prepared = seedSky root cacheDir "skies/good.png" 8 4
            let loader = loaderWith [ key, cacheEntry prepared 0 ]
            let manager = managerWith root loader
            let zone = Zone.create ()
            zone.Skydome <- { Skydome.defaultSettings with Mode = Skydome.Panoramic; Panorama = Some "skies/missing.png" }
            withTextureCache cacheDir (fun () ->
                do reconcileSkyNow "start" zone manager "skies/missing.png"
                match zone.SkyResidency with
                | Skydome.Failed _ -> ()
                | other -> failwithf "expected Failed, got %A" other
                zone.Skydome <- { zone.Skydome with Panorama = Some "skies/good.png" }
                do reconcileSkyNow "start" zone manager "skies/good.png"
                match zone.SkyResidency with
                | Skydome.Loaded (reference, resident) ->
                    Assert.Equal("skies/good.png", reference)
                    Assert.Equal(key, resident.Key)
                    Assert.Equal(1, loader.Textures.[key].Refs)
                | other -> failwithf "expected Loaded after replacement, got %A" other
                Assert.Equal(1, List.length (Diagnostics.recent ())))))

[<Fact>]
let ``zone contents preserve and restore the authored sky`` () =
    let sky = panoramicSky "skies/zone.png" 42.0f 0.5f
    let source = Zone.create ()
    source.Skydome <- sky
    let contents = Zone.captureZone source
    Assert.Equal(sky, contents.Skydome)
    let target = Zone.create ()
    let manager = TestSupport.managerWith [] [] []
    do Zone.occupyZone target (Physics.create ()) manager contents
    Assert.Equal(sky, target.Skydome)
    Assert.Equal(Skydome.defaultSettings, Zone.emptyContents.Skydome)

// ── US2: defaults, bounds, mode retention, live preview and one-step undo ──

[<Fact>]
let ``sky defaults, rotation wrapping and brightness bounds follow the clarified rules`` () =
    let sky = Skydome.defaultSettings
    Assert.Equal(Skydome.Disabled, sky.Mode)
    Assert.Equal(None, sky.Panorama)
    Assert.Equal(0.0f, sky.Rotation)
    Assert.Equal(1.0f, sky.Brightness)
    Assert.Equal(Some 90.0f, Skydome.normalizeRotation 90.0f)
    Assert.Equal(Some 270.0f, Skydome.normalizeRotation -90.0f)
    Assert.Equal(Some 90.0f, Skydome.normalizeRotation 450.0f)
    Assert.Equal(Some 0.0f, Skydome.normalizeRotation 360.0f)
    Assert.Equal(None, Skydome.normalizeRotation Single.NaN)
    Assert.Equal(None, Skydome.normalizeRotation Single.PositiveInfinity)
    for value in [ 0.0f; 0.5f; 1.0f; 2.0f ] do
        Assert.Equal(Some value, Skydome.trySetBrightness value)
    for value in [ -0.01f; 2.01f; Single.NaN; Single.PositiveInfinity ] do
        Assert.Equal(None, Skydome.trySetBrightness value)
    match Skydome.validateSettings { sky with Mode = Skydome.Panoramic; Panorama = None } with
    | Error message -> Assert.Contains("panorama image reference", message)
    | Ok _ -> failwith "panoramic without a reference must be rejected"
    match Skydome.validateSettings { sky with Mode = Skydome.Procedural; Rotation = -90.0f; Brightness = 2.0f } with
    | Ok validated ->
        Assert.Equal(270.0f, validated.Rotation)
        Assert.Equal(2.0f, validated.Brightness)
    | Error message -> failwith message
    match Skydome.validateSettings { sky with Brightness = 3.0f } with
    | Error _ -> ()
    | Ok _ -> failwith "out-of-range brightness must be rejected"
    // SC-005: a 4096x2048 display panorama's compressed payload fits within the 11 MiB bound.
    Assert.True(TextureCompression.compressedChainBytes 4096 2048 <= 11L * 1024L * 1024L)

[<Fact>]
let ``mode changes retain inactive settings and lighting stays independent`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let key, prepared = seedSky root cacheDir "skies/city.png" 8 4
        let loader = loaderWith [ key, cacheEntry prepared 0 ]
        let manager = managerWith root loader
        let shared = headlessSharedWith manager
        let zone = Zone.create ()
        let mutable state = stateWithZone zone
        let sky = panoramicSky "skies/city.png" 45.0f 0.5f
        withTextureCache cacheDir (fun () ->
            do Selection.setSkydome shared &state (fun _ -> sky)
            Assert.Equal(sky, zone.Skydome)
            do finishSky "start" zone manager "skies/city.png"
            Assert.Equal(1, loader.Textures.[key].Refs)

            do Selection.setSkydome shared &state (fun s -> { s with Mode = Skydome.Procedural })
            Assert.Equal(Skydome.Procedural, zone.Skydome.Mode)
            Assert.Equal(Some "skies/city.png", zone.Skydome.Panorama)
            Assert.Equal(45.0f, zone.Skydome.Rotation)
            Assert.Equal(0.5f, zone.Skydome.Brightness)
            Assert.Equal(sky.Zenith, zone.Skydome.Zenith)
            Assert.Equal(sky.Horizon, zone.Skydome.Horizon)

            let beforeSky = zone.Skydome
            do Selection.setLight shared &state (fun light -> { light with Pitch = 20.0f })
            Assert.Equal(beforeSky, zone.Skydome)

            do Selection.setSkydome shared &state (fun s -> { s with Mode = Skydome.Disabled })
            Assert.Equal(Skydome.Disabled, zone.Skydome.Mode)
            Assert.Equal(Some "skies/city.png", zone.Skydome.Panorama)
            Assert.Equal(20.0f, zone.Light.Pitch)

            // Re-enter Panoramic: the retained reference is re-acquired from the seeded cache.
            do loader.Textures.[key] <- cacheEntry prepared 0
            loader.ResidentTextureBytes <- loader.ResidentTextureBytes + prepared.Bytes
            do Selection.setSkydome shared &state (fun s -> { s with Mode = Skydome.Panoramic })
            Assert.Equal(sky, zone.Skydome)
            do finishSky "start" zone manager "skies/city.png"
            Assert.Equal(1, loader.Textures.[key].Refs)
            Assert.Equal(20.0f, zone.Light.Pitch)

            do Selection.setSkydome shared &state (fun s -> { s with Brightness = 0.25f })
            Assert.Equal(0.25f, zone.Skydome.Brightness)
            Assert.Equal(20.0f, zone.Light.Pitch)
            Assert.False(zone.Skydome.Mode = Skydome.Disabled)))

[<Fact>]
let ``a sky drag previews live and commits one undo step on release`` () =
    let shared = headlessShared ()
    let zone = Zone.create ()
    zone.Skydome <- { zone.Skydome with Mode = Skydome.Procedural }
    let mutable state = stateWithZone zone
    let before = zone.Skydome

    do Selection.previewSkydome &state (fun sky -> { sky with Rotation = 90.0f })
    do Selection.previewSkydome &state (fun sky -> { sky with Rotation = 180.0f })
    Assert.Equal(180.0f, zone.Skydome.Rotation)
    Assert.Empty(state.Editor.Undo.Applied)
    Assert.True(state.Editor.SkyGesture.IsSome)

    do Selection.commitSkydomeGesture shared &state
    Assert.Equal(1, List.length state.Editor.Undo.Applied)
    Assert.True(state.Editor.SkyGesture.IsNone)

    do Undo.undoHistory shared &state
    Assert.Equal(before, zone.Skydome)
    do Undo.redoHistory shared &state
    Assert.Equal(180.0f, zone.Skydome.Rotation)

[<Fact>]
let ``a sky drag returning to its starting value records nothing`` () =
    let shared = headlessShared ()
    let zone = Zone.create ()
    zone.Skydome <- { zone.Skydome with Mode = Skydome.Procedural }
    let mutable state = stateWithZone zone
    let before = zone.Skydome

    do Selection.previewSkydome &state (fun sky -> { sky with Brightness = 0.5f })
    do Selection.previewSkydome &state (fun sky -> { sky with Brightness = 1.0f })
    do Selection.commitSkydomeGesture shared &state

    Assert.Equal(before, zone.Skydome)
    Assert.Empty(state.Editor.Undo.Applied)
    Assert.True(state.Editor.SkyGesture.IsNone)

    // An invalid edit is rejected at the commit seam: the previous value stays and no step is recorded.
    do Selection.setSkydome shared &state (fun sky -> { sky with Brightness = 3.0f })
    Assert.Equal(before, zone.Skydome)
    Assert.Empty(state.Editor.Undo.Applied)

// ── Convergence: repaired-reference retry and zone isolation ──

[<Fact>]
let ``a repaired reference is retried when selected again and restores the sky`` () =
    withCleanDiagnostics (fun () ->
        withTempDir (fun dir ->
            let root = Path.Combine(dir, "assets")
            let cacheDir = Path.Combine(dir, "cache")
            let source = Path.Combine(root, "skies", "repaired.png")
            Directory.CreateDirectory(Path.GetDirectoryName source) |> ignore
            do File.WriteAllBytes(source, [| 0uy |])
            let loader = loaderWith []
            let manager = managerWith root loader
            let shared = headlessSharedWith manager
            let zone = Zone.create ()
            let sky = panoramicSky "skies/repaired.png" 30.0f 0.5f
            zone.Skydome <- sky
            let mutable state = stateWithZone zone
            withTextureCache cacheDir (fun () ->
                do reconcileSkyNow "start" zone manager "skies/repaired.png"
                match zone.SkyResidency with
                | Skydome.Failed (reference, _) -> Assert.Equal("skies/repaired.png", reference)
                | other -> failwithf "expected Failed, got %A" other
                Assert.Equal(1, List.length (Diagnostics.recent ()))
                // Repair the image in place and select the same reference again: the sky restores, with no
                // undo step and no second diagnostic (FR-009).
                let key, prepared = seedSky root cacheDir "skies/repaired.png" 8 4
                do loader.Textures.[key] <- cacheEntry prepared 0
                loader.ResidentTextureBytes <- loader.ResidentTextureBytes + prepared.Bytes
                do Selection.setSkydome shared &state (fun _ -> sky)
                do finishSky "start" zone manager "skies/repaired.png"
                match zone.SkyResidency with
                | Skydome.Loaded (reference, resident) ->
                    Assert.Equal("skies/repaired.png", reference)
                    Assert.Equal(key, resident.Key)
                    Assert.Equal(1, loader.Textures.[key].Refs)
                | other -> failwithf "expected Loaded after repair, got %A" other
                Assert.Empty(state.Editor.Undo.Applied)
                Assert.Equal(1, List.length (Diagnostics.recent ())))))

[<Fact>]
let ``editing previewing and undoing one zone sky leaves another zone unchanged`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let keyA, preparedA = seedSky root cacheDir "skies/a.png" 8 4
        let keyB, preparedB = seedSky root cacheDir "skies/b.png" 8 4
        let loader = loaderWith [ keyA, cacheEntry preparedA 0; keyB, cacheEntry preparedB 0 ]
        let manager = managerWith root loader
        let shared = headlessSharedWith manager
        let zone = Zone.create ()
        let other = Zone.create ()
        let otherSky = panoramicSky "skies/b.png" 210.0f 0.4f
        other.Skydome <- otherSky
        let mutable state = stateWithZone zone
        state.Zones.["other"] <- other
        withTextureCache cacheDir (fun () ->
            do Selection.setSkydome shared &state (fun _ -> panoramicSky "skies/a.png" 15.0f 0.8f)
            do finishSky "start" zone manager "skies/a.png"
            do reconcileSkyNow "other" other manager "skies/b.png"
            match other.SkyResidency with
            | Skydome.Loaded (reference, resident) ->
                Assert.Equal("skies/b.png", reference)
                Assert.Equal(keyB, resident.Key)
                Assert.Equal(1, loader.Textures.[keyB].Refs)
            | residency -> failwithf "expected Loaded b, got %A" residency
            let otherResidency = other.SkyResidency
            // Live preview and commit on the active zone leave the other zone's sky and residency alone.
            do Selection.previewSkydome &state (fun sky -> { sky with Rotation = 120.0f; Brightness = 0.3f })
            Assert.Equal(otherSky, other.Skydome)
            Assert.Equal(otherResidency, other.SkyResidency)
            do Selection.commitSkydomeGesture shared &state
            Assert.Equal(otherSky, other.Skydome)
            Assert.Equal(otherResidency, other.SkyResidency)
            Assert.Equal(1, loader.Textures.[keyB].Refs)
            // Undo and redo of the active zone's edit leave the other zone untouched.
            do Undo.undoHistory shared &state
            Assert.Equal(otherSky, other.Skydome)
            Assert.Equal(otherResidency, other.SkyResidency)
            Assert.Equal(1, loader.Textures.[keyB].Refs)
            do Undo.redoHistory shared &state
            Assert.Equal(otherSky, other.Skydome)
            Assert.Equal(otherResidency, other.SkyResidency)
            Assert.Equal(1, loader.Textures.[keyB].Refs)
            // Undoing the active zone's panorama selection as well releases only its own resident.
            do Undo.undoHistory shared &state
            do Undo.undoHistory shared &state
            Assert.Equal(Skydome.defaultSettings, zone.Skydome)
            do Zone.reconcileSky "start" zone manager
            Assert.Equal(Skydome.Unloaded, zone.SkyResidency)
            Assert.Equal(otherSky, other.Skydome)
            Assert.Equal(otherResidency, other.SkyResidency)
            Assert.Equal(1, loader.Textures.[keyB].Refs)))
