# Environment layers review

[Feature 114](../specs/114-environment-layers/spec.md) · 26 December 2026

## Resolved — Undo restores layer order

[LayerRemove](../state/Command.fs#L57) records the original index. [Undo](../state/Undo.fs#L186) restores the layer through [indexed insertion](../world/Zone.fs#L1099), preserving the order of the other layers.

All three [regression cases](../test/SelectionTests.fs#L648) passed for first, middle and last removal. They cover undo, redo, second undo and a project serialization round trip. Verification was headless.

## Design observation — Shared prop representation

[EnvironmentLayer.Parts](../world/Entity.fs#L284) uses the same Prop type as standalone props. Each layer owns a separate collection, so its parts consume none of the zone's standalone prop capacity.

**Recommendation** — Keep the shared representation for now. Revisit a dedicated EnvironmentPart type if the two kinds develop different data requirements or invalid asset bindings become a recurring source of bugs.

## Separate follow-up — Character asset tests

The review run passed 978 of 983 tests. All five failures concerned character assets. No environment layer tests failed. The run used .NET 11 with major-version roll-forward because the targeted .NET 10 runtime was unavailable.

| Asset | Check | Expected | Observed | Failing tests |
| --- | --- | ---: | ---: | ---: |
| Akane | IQM vertex count | 20,005 | 40,793 | 2 |
| Akane | Morph control count | 8 | 57 | 2 |
| Natsuki | Automatic morph count | 1 | 20 | 1 |

Check the intended exports against [IqmTests](../test/IqmTests.fs), [ActorTests](../test/ActorTests.fs) and [AssetsTests](../test/AssetsTests.fs#L332) before changing either the assets or the expectations. The cause remains unconfirmed.
