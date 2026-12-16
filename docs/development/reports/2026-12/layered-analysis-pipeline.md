# Flat plate bending through Firmament

The [canonical example](../../../../fixtures/Canonical/FEA/layered-plate.firmament)
now exercises the same analysis compiler and linear solver entry point as a
solid job. The [usage guide](../../../public/firmament/fea.md) describes the
settings and the exported fields. This is an opt-in experimental mode.

## What changed

The probe and the application share the element, cut quadrature, hanging-node
constraints, sparse assembly, diagonal scaling and warping implementation in
[Aetheris.FEA](../../../../Aetheris.FEA/Mechanics/Layered). CSparse stays in
the research tool. The application derives the local span and transverse
directions from the selected clamp, rotates the opening into that frame and
returns points, vectors and tensors in native analysis coordinates. Traction
is multiplied by the full end area. The model has five primary degrees of
freedom per node. A second solve runs only for stress or strain requests.

The base solve determines displacements, reactions, energy and moments.
The one-way solve adds higher odd modes to in-plane surface stress. Section
moments integrate the linear mode. The rim regression independently
integrates the enriched fifth-order profile at all stations to test this
invariant. We also check applied force, root reaction, root moment, integrated
area, external work and element versus assembled energy. The reported time
for recovery includes the second assembly and solve.

## Evidence

The 100 × 40 × 2 mm plate has an opening of radius 10 mm centered 9.5 mm
above the midline, leaving 0.5 mm to the edge. The 1.6 N transverse load is
uniform on the opposite end. With 40 × 16 base cells, four refinement levels
and fifth-order recovery, the CLI produced the following values.

| Measurement | Result |
| --- | ---: |
| Active cells / cut cells / hanging nodes | 2,952 / 512 / 464 |
| Free base / warping DOFs | 15,185 / 21,259 |
| Mean tip displacement | 115.1994 µm |
| Maximum midsurface node displacement | 115.3838 µm |
| Base energy | 92.1595 µJ |
| Clamp moment about the local transverse axis | 0.160000 N m |
| Maximum sampled surface von Mises | 21.5852 MPa |
| Peak absolute linear rim hoop | 23.4801 MPa |
| Peak absolute enriched rim hoop | 22.8357 MPa |
| Prior fitted 3D peak | 22.8459 MPa |

The peak differs from the [earlier fitted solid study](moment-preserving-enrichment.md)
by about −0.045%. That comparison reuses the previous solid result.
It covers a particular geometry, grid alignment and load. The 3D reference
also has discretization error.

The end-to-end replay spans ligaments of 0.5 and 10 mm, depths 3 and 4,
and orders 3, 5 and 7. Each job compares 1,440 signed top hoop samples
and the tip response. Across all twelve, maximum absolute differences from
the probe were 0.01088 Pa enriched, 0.01137 Pa linear and 3.24e−16 m or
less at the tip. This tests the transport of the inputs and recovery through
the application. The two paths share a numerical kernel.

Run from the repository root with the .NET 10 SDK and Python 3.10 or newer.

```powershell
$p = 'tools/Aetheris.FEA.LayerProbe'
dotnet build Aetheris.CLI -c Release -m:1 -nr:false
dotnet build $p -c Release -m:1 -nr:false
$part = 'fixtures/Canonical/FEA/layered-plate.firmament'
$cli = 'Aetheris.CLI/bin/Release/net10.0/aetheris.dll'
dotnet $cli inspect $part --json
dotnet $cli validate $part --json
dotnet $cli build $part --out artifacts/local/layered-pipeline/build-out --json
dotnet $cli fea $part --out-dir artifacts/local/layered-pipeline/out --json
$dll = "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll"
dotnet $dll --checks
dotnet $dll --enrich --quick
python -B "$p/check_pipeline.py"
```

The replay writes `artifacts/local/layered-pipeline/comparison.csv`.
[FEA tests](../../../../Aetheris.FEA.Tests/LayeredPlateTests.cs) additionally
rotate and offset the opening, reverse and scale the load, compare traction
and force, invoke a different unperforated plate from Forge, check field
selection, exercise solver failure and reject unsupported inputs at binding.

## Next qualification decision

Keep automatic selection disabled. The current split count is user-selected
and the fixed angular stations can miss a peak. A tiny linear residual
measures solve accuracy on one discretization. It gives no bound on local
stress error. Before expanding topology, compare the same physical stations
after successive refinements and after shifting the base grid. Return an
explicit unresolved result when the peak or its location still changes at
the resource limit. Then hold out two nearby holes and a slot against
independently fitted solids. Bends, joints, membrane loading and general
laminates still require separate formulation and qualification work.
