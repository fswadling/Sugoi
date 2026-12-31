module TextureResidencyTests

open System
open System.Collections.Generic
open System.IO
open System.Numerics
open Xunit
open Assets
open EnvironmentAsset
open TextureCompression
open TestSupport

// ── helpers ──

let private key path revision interpretation : ResidentKey =
    { Path = path; Revision = revision; Interpretation = interpretation }

let private meta width height mipLevels format revision bytes bypass roles : TextureMeta =
    { Width = width
      Height = height
      MipLevels = mipLevels
      Format = format
      Revision = revision
      Bytes = bytes
      Bypass = bypass
      Roles = roles }

let private entry (metadata: TextureMeta) (refs: int) : TextureEntry =
    { Texture = Unchecked.defaultof<Texture.Texture>; Meta = metadata; Refs = refs }

let private loaderWith (items: (ResidentKey * TextureEntry) list) : Loader =
    let textures = Dictionary<ResidentKey, TextureEntry>()
    for (k, v) in items do textures.[k] <- v
    { Device = 0n
      White = Unchecked.defaultof<Texture.Texture>
      DefaultMaterial = Unchecked.defaultof<Texture.Material>
      Textures = textures
      ProjectTextures = Dictionary()
      ProjectTextureBytes = 0L
      ResidentTextureBytes = items |> List.sumBy (fun (_, entry) -> entry.Meta.Bytes)
      Version = 0 }

let private managerWithLoader (loader: Loader) (environments: Dictionary<string, EnvironmentAsset>) : AssetManager =
    let baseManager = TestSupport.manager 0n (Dictionary()) (Dictionary()) environments
    let lazyLoader = lazy loader
    let forced = lazyLoader.Value
    ignore forced
    { baseManager with Loader = lazyLoader }

let private environmentAsset (id: string) (submeshBytes: int64) (keys: (ResidentKey * MaterialRole) array) : EnvironmentAsset =
    { Id = id
      Name = id
      ModelPath = ""
      Orientation = Quaternion.Identity
      LocalBounds = Some bounds
      Residency =
        Resident
            { Submeshes = [||]
              Parts = [||]
              Bounds = bounds
              Materials = [||]
              SubmeshBytes = submeshBytes
              TextureKeys = keys
              Revision = EnvironmentAsset.newRevision () } }

let private independentLevels (w: int) (h: int) : int =
    let mutable m = max w h
    let mutable count = 0
    while m > 0 do
        count <- count + 1
        m <- m >>> 1
    count

let private independentBytes (compressed: bool) (w: int) (h: int) : int64 =
    let levels = independentLevels w h
    let mutable total = 0L
    for level in 0 .. levels - 1 do
        let lw = max 1 (w >>> level)
        let lh = max 1 (h >>> level)
        total <-
            total
            + (if compressed then int64 ((lw + 3) / 4) * int64 ((lh + 3) / 4) * 16L
               else int64 lw * int64 lh * 4L)
    total

// ── key identity and report shape ──

[<Fact>]
let ``resident keys share only for the same path revision and interpretation`` () =
    let shared = key "/a.png" "rev1" Display
    let same = { Path = "/a.png"; Revision = "rev1"; Interpretation = Display }
    let otherRevision = { shared with Revision = "rev2" }
    let otherInterpretation = { shared with Interpretation = Numeric }
    Assert.Equal(shared, same)
    Assert.NotEqual(shared, otherRevision)
    Assert.NotEqual(shared, otherInterpretation)
    let table = Dictionary<ResidentKey, int>()
    table.[shared] <- 1
    Assert.True(table.ContainsKey same)
    Assert.False(table.ContainsKey otherRevision)
    Assert.False(table.ContainsKey otherInterpretation)

