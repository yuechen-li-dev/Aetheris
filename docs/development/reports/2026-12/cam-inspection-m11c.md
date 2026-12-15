# M11c · Inspection planning from semantic PMI

The [bearing mount](../../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) supplies 35 authored records. The compiler derives 37 inspection rows because the four-hole callout carries three distinct checks. The [example job](../../../../fixtures/Canonical/CNC/bearing-mount-production.firmament) assigns those rows in five steps. All instrument and frequency choices are illustrative shop decisions.

| Inspection work | Rows | Source of evidence |
| --- | ---: | --- |
| Establish datums | 3 | Bound target planes A, B and C |
| Size the bores | 2 | Ø22 +0.021/−0 and 4× Ø6.6 ±0.1 mm |
| Check geometry | 5 | Flatness, perpendicularity, two position controls and parallelism |
| Check dimensions | 18 | Nominal sizes, depths, radii, locations and chamfer. All 18 need separate acceptance-limit review. |
| Review notes | 9 | Verbatim text, including material, general tolerance and surface finish |

The rows preserve the eight drawing bundles. Pattern quantities belong to rows. Counting repeats gives 50 geometric and datum instances, including eight pocket radii. This count says nothing about the number of physical probe touches.

## Position checks

Both drawings and inspection use the same analytic plane and cylinder resolver. CNC passes the original runtime body's face identities. Drawing import supplies its own STEP face map. The three wall patches of the central bore reduce to one axis. Pattern members are associated by the target set and their actual centers and diameters, independent of drawing or declaration order.

| Target | Basic X from B (mm) | Basic Y from C (mm) | Position relative to A, B, C |
| --- | ---: | ---: | --- |
| bore | 65 | 45 | Ø0.02 |
| mountA | 12 | 12 | Ø0.25 at maximum material |
| mountB | 118 | 12 | Ø0.25 at maximum material |
| mountC | 118 | 78 | Ø0.25 at maximum material |
| mountD | 12 | 78 | Ø0.25 at maximum material |

Moving B to the positive X face makes mountA's X −118 mm. Omitting the third datum yields no invented coordinates. A declaration can assign all 37 rows and still leave the verdict unknown.

## Post gate

Use the [manufacturing checks](../../../public/firmament/cnc.md#assert-manufacturing-requirements) and enable both island options, pass scheduling and adaptive clearing. With all seven checks enabled, the locked job passed CPU stock verification and LinuxCNC software replay. Programmed feed was 77.74658 minutes with ten tool selections and 68° peak sampled contact on the first island depth. The program matched the earlier adaptive run byte for byte (SHA-256 `dbb9829476e5a2a4f189ba17a9a7ffb7b1fc1a36228d8c9fab39c1af4a820e6d`).

| Required inspection plan | Assigned | Outcome | Post and receipt |
| --- | ---: | --- | --- |
| Complete example | 37 | Proven | Available after replay |
| Omit MountSize from SurveyGeometry | 34 | Disproven, names MountSize | Withheld |
| No steps | 0 | Unknown | Withheld |

The verdict covers assignment of present semantic PMI. It cannot detect an omitted design requirement, interpret general standards in free text, evaluate measured parts or establish that the chosen gauge, CMM program or sampling policy is adequate. The code does not generate probe motions. See [Assign inspection work](../../../public/firmament/cnc.md#assign-inspection-work) for supported methods and geometry.

## Qualification

The affected lane passed 7,124 tests across 21 projects. Separate runs passed 104 CLI CNC tests including the slow posting cases and 31 drawing dimension planning tests. Counts overlap.

Chrome opened the generated HTML review and showed the four named mounting axes. The Release WebAssembly runtime also built the inspection steps on the partial machining example. It returned the same five axes and distinguished 37 assigned rows from 34. That machining example lacks complete operations and correctly withheld posting even with inspection coverage proven.

The native CLI independently validated the complete adaptive job with `--replay-nc` and the emitted file. Without a replay input the controller check stayed unknown. Removing the mounting callout from the inspection step left only `job.json` and `review.html` in a fresh output directory and identified all three missing rows.
