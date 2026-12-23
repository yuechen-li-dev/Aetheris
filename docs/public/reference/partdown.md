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
| `--shapekit COMMAND` | the ShapeKit command to run, called as `COMMAND PROJECT --step FILE`. Required: the tool does not contain ShapeKit |
| `--out FILE.step` | where to write, in place of beside the part |
| `--set bore_d=32` | builds with another parameter value, within the part's own range. The `.part` file is not changed |
| `--face 'bolts[2].wall'` | names one more face. Fails if the part has no such face |

- The part is exported twice, once as it is and once from a private copy with a
  throwaway tolerance on each name. ShapeKit puts each tolerance on its face in
  the STEP file, so ShapeKit itself decides what a name means. The names are used
  only if both exports hold the same solid.
- It names the faces that the published language gives each feature, such as
  `boss.top` and `bore.wall`. Names that this part does not have are left out.
- It takes a `part`, not an `assembly`. Declare the parts one by one and let
  Firmament place them.
- Parameters set by a formula or in another unit are not listed and cannot be set.
- It works with `partdown 2`. It does not compile Partdown.