[<Fact>]
let ``texture report rows are deterministic include merged roles and bypass codes`` () =
    let displayKey = key "/b.png" "r2" Display
    let numericKey = key "/a.png" "r1" Numeric
    let displayEntry = entry (meta 4 4 3 Bc7Srgb "r2" 16L None [ Emissive; Albedo ]) 2
    let numericEntry = entry (meta 1 1 1 Rgba8Linear "r1" 4L (Some NoMemorySaving) [ MetallicRoughness ]) 1
    let manager = managerWithLoader (loaderWith [ (displayKey, displayEntry); (numericKey, numericEntry) ]) (Dictionary())
    let rows = Assets.textureReport manager
    Assert.Equal(2, rows.Length)
    Assert.Equal("/a.png", rows.[0].Path)
    Assert.Equal<MaterialRole list>([ MetallicRoughness ], rows.[0].Roles)
    Assert.Equal(Some NoMemorySaving, rows.[0].Bypass)
    Assert.Equal("RGBA8_LINEAR", TextureReport.formatName rows.[0].Format)
    Assert.Equal("/b.png", rows.[1].Path)
    Assert.Equal<MaterialRole list>([ Albedo; Emissive ], rows.[1].Roles)
    Assert.True(rows.[1].Bypass.IsNone)
    let lines = Assets.textureReportLines manager
    Assert.Equal(2, lines.Length)
    Assert.Contains("16 B (0.00 MiB)", lines.[1])
    let formatted : TextureReport.Row =
        { rows.[1] with Bytes = 2L * 1024L * 1024L }
    Assert.Contains("2097152 B (2.00 MiB)", TextureReport.formatLine formatted)
    let tsv = TextureReport.formatTsv rows
    Assert.Contains("path\troles\twidth\theight\tmip_levels\tformat\trevision\tbytes\tbypass", tsv)
    Assert.Contains("/b.png\talbedo,emissive\t4\t4\t3\tBC7_SRGB\tr2\t16\t", tsv)
    Assert.Contains("/a.png\tmetallic-roughness\t1\t1\t1\tRGBA8_LINEAR\tr1\t4\tno-saving", tsv)

[<Fact>]
let ``report bytes and totals match the independent calculation for edge sizes`` () =
    let one = key "/edge/tiny.png" "r" Display
    let strip = key "/edge/strip.png" "r" Display
    let wide = key "/edge/wide.png" "r" Display
    let entries =
        [ one, entry (meta 1 1 1 Rgba8Srgb "r" (independentBytes false 1 1) (Some NoMemorySaving) [ Albedo ]) 1
          strip, entry (meta 3 7 (independentLevels 3 7) Bc7Srgb "r" (independentBytes true 3 7) None [ Albedo ]) 1
          wide, entry (meta 1025 513 (independentLevels 1025 513) Bc7Srgb "r" (independentBytes true 1025 513) None [ Albedo ]) 1 ]
    let manager = managerWithLoader (loaderWith entries) (Dictionary())
    let rows = Assets.textureReport manager
    Assert.Equal(3, rows.Length)
    let expected =
        independentBytes false 1 1 + independentBytes true 3 7 + independentBytes true 1025 513
    Assert.Equal<int64>(expected, rows |> List.sumBy (fun r -> r.Bytes))
    for row in rows do
        let expectedBytes =
            match row.Width, row.Height with
            | 1, 1 -> independentBytes false 1 1
            | 3, 7 -> independentBytes true 3 7
            | 1025, 513 -> independentBytes true 1025 513
            | _ -> failwithf "unexpected edge row %dx%d" row.Width row.Height
        Assert.Equal<int64>(expectedBytes, row.Bytes)

[<Fact>]
let ``writeTextureReport writes the TSV file and caches report lines`` () =
    withTempDir (fun dir ->
        let k = key "/a.png" "r1" Display
        let manager = managerWithLoader (loaderWith [ (k, entry (meta 4 4 3 Bc7Srgb "r1" 16L None [ Albedo ]) 1) ]) (Dictionary())
        let target = Path.Combine(dir, "report.tsv")
        do Assets.writeTextureReport manager target
        let text = File.ReadAllText target
        Assert.Contains("path\troles\twidth\theight\tmip_levels\tformat\trevision\tbytes\tbypass", text)
        Assert.Contains("/a.png\talbedo\t4\t4\t3\tBC7_SRGB\tr1\t16\t", text)
        let lines1 = Assets.textureReportLines manager
        let lines2 = Assets.textureReportLines manager
        Assert.Same(lines1, lines2))

// ── residency lifetime and shared byte conservation ──

[<Fact>]
let ``releasing an environment frees a shared texture only at its final use`` () =
    let sharedKey = key "/shared.png" "r" Display
    let loader = loaderWith [ (sharedKey, entry (meta 4 4 3 Bc7Srgb "r" 64L None [ Albedo; Albedo ]) 2) ]
    let envA = environmentAsset "a" 50L [| (sharedKey, Albedo) |]
    let envB = environmentAsset "b" 50L [| (sharedKey, Albedo) |]
    let envs = Dictionary<string, EnvironmentAsset>()
    envs.["a"] <- envA
    envs.["b"] <- envB
    let manager = managerWithLoader loader envs
    manager.ResidentBytes <- 50L + 50L + 64L
    do Assets.releaseEnvironment manager "a"
    Assert.Equal<int64>(114L, manager.ResidentBytes)
    Assert.Equal<int64>(64L, loader.ResidentTextureBytes)
    Assert.Equal(1, loader.Textures.Count)
    Assert.Equal(1, loader.Textures.[sharedKey].Refs)
    do Assets.releaseEnvironment manager "b"
    Assert.Equal<int64>(0L, manager.ResidentBytes)
    Assert.Equal<int64>(0L, loader.ResidentTextureBytes)
    Assert.Equal(0, loader.Textures.Count)
    Assert.True(match envA.Residency with NotLoaded -> true | _ -> false)

