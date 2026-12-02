# Two-section loft

`Loft` makes a capped solid between two named 2D outlines. `Loft<Hollow>` derives inner outlines from a positive nominal thickness to make a thin-wall solid. Both forms use the G0 `SectionChain` ruled materializer and support STEP AP242. Use explicit frames for a `Circle2` or `Ellipse2`, or a circular guide for centered square profiles.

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

Arbitrary profile topology, open loft sheets, user-authored rails,
multi-section global fairing, exact normal ellipse offset, and arbitrary
twist laws remain unsupported.
