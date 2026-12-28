# M14 · Vise and soft jaws for pre-sized stock

[Run the plate example](../../../public/firmament/cnc.md#grip-a-pre-sized-plate-in-soft-jaws) · [Shop demo plan](../../proposals/cam-shop-demo.md)

## What is held

One rectangular billet already at final XY size sits on two continuous ledges. The wall of each step grips the raw stock from its underside upward. The +Y jaw is fixed and the −Y jaw moves. No outside profile is cut. The previous bonded workflow remains available when the outside needs milling.

`ReviewVise` is a shop instance of `SoftJawVise`. A `VisePlateCycle` references it by name. The binder builds boxes in work coordinates for the walls, supports, carriers and bed. The same boxes supply the section of each extruded jaw, the contact area estimate and the replay display. Opening measures back to back. With no relief adjustment it equals stock depth plus twice the difference between jaw depth and seat width.

For each side, start with the preferred ledge width. Find the nearest through-hole exit that could reach the jaw in X, including its radius and the requested gap. When necessary, shorten the ledge across the full jaw, allowing an extra gap if room permits. Reject if even the minimum seat cannot clear the hole. Recheck the resulting opening. This makes the step accessible from the open side and retains the grip wall. The nominal contact area assumes full planar contact over the shared width.

## Clearance and refusal

Stock replay checks every programmed movement before skipping moves above the blank. The cutter envelope spans the flute length at full diameter, the exposed shank spans flute end to stickout, and the holder extends upward from there. A tool assembly can declare a separate shank diameter. The test uses distance between each cylinder and fixture box. A midpoint separation greater than required clearance plus half the subpath length proves that interval clear. Straight paths also use bounds per axis. Subdivide the remaining intervals in travel order. Contact, proximity within the numerical margin or exhaustion of the search budget blocks posting. The reported pose bounds the start of a possible clearance violation. It need not be a physical penetration.

The first failure identifies the event, tool, component, obstacle, work position and suggested change. The review page opens at that fraction of the move. The LinuxCNC replay repeats the stock and fixture checks on decoded motion.

## Qualification

* An independently built FreeCAD plate, 68 × 40 × 11 mm, started at 13 mm thickness. A 4 mm grip and two 6 mm seats gave a 68 mm opening and 272 mm² nominal contact on each face. Six operations produced 54 events. Native and WebAssembly builds verified the clear job against 272,000 stock columns.
* FreeCAD reopened both jaw STEP files as one valid solid each. Each occupied 26,880 mm³, equal to 80 × (20 × 18 − 6 × 4). The exported jaw coordinate system is described in the walkthrough.
* The offline LinuxCNC interpreter reported 4 tool changes, 19 straight traverses and 26 straight feeds. The largest coordinate difference from the planned trace was 0.000043 mm.
* In separate runs on the same model, raise grip to 10.8 mm, use a 30 mm shank with a 48 mm carrier, or use the original tool with a 62 mm carrier. Each blocked the post at event 4, respectively on the moving jaw wall, moving carrier and moving carrier. Native and WebAssembly agreed.
* On the 64 × 36 mm regression plate, moving the 6 mm hole to Y = 11 mm shortens only the fixed seat from 6 to 3 mm. Y = 12.5 mm consumes the minimum support margin and is rejected. A 14 mm breakthrough reaches the bed clearance limit at work Z = −25.5 mm.
* `CncViseTests` also covers offset work coordinates, arcs, rapid crossings, retracts, parallel motion at the clearance threshold, minimum walls and grip, travel and attempts to profile the clamping surfaces. The mixed counterbore and countersink exercise two section planes separated by a rounding unit. Classify the counterbore at its actual plane to avoid treating the adjacent shaft as an annular seat.

## Limits

This verifies a geometric model for software review. Hardware beyond the declared boxes, mounting features, actual clamping force, distortion, tool changes away from programmed positions, controller configuration and machine limits beyond the declared travel need independent checks. The exported jaws are unmounted designs. There is no toolpath for making them. Curved gripping contours, re-clamping and OP20 stock transfer remain outside this cycle.
