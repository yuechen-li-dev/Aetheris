# FEA: precise cut-cell volumes

`FittedCutRule` (cut-cell volume integration) had three errors. The contact spikes exposed the first.

| Case, volume error as a fraction of a cell | Before | After |
| --- | --- | --- |
| Flat cut, any position | 9.7e-4 | 1.4e-6 |
| Flat cut, other body faces on the cell's own faces | up to 0.24 | 1.4e-6 |
| 5 mm hole, 0.6 to 2.5 mm cells | up to 4.1e-3 | under 5e-4 |
| Cell crossed by a body edge | 2.2e-2 | 2.2e-2, not addressed |

- **Plane placement.** Crossings were bisected seven times. Crossings of an accepted plane now get 17; past that the
  regions' own 1e-9 m boundary band is the limit.
- **Faces on the lattice.** The default lattice fits the body's bounds, so body faces usually lie on cell faces. Those
  points were labelled "boundary", which made every plane test fail and fell back to a staircase. A sliver thinner than a
  quarter cell against such a face had no inside points at all and was dropped. Such points are now labelled from just
  inside the cell.
- **Curved cuts.** An accepted plane replaced an arc by its chord, which always errs the same way. Fixing the labels alone
  made holed plates worse (from under 1.5e-3 to 4.1e-3), because they stopped using the staircase. The cut now follows a
  quadratic through the same crossings. Tightening the flatness tolerance instead cost 5 to 20 times the classifications.

Crossings on edges shared by neighbouring boxes are now found once.

## What moved

The CLI built before and after, on all 19 FEA fixtures that run (3 more need STEP files that are not in the repository).
**14 are identical.** The others:

| Fixture | Max displacement | Peak von Mises | Strain energy |
| --- | --- | --- | --- |
| hole-plate-tension | +0.005 % | +0.059 % | +0.005 % |
| pin-plate | +0.016 % | +0.065 % | +0.058 % |
| slotted-strap | +0.013 % | −0.064 % | +0.011 % |
| inline-step-cantilever | +0.048 % | +0.036 % | +0.055 % |
| loaded-plate-native | +0.044 % | +0.476 % | +0.044 % |

Adaptive studies:

| Fixture | Before | After |
| --- | --- | --- |
| Hole plate | 30.43 MPa, converged | 30.46 MPa, 0.14 % last change |
| Pin plate | 4.401 MPa | 4.397 MPa, 1.5 % last change |
| Slotted strap | 2.668 MPa, "converged" | 2.759 MPa, unresolved at the maximum level |

The strap's old verdict was a coincidence: two cycles with peaks at different places happened to agree. Uniform lattices
give 2.79 MPa (80 × 40 × 8) and 2.73 MPa (100 × 50 × 10), with old and new within 0.3 % of each other. With more levels the
adaptive peak still wanders between 2.76 and 2.93 MPa next to the slot's tangent point. That is the recovery sensitivity
already listed as open in `fea-cut-cell-consistency-and-adaptive-refinement.md`, not the volume rule.

## Contact spikes on the shipping rule

| Witness | Before | After |
| --- | --- | --- |
| Split bar, displacement / stress | 5e-4 / 3e-2 (bounds) | 2.5e-8 / 1.4e-6 |
| Oblique cut | 2e-5 / 1e-3 (bounds) | 2.7e-8 / 5.2e-7 |
| Sliding stack | 1e-3 (bound) | 1.2e-7 |
| Biaxial tension through a pin, no gap | 1.2e-4 | 4.2e-6 |

Their test bounds are tightened to match.

## Cost

Quadrature setup, two runs each on two cores: hole plate 0.21 and 0.25 s to 0.14 and 0.11 s; pin plate 0.43 and 0.32 s to
0.24 and 0.24 s; slotted strap 0.26 and 0.30 s to 0.16 and 0.19 s; imported STEP cantilever 4.5 and 5.0 s to 5.3 and 4.0 s,
no measurable change.

## Open

- A cell crossed by a body edge or corner still falls to the depth-4 staircase, at up to 2 % of the cell.
