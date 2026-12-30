module OutlinerTests

open System.Runtime.InteropServices
open Xunit
open Entity
open SlotMap

// The native ImGui hash used to derive a widget's ID from its label (cimgui's igImHashStr).
[<DllImport("cimgui", EntryPoint = "igImHashStr", CallingConvention = CallingConvention.Cdecl)>]
extern uint32 imHashStr (string data, unativeint dataSize, uint32 seed)

let private layer (name: string) (state: LayerState) : EnvironmentLayer =
    { Id = 3u
      Name = name
      AssetId = "room"
      Placement = transformIdentity
      Settings = TestSupport.testLayerSettings
      Link = Linked
      PartEpoch = 1u
      Parts = SlotMap<Prop>(1u)
      PartMotions = Map.empty
      SourceRevision = 0UL
      State = state
      Wanted = true
      ProximityDwellSeconds = 0.0f }

[<Fact>]
let ``a layer row keeps its ImGui id when its name, state or selection changes`` () =
    let before = Outliner.layerRowLabel (layer "Room" Unloaded) false
    let after = Outliner.layerRowLabel (layer "Renamed" Active) true
    Assert.NotEqual<string>(before, after)
    let expectedId = imHashStr ("layer_3", 0un, 0u)
    Assert.Equal(expectedId, imHashStr (before, 0un, 0u))
    Assert.Equal(expectedId, imHashStr (after, 0un, 0u))
