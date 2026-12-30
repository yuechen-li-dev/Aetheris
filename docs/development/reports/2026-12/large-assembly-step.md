# L3 · Real STEP assemblies

**Helios can draw the printer interactively once it has the meshes. It cannot yet open it as an editable project.** Even this 560-solid machine costs more to import than the [10,000-body conveyor](large-assembly-picking.md). Model detail, exchange fidelity and project packaging dominate this workload.

[L3b inspection](large-assembly-step-inspection.md) adds a read-only browser path for all three files. Editable admission remains a separate check.

## Three local files

These are independent local inputs. Keep the models, generated workspaces, ledgers and pictures outside Git. Hash prefixes identify the exact inputs.

| File | SHA-256 prefix | Bytes | FreeCAD Part.read | Aetheris native STEP import | Editable result |
|---|---|---:|---:|---|---|
| core_one_assembly.step | A19BC1591B39 | 61,178,783 | 16.10 s, 560 solids | 58–67 s, 193 geometric definitions, 560 solid placements and 364 grouping nodes | Component files alone exceed the workspace limit |
| raspberry_pi_4_model_b.step | 1906D615405B | 52,486,607 | 6.62 s, 89 solids | 12–14 s, 89 flat solids | Fits the package. Validation reports 86 overlaps |
| SO101 Assembly.step | F754BE357083 | 20,496,014 | 5.09 s, 266 solids | Stops at Wiring_holder v1:1, usage #1208, product #327220 | No solid or children for this occurrence. Requires explicit handling for surface-only and empty products |

These timings are individual development runs, including some with other builds running. FreeCAD reads the file into a shape. Aetheris parses an in-memory string, builds exact bodies, qualifies geometry and computes exchange hashes. The two clocks cover different work. Chrome's pre-change local production build (b3728366) reported Needs attention after about 4.1 s on the printer and 2.1 s on the arm. The Pi reached a generated project at 62 s and Build failed at 105 s. The post-change results below use the native importer, the same capped package builder as the web runtime, and separate Telos packet replay. No post-change browser editor success is claimed.

## What changed

The printer and arm initially failed with missing geometry. Their product shape frames link to advanced BRep representations through untransformed shape relationships. Follow these in either direction while keeping transformed occurrence links separate. A product with both local solids and child products needs identity-placed children for its own material, even for a single solid. Otherwise the project writer stops at the parent. Index occurrence reachability and parenthood once. Report omitted surface models on hierarchical imports too.

A second refusal treated a tiny round as having no radial direction whenever the file accuracy exceeded its radius. Cap the degeneracy threshold relative to the radius. The plane and radius error checks remain in force. Tests include a zero projected radius and a 0.005 mm quarter circle with 0.01 mm declared accuracy.

## Geometry checks

FreeCADCmd provided an independent ledger. Compare per-solid face counts and one-to-one unordered world-space vertex coordinates within 0.00001 mm, preserving multiplicity across both vertices and occurrences. This checks placement and some topology. It cannot prove identical surfaces, connectivity, volume or collision freedom.

- The Pi matched **89/89** with 8,027 solid faces. FreeCAD counted 11,217 faces overall. Aetheris warns about 1,978 omitted surface models.
- The printer matched **559/560** with 37,709 solid faces in both ledgers. FreeCAD counted 39,330 faces overall. Aetheris reports one omitted surface model. Maximum matched vertex discrepancy was 4.73e-13 mm. Loveboard mount E3 v10:1, solid #19551, has 349 faces and 612 vertices versus 349 and 611. Every FreeCAD vertex has a counterpart. The additional point (26.8651597983, −24.9790758167, 430.8635826759) mm lies on a FreeCAD face within 2.5e-14 mm, 0.000295 mm from the closest edge and 1.17029 mm from the closest vertex. Keep the strict comparison red.
- The arm remains refused. Skipping missing leaves would make the assembly appear more complete than the evidence permits.

## Time and detail

One printer run spent 2.32 s parsing, 62.33 s importing and hashing definitions, and 0.064 s building the hierarchy. Strict display meshing failed on seven definitions in 10.31 s. Five encountered planar ellipse containment, one a non-simple planar loop and one an empty trimmed surface. Retrying only these definitions through the existing bounded partial mesher brought total meshing to 11.34 s with four workers. Empty ranges also occurred on otherwise accepted definitions. **27 of 21,500 definition faces lack triangles, affecting 96 placed faces**. Every missing face has an ID and diagnostic. The benchmark writes a separate partial packet, labels the image and exits nonzero. The normal build still refuses failed definitions.

