# Welded frames

A welded frame is an ordinary Assembly. A `Concept Struct` holds the lines of the skeleton, a `Struct`
Template is the tube or bar, and an `Interface<Contact>` says which ends are welded and how they are cut
to meet. The parts are separate solids in the STEP file, cut to fit; nothing is joined by a Boolean.

```firmament
Use Standard.Sections;
Concept Struct frame {
    Point3 A { position: [0mm, 0mm, 0mm] }
    Point3 B { position: [600mm, 0mm, 0mm] }
    Point3 C { position: [600mm, 400mm, 0mm] }
    Line3 Rail { from: A; to: B }
    Line3 Side { from: B; to: C }
}
Assembly Corner {
    <Assembly Corner>
        <Part Rail = SquareTube<width: 40mm, wall: 3mm>> Placement { along: frame.Rail; up: [0, 0, 1] } </Part>
        <Part Side = SquareTube<width: 40mm, wall: 3mm>> Placement { along: frame.Side; up: [0, 0, 1] } </Part>
    </Assembly>
    Interface<Contact> CornerWeld { a: Rail.End; b: Side.Start; kind: Welded; cut: Miter; weld: Fillet(3mm) }
}
```

## Members

`Placement { along: frame.Rail }` stands a part on a `Line3`. The part starts at the line's `from`, runs
to its `to`, and takes its length from the line, so leave the length out of the part's arguments.
`up` is the direction of the section's +Y. It may be left out only for a section that looks the same after
a quarter turn, such as a square or round tube.

The line runs through the section's origin. A 1000 mm by 600 mm loop of 40 mm tube therefore
measures 1040 mm by 640 mm outside.

`Use Standard.Sections;` provides these Templates. Each also has a `length`, which the line gives.

| Section | Parameters |
| --- | --- |
| `SquareTube` | `width`, `wall` |
| `RectangularTube` | `width`, `height`, `wall` |
| `RoundTube` | `diameter`, `wall` |
| `Angle` | `width`, `height`, `thickness` |
| `FlatBar` | `width`, `thickness` |
| `RoundBar` | `diameter` |

`BentTube` and `RoundWire` stand along a [path](paths.md) instead.

Any Template of your own works too, if it has exactly one `Length` parameter left to give and extrudes one
Profile, drawn in XY, from `0mm` to that length. Its sides are straight or circular. A `Struct` of yours
with a library name is used instead of the library's.

Lines may be drawn inside a `Pattern`, so a row of legs is one Part over a set of sites. A
`Template<W: Length> Subassembly` may use its parameters in the lines; each use is cut for its own size.

## Welds and cuts

A `Welded` contact names two sides. Each is a member (`Rail`), an end of a member (`Rail.End`), or a Region
that a part publishes.

| Cut | What it does |
| --- | --- |
| `cut: Miter` | Both ends are cut on the plane that halves the corner. The two lines must share that end. |
| `cut: Butt` | One end is cut to the side of the other member, square or slanted. The member named without an end runs through; if both sides name an end, say which with `primary:`. |
| `cut: Cope` | One end is shaped to the outside of a round member. The through member is named as for a butt. |
| none | Nothing is cut. The parts must already touch. |

- Cuts are worked out from the lines and sections before any part is built. A cut never moves a part, and
  an end is cut once.
- The built parts must touch. A miter's two faces must match, which needs the same section on both sides,
  turned alike. Welded parts that still share space are refused.
- `weld: Fillet(3mm)` records the weld. It adds no solid. A leg larger than the thinnest wall it joins is refused.
- A flat end against a round member is refused, because it would leave a gap. Use `cut: Cope`.
- A coped end must lie within the round member, seen along its line. Equal tubes fit if their lines cross.

## Holes

Write the holes in the member's own Template. They stay where they are however its ends are cut.

```firmament
Template<width: Length, wall: Length, length: Length>
Struct DrilledTube {
    Rect2 Outline { center: [0mm, 0mm]; size: [width, width] }
    Profile Section { Loop Outer { Outline |> TraceLoop } Loop Inner { Outline |> TraceLoop |> Inset(wall, Round) } }
    Extrude Body { profile: Section; from: 0mm; to: length }
    Modify Body {
        Hole<Shaft> Bolt { on: face(Body.Side("profile:Section.Outer.Bottom")); center: [width / 2, 60mm]; diameter: 9mm; end: ThroughAll }
    }
}
```

- `ThroughAll` cuts both walls of a tube. `ThroughNext` cuts the first one only.
- Along the member, a hole is measured from where the member's line meets its start cut. On the `Bottom` and
  `Right` faces it counts up from the start, on `Top` and `Left` from the end.
- Side holes need a flat wall with straight edges. A round tube has none, and neither has a wall whose coped end is an arc.

## Cut list

Building an Assembly with members writes `<name>.cutlist.json` beside the STEP file. `aetheris asm cutlist`
prints it:

```text
Bench: 10 pieces in 4 shapes, 12 welds, 25.931 kg
  2 x SquareTube<width: 40mm, wall: 3mm>  stock 1040 mm, finished 1000 mm, 45° / 45°, ...
  4 x SquareTube<width: 40mm, wall: 3mm>  stock 780 mm, finished 780 mm, square / square, ...
```

- Stock length is measured between the longest points, finished length along the line. Angles are measured from a square cut.
- Pieces cut alike are one entry, and one part definition in the STEP file.
- A coped end gives the diameter that it fits, and its angle when it does not meet the round member squarely.
- Volume and mass are those of the finished piece, less its holes.
- Mass needs a `Material` on the part whose `Identity` is in the [material library](materials.md).
- Each weld lists its size and the length all round the cut end. How much of that is welded is not modelled.

The STEP file carries no weld symbols.

## Examples

The [workbench](../../../fixtures/Canonical/Structural/welded-workbench.firmament) and
[a parametric frame used twice](../../../fixtures/Canonical/Structural/parametric-frame.firmament) are
complete. So are [a coped handrail](../../../fixtures/Canonical/Structural/coped-handrail.firmament) and
[a drilled corner](../../../fixtures/Canonical/Structural/drilled-corner.firmament). Smaller ones lie beside them in `fixtures/Canonical/Structural/`. The library's
`Standard.Structural.WeldedWorkbench` gives the same bench from a width, depth, height, tube size, wall and
material.

The earlier `Structure`, `Node`, `Path`, `Member`, `Joint` and `Weld` syntax has been removed. A document that
uses it is refused with a message that names the replacement.
