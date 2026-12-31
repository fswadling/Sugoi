module ProjectTextures

// project texture runtime store (spec 126): immutable startup source images, role-specific GPU
// representations and resource bindings. No watchers, polling or hot reload.

open System
open System.Collections.Generic
open System.IO
open SDL3
open TextureCompression
open TextureLibrary

type Binding =
    { Bindings : SDL.GPUTextureSamplerBinding array
      NormalMode : float32
      HasEmissive : bool
      HasRoughness : bool
      HasMetallic : bool }

type BindingView = Map<string, Binding>

type SourceImage =
    { Width : int
      Height : int
      Pixels : byte array
      Revision : string }

type ResourceStatus =
    | Ready of Binding
    | Unavailable of (TextureRole * string * string) list

type SourceAvailability =
    | SourceReady
    | SourceMissing
    | SourceUnreadable of string

type Handle =
    { Texture : Texture.Texture
      Key : ResidentKey
      Role : MaterialRole }

type Store =
    { Root : string
      Images : Dictionary<string, SourceImage>
      ImagePaths : string array
      Unreadable : Dictionary<string, string>
      Handles : Dictionary<struct (string * TextureInterpretation), Handle>
      mutable Bindings : BindingView
      mutable Statuses : Map<string, ResourceStatus> }

let private roles : TextureRole list = [ Albedo; Normal; Roughness; Metallic; Emissive ]

let private interpretationOfRole (role: TextureRole) : TextureInterpretation =
    match role with
    | Albedo | Emissive -> TextureInterpretation.Display
    | Normal -> TextureInterpretation.Normal
    | Roughness | Metallic -> TextureInterpretation.Numeric

let private materialRoleOfRole (role: TextureRole) : MaterialRole =
    match role with
    | Albedo -> MaterialRole.Albedo
    | Normal -> MaterialRole.Normal
    | Roughness -> MaterialRole.Roughness
    | Metallic -> MaterialRole.Metallic
    | Emissive -> MaterialRole.Emissive

let private samplerBinding (texture: Texture.Texture) : SDL.GPUTextureSamplerBinding =
    let mutable binding = SDL.GPUTextureSamplerBinding()
    binding.Texture <- texture.Handle
    binding.Sampler <- texture.Sampler
    binding

let private sourceFor (store: Store) (path: string) : Result<SourceImage, string> =
    match store.Images.TryGetValue path with
    | true, image -> Ok image
    | false, _ ->
        match store.Unreadable.TryGetValue path with
        | true, reason -> Error reason
        | false, _ -> Error "image is missing from the project textures directory"

