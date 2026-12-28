module AssetsTests

open System
open System.IO
open System.Collections.Generic
open System.Numerics
open Xunit
open Assets
open EnvironmentAsset
open TestSupport

// ── scanning ──

/// The asset kinds whose manifest without a model is reported and skipped.
let private modelLessManifests : (string * string * string) list =
    [ "props", "crate", "[[Id \"crate\"] [Name \"Crate\"]]"
      "environments", "art-room", "[[Id \"art-room\"] [Name \"Art Room\"]]"
      "actors", "aiko", "[[Id \"aiko\"] [Name \"Aiko\"]]" ]

[<Fact>]
let ``scan with no asset directories returns empty collections`` () =
    withTempDir (fun root ->
        let manager = Assets.scan root 0n Audio.unavailable
        Assert.Equal(0, manager.Actors.Count)
        Assert.Equal(0, manager.Props.Count)
        Assert.Equal(0, manager.Environments.Count))

[<Fact>]
let ``scan reports and skips a manifest that names no model, continuing with the rest`` () =
    // spec 080, US7: a bad asset is per-asset, not fatal. The model path is checked before the loader
    // is forced, so this stays device-free for all three kinds.
    withTempDir (fun root ->
        for (kind, stem, text) in modelLessManifests do
            let dir = Path.Combine(root, kind)
            do Directory.CreateDirectory dir |> ignore
            do File.WriteAllText(Path.Combine(dir, stem + ".manifest"), text)
        let before = Diagnostics.errorCount ()
        let manager = Assets.scan root 0n Audio.unavailable
        Assert.Equal(0, manager.Props.Count)
        Assert.Equal(0, manager.Environments.Count)
        Assert.Equal(0, manager.Actors.Count)
        Assert.True(Diagnostics.errorCount () >= before + modelLessManifests.Length))

// ── texture directory (F-04, F-59) ──

[<Fact>]
let ``textureDirectory uses a declared root and otherwise the model directory`` () =
    // The default keeps every existing manifest loading; an explicit directory is used verbatim (it
    // is already root-relative, resolved by the caller).
    Assert.Equal("actors/Akane/akane", ActorAsset.textureDirectory "actors/Akane/akane" "")
    Assert.Equal("textures/shared", ActorAsset.textureDirectory "actors/Akane/akane" "textures/shared")

/// Locate a checked-in asset by walking up from the test output directory.
let private findCheckedIn (relative: string) : string =
    let rec up (dir: DirectoryInfo) (depth: int) : string option =
        if depth > 8 then None
        else
        let candidate = Path.Combine(dir.FullName, relative)
        if File.Exists candidate then Some candidate
        else if dir.Parent = null then None
        else up dir.Parent (depth + 1)
    match up (DirectoryInfo AppContext.BaseDirectory) 0 with
    | Some path -> path
    | None -> failwithf "%s not found relative to the test output directory" relative

[<Fact>]
let ``the shipped Akane manifest declares its texture directory`` () =
    // The manifest field is the author-facing half of F-04: Akane's material names live under
    // `actors/Akane/akane`, not beside the model. Parsing it through the loader needs a device, so the
    // declared value and the pure `textureDirectory` rule are asserted here; the shaded result is a
    // quickstart check.
    let text = File.ReadAllText(findCheckedIn (Path.Combine("assets", "actors", "Akane", "akane.manifest")))
    Assert.Contains("[Textures \"actors/Akane/akane\"]", text)

// ── partial-load rollback (T015) — integration-only exclusion ──
//
// An actor load that fails after acquiring textures or creating a mesh, and a prop build that fails
// partway through `buildSync`/`advanceCursor`, both depend on GPU buffer/transfer creation and the
// texture decoder. With a zero device the first staging map fails, so the rollback path cannot be
// driven headlessly. It is verified by the quickstart's bad-asset scenario; the scan-level behaviour
// (skip and continue) is asserted above.

// ── Residency decisions (spec 050 FR-001, FR-004, FR-005, SC-001) ──

[<Fact>]
let ``evictionCandidates walks the LRU tail-first, least recently used first`` () =
    // `keys` is head-first; `a` is least recently used, so it is offered for eviction first.
    Assert.Equal<string list>([ "a"; "b"; "c" ], evictionCandidates [ "c"; "b"; "a" ] [])

