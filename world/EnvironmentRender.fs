module EnvironmentRender

// Static (unskinned) renderer data for environments and props. `EnvironmentRender`
// is the per-instance state owned inline by an environment part or prop entity; the
// shared per-asset data lives on `EnvironmentAsset.EnvironmentAsset`. It records
// which contiguous range of the asset's static submeshes this instance uses and its
// orientation; `world/render/EnvironmentBatch.fs` reads these fields to batch one instanced
// draw per distinct submesh.

open System.Numerics
open EnvironmentAsset

// ── per-instance state ──

[<Struct>]
type EnvironmentRender =
    { Asset : EnvironmentAsset.EnvironmentAsset
      OrientationMatrix : Matrix4x4
      SubmeshIndex : int
      SubmeshCount : int
      Bounds : Gltf.Bounds   // local-space box of the rendered submesh range (spec 113)
      Slice : Surface.ResolvedEntry array }   // resolved per-submesh technique and instance vectors (spec 123)

// ── lifecycle ──

/// The exact world matrix used by both rendering and paint targeting: local model transform,
/// then asset orientation, then the owning layer placement. Kept as a full matrix (no TRS
/// decomposition) so rotated parts inside non-uniformly scaled layers keep shear.
let worldMatrix (model: Matrix4x4) (renderer: EnvironmentRender) (layerPlacement: Matrix4x4) : Matrix4x4 =
    model * renderer.OrientationMatrix * layerPlacement

let create (asset: EnvironmentAsset.EnvironmentAsset) (orientation: Quaternion) (submeshIndex: int) (submeshCount: int) (bounds: Gltf.Bounds) : EnvironmentRender =
    { Asset = asset
      OrientationMatrix = Matrix4x4.CreateFromQuaternion(orientation)
      SubmeshIndex = submeshIndex
      SubmeshCount = submeshCount
      Bounds = bounds
      Slice = Array.empty }
