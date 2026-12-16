# F0 · What counts as a successful static solve?

On 16 December 2026 the Windows Release CLI replayed all 70 inputs from the
[readiness study](fea-readiness.md). The saved Firmament inputs matched byte
for byte. The same 32 checks and fitted reference yielded **24 passes and 8
holds**, up from 12 passes and 20 holds. All previous passes stayed green.

| Outcome | Before | F0 |
| --- | ---: | ---: |
| CLI exit 0 | 61 | 54 |
| Rejected input or response | 5 | 13 |
| Failed iteration | 4 | 3 |

Seven previously accepted cases now return a nonzero exit. One more case
moved from an iterative failure to an actionable restraint diagnostic.
For the 54 jobs that solved both times, the CSV values for displacement,
stress, strain energy, degrees of freedom and iteration count matched
where reported. The applied force now uses the declared load resultant
for the balance check. The reactions and reference values changed as intended.

## What changed

- Splitting a clamp into X and Y/Z components once counted the whole reaction
  twice. Each constrained component now contributes once. The split-clamp
  residual dropped from 100 N to 2.30e−9 N. A separate test applies a 2 N m
  couple with zero resultant force and checks the reaction moment.
- Duplicate condition names and repeated constraints fail at binding.
  The free-axial and free-translation cases identify missing restraints.
  The solver also checks restrained rigid motions on connected effective
  nodes before iteration. This check cannot exclude every internal mechanism.
  The native flat panel map now separates its two thickness faces.
- Empty loading, cancellation and fully restrained loading are diagnosed.
  The 100 × 20 × 45 mm block fails plate admission because Z is not its
  shortest dimension. Passing this geometry check alone cannot establish
  that plate theory is accurate.
- The overload converges algebraically but fails the elastic range check
  at 3,761.7 MPa versus 250 MPa catalog yield. Its 61.409 mm displacement
  also triggers the 5% span warning. Yield screening requires a material
  value and can miss unresolved peaks. The displacement threshold is a heuristic.
- The centered compressive case receives a signed −9.375 MPa Kirsch
  comparison. Bending receives no reference.
- A solid → plate → rejected input sequence in the same managed directory
  now leaves neither the old deck nor a usable previous solution. The CLI
  refuses to replace modified outputs. The deck diagnostics disclose the
  48 omitted partial cells even though the deck passes syntax validation.
  See [package and result handling](../../../public/firmament/fea.md#analysis-packages).

## Where to withhold judgment

The CLI reports 48 `solved-unqualified` and six `review-required` results.
All six are experimental curved shells with unresolved moment balance.
Force imbalance and flat-model moment imbalance are errors. For curved
shells the vertex moment estimate can miss contributions from the mapping.
The L-bracket moment residual decreased from 0.10326 to 0.00003767 N m
between the coarsest and finest runs, still above 0.00001096 N m.
Preserve those solutions for refinement and withhold their reaction moments.

The eight holds still block general qualification.

| Check | Remaining evidence |
| --- | --- |
| Solid strip, two grids | 0.1568 and 1.0883 mm versus 1.250 mm beam estimate |
| Hole-top stress, two grids | −43.01% and −6.02% versus fitted 3D comparison |
| Imported STEP peak | −23.55% on refinement |
| L-bracket displacement | +2.37% on refinement |
| 0.1 mm ligament rim peak | +5.34% on refinement |
| U-channel | Three of four solves stagnated |

Next, qualify displacement and stress separately at named physical locations
under refinement. Keep the force and moment checks independent of those
accuracy estimates.

## Replay

Follow the [original commands](fea-readiness.md#replay) from the repository
root. The scorecard intentionally exits 1 with any hold. The final replay
used three workers and reran the largest U-channel separately after its
90-second timeout. It reproduced the solver stagnation. Timings across these
runs are unsuitable for speed comparisons. The independent fitted reference
was reused. No commercial solver or physical test was run.

Release tests passed in Aetheris.FEA.Tests (77), Aetheris.Forge.Host.Tests
(39) and the CLI selection (12). The CLI filter was
`FullyQualifiedName~FeaCliTests|FullyQualifiedName~PublicMaterialAndFeaExamplesSolveThroughRealCli`.