One 551,954,222-byte JSON document failed in Chrome with `Unexpected end of JSON input`. The replay harness now writes the placement header followed by one definition per line. It takes about 2.1 s to serialize the printer. This is benchmark transport only. The full editor still uses its existing project contract.

| Telos with edges, 1280 × 720 | Printer, partial | Pi, solids only |
|---|---:|---:|
| Unique triangles / placed triangles | 6,576,060 / 39,376,186 | 143,665 / 143,665 |
| Instances / draws / culled at fit | 560 / 194 / 0 | 89 / 90 / 0 |
| Loopback read and decode | 1,269 ms | 59 ms |
| Scene adaptation / first submission through GPU completion | 49 / 456 ms | 10 / 79 ms |
| Completed frames per second, 20 s orbit | 93.5 | 131.9 |
| Frame interval p95 | 23.2 ms | 8.1 ms |
| Face hits / grid samples | 169 / 704 | 128 / 704 |
| Hit-only median / p95 / max | 1.9 / 14.3 / 38.3 ms | 0.3 / 1.3 / 2.5 ms |

Chrome WebGPU on NVIDIA Ampere, DPR 1, one full revolution, queue completion after every render. Timings exclude host startup. Picks check that each returned face belongs to a nonempty range of the selected occurrence's definition. The grid does not independently establish frontmost hits. Six fastener definitions account for 32,631,528 placed triangles (82.9%). The largest alone repeats 375,528 triangles 31 times.

## The next opening-time problem

The native CLI produced a printer project in about 65 s. The resulting STEP components total 296,625,654 bytes, against the browser's 64 MiB project limit. The final capped run returned `Importer.Assembly.WorkspaceSize` in 1.53 s after import. The Pi passed the same packaging check in 1.44 s. An uncapped native inspect then took about 117 s, reporting 14 reimport failures across five components (three trim projection and eleven pcurve diagnostics), plus 91 overlap reports on incomplete geometry. Neither these counts nor the Pi overlaps establish unintended interference. Supplier assemblies can include modeled fastener fits without any mating policy.

Prioritize a read-only inspection path backed by the original source and occurrence graph. Keep the validated project path separate. Profile per-definition recovery and export hashing, then avoid the export/reimport round trip for inspection. Track missing face IDs and surface-only products explicitly. Benchmark screen-space detail on the repeated fasteners only after preserving full-resolution selection and measurement.

The final replay produced byte-identical packets on both files after the warning and reachability changes. The focused Step242 suite passed 572 tests and the assembly display and M2 filters passed 14.

## Reproduce locally

Run from Aetheris using a fresh run name and a new reference path. The PowerShell example assumes a local FreeCAD installation.

```powershell
$dir = Join-Path (Get-Location) 'artifacts/local/large-assembly'
$env:STEP_INPUT = "$HOME/Downloads/core_one_assembly.step"
$env:STEP_REFERENCE = "$dir/printer-reference.json"
dotnet build scripts/large-assembly/step.cs -c Release -o "$dir/l3bin"
dotnet "$dir/l3bin/step.dll" $env:STEP_INPUT printer
& 'C:/Program Files/FreeCAD 1.0/bin/freecadcmd.exe' scripts/large-assembly/freecad-step.py
python scripts/large-assembly/compare-step.py "$dir/printer/ledger.json" $env:STEP_REFERENCE
```

The native probe returns 1 on import refusal, 2 on an empty definition, 3 for a partial preview and 4 for a complete mesh with workspace refusal. Check the separate workspace result even on exit 3. Workspace preparation does not compile the generated project. The comparison exits 1 for any mismatch. Run the renderer separately from the sibling HeliosCAD checkout with its local production SDK installed and Chrome available.

```powershell
node scripts/benchmark-step-assembly.mjs printer 20 --partial
```

Omit `--partial` for a complete packet. Partial playback returns 3. Timings are JSON on stdout. The image and packet stay under the chosen run directory.
