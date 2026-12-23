# Declared parts

`Declare` gives a part from another CAD tool a typed contract. The part stays a
STEP file. The contract says what its faces are called, what they must be, and
what must hold, and Aetheris checks it against the built body.

```firmament
Concept BearingHousing { Seat: Plane; Bore: Cylinder; Face: Plane; Deck: Plane; Heads: Cylinder[]; Mount: DatumFrame }

Declare Pedestal: BearingHousing {
    from: Step("parts/pedestal")
    Param bore_d: Length = 30mm
    Seat: Datum("A")
    Bore: Face("bore.wall")
    Face: Face("boss.top")
    Deck: Face("base.top")
    Heads: Face("bolts.counterbore_wall")
    Mount: DatumFrame { axis: Bore; at: Face }
    Require BoreSize => Bore.Diameter == bore_d
    Require HeadsSeat => Heads.Diameter == 10mm && Opens(Heads, Deck)
}
```

Use it like any other part: `<Part Housing = Pedestal>`. The
[pedestal drive](../../../fixtures/Canonical/DeclaredParts/pedestal-drive.firmasm)
mounts a shaft in it.

## Members

| Selector | Finds |
| --- | --- |
| `Face("bore.wall")` | a face by the name its own tool gave it, from the [names file](#names-file) |
| `Face("#526")` | a face by its STEP entity number |
| `Datum("A")` | the feature of a datum in the file's semantic PMI |
| `Tolerance("bore_square")` | the feature a named tolerance controls |
| `DatumFrame { axis: Bore; at: Face }` | a frame where a cylinder's axis meets a plane square to it. Z points out of the material |

- A member is one plane, one cylinder, or a set of parallel or separate cylinders
  of one diameter (`Cylinder[]`), such as a bolt pattern. A plane or cylinder may
  be made of several faces that lie on it. Other surfaces are refused.
- A plane or cylinder can be used as a Region in a
  [contact](../reference/language/assemblies-and-motion.md#contacts). A frame,
  written `Pedestal.Mount.Frame`, places the part.
- The Concept is optional. When there is one, the members must be exactly its
  members, and each must really be that kind of surface on this body. Its members
  may be `Plane`, `Cylinder`, `Cylinder[]` or `DatumFrame`.
- `Require` compares lengths: a `Param`, a literal, or a cylinder's `Diameter`,
  which is measured on the body. Join conditions with `&&`.
- `Opens(Heads, Deck)` holds when every cylinder of `Heads` meets the plane `Deck`
  in a whole circle. A fillet, chamfer or pocket that runs into a hole's rim breaks
  it, although the solid is still valid. The message gives each hole and how much of
  its rim is left.
- `Param` states the value the file must have been built with. It does not
  rebuild the part. A file built with another value is refused as stale.
- The checks hold for this file, not for every value of the part's parameters.
- The part keeps its [annotations](pmi.md#part-annotations-in-an-assembly).
  `from: Step("parts/pedestal", geometryOnly: true)` leaves them out.
- A declaration belongs to the `.firmasm` that uses it. An `include` does not
  bring one in.

## Names file

A tool that knows its own face names can write them beside the STEP file.
`parts/pedestal.faces.json` belongs to `parts/pedestal.step`:

```json
{
  "schema": "aetheris/step-face-names/v1",
  "stepSha256": "SHA-256 of the STEP text without carriage returns",
  "sourceFile": "pedestal.part",
  "sourceSha256": "SHA-256 of that file without carriage returns",
  "parameters": { "bore_d": { "value": 30, "unit": "mm" } },
  "faces": { "bore.wall": [526], "bolts.wall": [533, 561, 582, 603] }
}
```

The numbers are STEP entities of `ADVANCED_FACE`. They mean nothing in any other
export, so a names file whose hash does not match its STEP file is refused. The
names file is not recorded in `firmament.lock.toml`; the STEP file is.

`sourceFile` and `sourceSha256` are optional. They name the file beside the STEP
file that it was exported from. If that file is in the project and has changed, the
declaration is refused until the part is exported again. If it is not there, nothing
is checked. A project snapshot may carry such a source when it is a `.part` file.

[Partdown parts](../reference/partdown.md) get a names file from an optional tool.
