module ActorAsset

// Shared per-actor asset: manifest metadata plus its loaded runtime data (parsed
// IQM model + uploaded GPU mesh + its morph targets + its portraits). Mirrors
// odin-game's `Actor_Asset`. Split out of `Assets` (the manager) so `ActorRender`
// can depend on this type without a cycle back into the manager.

open Prime

// ── morph data (spec 037) ──

// The on-disk morph manifest: a list of [Field value] pairs, like every other manifest.
// Its `Morphs` is an array of morphs, each a set of targets over the vertex buffer.
[<SymbolicExpansion>]
type MorphTarget =
    { FirstVertex : int          // absolute index into the actor's combined vertex buffer
      VertexCount : int
      HasNormalDeltas : bool
      PositionOffset : int       // offset in float32s into the data file
      NormalOffset : int }

[<SymbolicExpansion>]
type MorphDefinition =
    { Name : string
      Targets : MorphTarget array }

[<SymbolicExpansion>]
type MorphManifest =
    { Version : int
      Data : string              // the data file, relative to the manifest
      Morphs : MorphDefinition array }

// One actor's morphs, loaded: the names (a morph's index is its array index) and the
// per-vertex offset buffer, uploaded once and shared by every instance of the asset.
type ActorMorphs =
    { Names : string array
      Count : int
      Playback : Actor.MorphPlayback option
      Buffer : Gpu.Buffer }
    member this.AutomaticCount =
        match this.Playback with Some p -> p.AutomaticCount | None -> 0

// ── portraits (spec 038) ──

/// The portrait paths an actor manifest declares, one per expression. Five **named** fields
/// rather than an emotion-keyed map, because this module is compiled before the dialogue one
/// (which owns `Emotion`) and because it is the reference's own shape. An absent field parses
/// to `null`.
[<SymbolicExpansion>]
type PortraitPaths =
    { Neutral : string
      Happy : string
      Sad : string
      Angry : string
      Surprised : string }

/// The portraits an actor declares, loaded once and shared by every instance of the asset.
type ActorPortraits =
    { Neutral : Texture.Texture
      Happy : Texture.Texture
      Sad : Texture.Texture
      Angry : Texture.Texture
      Surprised : Texture.Texture }

type ActorAsset =
    { Id : string
      Name : string
      ModelPath : string
      Bounds : Gltf.Bounds
      Mesh : Mesh.Mesh
      Model : Actor.ActorModel
      Morphs : ActorMorphs option
      /// The actor's portraits, one per expression, loaded once (spec 038). `None` when the
      /// manifest declares no `[Portraits …]` block, which is legal: such a character simply
      /// cannot speak a portrait line.
      Portraits : ActorPortraits option
      /// The actor's sway chains (spec 091), resolved against its skeleton once and shared by every
      /// instance. A chain that could not resolve was reported and dropped at load, so this holds only
      /// usable chains — `[||]` when the manifest declares none, which is the common case.
      SwayChains : Sway.SwayChainDef array }

// ── pure loaders ──

// The manifest version this loader understands.
[<Literal>]
let MorphManifestVersion = 1

/// The directory an actor's textures resolve from: the manifest's declared root-relative directory
/// when present, otherwise the model's own directory.
let textureDirectory (modelDirectory: string) (declared: string) : string =
    if System.String.IsNullOrEmpty declared then modelDirectory else declared

// Prime can default absent fields and collapse duplicates. Validate the original
// symbols before projecting them into records, with one namespace per record.
let private items path = function
    | Symbols (values, _) -> values
    | _ -> failwithf "morph manifest: expected a list at %s" path

let private recordFields path required document =
    let fields = System.Collections.Generic.Dictionary<string, Symbol>(System.StringComparer.Ordinal)
    for field in items path document do
        match field with
        | Symbols ([(Atom (name, _) | Text (name, _)); value], _) ->
            if not (fields.TryAdd(name, value)) then
                failwithf "morph manifest: duplicate field '%s' at %s" name path
        | _ -> failwithf "morph manifest: malformed field at %s" path
    for name in required do
        if not (fields.ContainsKey name) then
            failwithf "morph manifest: missing field '%s' at %s" name path
    fields

let private animatedFields = ["VertexCount"; "AutomaticCount"; "IqmSha256"; "DataSha256"; "Clips"]

