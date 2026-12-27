# Pipe runs

A pipe run is an assembly of straight pipes and elbows along a [`Path3`](paths.md). The path says where it goes, usually between
the ports of two placed parts. The compiler cuts the pipes, picks the elbows and welds them end to end.

```firmament
Use Standard.Piping;
Assembly PumpSkid {
    Concept Struct lines {
        Path3 Supply {
            from: Pump.Out
            Corner Rise { at: Pump.Out.At(0mm, 0mm, 150mm) }
            Corner Drop { at: Point3(Tank.In.X - 150mm, Pump.Out.Y, Pump.Out.Z + 400mm) }
            to: Tank.In
        }
    }
    Require SupplyClear => Clearance(Supply) >= 30mm;
    <Assembly PumpSkid>
        // Pump and Tank stand here.
        <Assembly Supply = PipeRun<spec: NPS_1_Sch40>> material: Steel; Placement { along: lines.Supply } </Assembly>
    </Assembly>
    Interface<Contact> SupplyAtPump { a: Supply.Start; b: Pump.Side; kind: Seated }
    Interface<Contact> SupplyAtTank { a: Supply.End; b: Tank.Side; kind: Welded; weld: Fillet(3mm) }
}
```

- The tag decides how it is made. `<Assembly … >` along a path is made of pipes and elbows. `<Part … >` along a path is
  [one bent tube](paths.md#in-an-assembly).
- Pipes are named `Pipe1`, `Pipe2` and so on. Each elbow has the name of its corner, as `Supply.Rise`.
- An elbow turns by the angle of its corner, which may be any angle below 180°.
- `material` goes to every piece. The run takes no parts of its own.
- Pieces that are alike share one definition in the STEP file.
- A path without corners, or a `Line3`, gives one pipe.

## Sizes

`Use Standard.Piping;` has these sizes: schedule 40 pipe with long radius elbows.

| Size | Outside diameter | Wall | Bend radius |
| --- | --- | --- | --- |
| `NPS_1_2_Sch40` | 21.3 mm | 2.77 mm | 38 mm |
| `NPS_3_4_Sch40` | 26.7 mm | 2.87 mm | 38 mm |
| `NPS_1_Sch40` | 33.4 mm | 3.38 mm | 38 mm |
| `NPS_1_1_4_Sch40` | 42.2 mm | 3.56 mm | 48 mm |
| `NPS_1_1_2_Sch40` | 48.3 mm | 3.68 mm | 57 mm |
| `NPS_2_Sch40` | 60.3 mm | 3.91 mm | 76 mm |

For another size, write a `PipeSpec`:

```firmament
Static Tube20: PipeSpec = PipeSpec { diameter: 20mm; wall: 2mm; bend: 40mm }
```

When the dimensions are parameters of a Template, use `BentTube<diameter: D, wall: W, bend: R>` of `Standard.Sections` in the
place of `PipeRun`. A corner with its own `radius` gets an elbow of that radius.

`Pipe` and `Elbow` are ordinary Structs of the library. Write your own by the same name and with the same parameters, and the
runs are made of yours.

## Ends

`Supply.Start` and `Supply.End` are the two ends of the run, for an [`Interface<Contact>`](../reference/language/assemblies-and-motion.md#contacts).
The built faces are measured: a gap between the pipe and the machine is an error. Without a contact nothing is checked there.

The welds inside the run are contacts too, called `Supply.Weld1` and so on, and are measured in the same way.

## Clearance

```firmament
Require SupplyClear => Clearance(Supply) >= 30mm;
Require ReturnClear => Clearance(Return, [Motor, Frame]) >= 50mm;
```

- The first name is a pipe run, a bent tube or a wire that stands along a path.
- With one name, every other part counts, except those whose ports it runs between and those that it is declared to touch.
- With a second name or a list, only those parts and assemblies count. One that the run ends at is refused.
- The distance is from surface to surface. When it is too small, the message gives the distance, the nearest part and the place.
- Another tube, wire or run is measured exactly. Any other part is measured by its mesh, so the distance to a round face can be
  off by as much as the mesh is.
- Beyond an open end, the distance is that to a round cap, which can be less than the real one but never more.
- `aetheris asm check --contacts` lists every clearance with the least distance found.

Two parts that go through each other are an error with or without this, as anywhere in an
[Assembly](../reference/language/assemblies-and-motion.md#overlapping-parts).

## Find a route

`aetheris asm route` finds the corners and writes them into your file:

```sh
aetheris asm route skid.firmament lines.Supply
```

```text
lines.Supply: 4 corners, 988.8 mm along the centreline, 32.19 mm from PumpSkid.Motor at the nearest (30 mm asked).
    Corner Front { at: Pump.Low.At(0mm, 0mm, 48mm) }
    Corner Right { at: Point3(Pump.Low.X + 48mm, -157mm, Pump.Low.Z) }
    Corner Back { at: Point3(Tank.High.X - 303mm, -157mm, Pump.Low.Z) }
    Corner Right2 { at: Tank.High.At(0mm, 0mm, 303mm) }
Written to skid.firmament.
```

Start with a path that has only `from` and `to`, and a run that stands along it. The size and the bends are those of the run, and
the clearance is the largest one that the assembly requires round it.

| Option | What it does |
| --- | --- |
| `--clearance 30mm` | The room to keep, in place of the one that is required. |
| `--between Rise Enter` | Replaces only the corners between these two. Use `from` and `to` for the ends. |
| `--above 0mm` | Nothing of the pipe goes below this height, in the axes of the layout. |
| `--dry-run` | Prints the corners and writes nothing. |
| `--json` | A report for programs. |

- Routing is not part of a build. The corners it leaves are ordinary ones: change them, or run it again.
- A corner is written in terms of a port where it lines up with one. It then moves along when the machine does. The distance to
  other parts is checked again at each build, if the assembly requires it.
- Without `--between`, all corners of the path are replaced.
- Legs go along the axes of the layout. A port that points another way gets a corner straight in front of it.
- The least costly route is taken, where an elbow counts as much as 20 diameters of pipe. The same file always gives the same route.
- The distance is kept to the solids themselves, so a pipe may go through an opening. It is kept to the machines at its ends too,
  except where it leaves them. What the assembly declares to touch the pipe is not in its way.
- Corners are tried where they line up with the ends, with flat faces that look along an axis, and with the middle of round
  openings. A way that needs corners elsewhere is not found, so "no way" is not proof that there is none.
- Other pipes are avoided where they lie now. Route the most difficult one first.
- If the assembly does not compile with the new corners, nothing is written.

## Cut list

`aetheris asm cutlist`, and `<name>.cutlist.json` beside the STEP file:

```text
PumpSkid: 10 pieces in 4 shapes, 8 fittings in 1 shape, 17 welds, 7.681 kg
  2 x Pipe<diameter: 33.4mm, wall: 3.38mm>  stock 524 mm, finished 524 mm, square / square, ...
  8 x Elbow<diameter: 33.4mm, wall: 3.38mm>  90° at 38 mm, ...
  Supply: 8 butt welds, 104.9 mm all round each
```

The pipe lengths leave no gap for the weld root.

## What is not here

- There are no flanges, tees, reducers or valves yet, and no slope, stress or flow.
- An assembly with a joint that moves cannot have a path between ports yet.

## Examples

[Two runs between a pump and a tank](../../../fixtures/Canonical/Piping/pump-skid.firmament) and
[a run offset by two 45° elbows](../../../fixtures/Canonical/Piping/offset-run.firmament).

The earlier `PipingSystem`, with its ports, connections, keep-out boxes and route requests, has been removed. A document that uses
it is refused with a message that names the replacement.
