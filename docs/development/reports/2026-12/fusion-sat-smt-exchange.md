# C0–C1 · Fusion SAT and SMT exchange

The [connector](../../../public/reference/fusion-exchange.md) discovers desktop hosts, stages numbered files, translates in Fusion, then checks Aetheris AP242 against the host's measurements and both STEP reads in FreeCAD. The [Autodesk MCP sample](https://github.com/AutodeskFusion360/FusionMCPSample) demonstrates an in-app script bridge. This tool accepts only a fixed file job, runs interactively and exits.

## Desktop evidence

Tested on Windows with Fusion Personal 2707.1.38, FreeCAD 1.0.2 and OCCT 7.8.1. The SAT v7 specimens came from ezdxf 1.4.5. Fusion permitted reading SAT but refused writing SAT in this session. Fusion generated and reopened the SMT. Each STEP pair contained one valid closed solid.

| Specimen | Width in mm | AP242 volume in mm³ | Worst sampled gap in mm |
| --- | ---: | ---: | ---: |
| Offset SAT, mm | 40 | 8,320 | 0 |
| Same SAT, inches | 1,016 | 136,340,372.48 | 0 |
| Drilled plate, SMT | 40 | 8,093.80532894 | 1.84 × 10⁻¹⁵ or less |

- Temporary bodies reported zero mass properties. Measure the solid attached to the temporary direct design. The raw reader interpreted 40 model units as 400 mm. Reading each file's positive unit scale before measuring restored both scale and translation.
- On the drilled plate, FreeCAD's cut of the Fusion original against its own copy returned an invalid compound. The check instead compares mass properties and measures distance to the other boundary in both directions. Each side of the plate contributed 173 face samples and 135 edge samples. This is finite evidence, with no guarantee between samples.
- A separate FreeCAD plate with the bore at (−6, 3) instead of (6, 3) kept the same volume, area and bounds. Replacing the intermediate and updating its checksum still failed on centroid. Replay also checks changed receipts and files, wrong units, invalid measurements, host refusal and a failed middle item in a mixed batch.

The affected lane with slow tests ran 23 projects with 8,444 passing tests, two skipped and zero failures. CNC and sculpting opt-in suites were outside the selection. The desktop replay runs separately.

## Replay

Follow the guide through the default SMT sample. With ezdxf 1.4.5 available for fixture generation, run

```powershell
python tools/Aetheris.Connectors/verify_exchange.py prepare artifacts/local/three artifacts/local/plate/0.smt
```

Run AetherisExchange once on the new request, then run

```powershell
python tools/Aetheris.Connectors/verify_exchange.py verify artifacts/local/three
```

The replay consumes real translation receipts and uses disposable copies for negative cases. Keep vendor software and generated files outside source control. SOLIDWORKS automation was unregistered here. Parasolid translation and Helios integration remain separate work.
