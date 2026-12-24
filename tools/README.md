# Tools

Asset-authoring scripts. None are needed to build or run Sugoi.

| Script | Purpose |
|---|---|
| `iqm_export_with_morphs.py` | Blender 4.1+ add-on: export an IQM (or IQE) and, when the model has shape keys, scratch `morphs.json` + `morphs.bin`. |
| `gltf_to_iqm.py` | Convert a skinned `.gltf` to IQM v2 without Blender (geometry, joints, animations). |
| `extract_gltf_morphs.py` | Extract scratch shape-key deltas from a `.gltf` into `morphs.json` + `morphs.bin`. |
| `morphs_to_sugoi.py` | Embed `morphs.json`/`morphs.bin` into the IQM as a `SUGM` extension, choosing up to 128 controls. |

## Install the Blender exporter

1. Use Blender 4.1 or newer.
2. **Edit → Preferences → Add-ons → Install…**, choose `tools/iqm_export_with_morphs.py`,
   and enable **Export Inter-Quake Model + Morph Data**.
3. **File → Export → Inter-Quake Model + Raw Morphs**.

The exporter writes the IQM, and (for a model with shape keys) scratch `morphs.json` and
`morphs.bin` next to it for `morphs_to_sugoi.py`. Exporting `.iqm` directly does
not need the IQM compiler; the upstream `iqm` kit's compiler is only for
IQE/SMD/MD5/OBJ inputs.

## Convert a glTF directly

`gltf_to_iqm.py` needs no Blender and no third-party packages. It writes one IQM
mesh per glTF primitive (mesh names from the mesh node, so a node called `Face`
still gets the face light), maps glTF's Y-up axes to IQM's Z-up axes, and
resamples every animation at its source frame rate.

```sh
python3 tools/gltf_to_iqm.py assets/actors/Shinji/Shinji.gltf \
    -o assets/actors/Shinji/Shinji.iqm
```

Morph targets are not part of the base IQM. Extracting them from the same glTF
needs `--z-up`, so the deltas land in the same axes as the converted model;
then the shared converter embeds them into the IQM:

```sh
python3 tools/extract_gltf_morphs.py assets/actors/Shinji/Shinji.gltf --z-up \
    --json-out assets/actors/Shinji/morphs.json \
    --bin-out assets/actors/Shinji/morphs.bin
python3 tools/morphs_to_sugoi.py assets/actors/Shinji/morphs.json \
    assets/actors/Shinji/Shinji.iqm \
    --morphs Fcl_ALL_Neutral,Fcl_ALL_Joy,Fcl_ALL_Angry,Fcl_ALL_Sorrow,Fcl_ALL_Surprised,Fcl_ALL_Fun,Fcl_EYE_Close,Fcl_MTH_A
```

A Blender export and this conversion produce the same shape of IQM; choose one
authoring path per model.

## Animated Blender corrections

Bake permanent fits into the base yourself before export. Use a dedicated directory
for each actor. Select the rig and all participating meshes, enable modifiers and
morph intermediates, and specify full action names, for example
`Akane | Idle,Akane | SitDown,Akane | SitIdle,Akane | StandUp`. A crop such as
`Akane | SitDown:20:45` starts at local frame zero. Omitted crop bounds use the corresponding
action endpoints. For example, `Akane | SitDown:20::30` runs from frame 20
through the end at 30 fps. Invalid explicit bounds and rates stop animated
export. Keep Desk prefixes distinct.
The player still needs exact `Idle` and `Jog` clips.

Drivers are evaluated on every exported skeletal frame. For direct keys, use a
KEY slot assigned to the shape-key datablock or matching its exact name. Another
option is a companion named `<action> | Keys | <object>` with one compatible
slot or legacy key curves. A slot assigned to a different owner is rejected
even when both objects have identically named keys. Use one binding per owner per clip. Unbound direct
channels contribute zero. Ambiguous associations, invalid drivers, changed
topology or missing pieces stop export. Inspect the named object, action and
modifier stack before retrying. Keep a copy of the last matched asset set.

Automatic groups require the same driving sources and agreement to 0.0001 on
every stored frame. The first member in object/key order provides the samples.
Independent controls stay separate even if their samples match. With one linked
group there are 127 manual slots left. More than 128 automatic groups requires
reworking the source controls. Use `--list-morphs` to inspect membership, empty
targets and available capacity. With v2, `--morphs` names only manual controls.
Omit it to request all usable manual controls, or use `--automatic-only` for none.
An unknown, repeated, empty or automatic manual selection fails.

The converter rejects animated tracks or clip ownership declared as v1, even in listing mode. Earlier animated intermediates without per-target position and normal hashes require a fresh Blender export. The converter checks these hashes before repacking, so swapped offsets cannot silently redirect an automatic correction.

The converter rewrites the IQM atomically and writes no sidecar. Regenerate the
embedded data after any IQM change. Version 2 sources verify their IQM/data
hashes and clip table before embedding. Run
`python3 -m unittest discover -s tools/tests` and see
[feature validation](../specs/109-embedded-morph-data/quickstart.md) for the
embedded format and runtime checks.

## Embed morph data into an IQM

`morphs_to_sugoi.py` is the single shared conversion step for every authoring
path. It reads the exporter's raw `morphs.json`/`morphs.bin` plus the base IQM,
validates the controls and targets, packs the sparse deformation and automatic
sample blocks, and appends a `SUGM` extension in place:

```sh
python3 tools/morphs_to_sugoi.py \
    assets/actors/Akane/morphs.json \
    assets/actors/Akane/Akane.iqm \
    --morphs Fcl_ALL_Joy,Fcl_EYE_Close
```

- The default output replaces the input IQM atomically; `-o`/`--out` writes a
distinct file (pass `--force` to overwrite it).
- `--list-morphs` shows what the exporter produced without writing anything.
- In v1, without `--morphs`, every usable manual morph is used, up to 128 total
  controls; v2 keeps required automatic controls first and `--morphs` selects
  only manual controls.
- The order passed to `--morphs` is the manual order (and therefore the morph
  indices the Inspector and cues use).
- Models without usable morphs keep the base IQM unchanged; a model already
  carrying `SUGM` is rejected rather than double-embedded.

The actor manifest references only the model; morph data lives inside it:

```text
[[Id "akane"] [Name "Akane"] [Model "actors/Akane/Akane.iqm"]]
```

`morphs.json`/`morphs.bin` are scratch intermediates ignored under `assets/`;
neither file needs to ship. The finished IQM is the only morph-bearing
deliverable. The current cast was migrated once from legacy IQM plus sidecar
pairs; see `specs/109-embedded-morph-data/migration-baseline.md`. Legacy
sidecars are no longer read and a manifest declaring `Morphs` fails at load.

`extract_gltf_morphs.py` numbers meshes by flattened glTF primitive order. That
must match the IQM's mesh order; `morphs_to_sugoi.py` checks each target's
vertex count against the IQM mesh and fails loudly on a mismatch. The Blender
exporter does not have this caveat: its IQM and intermediates come from one export.

## Provenance

`iqm_export_with_morphs.py` is Lee Salzman's public-domain IQM Blender exporter,
extended with raw morph-intermediate output. `extract_gltf_morphs.py` and the
original versions of both scripts come from the `odin-game` project. The upstream IQM
developer kit (exporter, compiler and format description) is MIT-licensed.
`morphs_to_sugoi.py` is Sugoi-specific.
