# FreeCAD comparison tool

Use this for independent OCCT checks while working on Aetheris. The .NET client keeps one headless Python child alive for a batch. FreeCAD owns its geometry in that child. The Aetheris runtime and its test suite have no FreeCAD dependency.

For the typed C# SDK and CLI see [native CAD interop](../../docs/public/reference/cad-interop.md).
The worker and client live in `Aetheris.Interop`. Run the following to replay the translated
sample jobs after building the CLI and connector in Release mode.

```powershell
python tools/Aetheris.Connectors/verify_exchange.py verify-inventory artifacts/local/pair artifacts/local/translated-fusion
python tools/Aetheris.Connectors/verify_exchange.py verify-fit artifacts/local/pair artifacts/local/translated-fusion
```

## Run

From the repository root, run the following with the .NET 10 SDK and a Python interpreter that can import both `FreeCAD` and `Part` in isolated mode. Windows tries `Program Files/FreeCAD*/bin/python.exe` automatically. Set `AETHERIS_FREECAD_PYTHON` to select an interpreter explicitly.

```powershell
$env:AETHERIS_FREECAD_PYTHON = 'C:\Program Files\FreeCAD 1.0\bin\python.exe'
dotnet build tools/Aetheris.FreeCad -c Release
$tool = 'tools/Aetheris.FreeCad/bin/Release/net10.0/Aetheris.FreeCad.dll'
dotnet $tool smoke
dotnet $tool inspect first.step second.stp
dotnet $tool sweep > artifacts/local/freecad-sweep.jsonl
```

The smoke check exercises a box and a cylinder, three Boolean volumes, a known point distance, and recovery after an invalid radius. `inspect` reads each file with `Part.read` and prints shape validity, closure, counts, area, volume and bounds. For document-level STEP import and hash qualification use [qualify-step-freecad.py](../../scripts/qualify-step-freecad.py).

`sweep` forces the numerical continuation path on all 31 cylinder inclinations. It transfers each actual cubic B-spline by its poles, knots and multiplicities. Each JSON row includes two independent FreeCAD constructions.

- `rawSection` uses `Part.section`. FreeCAD 1.0.2 returns degree-one spans on these inputs. Count and closure matter here. The output retains the distances for inspection.
- `reference` uses the common solid. It selects the edges shared by cylindrical and toroidal faces, skipping seams. The command requires every wire to match a distinct trace, closure below 1e−8 mm, and length differences and sampled distances in both directions below 0.001 mm. Each edge contributes 65 parameter samples. These are sampled comparisons with OCCT's own approximations.

## Other jobs

Use `jsonl` to send one request per line. The same protocol works directly with `python -I -u Aetheris.Interop/worker.py` under FreeCAD's interpreter. Keep stdout for JSON and stderr for progress. Dimensions are in mm. Axes are direction vectors. The cylinder base is its lower cap center.

```powershell
@(
  '{"op":"version"}'
  '{"op":"inspect","a":{"kind":"step","path":"part.step"}}'
  '{"op":"distance","a":{"kind":"sphere","radius":2},"b":{"kind":"point","position":[5,0,0]}}'
  '{"op":"cut","a":{"kind":"box","size":[4,4,4]},"b":{"kind":"cylinder","radius":1,"height":6,"base":[2,2,-1]}}'
  '{"op":"section","a":{"kind":"torus","major":6,"minor":2},"b":{"kind":"cylinder","radius":0.82,"height":24,"base":[-12,0.43,0.1],"axis":[1,0,0]}}'
) | dotnet $tool jsonl
```

`common` and `fuse` take the same inputs as `cut`. Solid operations return shape statistics. To compare a section, supply `curves` containing nonperiodic polynomial splines with fields `kind` set to `spline`, `degree`, `poles`, `multiplicities` and `knots`. Use `commonSupports` only when two different FreeCAD surface type IDs uniquely identify the target edges.

For .NET tools, reference this project and call the client directly.

```csharp
using var session = new Aetheris.FreeCad.FreeCadClient();
var result = await session.InspectStepAsync("part.step");
Console.WriteLine(result.GetProperty("valid").GetBoolean());
```

Use `FreeCadClient.Spline(curve)` to transfer an Aetheris `BSpline3Curve` into the `curves` array of a section request. Send custom requests with `await session.QueryAsync(request)`.

A failed request produces an `error` row in JSONL mode and an `InvalidDataException` in .NET. Later rows still run, and the .NET command exits nonzero if any request failed. Check the returned shape flags separately. A native crash, timeout or cancellation during a call ends the session. Start another client before retrying.

## Solid subtraction sweep

Run `dotnet run -c Release --project tools/Aetheris.FreeCad -- cut-sweep` from the repository root. The tool builds each experimental torus-minus-cylinder solid, exports STEP, reads it back in Aetheris and meshes both bodies. It writes the STEP and two binary STLs for every angle to `artifacts/local/cir-cut/sweep/`. The command replaces prior outputs there. Capture stdout as JSONL. The command finishes the sweep and returns nonzero if a case fails.

FreeCAD independently cuts the primitives, computes their common solid, reads the exported STEP, and loads both STLs. The JSONL rows preserve FreeCAD's ordinary volume estimates. For a more precise comparison the worker also integrates the oriented intersection edges on the FreeCAD supports. This check assumes a single ring torus with contractible openings and a single through cutter. It uses the divergence field p/3 about the torus center. Compare `boundaryVolume` on the reference and imported shapes and `signedVolume` on the meshes. The mesh calculation sums the triangles FreeCAD read using double precision. It measures a faceted approximation.

The JSONL request `{"op":"mesh","path":"model.stl"}` checks a binary STL separately. The ordinary test suite runs the C# regressions without FreeCAD.
