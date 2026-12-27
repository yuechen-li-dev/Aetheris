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

- Nothing finds a route. You write the corners.
- There are no flanges, tees, reducers or valves yet, and no slope, stress or flow.
- An assembly with a joint that moves cannot have a path between ports yet.

## Examples

[Two runs between a pump and a tank](../../../fixtures/Canonical/Piping/pump-skid.firmament) and
[a run offset by two 45° elbows](../../../fixtures/Canonical/Piping/offset-run.firmament).

The earlier `PipingSystem`, with its ports, connections, keep-out boxes and route requests, has been removed. A document that uses
it is refused with a message that names the replacement.
