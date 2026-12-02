# CTC boundary recovery

CTC-02 failed in boundary integration with all of its pcurves present. Four imported spline faces have a clamped control-net boundary that collapses to a single shared vertex. Their traces run to opposite ends of that boundary in UV. A planar face and six cylinder faces had nanometre-scale endpoint gaps. The integrator now closes the qualified analytic gaps at their common vertex and follows the certified collapsed spline boundary. These are integration connectors and do not modify the imported topology or edge curves.

## Reference outcomes

| Reference | Trim evidence | Exact-boundary volume | Area |
|---|---|---:|---:|
| CTC-02, default | 635 faces and 2,820 coedges integrate | 47,106,833.1399 mm³ | 2,480,623.9446 mm² |
| CTC-04, explicit 0.052 mm trim allowance | 483 faces and 2,216 coedges integrate. Three cubic edges bound pairs of analytic faces, with a worst sampled lift of 0.05062 mm | 17,519,780.0303 mm³ | 1,022,497.0938 mm² |
| CTC-05, exact rational reference with explicit 0.022 mm trim allowance | 156 faces and 662 coedges integrate with all four rational support weights retained. Worst sampled lift is 0.02067 mm | 12,694,895.2792 mm³ | 861,242.3231 mm² |

The area and volume differences are within the published case tolerances. These measurements compare the retained boundary to the reference and do not establish centroid or inertia grading. [CTC-02](https://github.com/bmander/brep-bench/blob/main/cases/integration/nist-ctc-02.md), [CTC-04](https://github.com/bmander/brep-bench/blob/main/cases/integration/nist-ctc-04.md), [CTC-05](https://github.com/bmander/brep-bench/blob/main/cases/integration/nist-ctc-05.md). A higher trim allowance is explicit. At the default policy CTC-04 is missing six coedges and CTC-05 is missing eight. On CTC-05 the dense projections land at the boundaries of the original rational supports and give essentially the same gaps before and after rational reduction. The file declares about 0.01655 mm, below the observed worst gap. Default recovery still refuses these traces. Failure reports identify the STEP face and edge and distinguish a failed inverse sample from an evaluated whole-trace lift.

`aetheris imported-features inspect <file> --import-tolerance <mm> --json` qualified the two references at the allowances above. The CTC-05 exact-weight measurement uses `Step242Importer.PreserveRationalSurfaces()` with a private import of the corpus text. The default reader and exporter keep their existing rational policy.

## Additional kernel qualification

- The ellipsoid round trip recovers 24 of 24 face-edge traces with analytic lift bounds and integrates to the analytic volume. Closed-form bounds also cover native planar ellipse projections. Existing sampled planar-ellipse imports retain their canonical STEP representation.
- A traced surface of revolution integrates using the exact directrix derivatives and the revolution angle's periodicity. The regression replaces a cylinder's outer support with an equivalent revolved spline and checks volume, area and centroid. General missing-trace recovery for revolution supports remains open.
- The full 104-source benchmark audit and the SheetMetal in-memory dispatch change remain separate. The Firmament kernel cannot reference the SheetMetal package directly because SheetMetal already references Firmament.

The full Release lane passed 7,187 tests, with 2 skipped. The focused audit reproduced the existing NIST canonical STEP snapshots.
