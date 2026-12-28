# Contract: School Material Rollout

This contract governs FR-006, FR-007 and FR-008 and success criteria SC-002 and SC-003.

## 1. Audit baseline

`specs/119-material-backface-culling/material-audit.csv` is the review baseline. It contains 409
double-sided material entries across the eight school exports:

- Midori School (`MidoriSchool`, `assets/environments/MidoriSchool/MidoriSchool.gltf`)
- Midori Pool (`MidoriPool`, `assets/environments/MidoriSchool/MidoriPool.gltf`)
- Classroom (`Classroom`)
- Infirmary (`Infirmary`)
- Art Room (`ArtRoom`)
- School Restrooms (`SchoolRestrooms`)
- School Library (`SchoolLibrary`)
- Gymnasium (`Gymnasium`)

The initial partitions are 122 single-sided candidates, 57 mixed-use entries and 230 other review
entries. Every one of the 409 entries must have a recorded disposition; the 57 mixed-use and 230
other review entries remain double-sided in this feature.

## 2. Decision record

The decision record contains one row for each of the 409 audited entries: the 122 candidates carry
a proposed disposition, and the 57 mixed-use and 230 other review entries are recorded as
`keep-double-sided`. The record is keyed by asset **and material name** (plus the affected object
names), not by material index alone, because a re-export may reorder indices or reuse names.

| Field | Meaning |
|---|---|
| `Asset` | School export name (for example `MidoriSchool`, `ArtRoom`) |
| `Material` | Material name from the glTF |
| `AuditedIndex` | Material index the audit used; informational only |
| `Disposition` | `approve` (change to single-sided), `keep-double-sided` or `defer` |
| `AffectedObjects` | Object/node names checked for the material |
| `Reason` | Geometry or visual reason; required for anything other than `approve` |
| `Source` | Maintained `.blend` file used |
| `Export` | Exported `.gltf` path |
| `VerifiedAfterExport` | Whether the decision survived a fresh export and reload |

A stale, missing or ambiguous audit match is `defer` and is reported; it is not guessed.

## 3. Approval gate

1. The implementation proposes dispositions after geometry checks (opaque, closed, consistently
   outward-facing) and matched visual checks from accessible directions.
2. Only after the author signs off the approved set may any `.blend` source or exported school
   glTF change.
3. Every material not approved stays double-sided. This preserves glass, foliage, thin sheets,
   signs, and any surface needed from both directions.

## 4. Source and export procedure

For each approved material:

1. Update the maintained Blender source material so the glTF exporter emits `doubleSided: false`
   (Blender writes `doubleSided = not use_backface_culling`, so set `use_backface_culling`), and
   record its source path in the decision record.
2. Re-export the asset through the maintained export path with its existing geometry, textures,
   placement and streaming settings, and record the export path in the decision record.
3. Confirm the exported JSON has `doubleSided: false` for the approved material and `true` for all
   other materials.
4. Load the re-exported asset in the scenario and verify the affected views again. Set
   `VerifiedAfterExport` only after this reload verification succeeds.

Do not patch exported `.gltf` JSON in place: re-export would discard it.

## 5. Verification checklist

- [ ] All 409 audit entries have a disposition; all 122 candidates are accounted for.
- [ ] Zero material declarations changed outside the approved set.
- [ ] Every approved decision is present in the maintained `.blend` source and the fresh export.
- [ ] Approved materials are `doubleSided: false`; mixed-use and other review entries remain
      `doubleSided: true`.
- [ ] Geometry, textures, node transforms, layer placement and streaming settings are unchanged.
- [ ] A fresh reload of the base school and all seven streamed layers shows no unintended missing
      surfaces or transparency regressions after two complete unload/reload cycles.
- [ ] At least one matched school view demonstrates zero visible back-face samples on approved
      solids while the double-sided control remains visible.
- [ ] Any deferred or ambiguous entry is reported with the reason.
