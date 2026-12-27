# Paths in space

A `Path3` is a line through space with rounded corners. It belongs to a `Concept Struct`, like a `Line3`, and makes no
material. A `Sweep` goes along it, and a tube or wire of an Assembly stands along it.

```firmament
Model BentTube {
    units: mm
    Concept Struct lines {
        Line3 Tray { from: Point3(100mm, 80mm, 200mm); to: Point3(400mm, 80mm, 200mm) }
        Path3 Supply {
            from: Point3(0mm, 0mm, 0mm)
            Corner Out { at: Point3(60mm, 0mm, 0mm) }
            Corner Up { at: Point3(60mm, 0mm, 150mm); radius: 20mm }
            Follow Clipped { along: Tray; from: 50mm; to: 250mm }
            Corner Down { at: Point3(500mm, 100mm, 100mm) }
            to: Point3(500mm, 100mm, 0mm)
        }
    }
    Sweep<Hollow> Line { path: lines.Supply; diameter: 12mm; wallThickness: 1.5mm; bend: 25mm }
}
```

## Steps

`from` comes first and `to` last. Between them stand any number of steps, each with a name of its own.

| Step | What it does |
| --- | --- |
| `Corner Up { at: P }` | The two legs would meet at `P`. The turn is rounded inside the corner, so the path does not pass through `P`. `radius` is for this turn only. |
| `Follow Clipped { along: Tray; from: 50mm; to: 250mm }` | Keeps exactly to this stretch of a `Line3`. The bends onto it and off it lie outside the stretch and end where it starts. |
| `Station Valve { after: 200mm }` | Names a place on the straight. It bends nothing. |

- `from` and `to` of a Follow are lengths along the line. Leave them out for the whole line. Give the larger one first to go
  the other way.
- Two Follows need a Corner between them, to say how the path gets across.
- `after` is the length from the step written before it, and `before` the length to the step written after it. For a corner,
  that is the point where the legs would meet. Give one of the two. What stands there is said by a [fitting](piping.md#fittings).
- A radius is measured to the centreline. It must be more than half the diameter of what goes along the path.
- Corners too close for their bends are refused, with the length there is and the length the bends take.
- A path that comes within one diameter of itself is refused.

## Sweep

`Sweep` makes a solid wire, and `Sweep<Hollow>` with `wallThickness` a tube. `bend` is the radius of every turn that
states none. Straights are exact cylinders and bends are exact tori. The ends are flat and square.

## In an Assembly

`Use Standard.Sections;` has two parts that take their shape from a path. Give them everything but the path:

```firmament
Concept Struct lines {
    Path3 Supply {
        from: Pump.Supply
        Corner Rise { at: Pump.Supply.At(0mm, 0mm, 90mm) }
        Corner Drop { at: Point3(Cooler.Return.X - 90mm, Pump.Supply.Y, Pump.Supply.Z) }
        to: Cooler.Return
    }
}
// Inside the tree:
<Part Supply = BentTube<diameter: 12mm, wall: 1.5mm, bend: 30mm>> Placement { along: lines.Supply } </Part>
<Part Power = RoundWire<diameter: 6mm, bend: 20mm>> Placement { along: lines.Power } </Part>
```

A path of an Assembly may use the ports that placed parts publish:

| Written | Is |
| --- | --- |
| `Pump.Supply` | The port. As `from` or `to`, the path leaves or arrives along the port's Z, which points out of the part. |
| `Pump.Supply.At(0mm, 0mm, 90mm)` | A point measured in the port's frame. It sets no direction. |
| `Pump.Supply.X` | One coordinate of the port, in the layout's own axes. It may be used in a sum. |

- A port that publishes one `DatumFrame` needs no more than its name.
- Parts are placed first, then ports are read, then paths. A path never moves a part, so there is nothing to solve. When a
  part moves, its lines follow.
- A path that leaves a port at an angle is refused, with the angle.
- An assembly with a joint that moves cannot have a path between ports yet.
- A `Line3` works as a path without corners.
- Two parts that cross are an error, as anywhere in an [Assembly](../reference/language/assemblies-and-motion.md#overlapping-parts).
- Nothing checks by itself that a tube's end touches the part at its port. An `Interface<Contact>` does:
  `{ a: Supply.Start; b: Pump.Side; kind: Seated }`. `Start` and `End` are the ends of the path.
- `Require Clear => Clearance(Supply) >= 30mm` asks for [room round a tube](piping.md#clearance).

Any Template of your own works too, if it has one `Path3` parameter left to give and sweeps along it:

```firmament
Template<bore: Length, line: Path3>
Struct BrakeLine {
    Sweep<Hollow> Body { path: line; diameter: bore + 1.4mm; wallThickness: 0.7mm; bend: 3 * bore }
}
```

`aetheris asm route` can [find the corners](piping.md#find-a-route). To make the route of straight pipe and elbows instead of one bent tube, see [pipe runs](piping.md).

## Bend list

`aetheris asm cutlist` prints what to cut and how to bend it. A build writes the same to `<name>.cutlist.json`:

```text
2 x BentTube<diameter: 12mm, wall: 1.5mm, bend: 30mm>  cut 788.496 mm: CoolantLines.Return, CoolantLines.Supply
    straight 60 mm, turn 0°, bend 90° at 30 mm  (Rise)
    straight 60 mm, turn 180°, bend 90° at 30 mm  (Cross)
    ...
```

- `turn` is the angle from the plane of the bend before to the plane of this one, right-handed about the direction of travel.
- The cut length is the length of the centreline. How much the material stretches in a bend is not in it.
- Tubes bent alike are one entry, and one part definition in the STEP file.

## Examples

[A bent tube](../../../fixtures/Canonical/Paths/bent-tube.firmament),
[lines between two machines](../../../fixtures/Canonical/Paths/coolant-lines.firmasm), and the six strings of
[the guitar](../../../fixtures/Canonical/AssemblyInterfaces/GuitarX0/strings-assembly.firmament).

The earlier `WireRoute` and `bind` have been removed. A document that uses one is refused with a message that names the
replacement.
