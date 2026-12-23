# Tools

Asset-authoring scripts. None are needed to build or run Sugoi.

| Script | Purpose |
|---|---|
| `iqm_export_with_morphs.py` | Blender 4.1+ add-on: export an IQM (or IQE) and, when the model has shape keys, `morphs.json` + `morphs.bin`. |
| `gltf_to_iqm.py` | Convert a skinned `.gltf` to IQM v2 without Blender (geometry, joints, animations). |
| `extract_gltf_morphs.py` | Extract shape-key deltas from a `.gltf` into `morphs.json` + `morphs.bin`. |
| `morphs_to_sugoi.py` | Convert `morphs.json`/`morphs.bin` into Sugoi's `.morphs` + `.morphs.bin`, choosing up to eight morphs. |

## Install the Blender exporter

1. Use Blender 4.1 or newer.
2. **Edit → Preferences → Add-ons → Install…**, choose `tools/iqm_export_with_morphs.py`,
   and enable **Export Inter-Quake Model + Morph Sidecars**.
3. **File → Export → Inter-Quake Model + Morphs**.

The exporter writes the IQM, and (for a model with shape keys) `morphs.json` and
`morphs.bin` next to it. Exporting `.iqm` directly does not need the IQM compiler;
the upstream `iqm` kit's compiler is only for IQE/SMD/MD5/OBJ inputs.

## Convert a glTF directly

`gltf_to_iqm.py` needs no Blender and no third-party packages. It writes one IQM
mesh per glTF primitive (mesh names from the mesh node, so a node called `Face`
still gets the face light), maps glTF's Y-up axes to IQM's Z-up axes, and
resamples every animation at its source frame rate.

```sh
python3 tools/gltf_to_iqm.py assets/actors/Shinji/Shinji.gltf \
    -o assets/actors/Shinji/Shinji.iqm
```

Morph targets are not part of an IQM. Extracting them from the same glTF needs
`--z-up`, so the deltas land in the same axes as the converted model:

```sh
python3 tools/extract_gltf_morphs.py assets/actors/Shinji/Shinji.gltf --z-up \
    --json-out assets/actors/Shinji/morphs.json \
    --bin-out assets/actors/Shinji/morphs.bin
python3 tools/morphs_to_sugoi.py assets/actors/Shinji/morphs.json \
    assets/actors/Shinji/Shinji.iqm \
    --morphs Fcl_ALL_Neutral,Fcl_ALL_Joy,Fcl_ALL_Angry,Fcl_ALL_Sorrow,Fcl_ALL_Surprised,Fcl_ALL_Fun,Fcl_EYE_Close,Fcl_MTH_A \
    -o assets/actors/Shinji/shinji.morphs
```

A Blender export and this conversion produce the same shape of IQM; choose one
authoring path per model.

## Animated Blender corrections

Bake permanent fits into the base yourself before export. Use a dedicated directory
for each actor. Select the rig and all participating meshes, enable modifiers and
morph sidecars, and specify full action names, for example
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
group there are seven manual slots left. More than eight automatic groups requires
reworking the source controls. Use `--list-morphs` to inspect membership, empty
targets and available capacity. With v2, `--morphs` names only manual controls.
Omit it to request all usable manual controls, or use `--automatic-only` for none.
An unknown, repeated, empty or automatic manual selection fails.

The converter rejects animated tracks or clip ownership declared as v1, even in listing mode. Earlier animated intermediates without per-target position and normal hashes require a fresh Blender export. The converter checks these hashes before repacking, so swapped offsets cannot silently redirect an automatic correction.

Deploy the new IQM and both converted files together. Regenerate both sidecars
after any IQM change. Version 2 verifies the exact file hashes and clip table.
The glTF workflow and manual v1 assets keep their existing format. Run
`python3 -m unittest discover -s tools/tests` and see
[feature validation](../specs/106-animated-morph-targets/quickstart.md) for
background Blender and runtime checks.

## Convert morph sidecars for Sugoi

Sugoi reads an s-expression morph manifest plus its packed data file, with
absolute vertex ranges. The exporter's JSON addresses per-mesh ranges, so it
needs converting:

```sh
python3 tools/morphs_to_sugoi.py \
    assets/actors/Akane/morphs.json \
    assets/actors/Akane/Akane.iqm \
    --morphs Fcl_ALL_Joy,Fcl_EYE_Close \
    -o assets/actors/Akane/akane.morphs
```

- `--list-morphs` shows what the exporter produced.
- In v1, without `--morphs`, every morph is used; this fails if there are more than
  eight, because the shader has eight weight slots.
- The order passed to `--morphs` is the manual order in the manifest (and therefore the
  morph indices the Inspector and cues use).
- Models without morphs need only the `.iqm`.

The manifest is referenced from the actor manifest:

```text
[[Id "akane"] [Name "Akane"] [Model "actors/Akane/Akane.iqm"] [Morphs "actors/Akane/akane.morphs"]]
```

`morphs.json`/`morphs.bin` are intermediates and are ignored under `assets/`.
The engine's output, `<name>.morphs.bin`, is also matched by the `*.bin` rule;
use `git add -f` if you version it with its model.

`extract_gltf_morphs.py` numbers meshes by flattened glTF primitive order.
must match the IQM's mesh order; `morphs_to_sugoi.py` checks each target's
vertex count against the IQM mesh and fails loudly on a mismatch. The Blender
exporter does not have this caveat: its IQM and sidecars come from one export.

## Provenance

`iqm_export_with_morphs.py` is Lee Salzman's public-domain IQM Blender exporter,
extended with morph-sidecar output. `extract_gltf_morphs.py` and the original
versions of both scripts come from the `odin-game` project. The upstream IQM
developer kit (exporter, compiler and format description) is MIT-licensed.
`morphs_to_sugoi.py` is Sugoi-specific.
