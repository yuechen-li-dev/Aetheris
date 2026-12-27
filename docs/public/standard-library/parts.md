# Parts

Screws, nuts, washers, flanges and pipe fittings to place in an [Assembly](../reference/language/assemblies-and-motion.md). They are
ordinary Templates, written in Firmament and sized by a `Record`. A Struct, Record or Static of your own by the same name is used in
their place.

| Write | For |
| --- | --- |
| `Use Standard.Fasteners;` | Screws, nuts, washers and `BoltCircle` |
| `Use Standard.Flanges;` | Flanges, gaskets, studs, and the two libraries beside this row |
| `Use Standard.Piping;` | [Pipe runs](../firmament/piping.md), reducers and tees |

Dimensions are nominal and in millimetres. Check them against the standard that you work to before you buy or make anything.

## Fasteners

```firmament
Use Standard.Fasteners;
Assembly Cover {
    Concept Struct Ring = BoltCircle<across: 80mm, count: 6>;
    <Assembly Cover>
        // Plate stands here, 20 mm thick.
        Pattern Bolts over Ring.Sites { p => {
            <Part Screw = HexScrew<size: M10, long: 40mm>> Placement { from: Origin; to: World; translateLocal: [p.X, p.Y, 0mm] } </Part>
            <Part Nut = HexNut<size: M10>> Placement { from: Origin; to: World; translateLocal: [p.X, p.Y, 20mm] } </Part>
            Interface<Contact> Thread { a: Screw.Shaft; b: Nut.Bore; kind: Threaded }
        } }
    </Assembly>
    Interface<Contact> Heads { a: Bolts.Screw.Seat; b: Plate.Low; kind: Seated; count: 6 }
}
```

| Part | Publishes | Shape |
| --- | --- | --- |
| `HexScrew<size, long>` | `Seat`, `Shaft`, `Place` | Seat at the origin, shank along +Z |
| `SocketScrew<size, long>` | `Seat`, `Shaft`, `Place` | The same, with a round head and a hexagon in it |
| `HexNut<size>` | `Low`, `High`, `Bore`, `Place` | Stands on the origin |
| `Washer<size>` | `Low`, `High`, `Place` | Stands on the origin |

- `size` is `M5`, `M6`, `M8`, `M10`, `M12`, `M16`, `M20` or `M24`, with the coarse pitch. It is a `Fastener`, whose `hole` is the medium
  clearance hole and whose `drill` is the tap drill: `diameter: M10.hole`.
- The numbers are those of ISO 4014 and 4017 (heads), 4032 (nuts, at their greatest height), 7089 (washers), 4762 (socket heads) and
  273 (holes).
- There is no thread in the shape. It is [PMI on the wall](../firmament/threads.md#a-thread-that-is-not-modelled), class 6g or 6H. The
  chamfers and the unthreaded part of a long shank are left out.
- `BoltCircle<across, count>` has the points `Sites`, with the first one half a step from X. Use one for the holes and the screws.

## Flanges

`NPS_1_2_CL150`, `NPS_3_4_CL150`, `NPS_1_CL150`, `NPS_1_1_4_CL150`, `NPS_1_1_2_CL150` and `NPS_2_CL150` are class 150 flanges for schedule 40 pipe.

| Part | What it is |
| --- | --- |
| `WeldNeckFlange<spec>` | Publishes `Face`, `Weld` and `Back`, the seat of the nuts |
| `BlindFlange<spec>` | Publishes `Face` and `Back` |
| `RingGasket<spec, thick>` | A flat ring inside the studs |
| `StudBolt<spec>`, `HeavyHexNut<spec>` | Inch threads: `1/2-13` or `5/8-11`, given by their diameter and pitch |
| `FlangePair<spec, gasket>` | Two flanges with everything between them, to stand at a `Station` |
| `FlangeEnd<spec, gasket>` | One flange with gasket, studs and all nuts, to bolt to a flange that is there already |

```firmament
<Assembly InletEnd = FlangeEnd<spec: NPS_2_CL150, gasket: 1.5mm>> material: Steel; Placement { along: lines.Inlet.from } </Assembly>
// Below the tree:
Interface<Contact> AtNozzle { a: InletEnd.In.Low; b: Nozzle.Face.FaceSide; kind: Seated; by: Flanged }
Interface<Contact> NozzleNuts { a: InletEnd.Nuts; b: Nozzle.Back; kind: Seated; count: 4 }
```

- `by: Flanged` checks that both flanges have the same bolt circle, number of bolts and thread, and that the holes line up.
- The numbers are the metric dimensions of ASME B16.5. Tables that convert the inch dimensions differ by up to 2 mm on the outside
  diameter. The raised face of 2 mm is part of the thickness.
- Gaskets are to ASME B16.21, with the outside diameter rounded down to the half millimetre, so that it clears the studs.
- `material` on the Subassembly goes to its steel parts. The gasket has the material `GasketSheet`, which has no density. Declare a
  `Material GasketSheet` of your own to say which sheet it is.

## Pipe fittings

| Part | Sizes |
| --- | --- |
| `Reducer<spec>` | `Reducer_3_4_x_1_2`, `Reducer_1_x_1_2`, `Reducer_1_x_3_4`, `Reducer_1_1_4_x_3_4`, `Reducer_1_1_4_x_1`, `Reducer_1_1_2_x_1`, `Reducer_1_1_2_x_1_1_4`, `Reducer_2_x_1`, `Reducer_2_x_1_1_2` |
| `Tee<spec>` | `Tee_1_2`, `Tee_3_4`, `Tee_1`, `Tee_1_1_4`, `Tee_1_1_2`, `Tee_2`, `Tee_3_4_x_1_2`, `Tee_1_x_1_2`, `Tee_1_x_3_4`, `Tee_1_1_2_x_3_4` |

- Lengths are those of ASME B16.9 for schedule 40. The standard leaves the shape between the ends to the maker. Here a reducer is a cone
  between two straight ends, and a tee is two tubes that meet in a sharp corner. The volume of a bought one differs.
- Both have `In` and `Out` and stand on a [path](../firmament/piping.md#fittings). `In` of a reducer is the large end; `reverse: true`
  turns it round. A tee has `Branch` too.
- For another size, write a `ReducerSpec { large; small; length }` or a `TeeSpec { main; branch; run; outlet }`.

## Parts list

`aetheris asm parts <file>` counts every part of an assembly and weighs it:

```text
Spool: 53 parts of 23 kinds
  1 x Reducer<spec: Reducer_2_x_1>  38156.8 mm3, Standard.Materials.Steel.ASTM_A36, 0.2995 kg each
  ...
Mass: 12.657 kg without the 3 parts that have no density
```

- Volumes are integrated over the exact surfaces. One that comes from a mesh is marked `about`.
- When all parts have a density, the centre of mass is there too.
- Parts that are joined by a [`Fused`](../reference/language/assemblies-and-motion.md#overlapping-parts) contact may share space.
  It is counted for both, and the list says so.
- `--json` is for programs.
