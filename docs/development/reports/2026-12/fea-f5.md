# F5 · Independent solid comparisons and an instrumented strip

See the [formed-sheet and bore recovery follow-up](fea-recovery.md) for the revised grids, independent quadratic bore comparison and current results. The numbers below preserve the original baseline.

16 December 2026, Windows Release CLI. **Keep formed sheets and recovered stresses experimental.** The comparisons exposed an occupancy error, confirmed a systematic displacement shortfall on the U-channel and found two bore cases where recovery increased the error. A published test gives one physical comparison. No local measurements were taken.

## Formed aluminum

[CalculiX 2.22 reference generator](../../../../tools/Aetheris.FEA.LayerProbe/formed_reference.py) builds the L-bracket and U-channel directly from dimensions, without an Aetheris mesh or exported deck. Quadratic C3D20R bricks share nodes across the panels and 90° bends. The U has two fitted 8 mm openings. The 1.5 mm sheet has 2 mm inside radius, E = 70.3 GPa and ν = 0.33. Each root fixes all translations through thickness on the same base edge as the fixture. The 10 N downward resultant uses consistent face weights across the free flange end. All eight reference runs balanced that force.

The primary comparison is **mean travel along the load**. CalculiX uses the nodal loads dotted with displacement divided by 10 N. Aetheris uses twice the algebraic elastic energy divided by 10 N. They are equivalent for this stationary clamp and single uniform load. Sampled displacement maxima are secondary because node sets differ.

| Case | Native grid and order | Mean travel, mm | CalculiX, mm | Difference | Peak displacement, mm | CalculiX peak, mm |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| [L-bracket](../../../../fixtures/Canonical/FEA/ExperimentalShell/native-l-bracket.firmament) | 4 × 4, p3 | 2.23764 | 2.26876 | −1.37% | 2.53935 | 2.57231 |
| [U-channel](../../../../fixtures/Canonical/FEA/ExperimentalShell/native-u-channel.firmament) before fix | 4 × 4, p3 | 0.67177 | 0.09087 | +639% | 1.72574 | 0.21424 |
| U-channel after fix | 4 × 4, p3 | 0.07747 | 0.09087 | −14.74% | 0.18346 | 0.21424 |
| U-channel after fix | 6 × 6, p3 | 0.08445 | 0.09087 | −7.06% | 0.19934 | 0.21424 |

The last two of four CalculiX meshes changed mean travel by 0.16% on the L and 1.31% on the U. The finest meshes used 2,496 and 9,216 bricks, three through thickness. Native L results still trigger moment review. U travel changes by 8.3% relative to the finer result. Neither is qualified. These runs compare linear kinematics and displacement, without local bend stress or contact validation.

**What went wrong.** A panel can have a polygon boundary and separate exact opening profiles. The projection treated the first opening as the outer contour, leaving most of the base at fictitious stiffness. The coarse U reported no base stress samples. This invalidates the U displacement values in [F4](fea-f4.md). The fix tests the stock polygon or exact outline separately from all cutouts. Regressions check points in the web and both bores, plus section coverage after solving. Solver residuals alone did not detect this error.

## Independent bore study

A [fitted scikit-fem model](../../../../tools/Aetheris.FEA.LayerProbe/readiness_reference.py) used full-length quarter-symmetry linear bricks with radial grading. Three independent grids per diameter used 15,435, 47,523 and 107,379 DOF. Compare signed tangent stress at mid-thickness, at +Y (top) and +X (right). All other dimensions, material and the 1 kN load match the [native plate](../../../../fixtures/InvestorPitch/loaded-plate-native.firmament). The 8 and 16 mm diameters were held out from F4.

| Bore | Station | Raw MPa | Recovered MPa | Fitted MPa | Absolute recovered error | Native recovery decision |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| 8 mm | Top | 8.896 | 10.107 | 10.603 | 4.68% | Unresolved |
| 8 mm | Right | −3.043 | −3.787 | −4.195 | 9.71% | Unresolved |
| 12 mm | Top | 10.630 | 10.790 | 11.191 | 3.59% | Converged |
| 12 mm | Right | −4.049 | −4.219 | −4.540 | 7.08% | Unresolved |
| 16 mm | Top | 12.080 | 11.940 | 12.271 | 2.70% | Unresolved |
| 16 mm | Right | −5.202 | −4.720 | −4.981 | 5.24% | Unresolved |