[<Fact>]
let ``evictionCandidates never offers a protected id`` () =
    Assert.Equal<string list>([ "b" ], evictionCandidates [ "b"; "a" ] [ "a" ])

[<Fact>]
let ``evictionCandidates offers nothing when every candidate is protected`` () =
    Assert.Empty(evictionCandidates [ "a" ] [ "a" ])

// ── Residency reader (spec 050 FR-013, FR-016) ──

[<Fact>]
let ``isEnvironmentResident reflects the loaded unit`` () =
    let resident = residentAsset "room" [||] [||]
    let evicted = { resident with Id = "hall"; Residency = NotLoaded }
    let envs = Dictionary<string, EnvironmentAsset>()
    envs.["room"] <- resident
    envs.["hall"] <- evicted
    let manager = TestSupport.manager 0n (Dictionary()) (Dictionary()) envs
    Assert.True(isEnvironmentResident manager "room")
    Assert.False(isEnvironmentResident manager "hall")

// ── One residency entry per asset id (spec 050 FR-008) ──

[<Fact>]
let ``ensuring the same asset id twice keeps one residency entry`` () =
    let envs = Dictionary<string, EnvironmentAsset>()
    envs.["room"] <- residentAsset "room" [||] [||]
    let manager = TestSupport.manager 0n (Dictionary()) (Dictionary()) envs
    requestEnvironment manager "room"
    requestEnvironment manager "room"
    Assert.Equal(1, Lru.count manager.Cache)

// ── Multi-source pinning, eviction and failure reporting (spec 114) ──

let private residentWithBytes (id: string) (bytes: int64) : EnvironmentAsset =
    let baseAsset = residentAsset id [||] [||]
    match baseAsset.Residency with
    | Resident loaded -> { baseAsset with Residency = Resident { loaded with SubmeshBytes = bytes } }
    | _ -> failwith "expected a resident fixture"

let private residentManager (assets: (string * int64) list) : AssetManager =
    let envs = Dictionary<string, EnvironmentAsset>()
    for (id, bytes) in assets do envs.[id] <- residentWithBytes id bytes
    let manager = TestSupport.manager 0n (Dictionary()) (Dictionary()) envs
    manager.ResidentBytes <- assets |> List.sumBy snd
    // The list order is oldest first: touching in order leaves the first entry at the LRU tail.
    for (id, _) in assets do Lru.touch manager.Cache id
    manager

[<Fact>]
let ``environmentFailure exposes the failure reason and nothing for resident or unknown assets`` () =
    let envs = Dictionary<string, EnvironmentAsset>()
    envs.["broken"] <- { residentAsset "broken" [||] [||] with Residency = Failed "boom" }
    envs.["ok"] <- residentAsset "ok" [||] [||]
    let manager = TestSupport.manager 0n (Dictionary()) (Dictionary()) envs
    Assert.Equal(Some "boom", environmentFailure manager "broken")
    Assert.Equal(None, environmentFailure manager "ok")
    Assert.Equal(None, environmentFailure manager "missing")

[<Fact>]
let ``requesting a resident source touches its LRU entry without loading`` () =
    let manager = residentManager [ "a", 10L; "b", 10L ]
    Assert.Equal<string list>([ "b"; "a" ], Lru.keys manager.Cache)
    requestEnvironment manager "a"
    Assert.Equal<string list>([ "a"; "b" ], Lru.keys manager.Cache)
    Assert.True(manager.Pool.IsNone)
    Assert.True(isEnvironmentResident manager "a")

[<Fact>]
let ``evictOverBudget frees tail-first non-pinned residents only until back under budget`` () =
    let manager = residentManager [ "old", 10L; "new", 10L ]
    manager.ResidentBytes <- EnvironmentBudgetBytes + 5L
    evictOverBudget manager
    Assert.True(isEnvironmentResident manager "new")
    Assert.False(isEnvironmentResident manager "old")
    Assert.Equal(EnvironmentBudgetBytes - 5L, manager.ResidentBytes)
    Assert.Equal<string list>([ "new" ], Lru.keys manager.Cache)

