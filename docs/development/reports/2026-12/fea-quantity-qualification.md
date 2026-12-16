# Which static results survive refinement?

On 16 December 2026 the Release CLI ran targeted studies using eight saved
Firmament inputs from the [70-job baseline](fea-readiness.md), including two
formulations of the identical thin strip. All nine input hashes matched.
The [public guide](../../../public/firmament/fea.md#decide-which-quantities-to-use)
covers the command, methods and assumptions.

## Decision under a 1 kN pull

On the [perforated plate](../../../../fixtures/InvestorPitch/loaded-plate-native.firmament)
we required both the free-end center displacement and the top of the hole's
mid-thickness hoop stress. The command returned 1 and named only `hole-top`
in `unmet`. The X displacement at (120, 20, 4) mm converged.

| Grid | Mean travel, µm | Tip X, µm | Hole-top stress, MPa |
| --- | ---: | ---: | ---: |
| 24 × 8 × 4 | 5.647 | 5.646 | 6.406 |
| 36 × 12 × 6 | 5.696 | 5.696 | 6.268 |
| 54 × 18 × 9 | 5.713 | 5.713 | 6.857 |
| Alternate 55 × 19 × 10 | 5.718 | 5.717 | 12.347 |
| Earlier fitted 3D reference | 5.723 | — | 11.241 |

The independent reference uses the finest of the original three fitted
grids. Its mean travel is twice its strain energy divided by 1 kN.
The regular-grid mean is 0.17% lower. The independent comparison covers
the mean only. Tip displacement changed 0.30% under the last refinement
and 0.083% under the grid check. Hole stress moved 8.60% and 80.05%.
A one-sided gradient on a cut element still depends heavily on grid alignment.

The tip's static yield ratio converged locally. The sampled part-wide
ratio of 20.54 remains unresolved. A local check at the loaded end cannot
establish a margin at the opening.

## Other decisions

| Input | Result |
| --- | --- |
| Uniform 100 N axial control | The interpolated point recovered 0.250 MPa and the correct signed extension. |
| 2 mm strip, 12 × 3 × 1 starting solid grid | The last two regular grids differed by 41.5% in mean travel. Requiring it failed. |
| Same strip with automatic mode | JudgmentEngine admitted the plate. Mean travel converged to 1.2282 mm. The explicit plate study gave 1.2278 mm. |
| Explicit flat shell | Maximum displacement converged to 1.2231 mm. This maximum is a different observable from the mean. |
| 5 mm ligament | The mean travel of 0.11158 mm and rim peak of 8.698 MPa both converged. |
| 0.1 mm ligament | Mean travel converged to 0.11715 mm. The rim peak of 54.23 MPa remained unresolved with three refinements. |
| Curved L-bracket | The moment residual of 0.10326 N m prevented qualification. No switch to a flat model. |

The 0.1 mm ligament initially passed a scalar peak comparison when local
cells were wider than the remaining wall. The study now refines locally
around the opening, checks the prior change as well as the last one,
and requires two nominal cell widths across the ligament. The final
79 × 32 grid with four splits still has only 1.28 nominal cells across
that wall. This minimum is a screening heuristic. It cannot prove accuracy.

## Reproduce

Build the Release CLI, then generate the original inputs using
[readiness.py](../../../../tools/Aetheris.FEA.LayerProbe/readiness.py).
From the repository root, an exit of 1 is expected for the combined
pull requirements and for the narrow rim.

```powershell
$root = 'artifacts/local/fea-readiness'
$cli = 'Aetheris.CLI/bin/Release/net10.0/aetheris.dll'
dotnet $cli fea "$root/lug-8/part.firmament" --probe-mm tip,120,20,4,X --require probe.tip --require hole-top --json
dotnet $cli fea "$root/rim-0.1-2/part.firmament" --refinements 3 --require rimPeak --json
dotnet $cli fea "$root/rim-5-2/part.firmament" --require rimPeak --json
dotnet $cli fea "$root/strip-solid-12/part.firmament" --auto-mode --require meanTravel --json
```

These are numerical checks on bounded linear-elastic models. The next
accuracy target is stress recovery at the cut boundary. Compare several
fixed physical stations against the fitted mesh while varying grid
alignment. Keep the curved-shell moment check and thin-wall model
assumptions visible throughout.
