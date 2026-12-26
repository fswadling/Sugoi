# Contract: Startup BC7/BC5 capability check

**Feature**: `110-gpu-texture-compression` | **Date**: 2026-12-26 | **FRs**: FR-004, SC-004

## Probe (`render/Gpu.fs`)

```fsharp
[<Struct>]
type TextureCapability =
    { DeviceName : string
      SupportsBc7 : bool
      SupportsBc5 : bool }
```

- `DeviceName`: `SDL_GetGPUDeviceProperties(device)` → `GetStringProperty(props,
  "SDL.gpu.device.name", "unknown device")`.
- `SupportsBc7`: `SDL_GPUTextureSupportsFormat(device, BC7RGBAUnorm, TextureType2D, Sampler)` and
  `SDL_GPUTextureSupportsFormat(device, BC7RGBAUnormSRGB, TextureType2D, Sampler)`.
- `SupportsBc5`: `SDL_GPUTextureSupportsFormat(device, BC5RGUnorm, TextureType2D, Sampler)`.
- Validation-only override: if `FFS_SIMULATE_GPU_CAPS` is `both`, `bc7`, `bc5` or `none`, the
  corresponding booleans are replaced (`both` = true/true, `bc7` = true/false, `bc5` = false/true,
  `none` = false/false). The real device name is still read. The override only feeds the decision
  below; it never enables a fallback path.

## Pure decision

`capabilityFailure : TextureCapability -> string option`

- Returns `None` iff `SupportsBc7 && SupportsBc5`.
- Otherwise returns exactly one message containing:
  - the device name (`DeviceName`);
  - both requirements named: `BC7` and `BC5`;
  - every missing format, in the order `BC7`, `BC5` (e.g. `missing: BC7`, `missing: BC5`,
    `missing: BC7, BC5`).

Required message shape:

```
texture compression requires hardware sampling support for BC7 and BC5 on the selected GPU device '<DeviceName>'; missing: <list>
```

## Startup behaviour (`Shell.fs`)

- Runs immediately after `SDL.CreateGPUDevice`, before `ClaimWindowForGPUDevice`, pipeline
  creation, `SharedState.create`, or any asset scan/load.
- On `Some message`: write the message to **stderr** (via `Diagnostics.reportf`), destroy the GPU
  device and window, quit SDL, and return exit code **1** (non-zero).
- On `None`: continue normal startup unchanged.
- No compatibility mode, partial compression, software emulation, or uncompressed fallback is
  offered.
- Both editor and play modes use this one startup path. There is no separate editor/game launch
  mode in the current executable, so four runtime executions (one per support combination) cover
  all eight SC-004 cases; if distinct launch targets are ever added, each target repeats the same
  four-combination matrix.

## Verification matrix

| SupportsBc7 | SupportsBc5 | Result |
|---|---|---|
| true | true | startup proceeds; scene assets may load |
| true | false | stderr names device, BC7 and BC5 requirements, `missing: BC5`; exit 1 |
| false | true | stderr names device, BC7 and BC5 requirements, `missing: BC7`; exit 1 |
| false | false | stderr names device, BC7 and BC5 requirements, `missing: BC7, BC5`; exit 1 |

The matrix is applied identically to the editor and game modes through the shared startup path
(four combinations; each execution covers both modes, yielding the eight SC-004 cases).