[<Fact>]
let ``evictOverBudget keeps the pinned active set even when over budget then evicts it once unpinned`` () =
    let manager = residentManager [ "old", 10L; "new", 10L ]
    setPinned manager [ "old" ]
    manager.ResidentBytes <- EnvironmentBudgetBytes + 5L
    evictOverBudget manager
    Assert.True(isEnvironmentResident manager "old")
    Assert.False(isEnvironmentResident manager "new")
    Assert.Equal(EnvironmentBudgetBytes - 5L, manager.ResidentBytes)

    // Even alone over budget, a pinned source stays resident.
    manager.ResidentBytes <- EnvironmentBudgetBytes + 100L
    evictOverBudget manager
    Assert.True(isEnvironmentResident manager "old")

    // Once protection ends, the asset returns to normal eviction.
    setPinned manager []
    manager.ResidentBytes <- EnvironmentBudgetBytes + 5L
    evictOverBudget manager
    Assert.False(isEnvironmentResident manager "old")
    Assert.Equal(EnvironmentBudgetBytes - 5L, manager.ResidentBytes)

[<Fact>]
let ``setPinned replaces the active set with distinct ids and keeps the manager pin set in step`` () =
    let manager = residentManager [ "a", 10L; "b", 10L ]
    setPinned manager [ "a"; "b" ]
    Assert.Equal(2, manager.PinnedIds.Count)
    Assert.True(manager.PinnedIds.Contains "a")
    Assert.True(manager.PinnedIds.Contains "b")
    setPinned manager [ "b" ]
    Assert.Equal(1, manager.PinnedIds.Count)
    Assert.True(manager.PinnedIds.Contains "b")
    Assert.False(manager.PinnedIds.Contains "a")

// ── Metadata-only startup (spec 050 FR-010, SC-005) ──

[<Fact>]
let ``scan records an environment with invalid bounds metadata as failed`` () =
    withTempDir (fun root ->
        let dir = Path.Combine(root, "environments")
        do Directory.CreateDirectory dir |> ignore
        do File.WriteAllText(Path.Combine(dir, "hall.manifest"), "[[Id \"hall\"] [Name \"Hall\"] [Model \"environments/hall/hall.gltf\"]]")
        // The model file deliberately does not exist: bounds metadata is read from the glTF JSON at scan,
        // so an unreadable model records the asset failed with no bounds (spec 118 FR-006).
        let manager = Assets.scan root 0n Audio.unavailable
        Assert.Equal(1, manager.Environments.Count)
        let asset = manager.Environments.["hall"]
        Assert.True(match asset.Residency with Failed _ -> true | _ -> false)
        Assert.True(asset.LocalBounds.IsNone)
        Assert.Equal(0, Lru.count manager.Cache))

// ── Name caches (F-13) ──

let private audio (id: string) (classOf: AudioAsset.Class) : AudioAsset.AudioAsset =
    { Id = id
      Name = id
      Path = ""
      Class = classOf
      Residency = AudioAsset.Reference }

[<Fact>]
let ``name caches are reused until invalidated, then rebuilt from the dictionaries`` () =
    let manager = managerWith [ "aiko", actorAsset "aiko"; "akane", actorAsset "akane" ] [] []
    manager.AudioAssets.["theme"] <- audio "theme" AudioAsset.Music
    manager.AudioAssets.["beep"] <- audio "beep" AudioAsset.Sound

    // The first call builds; later calls return the same immutable list (the contract's reuse).
    let actors = Assets.actorNames manager
    let music = Assets.musicNames manager
    let sounds = Assets.soundAssets manager
    Assert.Same(actors, Assets.actorNames manager)
    Assert.Same(music, Assets.musicNames manager)
    Assert.Same(sounds, Assets.soundAssets manager)

    // The dictionaries remain the source of truth: a change is invisible until invalidation.
    manager.Actors.["yuki"] <- actorAsset "yuki"
    manager.AudioAssets.["dark"] <- audio "dark" AudioAsset.Music
    Assert.DoesNotContain("yuki", Assets.actorNames manager)
    Assert.DoesNotContain("dark", Assets.musicNames manager)

    Assets.invalidateNameCaches manager
    Assert.Contains("yuki", Assets.actorNames manager)
    Assert.Contains("dark", Assets.musicNames manager)

