# K1 · Assembly scoping and differential solid tests

## Assembly regression

The two [K0 failures](kernel-k0.md) shared a 48 × 48 × 40 mm spacer drilled through at Ø9. Adding an unused Box template to its catalog switched the spacer from PrismaticSectionStack to BrepBoreCut. The box lowering pass counted every template containing a primitive. With two candidates it skipped lowering.

[FirmamentV2Parser](../../../../Aetheris.Kernel.Firmament/FirmamentV2/FirmamentV2Parser.cs) now follows the model's applied Struct names to find the stock template. The original binder still validates the specialized document. The isolated, unrelated-box, full-catalog and sibling-profile CLI builds all produced STEP SHA-256 prefix `5122B3C8051AD55F`. The [assembly comparison](../../../../Aetheris.Kernel.Firmament.Tests/Assembly/AssemblyDeclarationScopeTests.cs) now requires equality for hinge-contacts too. Its former expected mismatch is gone.

## Differential replay

The [runner and reproduction instructions](../../../../scripts/kernel-differential/README.md) cover ten cavity, pocket and through-cut cases, three cylinder-to-box positions at and ±0.001 mm from tangency, and eleven perpendicular cylinder intersections. Tests use material probes, oriented connected boundaries, independent volumes and STEP exchange. The [ordinary cut regressions](../../../../Aetheris.Kernel.Firmament.Tests/RegionCutSequenceTests.cs) also re-export the imported BRep and check it again.

| Producer | Native checks | STEP via FreeCAD default | STEP with adaptive OCCT volume | STEP between cuts |
| --- | ---: | ---: | ---: | ---: |
| Aetheris | 24/24 | 14/24 | 24/24 | 6/6 |
| CADability 2.1.0 (NuGet) | 20/24 | 0/24 | 0/24 | 0/6 |
| ShapeIt ca56330e | 20/24 | 19/24 | 20/24 | 6/6 |
| FreeCAD 1.0.2 / OCCT 7.8.1 | 14/24 | 14/24 | 22/24 | 6/6 |

Native checks differ by API. The common STEP checks test one particular reader and the selected export path. The last column hands a checked first operation to OCCT for the second cut. These are diagnostic comparisons on deliberately difficult examples, not a general ranking.

### What the failures mean

- **Cavities.** From 1,000 mm³, subtracting two internal 2 mm cubes should leave 984 mm³. CADability returned 992 in both orders. The point inside the first void was material again. It also lost the first void before a pocket and before a through-cut. ShapeIt kept all three connected boundaries inside one shell object. Their signed contributions were +1000, −8 and −8.
- **Duplicate occurrences.** FreeCAD Part.read returned two coincident partner solids for all 24 CADability files. In the first cavity example the file contains one BREP_WITH_VOIDS definition and a mapped reference under another representation. The reader counted 1,984 mm³. The harness refuses to select a single copy silently. The duplicate explains the entire CADability exchange column, independently of the four native cut failures.
- **Near equality.** At radius 4.999999 mm ShapeIt returned about 1,570.7957 mm³, consistent with an entire cylinder. Point (6,1,0) was inside, although it lies outside the upright cylinder. Three positive offsets also exceeded the volume budget. Two of OCCT's own STEP reimports at ±0.0000001 mm failed validity checks even though their adaptive volumes were close.
- **Quadrature.** At 4.99999 mm the same Aetheris file gave 675.345402 mm³ from FreeCAD's default volume and 666.664649 mm³ from OCCT adaptive integration. Independent sections give 666.664667 mm³. Four transverse slices at y = 0.123, 1, 2.5 and 4.99 mm matched the rectangular areas within 2e−7 mm². The largest adaptive error across Aetheris exports was 0.000140 mm³. All eleven adaptive cylinder readings lay within the published intervals. Keep the default observations and use explicit adaptive integration for disputed volumes.

## Qualification

Windows Release, `python scripts/test-lane.py affected --include-slow --jobs 4` passed all 23 projects with 8,669 tests passed and two optional drawing skips. Repeating the drawing project with AETHERIS_TEST_PDFTOPPM set passed all 16 tests. The lane excludes Release, Cnc and Sculpting. The four-kernel run produced 216 rows including 24 intermediate handoffs. ShapeIt's optional debugger visualizer was missing during its build. The geometry assembly built and ran.

Local evidence is under `artifacts/local/k1/`. The first line of `final.log` identifies the run directory containing `results.csv`, `adaptive.csv`, inputs and STEP outputs.
