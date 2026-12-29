# C15 · tool access on an M8 assembly

[The fixture](../../../../fixtures/Canonical/AssemblyInterfaces/fastener-access.firmament)
seats a smooth M8 hex bolt on a plate with a 9 mm through hole. The bolt
and plate remain unchanged while the tool and guard vary.

| Check | Compiler outcome |
| --- | --- |
| Box wrench 45° to 135° | Clear, minimum gap 5.192388 mm |
| Box wrench −45° to 45°, or the reverse | Guard blocks the handle between the ends |
| Remove guard first | Clear at the fastener step |
| Raise the guard above the sweep | Clear unless it crosses an axial handle path |
| Move guard center from X=17 to X=11 mm | Bare bolt clears, Ø19 socket fails with −0.5 mm signed gap |
| Same narrow space, Ø16.5 socket | Clear with 0.5 mm allowance |
| Claim 12 mm flats or 6 mm engagement | Unresolved |

The clearance test clips placed mesh triangles to the axial reach of the
socket and the wrench's two endpoint approaches. For the stroke itself it
clips to the seated handle slab and measures distance to the circular sector
swept by the handle centerline. In the wedge, the closest radial distance
suffices. Outside it, check both bounding segments. Dilating by half the
handle width accounts for the rounded end. The UI samples angles for
inspection only. [Scope and assumptions](../../../public/firmament/tool-access.md).

## Independent check

From HeliosCAD, with the CLI on PATH and a new output directory:

```powershell
aetheris exchange out solidworks artifacts/local/drive-check fixtures/showcase/tool-access/access.firmasm
& 'C:\Program Files\FreeCAD 1.0\bin\python.exe' scripts/check-tool-access.py artifacts/local/drive-check
```

This stages the exchange inputs locally. FreeCAD 1.0.2 read the STEP
definitions and applied their placements. Its solid intersection test found
zero common volume at −45° and +45°, 96 mm³ at 0°, and zero at +90° and
+135°. The gap at +45° was 5.192388 mm. At X=11 mm, the socket occupied
18.3762 mm³ of guard material while the bolt still cleared. These samples
cross-check the fixture, without qualifying unmodeled drive geometry.
