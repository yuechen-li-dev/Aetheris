# CAM shop demo, from supplier STEP to a revised setup

Continue the [CAM plan](cam-mvp.md) with a part a shop receives. Keep the imported
solid and its revision as the reference throughout. A name inferred from geometry
is a machining hypothesis. It conveys no original feature history, tolerance,
material, datum or process approval.

## Demo ladder

| Step | What the operator does | What has to work before moving on |
| --- | --- | --- |
| M13 · Recover removal from STEP | Open a drilled plate and generate a +Z review job. | Recognize planar stock, cylindrical shafts and flat or conical seats. Account for every face. Compute blank minus product in sections, compare volume and check swept stock against STEP. Change a hole, regenerate and invalidate stale inputs. Reject an unrecognized feature with a remedy. |
| M14 · Vise and soft jaws | Choose a shop vise and see two jaw blanks cut to fit the gripping band. | Derive contact and relief from the stock **at clamping time**. Declare jaw travel, minimum walls, grip and clearance in the shop library. Check cutter, shank and holder against both jaws, vise and supports during approach, cuts, links and retracts. Show the first unsafe move. |
| M15 · Flip the part | Run OP10, turn over the actual remaining stock and run OP20. | Carry a rigid transform, datums, support and residual stock across the flip. Check reseating, accessibility, collisions and final coverage in part coordinates. Reject a reversed or unsupported registration. |
| M16 · Inspection fixture | Select inspection characteristics and generate a nest and locator proposal. | Use the datum scheme and semantic PMI. Show contact, constrained degrees of freedom and probe access. Flag missing tolerances and inaccessible checks. Keep machining and inspection fixtures distinct. |
| M17 · Helios walkthrough | Import, generate, inspect, export, replace the STEP and regenerate. | Bind the report and package to part, shop and setup revisions. Show what changed, whether the old jaws still fit, and which checks to repeat. A deliberate failure must point at the relevant geometry and block stale export. |
| M18 · Shop selection | Change the named ShopFloor instance and regenerate. | Keep the STEP identical. Compare different verified programs and refuse unavailable tools. |
| M19 · Section recognition | Open a supplier plate with a pocket, boss, slot and blind bore. | Identify complete cap and deck loops, check motion against the import, and refuse interrupted features. |

## Contour jaws and manufacturing

| Step | Demonstration | Gate |
| --- | --- | --- |
| M20 | Fit a rounded plate and a supplier pawl. | Generate editable jaw solids, measure contact and clearance, distinguish planar restraint from a fit that lets the part turn. |
| M21 | Cut the jaw blanks. | Both independently held blanks and the [mounted pair under declared preload](../reports/2026-12/mounted-jaws.md) have STEP stock checks and LinuxCNC replay. The mounted pair includes carriers, mounting hardware, a removable spacer and a registered stop rail. |
| M22 | Register the profiled work in the second setup. | [Profile transfer](../reports/2026-12/contour-transfer.md) checks actual OP10 stock against seats, walls and stop before replaying back facing. The hook requires a preform and separate edge breaks. |
| M23 | Reuse a fixture after a revision. | [Revision checks](../reports/2026-12/fixture-reuse.md) compare both mounted shoulders, registration and access. Helios Quotes can price the keep, recut or replace decision. |
| M24 | Review the complete job in Helios. | Present part and jaw machining separately, show contact and relief, and explain any missing locator or setup checks. |

See the [jaw experiment](../reports/2026-12/contour-jaws.md) for the scope of the first two steps.

## M13 acceptance

The [STEP plate report](../reports/2026-12/cam-step-plate-m13.md) records the
first working example and independent FreeCAD and LinuxCNC checks.

Start with a single rectangular plate parallel to XY, a flat bottom, and separate
through holes with optional +Z counterbores or countersinks. Use the existing
Compose removal, tooling, stock verifier and controller replay. The subtraction
proof is limited to this family. Do not implement unrestricted solid booleans
or fit a mesh to a supplier surface. Keep the existing bonded pad as a review
assumption until M14. A software pass never certifies a physical setup.

