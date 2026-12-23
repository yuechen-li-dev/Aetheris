# Declared parts and the Partdown extension (spike)

2026-12-22

Question: can a part that ShapeKit builds from Partdown be mated, checked and toleranced in Firmament by its own face names?

Answer: yes, for the part tried here. It uses only ShapeKit's published language and command line.

## Split

- **Aetheris** gets `Declare` and the `*.faces.json` names file. Both are about any STEP file. Nothing in the kernel mentions Partdown.
- **`Aetheris.Partdown`** and its `aetheris-partdown` tool are separate and optional, like the 3DM adapter. They read parameters and feature names, run a ShapeKit command the user supplies, and write the STEP and names files. They contain no ShapeKit code and do not compile Partdown.

## How names are found

ShapeKit's STEP export leaves every `ADVANCED_FACE` name empty, and its `--faces` listing gives geometry without names. It does keep named geometric tolerances and attaches each to its face. So a private copy gets one `profile` tolerance per candidate name and is exported too. ShapeKit resolves the names. The entity numbers are used for the clean export only when both solids are equal entity for entity.

## Evidence

- Pedestal: 10 parameter sets, 130 names compared with the geometry the parameters imply, 0 wrong.
- Pedestal and shaft in a `.firmasm`: OCCT reads two valid solids and all three annotations, attached. At a 32 mm bore, the mate, the contact and the annotations followed.
- Refused, by name: a parameter outside the part's range, a part rebuilt without updating its declaration, a shaft that no longer fits (gap 1.02 mm against 0.02 mm), a bore made 1 mm larger in the Partdown source, a bore made square, a names file from another build, and a member of the wrong kind.

## Bug found on the way

The annotation reader walked shape-aspect relationships both ways, so a tolerance on one hole of a pattern was reported on every hole, and further through shared datums. In the STEP test files 119 annotations changed, all to fewer faces and none to nothing. CTC-04 `Position.1` went from 60 faces to 2. A reader independent of Aetheris agrees on 109; the other 10 attach to edges, for which Aetheris reports the faces beside them.

## Limits

- One part family was tried. Imported STEP or mesh bodies inside a Partdown part were not.
- A declaration is visible only in its own `.firmasm`.
- A contract holds for the file that was built, not for the whole parameter range.
- `Require` compares lengths only, and a cylinder's `Diameter` is the only measured property.
- The names file is not in the dependency lock.
- ShapeKit's licence terms for redistribution are not known here, so nothing of it is bundled.
- Helios does not use this yet.