[<Fact>]
let ``release drops every name cache`` () =
    let manager = emptyManager ()
    do ignore (Assets.actorNames manager)
    do ignore (Assets.musicNames manager)
    do ignore (Assets.soundAssets manager)
    Assert.True(manager.ActorNamesCache.IsSome)
    Assets.release manager
    Assert.True(manager.ActorNamesCache.IsNone)
    Assert.True(manager.MusicNamesCache.IsNone)
    Assert.True(manager.SoundAssetsCache.IsNone)

[<Fact>]
let ``malformed embedded payloads are isolated before any graphics acquisition`` () =
    withTempDir (fun root ->
        let dir = Path.Combine(root, "actors")
        Directory.CreateDirectory dir |> ignore
        let positions = [| 0f; 0f; 0f |]
        let anims = [| "Idle", 1 |]
        let geometry, entryBase = sugmGeometry 1 []
        let validPayload = buildSugmPayload 1 [| "M" |] 0 [| 1 |] [| [||] |] geometry entryBase
        let mutate (mutator: byte array -> unit) =
            let payload = Array.copy validPayload
            do mutator payload
            embeddedIqmWithPayload positions anims payload
        let duplicate =
            let once = embeddedIqmWithPayload positions anims validPayload
            appendExtension sugmFourCC validPayload once
        let badName = embeddedIqm positions anims [| "M"; "M" |] 0 [| [||] |] geometry entryBase
        let badVertex = mutate (fun payload -> writeUInt32 payload 12 2u)
        let badGeometryBytes, badGeometryBase = sugmGeometry 1 [ (0, 5, Vector3(1f, 0f, 0f), Vector3.Zero) ]
        let badGeometry = embeddedIqm positions anims [| "M" |] 0 [| [||] |] badGeometryBytes badGeometryBase
        let badSample = embeddedIqm positions anims [| "Auto"; "Manual" |] 1 [| [| Single.NaN |] |] geometry entryBase
        let failures =
            [ "badversion", mutate (fun payload -> writeUInt32 payload 4 2u), "unsupported version"
              "duplicate", duplicate, "more than one SUGM"
              "badname", badName, "duplicate control name"
              "badvertex", badVertex, "vertex count mismatch"
              "badgeometry", badGeometry, "control out of range"
              "badsample", badSample, "sample 0 out of range" ]
        for id, bytes, _ in failures do
            do File.WriteAllBytes(Path.Combine(root, id + ".iqm"), bytes)
            let manifest = sprintf "[[Id \"%s\"] [Name \"%s\"] [Model \"%s.iqm\"]]" id id id
            do File.WriteAllText(Path.Combine(dir, id + ".manifest"), manifest)
        let before = Diagnostics.errorCount ()
        let assets = Assets.scan root 0n Audio.unavailable
        Assert.Empty assets.Actors
        Assert.True(Diagnostics.errorCount () >= before + failures.Length)
        let reports = Diagnostics.recent ()
        for id, _, reason in failures do
            Assert.True(reports |> List.exists (fun report ->
                report.Message.Contains("'" + id + "'") && report.Message.Contains(reason))))

[<Fact>]
let ``a manifest declaring Morphs is reported and other manifests still scan`` () =
    withTempDir (fun root ->
        let dir = Path.Combine(root, "actors")
        Directory.CreateDirectory dir |> ignore
        do File.WriteAllText(Path.Combine(dir, "legacy.manifest"), "[[Id \"legacy\"] [Name \"Legacy\"] [Model \"legacy.iqm\"] [Morphs \"legacy.morphs\"]]")
        do File.WriteAllText(Path.Combine(dir, "other.manifest"), "[[Id \"other\"] [Name \"Other\"]]")
        let before = Diagnostics.errorCount ()
        let assets = Assets.scan root 0n Audio.unavailable
        Assert.Empty assets.Actors
        Assert.True(Diagnostics.errorCount () >= before + 2)
        let reports = Diagnostics.recent ()
        Assert.True(reports |> List.exists (fun report ->
            report.Message.Contains("'legacy'") && report.Message.Contains("Morphs")))
        Assert.True(reports |> List.exists (fun report ->
            report.Message.Contains("'other'") && report.Message.Contains("no model path"))))