let private ensureHandle (assets: Assets.AssetManager) (store: Store) (path: string) (role: TextureRole) : Result<Texture.Texture, string> =
    match sourceFor store path with
    | Error reason -> Error reason
    | Ok source ->
    let interpretation = interpretationOfRole role
    let key = struct (path, interpretation)
    match store.Handles.TryGetValue key with
    | true, handle -> Ok handle.Texture
    | false, _ ->
        let key' : ResidentKey = { Path = path; Revision = source.Revision; Interpretation = interpretation }
        let prepared =
            try Ok (preparePixels key' source.Width source.Height source.Pixels)
            with ex -> Error (sprintf "texture preparation failed: %s" ex.Message)
        match prepared with
        | Error reason -> Error reason
        | Ok prepared ->
        match Assets.acquireProjectRepresentation assets prepared (materialRoleOfRole role) with
        | Error reason -> Error reason
        | Ok (texture, residentKey) ->
            store.Handles.[key] <- { Texture = texture; Key = residentKey; Role = materialRoleOfRole role }
            Ok texture

let private bindResource (assets: Assets.AssetManager) (store: Store) (resource: TextureResource) : ResourceStatus =
    let white = assets.Loader.Value.White
    let failures = ResizeArray<TextureRole * string * string>()
    let resolved = Dictionary<TextureRole, Texture.Texture>()
    for role in roles do
        match mapPath role resource with
        | None -> ()
        | Some path ->
            match ensureHandle assets store path role with
            | Ok texture -> resolved.[role] <- texture
            | Error reason -> failures.Add((role, path, reason))
    if failures.Count > 0 then
        Unavailable (List.ofSeq failures)
    else
    match resolved.TryGetValue Albedo with
    | false, _ -> Unavailable [ (Albedo, resource.Albedo, "base colour image failed to load") ]
    | true, albedo ->
        let pick role = match resolved.TryGetValue role with | true, value -> value, true | false, _ -> white, false
        let (normal, hasNormal) = pick Normal
        let (emissive, hasEmissive) = pick Emissive
        let (roughness, hasRoughness) = pick Roughness
        let (metallic, hasMetallic) = pick Metallic
        let normalMode =
            if not hasNormal then 0.0f
            elif normal.Format = Bc5Linear then 2.0f
            else 1.0f
        let bindings = [| samplerBinding albedo; samplerBinding normal; samplerBinding emissive; samplerBinding roughness; samplerBinding metallic |]
        Ready { Bindings = bindings; NormalMode = normalMode; HasEmissive = hasEmissive; HasRoughness = hasRoughness; HasMetallic = hasMetallic }

let emptyStore () : Store =
    { Root = ""; Images = Dictionary(); ImagePaths = [||]; Unreadable = Dictionary(); Handles = Dictionary(); Bindings = Map.empty; Statuses = Map.empty }

/// Rebuild bindings from the current library and retained source images. New representations are
/// prepared/uploaded from retained pixels without filesystem access.
let reconcile (assets: Assets.AssetManager) (store: Store) (library: TextureLibrary) : Result<unit, string list> =
    let bindings = ResizeArray<string * Binding>()
    let statuses = ResizeArray<string * ResourceStatus>()
    let errors = ResizeArray<string>()
    for resource in TextureLibrary.definitions library do
        match bindResource assets store resource with
        | Ready binding ->
            bindings.Add((resource.Name, binding))
            statuses.Add((resource.Name, Ready binding))
        | Unavailable failures as status ->
            statuses.Add((resource.Name, status))
            for (role, path, reason) in failures do
                errors.Add(sprintf "texture '%s' %s '%s': %s" resource.Name (roleLabel role) path reason)
    store.Bindings <- Map.ofSeq bindings
    store.Statuses <- Map.ofSeq statuses
    if errors.Count = 0 then Ok () else Error (List.ofSeq errors)

/// Open the project texture store: discover and retain every readable image under assets/textures,
/// then bind the library. Missing/unreadable assigned maps are retained as diagnostics.
let openProject (assets: Assets.AssetManager) (library: TextureLibrary) : Store =
    let images = Dictionary<string, SourceImage>()
    let unreadable = Dictionary<string, string>()
    for path in Assets.discoverProjectTextures assets.Root do
        try
            match TextureLibrary.resolveAssetPath assets.Root path with
            | Error reason -> unreadable.[path] <- reason
            | Ok fullPath ->
                let bytes = File.ReadAllBytes fullPath
                let revision = revisionOfBytes bytes
                let image = Texture.decodeBytes path bytes
                images.[path] <- { Width = image.Width; Height = image.Height; Pixels = image.Pixels; Revision = revision }
        with ex ->
            unreadable.[path] <- ex.Message
    for KeyValue (path, reason) in unreadable do
        do Diagnostics.reportf "texture library: '%s' could not be read (%s)" path reason
    let sortedPaths = images.Keys |> Seq.sortWith (fun a b -> String.CompareOrdinal(a, b)) |> Seq.toArray
    let store =
        { Root = assets.Root
          Images = images
          ImagePaths = sortedPaths
          Unreadable = unreadable
          Handles = Dictionary()
          Bindings = Map.empty
          Statuses = Map.empty }
    match reconcile assets store library with
    | Ok () -> ()
    | Error errors ->
        for error in errors do Diagnostics.reportf "texture library: %s" error
    store

/// Snapshot the store's bindings/statuses and acquired handles so a combined texture + layered
/// preparation can be rolled back atomically when either side fails.
type ReconcileSnapshot =
    { Bindings : BindingView
      Statuses : Map<string, ResourceStatus>
      Handles : HashSet<struct (string * TextureInterpretation)> }

let snapshot (store: Store) : ReconcileSnapshot =
    { Bindings = store.Bindings
      Statuses = store.Statuses
      Handles = HashSet<struct (string * TextureInterpretation)>(Seq.ofArray (Array.ofSeq store.Handles.Keys)) }

let rollback (assets: Assets.AssetManager) (store: Store) (previous: ReconcileSnapshot) : unit =
    let added = ResizeArray<struct (string * TextureInterpretation)>()
    for KeyValue (key, _) in store.Handles do
        if not (previous.Handles.Contains key) then added.Add key
    for key in added do
        match store.Handles.TryGetValue key with
        | true, handle ->
            store.Handles.Remove key |> ignore
            Assets.releaseProjectRepresentation assets handle.Key handle.Role
        | false, _ -> ()
    store.Bindings <- previous.Bindings
    store.Statuses <- previous.Statuses

/// Reconcile a candidate library transactionally: newly acquired representations and binding/status
/// maps are rolled back when reconciliation fails, so rejected candidates leave no GPU residency.
let reconcileTransactional (assets: Assets.AssetManager) (store: Store) (library: TextureLibrary) : Result<unit, string list> =
    let keysBefore = HashSet<struct (string * TextureInterpretation)>(Seq.ofArray (Array.ofSeq store.Handles.Keys))
    let bindingsBefore = store.Bindings
    let statusesBefore = store.Statuses
    match reconcile assets store library with
    | Ok () -> Ok ()
    | Error errors ->
        let added = ResizeArray<struct (string * TextureInterpretation)>()
        for KeyValue (key, _) in store.Handles do
            if not (keysBefore.Contains key) then added.Add key
        for key in added do
            match store.Handles.TryGetValue key with
            | true, handle ->
                store.Handles.Remove key |> ignore
                Assets.releaseProjectRepresentation assets handle.Key handle.Role
            | false, _ -> ()
        store.Bindings <- bindingsBefore
        store.Statuses <- statusesBefore
        Error errors

/// Editor candidate reconciliation: commit the candidate bindings/statuses (including unrelated
/// unavailable resources) unless a changed role for the edited resource failed. On failure all new
/// representations and bindings are rolled back.
let reconcileForEdit (assets: Assets.AssetManager) (store: Store) (library: TextureLibrary) (resourceName: string) (changedRoles: TextureRole list) : Result<unit, string list> =
    let keysBefore = HashSet<struct (string * TextureInterpretation)>(Seq.ofArray (Array.ofSeq store.Handles.Keys))
    let bindingsBefore = store.Bindings
    let statusesBefore = store.Statuses
    ignore (reconcile assets store library)
    let blocking =
        if resourceName = "" then []
        else
            match Map.tryFind resourceName store.Statuses with
            | Some (Unavailable failures) ->
                failures
                |> List.filter (fun (role, _, _) -> List.contains role changedRoles)
                |> List.map (fun (role, path, reason) -> sprintf "texture '%s' %s '%s': %s" resourceName (roleLabel role) path reason)
            | Some (Ready _) | None -> []
    if blocking.IsEmpty then Ok ()
    else
        let added = ResizeArray<struct (string * TextureInterpretation)>()
        for KeyValue (key, _) in store.Handles do
            if not (keysBefore.Contains key) then added.Add key
        for key in added do
            match store.Handles.TryGetValue key with
            | true, handle ->
                store.Handles.Remove key |> ignore
                Assets.releaseProjectRepresentation assets handle.Key handle.Role
            | false, _ -> ()
        store.Bindings <- bindingsBefore
        store.Statuses <- statusesBefore
        Error blocking

let imagePaths (store: Store) : string array = store.ImagePaths

let hasImage (store: Store) (path: string) : bool = store.Images.ContainsKey path

let sourceError (store: Store) (path: string) : string option =
    match sourceFor store path with
    | Ok _ -> None
    | Error reason -> Some reason

let sourceAvailability (store: Store) (path: string) : SourceAvailability =
    if store.Images.ContainsKey path then SourceReady
    else
    match store.Unreadable.TryGetValue path with
    | true, reason -> SourceUnreadable reason
    | false, _ -> SourceMissing

let trySourceImage (store: Store) (path: string) : SourceImage option =
    match sourceFor store path with
    | Ok image -> Some image
    | Error _ -> None

let bindingView (store: Store) : BindingView = store.Bindings

let status (name: string) (store: Store) : ResourceStatus option = Map.tryFind (TextureLibrary.trimName name) store.Statuses

let problems (name: string) (store: Store) : (TextureRole * string * string) list =
    match status name store with
    | Some (Unavailable failures) -> failures
    | Some (Ready _) | None -> []


/// Release store-held representation references. Representations not held here (if any) are still
/// released by Assets.release.
let release (assets: Assets.AssetManager) (store: Store) : unit =
    for KeyValue (_, handle) in store.Handles do Assets.releaseProjectRepresentation assets handle.Key handle.Role
    store.Handles.Clear()
    store.Bindings <- Map.empty
    store.Statuses <- Map.empty