let private validateAnimatedFields (root: System.Collections.Generic.Dictionary<string, Symbol>) =
    for name in ["Data"; "Morphs"] @ animatedFields do
        if not (root.ContainsKey name) then
            failwithf "morph manifest: missing field '%s' at root" name
    for i, morph in items "Morphs" root.["Morphs"] |> List.indexed do
        let path = sprintf "Morphs[%d]" i
        let fields = recordFields path ["Name"; "Targets"] morph
        for j, target in items (path + ".Targets") fields.["Targets"] |> List.indexed do
            let targetPath = sprintf "%s.Targets[%d]" path j
            let values = recordFields targetPath ["FirstVertex"; "VertexCount"; "PositionOffset"; "HasNormalDeltas"] target
            if symbolToValue<bool> values.["HasNormalDeltas"] && not (values.ContainsKey "NormalOffset") then
                failwithf "morph manifest: missing field 'NormalOffset' at %s" targetPath
    let clipFields = ["Index"; "Name"; "FirstFrame"; "FrameCount"; "Fps"; "SampleOffset"; "SampleCount"]
    for i, clip in items "Clips" root.["Clips"] |> List.indexed do
        recordFields (sprintf "Clips[%d]" i) clipFields clip |> ignore

let private readMorphHeader (text: string) =
    let document = scvalue<Symbol> text
    let root = recordFields "root" ["Version"] document
    match symbolToValue<int> root.["Version"] with
    | MorphManifestVersion ->
        for name in root.Keys do
            if List.contains name animatedFields then
                failwithf "morph manifest: v1 contains v2 field '%s'. Reconvert the matching IQM and sidecar." name
    | 2 -> validateAnimatedFields root
    | v -> failwithf "unsupported morph version %d" v
    symbolToValue<MorphManifest> document, document

// Legacy manual-only entry point.
let parseMorphManifest (text: string) : MorphManifest =
    let manifest, _ = readMorphHeader text
    if manifest.Version <> MorphManifestVersion then
        failwithf "morph manifest: unsupported version %d (expected %d)" manifest.Version MorphManifestVersion
    manifest

// The morphs a manifest actually describes: a morph with no targets describes nothing to
// displace, so it is absent rather than held at a weight that does nothing (spec 037 edge case).
let usableMorphs (manifest: MorphManifest) : MorphDefinition array =
    manifest.Morphs |> Array.filter (fun m -> m.Targets.Length > 0)

// Resolve a morph set against its data file into the dense per-vertex layout the vertex shader
// reads: for each morph m and vertex v, two vec4 samples — a position offset and a normal offset —
// at float index (v * morphCount + m) * 8. A target with no normal offsets packs a zero normal.
// Raises on a range outside the mesh, a data file too short for the offsets named, or more morphs
// than the vertex stage can weigh (Gpu.MorphsMax).
let buildMorphDeltas (morphs: MorphDefinition array) (data: float32 array) (vertexCount: int) : float32 array =
    let morphCount = morphs.Length
    if morphCount > Gpu.MorphsMax then
        failwithf "morph manifest: %d morphs exceeds the maximum of %d" morphCount Gpu.MorphsMax

    let deltas = Array.zeroCreate (vertexCount * morphCount * 8)
    for m in 0 .. morphCount - 1 do
        let morph = morphs.[m]
        for target in morph.Targets do
            if target.FirstVertex < 0 || target.VertexCount < 0 || target.FirstVertex + target.VertexCount > vertexCount then
                failwithf "morph manifest: morph '%s' has a target range [%d, %d) outside the mesh's %d vertices" morph.Name target.FirstVertex (target.FirstVertex + target.VertexCount) vertexCount

            for i in 0 .. target.VertexCount - 1 do
                let floatBase = ((target.FirstVertex + i) * morphCount + m) * 8
                let p = target.PositionOffset + i * 3
                if p < 0 || p + 2 >= data.Length then
                    failwithf "morph manifest: morph '%s' position offsets run past the data file (%d floats)" morph.Name data.Length
                deltas.[floatBase] <- data.[p]
                deltas.[floatBase + 1] <- data.[p + 1]
                deltas.[floatBase + 2] <- data.[p + 2]

                if target.HasNormalDeltas then
                    let n = target.NormalOffset + i * 3
                    if n < 0 || n + 2 >= data.Length then
                        failwithf "morph manifest: morph '%s' normal offsets run past the data file (%d floats)" morph.Name data.Length
                    deltas.[floatBase + 4] <- data.[n]
                    deltas.[floatBase + 5] <- data.[n + 1]
                    deltas.[floatBase + 6] <- data.[n + 2]

    deltas

/// The five portrait fields, paired with their names, so a gap can be named in the failure.
let portraitValues (p: PortraitPaths) : (string * string) list =
    [ "Neutral", p.Neutral
      "Happy", p.Happy
      "Sad", p.Sad
      "Angry", p.Angry
      "Surprised", p.Surprised ]

/// A portrait set is all-or-nothing: a `[Portraits …]` block with some expressions declared and
/// others not is a broken asset, reported at load naming what is missing (FR-006, SC-008). A set
/// with no paths at all is not a failure — the caller treats it as "declares no portraits" — and
/// is not this function's concern.
let requireComplete (p: PortraitPaths) : unit =
    let values = portraitValues p
    let empty = values |> List.filter (fun (_, v) -> System.String.IsNullOrEmpty v)
    if empty.Length > 0 && empty.Length < values.Length then
        let missing = empty |> List.map fst |> String.concat ", "
        failwithf "actor portraits: the declared set is missing %s" missing