[<Theory>]
[<InlineData("Akane", 57, 19)>]
[<InlineData("Shinji", 8, 0)>]
[<InlineData("Natsuki", 57, 20)>]
[<InlineData("Rei", 57, 19)>]
let ``shipped cast models carry embedded morph libraries without sidecars`` (name: string) (count: int) (automatic: int) =
    let directory = Path.Combine("assets", "actors", name)
    let iqm = findCheckedIn (Path.Combine(directory, name + ".iqm"))
    let bytes = File.ReadAllBytes iqm
    let model = Iqm.decode bytes
    let embedded = Option.get (ActorAsset.parseEmbeddedMorphs bytes model)
    Assert.Equal(count, embedded.Count)
    Assert.Equal(count, embedded.Names.Length)
    Assert.Equal(automatic, embedded.AutomaticCount)
    Assert.Equal(automatic > 0, embedded.Playback.IsSome)
    Assert.True(embedded.GeometryLength > 0)
    Assert.Equal(0, embedded.GeometryOffset % 16)
    let manifest = File.ReadAllText(findCheckedIn (Path.Combine(directory, name.ToLowerInvariant() + ".manifest")))
    Assert.DoesNotContain("Morphs", manifest)
    let root = Path.GetDirectoryName iqm
    Assert.False(File.Exists(Path.Combine(root, name.ToLowerInvariant() + ".morphs")))
    Assert.False(File.Exists(Path.Combine(root, name.ToLowerInvariant() + ".morphs.bin")))

[<Fact>]
let ``embedded payload exposes stored geometry and one flat sample block`` () =
    let positions = [| 0f; 0f; 0f;  1f; 0f; 0f |]
    let anims = [| "Idle", 2; "Sit", 1 |]
    let geometry, entryBase = sugmGeometry 2 [ (1, 1, Vector3(0f, 1f, 0f), Vector3(0f, 0f, 1f)) ]
    let samples = [| [| 0.25f; 0.5f |]; [| 0.75f |] |]
    let bytes = embeddedIqm positions anims [| "Auto"; "Manual" |] 1 samples geometry entryBase
    let embedded = Option.get (ActorAsset.parseEmbeddedMorphs bytes (Iqm.decode bytes))
    Assert.Equal(geometry.Length, embedded.GeometryLength)
    Assert.Equal<byte array>(geometry, bytes.[embedded.GeometryOffset .. embedded.GeometryOffset + embedded.GeometryLength - 1])
    let playback = Option.get embedded.Playback
    Assert.Equal<float32 array>([| 0.25f; 0.5f; 0.75f |], playback.Samples)
    Assert.Equal<int array>([| 0; 2 |], playback.ClipOffsets)

[<Fact>]
let ``models without a Sugoi extension are morphless`` () =
    let plain = iqmBytes [| 0f; 0f; 0f |] [| "Idle", 1 |]
    Assert.True((ActorAsset.parseEmbeddedMorphs plain (Iqm.decode plain)).IsNone)
    let foreign = appendExtension (fourCC "OTHR") [| 0uy; 0uy; 0uy; 0uy |] plain
    Assert.True((ActorAsset.parseEmbeddedMorphs foreign (Iqm.decode foreign)).IsNone)

[<Fact>]
let ``two instances share one morph upload and keep independent state`` () =
    let baseAsset = mixedAsset ()
    let morphs = { Option.get baseAsset.Morphs with Buffer = nativeint 42 }
    let asset = { baseAsset with Morphs = Some morphs }
    let mutable a = ActorRender.create 0n asset
    let mutable b = ActorRender.create 0n asset
    Assert.Equal(nativeint 42, a.MorphStorageBuffers.[0])
    Assert.Equal(nativeint 42, b.MorphStorageBuffers.[0])
    ActorRender.setMorphWeight &a "Smile" 1f
    Assert.Equal(Some 1f, ActorRender.tryMorphWeight &a "Smile")
    Assert.Equal(Some 0f, ActorRender.tryMorphWeight &b "Smile")

