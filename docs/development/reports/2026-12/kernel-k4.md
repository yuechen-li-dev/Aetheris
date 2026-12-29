# K4 · STEP tolerances through local edits

The [CADability audit](cadability-audit.md) suggested a long part with small endpoint errors next to much smaller real features. The first run failed in both drilling orders. A loose declaration hid the endpoint measurement. With a tighter declaration the evidence vanished on the first edit. Once those were fixed the first STEP cycle still returned a gap near zero. The writer had intersected the incident planes for the vertex and rebuilt straight edges to meet it.

## What travels with the part

[BrepBoundaryEvidence](../../../../Aetheris.Kernel.Core/Brep/BrepBoundaryEvidence.cs) measures individual trimmed curve ends and records the sampled lift residual. The edit validator first checks the candidate against the requested budget without any source-gap exemption. It then measures the successor. Import-only shell, display and source hash claims stay behind. The table of measured endpoint allowances stays in memory. A shortened edge can retain one end when the curve object, parameter, vertex identity and coordinates survive. Newly cut ends have no allowance. The existing 0.01 mm endpoint cap still applies.

When carrying imported boundaries, the STEP writer emits the displaced vertex independently of the line through the original trim endpoints. An edit budget never becomes an output accuracy by itself. The writer preserves the declared accuracy and accounts for meaningful measured deviations and existing tolerant trim qualifications. Reopening treats the result as a new file. The original declaration remains on the source and its in-memory revisions.

## Controlled cases

[Regression tests](../../../../Aetheris.Kernel.Core.Tests/Brep/Features/BrepThroughHoleInsertionTests.cs) use an exported 1200 × 30 × 8 mm block. One vertex gets a new point, so shared surface and line origins stay fixed.

| Experiment | Result |
| --- | --- |
| Offset 0.007 mm, declare 0.0001 or 0.009 mm | Both imports measure 0.007 mm. A 0.001 mm edit refuses both. |
| Drill two Ø1 mm bores at X = ±1 mm in either order at 0.01 mm | Eight faces and both bore positions survive three writes and reopens. The declaration stays at 0.007 or 0.009 mm respectively. |
| Chamfer a vertical edge by 1 mm | The shortened edge keeps 0.007 mm at its untouched end and zero allowance at the cut end. |
| Two Ø1 mm bores at 1.004 mm pitch | The 0.004 mm web remains. An attempted Ø0.1 mm cut centered in the web fails. Export before and after refusal is byte-identical. A separate cut at X = 10 mm succeeds. |

## Supplier workflow

From the repository root, with the release CLI on PATH, run the following with a fresh output folder.

```sh
aetheris imported-features inspect testdata/step242/nist/CTC/nist_ctc_01_asme1_ap242-e1.stp --import-tolerance 0.001 --json
aetheris imported-features plan testdata/step242/nist/CTC/nist_ctc_01_asme1_ap242-e1.stp --candidate through-hole:step-764+765 --as MountHole --remove --geometry-only --import-tolerance 0.02 --source-out artifacts/local/k4/demo/revision.firmament
aetheris build artifacts/local/k4/demo/revision.firmament --output artifacts/local/k4/demo/recovered.step
aetheris imported-features inspect artifacts/local/k4/demo/recovered.step --import-tolerance 0.01 --json
```

NIST CTC-01 declares 0.01 mm. Its endpoint deviations are below 2 × 10⁻¹² mm. The maximum sampled trim lift was 0.00335475 mm at import and 0.00336881 mm during denser edit validation. The 0.001 mm request failed. The 0.02 mm removal built, reduced recognized holes from eight to seven and requalified at 0.01 mm. The emitted uncertainty remained 0.01 mm.

These checks cover the existing local edit families. Sampling does not certify a continuous maximum. No general sewing, gap closure, tolerance-driven vertex merging or new intersection search was added.

## Verification

`python -u scripts/test-lane.py affected --include-slow --base a856d821` passed 8,608 tests in 21 projects with no skips. This lane excludes release-only and opt-in suites. After extending vertex preservation to explicit import budgets and adding probe counts and the worst coedge to the diagnostic, the focused reruns passed 46 Core, 52 Firmament and 3 CLI tests. The CLI replay above identified coedge 194 on the original CTC-01 at 257 samples. Coedge IDs belong to a single body revision.
