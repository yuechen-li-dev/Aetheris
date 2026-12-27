# Bounded external threads

The external `Thread` feature cuts a finite groove into continuous major-diameter cylindrical stock. It supports the existing metric 60-degree truncated profile on a Cylinder or standalone HexBolt shank. The helical law, certified spline realization, and seam topology remain BRep authority.

`StartOffset` positions the groove centerline relative to the exposed cylindrical support start. `Length` sets its finite axial span; a thread that ends inside the stock admits 1–40 complete turns. The groove's outer footprint extends `7 * Pitch / 16` beyond each centerline endpoint. Leave stock outside that footprint at the start. A HexBolt's support starts after `UnderHeadRadius`; a groove that would reach the head produces `thread-support-bounds`. On a Cylinder the footprint must also end inside the stock.

On a HexBolt, a thread whose footprint reaches the tip chamfer runs out through the tip, as a die-cut thread does, so a nut can start on it. The groove continues until it leaves the material: the chamfer cone carries the helical notch the groove cuts into it, and the flat end face stays whole. The end of `Length` then only needs to reach the chamfer; the turn count reported is the number the groove makes before it clears the tip. The tip diameter must lie inside the thread's minor diameter.

The canonical Preview 4 witness is [hexbolt-showcase.firmament](../../../fixtures/Thread/hexbolt-showcase.firmament). Its 52 mm stock is threaded 47.5 mm from the tip, so the groove runs out through the 45-degree tip chamfer after 38 turns and leaves 3.753125 mm of head-side land. No tapered runout under the head is modeled.

```firmament
Thread MainThread {
    Surface: face(Bolt.Shank)
    MajorDiameter: 8mm
    Pitch: 1.25mm
    Length: 47.5mm
    StartOffset: 4.3mm
}
```

## Shank runout

Supply `RunoutLength` on a standalone Cylinder to taper from its full major radius into the thread. The metric basic profile uses a pitch/8 crest flat, a pitch/4 root flat, and 60° flanks. `StartOffset` locates the start of the taper from the cylinder base. `Length` includes the taper and ends at a plane normal to the axis. The remaining tip land is at the minor radius. The thread is right-handed and may end at a fractional turn.

```firmament
Model ThreadedRod {
    units: mm

    Cylinder Shank { Radius: 4mm; Height: 18.125mm }

    Thread ExternalThread {
        Surface: face(Shank.OuterWall)
        MajorDiameter: 8mm
        Pitch: 1.25mm
        StartOffset: 7.5mm
        Length: 8.125mm
        RunoutLength: 3.125mm
    }
}
```

The taper length must be positive and shorter than the thread. Leave more than three eighths of the pitch before the taper and after the square end. The threaded span admits up to 40 turns. The [parameterized M8 rod](../../../fixtures/Regression/Boolean/BrepBench/thread-crest-on-the-shank-across-its-runout.firmament) exposes the six dimensions through a model template.

## Bolt head markings

A standalone HexBolt may author `MakerMark`, `MakerMarkHeight`, and `MakerMarkDepth` together. Height and depth require explicit positive millimetres; the existing bounded planar cap engraving admits depth up to 0.3 mm. For example, `MakerMark: "CODEX"`, `MakerMarkHeight: 2.5mm`, `MakerMarkDepth: 0.2mm` reuse the established text profiles and counter handling. Reusable assembly engraving is explicitly unsupported. The old `ThreadedHexBoltMakerMark` C# entry point is deprecated.

Build through the repository CLI:

```powershell
dotnet Aetheris.CLI/bin/Release/net10.0/aetheris.dll build fixtures/Thread/hexbolt-showcase.firmament --output artifacts/local/p4-01b/showcase/bolt-cli.step --json
```

## A thread that is not modelled

Most parts do not need the groove. Say the thread in the part's `Pmi` and draw plain cylinders, as a drawing does:

```firmament
Region Shaft { faces: [Body.face(Stem.Wall)] }
Pmi { Thread Main { target: Shaft; diameter: 8mm; pitch: 1.25mm; class: "6g" } }
```

- `target` is a Region or a Hole, or a list of them. For a blind hole the drill point is left out.
- A shank is drawn at the major diameter, and a hole at the size of its tap drill. For M8 x 1.25 that is 6.65 to 7.32 mm, which
  leaves all to half of the basic thread. Any other size is an error.
- STEP gets a note, `M8 x 1.25 - 6g`, that is attached to the wall. Several holes give `4X M8 x 1.25 - 6H`.
- `designation: "1/4-20 UNC"` takes the place of the metric size in the text. `diameter` and `pitch` are still needed.
- A `Threaded` [contact](../reference/language/assemblies-and-motion.md#contacts) between two such walls needs no `pitch`. The two
  must have the same diameter and pitch.
- `class` has to suit the wall: `6g` or `2A` on a shank, `6H` or `2B` in a hole. The sizes that a class allows are not computed.
- `length: 20mm` says how much of the wall has a full thread. It may not be longer than the wall, it is added to the note
  (`M8 x 1.25 - 6g x 20`), and a contact that asks for more `engagement` than that is an error.
