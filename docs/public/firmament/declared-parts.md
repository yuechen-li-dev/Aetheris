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

## Families

`Template` makes a declaration a family. Its parameters are `Length`, `Angle`,
`Int` or `Float`, and may have defaults.

```firmament
Template<bore: Length, wall: Length = 7mm>
Declare Pedestal: BearingHousing {
    from: Step("parts/pedestal")
    Param bore_d: Length = bore
    Param boss_d: Length = bore + 2 * wall
    Bore: Face("bore.wall")
    Require Wall => boss_d - bore_d >= 12mm
    Require BoreSize => Bore.Diameter == bore
}
```

Name the size where the part is used: `<Part Housing = Pedestal<bore: 24mm>>`. The
[pedestal family](../../../fixtures/Canonical/DeclaredParts/pedestal-family.firmasm)
places three sizes, each with its shaft.

- Each size is a STEP file of its own, with its names file, in a folder beside the
  source: `parts/pedestal.variants/bore_d=24,boss_d=38.step`. The `Param` values
  name it, in mm and degrees.
- Aetheris does not build it. A size with no file is refused with the file it needs.
  For Partdown, [`aetheris-partdown build`](../reference/partdown.md) builds them.
- `Param` values may use the family's parameters and earlier `Param` values.
- A `Require` that uses only parameters is checked before the file is asked for.
- Every size is checked on its own body. That one size passes says nothing about
  another: a fillet can reach a hole at 36 mm and not at 30 mm.
- An argument is a literal, a `Static` of the same document, or arithmetic on them.
  Inside a Template Subassembly it may use that Template's parameters.

A generic unit can so pick its own parts:

```firmament
Template<bore: Length, play: Length = 0.04mm>
Subassembly DriveUnit {
    <Assembly DriveUnit>
        <Part Housing = Pedestal<bore: bore>> Placement { from: Origin; to: World; } </Part>
        <Part Shaft = Shaft<D: bore - play>></Part>
    </Assembly>
    anchor: DriveUnit;
    // mates and contacts
}
```

`<Assembly Small = DriveUnit<bore: 24mm>>` places one. See
[drive units](../../../fixtures/Canonical/DeclaredParts/drive-units.firmasm). The
arguments are checked when the unit is used, so a wrong size is refused with the
size in the message, at the part's line inside the unit.

## A unit for any part

A Template Subassembly can take a part as an argument. It names a Concept, and any
part that has the Concept's members fits:

```firmament
Concept BearingHousing { Bore: Cylinder; Face: Plane; Mount: DatumFrame }

Template<type H satisfies BearingHousing, play: Length = 0.04mm>
Subassembly DriveUnit {
    <Assembly DriveUnit>
        <Part Housing = H> Placement { from: Origin; to: World; } </Part>
        <Part Shaft = Shaft<D: H.Bore.Diameter - play>></Part>
    </Assembly>
    // anchor, mates and contacts
}

<Assembly Left = DriveUnit<H: Pedestal<bore: 24mm>>> … </Assembly>
<Assembly Right = DriveUnit<H: Bought>> … </Assembly>
```

[Any housing](../../../fixtures/Canonical/DeclaredParts/any-housing.firmasm) uses
one unit with a ShapeKit part, a Firmament `Struct` and a STEP file.

- The argument is a declared part, a member of a family, a `Struct` or `Model`, or an
  Inventory part.
- A part need not name the Concept. What counts is what it publishes: the members of
  a `Declare`, or a Struct's exposed Regions and frames. More members are fine.
- A member is a `Plane`, `Cylinder`, `Cylinder[]` or `DatumFrame`. It is measured on
  the part's body. A Region called `Bore` that is a plane does not pass.
- The unit can read `H.Member.Diameter` of a cylinder. No other size can be read yet.
- A unit can pass its part on to a unit inside it.
- A Concept composed of others asks for their members too.
- The Concept says which faces a part has, not where they are. A layout says that.

