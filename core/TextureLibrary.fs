module TextureLibrary

// Project texture library (spec 126): named texture resources shared by shader definitions.
// Pure authored values and validation only — no shader references, GPU handles or editor state.

open System
open System.IO
open Surface

type TextureRole =
    | Albedo
    | Normal
    | Roughness
    | Metallic
    | Emissive

[<Struct>]
type TextureResource =
    { Name : string
      Albedo : string
      Normal : string option
      Roughness : string option
      Metallic : string option
      Emissive : string option }

/// Ordered by exact trimmed case-sensitive name.
type TextureLibrary = Map<string, TextureResource>

let empty : TextureLibrary = Map.empty

let trimName (name: string) : string = name.Trim()

let roleLabel (role: TextureRole) : string =
    match role with
    | Albedo -> "Albedo"
    | Normal -> "Normal"
    | Roughness -> "Roughness"
    | Metallic -> "Metallic"
    | Emissive -> "Emissive"

let mapPath (role: TextureRole) (resource: TextureResource) : string option =
    match role with
    | Albedo -> Some resource.Albedo
    | Normal -> resource.Normal
    | Roughness -> resource.Roughness
    | Metallic -> resource.Metallic
    | Emissive -> resource.Emissive

let setMapPath (role: TextureRole) (path: string option) (resource: TextureResource) : Result<TextureResource, string> =
    match role with
    | Albedo ->
        match path with
        | None -> Error (sprintf "texture resource '%s': albedo is required" resource.Name)
        | Some albedo -> Ok { resource with Albedo = albedo }
    | Normal -> Ok { resource with Normal = path }
    | Roughness -> Ok { resource with Roughness = path }
    | Metallic -> Ok { resource with Metallic = path }
    | Emissive -> Ok { resource with Emissive = path }

let validateName (name: string) : Result<unit, string> =
    Surface.validateSymbolicName "texture resource name" name

/// A portable, project-relative forward-slash path under `textures/` that survives Prime's symbolic codec.
let validatePath (path: string) : Result<unit, string> =
    if String.IsNullOrWhiteSpace path then Error "image path must be nonblank" else
    if path |> Seq.exists Char.IsControl then
        Error (sprintf "image path '%s' must not contain control characters" path)
    elif path.Contains '\\' then
        Error (sprintf "image path '%s' must use forward slashes" path)
    elif path.StartsWith "/" || Path.IsPathRooted path || (path.Length >= 2 && path.[1] = ':') then
        Error (sprintf "image path '%s' must be relative to the project assets directory" path)
    else
        let segments = path.Split('/')
        if segments |> Array.exists (fun segment -> segment = "" || segment = "." || segment = "..") then
            Error (sprintf "image path '%s' must not contain empty, '.' or '..' segments" path)
        elif not (path.StartsWith("textures/", StringComparison.Ordinal)) then
            Error (sprintf "image path '%s' must live under textures/" path)
        elif not (Surface.roundTripsSyntax path) then
            Error (sprintf "image path '%s' cannot round-trip through project S-syntax" path)
        else Ok ()

let private isWithin (root: string) (candidate: string) : bool =
    let separator = string Path.DirectorySeparatorChar
    let rootPrefix = if root.EndsWith separator then root else root + separator
    String.Equals(candidate, root, StringComparison.Ordinal)
    || candidate.StartsWith(rootPrefix, StringComparison.Ordinal)

let private linkTargetEscapes (root: string) (info: FileSystemInfo) : bool =
    try
        match info.ResolveLinkTarget true with
        | null -> false
        | target -> not (isWithin root (Path.GetFullPath target.FullName))
    with _ -> false

/// Validate path syntax and resolve it inside the project's dedicated textures directory.
let resolveAssetPath (assetsRoot: string) (path: string) : Result<string, string> =
    match validatePath path with
    | Error reason -> Error reason
    | Ok () ->
        let root = Path.GetFullPath assetsRoot
        let texturesRoot = Path.Combine(root, "textures")
        let candidate = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)))
        if not (isWithin texturesRoot candidate) then
            Error (sprintf "image path '%s' escapes the project textures directory" path)
        else
            let segments = path.Split('/')
            let mutable current = root
            let mutable linked = false
            for segment in segments do
                current <- Path.Combine(current, segment)
                if not linked then
                    let info : FileSystemInfo option =
                        if Directory.Exists current then Some (DirectoryInfo current :> FileSystemInfo)
                        elif File.Exists current then Some (FileInfo current :> FileSystemInfo)
                        else None
                    match info with
                    | Some item when not (isNull (item.LinkTarget)) -> linked <- true
                    | Some item when linkTargetEscapes texturesRoot item -> linked <- true
                    | _ -> ()
            if linked then Error (sprintf "image path '%s' must not traverse a symbolic link" path)
            else Ok candidate

