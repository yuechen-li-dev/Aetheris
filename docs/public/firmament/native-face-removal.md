# Native feature suppression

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

- `Remove<Cut>` targets a named `Remove` operation in a prismatic Compose.
  Use `target: [Body.LeftFlat, Body.RightFlat]` to suppress several cuts on
  the same body together.
  [Two-flat fixture](../../../fixtures/Regression/Edit/BrepBench/shaft-two-flats-deleted.firmament)
  A Concept Struct can supply the cut profile. Suppress the named operation
  that consumes it. [L-block step fixture](../../../fixtures/Regression/Edit/BrepBench/l-block-step-deleted.firmament)
- `Remove<Groove>` targets a named `Groove<Rectangular>` or
  `Groove<Semicircular>` on a Cylinder.
  [Shaft groove fixture](../../../fixtures/Regression/Edit/BrepBench/shaft-round-groove-deleted.firmament)
- In axial Compose, `Remove<Groove>` takes the contiguous `Face` traces of
  an outer-wall recess. Both adjoining traces must use the same cylindrical or conical
  Concept support. The compiler continues that support across the groove's
  interval and binds the resulting section before creating the solid.
  [Frustum groove fixture](../../../fixtures/Regression/Edit/BrepBench/frustum-ring-groove-deleted.firmament)
- `Remove<Hole>` targets a named `Hole<Shaft>` in a prismatic Compose. Its
  `within` box must span the hole's axial extent and enclose its radius with
  positive clearance.
- [`Remove<Boss>`](../../../fixtures/Regression/Edit/BrepBench/boss-deleted.firmament)
  targets a named `Boss` in a prismatic Compose.
- [`Remove<Round>`](../../../fixtures/Regression/Edit/BrepBench/block-edge-round-deleted.firmament)
  targets a named `EdgeFinish<Fillet>` or a named `Round(radius) as Name` stage
  in a revolve's profile. The original corner is retained.
  An axial junction fillet can span two angular seams. Suppressing its name
  restores the sharp rim split at both seams.
  [Turned junction fixture](../../../fixtures/Regression/Edit/BrepBench/double-frustum-turned-rounds-deleted.firmament)
- [`Remove<Chamfer>`](../../../fixtures/Regression/Edit/BrepBench/block-bevel-deleted.firmament)
  targets a named `EdgeFinish<Chamfer>`.
- In axial Compose, `Remove<Chamfer>` can target the conical trace between
  an inward planar seat and a coaxial dome. The compiler restores the shared
  circle on the seat and sphere.
  [Ball-on-plate bevel fixture](../../../fixtures/Regression/Edit/BrepBench/ball-on-plate-root-bevel-deleted.firmament)
- `Remove<Cut>` can target the disk trace of a clipped sphere, restoring
  the complete sphere, or the named side flat of a clipped frustum, restoring
  both end disks and the full conical wall.
  [Sphere fixture](../../../fixtures/Regression/Edit/BrepBench/ball-flat-deleted.firmament)
  [Frustum fixture](../../../fixtures/Regression/Edit/BrepBench/frustum-flat-deleted.firmament)

Use `target: Body.Rim` for one finish, or
`target: [Body.BaseRound, Body.TopRound]` to suppress several finishes of
the same kind on one body.
[Two-rim fixture](../../../fixtures/Regression/Edit/BrepBench/cylinder-both-rims-rounds-deleted.firmament)

Use one suppression declaration at the end of the Model. Suppression is refused when the model's
PMI would require rebinding. Build JSON reports the
`BeforeMaterialization` phase, an empty list of retired face IDs and the final
face count.

Use `Body.Side("profile:Section.Outer.Round")` to select a round authored
directly into an extrusion profile. A convex quarter-cylinder between
perpendicular sides and planar ends can be removed by editing the boundary.
Build JSON reports the `BoundaryEdit` phase and the retired face IDs.

For STEP sources, use the pinned
[imported through-hole revision](imported-feature-recognition.md) workflow.

## Replace a countersink with a shaft

Use `Replace` to change a named countersunk hole in a prismatic Compose
to a shaft. Keep the hole's name, center, diameter, support, and axial
span. The replacement binds before materialization and keeps the bore's
identity for the resulting model.
[Countersink fixture](../../../fixtures/Regression/Edit/BrepBench/countersink-deleted.firmament)

```firmament
Replace Body.Bore with Hole<Shaft> Bore {
  on: Top
  center: Point2(10mm, 5mm)
  diameter: 4mm
  end: ThroughAll
}
```

## Change a composed cutter

Use a typed Template and `with` when the edit changes the dimensions of the
cut. Two overlapping prismatic cuts can share a single opening. Increasing
their common radius preserves the centers and resolves their overlap before
the plate is materialized.
[Merged bores fixture](../../../fixtures/Regression/Edit/BrepBench/holes-widened-until-merged.firmament)

A blind bore can use two cutter spans with a common radius at their join.
Setting the lower span's draft to zero restores the square floor at the
original depth.
[Blind bore floor fixture](../../../fixtures/Regression/Edit/BrepBench/blind-bore-floor-bevel-deleted.firmament)
