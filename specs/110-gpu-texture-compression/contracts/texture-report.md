# Contract: Texture report (editor list + machine-readable TSV)

**Feature**: `110-gpu-texture-compression` | **Date**: 2026-12-26 | **FRs**: FR-005, FR-006, FR-010, SC-004

## Editor surface

A read-only **Texture report** collapsible section in the existing `Miscellaneous` panel:
- One line per resident texture (one row per `Loader.Textures` entry), in the same order as the
  TSV dump.
- Each line shows source path, role(s), dimensions, format, exact resident bytes (and MiB), and
  bypass reason when uncompressed.
- A total line sums the reported `bytes` (texture payloads only; geometry charges are excluded,
  matching SC-001's comparison scope).
- Lines are cached on the asset manager and rebuilt only when the texture table changes; drawing
  the panel allocates nothing while unchanged.

## Machine-readable dump

- **Trigger**: environment variable `FFS_TEXTURE_REPORT` holds a writable file path. When unset or
  empty, no file is written. When set, the file is written at the end of `Assets.scan` (eager
  actor/prop textures) and then rewritten from `Assets.pump` whenever the resident table changed
  since the last write (not every frame).
- **Format**: UTF-8, LF line endings, tab-separated values, one header line then one row per
  resident texture sorted by `(path, roles, format)` ordinal.

### Columns

| Column | Meaning | Values |
|---|---|---|
| `path` | Source path as resolved by the loader | any string; tabs/newlines replaced with a space |
| `roles` | Material role(s) sharing this resident | comma-separated subset of `albedo`, `emissive`, `metallic-roughness`, `normal`, `portrait` in that canonical order; `albedo` covers both spec "colour" and "colour-with-alpha" (alpha is preserved by BC7, not a separate role) |
| `width` | Source / level-0 width in texels | positive integer |
| `height` | Source / level-0 height in texels | positive integer |
| `mip_levels` | Number of mip levels resident | positive integer (`floor(log2(max(w,h))) + 1`) |
| `format` | Selected resident format | `BC7_SRGB`, `BC7_LINEAR`, `BC5_LINEAR`, `RGBA8_SRGB`, `RGBA8_LINEAR` |
| `revision` | Source content revision | lowercase hex SHA-256 of the source file stream |
| `bytes` | Exact GPU bytes for all levels of this representation | decimal integer |
| `bypass` | Reason compression was bypassed | empty when compressed; else `extra-channels`, `no-saving`, `out-of-scope` |

### Example

```tsv
path	roles	width	height	mip_levels	format	revision	bytes	bypass
assets/environments/Classroom/textures/blackboard01_NRM.png	normal	2048	2048	12	BC5_LINEAR	9f2c...	3735552	
assets/environments/Classroom/textures/book02_1.png	albedo	1024	1024	11	BC7_SRGB	1a7b...	1398104	
assets/environments/Classroom/textures/tiny_1x1.png	albedo	1	1	1	RGBA8_SRGB	5c00...	4	no-saving
```

## Guarantees

- Every row's `bytes` equals the independent per-level calculation for its format and dimensions
  (including partial edge blocks and 1×1 levels).
- `bypass` is non-empty iff `format` is `RGBA8_*`.
- Summing `bytes` over all rows equals the texture portion of `ResidentBytes` for the loaded set.
- A change to a source file, role or residency appears on the next dump write; unchanged content
  produces identical rows (revision is the only content-dependent field).
