# Paint fixtures (spec 127, extended spec 128)

The paint fixtures are deliberately **disposable**: tests create their projects, maps, blobs and
corrupt/missing payload files under temporary directories so no checked-in binary fixture can go
stale or collide between parallel test runs. This file records the generated inventory:

- layered shader declarations and scalar bindings (Roughness/Metallic Constant and Painted with
  Explicit or OriginalMaterial zero, decreasing/equal/range-validated endpoints);
- mixed-role two-slot targets and four-channel Red/Green Blend plus Blue/Alpha Independent maps;
- no-texture imported-base layered PBR targets with and without active bindings (empty texture
  library), and project-texture-base layered PBR targets with no added texture layer;
- registered scenario paint references carrying retained/disarmed channel roles and format 11
  manifests with declarations, bindings and paint-reference roles;
- staged/stale/cancelled-draft paint textures and preflight rollback/eviction fixtures;
- role-change refusal fixtures across live, registered, unloaded, inactive and damaged targets,
  including material-membership candidate disagreement;

- isolated and duplicated opaque props, two adjacent environment parts sharing a layered shader,
  and a non-uniformly scaled copy;
- an occluding opaque fixture and a transparent window fixture over a field;
- hidden and ambiguous environment parts (identical name and submesh range in one layer), plus
  editable/linked layer parts for rename/delete/reload round trips;
- zero-extent geometry, a rotated 20 × 10 m field footprint, and a part rotated inside a
  non-uniformly scaled layer;
- project texture resources with optional albedo/normal/roughness/metallic/emissive maps, including
  same-sized normal maps that individually select BC5 and RGBA8 linear, and a mixed-format normal
  array;
- malformed/missing/corrupt `paint/<hash>.splat` payloads and damaged paint references.

The reusable generators live in `test/PaintStoreTests.fs`, `test/PaintTargetTests.fs`,
`test/PaintToolTests.fs`, `test/PaintPersistenceTests.fs` and `test/TexturePanelTests.fs` (fixture
helpers).
