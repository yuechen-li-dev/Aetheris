# FEA: locking-free solid cell and recovered peak stress

## What changed

- **Incompatible modes.** The solid lattice cell (trilinear hex) carries Wilson's nine incompatible modes, statically condensed per cell (`CellStiffness`). Taylor's correction subtracts each mode's mean gradient over the *occupied* quadrature points, so constant strain is reproduced on cut cells too. Every strain consumer (energy, probes, boundary reactions excluded, cell fields, recovery) goes through `ElementStrains`, which rebuilds the mode amplitudes from the nodal solution. `MechanicsSolveOptions.IncompatibleModes=false` restores the plain cell. A cell whose occupied points cannot support the modes keeps the plain stiffness.
- **Patch stress recovery.** Nodal stress from a weighted linear least-squares fit over the one-ring of cells (two-ring if empty), sampling every quadrature point of cells at least 20% full. `RecoveredPeakStress` is the largest von Mises of the trilinear-interpolated field over nodes inside the body, cut-cell quadrature points, and surface points located by bisection in cut cells. `maxVonMises`, `yieldFactor`, the yield screen and named stress probes use it; the measurement no longer carries the "can move between cell centres" limitation, so the refinement study judges it.
- **PlanBasis was quadratic.** `nodeId.Single(...)` per node (three sites) and a full sort of root cells per node in `FindRoot`. Replaced by an inverse key array and a bounded neighbourhood search with the same (distance, K, J, I) order. Results identical; 80×40×4 plate 80 s → 22 s.
- **Element assembly** forms DB once per point (4.3k vs 20.7k multiply-adds): assembly 6.9 → 2.4 s on the same case.
- New fixture `fixtures/Canonical/FEA/hole-plate-tension.firmament` (roller-supported plate with a central hole).

## Evidence

Layer probe, tip error against Euler–Bernoulli (solid 12×3×4). Shell and projected rows unchanged to every digit.

| Slenderness | Before | After | X1 shell |
|---|---|---|---|
| 10 | −23.4% | −1.9% | −1.3% |
| 50 | −87.2% | −3.8% | −3.2% |
| 100 | −96.4% | −4.7% | −3.5% |
| 200 | −99.1% | −6.2% | −3.7% |

`material-resolved-cantilever` (L/h 3.3): max |u| 25.06 → 26.34 µm; Timoshenko gives 26.4 µm (EB 24.69 + shear 1.73).

Plate with hole, Heywood Kt_net = 2.512, expected peak 31.4 MPa (plane stress):

| Lattice | Cells per radius | Recovered peak |
|---|---|---|
| 40×20×2 | 2 | 22.21 MPa (−29%) |
| 60×30×3 | 3 | 26.96 MPa (−14%) |
| 80×40×4 | 4 | 28.53 MPa (−9%) |
| 120×60×4 | 6 | 30.06 MPa (−4.3%) |

The old cell-centre maximum on the same grids: 17.5 / 20.9 / 24.1 / 27.2 MPa. Raw element stress evaluated at material points converges faster (−5% at 4 cells per radius) but jumps ~10% between grids on pin-plate, which defeats the refinement judge.

Pin-plate `--qualify --refinements 3`:

| Lattice | Energy (J) before → after | Peak von Mises before (cell centre) | after (recovered) |
|---|---|---|---|
| 20×10×2 | 3.392e-4 → 3.431e-4 | 6.59 MPa | 2.90 MPa |
| 30×15×3 | 3.496e-4 → 3.524e-4 | 4.16 | 3.82 |
| 45×23×5 | 3.533e-4 → 3.546e-4 | 5.95 | 4.02 |
| 68×35×8 | 3.555e-4 → 3.561e-4 | 4.74 | 4.40 |
| alt 69×36×9 | | 5.22 | 4.22 |

Energy and max displacement converge either way: pin-plate is in-plane, not bending. The peak went from oscillating ±30% to monotone with 4% grid sensitivity, but it still rises 9% at the last step, so it stays **unresolved**, now on the refinement rule rather than by fiat.

Tests: `SolidElementAccuracyTests` — slender cantilever within 10% of EB (plain cell below 50%), constant strain plus rotation on a wedge-cut cell activates no mode (fails with the correction removed), recovered peak exact on uniform tension. FEA 99/99. Lane: see commit.

## Found, not fixed

- **The rotated immersed path fails a uniform-stress patch test.** A ν=0 clamped bar in tension, rotated 23°/11°, lattice 10×4×2: cell stress spans 0.78–1.09 of nominal with the plain cell as well (0.81–1.08), and the tip displacement is 9% high. The aligned bar is exact. Something in cut-boundary enforcement or aggregation is not linearly consistent at this resolution.
- Pin-plate's peak sits at the net-section point of the pin bore, where the bearing distribution ends; it needs a fourth refinement or local refinement to settle.
- The 160×80×6 plate (about 250k DOF) runs out of memory in this 2-core workspace, so six cells per radius is the finest point measured.
- The direct factor is not inside any timed phase (`performance.solve` shows PCG only).

## Verdict

Meaningful progression. Bending locking is gone (−96% → −5% at slenderness 100). Peak stress is now a converging field quantity: within 4% of the hand solution at six cells per radius, and judged by the refinement study rather than always rejected. Local refinement at concentrations is the next blocker for converging peaks at reasonable cost.
