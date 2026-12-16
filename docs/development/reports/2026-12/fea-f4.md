# F4 · Perforated stock, distributed loads and local stress recovery

Windows Release CLI, 16 December 2026. See the [authoring guide](../../../public/firmament/fea.md)
and the [original readiness study](fea-readiness.md).

## What changed in the 70 jobs?

All 70 input files matched the original bytes. The [F0 replay](fea-f0.md)
had 54 completed solves, 13 refusals and three iteration failures.
F4 had **58 completed solves, 12 refusals and zero iteration failures**.
The score moved from 24 to 25 passes out of 32. The channel check changed
from hold to pass. The second-hole check now requires a successful solution,
both named rims and relative area closure below 1e−8. It previously
required rejection. The package reuse check now uses a blind cut for its
invalid third input. No raw-stress threshold changed.

Seven checks still hold. These cover bending of a thin strip on two solid
grids, raw bore stress on two solid grids, peak stress on an imported part,
L-bracket displacement and the 0.1 mm ligament's rim peak. A successful
solve can still need engineering review.

## Can we trust the stress at the opening?

The [loaded plate](../../../../fixtures/InvestorPitch/loaded-plate-native.firmament)
carries a 1 kN axial load. Compare signed tangent stress at the same material
point (60, 26, 4) mm. The existing independent scikit-fem fitted 3D study
gave 11.400, 11.320 and 11.241 MPa. Its last change was 0.7%. The table
uses that finest numerical result as the comparator. No fitted values
enter the solver.

| Final solid grid | Method | Top MPa | Alternate grid MPa | Grid sensitivity | Difference from fitted | Decision |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| 54 × 18 × 9 | Raw | 6.857 | 12.347 | 80.05% | −39.00% | Unresolved |
| 54 × 18 × 9 | Recovered | 10.677 | 10.720 | 0.40% | −5.02% | Unresolved |
| 72 × 26 × 8 | Raw | 10.630 | 11.086 | 4.29% | −5.44% | Unresolved |
| 72 × 26 × 8 | Recovered | 10.790 | 10.801 | 0.11% | −4.02% | Converged |

Both studies qualified the X displacement at the tip (5.713 and 5.725 µm).
The recovered right-hand station remained unresolved on both. The finer
study starts with more cells in plane and fewer through thickness. Each
study makes two refinements and repeats its final grid with one extra cell
per axis.

A one-way 3D annular submodel interpolates the global displacement on an
outer cylinder. Its radius is the smaller of three bore radii and 90% of
the nearest stock-edge distance from the bore center. The wall and end
faces are free. At mid-thickness the solver averages neighboring gradients
and uses zero radial stress to recover the signed tangent component.
It compares two ring grids (8 × 48 × 2 and 12 × 72 × 4), then shortens
the radial transfer distance by 35% and repeats the finer ring.

We chose a conservative numerical screen after seeing the first comparison.
Add the two successive global changes, alternate-grid sensitivity, final
ring change and transfer change. The totals were 6.78% and 3.54% against
the 5% stress limit. Every contributing local comparison also has to pass.
This heuristic still needs independent holdouts. It cannot bound physical
error. Recovery currently requires one free round through bore with side
boundary conditions, displacement and stress. It leaves the global stiffness,
energy, raw stress and yield checks unchanged.

## Loads and geometry

- The [pin plate](../../../../fixtures/Canonical/FEA/pin-plate.firmament)
  keeps both openings. A 400 N resultant loads the named 20 mm bore with
  radial cosine pressure over half its circumference. A bonded foundation
  supplies 10¹² N/m³ stiffness. Maximum displacement was 3.008 µm.
  Force and moment residuals were 1.10e−8 N and 4.12e−10 N m. Tests also
  check an oblique force and the exact axial compliance of a uniform
  foundation. These are prescribed loading and linear spring assumptions.
  There is no pin contact, clearance, friction or separation solve.
  Forge and CLI report that these conditions cannot be written to Abaqus.
- The [slotted strap](../../../../fixtures/Canonical/FEA/slotted-strap.firmament)
  uses a rectangular Compose and a 50 × 20 mm capsule. The 500 N axial
  solid run gave 2.361 µm maximum displacement. Changing to a transverse
  50 N layered run gave 0.1837 mm and 1.02e−14 relative area error.
  Layered tests cover X and Y slots, including walls on grid lines.
- The original two-hole plate solved with 2,880 named rim samples and
  3.77e−15 relative area error. Layered integration handles circular ends
  and the straight middle separately. A tile shared by two cuts needs
  refinement. Angled slots require the solid formulation. Peaks on
  interacting openings stay unresolved. Broad-face loading of multiply
  trimmed or slotted solid stock needs trimmed quadrature.

## Formed sheets

> **Correction.** The [independent comparison](fea-f5.md) found that
> the first opening could replace the base outline. The U-channel results
> below record the old solver behavior only. Use the corrected geometry
> and the new comparison for displacement studies.

For bends the automatic shell policy tries a reverse Cuthill–McKee ordered
skyline Cholesky factor of the equilibrated system. It limits admission to
40,000 unknowns, 16 million stored scalars and a profile work estimate of
6 billion. A rejected factor falls back to shifted IC(0). An explicit
preconditioner selection still wins.

All four U-channels took one PCG iteration because the factor includes
the fill. Factorization still costs time and memory. Maximum displacement
was 0.3535 and 0.9440 mm at order 2, then 0.7669 and 1.7257 mm at order 3,
for grids of two and four cells per patch axis respectively. Three still
triggered moment review. The finest was solved but unqualified. The large
changes in displacement rule out a shell accuracy claim.

## Verification

The full FEA suite passed 94 tests. The targeted CLI run passed 17,
including the coarse recovery study. The fast lane passed 838 CLI, 85 FEA
and 39 Forge Host tests. These counts overlap. The separate Python
comparison passed against the preserved three-grid fitted reference.

## Reproduce

Run the [readiness replay](fea-readiness.md#replay) first. The score command
returns 1 while any hold remains. From the repository root run

```powershell
$part = 'fixtures/InvestorPitch/loaded-plate-native.firmament'
$flags = @('--probe-mm','tip,120,20,4,X','--require','probe.tip','--require','recovered.hole-top','--json')
$dir = 'artifacts/local/fea-readiness'
aetheris fea $part @flags > "$dir/coarse.json"
# Expected exit 1 for the coarse study, then 0 for the finer one.
aetheris fea $part --lattice 32,11,3 @flags > "$dir/finer.json"
python -B tools/Aetheris.FEA.LayerProbe/check_bore_recovery.py "$dir/fitted.csv" "$dir/coarse.json" "$dir/finer.json"
```

The comparator checks both decisions, station identity, grid sensitivity
and agreement with the independently computed reference. Physical load
and deflection measurements remain F5.