[<SymbolicExpansion>]
type ClipBlock =
    { Index : int
      Name : string
      FirstFrame : int
      FrameCount : int
      Fps : float32
      SampleOffset : int
      SampleCount : int }

[<SymbolicExpansion>]
type AnimatedManifest =
    { Version : int
      Data : string
      Morphs : MorphDefinition array
      VertexCount : int
      AutomaticCount : int
      IqmSha256 : string
      DataSha256 : string
      Clips : ClipBlock array }

let readCompanion text =
    let header, document = readMorphHeader text
    match header.Version with
    | 1 -> header, None
    | 2 -> header, Some (symbolToValue<AnimatedManifest> document)
    | v -> failwithf "unsupported morph version %d" v

let digest (bytes: byte array) =
    System.Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData bytes)

// Validate against the original table. The decoded draw meshes omit absolute vertex ranges.
let resolvePlayback (doc: AnimatedManifest) (iqm: byte array) (anims: Iqm.Anim array) vertexCount (bytes: byte array) : Actor.MorphPlayback =
    let require ok label = if not ok then failwithf "invalid morph companion: %s" label
    require (doc.Version = 2 && doc.IqmSha256 = digest iqm && doc.DataSha256 = digest bytes) "file identity"
    let n = doc.AutomaticCount
    let count = doc.Morphs.Length
    require (n > 0 && n <= count && count <= Gpu.MorphsMax) "automatic count"
    require (vertexCount > 0 && doc.VertexCount = vertexCount && int64 vertexCount * int64 count * 32L <= int64 System.Array.MaxLength) "vertex count"
    require (anims.Length > 0 && doc.Clips.Length = anims.Length) "clip table"
    let field i = System.BitConverter.ToInt32(iqm,i)
    let start = field 40
    require (field 48 = vertexCount && start >= 0 && field 36 > 0 && int64 start + 24L * int64 (field 36) <= int64 iqm.Length) "IQM mesh table"
    let meshes = Set.ofSeq (seq { for i in 0 .. field 36 - 1 -> field (start+i*24+8), field (start+i*24+12) })
    require (bytes.Length % 4 = 0) "alignment"
    let data = Array.init (bytes.Length / 4) (fun i -> System.BitConverter.ToSingle(bytes, i*4))
    require (Array.forall System.Single.IsFinite data) "non-finite data"
    let blocks = ResizeArray<int * int>()
    let claim name offset size =
        require (offset >= 0 && size > 0L && int64 offset + size <= int64 data.Length) name
        blocks.Add(offset, offset + int size)
    let names = System.Collections.Generic.HashSet<string>()
    for morph in doc.Morphs do
        require (not (System.String.IsNullOrWhiteSpace morph.Name) && names.Add morph.Name && morph.Targets.Length > 0) "control name or targets"
        let mutable last = 0
        for t in Array.sortBy (fun (t: MorphTarget) -> t.FirstVertex) morph.Targets do
            require (t.FirstVertex >= last && t.VertexCount > 0 && t.FirstVertex <= vertexCount - t.VertexCount && meshes.Contains(t.FirstVertex,t.VertexCount)) morph.Name
            last <- t.FirstVertex + t.VertexCount
            claim morph.Name t.PositionOffset (3L * int64 t.VertexCount)
            if t.HasNormalDeltas then claim morph.Name t.NormalOffset (3L * int64 t.VertexCount)
    names.Clear()
    for i in 0 .. anims.Length - 1 do
        let clip, anim = doc.Clips.[i], anims.[i]
        require (clip.Index = i && clip.Name = anim.Name && names.Add clip.Name && not (System.String.IsNullOrWhiteSpace clip.Name)
                 && clip.FirstFrame = anim.FirstFrame && clip.FirstFrame >= 0 && clip.FrameCount = anim.NumFrames
                 && clip.FrameCount > 0 && clip.Fps = anim.FrameRate && System.Single.IsFinite clip.Fps && clip.Fps > 0f
                 && int64 clip.SampleCount = int64 n * int64 clip.FrameCount) clip.Name
        claim clip.Name clip.SampleOffset (int64 clip.SampleCount)
        for j in clip.SampleOffset .. clip.SampleOffset + clip.SampleCount - 1 do
            require (data.[j] >= 0f && data.[j] <= 1f) clip.Name
    let mutable cursor = 0
    for first, limit in Seq.sort blocks do
        require (first = cursor) "overlap or gap"
        cursor <- limit
    require (cursor = data.Length) "trailing data"
    { AutomaticCount = n
      Samples = doc.Clips |> Array.map (fun c -> Array.sub data c.SampleOffset c.SampleCount) }
