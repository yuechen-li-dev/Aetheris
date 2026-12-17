# Formed sheet stiffness and free-bore stress recovery

The [F5 fixtures and loads](fea-f5.md) stayed fixed. Mean U-channel travel is now 1.46% below the finest CalculiX result. Recovered stress magnitudes still run low at all six bore stations. Only the 12 mm top station passes the native convergence screen. These are numerical comparisons. No new physical data was collected.

## Where the channel was too stiff

The clamp ends where the web meets the free bends. At 9,516 degrees of freedom, moving the 4 × 4 cubic grid toward patch edges changed mean travel as follows. The temporary direction switches used to isolate the effect were removed after the experiment.

| Spacing | Mean travel in mm |
| --- | ---: |
| Uniform, revised integration | 0.077473 |
| Graded across the section only | 0.078700 |
| Graded along the bend axes only, away from the clamp | 0.084792 |
| Graded both ways | 0.085381 |
| Independent 3D solid, finest | 0.090867 |

The uniform control reproduced the original answer. Grading the 60 mm direction alone recovered about 93% of the gain. This points to steep displacement gradients near the ends, with comparatively little benefit from resolving the bend angle alone. Symmetric cosine spacing on both patch coordinates keeps reversed shared edges conforming. Assembly, reaction locations and recovery use the same physical intervals. A tile touching a contour only on its edge can use ordinary quadrature when the open interior has no possible boundary crossing.

### Repeat comparison

Four independent CalculiX C3D20R refinements per shape. Mean travel uses load work divided by the 10 N resultant. Peaks use sampled displacement magnitudes. All values in mm.

| Shape and grid | Previous mean | Current mean | Solid mean | Current error | Current peak | Solid peak |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| U 4 × 4 p2 | 0.04857 | 0.06960 | 0.09087 | −23.40% | 0.16529 | 0.21424 |
| U 4 × 4 p3 | 0.07747 | 0.08538 | 0.09087 | −6.04% | 0.20145 | 0.21424 |
| U 6 × 6 p3 | 0.08445 | 0.08954 | 0.09087 | −1.46% | 0.21109 | 0.21424 |
| L 4 × 4 p2 | 2.13614 | 2.07983 | 2.26876 | −8.33% | 2.36512 | 2.57231 |
| L 4 × 4 p3 | 2.23764 | 2.25292 | 2.26876 | −0.70% | 2.55543 | 2.57231 |

The coarser quadratic L got worse. Grading spends fewer cells in the middle. The 2 × 2 controls retain uniform spacing. All cases except the finest U carry moment review warnings, including the revised U 4 × 4 p3. The finest U remains `solved-unqualified`. Its last native travel change was 4.65%, compared with 1.31% for the solid reference. Agreement at one resolution cannot establish convergence.

## What limits the bore result

The three plates retain the original full clamp, 1 kN end load and signed mid-thickness hoop stations. Both independent models use symmetry in width and thickness while keeping the full length. The original scikit-fem linear brick model and an additional [CalculiX quadratic brick model](../../../../tools/Aetheris.FEA.LayerProbe/bore_quadratic.py) each ran three meshes per diameter. The latter checks the 250 N quarter-model force and reaction and evaluates the corner displacement gradient along the quadratic edges. Its last changes were 0.06–0.68%.

| Bore and station | Previous MPa | Current MPa | Linear MPa | Quadratic MPa | Absolute error vs linear | Absolute error vs quadratic |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 8 top | 10.107 | 10.164 | 10.603 | 10.377 | 4.14% | 2.05% |
| 8 right | −3.787 | −3.830 | −4.195 | −4.043 | 8.69% | 5.28% |
| 12 top | 10.790 | 10.833 | 11.191 | 11.010 | 3.20% | 1.61% |
| 12 right | −4.219 | −4.242 | −4.540 | −4.391 | 6.58% | 3.41% |
| 16 top | 11.940 | 11.967 | 12.271 | 12.121 | 2.48% | 1.27% |
| 16 right | −4.720 | −4.720 | −4.981 | −4.834 | 5.25% | 2.37% |

The 16 mm right station worsened by 0.00086 MPa. The other five moved closer to both references. Raw probes and the combined 5% recovery screen remain unchanged. The CLI correctly exits 1 for 8 and 16 mm when the top station is required.

Three experiments separate the effects.

1. **Reference stress extraction.** The linear brick wall gradient includes a one-sided radial derivative. Eliminating radial strain using zero radial traction, with identical linear displacements, moves the 12 mm result from 11.191/−4.540 to 10.975/−4.329 MPa. The independent quadratic results lie between them at every station. The table retains the original comparator.
2. **Local discretization.** With fixed native displacement on the outer cylinder, changing only the 12 radial cells to 20 moved the 12 mm top from 10.790 to 10.827 MPa. Doubling just angular cells gave 10.809, doubling just axial cells gave 10.783. The solver now compares 12 × 72 × 4 to 18 × 108 × 6 and repeats the finer solve on an inward transfer cylinder. The finer pair costs more. No stress multiplier was fitted.
3. **Background displacement.** Feed the same production annulus the fitted linear displacement field instead. This closes 61–70% of the remaining difference to the quadratic model. Resample that same field first at the native grid nodes, then trilinearly interpolate it back onto the cylinder. The resampling step changes stress by only 0.001–0.011 MPa. Switching from native to fitted nodal values on that same grid changes it by 0.071–0.140 MPa. This isolates the larger error upstream in the solid solution. It does not separate cut-cell integration from approximation order there.
4. **Cut quadrature.** On the 8 mm case, doubling samples from 6 to 12 per axis on the same 72 × 26 × 8 solid grid changed the two stresses from 10.164/−3.830 to 10.171/−3.849 MPa. Eight times the samples per cut cell closed only 3% and 9% of the gaps to the quadratic result. This single-grid control cannot qualify either stress.

The next controlled experiment should hold the annulus fixed and refine the solid near the opening. Use the 8 mm right station as the limiting case. Keep the fitted displacement substitution strictly in the test harness.

## Reproduce

Use PowerShell 7.4+, .NET 10 and the [F5 Python and CalculiX environment](fea-f5.md). Run from the repository root. The native and fitted studies take several minutes.

```powershell
$p = 'tools/Aetheris.FEA.LayerProbe'
$d = 'artifacts/local/fea-recovery'
dotnet build Aetheris.CLI -c Release -m:1 -nr:false
dotnet build $p -c Release -m:1 -nr:false
python -B "$p/recovery_study.py" --native Aetheris.CLI/bin/Release/net10.0/aetheris.dll
python -B "$p/recovery_study.py" --ccx 'C:/Program Files/FreeCAD 1.0/bin/ccx.exe' --fitted
$probe = "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll"
dotnet $probe --bore-trace $d --background
dotnet $probe --bore-trace $d --check-quadrature
python -B "$p/bore_trace.py" 4 12 8 16
dotnet $probe --bore-trace $d > "$d/transfer.csv"
python -B "$p/recovery_study.py" --compare
python -B "$p/test_validation.py"
```

The checker verifies loads, materials, stations and native replay agreement. It saves sheet, raw and recovered comparisons plus the displacement substitutions in `recovery.csv`. It flags unstable quadratic references, an aggregate regression against the former ring and any converged recovery that misses either comparator by over 5%.

