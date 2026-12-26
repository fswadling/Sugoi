module GpuCapabilityTests

open Xunit
open Gpu

let private capability bc7 bc5 : TextureCapability =
    { DeviceName = "Test GPU 9000"; SupportsBc7 = bc7; SupportsBc5 = bc5 }

[<Fact>]
let ``capability passes only when both BC7 and BC5 are supported`` () =
    Assert.True((capabilityFailure (capability true true)).IsNone)

[<Fact>]
let ``capability failure names the device both requirements and every missing format`` () =
    let bc7Only = capabilityFailure (capability true false)
    Assert.True(bc7Only.IsSome)
    let message7 = bc7Only.Value
    Assert.Contains("Test GPU 9000", message7)
    Assert.Contains("BC7 and BC5", message7)
    Assert.Contains("missing: BC5", message7)
    Assert.DoesNotContain("missing: BC7", message7)
    let bc5Only = capabilityFailure (capability false true)
    Assert.True(bc5Only.IsSome)
    let message5 = bc5Only.Value
    Assert.Contains("Test GPU 9000", message5)
    Assert.Contains("BC7 and BC5", message5)
    Assert.Contains("missing: BC7", message5)
    Assert.DoesNotContain("missing: BC5", message5)
    let neither = capabilityFailure (capability false false)
    Assert.True(neither.IsSome)
    let messageNone = neither.Value
    Assert.Contains("Test GPU 9000", messageNone)
    Assert.Contains("BC7 and BC5", messageNone)
    Assert.Contains("missing: BC7, BC5", messageNone)

[<Fact>]
let ``simulated capability parsing accepts the four validation combinations only`` () =
    Assert.Equal(Some (true, true), parseSimulatedCaps "both")
    Assert.Equal(Some (true, false), parseSimulatedCaps "bc7")
    Assert.Equal(Some (false, true), parseSimulatedCaps "bc5")
    Assert.Equal(Some (false, false), parseSimulatedCaps "none")
    Assert.Equal(Some (true, true), parseSimulatedCaps " BOTH ")
    Assert.Equal(None, parseSimulatedCaps "unsupported")
    Assert.Equal(None, parseSimulatedCaps "")
