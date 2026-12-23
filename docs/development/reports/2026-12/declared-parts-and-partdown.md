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
- `Require` compares lengths and checks where holes open. A cylinder's `Diameter` is the only measured size.
- The names file is not in the dependency lock.
- ShapeKit's licence terms for redistribution are not known here, so nothing of it is bundled.
- Helios cannot run ShapeKit, so a changed part has to be exported outside it.
- The editor's checks come from the published guide. They are not a compiler and accept things ShapeKit may refuse.
- We found no published statement on whether Partdown's definition may be reimplemented, and no existing language server. The editor support is therefore part of Helios's Claude edition and is not a separate package.

## A valid solid that is a wrong part

The user rounded the pedestal's base edge by 9 mm in 3D Builds. The round runs through the four counterbores. The solid is valid and the first contract accepted it. `Opens(Heads, Deck)` states what was missing, and refuses it: 4 of 4 holes, 31 % of each rim left on the deck. Rounds of 1 and 3 mm still pass.

That solid also showed two importer faults, both from assuming that a band of a torus is bounded by plain circles. Here the 9 mm round cuts one edge of the foot round into a wavy one. The face was refused, and once admitted it was given the wrong side. A band is now recognised by its two boundaries going once round the axis in opposite directions, and the source's `same_sense` chooses the side. OCCT volume: 79 018.90 mm³ in ShapeKit's file, 79 018.74 mm³ in ours. STL and OBJ meshing of such a face is still unsupported; display is not affected.

The first version of that fix returned before the torus projection diagnostics were reported, for plain bands too. FTC-11's diagnostics test caught it. The check now runs after them and changes nothing for bands with constant boundaries.

## In Helios

A Partdown part is an ordinary project file, like a STEP file from any other tool. The `.part` is the source, and the STEP and names files are what it was built into. The names file records the source's name and hash. If the source in the project no longer matches, the compiler refuses the declaration (`firmament-declare-source-changed`), so an edited part cannot be mistaken for a built one. The same check runs on disk and in a snapshot.

**Add** puts files into the open project. New parts get a `Declare` with the values they were built with. Files the project already has are replaced in place, which is how a rebuilt part returns.

Run with ShapeKit on the command line: the bore was changed from 30 to 32 mm in the `.part` file. The build was refused because the source had changed. After the export it was refused because the declaration still said 30 mm. With 32 mm there it was refused because the shaft has a gap of 1.02 mm in place of 0.02 mm.

The browser test covers the loop: an assembly that lacks its part, adding the part, changing the bore to 32 mm, the refused build, and restoring the source. The re-export itself is ShapeKit's step and is not in that test.

## Found in the browser tests

A round hole drawn as a loop of a Profile, as in lesson 2, stopped the Helios worker: "Duplicate construction correspondence". The wall had two owners, the circle and its loop. An edge shared by two stacked sections had the same fault. The second name is now an alias. Of 575 fixtures that build with a correspondence, 5 were affected and none are now. No kernel test had built the editor's source map for a drawn round hole; `SourceMapOwnershipTests` does. The fault is older than this work, since the lines are unchanged since at least 5 December.
