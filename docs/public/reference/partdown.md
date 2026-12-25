# Partdown parts

`aetheris-partdown` is an optional tool that lets a Partdown part take part in a
Firmament assembly. ShapeKit builds the part. Firmament
[declares](../firmament/declared-parts.md) it, places it and checks it.

```sh
dotnet run --project Aetheris.Partdown.CLI -- export parts/pedestal.part --shapekit ./shapekit
```

This writes `parts/pedestal.step` and `parts/pedestal.faces.json`.

| Option | |
| --- | --- |
| `--shapekit COMMAND` | the ShapeKit command to run, called as `COMMAND PROJECT --step FILE --manifest new`. Required: the tool does not contain ShapeKit |
| `--out FILE.step` | where to write, in place of beside the part |
| `--set bore_d=32` | builds with another parameter value, in mm or degrees, within the part's own range. The `.part` file is not changed |
| `--face 'bolts[2].wall'` | names one more face. Fails if the part has no such face |

## Families

```sh
dotnet run --project Aetheris.Partdown.CLI -- build pedestal-family.firmasm --shapekit ./shapekit
```

This builds the sizes that the project's [part families](../firmament/declared-parts.md#families)
use and that are missing or older than their source. Firmament then checks them.
Files of sizes no longer used are not removed.

## What it does

- The part is exported twice, once as it is and once from a private copy with a
  throwaway tolerance on each name. ShapeKit puts each tolerance on its face in
  the STEP file, so ShapeKit itself decides what a name means. The names are used
  only if both exports hold the same solid.
- It names the faces that the published language gives each feature, such as
  `boss.top` and `bore.wall`. Names that this part does not have are left out.
- Change the `.part` file and the project refuses its old STEP file until you export
  again. This works when both files are in one folder.
- It takes a `part`, not an `assembly`. Declare the parts one by one and let
  Firmament place them.
- Lengths and angles are listed in mm and degrees, whatever unit the part writes.
  Counts and ratios are listed as they are. Parameters set by a formula or in any
  other unit are not listed and cannot be set.
- It works with `partdown 3` and `partdown 2`. It does not compile Partdown.

## In Helios

Open `pedestal.part`, `pedestal.step` and `pedestal.faces.json` together, or use
**Add** in the project files to bring them into the project you have open. Helios
writes a `Declare` with the part's parameters into the `.firmasm` root. Add the
faces you need to it and place the part. **Add** takes a plain STEP part too.

- The Claude edition edits the `.part` file: highlighting, completion of names and
  faces, checks, and a list of its parameters. The checks cover brackets,
  parameters outside their range, repeated and unknown names, and faces a feature
  does not have. ShapeKit has the last word on the rest.
- Helios cannot build the part. After a change it shows that the STEP file is out of
  date, and the project does not build. Export the part again and **Add** the two new
  files. They replace the old ones.
- **Add** puts the files of a family's sizes into its `.variants` folder.
- AI Author can edit the `.part` file. It cannot export it.
