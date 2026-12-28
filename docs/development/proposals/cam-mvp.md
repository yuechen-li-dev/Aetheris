# CAM MVP and deferred work

Proposed sequence, 2026-12-14. Keep the [bearing mount job](../../../fixtures/Canonical/CNC/bearing-mount.firmament) and its [mechanical target](../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) as the acceptance case. The [CNC guide](../../public/firmament/cnc.md) documents what runs today.

**MVP exit** — compile a locked job from its specified blank to one documented controller dialect, independently replay the emitted program, and show that every required operation is accounted for. Record unresolved process and inspection requirements. The milestone ends at software verification. Physical machine qualification is a separate decision.

## Baseline before operation accounting

[M3a coverage and dependencies](../reports/2026-12/cam-coverage-m3a.md) flags the original review job as incomplete. The [M3b plate](../reports/2026-12/cam-plate-m3b.md) and [M3c profiled mount](../reports/2026-12/cam-mount-m3c.md) pass [M4 stock verification](../reports/2026-12/cam-stock-m4.md) in one +Z setup. Multiple-setup stock transfer remains open and fails strict verification. Both examples pass [M5 process planning](../reports/2026-12/cam-planning-m5.md) with explicit shop choices. Both pass [M6 LinuxCNC output and independent replay](../reports/2026-12/cam-controller-m6.md) at the software boundary. The generated programs use synthetic shop inputs. Physical machine qualification remains open.

The original review succeeded with three path groups and no refusals. Only pockets and bosses entered the path planner. A diameter match, a removal region and a finish receipt each describe work that can still lack a path.

| Bearing mount obligation | Nominal removal (mm³) | Current status |
| --- | ---: | --- |
| Face the 140 × 100 blank from work Z 0 to −4 | 56,000.00 | Assumed exposed at the first hub cut |
| Clear around the Ø44 island to Z −18 | 174,712.57 | Planned |
| Two R4 pockets to Z −24 | 7,515.19 | Planned |
| Reduce the lower 14 mm to the 130 × 90 outline | 32,200.00 | Region only |
| Four Ø6.6 shafts and Ø11 × 6.5 seats | 3,497.22 | Diameter matches for shafts only |
| Ø22 bearing bore through 28 mm | 10,643.72 | Geometry only |
| 1 mm top perimeter chamfer | 218.67 | Separate post-Compose receipt |

The three groups represent 182,227.75 of 284,787.36 mm³, about 64%. These figures partition target geometry. They do not measure simulated removal or certify completeness. The chamfer accounts for the difference between Compose and the final STEP. See [removal evidence](../reports/2026-12/cam-removal-m0.md).

## Original ladder, adjusted

Keep M0–M2b as the foundation. Carry the missing outside profile into M3. [Incremental roughing](../reports/2026-12/cam-engagement-m2b.md) delivers part of M4, and [rest contours](../reports/2026-12/cam-stock-m2a.md) and bounded path selection deliver part of M5. Neither verifies a complete job.

| Gate | Deliverable and exit check |
| --- | --- |
| **M3a · Coverage and order** | Derive a checklist from the blank, section regions, features and post-stack receipts before selecting supported operations. Assign stable IDs and report planned, blocked or missing work with a reason and remedy. Map every required region to a workingstep or explicit precondition. Keep partial reviews usable. Refuse complete status and posting if any obligation is unresolved. The unchanged mount must initially fail this gate even with zero path refusals. |
| **M3b · First complete example** | Normalize the existing chains, depth levels and links into one ordered stream of tool, setup, motion and process events. Preserve feature IDs. Add facing, through drilling and counterbore seats. Use a small faced plate with one counterbored hole and a declared support model to exercise the stream from stock to replay. Check a missing cutter, missing facing, obstructed exit and incorrect seat depth. Reuse this stream in the viewer, verification and post. |
| **M3c · Close the mount** | Add bore roughing and finishing, outside profiling, perimeter chamfer and any required setup transfer. Define how the blank is held, what remains supported at release, and what permits through exits. Preserve stock across setups. Reject absent support, tool reach or holder clearance. Keep the original blank and part dimensions. Carry the bore tolerance, finish and other inspection notes into the review. |
| **M4 · Whole-job verification** | Replay every motion against one evolving blank, including entries, links, finish tools, drill tips and setup changes. Verify protected material and residual stock locally against the final product, plus tool assembly, fixture, rapid and machine limits. State error bounds and refuse an inconclusive verification. Test deliberate gouge, missed seat, fixture conflict and equal-volume wrong-location edits. |
| [M4.5 · Shared Firmament authoring](../reports/2026-12/cam-language-m45.md) | Use shared data, templates, requirements and structural checks for shop definitions. Preserve both verified job outputs. |
| [M5 · Minimum planning](../reports/2026-12/cam-planning-m5.md) | Allow explicit shop choices. Require deterministic dependency order, eligible mounted tools, validated process inputs and actionable refusals. Keep existing JudgmentEngine choices where useful. The mount must pass without automatic tool search or cycle-time optimization. |
| [M6 · Single controller and independent replay](../reports/2026-12/cam-controller-m6.md) | Select the dialect and supported subset during M3b. Smoke-test the small example early. For the full gate, emit from the verified stream and independently parse the actual output. Compare tool, units, frames, modes, feeds, arcs, events and resulting stock. A corrupted offset, missing operation or reversed arc must fail. Retain the locked inputs, coverage, program and replay result together. |
| **M7 · Later delivery** | AP238 and the Helios CAM workspace consume the same plan and motion stream after the CLI workflow passes. |

