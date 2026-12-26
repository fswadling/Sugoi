# Assets

Every asset is a directory holding a small s-syntax **manifest** (a `*.manifest` file). The asset
manager scans `assets/actors`, `assets/props`, `assets/environments` and `assets/audio`, reads each
manifest it finds, and loads the asset under its `Id`.

The `assets/` tree is **not tracked by git** (`assets/.gitignore`): payloads and their manifests are
local, copied or generated from the source distribution, so the repo carries code and specs rather
than large binaries. Editors that hide gitignored files can be told to show this tree via
`file_scan_inclusions` in `.zed/settings.json`.

## Panorama skies

A zone's `Panoramic` sky (spec 112) picks an image from `assets/skies/`. The folder is scanned
recursively at project load for `.png`, `.jpg`, `.jpeg`, `.bmp`, `.tga` and `.webp` files; no
manifest is needed. A zone stores the image's path **relative to the `assets/` root** (for example
`skies/classroom.png`), so the folder is shared by every zone and scenario.

A panorama must be a readable image with an exact 2:1 aspect ratio (width = 2 × height), where the
centre faces world horizontal forward `-Z`, the top is world up and the horizon is halfway down;
4096 × 2048 is the recommended authoring size. Rotation and brightness are authored per zone, not
in the image; editing them never recompresses or re-uploads the shared texture.

## Actor manifests

An actor manifest names the model, its texture root, and optionally a portrait set and
sway chains. Morph data lives inside the IQM model; a `Morphs` field is rejected.

```text
[[Id "akane"] [Name "Akane"] [Model "actors/Akane/Akane.iqm"]
 [Textures "actors/Akane/akane"]
 [Portraits [[Neutral "actors/Akane/portraits/AkaneNeutral.png"]
             [Happy   "actors/Akane/portraits/AkaneHappy.png"]
             [Sad     "actors/Akane/portraits/AkaneSad.png"]
             [Angry   "actors/Akane/portraits/AkaneAngry.png"]
             [Surprised "actors/Akane/portraits/AkaneSurprised.png"]]]]
```

| Field | Meaning |
|-------|---------|
| `Id` | The asset's id; defaults to the file stem. Used where an asset is named **directly** — the cue `AddActor` op, the Asset Browser. |
| `Name` | The actor's name; defaults to `Id`. **This is the name a person uses**, and the name a cue and a portrait line address her by. |
| `Model` | The IQM model path (required). |
| `Textures` | Optional root-relative texture directory; defaults to the model's directory. |
| `Portraits` | Optional — one image path per expression (`Neutral`, `Happy`, `Sad`, `Angry`, `Surprised`). |
| `Sway` | Optional — hair/cloth sway chains resolved against the model's skeleton. |

### The portrait contract

A portrait line (`Exposit`, kind *Portrait*) names a **speaker** and an expression, and the speaker is
resolved to an actor asset **by its `Name`**, matched exactly. So, for a character to speak a portrait
line:

1. give her actor asset a `Name` equal to the speaker string (`[Name "Akane"]`), and
2. declare its `Portraits`, one per expression.

Three consequences follow, and they are intentional:

- A character need not exist in the scene, or be bound to anything, to speak a portrait line — the
  speaker resolves against the discovered assets, not the world.
- Declaring **no** `[Portraits …]` block is legal: the actor simply cannot speak a portrait line.
- **A partial** set (some expressions, not all) is a broken asset and fails at load.
- If no asset is named for the speaker, the line is left undrawn and the Dialogue panel explains it —
  an expected authoring state, never a failure.

## Building IQM actor models

Sugoi loads IQM v2 models. The authoring tooling lives in `tools/`:

- `tools/iqm_export_with_morphs.py` — a Blender 4.1+ add-on that exports an IQM
  and, when the model has shape keys, scratch `morphs.json` + `morphs.bin`.
- `tools/gltf_to_iqm.py` — converts a skinned `.gltf` to an IQM without Blender
  (geometry, joints and animations).