## Where the members are

A layout is a `Concept Struct` that draws the members of a Concept as construction
geometry. A part states the layout it has, with numbers:

```firmament
Concept Bored { Bore: Cylinder; Face: Plane; Mount: DatumFrame }
Concept BearingHousing: Bored { Foot: Plane; Bolts: Cylinder[] }

Template<bore: Length, height: Length, across: Length, along: Length>
Concept Struct HousingLayout: BearingHousing {
    Plane Face { Origin: [0mm, 0mm, 0mm]; Normal: [0, 0, 1]; Up: [0, 1, 0] }
    Plane Foot { Origin: [0mm, 0mm, -height]; Normal: [0, 0, -1]; Up: [0, 1, 0] }
    DatumFrame Mount { On: Face; At: [0mm, 0mm]; X: [1, 0] }
    Circle2 Bore { On: Face; Center: [0mm, 0mm]; Diameter: bore }
    Points<Point2> Bolts {
        On: Face
        A: Point2(-across / 2, -along / 2)
        B: Point2(across / 2, -along / 2)
        // C, D
    }
}

Declare Bought: HousingLayout<bore: 30mm, height: 40mm, across: 80mm, along: 40mm> { … }

Template<bore: Length>
Struct BlockHousing: HousingLayout<bore: bore, height: 50mm, across: 90mm, along: 50mm> { … }
```

The part is lined up with the layout by the `DatumFrame`. Each member is then compared
with its own place in the layout. Members are not compared with each other, and the
numbers are never worked out from the part. A part that is not where it says is refused:

```text
BlockHousing<bore: 28mm> is not the HousingLayout<bore: 28mm, height: 50mm, across: 90mm, along: 50mm>
it says it is: Bolts has nothing at B (45, -25); Bolts has 1 at (47, -25), where the layout has none.
```

A unit can ask for the layout and read the numbers that the part stated:

```firmament
Template<type H satisfies HousingLayout, play: Length = 0.04mm>
Subassembly DriveUnit {
    // in the tree
    <Part Shaft = Shaft<D: H.bore - play, L: H.height + 35mm>></Part>
    <Part Floor = Floor<across: H.across, along: H.along, height: H.height>></Part>
    // in the body
    Require Reach => H.height >= 30mm
}
```

[Housing layout](../../../fixtures/Canonical/DeclaredParts/housing-layout.firmasm) uses
one unit with three housings, and drills each floor plate for the bolts above it.

| Member | Drawn as | Checked |
| --- | --- | --- |
| `Plane` | `Plane { Origin; Normal; Up }` | It lies in that plane and faces along `Normal`, out of the material. |
| `Cylinder` | `Circle2 { On; Center; Diameter }` | Its axis is square to the plane, goes through the centre, and has that diameter. |
| `Cylinder[]` | `Points<Point2> { On; A: Point2(x, y) … }` | There is one axis, square to the plane, at each point, and none elsewhere. |
| `DatumFrame` | `DatumFrame { On; At; X }` | It lines the part up. A layout needs exactly one. |

- Places and sizes must agree to 1e-6 mm and directions to 1e-6 rad. A layout is nominal, so tolerances play no part.
- A member that the layout leaves out must exist, but may be anywhere.
- How deep a hole goes and the diameter of a `Cylinder[]` are not checked.
- `Point2` and `Center` are in the plane's own axes, seen from outside the part. On a
  plane that faces down with `Up: [0, 1, 0]`, x runs the other way.
- A `Declare` frame takes its X from the STEP file's own X. A part that is turned about
  its bore does not fit a layout whose bolts are not.
- The numbers a part states can use its Template arguments, a `Param` and `Static` values.
- A stated layout is checked wherever an assembly uses the part, also when no unit asks.
  A `.firmament` file whose part states a layout cannot be built alone.
- A unit that asks for a layout takes only parts that state it. If the unit and the part
  are in different files, each needs the layout, and both must draw it the same.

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