The first example tests the pipeline. It cannot substitute for the mount. The mount's 21 µm bore tolerance and surface finish require process capability and inspection evidence. Geometric replay alone cannot establish either.

## Backlog after the MVP

- [x] [M9](../reports/2026-12/cam-clearing-m9.md) compares raster, fixed contours and adaptive clearing around one circular island by peak contact and total travel.
- [x] [M9b](../reports/2026-12/cam-clearing-m9.md#reducing-air-feed-around-the-hub) reduces repeated air cuts around the hub and checks the peak against 69°.
- [ ] Investigate constant engagement beyond a single convex island and measure the effect of short moves on timing.
- [ ] Try helical entries, alternative pocket offsets, climb-direction policies and smoother links.
- [x] [M8a and M8b](../reports/2026-12/cam-tool-planning-m8.md) measure programmed feed time and compare island tools with rest machining on the bearing mount.
- [x] [M8c](../reports/2026-12/cam-tool-planning-m8.md#passing-work-between-tools) schedules whole passes with dependency, process and stock checks.
- [ ] Model tool-change costs and machine cycle time.
- [x] [M10](../reports/2026-12/cam-digital-stock-m10.md) plays verified +Z jobs in Helios with WebGPU and checks the final heightfield against controller replay.
- [x] [M11a and M11b](../reports/2026-12/cam-manufacturing-m11.md) check job requirements and attribute programmed feed to features and shared work.
- [x] [M11c](../reports/2026-12/cam-inspection-m11c.md) derives inspection work from semantic PMI and checks method and frequency assignments.
- [x] [M11d](../reports/2026-12/cam-tolerances-m11d.md) resolves shop allowances from Firmament and checks worst-case part dimensions.
- [x] [M11e](../reports/2026-12/cam-tolerance-tables-m11e.md) selects editioned standard and custom tolerance tables from Firmament.
- [x] [M11f and M11g](../reports/2026-12/cam-geometric-pmi-m11fg.md) carry tolerance policies through drawings, STEP, measurement and inspection and check nominal datum applicability.
- [x] [M11 drawing follow-up](../reports/2026-12/boss-plate-drawings.md) checks the mount against the finished STEP boundary and generates two dimensioned sheets.
- [x] [M12](../reports/2026-12/cam-bore-capability-m12.md) checks a declared bore interval, selects a verified preset and explains rejected choices.
- [ ] Explore local CIR indexing and volumetric playback on larger jobs.
- [ ] Extend to constant-Z and scallop-controlled surfacing.
- [ ] Add controller dialects, AP238 workingsteps and an interactive Helios CAM workspace.

Promote a backlog item only when a failed acceptance case needs it. Keep coverage, clearance and process evidence as hard requirements independent of path ranking.

## M12. Declared process capability and design feedback

**Implemented for one finish-bored shaft.** The [bearing mount example](../../public/firmament/cnc.md#compare-declared-bore-processes)
uses an explicit diameter requirement. Its [replay report](../reports/2026-12/cam-bore-capability-m12.md)
records the approved and rejected presets. The criteria below describe the
scope of this checkpoint.

### M12a. Check a declared process against one bore

Start with the bearing bore and its 22.000–22.021 mm limits. Reuse Firmament
Concepts and Concept Structs for the shop declaration. Identify the operation,
machine, material, tool, setup, applicable size and depth range, supported
target adjustment, and the source and revision of the capability evidence.
Use a bounded output interval relative to the planned target for the first
example. Compare both endpoints with the resolved part limits. Equal widths
can still fail when the process is off center.

| Synthetic output interval (mm) | Expected verdict for this candidate at this target |
| --- | --- |
| 22.003–22.019 | Proven against the declaration |
| 21.992–22.008 | Disproven, lower end misses by 0.008 mm |
| 21.998–22.024 | Disproven, too wide at any target |
| Missing or out of scope | Unknown, say which input is missing or inapplicable |

Report size, form, orientation, position and finish separately. A diameter
interval cannot establish the bore's Ra 0.8 finish or perpendicularity.
An assigned inspection step cannot establish process capability. Keep
unstructured notes visible for review. Only a proven result satisfies a
required assertion. Existing jobs opt in to the new requirement. A proven
result describes agreement with the declared model, without claiming
physical qualification or approving a machine setup.

### M12b. Select a feasible operation

Filter candidate operations using the existing safety, coverage, stock and
process checks plus the required capability evidence. Use JudgmentEngine to
rank the survivors. Allow an adjusted target only within declared process
authority, with regenerated motion and fresh verification. Keep part geometry
and tolerances unchanged. Demonstrate a faster failing candidate losing to a
capable alternative. When none qualify, retain each reason and block a
capability-required post.

### M12c. Explain the design tradeoff

Trace each finding from the PMI characteristic to the operation, applicable
declaration, target, predicted interval and limiting margin. Distinguish a
different target, another process, missing evidence and a design change
requiring engineering review. Show the same evidence in the manufacturing
report and job review. Replay the mount with one declaration removed and one
deliberately inadequate process. Changing only the shop declaration must
leave the CAD definition unchanged.

### Separate follow-ups

See the [shop demo ladder](cam-shop-demo.md) for STEP recovery, workholding,
flip setups, inspection fixtures and revision replay.

General geometric rules that create obligations on surfaces without published
PMI need an applicability and exception model of their own. M11 checks named
controls. M12 consumes those published requirements. Machine dynamics,
cycle-time costing and 3D surfacing remain independent backlog work.