- `tools/extract_gltf_morphs.py` — extracts scratch shape-key deltas from a
  `.gltf` when the morph data already exists in glTF form.
- `tools/morphs_to_sugoi.py` — embeds `morphs.json`/`morphs.bin` into the IQM as
  a `SUGM` extension, choosing up to 128 controls and writing no sidecar.

A glTF can be converted directly, without Blender:

```sh
python3 tools/gltf_to_iqm.py assets/actors/Shinji/Shinji.gltf \
    -o assets/actors/Shinji/Shinji.iqm
```

The converter maps glTF's Y-up axes to IQM's Z-up axes, so extract the morph
deltas from the same glTF with `--z-up`:

```sh
python3 tools/extract_gltf_morphs.py assets/actors/Shinji/Shinji.gltf --z-up \
    --json-out assets/actors/Shinji/morphs.json \
    --bin-out assets/actors/Shinji/morphs.bin
python3 tools/morphs_to_sugoi.py assets/actors/Shinji/morphs.json \
    assets/actors/Shinji/Shinji.iqm \
    --morphs Fcl_ALL_Neutral,Fcl_ALL_Joy,Fcl_ALL_Angry,Fcl_ALL_Sorrow,Fcl_ALL_Surprised,Fcl_ALL_Fun,Fcl_EYE_Close,Fcl_MTH_A
```

With the Blender exporter, convert and choose up to 128 morphs, in the order
they should appear:

```sh
python3 tools/morphs_to_sugoi.py \
    assets/actors/Akane/morphs.json \
    assets/actors/Akane/Akane.iqm \
    --morphs Fcl_ALL_Neutral,Fcl_ALL_Joy,Fcl_ALL_Angry,Fcl_ALL_Sorrow,Fcl_ALL_Surprised,Fcl_ALL_Fun,Fcl_EYE_Close,Fcl_MTH_A
```

The converter rewrites the IQM in place with the embedded `SUGM` extension and
writes no `.morphs` or `.morphs.bin` deliverable. The actor manifest names only
the model; its other fields are identity, paths, portraits, textures and sway:

```text
[[Id "akane"] [Name "Akane"] [Model "actors/Akane/Akane.iqm"]]
```

`--list-morphs` lists what the exporter produced without writing anything.
Without `--morphs`, every usable manual morph is used, up to 128 total controls.
A model with no morphs needs only the `.iqm`. The exporter's `morphs.json` and
`morphs.bin` are scratch intermediates; `morphs.json` is ignored by git and
neither file needs to ship. The finished IQM is the only morph-bearing
deliverable.

The existing cast was migrated once from its legacy IQM plus sidecar pairs; see
`specs/109-embedded-morph-data/migration-baseline.md` for the recorded comparison.
Sidecar packs are no longer read, and a manifest declaring `Morphs` fails at load.

## Audio manifests

An audio manifest names its source file and its **class**. Sounds live under `assets/audio/sounds`,
music under `assets/audio/music`; the manager scans `assets/audio` recursively and loads each
manifest under its `Id`.

```text
[[Name "Door Open"]  [File "audio/sounds/door-open.wav"]  [Kind "Sound"]]
[[Name "Town Theme"] [File "audio/music/town-theme.ogg"] [Kind "Music"]]
```

| Field | Meaning |
|-------|---------|
| `Id` | The asset's id; defaults to the manifest file stem. |
| `Name` | The asset's name; defaults to `Id`. |
| `File` | The source file, relative to `assets/` (required). |
| `Kind` | `Sound` or `Music` (required). |

A **Sound** is decoded and held in memory at startup, so it is ready to play; a **Music** track is
left on disk and only probed once, so a long track costs no memory until it is played (spec 086).
All of SDL_mixer's formats are accepted without per-format handling — WAV, OGG Vorbis, Opus, FLAC,
MP3 and the module/MIDI formats.