[<Fact>]
let ``an actor without morphs binds the dummy and holds zero morph capacity`` () =
    let mutable r = ActorRender.create 0n (actorAsset "aiko")
    Assert.Equal(r.BoneBuffer, r.MorphStorageBuffers.[0])
    Assert.Equal(0u, r.MorphSlots.Capacity)
    Assert.Equal(0, r.AutomaticWeights.Length)
    Assert.Equal(Gpu.MorphPayloadBytes, r.MorphWeightBytes.Length)

// ── spec 110: edits, role changes, stale/corrupt inputs ──

[<Fact>]
let ``a same-size source edit changes the revision and misses the texture cache`` () =
    withTempDir (fun dir ->
        let source = Path.Combine(dir, "source.png")
        do File.WriteAllBytes(source, [| 1uy; 2uy; 3uy; 4uy |])
        let revisionA = TextureCompression.revisionOfFile source
        let keyA : TextureCompression.ResidentKey =
            { Path = source; Revision = revisionA; Interpretation = TextureCompression.Display }
        let pixels = Array.zeroCreate<byte> (4 * 4 * 4)
        let prepared = TextureCompression.preparePixels keyA 4 4 pixels
        do TextureCompression.storeCache dir prepared
        Assert.True((TextureCompression.tryReadCache dir keyA).IsSome)
        do File.WriteAllBytes(source, [| 1uy; 2uy; 3uy; 5uy |])
        let revisionB = TextureCompression.revisionOfFile source
        Assert.True(revisionA <> revisionB)
        let keyB = { keyA with Revision = revisionB }
        Assert.True((TextureCompression.tryReadCache dir keyB).IsNone)
        Assert.True(TextureCompression.cacheKeyFileName keyA <> TextureCompression.cacheKeyFileName keyB))

[<Fact>]
let ``one source in different material roles produces distinct keys and formats`` () =
    let path = "textures/shared.png"
    let revision = "rev-1"
    let displayKey : TextureCompression.ResidentKey =
        { Path = path; Revision = revision; Interpretation = TextureCompression.Display }
    let normalKey = { displayKey with Interpretation = TextureCompression.TextureInterpretation.Normal }
    Assert.NotEqual(displayKey, normalKey)
    Assert.True(TextureCompression.cacheKeyFileName displayKey <> TextureCompression.cacheKeyFileName normalKey)
    let displayFormat, _ =
        TextureCompression.selectFormat TextureCompression.Display 4 4 (fun () -> failwith "unused")
    Assert.Equal(TextureCompression.Bc7Srgb, displayFormat)
    let normalPixels = Array.zeroCreate<byte> (4 * 4 * 4)
    for i in 0 .. 15 do
        normalPixels.[i * 4] <- 128uy
        normalPixels.[i * 4 + 1] <- 128uy
        normalPixels.[i * 4 + 2] <- 255uy
        normalPixels.[i * 4 + 3] <- 255uy
    let normalFormat, _ =
        TextureCompression.selectFormat TextureCompression.TextureInterpretation.Normal 4 4 (fun () -> normalPixels)
    Assert.Equal(TextureCompression.Bc5Linear, normalFormat)

[<Fact>]
let ``a missing source reports the asset and path and leaves no partial result`` () =
    withTempDir (fun dir ->
        let modelPath = Path.Combine(dir, "model.gltf")
        let json = """{"asset":{"version":"2.0"},"images":[{"uri":"missing.png"}],"textures":[{"source":0}],"materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}]}"""
        do File.WriteAllText(modelPath, json)
        match AssetLoad.decodeEnvironment "edge-asset" modelPath with
        | AssetLoad.LoadFailed (assetId, message) ->
            Assert.Equal("edge-asset", assetId)
            Assert.Contains("missing.png", message)
        | AssetLoad.Decoded _ -> failwith "missing source must fail")