[<Fact>]
let ``incompatible interpretations are distinct residents and release independently`` () =
    let displayKey = key "/both.png" "r" Display
    let normalKey = key "/both.png" "r" TextureInterpretation.Normal
    let loader =
        loaderWith
            [ (displayKey, entry (meta 4 4 3 Bc7Srgb "r" 64L None [ Albedo ]) 1)
              (normalKey, entry (meta 4 4 3 Bc5Linear "r" 64L None [ MaterialRole.Normal ]) 1) ]
    let env = environmentAsset "room" 0L [| (displayKey, Albedo); (normalKey, MaterialRole.Normal) |]
    let envs = Dictionary<string, EnvironmentAsset>()
    envs.["room"] <- env
    let manager = managerWithLoader loader envs
    manager.ResidentBytes <- 128L
    do Assets.releaseEnvironment manager "room"
    Assert.Equal<int64>(0L, manager.ResidentBytes)
    Assert.Equal(0, loader.Textures.Count)

[<Fact>]
let ``releasing a not-loaded environment is a no-op and an already-removed texture returns zero`` () =
    let missingKey = key "/missing.png" "r" Display
    let env = environmentAsset "room" 25L [| (missingKey, Albedo) |]
    let envs = Dictionary<string, EnvironmentAsset>()
    envs.["room"] <- env
    let manager = managerWithLoader (loaderWith []) envs
    manager.ResidentBytes <- 25L
    do Assets.releaseEnvironment manager "room"
    Assert.Equal<int64>(0L, manager.ResidentBytes)
    do Assets.releaseEnvironment manager "room"
    Assert.Equal<int64>(0L, manager.ResidentBytes)

[<Fact>]
let ``releasing a shared resident retracts only the released role from the report`` () =
    let sharedKey = key "/shared-display.png" "r" Display
    let loader = loaderWith [ (sharedKey, entry (meta 4 4 3 Bc7Srgb "r" 64L None [ Albedo; Emissive ]) 2) ]
    let envAlbedo = environmentAsset "alb" 0L [| (sharedKey, Albedo) |]
    let envEmissive = environmentAsset "emi" 0L [| (sharedKey, Emissive) |]
    let envs = Dictionary<string, EnvironmentAsset>()
    envs.["alb"] <- envAlbedo
    envs.["emi"] <- envEmissive
    let manager = managerWithLoader loader envs
    let before = Assets.textureReport manager
    Assert.Equal<MaterialRole list>([ Albedo; Emissive ], before.[0].Roles)
    do Assets.releaseEnvironment manager "alb"
    let after = Assets.textureReport manager
    Assert.Equal<MaterialRole list>([ Emissive ], after.[0].Roles)
    do Assets.releaseEnvironment manager "emi"
    Assert.Empty(Assets.textureReport manager)

[<Fact>]
let ``report total matches resident texture accounting across eager and shared entries`` () =
    let sharedKey = key "/shared-display.png" "r" Display
    let eagerKey = key "/eager.png" "r" Display
    let loader =
        loaderWith
            [ (sharedKey, entry (meta 4 4 3 Bc7Srgb "r" 64L None [ Albedo; Albedo ]) 2)
              (eagerKey, entry (meta 4 4 3 Bc7Srgb "r" 32L None [ Albedo ]) 1) ]
    let envA = environmentAsset "a" 0L [| (sharedKey, Albedo) |]
    let envB = environmentAsset "b" 0L [| (sharedKey, Albedo) |]
    let envs = Dictionary<string, EnvironmentAsset>()
    envs.["a"] <- envA
    envs.["b"] <- envB
    let manager = managerWithLoader loader envs
    Assert.Equal<int64>(96L, loader.ResidentTextureBytes)
    Assert.Equal<int64>(96L, Assets.textureReport manager |> List.sumBy (fun row -> row.Bytes))
    do Assets.releaseEnvironment manager "a"
    Assert.Equal<int64>(96L, loader.ResidentTextureBytes)
    Assert.Equal<int64>(96L, Assets.textureReport manager |> List.sumBy (fun row -> row.Bytes))
    do Assets.releaseEnvironment manager "b"
    Assert.Equal<int64>(32L, loader.ResidentTextureBytes)
    Assert.Equal<int64>(32L, Assets.textureReport manager |> List.sumBy (fun row -> row.Bytes))
