# FEA named regions, A1

## First half: Regions in Models, analyses and PMI

`Region Name { faces: [...] }` and `Region Name { feature: Body.Hole }` in a Model or Struct, usable as an analysis
condition's `region:` and as a PMI target. `region: Datum(A)` also works.

**How.** `NamedRegionAuthoring` runs in the shared parser after Template and Feature expansion. It resolves each Region to
the selectors an author would otherwise write, blanks the declaration, and replaces PMI targets that name one. The FEA
compiler does the same lookup for conditions. No geometry, export or solver code changed.

**Evidence.**

| Comparison | Result |
| --- | --- |
| Pin plate, slotted strap (Compose), and a cantilever through `Datum(A)`, named against selector form | Every field of the CLI report is identical except the source hash, timings and the added `regionName` |
| Box, Compose with PMI, and an Assembly of Template parts, with and without Regions | STEP files byte-identical |

**Also fixed.** A body declared with `InlineStep Source { ... }` could not select a face by STEP entity in an Analysis; only
the `inlineSTEP("...")` form could. Both now give identical results.

**Left for the second half or later.**
- `expose { Region ... }` and assembly ports, which are the second half.
- A condition on a Region with several faces rejects (`fea-region-multiple-faces`). A `Force` needs its total split by
  area, and a `Fixed` needs one reaction for the set.
- Profile sides such as `Plate.Side("profile:...")`.
- The name appears on conditions, not yet on reactions, applied-load evidence or stress maxima.
- A Region's faces are checked when something uses them. The declaration checks the body and feature names only.

**Lane.** `affected --include-slow --jobs 1`, 22 projects: 21 passed. `Aetheris.Kernel.Firmament.Tests` failed two tests (the
pinned construct list, which now includes `Region`, and a faulty comparison in a new test). After fixing those two test files
the whole project was rerun: 4,588 passed.

## Second half: assembly ports and conditions on several faces

**Ports.** `expose { Region TopFace; }` publishes a Region; a Subassembly re-exports it with `Region Pad = Post.TopFace;`.
Subassembly aliases resolve before any body exists, so the port is published by name at parse and bound once the
definition's body is built. Hole, slot, pocket and profile-wall faces come from the build's correspondence, carried to the
re-imported body by STEP entity number; nothing is matched by geometry. Axis faces (`face(+Z)`) use the support-plane rule
PMI uses. A placed occurrence shares its definition's FaceIds. A session that reuses a definition rebinds the port to the
copied body.

**Several faces.** The compiler turns one condition on N faces into N single-face conditions, and splits a `Force` by exact
face area. The solver, the shell and plate modes and the Abaqus export therefore see only the form they already handled, and
none can drop a face. Reactions are added back under the authored name.

**Evidence.**

| Check | Result |
| --- | --- |
| World position of ports: Template parts, stacked parts, Pattern entries, a Subassembly in a Subassembly, module parts | Match the placed occurrence bodies |
| Fixed, Force and Pressure on several faces against one condition per face with the split worked by hand | Displacements equal to 1e-9; one reaction, carrying the full 1100 N |
| STEP of a part with and without exposed Regions | Byte-identical |
| STEP of 62 canonical Extrude and Revolve models against the previous build | 48 identical, 11 build in neither, 3 differ (below) |
| AP242 of the coaxial knob, V8 engine and guitar assemblies against the previous build | Byte-identical |

**Fixed on the way.**
- Sibling parts in one Model shared a single Region namespace. Each part now has its own.
- A Mold whose part is an `Extrude` silently lost its mold, gate and ejector notes in STEP, because that route did not report
  its face entities. It does now. These are the three files that differ; the change adds notes only.

**Not done.**
- Revolved walls and the round wall of a primitive `Cylinder` have no name. Draw the shaft as an Extrude.
- Only a custom `Interface` role can use a Region port. `Interface<Contact>` is B1.
- A `Force` over several faces needs all of them flat.
- Region names on applied-load evidence and stress maxima.

**Lane.** `affected --include-slow --jobs 1`: 18 projects, 0 failed.
