# CAM plate cycle and ordered replay

2026-12-14 · [Job](../../../../fixtures/Canonical/CNC/plate-cycle.firmament) · [Plate](../../../../fixtures/Canonical/CNC/counterbored-plate.firmament) · [Guide](../../../public/firmament/cnc.md)

**Verdict.** The 48 × 32 × 11 blank reaches complete operation coverage for a 10 mm plate with one offset counterbore. The CLI, HTML setup replay and structural checker share an ordered program of 180 events. Posting remains disabled.

| Pass | Work Z at cut end | Evidence |
| --- | ---: | --- |
| Face | −1 | 81 full-width rows span the blank |
| Through drill | −13.28 | Ø6.6 at (6, −3), including point and 0.3 mm breakthrough in a Ø12 × 5 relief |
| Seat | −5 | Ø11 × 4 measured from the faced surface |

An independent reconstruction from the serialized rows and axial moves gave 2,121.404375 mm³ removed. The difference from blank minus reimported STEP was below 10⁻⁷ mm³. This calculation applies to this plate geometry. A volume match alone cannot prove placement.

Strict builds of the fixture and a dependency-locked copy produced identical job JSON. Tests alter tool availability, diameter, backing alignment, relief depth, seat depth, work origin, stock height and rapid motion. Removing the facing events fails replay. The unchanged bearing mount retains arcs and ramps over 2,007 events. Its partial program still fails the completeness gate.

The scoped Release fast lane passed 3,335 tests across CLI, FrictionLab and the Firmament Language, Profile, Pmi and EdgeFinish suites. Slow and corpus tests were excluded. Chrome exercised pass selection, setup reset and the narrow layout on both examples, plus exact endpoints and playback on the plate. The plate section shows completed facing and axial motion. It does not simulate a full evolving solid.

**Boundaries.** The cycle assumes a backing plate with one circular relief, an explicit matched drill and a dedicated flat-bottom counterbore. Clamp geometry, load, feeds and spindle settings remain open. The mount needs separate support, profiling, precision boring and edge finishing.

**Future post target.** Use a LinuxCNC subset with one metric XY work frame, absolute endpoints, explicit rapid and feed moves, signed XY arcs, tool changes and no canned cycles. Consume the same event stream. Controller output and independent parsing belong to M6 after verification and process inputs. No controller was run.
