# Two-section loft

`Loft` makes a capped solid between two named 2D outlines. `Loft<Hollow>` derives inner outlines from a positive nominal thickness to make a thin-wall solid. Both forms use the G0 `SectionChain` ruled materializer and support STEP AP242.

## Polygons with different corner counts

Use `correspondence: Auto` on two parallel frames. In the [triangle-to-square example](../../../fixtures/Regression/Loft/triangle-to-square.firmament), the square has an extra corner opposite the triangle's hypotenuse. The loft splits that straight edge in half. Both section outlines stay exact.

```firmament
Loft Body {
    rearProfile: Inlet
    rearFrame: Lower
    frontProfile: Outlet
    frontFrame: Upper
    rule: Ruled
    correspondence: Auto
}
```

Run `aetheris section-chain inspect fixtures/Regression/Loft/triangle-to-square.firmament --json` to see the paired spans and their fractional intervals in `resolvedCorrespondence`. A decreasing interval means the edge is traversed in reverse. Build the solid with `aetheris build fixtures/Regression/Loft/triangle-to-square.firmament --out artifacts/local/transition.step`.

Each profile must have one closed loop of 3–64 straight spans. Omit `Reference`, `Thickness` and `Twist` for this form. Automatic matching considers cyclic starts and winding, then ranks ordered pairings by corner travel and edge distortion. It can split straight edges but cannot collapse them onto points. A pairing with a turn of 90° or more between corresponding edges is refused. For deliberate rotation use the [rotation along the span](#rotation-along-the-span) form where applicable.

When two pairings tie, use a [SectionChain](section-chains.md) with explicit seams or corresponding vertices to specify which features belong together. A crossing diagnostic identifies the spans and the approximate fraction of the distance between stations. Move the indicated corners or change the anchors before trying again.

## Explicit frames

```firmament
schema SectionChain
Model TwistedShell {
    Units: mm
    Concept Struct Stations {
        Lower: Plane { Origin: [0mm, 0mm, 0mm]; Normal: [0, 0, 1]; Up: [0, 1, 0] }
        Upper: Plane { Origin: [0mm, 0mm, 50mm]; Normal: [0, 0, 1]; Up: [0, 1, 0] }
    }
    Construction Plane LowerFrame { Trace: Stations.Lower }
    Construction Plane UpperFrame { Trace: Stations.Upper }
    Circle2 LowerCircle { Center: [0mm, 0mm] Radius: 25mm }
    Circle2 UpperCircle { Center: [0mm, 0mm] Radius: 25mm }
    Profile LowerOutline { Loop Outer { LowerCircle |> TraceLoop } }
    Profile UpperOutline { Loop Outer { UpperCircle |> TraceLoop } }

    Loft<Hollow> Shell {
        RearProfile: LowerOutline
        RearFrame: LowerFrame
        FrontProfile: UpperOutline
        FrontFrame: UpperFrame
        Thickness: 1mm
        Rule: Ruled
        Correspondence: CommonRay
        Reference: [1, 0, 0]
        Twist: 63deg
    }
}
```

For a filled solid, replace `Loft<Hollow> Shell` with `Loft Shell` and omit `Thickness` and `SeamGap`. The [solid witness](../../../fixtures/Canonical/SectionChain/solid-loft-common-ray.firmament) lofts a circle to a rotated ellipse and exports six closed faces.

`Rule: Ruled` makes each generator a straight segment between the sections. `Correspondence: CommonRay` pairs outline points by polar ray from each outline's center, projected from the world-space `Reference` direction into each section plane. This makes the pairing independent of how an ellipse's axes happen to be rotated or where its native parameter starts. `Twist` rotates the **front correspondence** relative to that reference; it does not rotate or move the front outline. It is available in both forms, defaults to `0deg`, and admits `-180deg..180deg`. Equal coaxial circular sections with `Twist: 63deg` form a ruled hyperboloid-like shell: for two radius-25 mm circles, the mid-height generator radius is `25 cos(31.5°) ≈ 21.316 mm`.

The materializer currently admits one outer loop per section, so the generated wall uses a narrow topological seam. `SeamGap` defaults to `0.1deg` and accepts `0.01deg..5deg`. The slit is explicit; it is not silently sewn shut. The major/minor axes are each reduced by `Thickness` at the inner ellipse, so thickness is nominal around an ellipse rather than an exact normal offset.

The [lamp shade](../../../fixtures/Canonical/ThreeDm/lamp-shade-loft.firmament) is the `Twist: 0deg` circle-to-tilted-ellipse case. The [63° witness](../../../fixtures/Canonical/SectionChain/hollow-loft-twist.firmament) exercises the optional twist. Both use `aetheris build <file> --out artifacts/local/<name>.step --json`; `aetheris section-chain build` also reports the underlying correspondence, pcurves, topology, and STEP reimport. A loft source may be an assembly part via `LoftFile<"relative-source.firmament">`.

## Circular guide

The [narrowing duct](../../../fixtures/Canonical/SectionChain/narrowing-bend.firmament)
goes from an 18 mm square to a 12 mm square along a quarter turn.

```firmament
Model NarrowingBend {
  units: mm

  Profile inlet = Square2 { center: [0mm, 0mm]; size: 18mm }
  Profile outlet = Square2 { center: [0mm, 0mm]; size: 12mm }

  Path centerline {
    start: Point2(30mm, 0mm)
    heading: 90deg
    Arc bend { radius: 30mm; turn: 90deg }
  }

  Loft<Hollow> duct {
    rearProfile: inlet
    frontProfile: outlet
    guide: centerline
    rule: Ruled
    thickness: 2mm
  }
}
```

`guide` places the sections at the two ends of an XY circular arc. Section
planes stay normal to the arc, and the square size changes linearly with the
angle. `thickness` insets each square in its section plane. A hollow duct has
a continuous bore and a planar rim at each end. The side faces are straight
across the section, with non-rational spline fits to the corner rails along
the guide.

The guided form accepts one circular arc of up to 180° and two centered,
axis-aligned square profiles. For a solid use `Loft` and omit `thickness`.
The guide determines the frames and correspondence. It rejects explicit
frames, twist, and seam gaps. The sections must clear the guide axis, and
the thickness must leave room for the bore.

## Rectangular duct between elevations

[Hopper](../../../fixtures/Regression/Shell/BrepBench/hopper-open-at-both-ends.firmament)
uses `Loft<Hollow>` with `rearProfile`, `frontProfile`, `from`, `to` and
`thickness`. Both profiles must be centered, axis-aligned rectangles or
squares in XY. Both ends stay open, with a flat rim at each elevation.

The thickness is measured normal to each planar wall. A wall leaning by
`s` units per unit of rise moves inward by `thickness * sqrt(1 + s²)`
in the horizontal section. Width and depth can taper independently.
The elevations must increase and the bore must remain open at both ends.
This form rejects twist, a guide and an explicit seam gap.

## Rotation along the span

`twist: AlongSpan(180deg)` rotates every section by a linearly changing
angle. Use centered rectangular XY profiles and give their elevations with
`from` and `to`. The widths and depths interpolate linearly between the
profiles. Positive angles rotate from +X toward +Y. The
[tapering square](../../../fixtures/Regression/Loft/BrepBench/twisted-tapering-square.firmament)
turns by 180° while shrinking from 30 mm to 10 mm.

Use [`Panel<Twisted>`](../../../fixtures/Regression/Loft/BrepBench/twisted-thin-blade.firmament)
for a constant-width, constant-thickness rectangular strip. Its `width` and
`thickness` are measured in each horizontal section and it extends from Z = 0
to `height`. Both forms accept signed turns up to 360°. They export the
rotating corner rails as bounded non-rational polynomial fits and join them
with straight generators. They take no explicit frames or correspondence.

## Four spatial guides

Use [`Loft<Guided>`](../../../fixtures/Regression/Loft/BrepBench/slab-pinched-on-four-guides.firmament)
when four named `Curve3` rails determine the sections. List them in
counterclockwise SW, SE, NE, NW order in `rails`. The curves must be exact
lines or cubic Béziers on `[0, 1]` with a shared increasing Z law. At each
parameter the four corners must form an axis-aligned rectangle. The walls
join corresponding rail parameters directly and the ends are planar caps.
Use `frontPoint` to allow all four rails to converge at their terminal point,
as on the [square spire](../../../fixtures/Regression/Loft/BrepBench/square-spire-on-four-guides.firmament).
The section must retain positive width and depth up to that point.

## Convex transition

[`Loft<Convex>`](../../../fixtures/Regression/Loft/BrepBench/square-to-round.firmament)
makes the convex hull of a centered rectangular rear profile and a centered
circular front profile in parallel XY planes. Use `from` and `to` for the
increasing elevations. Four planar triangles connect the rectangle's sides
to the circle. Four ruled oblique conical patches connect its corners to
the four circular arcs. The disk rim uses exact circles. The curved
supports are exported as bounded non-rational polynomial fits.

Arbitrary profile topology, open loft sheets, multi-section global fairing,
and exact normal ellipse offset remain unsupported.
