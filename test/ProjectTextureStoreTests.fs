module ProjectTextureStoreTests

open System
open System.IO
open Xunit
open TextureCompression
open TestSupport

let private findRepoFile (relative: string) : string =
    let rec up (dir: DirectoryInfo) (depth: int) : string option =
        if depth > 8 then None
        else
        let candidate = Path.Combine(dir.FullName, relative)
        if File.Exists candidate then Some candidate
        elif dir.Parent = null then None
        else up dir.Parent (depth + 1)
    match up (DirectoryInfo(AppContext.BaseDirectory)) 0 with
    | Some path -> path
    | None -> failwithf "%s not found relative to the test output directory" relative

let private copyTextureFixtures (root: string) : unit =
    let source = Path.GetDirectoryName(findRepoFile "test/fixtures/textures/checker.png")
    let destination = Path.Combine(root, "textures")
    Directory.CreateDirectory destination |> ignore
    for file in Directory.GetFiles source do
        File.Copy(file, Path.Combine(destination, Path.GetFileName file))
    let actors = Path.Combine(root, "actors")
    Directory.CreateDirectory actors |> ignore
    File.Copy(findRepoFile "test/fixtures/actors/outside.png", Path.Combine(actors, "outside.png"))


[<Fact>]
let ``project texture discovery is recursive and restricted to textures`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-textures-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory(Path.Combine(root, "textures", "ground")) |> ignore
    Directory.CreateDirectory(Path.Combine(root, "actors")) |> ignore
    try
        File.WriteAllBytes(Path.Combine(root, "textures", "ground", "grass.png"), [| 0uy |])
        File.WriteAllBytes(Path.Combine(root, "actors", "portrait.png"), [| 0uy |])
        let found = Assets.discoverProjectTextures root
        Assert.Equal<string array>([| "textures/ground/grass.png" |], found)
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``byte decoding preserves the source extension for TGA`` () =
    do Texture.initNative ()
    let header =
        [| 0uy; 0uy; 2uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 1uy; 0uy; 1uy; 0uy; 24uy; 0uy |]
    let bytes = Array.append header [| 0uy; 0uy; 255uy |]
    let image = Texture.decodeBytes "textures/checker.tga" bytes
    Assert.Equal(1, image.Width)
    Assert.Equal(1, image.Height)
    Assert.Equal(4, image.Pixels.Length)

[<Fact>]
let ``inaccessible texture subdirectories are reported and skipped`` () =
    if OperatingSystem.IsLinux() && Environment.UserName <> "root" then
        let root = Path.Combine(Path.GetTempPath(), "sugoi-blocked-dir-" + Guid.NewGuid().ToString "N")
        let textures = Path.Combine(root, "textures")
        let blocked = Path.Combine(textures, "blocked")
        Directory.CreateDirectory blocked |> ignore
        File.WriteAllBytes(Path.Combine(textures, "ok.png"), [| 0uy |])
        File.WriteAllBytes(Path.Combine(blocked, "hidden.png"), [| 0uy |])
        try
            File.SetUnixFileMode(blocked, UnixFileMode.None)
            Diagnostics.clear ()
            let found = Assets.discoverProjectTextures root
            Assert.Equal<string array>([| "textures/ok.png" |], found)
            let reports = Diagnostics.recent () |> List.map (fun report -> report.Message)
            Assert.True(reports |> List.exists (fun message -> message.Contains "textures/blocked"))
        finally
            File.SetUnixFileMode(blocked, UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute)
            Directory.Delete(root, true)

[<Fact>]
let ``opening an empty project texture store yields no images and bindings`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-store-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory root |> ignore
    try
        let baseManager = managerWith [] [] []
        let assets = { baseManager with Root = root }
        let store = ProjectTextures.openProject assets TextureLibrary.empty
        Assert.Empty(ProjectTextures.imagePaths store)
        Assert.True(Map.isEmpty (ProjectTextures.bindingView store))
        ProjectTextures.release assets store
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``texture path resolution rejects links pointing outside the textures directory`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-link-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory(Path.Combine(root, "textures")) |> ignore
    Directory.CreateDirectory(Path.Combine(root, "actors")) |> ignore
    try
        let target = Path.Combine(root, "actors", "x.png")
        File.WriteAllBytes(target, [| 0uy |])
        File.CreateSymbolicLink(Path.Combine(root, "textures", "x.png"), target) |> ignore
        Assert.True(Result.isError (TextureLibrary.resolveAssetPath root "textures/x.png"))
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``nested linked directories are excluded from discovery and resolution`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-nested-link-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory(Path.Combine(root, "textures")) |> ignore
    Directory.CreateDirectory(Path.Combine(root, "actors")) |> ignore
    try
        File.WriteAllBytes(Path.Combine(root, "actors", "x.png"), [| 0uy |])
        Directory.CreateSymbolicLink(Path.Combine(root, "textures", "linked"), Path.Combine(root, "actors")) |> ignore
        Assert.Empty(Assets.discoverProjectTextures root)
        Assert.True(Result.isError (TextureLibrary.resolveAssetPath root "textures/linked/x.png"))
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``unreadable startup images are reported with their path`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-unreadable-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory(Path.Combine(root, "textures")) |> ignore
    try
        File.WriteAllBytes(Path.Combine(root, "textures", "bad.png"), [| 0uy |])
        Diagnostics.clear ()
        let baseManager = managerWith [] [] []
        let assets = { baseManager with Root = root }
        let store = ProjectTextures.openProject assets TextureLibrary.empty
        Assert.False(ProjectTextures.hasImage store "textures/bad.png")
        let reports = Diagnostics.recent () |> List.map (fun report -> report.Message)
        Assert.True(reports |> List.exists (fun message -> message.Contains "textures/bad.png" && message.Contains "could not be read"))
        ProjectTextures.release assets store
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``texture path resolution rejects escapes and outside paths`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-resolve-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory(Path.Combine(root, "textures")) |> ignore
    try
        Assert.True(Result.isOk (TextureLibrary.resolveAssetPath root "textures/a.png"))
        Assert.True(Result.isError (TextureLibrary.resolveAssetPath root "actors/a.png"))
        Assert.True(Result.isError (TextureLibrary.resolveAssetPath root "textures/../actors/a.png"))
        Assert.True(Result.isError (TextureLibrary.resolveAssetPath root "/abs/a.png"))
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``startup store retains sources and reports unreadable images`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-store-fixture-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory root |> ignore
    copyTextureFixtures root
    do Texture.initNative ()
    try
        let assets = { managerWith [] [] [] with Root = root }
        let store = ProjectTextures.openProject assets TextureLibrary.empty
        let paths = ProjectTextures.imagePaths store
        Assert.Equal(7, paths.Length)
        Assert.Contains("textures/checker.png", paths)
        Assert.DoesNotContain("textures/corrupt.png", paths)
        Assert.DoesNotContain("actors/outside.png", paths)
        Assert.Equal(ProjectTextures.SourceReady, ProjectTextures.sourceAvailability store "textures/checker.png")
        Assert.True((match ProjectTextures.sourceAvailability store "textures/corrupt.png" with ProjectTextures.SourceUnreadable _ -> true | _ -> false))
        Assert.Equal(ProjectTextures.SourceMissing, ProjectTextures.sourceAvailability store "textures/missing.png")
        let bytes = File.ReadAllBytes(Path.Combine(root, "textures", "checker.png"))
        let retained = store.Images.["textures/checker.png"]
        Assert.Equal(revisionOfBytes bytes, retained.Revision)
        Assert.Equal(retained.Width * retained.Height * 4, retained.Pixels.Length)
        let loader = assets.Loader.Value
        Assert.Equal(0L, loader.ResidentTextureBytes)
        Assert.Empty(loader.Textures)
        Assert.Empty(Assets.textureReport assets)
        File.Delete(Path.Combine(root, "textures", "checker.png"))
        Assert.True(ProjectTextures.hasImage store "textures/checker.png")
        ProjectTextures.release assets store
        Assert.Equal(0, store.Handles.Count)
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``preparation failures return errors and roll back bindings and handles`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-prep-failure-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory root |> ignore
    copyTextureFixtures root
    do Texture.initNative ()
    try
        let assets = { managerWith [] [] [] with Root = root }
        let store = ProjectTextures.openProject assets TextureLibrary.empty
        let source = store.Images.["textures/replacement.png"]
        let key = struct ("textures/replacement.png", Display)
        let residentKey : ResidentKey = { Path = "textures/replacement.png"; Revision = source.Revision; Interpretation = Display }
        let texture : Texture.Texture =
            { Device = IntPtr.Zero
              Handle = 1n
              Sampler = 2n
              Format = Rgba8Linear
              Bytes = 4L }
        store.Handles.[key] <- { Texture = texture; Key = residentKey; Role = MaterialRole.Albedo }
        let libraryOf (resources: (string * string) list) =
            resources
            |> List.fold (fun library (name, path) ->
                match TextureLibrary.tryCreate name path None None None None library with
                | Ok value -> value
                | Error reason -> failwith reason) TextureLibrary.empty
        let good = libraryOf [ "Good", "textures/replacement.png" ]
        Assert.Equal(Ok (), ProjectTextures.reconcile assets store good)
        let brokenSource = store.Images.["textures/checker.png"]
        store.Images.["textures/checker.png"] <- { brokenSource with Pixels = [| 0uy |] }
        let candidate = libraryOf [ "Good", "textures/replacement.png"; "Broken", "textures/checker.png" ]
        let bindingsBefore = ProjectTextures.bindingView store
        let statusesBefore = store.Statuses
        let handlesBefore = store.Handles.Count
        match ProjectTextures.reconcileForEdit assets store candidate "Broken" [ TextureLibrary.Albedo ] with
        | Ok () -> Assert.Fail "expected malformed source preparation to fail"
        | Error errors -> Assert.True(errors |> List.exists (fun reason -> reason.Contains "texture preparation failed"))
        Assert.True(obj.ReferenceEquals(bindingsBefore, ProjectTextures.bindingView store))
        Assert.True(obj.ReferenceEquals(statusesBefore, store.Statuses))
        Assert.Equal(handlesBefore, store.Handles.Count)
        Assert.True((ProjectTextures.status "Good" store).IsSome)
        Assert.True((ProjectTextures.status "Broken" store).IsNone)
        match ProjectTextures.reconcileTransactional assets store candidate with
        | Ok () -> Assert.Fail "expected malformed source preparation to fail transactionally"
        | Error errors -> Assert.True(errors |> List.exists (fun reason -> reason.Contains "texture preparation failed"))
        Assert.True(obj.ReferenceEquals(bindingsBefore, ProjectTextures.bindingView store))
        Assert.True(obj.ReferenceEquals(statusesBefore, store.Statuses))
        Assert.Equal(handlesBefore, store.Handles.Count)
        ProjectTextures.release assets store
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``snapshot rollback restores bindings statuses and handles`` () =
    let root = Path.Combine(Path.GetTempPath(), "sugoi-snapshot-rollback-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory root |> ignore
    copyTextureFixtures root
    do Texture.initNative ()
    try
        let assets = { managerWith [] [] [] with Root = root }
        let store = ProjectTextures.openProject assets TextureLibrary.empty
        let bindingsBefore = ProjectTextures.bindingView store
        let statusesBefore = store.Statuses
        let handlesBefore = store.Handles.Count
        let snapshot = ProjectTextures.snapshot store
        // Simulate a candidate reconcile that installed new bindings/statuses before a layered
        // rebuild failed; rollback must restore the previous maps (and release added handles).
        store.Bindings <- Map.empty
        store.Statuses <- Map.empty
        let key = struct ("textures/replacement.png", Display)
        let source = store.Images.["textures/replacement.png"]
        let residentKey : ResidentKey = { Path = "textures/replacement.png"; Revision = source.Revision; Interpretation = Display }
        let texture : Texture.Texture = { Device = IntPtr.Zero; Handle = 1n; Sampler = 2n; Format = Rgba8Linear; Bytes = 4L }
        store.Handles.[key] <- { Texture = texture; Key = residentKey; Role = MaterialRole.Albedo }
        ProjectTextures.rollback assets store snapshot
        Assert.True(obj.ReferenceEquals(bindingsBefore, ProjectTextures.bindingView store))
        Assert.True(obj.ReferenceEquals(statusesBefore, store.Statuses))
        Assert.Equal(handlesBefore, store.Handles.Count)
        ProjectTextures.release assets store
    finally
        Directory.Delete(root, true)
