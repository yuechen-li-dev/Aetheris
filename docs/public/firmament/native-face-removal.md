# Native face removal

Use a final `Remove` declaration to suppress a named feature on a Firmament
body. The compiler binds the target, checks that the remaining features keep
their resolved supports and extents, and materializes the resulting model once.

In this example, the hole is part of the source and is suppressed before the
block is built. [Through-hole fixture](../../../fixtures/Regression/Edit/BrepBench/hole-deleted.firmament)

```firmament
Model HoleDeleted {
  units: mm
  Profile Stock = Rect2 { center: [10mm, 5mm]; size: [20mm, 10mm] }
  Compose Body {
    Base Blank { profile: Stock; from: 0mm; to: 10mm }
    Hole<Shaft> Bore { on: Top; center: Point2(10mm, 5mm); diameter: 6mm; end: ThroughAll }
  }
  Remove<Hole> CloseBore {
    target: Body.Bore
    within: { min: Point3(6mm, 1mm, 0mm); max: Point3(14mm, 9mm, 10mm) }
  }
}
```

- `Remove<Hole>` targets a named `Hole<Shaft>` in a prismatic Compose. Its
  `within` box must span the hole's axial extent and enclose its radius with
  positive clearance.
- [`Remove<Boss>`](../../../fixtures/Regression/Edit/BrepBench/boss-deleted.firmament)
  targets a named `Boss` in a prismatic Compose.
- [`Remove<Round>`](../../../fixtures/Regression/Edit/BrepBench/block-edge-round-deleted.firmament)
  targets a named longitudinal `EdgeFinish<Fillet>` on a profile extrusion,
  for example `target: Body.Round`. The profile's original corner is retained.

Use one removal at the end of the Model. Removal is refused when the model's
PMI would require rebinding. Build JSON reports the
`BeforeMaterialization` phase, an empty list of retired face IDs and the final
face count.

Use `Body.Side("profile:Section.Outer.Round")` to select a round authored
directly into an extrusion profile. A convex quarter-cylinder between
perpendicular sides and planar ends can be removed by editing the boundary.
Build JSON reports the `BoundaryEdit` phase and the retired face IDs.

For STEP sources, use the pinned
[imported through-hole revision](imported-feature-recognition.md) workflow.
