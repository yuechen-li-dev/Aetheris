# C2 · Parasolid exchange through SOLIDWORKS

[Usage and limits](../../../public/reference/parasolid-exchange.md)

Windows Installer recorded successful removal of SOLIDWORKS 2026 SP04 on December 27. Only the launcher, shared helpers and profile data remained. Installing R2027x restored both SldWorks.Application and SldWorks.Application.35. Discovery now checks versioned registration, installation paths and running processes independently.

On SOLIDWORKS Design Professional for Makers 2027 SP0.0 the running instance was accessible, but dynamic dispatch failed at GetDocumentCount with TYPE_E_ELEMENTNOTFOUND. The connector uses the running installation's interop assembly and its typed interfaces. It identifies the process and checks document identity before exporting or closing any imported part. An existing Part1 remained open. No vendor assemblies are distributed.

## Desktop checks

Two runs began with the 40 × 26 × 8 mm Fusion plate. Each saved a text and binary Parasolid, reopened each in SOLIDWORKS, measured the body, exported STEP and ran Aetheris exact B-rep import, AP242 export with enforced preflight, and reimport. A separate prepared batch used the existing X_T and X_B as inputs. All six translations passed, with zero STEP save warnings. The two formats produced byte-identical Aetheris AP242 for the plate.

- FreeCAD 1.0.2 with OCCT 7.8.1 measured 8,093.80532894 mm³ volume and 3,230.24777961 mm² area. Worst sampled boundary gap against the seed was below 3.5 × 10⁻¹⁵ mm. These are sampled comparisons on a single design.
- The original cylindrical face became two half cylinders in SOLIDWORKS STEP. Both measured radius 3 mm with the axis at (6, 3) mm. The current CLI reports one enclosed manifold, eight faces and zero missing pcurves. An older global 2.0.0-preview.3 CLI rejected SURFACE_CURVE.
- After the paired sample run, `python tools/Aetheris.Connectors/verify_exchange.py verify-parasolid artifacts/local/pair` checks both references and rejects a changed seed, a wrong unit conversion and a shifted centroid. The Fusion replay and affected lane with slow tests passed independently. The latter ran 23 projects with 8,444 passing tests and two skipped.

Further qualification needs unrelated supplier parts, assemblies and freeform faces. This run covers desktop geometry exchange, without validating browser use or commercial deployment.