Use a mixed plate and a second revision with the same volume but a moved hole.
Keep the original STEP pins, analytic face evidence, section balance and one
independent final stock comparison. Include a refusal for extra geometry and
verify that old motion fails on the new target. Try an independently authored
supplier solid before claiming general importer coverage.

## M14 acceptance

The [vise and soft jaw report](../reports/2026-12/cam-vise-m14.md) covers
a pre-sized plate, generated jaw solids, independent STEP and interpreter
checks and deliberate cutter, shank and holder conflicts. The
[walkthrough](../../public/firmament/cnc.md#grip-a-pre-sized-plate-in-soft-jaws)
uses the same mixed-hole plate as M13. Carry the actual remaining stock and
the installed work coordinates into M15 before attempting a second setup.

## M15 acceptance

The [registered flip report](../reports/2026-12/cam-flip-m15.md) follows the
M13 plate from OP10 through reseating, OP20 and LinuxCNC readback. The
[walkthrough](../../public/firmament/cnc.md#turn-a-drilled-plate-over) generates
both programs with `--flip`. Use the job's part-frame registration and actual
contact evidence when reviewing the transition.

## M16 acceptance

The [inspection nest report](../reports/2026-12/inspection-fixture-m16.md)
covers the bearing mount and a pinned FreeCAD plate with added PMI.
[Generate and edit the source](../../public/firmament/cnc.md#generate-an-inspection-nest)
and verify the result in a fresh folder. Keep seating, probe access and
missing limits separate. Include insufficient lift and a pad placed over
a hole in the walkthrough.

## M17 · Helios walkthrough

Use the four STEP plates in HeliosCAD under `fixtures/cam`. Generate the two
setups for A, move the plain hole in B, shorten one OP20 seat in C and
check the refusal in D. Repeat with an edited low nest. See
`tests/plate-cam.spec.ts` in HeliosCAD for the browser checks.

The browser uses the CNC and inspection compilers in Aetheris.Web.Runtime.
The drilled STEP route now checks isolated recovered countersinks. Without PMI
the browser requests a nominal access trial. The fixture report marks that
choice, and a partial datum frame still needs resolution. The review archive
includes separate jaw and nest solids, editable sources, programs, controller
replay and a hash inventory. It carries no assertion of machine readiness.

## M18 · Shop selection

See the [shop comparison and STEP results](../reports/2026-12/cam-shops-sections.md).

The [shop module](../../../fixtures/Canonical/CNC/shop.firmament) supplies the
`ShopFloor` contract. Run the same STEP with `--profile Production` and
`--profile Prototype` in different folders. Keep the STEP fixed, lock the
inputs, post each job, and compare machine, travel, tool inventory, pass depths,
feed time and motion count. A 2 mm exit wall on the bonded fixture fits one
shop and fails the other's pad and relief requirements. An absent drill or
oversubscribed magazine must block planning. No automatic substitute tools.

## M19 · STEP sections

Recover independent +Z pockets, closed slots, flat-bottom bores and raised
islands by pairing complete cap and deck loops. Keep through drills separate.
Retain the source entities in the review. Require a bonded pad for a rounded
rectangular profile. Test with the synthetic FreeCAD solids in HeliosCAD
(`fixtures/cam/Mixed.step` and `Profile.step`). Check the final stock against
the pinned solid, replay controller motion and exercise the geometry-only
probe trial. The original straight-jaw flip remains restricted to drilled plates. For profiled stock use the separate contour transfer above. A drill
point, side opening, drafted wall or interrupted rim still needs a different
plan.

## M24 · Complete job review

Helios **Contour jaws** and the SDK's `contourReview` use the CLI planner in memory.
See the Helios walkthrough in `docs/public/cam.md` in the sibling checkout.
The archive retains separate workholding and transfer evidence. A comparison
rebuilds the reference hardware and issues no controller programs. The original
6283K72 requires separate edge finishing and an independent inspection setup.
The drilled plate inspection recognizer refuses its edge breaks.

## Later options

After the two-setup demonstration, evaluate modular plates and clamps, fourth
axis tombstones, turning chucks and soft jaws, and assembly or test fixtures.
Choose controller exports or existing CAM handoff with the shop. Keep OCCT
available as an independent geometry check. Defer freeform conformal fixtures,
five-axis machining and welding until their own examples justify them.
