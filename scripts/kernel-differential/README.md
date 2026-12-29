# Replaying the kernel comparison

This optional developer test compares explicit solid operations, then reads the exported STEP files with an independent kernel. The ordinary .NET regressions need no external kernels.

Use the .NET 10 SDK, Python 3.10 with `cadquery-ocp-novtk==7.8.1.1.post1`, and FreeCAD 1.0.2's own Python with Part. The two Python processes load separate OCCT bindings. Build [ShapeIt's CADability project](https://github.com/FriendsOfCADability/ShapeIt/tree/ca56330e5e68c9c96808fd008b4e4e2e4d599f9c/CADability) at the linked revision in Release. The driver also restores CADability 2.1.0 from NuGet in a separate scratch project. Both libraries use the same assembly name.

From the Aetheris root on Windows, with `$shapeit` pointing to the extracted ShapeIt source directory, run:

```powershell
dotnet build Aetheris.CLI -c Release
dotnet build "$shapeit/CADability/CADability.csproj" -c Release -p:GeneratePackageOnBuild=false
python -m venv artifacts/local/k1-venv
& artifacts/local/k1-venv/Scripts/python.exe -m pip install cadquery-ocp-novtk==7.8.1.1.post1
& artifacts/local/k1-venv/Scripts/python.exe scripts/kernel-differential/run.py `
  --cli Aetheris.CLI/bin/Release/net10.0/aetheris.exe `
  --shapeit "$shapeit/CADability/bin/Release/netstandard2.0/CADability.dll" `
  --freecad-python "C:/Program Files/FreeCAD 1.0/bin/python.exe"
```

The first line names a fresh run directory under `artifacts/local/kernel-differential`. Each part has a case specification, generated Firmament source, outputs, process exit codes and logs. The per-case CLI and C# processes have a 60 s limit. The FreeCAD and adaptive passes run separately over the collected files.

- `results.csv` retains the default FreeCAD volume and all observed failures. The native rows are API-specific. Aetheris uses CLI measure (including its own STEP read), the two C# libraries provide signed mesh volumes and membership on oriented shells, and FreeCAD provides Part measurements. Blank fields mean unmeasured.
- The STEP rows apply the same FreeCAD checks to every producer. The independent adaptive read in `adaptive.csv` adds a second volume from OCCT's adaptive Gauss integration. A corrected volume can clear only a volume disagreement. Other findings remain. Duplicate coincident instances count as multiple solids.
- The between rows apply the second tool in OCCT after checking the first STEP for the expected solid count, connected boundaries, closure, orientation, volume and material probes. An invalid first cut stops that sequence. This tests a cross-kernel handoff.
- Budgets are 1e−5 mm³ for cuts and 0.003 mm³ for crossing cylinders. For the latter, the analytic section integral and adaptive STEP reading must also lie within Aetheris's own reported interval. These thresholds compare this corpus at its supplied scale.
- Aetheris disagreements fail the run. Other kernels' differences remain in the CSV as evidence. Never establish truth by voting.

To repeat only the measurements, pass the run directory to `check.py` using FreeCAD Python, then to `adaptive.py` using the Python environment with OCP. For the fast local checks after a Release build, run:

```powershell
dotnet test Aetheris.Kernel.Firmament.Tests -c Release --no-build --filter "FullyQualifiedName~RegionCutSequenceTests|FullyQualifiedName~CrossedCylinderInterval"
```

## K7 sections and reconstruction

Use the ShapeIt build and Python environment above. The section comparison uses the OCP bindings directly. The reconstruction check needs only Python and the Aetheris CLI.

```powershell
& artifacts/local/k1-venv/Scripts/python.exe -B scripts/kernel-differential/sections.py --shapeit "$shapeit/CADability/bin/Release/netstandard2.0/CADability.dll"
python scripts/kernel-differential/reconstruct.py --cli Aetheris.CLI/bin/Release/net10.0/aetheris.exe
```

Both scripts write under `artifacts/local/k7`. Each run replaces the previous observations. In `sections.json`, each row records branch endpoints, maximum errors for the two lifted traces and maximum violation of the implicit equations or height window. A null acceptance means that the API returns geometry without a contact classification. The run fails on a missing observation or an Aetheris disagreement with the analytic cases. Other API differences remain visible.

The five generated `tube-*.ply` files exercise [radial fit evidence](../../docs/public/experimental/cylinder-fit.md). The script verifies the analytic chord error and the identities of triangles affected by a dent. Each JSON report belongs to its original PLY.
