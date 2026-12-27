# Sweep

Sweep transports a constant section along a path. Use `Diameter` for a
circular wire or `Profile` for a polygonal section. `join: Miter` joins
straight runs at sharp corners.

```firmament
Concept Path Centerline {
    Start: Point2(0mm, 0mm)
    Heading: 90deg
    Line LeftLeg { Length: 25mm }
    Arc Return { Radius: 6mm; Turn: -180deg }
    Line RightLeg { Length: 25mm }
}
Sweep Wire {
    Path: Centerline
    Diameter: 1.2mm
    Material: Standard.Materials.StainlessSteel.304_Annealed
}
```

`Diameter` is canonical and must be a positive finite `Length`. The sweep uses
the same Concept Path frontend as profiles for line and arc paths.

## Circular sweeps on a cubic

`Sweep Body { path: Layout.Centerline; diameter: 16mm }` can use one open
exact cubic `Curve3` in world coordinates. The disk stays perpendicular to
the centerline. The solid has planar caps and four non-rational spline
wall patches fitted to the sweep. The compiler checks sampled curvature
and section separation and rejects paths that exceed the fitting budget.
This route takes a constant `Diameter` and caps the two ends as solid disks.
See the [planar fixture](../../../fixtures/Regression/Spline/BrepBench/pipe-on-planar-cubic.firmament)
and the [spatial fixture](../../../fixtures/Regression/Spline/BrepBench/pipe-on-twisted-cubic.firmament).

## Polygonal bends and hollow ducts

The [square duct elbow](../../../fixtures/Canonical/Features/Sweep/square-duct-elbow.firmament)
uses a square profile and a quarter-circle path.

```firmament
Model SquareDuctElbow {
    units: mm
    Profile Section = Square2 { center: [0mm, 0mm]; size: 18mm }

    Path Centerline {
        start: Point2(30mm, 0mm)
        heading: 90deg
        Arc Bend { radius: 30mm; turn: 90deg }
    }

    Sweep<Hollow> Duct {
        path: Centerline
        profile: Section
        wallThickness: 2mm
    }
}
```

For a solid, write `Sweep` and omit `wallThickness`. For a duct, `Sweep<Hollow>`
insets the convex profile by the wall thickness and carries both boundaries
along the bend. The two ends have solid rims around the open bore.

Author the section in local XY with a single line-only outer loop. The path
places local +X radially outward and local +Y upward. The section must stay
clear of the bend axis and the inset must leave a nonempty opening. The
polygonal form accepts one clockwise or counterclockwise open circular arc in
world XY. It rejects multi-segment paths, preplaced profiles, and authored holes.

## Miter joins

`join: Miter` cuts adjoining runs at the plane that bisects their directions.
The runs share the boundary of that cut and form one enclosed body.

```firmament
Model MiteredElbow {
    units: mm
    Profile Section = Square2 { center: [0mm, 0mm]; size: 10mm }

    Path Centerline {
        start: Point2(0mm, 0mm)
        heading: 0deg
        Line First { length: 40mm }
        Line Second { turn: 120deg; length: 40mm }
    }

    Sweep Elbow { path: Centerline; profile: Section; join: Miter }
}
```

For a polygonal section, author one outer loop in local XY. At each run,
local +X points to the right along the path and local +Y points up. Use
`Close` on the XY path to make a continuous frame without end caps. Circular
sections use `diameter` and an open `path` or `points` list. Each entry in
`points` specifies three lengths and consecutive points define straight runs in
3D. Oblique joints on a circular sweep share an elliptical edge.

Miter joins reject hollow sections, arcs, path reversals, cuts that meet
inside a run, and nonadjacent runs without sufficient clearance. See the
[picture frame](../../../fixtures/Canonical/Features/Sweep/mitered-picture-frame.firmament)
and [3D pipe](../../../fixtures/Canonical/Features/Sweep/mitered-pipe-on-cube-edges.firmament)
for complete examples.

## Sweeps along a Path3

`Sweep Body { path: lines.Supply; diameter: 2mm; bend: 10mm }` goes along a `Path3` of a layout, through any number of
corners in space, and `Sweep<Hollow>` with `wallThickness` makes a tube of it. See [paths](paths.md).

## Line and arc sweep limits

These hold for a planar `Path`.


Supported:

- one open planar XY path;
- ordered analytic `Line` and `Arc` segments;
- tangent, continuous joins;
- one constant circular section;
- analytic cylindrical and toroidal side faces;
- planar end caps and an enclosed solid;
- AP242 export and reimport.

Not supported:

- arbitrary 3D guide curves or non-XY planes;
- sharp corners or implicit fillets;
- closed paths;
- variable/multiple profiles, rails, lofts, twist laws, or user-controlled moving frames.

Arc bend radius must exceed the section radius. Nonadjacent path regions must remain at least one wire diameter apart, plus `MinimumGap` when supplied. Line/line clearance is exact. Arc-involving clearance uses a deterministic conservative chord witness and is intentionally obvious-overlap coverage, not a complete general curve-distance proof.

Invalid paths fail before topology construction with segment-specific diagnostics. See the canonical [Sweep fixtures](../../../fixtures/Canonical/Features/Sweep/) and focused [invalid fixtures](../../../fixtures/Invalid/Sweep/).
