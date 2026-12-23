# Families of declared parts (spike)

2026-12-23

Question: can a Firmament Template use ShapeKit to make variants of a Partdown part?

Answer: yes, for values. `Template<bore: Length> Declare Pedestal …` and `<Part Housing = Pedestal<bore: 24mm>>` work, with no new syntax at the use.

## How it works

Firmament binds the arguments, computes each `Param`, and looks for that member's STEP file in `parts/pedestal.variants/`. If it is missing or older than its source, the compiler refuses the occurrence and records a request: file, parameter values and face names. `DeclaredPartFamilies.Inspect` returns the requests. `aetheris-partdown build` runs ShapeKit for them and asks the compiler again. The compiler never starts another program.

This is instantiation, like C++ templates: one solid for each distinct set of arguments, shared by the occurrences that use it. Each member is checked on its own body. Nothing is proved for the sizes that nobody asked for.

## Evidence

- Three sizes, 24, 30 and 34 mm, each with a shaft: built in 5.7 s. OCCT reads six valid solids and all nine annotations. The 30 mm member has the volume of the part exported by hand, 83 721.52 mm³.
- A second build runs nothing. After an edit of the `.part` file, all three are refused, and rebuilt.
- 38 mm: refused by the part's own range. A 5 mm wall: refused by a requirement on the parameters, before anything is built. A shaft of the wrong size: refused by the contact, 2.02 mm against 0.02 mm.
- With the bolts closer in, 24 and 30 mm pass and 36 mm is refused, because the foot round of the boss reaches the bolt heads. That solid is valid. It is the case that makes a contract on a family worth having.

## Limits

- One family was tried. ShapeKit was run on Linux only.
- A member can change only the plain-number parameters of its `.part` file, within their ranges.
- Helios cannot build a member. It reports the ones that are missing.
- Unused members stay in the folder.

## Nesting (second step, same day)

`DriveUnit<bore: 24mm>` now picks its own housing and shaft. An occurrence whose arguments use a Template parameter keeps them and names the family. The member is bound when the unit is expanded and asks for it. Everything else about a member is the same.

What else had to change:

- A Template Subassembly can be used in the document that declares it. It needed an Inventory in a second file before.
- An expanded unit no longer held the document's other Templates, so a Firmament Template part inside it had no ports to mate. Its ports now come from the document.
- A part from a module did not get the usual spelling normalisation, so its lowercase `expose` was not seen and its Regions had no faces. This was a fault in every such part, not only in units.
- A unit that places itself is refused. Before, nothing stopped it.
- The dependency lock covers members that appear only after expansion.

Evidence:

- Three drive units give the same solids in the same places as the flat file with six parts and three interfaces: 434 663.34 mm³ in OCCT for both, six valid solids and nine annotations.
- Units inside units, and a unit used from another file, build and ask for their missing members. Four units of three sizes share three housings.
- Refused with one message each: a size outside the part's range, a thin wall, a unit that places itself. A wrong play is refused at all three sizes.

## Names in exported files

Products from modules, families and units were named `__Module_` and a hash. They now have the name and arguments from the source: `Pedestal<bore: 24mm, wall: 7mm>`, `Shaft<D: 23.96mm>`, `DriveUnit<bore: 24mm>`. Assembly listings and the parts list on a drawing use the same names. Product ids are unchanged. Two parts of one name from different files keep one name and different ids.

The first version of this change lost every part annotation in assemblies, because the exporter looked them up by product name. An OCCT count of the new fixture showed zero where there should have been six. They are now found by stable id.

## Parts as arguments (third step)

`Template<type H satisfies BearingHousing> Subassembly DriveUnit` takes any part with the Concept's members. The fixture gives one unit three housings: a ShapeKit family member, a Firmament Struct, and a STEP file with an ordinary `Declare`. Each shaft is sized from its housing's bore (23.96, 27.96 and 29.96 mm), and all three contacts measure 0.02 mm.

- The check is structural, as in TypeScript. The ShapeKit pedestal claims another Concept with more members and still fits.
- It is done on the built body, not on names. The same measuring code serves `Declare` and arguments.
- Instantiation is still one unit per part, as in C++.
- A Firmament part given as an argument is built once more while the unit is expanded, to measure it. The result is not shared with the later build.
- A unit can read diameters only. Positions and distances cannot be read or required yet, so a housing with the right members in the wrong places is found by a contact or not at all. The fourth step closes this.

An error inside a unit was reported at a wrong line when the unit was declared in the same file. It was mapped to the source twice. Fixed.

## Layouts (fourth step)

A `Concept Struct` draws where a Concept's members are, with parameters. A part states the layout it has: `Declare Bought: HousingLayout<bore: 30mm, height: 40mm, …>`. The part is lined up by its frame, and each face is compared with its own place.

Why construction geometry and not relations between faces: a set of `Distance` and `Perpendicular` rules grows into a constraint solver. Here nothing is solved. The numbers are stated, there is one alignment, and every check is one face against one drawn item. Conditions on the numbers stay in `Require`.

First a fault in the step before was fixed. A Concept composed of others asked only for its own members, so a housing without an inherited face was accepted, and a `Declare` was refused for having one. Both now use the composition that other Concepts use.

Evidence, from `housing-layout.firmasm`:

- One unit takes a ShapeKit family member, a Firmament Struct and a STEP file. It sets the shaft's diameter and length and drills a floor plate from the stated numbers.
- OCCT finds nine valid solids, and all twelve holes in the three floor plates on the axes of the bolts above them.
- A bolt hole moved by 2 mm is refused with the point that is empty and the hole that has no point. So are a wrong bore, a wrong height, a missing hole, a hole too many, a foot that faces up, a bore 0.01 mm off centre and a frame turned by 90°.

The first fixture drew the bolts on `Foot`. It passed, but a hole moved at +x was reported at -x: a plane that faces down is seen from below, so its x runs the other way. The square pattern hid this. The fixture now draws on `Face`, and a test covers the other case.

Limits:

- A layout has `Plane`, `Circle2`, `Points<Point2>` and one `DatumFrame`. There are no slots, cones or free axes.
- Hole depth, the diameter of a `Cylinder[]` and tolerances are not checked.
- A `Declare` frame cannot choose its X, so a vendor part turned about its bore cannot be made to fit.
- A part file that states a layout cannot be built alone.
