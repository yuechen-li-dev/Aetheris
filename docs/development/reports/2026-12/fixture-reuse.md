# M23 · Reuse after a STEP revision

[Command and interpretation](../../../public/firmament/cnc.md#check-a-revision-against-installed-contour-jaws) · [Original workholding](contour-transfer.md)

The prior packages were the mounted jaws from the 80 × 50 mm R4 plate and the supplier 6283K72 pawl. The trial used the original shop, Production with a billet for the plate and SmallBore with a preform and Ø3 stop for the pawl. The pawl revisions are controlled engineering variants of the original gripping section with square edges. They are not supplier revisions. Supplier data and derived solids stay outside Git.

| Revision | Decision | Maximum local Y difference | FreeCAD difference for the pair | Example direct savings |
| --- | --- | ---: | ---: | ---: |
| Plate, add Ø6 center bore | Keep | 0 | 0 | $87.06 |
| Plate, R4 → R3.5 | Recut | 0.292893 mm | remove 11.585241 mm³ | $60.00 |
| Plate, R4 → R4.5 | Replace | 0.292893 mm | missing 13.129940 mm³ | $0 |
| Pawl, move pivot X from 11 to 10.5 mm | Keep | 0 | 0 | $71.85 |
| Pawl, left shoulder R2.5 → R2.25 | Recut | 0.146447 mm | remove 3.031126 mm³ | $60.00 |
| Pawl, left shoulder R2.5 → R3.5 | Replace | 0.585786 mm | missing 12.232076 mm³ | $0 |

## Evidence

The original STEP and shop rebuild the installed components. The command checks the previous solids, source, mount and placement before comparing them. Each shoulder is a piecewise graph in its own blank frame. On each overlapping pair of spans, the greatest signed difference occurs at an end or at equal slope. Integrate the trapezoid and circular segment areas over the common grip height. Material containment plus a common floor and hardware lets the full verified blank pass reach the same target from a partially cut jaw. This is a nominal containment argument, not a prediction of changing cutter engagement.

The revised targets passed contact, seat, stop, spacer, mounting, clearance and swept stock checks. The plate retained 14 mm back walls and the pawl 15 mm. FreeCAD checked changeover and compared the counterbored solids both ways. Both keep cases gave zero difference. Both recuts agreed with the analytic change to within 0.00001 mm³ per jaw. Only the fixed pawl jaw changed. The pawl rail retained 0.5 mm clearance.

```sh
python scripts/qualify-mounted-freecad.py revised.step new/mounted --turn new/turn --previous old/mounted
```

Two failures during the trial traced to tangent shoulders. Section normalization now retains the terminal trim when merging a cluster of nearly identical split parameters. For traced spans of a common authored loop, the arrangement recognizes an existing line and arc joint at the perpendicular foot. An earlier, broader change lost three reported micro-closure repairs on NIST CTC03. Imported curves retain their original intersection and repair path. The field precision gate is unchanged.

## Estimating boundary

Helios Quotes matched all six reviews to STEP text digests in one batch. Each example used ten pieces, $60 for a pair of prepared blanks and $105 per hour. A recut budgets the complete mounted feed time. Savings are per lot before margin or minimum charges. The underlying part estimates here were geometry estimates. The review does not establish new fixture hardware costs, actual condition, force, tool wear, machine approval or supplier pricing.

## Route choice experiment

A local experiment supplied the six quote lines to the existing JudgmentModel. A rule admitted the geometric decision and a new build. One score term preferred lower direct cost. It varied extra reuse-only work between 0, 30 and 40 minutes per lot. The two recuts saved $60 before extra work. At $105 per hour the break-even time is 34.29 minutes. Both switched to a fresh build at 40 minutes. Both keep cases still saved money at 40 minutes. Both replacements stayed mandatory.

Helios shows the engineering decision and direct savings. Commercial route selection remains experimental. A shop policy could compare feasible make, buy and subcontract options with separately documented deadlines, capacity and supplier evidence.
