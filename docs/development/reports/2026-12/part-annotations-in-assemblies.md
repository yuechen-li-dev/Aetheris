# Imported part annotations in assemblies

2026-12-22

## What was wrong

- A `Step(...)` part with PMI was refused in an Assembly unless it was imported with `geometryOnly: true`, which drops the PMI.
- The assembly writer renumbered entity references inside text. A note `TAP #10-32` in any definition but the first would have changed.

## What changed

The definition of a `Step(...)` part keeps the STEP text its body was read from. `DefinitionPmi` reads the semantic annotations of that text against that body with `Step242PmiTransfer`, and `Step242AssemblyExporter` passes them to the ordinary part writer. They are therefore written once per shared product.

A STEP part whose annotations cannot be carried whole is refused at compile time, by path, with the transfer's reason. `geometryOnly: true` output is unchanged byte for byte.

## Evidence

- 16 NIST AP242 parts, two occurrences each: every annotation in the part export is in the assembly export, on the same geometry (a reader independent of Aetheris).
- One NIST file with only graphical annotations is refused in an assembly. It is refused as a part too.
- OCCT's GD&T reader returns the same counts of dimensions, tolerances and datums for part and assembly, all attached to shapes (ShapeKit pedestal, CTC-01, STC-10).

## Limits

- `Assembly = Step(...)` still requires `geometryOnly: true` on an annotated file. That now includes assemblies exported by Aetheris that contain annotated STEP parts.
- Part annotations are not checked against each other across parts.

## Decision reversed: Firmament parts keep their PMI too

The same day the user decided that a Firmament part's PMI goes with it into an assembly, and that the assembly's own PMI wins on a conflict. This replaces the PMI ownership decision in `2026-10/code-native-assembly-primitives-and-revolve.md`. What still holds from it: part PMI is not an assembly requirement.

A conflict is an assembly `Note` with the name of an annotation on the part it targets. `Step242PmiTransfer.Without` removes that record with everything that only describes it, and refuses when another record depends on it. If other occurrences keep the annotation, the targeted one gets its own product, which repeats the geometry.

Aetheris wrote a toleranced size's face link after its own property record, and OCCT then did not find the size. The link is now written first: OCCT reads 15 of 15 sizes in `showcase-bearing-mount.firmament`, where it had read none of the test plate's.