The last fitted changes were 0.31–0.68%. The extra fitted refinement moved the 12 mm comparator from 11.241 to 11.191 MPa. All native studies start at 32 × 11 × 3 and end at 72 × 26 × 8 with a separate 73 × 27 × 9 sensitivity check. Recovery improved four stations. The 16 mm raw results were closer at both stations. Recovered magnitudes were low at all six. Keep the raw values and the per-station refusal. A useful next test is to transfer a fitted displacement trace into the annulus to isolate global interpolation error from local recovery error.

## Comparison with physical measurements

Jung, Na and Mok report a clamped aluminum bar with displacement imposed at the tip and fiber sensors on its upper surface. See [the original paper, page 2769, Fig. 4 and Tables 2–3](https://www.cfms-sols.org/sites/default/files/Actes/2767-2770.pdf#page=3). The [strip fixture](../../../../fixtures/Canonical/FEA/instrumented-strip.firmament) uses their 255 × 25 × 6 mm free span and section, E = 70.56 GPa, and assumed ν = 0.33.

The layered unit-load solve gives 0.172683 mm/N on the finest grid. Scale by the imposed 1, 2 and 3 mm tip movements using the mean edge displacement. Interpolate the upper axial strain at the two sensors, assuming centerline placement, and use the paper's sensor conversion M = 2 E I ε / h. This tests strain response per imposed displacement. The paper does not supply independent force readings for these observations.

| Station from clamp | 1 mm error | 2 mm error | 3 mm error |
| --- | ---: | ---: | ---: |
| 53.887 mm | +0.92% | +1.66% | +1.66% |
| 201.112 mm | +5.68% | +1.85% | +2.38% |

The final two grids (128 × 16 and 256 × 16) moved each prediction by under 0.02%. Table 3 prints 295.3 and 309.6 N mm for the second sensor at 1 mm. Their difference relative to 309.6 is 4.62%, inconsistent with the printed 0.46%. Retain 295.3 without correcting or dropping it. Six readings on one bar do not establish manufacturing variability or validate a bore or bend.

## Bench handoff

The next independent measurement is compliance on a matching strip. Record actual free length, width, thickness at several points, material and modulus source, clamp setup, force and indicator calibration, load line and indicator location. Compare the model's mean end travel with the mean of symmetric readings at that end. Record clamp motion separately. Use repeated load and unload readings at several increments, repeat after reclamping, and retain zero return and instrument resolution. Keep the prediction fixed before seeing results. If geometry or modulus differs, rerun a matching model before comparing.

For the supplied strip only, use a CSV with this header and positive downward displacements. Each row contains a unique trial ID, added force relative to baseline, and three indicator readings before, during and after loading.

```csv
trial,delta_force_N,baseline_mm,loaded_mm,returned_mm
```

The checker reports paired displacement error and zero return. It makes no acceptance decision. A formed-sheet trial also needs measured bend radii, actual fixture compliance and the matching distributed load. A bore surface gauge or optical strain map needs an area-averaged surface prediction. Comparing it directly to a mid-thickness point would test a different quantity.

## Replay

From the repository root use .NET 10, Python 3.11, scikit-fem 12.0.2, SciPy 1.17.1, NumPy 2.4.6 and CalculiX 2.22. The independent runs can take several minutes. All generated data goes to `artifacts/local/fea-f5`. Regenerate all three sets together when changing fixtures.

```powershell
dotnet build Aetheris.CLI -c Release -m:1 -nr:false
$p = 'tools/Aetheris.FEA.LayerProbe'
python -B "$p/validation.py" --native Aetheris.CLI/bin/Release/net10.0/aetheris.dll
python -B "$p/validation.py" --ccx 'C:/Program Files/FreeCAD 1.0/bin/ccx.exe'
python -B "$p/validation.py" --fitted
python -B "$p/validation.py" --compare
python -B "$p/test_validation.py"
# After obtaining bench data
python -B "$p/validation.py" --bench readings.csv
```

The comparison checks station alignment, basic loading and material consistency, and flags any converged bore measurement missing the fitted result by more than 5%. Its exit code is not a physical validation certificate. Windows tests passed for 95 FEA tests and the overlapping fast suite of 838 CLI, 86 FEA and 39 Forge Host tests. Two Python checks cover reference connectivity and the CSV calculation using synthetic inputs.