let validateResource (resource: TextureResource) : Result<unit, string> =
    match validateName resource.Name with
    | Error reason -> Error reason
    | Ok () ->
    match validatePath resource.Albedo with
    | Error reason -> Error (sprintf "texture resource '%s' albedo: %s" resource.Name reason)
    | Ok () ->
        let checkOptional label path =
            match path with
            | None -> Ok ()
            | Some value ->
                match validatePath value with
                | Error reason -> Error (sprintf "texture resource '%s' %s: %s" resource.Name label reason)
                | Ok () -> Ok ()
        match checkOptional "normal" resource.Normal with
        | Error reason -> Error reason
        | Ok () ->
        match checkOptional "roughness" resource.Roughness with
        | Error reason -> Error reason
        | Ok () ->
        match checkOptional "metallic" resource.Metallic with
        | Error reason -> Error reason
        | Ok () -> checkOptional "emissive" resource.Emissive

let ofList (resources: TextureResource list) : Result<TextureLibrary, string> =
    let mutable failure = None
    let mutable seen = Set.empty<string>
    let mutable library = Map.empty<string, TextureResource>
    for resource in resources do
        if failure.IsNone then
            match validateResource resource with
            | Error reason -> failure <- Some reason
            | Ok () ->
                let name = trimName resource.Name
                if seen.Contains name then failure <- Some (sprintf "texture resource '%s' is duplicated" name) else
                seen <- seen.Add name
                library <- Map.add name { resource with Name = name } library
    match failure with
    | Some reason -> Error reason
    | None -> Ok library

let definitions (library: TextureLibrary) : TextureResource list =
    library |> Map.toList |> List.map snd

let names (library: TextureLibrary) : string list =
    library |> Map.toList |> List.map fst

let tryFind (name: string) (library: TextureLibrary) : TextureResource option =
    Map.tryFind (trimName name) library

let private addValidated (resource: TextureResource) (library: TextureLibrary) : Result<TextureLibrary, string> =
    match validateResource resource with
    | Error reason -> Error reason
    | Ok () ->
        let name = trimName resource.Name
        if Map.containsKey name library then Error (sprintf "texture resource '%s' already exists" name) else
        Ok (Map.add name { resource with Name = name } library)

let tryAdd (resource: TextureResource) (library: TextureLibrary) : Result<TextureLibrary, string> =
    addValidated resource library

let tryCreate (name: string) (albedo: string) (normal: string option) (roughness: string option) (metallic: string option) (emissive: string option) (library: TextureLibrary) : Result<TextureLibrary, string> =
    addValidated { Name = trimName name; Albedo = albedo; Normal = normal; Roughness = roughness; Metallic = metallic; Emissive = emissive } library

let tryEdit (name: string) (albedo: string) (normal: string option) (roughness: string option) (metallic: string option) (emissive: string option) (library: TextureLibrary) : Result<TextureLibrary, string> =
    let trimmed = trimName name
    match Map.tryFind trimmed library with
    | None -> Error (sprintf "unknown texture resource '%s'" trimmed)
    | Some existing ->
        let updated = { existing with Albedo = albedo; Normal = normal; Roughness = roughness; Metallic = metallic; Emissive = emissive }
        match validateResource updated with
        | Error reason -> Error reason
        | Ok () -> if updated = existing then Ok library else Ok (Map.add trimmed updated library)

let trySetMap (name: string) (role: TextureRole) (path: string option) (library: TextureLibrary) : Result<TextureLibrary, string> =
    let trimmed = trimName name
    match Map.tryFind trimmed library with
    | None -> Error (sprintf "unknown texture resource '%s'" trimmed)
    | Some existing ->
        match setMapPath role path existing with
        | Error reason -> Error reason
        | Ok updated ->
            match validateResource updated with
            | Error reason -> Error reason
            | Ok () -> if updated = existing then Ok library else Ok (Map.add trimmed updated library)

let tryRename (name: string) (newName: string) (library: TextureLibrary) : Result<TextureLibrary, string> =
    let oldName = trimName name
    let targetName = trimName newName
    match Map.tryFind oldName library with
    | None -> Error (sprintf "unknown texture resource '%s'" oldName)
    | Some existing ->
        match validateName targetName with
        | Error reason -> Error reason
        | Ok () ->
            if Map.containsKey targetName library then Error (sprintf "texture resource '%s' already exists" targetName) else
            Ok (Map.add targetName { existing with Name = targetName } (Map.remove oldName library))

let tryRemove (name: string) (library: TextureLibrary) : Result<TextureLibrary, string> =
    let trimmed = trimName name
    if Map.containsKey trimmed library then Ok (Map.remove trimmed library)
    else Error (sprintf "unknown texture resource '%s'" trimmed)
