# Kernel hardening from the CADability and ShapeIt audits

Start with the failures reproduced in the [CADability audit](../reports/2026-12/cadability-audit.md) and the interface lessons in the [ShapeIt audit](../reports/2026-12/shapeit-audit.md). Use both kernels as independent test subjects. Keep geometry, tolerance decisions and provenance in Aetheris. Record the revision and license of each source adaptation in [third-party notices](../../../THIRD_PARTY_NOTICES.md).

| Stage | Work | Evidence to advance |
| --- | --- | --- |
| K0 | Filter planar predicates and repair crossed-cylinder volume intervals. | Six cancellation cases have the right signs under permutation. All 11 measured intervals contain independent section integrals after STEP reimport. Keep area and sliver policy separate. |
| K1 | Differential geometry tests against CADability, ShapeIt and OCCT. | Replay cavity, through-cut, tangency and near-equal cylinder families through public solid APIs. Check all shells, signed volume, topology, point membership and round trips. Resolve disagreements with analytic witnesses where possible. |
| K2 | Agent session replay and regression capture. | Record inputs, declared capabilities, parameters, diagnostics and semantic outputs. Replay A/A/B in fresh and reused sessions. A refused edit leaves the previous body intact. Minimize a failure into a fixture. |
| K3 | Match unequal loft profiles. | Preserve authored seams, test shifts and reversal, compare candidate correspondences for twist and foldover. Reject ambiguity with a witness. Check winding, closure and volume. |
| K4 | Propagate tolerances through import and feature recovery. | Keep declared, observed and accepted gaps distinct. Check repeated STEP cycles and reordered cuts. Refuse unsupported topology changes without mutating the source. |
| K5 | Improve dimension witnesses and PMI layout. | Slide attachments along valid geometry while preserving references. Compare dense sheets for overlap, leader crossings and missing dimensions across exports. |
| K6 | Editable template presets and provenance. | Edit through constraints and replay the source. Verify the same feature references and derived dimensions survive variant changes. |
| K7 | Compare general surface intersections and experimental reconstruction. | Compare branches, endpoints and lifted pcurves on both supports. Separate tangencies from crossings. Reconstruct a known analytic sample and report residuals and unresolved regions before promoting any fitted surface. |

See the [K0 report](../reports/2026-12/kernel-k0.md) for the predicate stress test, cylinder sweep and qualification limits.
The [K1 report](../reports/2026-12/kernel-k1.md) records the assembly fix, 24-case comparison and six STEP handoffs per kernel. The [runner](../../../scripts/kernel-differential/README.md) retains both default and adaptive readings.
The [K2 report](../reports/2026-12/kernel-k2.md) covers Forge MCP replay, the reduced plate regressions and recovery after a failed export.
The [K3 report](../reports/2026-12/kernel-k3.md) records unequal polygon matching, the cyclic-start sweep and the moving-notch refusal.
The [K4 report](../reports/2026-12/kernel-k4.md) follows measured STEP gaps through bore edits, a shortened edge and repeated exports.
The [K5 report](../reports/2026-12/kernel-k5.md) compares bearing mount rim leaders and PMI collisions in printed and 3D drawings.
The [K6a and K6b report](../reports/2026-12/kernel-k6ab.md) checks typed plate presets and Concept-derived gear limits against compiled parts.
The [K6c report](../reports/2026-12/kernel-k6c.md) follows faces, PMI, machining operations and assembly relationships through preset changes.

K6d connects those checks to the Dimensions configurator in HeliosCAD at `4bcf6e3c`, pinned to Aetheris `78e45897`.
The [K7 report](../reports/2026-12/kernel-k7.md) compares bounded sections across four kernels and measures where a fitted cylinder departs from its source triangles.

## Optional SSI research after K7

K8a connects the bounded intersector to the external 119-case SSI corpus. K8b compares SolidCore's patch and fitted paths with SCX, keeping the published algorithm settings separate from a fixed-tolerance comparison. See the [research report](../reports/2026-12/kernel-k8ab.md) and [FrictionLab commands](../../../Aetheris.Firmament.FrictionLab/SsiLab/README.md). The corpus and external builds stay outside routine regression tests.

K8c compares the [SSI literature and kernel designs](ssi-research.md), including Popkern's missed loops and contact handling. [K8d](../reports/2026-12/kernel-k8d.md) compared subdivision and turning points. Try a monotonicity check, then low-degree projection with bounded subdivision as fallback. Keep unresolved contacts explicit. [K8e](../reports/2026-12/kernel-k8e.md) brings this to C# and STEP sections, including internal trims. [K8f](../reports/2026-12/kernel-k8f.md) separates crossings from isolated trim touches. General singular contacts and periodic seams remain open.

Each production stage should leave a deterministic local regression. External kernels stay optional for the routine test lane. A numerical interval passing a finite sweep establishes coverage of that sweep only.
