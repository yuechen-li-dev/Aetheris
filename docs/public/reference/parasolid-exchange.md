# Convert Parasolid solids to STEP AP242 with SOLIDWORKS

Use the Windows desktop connector to open local X_T and X_B parts in SOLIDWORKS, measure each imported solid, and check the Aetheris AP242 rewrite with FreeCAD. You need .NET 10, a licensed SOLIDWORKS desktop session and a Python installation with FreeCAD and Part.

## Try both formats on a known part

From the Aetheris checkout in PowerShell, choose a single-solid STEP. The following example uses the drilled plate from the [Fusion example](fusion-exchange.md).

```powershell
dotnet build tools/Aetheris.Connectors -c Release
$tool = 'tools/Aetheris.Connectors/bin/Release/net10.0/Aetheris.Connectors.dll'
dotnet $tool discover
dotnet $tool sample artifacts/local/pair parasolid artifacts/local/plate/0.step
```

Open one SOLIDWORKS desktop session, finish sign-in and leave the session idle during the batch. The connector identifies open documents before each import. If a staged name conflicts with an open part, save and close the conflicting document first. Run

```powershell
dotnet $tool solidworks artifacts/local/pair
```

The sample opens a local copy of the STEP, saves both Parasolid formats and closes the part. It imports each saved file into a fresh document. FreeCAD checks each result against both the original STEP and the STEP exported from the reopened Parasolid part. This extra comparison can detect an error introduced while writing or reading Parasolid.

## Translate existing parts

```powershell
dotnet $tool prepare artifacts/local/customer part.x_t plate.x_b
dotnet $tool solidworks artifacts/local/customer
```

Supply a new directory and 1–64 files. Keep SAT and SMT files in a separate Fusion job. Each source must yield a single solid, including hidden bodies, with no additional sheets. Assemblies, design history, colors and semantic PMI are outside this workflow.

The job holds copies of your data. Keep it private. The connector records source and STEP checksums, SOLIDWORKS revision, measurements, export warnings and failures in `solidworks.json`. The measurements use millimetres, square millimetres and cubic millimetres after conversion from the SOLIDWORKS API's SI values.

Open the printed `report.json` and use only the **.ap242.step** files marked as passed. A failed item sets a nonzero exit code. Recheck a translated batch with `dotnet $tool qualify artifacts/local/customer`. Each check creates a fresh directory. Aetheris enforces exact B-rep import, preflight and reimport. FreeCAD checks validity, closure, bounds, mass properties and sampled edge and face distances in both directions. Limits are 0.02% for volume and area and 0.001 mm for centroid, bounds and sampled distances. The sampling check is finite.

## Troubleshooting

- If discovery finds only the 3DEXPERIENCE launcher, verify that the desktop application finished installing. A web launcher or login helper cannot translate a model.
- If a process is visible but automation fails, finish launching SOLIDWORKS, dismiss dialogs and use the same Windows account and elevation for both programs. The connector attaches to a running session. It does not install or register applications.
- For independent qualification, set `AETHERIS_FREECAD_PYTHON` to FreeCAD's Python executable.
  To work without FreeCAD, use `dotnet $tool translate-solidworks artifacts/local/customer`
  for a fresh staged job, then [convert the translated job](cad-interop.md#convert-a-supplier-job-without-freecad).
- If translation stops partway through writing files, retain the job for diagnosis and prepare a fresh directory. If a solid fails the checks, review units, body count and geometry in the source CAD tool.

See [STEP import](../firmament/step-import.md) and [SOLIDWORKS Parasolid exchange](https://help.solidworks.com/2026/english/solidworks/sldworks/c_parasolid_files.htm).

Use the translated job with [Firmament Inventory and Open CASCADE queries](cad-interop.md).