[<Fact>]
let ``stale or truncated cache entries are treated as misses and can be regenerated`` () =
    withTempDir (fun dir ->
        let key : TextureCompression.ResidentKey =
            { Path = Path.Combine(dir, "cached.png"); Revision = String.replicate 64 "a"; Interpretation = TextureCompression.Display }
        let prepared = TextureCompression.preparePixels key 4 4 (Array.zeroCreate<byte> (4 * 4 * 4))
        do TextureCompression.storeCache dir prepared
        let cacheFile = Path.Combine(dir, TextureCompression.cacheKeyFileName key)
        let valid = File.ReadAllBytes cacheFile
        do File.WriteAllBytes(cacheFile, valid.[0 .. valid.Length / 2])
        Assert.True((TextureCompression.tryReadCache dir key).IsNone)
        do TextureCompression.storeCache dir prepared
        Assert.True((TextureCompression.tryReadCache dir key).IsSome)
        do File.WriteAllBytes(cacheFile, [| 0uy; 1uy; 2uy |])
        Assert.True((TextureCompression.tryReadCache dir key).IsNone))

[<Fact>]
let ``an unsupported alpha mode reports the asset material and value`` () =
    withTempDir (fun dir ->
        let modelPath = Path.Combine(dir, "model.gltf")
        let json = """{"asset":{"version":"2.0"},"materials":[{"name":"badglass","alphaMode":"SORT_OF_BLEND"}]}"""
        do File.WriteAllText(modelPath, json)
        match AssetLoad.decodeEnvironment "alpha-asset" modelPath with
        | AssetLoad.LoadFailed (assetId, message) ->
            Assert.Equal("alpha-asset", assetId)
            Assert.Contains("badglass", message)
            Assert.Contains("SORT_OF_BLEND", message)
            Assert.Contains("unsupported alphaMode", message)
        | AssetLoad.Decoded _ -> failwith "unsupported alphaMode must fail")

[<Fact>]
let ``an invalid doubleSided declaration fails only its asset and reports the material`` () =
    withTempDir (fun dir ->
        let badPath = Path.Combine(dir, "bad.gltf")
        let goodPath = Path.Combine(dir, "good.gltf")
        do File.WriteAllText(badPath, """{"asset":{"version":"2.0"},"materials":[{"name":"badside","doubleSided":"yes"}]}""")
        do File.WriteAllText(goodPath, """{"asset":{"version":"2.0"},"materials":[{"name":"ok","doubleSided":true}]}""")
        match AssetLoad.decodeEnvironment "bad-asset" badPath with
        | AssetLoad.LoadFailed (assetId, message) ->
            Assert.Equal("bad-asset", assetId)
            Assert.Contains("badside", message)
            Assert.Contains("invalid doubleSided", message)
            Assert.Contains("yes", message)
        | AssetLoad.Decoded _ -> failwith "invalid doubleSided must fail"
        match AssetLoad.decodeEnvironment "good-asset" goodPath with
        | AssetLoad.Decoded _ -> ()
        | AssetLoad.LoadFailed (_, message) -> failwithf "valid neighbour must load: %s" message)

[<Fact>]
let ``default material is single-sided and parsed doubleSided reaches the runtime material`` () =
    withTempDir (fun dir ->
        let modelPath = Path.Combine(dir, "model.gltf")
        let json =
            """{"asset":{"version":"2.0"},"materials":[
                {"name":"both","doubleSided":true},
                {"name":"front","doubleSided":false}]}"""
        do File.WriteAllText(modelPath, json)
        match AssetLoad.decodeEnvironment "side-asset" modelPath with
        | AssetLoad.Decoded payload ->
            let white : Texture.Texture =
                { Device = 0n; Handle = 0n; Sampler = 0n; Format = TextureCompression.Rgba8Linear; Bytes = 4L }
            Assert.False((Texture.defaultMaterial white Vector4.One).DoubleSided)
            let make (m: Gltf.Material) =
                Texture.makeMaterial white m.BaseColor m.Metallic m.Roughness m.Emissive None None None None m.AlphaMode m.AlphaCutoff m.DoubleSided
            Assert.True((make payload.Model.Materials.[0]).DoubleSided)
            Assert.False((make payload.Model.Materials.[1]).DoubleSided)
        | AssetLoad.LoadFailed (_, message) -> failwithf "valid model failed: %s" message)
