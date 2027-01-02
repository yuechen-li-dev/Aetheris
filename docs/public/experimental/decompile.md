# Rebuilding an imported part from its landmarks

> **Experimental.** The output format can change without notice. See [what that means](README.md).

An imported STEP solid has no history. `aetheris decompile` measures it and writes what it finds as
[Concept Structs](../firmament/concept-points-and-functions.md): outlines, levels, hole positions and rounds. These are construction
geometry, so they add no material. You, or an agent, then write the part against them, and a second command says what is still missing.

```text
aetheris decompile housing.step --out housing-landmarks.firmament
aetheris decompile housing.step --against rebuild.firmament
```

## What is written

```firmament
Concept Struct Opening2 on XY {
    // EMPTY inside this outline, drawn at Z = 0. Walls lean 2 deg; the outline gets larger toward +Z.
    // Ends at Z = -290, R25 round along the walls.
    // Ends at Z = 0.
    // maybe a hollow: all 8 flat walls run 40 mm from the walls of Block1.
    // Corner rounds: all R25.
    Polygon2 Opening2Outline { points: [ ... ] }
}
```

- **`Block` and `Opening`** are closed runs of walls, with material inside or outside. Corners are where the walls would meet with
  their rounds taken off. An outline is given at the height where its numbers are roundest, counter-clockwise from the lower left.
- **`Hole`** groups holes that are made the same way from the same height. **`Turned`** is a round boss or recess, and **`Oval`** an elliptical one.
- **Planes to start from.** Each group of holes that does not come from the top, each pad and each leaning end has a Construction Plane, such as
  `Hole3From`, that looks into the material. Its sites are in the plane's own X and Y. Use it as it stands:
  `Hole<Shaft> { from: Hole3From; center: site; ... }`. A through bore is told from the side that it enters square, with its `steps`.
- **Measured and noticed are kept apart.** Values are measured on the exact surfaces. A comment that starts with `maybe` is only an
  observation: a reflection, an equal wall thickness, holes that keep their distance from an edge. Use it or ignore it.
- **What is not understood is listed**, by face, at the end.

Paste the text into a `Model` and use the outlines directly:

```firmament
Profile Body using Block1 { Loop Outer { Block1Outline |> TraceLoop } }
Profile Cavity using Block1 { Loop Outer { Block1Outline |> TraceLoop |> Inset(40mm / Cos(2deg)) } }
```

The second line uses the hint and not the cavity's own coordinates, so the wall stays 40 mm when the body changes. For a thin-walled part,
[`Compose<Hollow>`](../reference/language/solids-and-features.md#hollow-bodies) says the same with less. A model that only
copies every landmark matches the part, but cannot be edited any better than the STEP file.

## What is still missing

`--against` measures how much of each landmark the rebuild covers, by area, and lists the largest gaps first. It also
reports surface that the source does not have. A piece counts when the rebuild has an exact surface within `--tolerance` (0.02 mm by default) that faces
the same way. Both commands accept `--json`.

The [CTC-02 casting](../../../fixtures/Regression/Decompile/ctc-02.firmament) is a rebuild made this way. Its landmarks come first and the model after them. It differs from
the original only in six small corners of the foot's recess.

## Limits

- Outlines are read along X, Y and Z only, from walls that lean less than 20 degrees.
- A body of revolution is read as its separate walls and bores, not as one profile. Freeform faces are listed, not described.
- PMI is not written yet. Read it with `aetheris analyze`.
- A close match is no proof of intent. Change a dimension and rebuild to see whether the model behaves.
