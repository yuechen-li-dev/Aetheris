# Convert a SAT or SMT solid to STEP AP242

Use the desktop connector to translate a local solid with Autodesk Fusion, then check the AP242 geometry with Aetheris and FreeCAD. The output can go through the usual [STEP import](../firmament/step-import.md) workflow.

For a pinned Firmament part without an independent FreeCAD check, [convert the job](cad-interop.md#convert-a-supplier-job-without-freecad) after running the Fusion script.

## Run a known part

From the Aetheris checkout in PowerShell, with .NET 10, Fusion and FreeCAD installed, run

```powershell
dotnet build tools/Aetheris.Connectors -c Release
$tool = 'tools/Aetheris.Connectors/bin/Release/net10.0/Aetheris.Connectors.dll'
dotnet $tool discover
dotnet $tool sample artifacts/local/plate
```

Discovery checks common Windows Fusion installs, the SOLIDWORKS COM registration and an actual FreeCAD worker. Set `AETHERIS_FUSION_EXE` for a custom installation or `AETHERIS_FREECAD_PYTHON` to a Python executable with FreeCAD and Part. Only a translation tests the edition's actual permissions.

In Fusion press **Shift+S**. In **Scripts and Add-Ins**, add the local script folder `tools/Aetheris.Connectors/AetherisExchange` once. Run **AetherisExchange** and select `artifacts/local/plate/request.json`. Use the script from your own checkout. Each run creates and closes its own temporary designs. It returns to the previously active document.

Then run

```powershell
dotnet $tool qualify artifacts/local/plate
```

The sample is a 40 × 26 × 8 mm plate with a Ø6 mm through bore at (6, 3) mm. Fusion writes SMT, reads it back and exports STEP. The checker compares the measurements with the analytical plate. To exercise SAT generation on editions that permit it, use `sample artifacts/local/plate-sat sat`.

## Use your files

Replace the sample command with `dotnet $tool prepare artifacts/local/job myPart.sat otherPart.smt`. Run the same Fusion script on that job's request and run `dotnet $tool qualify artifacts/local/job`. Use a new directory for each batch of 1–64 files. The job holds local copies of the inputs, intermediate files and measurements. Treat it as sensitive as the original designs.

- `request.json` records input order and checksums. `fusion.json` records the host version, API presence, millimetres per model unit, measured geometry and per-file errors. Checksums detect accidental changes. Use trusted jobs only.
- Each check creates a fresh `check-*` directory. Use only the numbered **.ap242.step** files listed as passed in its `report.json`. Intermediate STEP and candidate files are diagnostic. A failed item sets a nonzero exit status even if other items pass.
- Aetheris requires exact boundary representation on import and reimport, enforces export preflight and integrates the closed boundary. FreeCAD checks both STEP solids for validity and closure. Area and volume must agree with Fusion to 0.02%, centroid and bounds to 0.001 mm. The maximum sampled distance in either direction between STEP boundaries must be at most 0.001 mm. Sampling does not prove global equivalence.
- Supply one closed solid per text file with a positive unit scale. If units are missing, set them in the source CAD system and export again. Split assemblies into parts. For unsupported SAT revisions, try SAT v7 or have the source system write STEP directly.
- The connector transfers shape. It does not reconstruct history, assemblies, colors or PMI. Missing boundary integrals, unmeasurable trims or inconsistent measurements block qualification. Review the failed item before using the geometry.

See also [the CLI reference](cli.md) and [Autodesk's temporary body import API](https://help.autodesk.com/cloudhelp/ENU/Fusion-360-API/files/fusion_TemporaryBRepManager_createFromFile.htm).

Use the translated job with [Firmament Inventory and Open CASCADE queries](cad-interop.md).
