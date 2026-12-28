# CNC setup and stock removal review

Use `schema CNC` to check a milling job against an existing Firmament part. You can inspect material at each height, find regions hidden from above and replay a setup from its first tool selection to final retract. Ordinary builds produce a review. Request a LinuxCNC program explicitly to check controller output.

## Generate a review setup

Start with the [offset tray](../../../fixtures/Canonical/CNC/offset-tray.firmament). It has no machining job. In Helios, open the part and choose **CAM → Generate setup**. The C# entry point is `CncSetupProposal.Generate(partSource)`. In the web SDK use `await cad.proposeCnc(partSource)`. Save the returned `source` as `review.firmament` beside the unchanged part as `part.firmament` and the [review shop](../../../fixtures/Canonical/CNC/shop.firmament) as `shop.firmament`. To check the draft outside Helios, run these commands in that folder.

```sh
aetheris lock review.firmament
aetheris build review.firmament --require-planned --output review
```

The generator uses a single self-contained part and its normalized +Z Compose sections. Drilled Box models that lower to those sections work too. It holds the bottom plane fixed, adds 2 mm above the highest feature, and centers the blank on world XY with a 4 mm trim strip on the nearest sides. The base center must be within 1 mm of zero on both axes. G54 sits at the blank's top center. The bonded pad is inset 1 mm with separate exit reliefs for the drill points.

The tray spans Z −4 to +4 mm. Its 72 × 44 × 10 mm blank ends at +6 mm. Its R3 pocket needs the Ø4 mill for roughing and finishing. The Ø6 rougher needs a corner radius greater than 3.2 mm with the standard allowance. A radius at or below 2.2 mm needs a custom tool or policy. Use isolated through holes, 90° countersinks, flat counterbores, rounded rectangular pockets and at most one circular or rectangular island. Reach, access, travel, coverage and replay still require verification.

Without a named shop profile the generator assumes 6061-T6 aluminum and proposes synthetic tool sizes and cutting data. It does not infer availability, inspection strategy, bore capability or holding force from geometry. Review the assumptions before use. A successful geometric replay alone cannot establish that a specified fit will be achieved.

## Start from a supplier STEP

For a rectangular plate, the CLI can derive a review project directly from the solid. Try the [drill plate](../../../fixtures/Canonical/CNC/step-drill-plate.firmament) with the [example shop](../../../fixtures/Canonical/CNC/shop.firmament). Replace the first command's output with your own STEP to try another part.

```sh
aetheris build fixtures/Canonical/CNC/step-drill-plate.firmament --output artifacts/local/drill.step
aetheris cnc-setup artifacts/local/drill.step --shop fixtures/Canonical/CNC/shop.firmament --output artifacts/local/drill-review
aetheris lock artifacts/local/drill-review/review.firmament
aetheris build artifacts/local/drill-review/review.firmament --require-planned --output artifacts/local/drill-check
```

Open `drill-check/review.html` to inspect the cuts. The draft folder holds the original bytes as `supplier.step`, a pinned `part.firmament`, a copy of the shop file and the proposed job. The command requires a new folder. It assumes the example shop's declarations, a bonded pad and example aluminum stock. Check those choices before relying on any result. Generating the draft alone does not verify a job.

Start with one closed solid on XY. Put the machining face up. A pre-sized vise blank must be centered. The bonded setup allows the offset that still fits one pass on each side. Keep features separate and accessible from +Z.

| Observed geometry | Setup |
|---|---|
| Through holes with optional flat counterbores or 90° countersinks | Use a vise or a bonded support. The two-setup flip needs a drilled plate and an unambiguous off-centre registration recess. |
| Flat-bottom round hole, straight closed obround slot or rounded rectangular pocket | Use one setup. Mill down to the measured floor. The cutter and roughing allowance must fit the smallest radius. |
| Raised circular or rectangular boss | Clear the deck around the island. Check the island, holder and wall clearances in the resulting job. |
| Rectangular outside with four equal, tangent corner radii | Use a bonded pad. The planner checks its corners and clearance under the outside cut. Keep the rim free of bevels and raised islands. |

The reader follows a cap through its vertical walls to a complete loop on the deck. Open slots, interrupted walls, drill-point bottoms, nested levels, draft and unsupported trims require a separate plan. Recognition can succeed even when no available tool, fixture or cycle can machine the feature.

In `job.json`, `removal.recoveredPlate` connects each inferred hole to its source wall faces and STEP entities. `sections` records the profile, floors and bosses with their Z intervals, radii and face references. Names are local to that revision. Recovery does not establish design intent, machining tolerances or fixture strength. The verifier compares swept stock to the imported boundary. On a revision, regenerate in a new folder and compare locations as well as volumes. Moving a hole can leave the volume unchanged.

## Select a shop

```sh
aetheris cnc-setup artifacts/local/drill.step --flip --shop fixtures/Canonical/CNC/shop.firmament --profile Production --output artifacts/local/production
aetheris cnc-setup artifacts/local/drill.step --flip --shop fixtures/Canonical/CNC/shop.firmament --profile Prototype --output artifacts/local/prototype
```

Lock and build each `review.firmament` independently. Compare `setups[].process.timing.feedMinutes` and `controller.events` after `--post linuxcnc`. Programmed feed time excludes rapid moves, handling, tool changes and other overhead.

A `ShopFloor` Concept groups a machine, vise, facing, bulk and finishing passes with travel, clearance, stock and support allowances. Passes supply their own mounted tools. Add other `ToolAssembly` members to the contract for axial tools. Define a Concept Struct per shop in the same self-contained module. A variant can reuse the complete inventory.

```firmament
Concept Struct Weekend = Production with {
    machine: BenchMill
    facing: LightFacing
    clearance: 7mm
}
```

Use `--profile Weekend` to plan with that instance. A named shop needs a unique compatible tool for each requested drill or seat, distinct slots, and a magazine large enough for the mounted inventory. Missing tools block the proposal. The compiled setup checks actual motion, speeds, feeds and travel. To try the same profile in a web worker, pass `{ shopSource, shopProfile: 'Weekend', useVise: true }` to `proposeCnc` and supply the same module as `shop.firmament` when building.

## Grip a pre-sized plate in soft jaws

For the drilled plate above, start with stock already cut to the finished width and depth, centered on XY. The vise holds the two Y sides while the mill faces the top and drills from +Z. The draft adds 2 mm on top. If you need to profile the outside, use a different setup. That cut would remove the grip.

```sh
aetheris cnc-setup artifacts/local/drill.step --vise --shop fixtures/Canonical/CNC/shop.firmament --output artifacts/local/vise
aetheris lock artifacts/local/vise/review.firmament
aetheris build artifacts/local/vise/review.firmament --require-verified --output artifacts/local/vise-check
```

Open `vise-check/review.html` and scrub the setup replay. The fixed jaw is on +Y and the moving jaw is on −Y. Each has a vertical gripping wall and a horizontal seat underneath the plate. A nearby drill exit shortens the seat on that side. If too little support remains, the diagnostic names the hole and suggests a change. Use **Show first clearance failure** to see a blocked move in red.

* Edit `ReviewVise` in the copied shop file to match the shop's jaw stock, minimum walls, grip, seat, carriers, bed and clearance. Opening is the distance **between jaw backs**. After edits, run `aetheris lock artifacts/local/vise/review.firmament --update` and rebuild into a fresh directory.
* Check each tool assembly. The shank starts at the flute end and ends at `stickout`. Set `shankDiameter` explicitly if it differs from the cutting diameter. The holder starts at `stickout`. The check uses the full cutting diameter even at a tapered tip and extends the holder cylinder upwards.
* Inspect `FixedJaw.step` and `MovingJaw.step` and their Firmament sources. Each jaw uses its own blank minimum as origin. Local X, Y, Z follow work Y, Z, X. Installed positions are in `job.json` under `setups[0].plateCycle.vise`.

These are open stepped jaw solids for review. Mounting holes, fasteners, clamping forces, distortion, the rest of the machine and travel outside programmed moves require separate checks. The post cuts the plate. It does not machine the jaws.

## Match jaws to a profiled part

Use `cnc-jaws` when the part **already has its outside contour**. Orient it with its underside on an XY plane and gripping lands facing ±Y. Begin with the [offset rounded plate](../../../fixtures/Canonical/CNC/contour-stock.firmament).

```sh
aetheris build fixtures/Canonical/CNC/contour-stock.firmament --output artifacts/local/grip.step
aetheris cnc-jaws artifacts/local/grip.step --shop fixtures/Canonical/CNC/shop.firmament --profile Production --output artifacts/local/grip
```

Open `fit.svg`. Gold marks the nominal contacts. The light blue shelves sit below the part. The dark blue walls follow exposed convex shoulders and run out tangentially to clear the rest. The CLI needs one connected, constant section of straight and circular walls. Small inward edge breaks can shorten the contact height. An interrupted land, insufficient seat beside a hole or a cutter as large as an inside radius calls for a different orientation, tool or fixture.

Check `jaws.json` before accepting the layout. It records the input hashes, contact faces, grip heights and placements. Both jaw models use the bottom center of their own blank as origin. Rotate by the reported angle about Z, then translate. A drawing can look snug even when the part can turn. Check `pair.constrainedXYTheta` for first-order restraint in the plane, with friction ignored. If false, try a separate stop by adding `--stop-diameter 3` for a 3 mm pin after the output folder, using a fresh folder. The red tip, if generated, is in part coordinates. Design its mount separately. The result covers nominal geometry only. Check seating, insertion, clamp load, hardware and tolerances independently.

### Review the jaw cuts

Each jaw has an editable Firmament model and a separate CNC job that references it. These jobs assume **individual, pre-sized blanks** held by existing straight step jaws in an independent vise. Use the shop finish tool and its declared material. Work zero is at the center of the blank top. Check the generated material, cutter data and machine limits against your setup.

```sh
aetheris lock artifacts/local/grip/FixedJaw-cam/review.firmament
aetheris build artifacts/local/grip/FixedJaw-cam/review.firmament --post linuxcnc --output artifacts/local/grip/fixed-review
aetheris lock artifacts/local/grip/MovingJaw-cam/review.firmament
aetheris build artifacts/local/grip/MovingJaw-cam/review.firmament --post linuxcnc --output artifacts/local/grip/moving-review
```

Review each `review.html`, including the holding vise and approaches. The cut opens toward local −Y. Each pass starts outside stock and follows a compensated chain of tangent lines and arcs. The stock check compares the swept result to the compiled jaw STEP. Files named `FixedJaw.step` and `MovingJaw.step` **inside a machining review** describe the holding fixture. The contour jaws are in the top-level folder.

The fit drawing and report describe the generated revision. Editing a jaw requires another fit check as well as a lock update and machining replay. Use the following workflow to cut both shoulders in place.

### Machine a mounted pair

Choose a `JawMount` instance for the vise in your shop profile. The example shop includes `ReviewMount`. Its preload and spacer calibration are illustrative. Use measured values for your own fixture.

```sh
aetheris cnc-jaws artifacts/local/grip.step --shop fixtures/Canonical/CNC/shop.firmament --profile Production --output artifacts/local/mounted-grip --mount ReviewMount --post linuxcnc
```

For a part that can still turn, try `--stop-diameter 3` immediately before `--mount`. The mounted job requires planar restraint. Omit `--post linuxcnc` to inspect the setup without generating NC.

Open `mounted/SETUP.md` first. The top-level fit models and individual jaw jobs remain available for comparison. Only `mounted/` includes the prepared blanks, hardware, carriers and common program.

1. Review the pre-counterbored blanks and receiver locations. The screws and tapped holes use nominal diameter envelopes. The program assumes all mounting features are already prepared.
2. Compare the free and loaded spacer widths to your measurements. The model interpolates compression from zero up to the declared calibration load. It refuses extrapolation. Check the loaded opening and fixture dimensions independently.
3. Review the cuts with the spacer in place and the part and stop rail absent. G54 is at blank top, centered between the loaded jaw backs. The program cuts the fixed shoulder, retracts and crosses to the moving shoulder. Clearance checks include the cutter, shank, holder and opposite blank.
4. After release, the spacer comes out. If the setup calls for a locator, the rail registers on two dowels and bolts through the bed from underneath. Check access before choosing this mount.

`mounted/job.json` records component placements, input hashes and motion. With posting enabled, `mounted/replay.json` binds the job and controller bytes to the two stock checks. To check an existing program, repeat the command with a fresh output folder and replace `--post linuxcnc` with `--replay-nc artifacts/local/mounted-grip/mounted/program.ngc`.

This is a geometric software review. It cannot establish clamping force, jaw deflection, fastener strength or safe operation on a particular machine.

### Transfer a profiled part into the mounted jaws

Use `cnc-jaws --mount ReviewMount --turn` to plan workpiece cuts in addition to the jaw program. Choose the incoming stock explicitly. Both examples use the shop's face allowances, cutter data and travel limits. They assume millimetres, a bonded support for the first setup and a separate mounted vise for the second.

```sh
aetheris cnc-jaws artifacts/local/grip.step --shop fixtures/Canonical/CNC/shop.firmament --profile Production --output artifacts/local/rounded-turn --mount ReviewMount --turn billet --post linuxcnc
aetheris cnc-jaws artifacts/local/hook.step --shop fixtures/Canonical/CNC/shop.firmament --profile SmallBore --output artifacts/local/hook-turn --stop-diameter 3 --mount ReviewMount --turn preform --post linuxcnc
```

* **billet** starts with a rectangular blank. OP10 faces, drills any supported through bores and mills the outside. Use a centered rounded rectangle with enough room for the profile pass.
* **preform** requires the full outside profile at incoming thickness, with no bores. Supply the shape shown in `turn/Incoming.step`. OP10 faces and drills it. This is useful for a concave hook whose inside corner a round cutter cannot reach. SmallBore replaces the example shop's 6 mm drill with a 5 mm drill. Check the actual material and tool data before relying on either example.

Read `mounted/SETUP.md` for jaw preparation and `turn/SETUP.md` for workpiece orientation and offsets. `mounted/program.ngc` cuts the jaws only. Keep the two workpiece programs separate.

1. **OP10** starts with the supplier underside facing up. In this frame X stays the same and Y and Z change sign. Check the bonded support and drill reliefs in `turn/job.json`. `AfterFront.step` is the target for this setup.
2. **Change over** after the first program stops. With the spacer removed, fit any required locator. Rotate the stock 180° about X onto the jaw ledges. Confirm seating, wall contact, orientation and the locator on the physical part. The replay uses the remaining height at each XY sample from the first program. Empty columns, including drill exits, remain empty.
3. **OP20** faces the exposed allowance. Reset G54 on the raw back at supplier X0 Y0. The sheet also gives this offset relative to the jaw program. The replay checks the fixture against cutter, shank and holder sweeps. Its jaw envelopes are conservative.

Use a fresh output directory and replace `--post linuxcnc` with `--replay-nc artifacts/local/hook-turn` to recheck the complete hook package. Keep the original STEP, shop and options. The directory must include both `mounted/` and `turn/`.

### Check a revision against installed contour jaws

Keep the original mounted package and STEP. Change the radius in the offset plate example from 4 mm to 3.5 mm, save it as a new design and build `revised.step`. Use the same shop, profile, mount and stop diameter as the original job.

```sh
aetheris cnc-jaws artifacts/local/revised.step --shop fixtures/Canonical/CNC/shop.firmament --profile Production --output artifacts/local/revision-review --mount ReviewMount --turn billet --reuse-from artifacts/local/rounded-turn artifacts/local/grip.step
```

Read `reuse.json` first. The comparison rebuilds the prior mounted components and checks them against the saved files. It checks the revised jaw program, workpiece transfer, supported seats, planar restraint, pin and tool clearance. A failed check stops the review. Recover the original inputs or resolve the reported setup issue before retrying.

| Decision | Interpretation |
| --- | --- |
| Keep | Both local profiles match. Inspect the existing pair and load the revised stock without machining the jaws. |
| Recut | The revised shoulders fit inside the existing material. Review the complete mounted pass under preload. The allowance includes both sides even if only one side changes. |
| Replace | The planned shoulder needs material added, or the opening or registered stop changes. Review a fresh setup. A separate redesign might salvage individual components. |

The reference package shows a new build. Comparison mode does not post NC. Coordinates in the jaw evidence are local to each blank, with +Y toward its carrier. Cut and missing distances measure the largest change along Y, in mm. The seat area counts fully supported grid cells. The contact area describes the target lands. This policy preserves the full specified shoulder including its reliefs. It assumes the old jaws match the nominal package and does not measure wear, deformation, clamping force or the physical mount.

Send the revised STEP and `reuse.json` together to Helios Quotes. The shop supplies the cost for a new pair of blanks. Verify any outstanding work before quoting.

Check the `outstanding` list before accepting a review. The supported target is a constant section with circular through bores. Supplier edge breaks are left square and require a separate operation. The 0.1 mm verification grid represents simulated material, with each column either empty or faced at the handoff. Physical seating, clamp force, bonding and machine access still require independent checks.

## Turn a drilled plate over

Use `--flip` with the mixed-hole STEP above to generate two registered vise setups. The draft assumes finished X and Y dimensions, 2 mm of stock above the part and 1 mm below it. Both setups use local +Z access. Choose an asymmetric pattern with a recessed through hole you can identify from the back.

```sh
aetheris cnc-setup artifacts/local/drill.step --flip --shop fixtures/Canonical/CNC/shop.firmament --output artifacts/local/turn
aetheris lock artifacts/local/turn/review.firmament
aetheris build artifacts/local/turn/review.firmament --post linuxcnc --output artifacts/local/turn-check
aetheris validate artifacts/local/turn/review.firmament --replay-nc artifacts/local/turn-check --json
```

1. **OP10** faces the top, drills the cores of the recessed holes through the entire blank and cuts the counterbores and countersinks.
2. **Reclamp** with the finished face on the ledges. Turn 180° around X. X stays the same, Y and Z change sign. The back setup names its predecessor in `flipFrom`, the rotation axis in `flipAxis` and a registration witness in `datumHole` and `datumXY`. Its `origin` is the raw back center in original part coordinates. Reset G54 there. Check that the indicated shaft is at the expected work XY before proceeding. The compiler checks the declared registration and simulated opening. It cannot sense the physical stock or set the controller offset.
3. **OP20** faces the underside and drills the plain holes. Check its jaw designs separately. The wide mouths of the earlier recesses now face the ledges. A shorter seat can change the required opening even when the plate width is unchanged.

Open `turn-check/review.html` and switch between OP10 and OP20. Dark openings in the flipped blank come from the first replay. The gold ring marks the registration witness. The section diagrams retain the original part coordinates. `verification.transfer` in `job.json` records the stock volume, open columns and seating checks before OP20 starts.

The two programs are separate software review files. Both must pass before publication. Keep them together with the receipt. The paired replay checks setup order, origin, decoded moves, stock transfer and final STEP coverage. It rejects a missing or swapped file. This workflow covers one X flip of a rectangular drilled plate. It does not verify the manual transfer, vise forces or machine travel between programs.

## Mill a block with a raised pad

The [Machined block job](../../../fixtures/Canonical/CNC/machined-block.firmament) uses the [features lesson](../../../fixtures/Canonical/Learn/03-machined-block.firmament). Its square pad keeps sharp outside corners. The end mill follows a quarter circle around each one. The relief pocket uses R4 inside corners so the Ø6 rougher has room for its wall allowance. The Ø4 finisher follows a 2 mm centerline radius.

```sh
aetheris build fixtures/Canonical/CNC/machined-block.firmament --require-planned --output artifacts/local/cnc/block
```

The job drills each core before its recessed entry. A flat tool cuts the counterbore. A 90° chamfer mill cuts the countersink and the outer rim. Its flat tip must be narrower than the shaft and its cutting diameter wider than the mouth. The tip travels below the cone into the drilled hole. The setup must leave room for that travel. The stock diagram shows the cylindrical core footprint in each band. Volume includes the integrated conical enlargement. Check the actual taper in the final stock replay.

## Replay a counterbored plate

Build the [plate job](../../../fixtures/Canonical/CNC/plate-cycle.firmament) from the repository root. It imports the [plate geometry](../../../fixtures/Canonical/CNC/counterbored-plate.firmament) and [shop library](../../../fixtures/Canonical/CNC/shop.firmament).

```sh
aetheris build fixtures/Canonical/CNC/plate-cycle.firmament --require-planned --output artifacts/local/cnc/plate
```

Open `review.html`. Under **Setup replay**, choose a pass to see its last cut before retraction. The top view shows travel. The section through the hole shows the cut depths and the relief in the support. The blank top starts at work Z 0. Facing removes 1 mm. The drill point passes the underside at Z −11 and reaches Z −13.28. The 4 mm seat ends at Z −5. **Play** gives each pass the same time on screen. Facing updates the section at the end of the pass.

The optional `plateCycle` field on `MillingSetup` names a `PlateCycle` Concept Struct. It selects a zero-allowance facing policy and two tool assemblies. The compiler uses the part's hole location, diameters and seat depth. The drill and the axial, flat-bottom counterbore cutter must match the respective diameters.

The backing plate contacts the blank bottom. Its single circular relief is specified by `exitCenter` in **part XY**, `exitDiameter` and `exitDepth`. The compiler converts the center to work coordinates. It checks the relief boundary against the full drill radius and checks depth against both the point length and the full-diameter `breakthrough` allowance. Changing the support location leaves the part unchanged. An offset or shallow relief can block the shaft and its dependent seat.

### Read the ordered events

Each setup's `program.events` in `job.json` includes setup, tool changes, pass boundaries, rapid and feed moves. Each move retains operation, feature, tool and stage. Poses use absolute work coordinates in mm. Arcs have an absolute XY center and a signed sweep in radians. The initial pose is at clearance. Machine home and actual tool-change travel are unspecified.

The compiler checks continuity, tool and pass order, clearance transfers, arc endpoints, travel and move counts. Facing checks full-width intervals at final depth. Axial checks compare position, diameter and depth with the part. A setup with missing work can still replay available paths. Check `program.ready` and `program.errors` before using a review. A replay is limited to 250,000 events per setup.

## Review the complete bearing mount

The [profiled job](../../../fixtures/Canonical/CNC/bearing-mount-production.firmament) uses the [bearing mount](../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) and a 140 × 100 × 32 mm blank. Run it from the repository root.

```sh
aetheris build fixtures/Canonical/CNC/bearing-mount-production.firmament --require-planned --output artifacts/local/cnc/profiled
```

Open `review.html`. Choose **Rough bore** and **Finish bore** to see the two stages of the central hole. The first drill leaves a radial allowance of 0.25 mm for a nominal Ø22 boring tool. The support view shows the raised pad in green, its five reliefs in dark blue and the selected tool in amber. The blank stays bonded to the pad throughout this single setup. Bond strength, part removal from the fixture, cutting loads and actual bore quality remain shop decisions.

Choose **Profile** to see the final outside cut. The tool center follows a radius around each sharp rectangular corner. The cutter has to clear the whole trim strip, including the farthest blank corner, and reach below the part without touching the pad or the table. The planner schedules the profile after all pockets, shafts and seats. **Chamfer** follows the established outline. The 90° tool has a flat tip. Its displayed Z is the tip height, while the side of the taper forms the 1 mm break.

CNC reads the normalized sections produced by the mechanical build. A `Box` with supported `Modify` holes can use the same workflow as a directly authored `Compose`. The [sensor adapter](../../../fixtures/Regression/DrawingGeneration/counterbored-adapter.firmament) illustrates a patterned counterbore and an offset shaft hole. The same +Z stock, access and verification limits apply.

The job declares a `ProfiledPlateCycle` in the setup's `plateCycle` field. This cycle supports one rectangular outside profile, one optional circular or axis-aligned rectangular upper island, isolated holes and at most one top outer chamfer. Omit the chamfer tool and its magazine entry only if there is no edge break or countersink. For `ProfiledPlateCycle`, omit `drill` or `counterbore` to require exactly one mounted cutter of that kind matching each requested diameter. An explicitly named assembly takes precedence. Missing and ambiguous matches block the operation. Omit `reliefs` on a pad without exits. To use bore finishing, specify a primary drill and supply `boreDrill`, `boreFinish` and `boreAllowance` together. A job that needs the break must supply a mounted chamfer mill to complete the operation. It rejects multiple setups because stock transfer is unsupported. Tool reach checks keep holders above the highest retained surface. The review assumes the stated cutting envelopes and clear space beyond the blank.

## Assert manufacturing requirements

Append a check to the [profiled bearing mount](../../../fixtures/Canonical/CNC/bearing-mount-production.firmament) after its job. Give the block the job's name. Omit checks you do not need.

```firmament
Static FeedBudget: Time = 90min
Assert Manufacturing BearingMountProduction {
    coverage: Complete
    stockVerification: Verified
    maximumFeedTime: FeedBudget
    maximumToolSelections: 10
    maximumSampledEngagement: 70deg
    controllerReplay: Verified
    requireInspectionPlan: true
    requireResolvedTolerances: true
    note: "Keep the hub within the quoted batch budget."
}
```

The original plan exceeds all three numerical limits. In the setup, enable the two island tool options and the pass order shown in the job. This brings programmed feed below 90 minutes with ten tool loads. To address the remaining engagement limit, set `islandClearing: "Adaptive"`. Follow [Check a LinuxCNC program](#check-a-linuxcnc-program) to lock the project and check the post. A review without a decoded program leaves `controllerReplay` unknown.

| Check | Evidence |
| --- | --- |
| `coverage` | Every removal obligation is planned and the motion program is complete. |
| `stockVerification` | CPU verification against STEP, including the sampling pitch and the bounds in `verification`. Inconclusive stock gives an unknown verdict. |
| `maximumFeedTime` | Sum of programmed feed times across setups. Use a positive duration in `min`, `s` or `ms`. Rapid time, acceleration, tool changes and spindle transitions are excluded. |
| `maximumToolSelections` | Actual tool selection events, including the first load in each setup. Use a positive integer. |
| `maximumSampledEngagement` | Peak sampled contact at the **first island roughing depth only**. The probe samples the advancing semicircle at one degree intervals, at most two contact grid cells apart along the path. No island or insufficient samples cannot prove this requirement. The check gives no continuous bound or guarantee for other operations. |
| `controllerReplay` | The exact LinuxCNC program must decode, match the plan and pass a second stock replay. |
| `requireResolvedTolerances: true` | Each published non-basic dimension has numeric limits. Missing limits disprove coverage. No eligible dimensions or unresolved attachments leave it unknown. See [general tolerances](pmi.md#general-tolerances). |
| `requireBoreCapability: BoreSize` | Name one resolved hole diameter. [Compare declared bore processes](#compare-declared-bore-processes) before posting. |
| `requireInspectionPlan: true` | Every semantic PMI row resolves and has an explicit method and frequency. See [Assign inspection work](#assign-inspection-work). |

Use one nonempty block per job. `note` carries the author's reason into diagnostics. Checks run on the selected plan after existing tool comparison and pass scheduling. When comparing bore presets, each candidate must also satisfy those plan checks before ranking. The compiler can attempt a post once plan checks pass. Only successful controller replay can complete a replay requirement.

`validate --json` reports `firmamentV2Validation.manufacturing`. The build response and `job.json` expose `manufacturing` directly. `checks` gives each rule's source location, scope, explanation and verdict. `Proven` carries evidence, `Disproven` carries a counterexample, and `Unknown` has neither. Both unresolved outcomes fail a required check. A blocked plan retains a review without a program or receipt. `planReady` describes technical readiness, `manufacturing.satisfied` covers the authored assertions, and `canPost` requires both plus successful replay. With no assertions the list is empty and normal posting checks still apply.

In `review.html`, open **Feed by feature** and expand a row to see the passes. The JSON `features` list groups timed passes by setup and removal owner, sorted by time. A null feature represents shared work such as facing. Each zero-based pass index links to the setup's process timing in execution order. `selectsTool` marks the pass that received the load. Shares use the whole job's feed time. Savings compare against the tool comparison's original plan for the same strategy. Missing timing stays unavailable. Input hashes identify the UTF-8 source text relative to the job, and the replay evidence identifies program bytes.

A part with no dependencies of its own can be validated next to a job that lists it in the lock. Explicit `--locked` checks still require the matching root. After editing the part, review its changes and run `aetheris lock job.firmament --update` with the actual job path before posting again.

## Compare declared bore processes

The [bearing mount](../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) calls for a 22 mm bore with 0 to +0.021 mm tolerance. A process centered at nominal with ±0.008 mm spread could cut a 21.992 mm bore. Use the diameter callout to check the full predicted interval before choosing a tool.

Copy the [production job](../../../fixtures/Canonical/CNC/bearing-mount-production.firmament), [shop](../../../fixtures/Canonical/CNC/shop.firmament) and [synthetic capability module](../../../fixtures/Canonical/CNC/bore-capabilities.firmament) into a fresh `CNC` directory. Put the part in the adjacent `PMI` directory. Edit the job as follows.

1. Add `include "bore-capabilities";` after `include "shop";`.
2. Append `PresetTool` to the `tools` list in `Op10`. Keep `BoreTool` mounted too.
3. Add `boreCapabilities: [Fast, Precision]` inside `Job BearingMountProduction`.
4. Append this assertion. If the job already has a manufacturing assertion, add the field to that block.

```firmament
Assert Manufacturing BearingMountProduction {
    requireBoreCapability: BoreSize
    stockVerification: Verified
    controllerReplay: Verified
    requireInspectionPlan: true
    requireResolvedTolerances: true
}
```

Run these commands from your copy of `CNC`. Use a fresh output directory after each edit.

```sh
aetheris lock bearing-mount-production.firmament --update
aetheris build bearing-mount-production.firmament --post linuxcnc --output bore-review
```

Open **BoreSize · Bore diameter** in `review.html` or read `manufacturing.boreCapability` in `job.json`. T9 targets 22.011 mm. Its predicted 22.003–22.019 mm interval leaves 0.002 mm at the tighter end. Try listing just `[Fast]`. The review suggests a 22.008–22.013 mm preset and withholds the program. Qualify the replacement assembly and its cutting data before adding it to the job.

### Define the shop evidence

Use the module's structural Concept and one Concept Struct per mounted boring assembly. List up to six distinct assemblies. Each declaration names the `BoreFinish` stage, setup, machine, exact stock material, assembly, study source and revision. Keep those references current when changing a process. The compiler takes shop evidence as declared.

- Diameter bounds apply to the part nominal and the preset. Depth runs from entry to exit, excluding breakthrough. Bounds are inclusive.
- The preset's effective cutting diameter is the target. Adjustment is target minus nominal. The profile cycle keeps its original pilot diameter. The target must exceed the pilot diameter and lie inside the part limits.
- Add the signed lower and upper deviations to the target. The smaller of the two clearances to the PMI limits is the margin. Zero passes. A negative margin fails. Missing or inapplicable evidence leaves capability unknown.
- The planner regenerates changed motion and verifies stock, process and required plan checks. Among eligible plans it prefers the least programmed feed time. Controller replay checks the selected program separately.

This check covers a single published hole diameter and one finish-bored shaft in one profiled plate setup. Form, orientation, position and finish stay open. Review the original notes, including surface finish. Inspection assignments and stock sampling cannot establish micrometre process capability. The example uses synthetic intervals and carries no physical qualification.

## Assign inspection work

Run `aetheris validate job.firmament --json` and look at `firmamentV2Validation.inspectionPlan.items`. The build response and `job.json` expose `inspectionPlan` at the top level. Each row has a suggested method. To assign work, name the **authored PMI records** in an `InspectionStep` and list the steps in the job. For example, the [bearing mount job](../../../fixtures/Canonical/CNC/bearing-mount-production.firmament) calls for checking the bore on every part.

```firmament
Concept Struct CheckBore: InspectionStep {
    method: "BoreGauge"
    frequency: "EveryPart"
    records: [BoreSize]
}
```

Use `inspection: [CheckBore]` in a job with just this step. The mount also assigns the geometry, depth, profile and notes. Each record belongs to one step. Assigning `MountSize` covers the four shaft diameters, four counterbore diameters and four seat depths. A method must cover every component of the callout.

| Method | Accepted work |
| --- | --- |
| `CMM` | Datum setup, geometric controls, hole sizes and dimensions |
| `BoreGauge` | Hole diameters |
| `DepthGauge` | Hole, pocket and counterbore depths |
| `Optical` | Radii and chamfers |
| `ManualReview` | Free-text notes |

Choose `FirstArticle` or `EveryPart` for each step. These are example assignments. The shop must confirm the sampling policy and instrument capability. A suggestion alone never counts as an assignment.

In **Inspection and shop notes**, expand a bundle to see target names, model faces, quantities and checks. Position rows carry signed basic coordinates in mm from the associated datum planes. This requires named vertical holes, a horizontal primary datum and two orthogonal X/Y reference planes. Multiple cylindrical patches on one bore represent one axis. The position tolerance, datum order and material modifiers remain on the control.

With `requireInspectionPlan: true`, missing assignments in a submitted plan disprove coverage. No plan, no measurable PMI or unresolved geometry leaves the check unknown. Both outcomes block the post. The check covers only requirements present in semantic PMI. Use `requireResolvedTolerances` separately to require numeric limits. The job review shows the selected rule, its resolved edition and table row when applicable, and the intervals of part-level stack-ups. In `job.json` see `removal.toleranceStackups`. Review dimensions marked `needsLimitReview` against the drawing and general tolerances. Free text stays verbatim for review, including finish and material requirements. An assigned plan supplies no measurements, process capability evidence or CMM program.

For [general geometric tolerances](pmi.md#general-geometric-tolerances),
inspect `inspectionPlan.items[].control` in the job report. It identifies
the rule, edition, total zone width, targets and datum references.
Assign the named control to an inspection step. The generated
`TolerancePolicy` annotation describes existing limits and needs no step.
Authored shop notes still require review. A nominal geometry check only
establishes that the rule applies to the CAD model.

## Generate an inspection nest

Helios can request a geometry-only access trial on a recovered STEP plate with no semantic PMI. The trial proposes the bottom, −X and −Y exterior planes in order. It checks recovered pocket, slot, blind floor and boss patches as well as hole walls. Confirm the datum scheme and add limits before using the result as an inspection plan. The CLI below requires semantic PMI.

Use the [bearing mount](../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) to try a separate inspection setup. The part stays in its design coordinates. The vise, stock and work offsets from the machining job play no role here.

```sh
aetheris inspection-fixture fixtures/Canonical/PMI/showcase-bearing-mount.firmament --output artifacts/local/inspection
```

Open `review.html`. Choose a characteristic and step through its touches in plan and elevation. Select datum A to see the horizontal stylus below the stock. The numbered pads are under the part. The side stops sit outside the footprint. The two views project all edges, including hidden ones. Use `inspection.json` for the actual 3D coordinates and diagnostics.

Edit `fixture.firmament` in any Firmament editor. For example, change `lift` from 18 mm to 1 mm and check the edited design in a new folder. The three pads still seat, but the probe no longer fits underneath.

```sh
aetheris inspection-fixture fixtures/Canonical/PMI/showcase-bearing-mount.firmament --fixture artifacts/local/inspection/fixture.firmament --output artifacts/local/rechecked
```

- Keep the base and the six named circular bosses. Edit their profile centers, radii, support lift and stop height. Changing a stop radius also requires moving its center to preserve tangency. The checker recompiles the supplied source and reads its actual geometry. Omit `--fixture` to generate a fresh proposal after a part change.
- Use `--select BoreSize,BoreLocation` to narrow the scope. The ordered datum frame stays in scope. The report lists omissions and keeps notes separate for human review. Without a selection, every geometric row participates. An ambiguous frame needs separate selections.
- Probe dimensions are in mm. Defaults are `--ball 2 --stem 0.8 --reach 40`. Reach runs from the ball center to a plane beyond which the head must stay. Use `--top-only` to disable horizontal entry underneath. The fixture checks entry, touch and reverse withdrawal separately at each site. A counterbore depth needs contact on both the seat and entry land.
- Exit code 1 requests review. Read the diagnostics for missing limits, incomplete associations, missed contacts or clearance failures. A compiled proposal keeps its source and evidence on a failed check. The nest STEP is only written when location passes. It describes the nest alone and can still have unresolved probe access. Use `--json` for automation.

Use a single +Z Compose with a rectangular base, constant line and arc sections, a planar underside and two adjacent side datums. The ordered three-plane frame comes from a position control. A pinned `InlineStep` plate with semantic overlays can also use the drilled-plate recovery path. The STEP geometry alone does not supply inspection intent. Vertical shafts and flat counterbores are supported. Drilled STEP plates can also have isolated +Z countersinks admitted by plate recovery. The probe checks two levels on each recovered cone. Authored countersinks, side drilling, draft and freeform contact require separate planning. A straight top bevel needs a supporting plane of the complete solid.

The six nominal contact constraints assume continuous seating against the three datums. The support triangle must contain the footprint center. Review the actual center of mass, preload, deformation and retention separately. Probe access describes individual candidate touches with a straight stylus. Transitions between touches, head indexing, machine travel, measurement uncertainty and sufficient sampling for tolerance evaluation remain outside this check.

## Check the process plan

Use `--require-planned` with `validate` or `build` to check a plan before posting. The [example shop](../../../fixtures/Canonical/CNC/shop.firmament) supplies synthetic machine limits and cutting data for testing. They have no shop qualification.

| Option | Required evidence |
| --- | --- |
| `--require-complete` | Every operation has a path, its prerequisites are present and structural replay succeeds. |
| `--require-verified` | Also check stock, fixture clearance and tool-tip travel against the final STEP and setup. |
| `--require-planned` | Also check the mounted tools, process settings and machine limits for the ordered passes. |

Select a pass in **Setup replay** to see its dependency group, slot, strategy, cutting data, spindle speed, working feed, entry feed and coolant. The first tool selection counts toward the total. The default order follows dependency groups and sorts operations in each group by ordinal ID. The setup's magazine list does not control cutting order. By default the planner keeps your tools and can compare roughing paths for the assigned cutter.

### Reduce tool changes

Add `passOrder: "MinimizeToolChanges"` to the `MillingSetup` or uncomment that line in the production bearing mount. Refresh the lock and build the verified job. Omit the field or choose `"Original"` to keep the default order.

The planner keeps the first pass and each feature's internal stage order. A dependent operation waits for all passes of its prerequisites. Independent passes can interleave. On the bearing mount the same rougher visits both pockets before the finisher cuts either pocket. Clearance transfers are rebuilt between passes.

The search minimizes tool selections first, then rapid distance. It runs after any island tool comparison. The selected order must pass motion, process and stock checks with unchanged programmed feed time. A complete search is limited to 64 passes and 100,000 states. If the search exceeds either limit or verification fails, the original verified order stays in place. Look under **Pass order** in the review for the result and any fallback reason.

In `job.json`, `schedule` records the before counts and search result. The setup's `scheduledPasses`, when present, indexes the stages flattened in coverage operation order, starting at zero. Dependency groups describe when work can begin. Use `process.passes` and `program.events` for actual execution order.

### Compare island tools

Start with `fixtures/Canonical/CNC/bearing-mount-production.firmament`. Uncomment these two members of its `MillingSetup`, refresh the lock and build with `--post linuxcnc` as below.

```firmament
islandRoughingOptions: [WideRough]
islandFloorOptions: [WideFloor]
```

Each list names ordinary milling passes with mounted cutters and explicit cutting data. Either list can be omitted. Include the original choice on each axis when counting combinations. The limit is six plans per setup. Here the original and three alternatives reuse the same eight tools.

Comparison starts only after the original single-setup job passes planning and stock verification. A roughing alternative must preserve both allowances. The optional floor pass clears the skin around the island while leaving the wall allowance. The original finisher cuts the wall and clears the remaining strip. The planner checks the remaining stock before accepting the shorter contour. Pocket tools stay unchanged.

Open **Programmed feed time** in the review to compare candidates and see why a pass was refused. The fastest verified improvement wins. An unchanged or slower plan keeps the original. The JSON fields are `comparison` and `setups[0].process.timing`. Programmed minutes sum feed distances divided by commanded rates, including entries and arcs. Rapid distance and tool selections appear separately. Acceleration, rapid time, tool changes and spindle transitions are outside this estimate.

### Experiment with island clearing

For a setup with one open circular island, add this member to `MillingSetup`, refresh the lock and rebuild.

```firmament
islandClearing: "Adaptive"
```

Choose `"Contour"` to keep the side advance fixed or `"Raster"` to replay the original raster. Omit the field to let the standard planner minimize air feed and travel. The study requires a step-over at most equal to the tool radius and more than one tool diameter of space around the protected island. It changes only island roughing.

Adaptive clearing reduces the side advance where the cutter would encounter more stock as it turns. It also tries entering on the side farthest from the hub and leaving a shrinking band of material around the rim. This gives later laps material to remove on arcs that would otherwise run through air. If that costs too much travel the planner tries half the band width.

Open **Programmed feed time** in the review or inspect `engagement.clearingTrials` on the rough stage. **Adaptive** shows the winning adaptive path. When **Direct** appears, it shows the original adaptive path for comparison. **Tapered** and **HalfTaper** show unsuccessful alternatives. A band must reduce air feed, feed length and local travel, preserve sampled residual stock and hold or reduce sampled peak contact. The selected path still has to pass the stock checks.

Peak and 95th percentile contact measure the occupied angle on the advancing half of the cutter at the first depth. The percentile is weighted by feed distance. Air feed counts intervals with no sampled material removal across all roughing depths. A drop in air feed can mean that the tool cuts for more of the same distance. Check total travel and programmed feed time separately. Sampled contact gives no guarantee of constant load.

### Machine and cutting data

The setup names a `MachineLimits` instance through `machine`. Each used `ToolAssembly` selects a `CuttingData` instance through `cuttingData`. For example, the plate's `TopSide` uses `ReviewMill`, and `MountDrill` uses `DrillData`. Use ordinary `Static` and `with` declarations to maintain these selections in a versioned shop library.

| Record | Inputs |
| --- | --- |
| `MachineLimits` | Positive integer `minRpm`, `maxRpm` and `maxSlot`, positive `maxFeedMmPerMin` and a coolant capability of `"Off"` or `"Flood"`. |
| `CuttingData` | Matching `material` string and `cutterDiameter` length, positive integer `rpm`, positive `feedMmPerMin` and `entryMmPerMin`, and `coolant`. |

The RPM range and slot limit are inclusive. Both feeds are scalar values in mm/min. The example process requires entry feed at or below working feed. Approach, outside descent, open-core entry, ramp, side entry and lead moves use entry feed. Drilling, boring and other cutting moves use working feed. Rapid moves have no feed setting. In `program.events`, read `slot` on ToolChange, `cutting` on Begin and `feedMmPerMin` on Feed moves.

Read `planReady` in the strict result. A job with verified geometry can still have a blocked process. Check `setups[].process.findings` and `passes[].blockedBy` in `job.json`. For example, removing the drilling data leaves facing available but blocks the shaft and the dependent seat. A failed process check preserves the geometric review. Jobs without process inputs remain available for the earlier checks. The compiler does not infer rates from material names or certify the selected values.

## Check a LinuxCNC program

Use a separate project directory for each job. A directory has one `firmament.lock.toml` and the lock belongs to one root. For example, copy the [plate job](../../../fixtures/Canonical/CNC/plate-cycle.firmament), [part](../../../fixtures/Canonical/CNC/counterbored-plate.firmament) and [shop](../../../fixtures/Canonical/CNC/shop.firmament) together into an empty directory. Run these commands there.

```sh
aetheris lock plate-cycle.firmament
aetheris build plate-cycle.firmament --post linuxcnc --output plate-review
aetheris validate plate-cycle.firmament --replay-nc plate-review/program.ngc --json
```

For the [bearing mount](../../../fixtures/Canonical/CNC/bearing-mount-production.firmament), preserve the `CNC/` and `PMI/` directories inside the repository so the relative include can resolve. Copy the job and shop into the first directory and [target](../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) into the second. Lock the copied job before building it. Keep each package in a new output directory.

Both controller commands require a matching dependency lock and a verified process plan. The post writes a candidate, reads the actual bytes back, and only publishes a controller package after replay succeeds. `validate --replay-nc` checks an existing file without writing a replacement. A failed check reports `cnc-controller-replay` and identifies a line or mismatch when available. A missing or stale lock, incomplete operation or rejected setup fails its earlier check.

| File | Review use |
| --- | --- |
| `inputs/` | Copies of the root job, lock and imported sources at their original project-relative paths. Restore these under the same project layout before rebuilding. |
| `job.json` and `review.html` | Coverage, operations, process settings, inspection assignments, motion and stock evidence. |
| `program.ngc` | Single-setup LinuxCNC subset for software review. |
| `op10.ngc`, `op20.ngc` | Separate front and back files for a registered flip. Pass the package folder to `--replay-nc`. |
| `replay.json` | Input and job hashes, controller file SHA-256, event and arc counts, and verification of decoded stock. |

The reader accepts only this post's block structure. It checks G21, G17, absolute XYZ endpoints and absolute IJ centers, feed per minute, RPM mode, G54 and exact stop. It reads explicit G0/G1 moves and partial, constant-Z G2/G3 arcs. Tool selection uses matching T and H numbers, with G43 after M6. Each pass starts the clockwise spindle with an explicit speed and coolant choice, then stops both at its end. No macros, canned cycles, helical arcs, cutter-radius compensation or additional coordinate systems. See the LinuxCNC [G-code](https://linuxcnc.org/docs/stable/html/gcode/g-code.html) and [M-code](https://linuxcnc.org/docs/stable/html/gcode/m-code.html) references.

The reader reconstructs positions, signed sweeps and process state from the file. It compares them in order with the verified plan and retains the plan's operation IDs. It rejects position or center differences above 10⁻⁹ mm and sweep differences above 10⁻⁹ radians. The stock verifier runs again on decoded motion against the final STEP. Total removal, its bounds and each pass must agree within 10⁻⁶ mm³. These are software comparison thresholds, independent of the stock grid's accuracy.

**Software verification only.** `canPost` becomes true for a successfully replayed file. The origin comment records the expected position of G54 in part coordinates. The post assumes an externally established G54 with no extra coordinate shifts or rotation, the matching tool table and a clear tool-change return. Replay checks the compensation number and return to the planned clearance pose. It cannot observe physical offsets, initial positioning, controller-specific tool-change travel, machine limits outside the declared frame or actual cutting conditions. The example data is synthetic. The bearing bore tolerance and finish still require process capability and inspection evidence.

### Cross-check with LinuxCNC

On Linux with [LinuxCNC rs274](https://linuxcnc.org/docs/stable/html/man/man1/rs274.1.html) available, run the following from the repository root. Pass the directory containing the trusted package you built.

```sh
python3 scripts/qualify-cnc-linuxcnc.py path/to/plate-review
```

The script verifies the job and program hashes, runs the standalone interpreter in a fresh simulation directory and compares its canonical calls with the planned moves, tool changes and process settings. Read `comparison.json`, `canonical.txt` and `stderr.txt` in the printed directory. This optional comparison uses the four-decimal precision of the interpreter trace. Keep the compiler's full-precision stock check as well.

The test uses a synthetic table with a distinct Z offset per tool. The [machine's linear units](https://linuxcnc.org/docs/stable/html/config/ini-config.html#sub:ini:sec:traj) govern the table values. G21 specifies program units only. The script explicitly uses a metric machine configuration. Its tool lengths are test inputs and have no relationship to a physical setup.

## Check the stock against the final STEP

Declare both tool-tip travel limits on the `MillingSetup` in work coordinates. The example values are illustrative. Replace them with the limits for your setup.

```firmament
travelMin: [-90mm, -70mm, -50mm]
travelMax: [90mm, 70mm, 30mm]
```

Use `--require-verified` on `build` or `validate` to require complete coverage, structural replay and stock verification. A regular build also runs verification when the plan is complete and travel is declared. A failed or inconclusive check returns exit code 1. For a compiled job, the build keeps the review files so you can inspect the problem.

In **Setup replay**, select a pass to see how much material it removed from the stock left by preceding passes. The verifier follows the ordered moves through one blank, including links, ramps, signed arcs, axial drill points and the flat tip and taper of the chamfer cutter. It checks rapid withdrawal and transfer, tool-tip travel, cylindrical shank and holder clearance, and the declared backing or bonded pad with its reliefs.

In `job.json`, read `verification.status` and `verification.findings`. A missing verification means the job is unchecked. A gouge identifies material cut below the local STEP surface. Residual stock identifies material left above it. Check the reported work coordinates, the feature location and the cut depth. Event numbers start at one. A missing cut may have no event to identify.

### Resolution and scope

The verifier reads the final STEP back into the kernel. It samples upward planar faces with line and circular trims at column centers. A through opening has the height of the blank bottom. The underside must lie on that plane. One +Z setup is supported. Multiple setups, overhangs and unsupported surfaces cannot pass.

The default pitch is 0.1 mm. Expanding and shrinking the tool by half a cell diagonal gives bounds on each column's remaining height and on total removal. Each height interval must fit between the lowest and highest STEP samples in its 3 × 3 neighborhood. A sample can be up to 0.213 mm away in XY. The Z comparison allows 0.000001 mm for arithmetic. The volume removed according to STEP must also fall inside the swept interval. A sample mismatch fails. If only the bounds disagree, the result is inconclusive.

This check can miss subgrid features and small shifts near walls. It cannot qualify the bearing fit, surface finish, cutting loads, clamps outside the declared support, machine kinematics or controller output. The kernel API `StockVerification.Verify(job, pitch)` accepts a pitch from 0.01 to 0.1 mm that tiles the blank, up to two million cells and 600 million cell visits. Use independent controller replay to check emitted motion.

## Inspect the incomplete bearing mount

Run these commands from the repository root with a CLI built from this checkout. Keep the [job](../../../fixtures/Canonical/CNC/bearing-mount.firmament), [shop library](../../../fixtures/Canonical/CNC/shop.firmament) and [part](../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) in their relative locations.

```sh
aetheris validate fixtures/Canonical/CNC/bearing-mount.firmament --json
aetheris build fixtures/Canonical/CNC/bearing-mount.firmament --output artifacts/local/cnc/mount
```

Open `review.html` in a browser. Select `mountA` to see the larger counterbore narrow to its shaft. The stock top is work Z zero. The counterbore opens at −18 mm and ends at −24.5 mm. Its shaft continues to −32 mm. The pocket floors are at −24 mm.

The same directory contains `job.json`. Its `removal` section uses part coordinates, with XY paths in millimetres, positive Y up and even-odd fill. Each setup has its own work-coordinate bands and holes. The bands describe simultaneous cross-sections of the target at different heights. They do not prescribe a cutting sequence.

## Check operation coverage

Open **Operation dependencies**. Select **Clear around · hub** and follow **Requires Face top**. The first hub cut starts 4 mm below the blank top. Its path assumes that material is gone. The same missing face cut also blocks the pockets through their dependency on hub clearing.

| Status | Meaning |
| --- | --- |
| Planned | The path exists and every prerequisite is planned. |
| Missing | No path covers this operation. The review explains what to add. |
| Blocked | The compiler found an obstruction, ambiguous region, refused path or unmet prerequisite for a generated path. |

The groups show the earliest point at which dependencies allow an operation. Two operations in the same group may still compete for a tool or require different workholding. The mount's center bore and hub clearing both start at the faced surface. Each mounting shaft starts at the lower surface exposed by hub clearing. The planner chooses shaft before seat for a counterbore. The outside profile establishes the perimeter for its chamfer.

To require all operations to be planned, run

```sh
aetheris validate fixtures/Canonical/CNC/bearing-mount.firmament --require-complete --json
```

The example exits with status 1 and `cnc-incomplete`. A regular review can succeed with `complete: false`. A strict `build` still writes both review files for an incomplete plan. Coverage alone is insufficient for posting.

In `job.json`, each entry in `coverage` describes one setup. A registered flip partitions the work across both entries. Other setups are assessed independently. Each operation has an ID, direct prerequisites in `requires`, and unresolved parent IDs in `blockedBy`. A zero-based `pathIndex` points into the setup's `paths` when a path exists. The CLI summary's `planned` counts generated path groups. Use `coverage[].planned` for the count with satisfied dependencies.

Each share identifies a zero-based band and region in `removal.bands`. A counterbore splits the wider disk between the shaft core and the annular seat. `pathVolume` counts nominal shares with paths, including blocked ones. It also includes the calculated volume of a planned rectangular chamfer when that volume agrees with the net STEP change. A receipt alone has no assigned volume. These figures describe target geometry. Use the replay to inspect actual cuts.

Open **Inspection and shop notes** to review available semantic PMI from the part. The bore tolerance, datum controls, edge treatment and finish notes still require independent checks.

## Inspect the cut

In **Compensated toolpaths**, choose **Rough**, **Finish walls** or **Finish floor**. Select a work Z on a card and press **Play** or drag the slider. Each card replays one layer independently by travel distance. The strip below shows work Z, including the descent and retract. Mint shows the disk swept by the cutting chains. Amber marks the target outside the displayed cuts. Gray shows the prior roughing footprint on wall and rest passes. The blue line is the final contour of that pass.

Select **Inspect contact** after roughing. The thin amber strip is the 0.2 mm wall allowance. Switch to **Finish floor** to see the final contour touch the wall. The 0.1 mm floor allowance shows up in the Z values.

| Feature | Rough with Ø6 | Finish with Ø4 |
| --- | --- | --- |
| R4 pocket corner | R0.8 centerline, last Z −23.9 | R2 centerline, floor Z −24 |
| R22 hub | R25.2 centerline, last Z −17.9 | R24 centerline, floor Z −18 |

The planner subtracts cutter radius plus wall allowance from a pocket corner and adds it to an island radius. At the hub, split raster passes connect along the expanded circle. A straight chord between those contacts would cut into the allowance. Wall passes use intermediate finishing depths. The floor pass includes the last wall contour.

In `job.json`, inspect `setups[].paths[]`. Each stage repeats its ordered XY `chains` at each work Z in `depths`. Straight moves have a start and end. Arcs also give the center and signed sweep in radians, positive counterclockwise. Moves use work coordinates. The SVG outline in `targetPath` uses part coordinates. Cutting length sums XY motion at all levels. Rough stock volume is the nominal material left by the allowances.

The planner checks wall clearance along lines and arcs. It separately samples the union of swept disks on a grid for rough and floor passes. See `check.gridPitch` for the spacing in mm. Gaps smaller than the grid may go undetected.

## Remaining stock and travel

Each `stock` entry gives nominal floor and wall volumes remaining in one feature after a depth. The roughing simulation also starts with the feature's removal region in CIR and subtracts each flat-end sweep in execution order. A descending ramp cuts each column to the height at the last contact of the disk. A second pass through the same space only removes material if it reaches deeper. The model assumes an exposed feature top. It tracks each feature separately.

### Read the roughing graph

Select **Rough** and drag the slider. The line shows Z against total travel. The bars below it show approximate removal in mm³ per mm of feed, averaged over equal lengths of the selected level. The bar cursor pauses during positioning. Red ticks mark intervals of feed with no sampled removal. The **Air feed** comparison sums all roughing levels for that feature.

The planner tries leaving material for the compensated contour and starting it near the last raster contact. Around an island it can also shorten a reversal when both legs and the turn cross already cleared stock at every depth. It rechecks wall clearance, swept coverage and the final height at every sampled column. A variant must reduce air feed, feed length and total local travel to replace the original raster. The lowest air feed wins among qualifying variants.

In `job.json`, the rough stage's `engagement` gives the baseline and selected totals. Comparison travel excludes setup transfers between features. Feed includes ramps, side entry, lead-in, direct links and cutting chains. Air spans use cumulative feed distance within a level. The simulator integrates column heights on a grid spaced by `pitch` and groups contacts into intervals up to `binLength` mm long. Grid spacing and bin boundaries affect the estimates. The graph cannot establish continuous coverage, cutting force or cycle time. The simulation budget per feature is two million mm of rough travel and 100,000 repeated chain moves.

Try setting `Bulk.floorAllowance` to `0mm` in a copy of the shop library. That asks the rougher to produce the final floor surface. When the floor is already open and the wall strip fits the finishing cutter, **Finish floor** uses a rest contour. The planner checks the CIR core and replays the earlier swept disks on the finishing grid. A point credited to a prior cut must pass both checks. Any positive floor allowance requires a floor raster. Keep the original allowance if the floor needs a separate finishing cut.

For ordered replay use `program.events`. To inspect an individual stage, visit depth levels in array order. At a given zero-based `level`, play the `links` with `beforeChain` equal to the next chain index in order, then the chain at constant Z. Index `chains.length` is the final retract. `travelLength` adds the three-dimensional lengths of these links to the XY cutting length. Distance does not predict cycle time.

- **Pocket** uses a reversing ramp along its long axis, limited to 3° in this review. A finish pass can descend through the open core. A straight feed joins the raster to the wall inside the convex inset.
- **Island** descends outside the blank, leaving 1 mm beyond the cutter radius, then feeds in from the side. Raster endpoints account for disk coverage at the stock edges and corners.
- **Clearance** traverses between disconnected chains, levels, stages and features occur at setup clearance Z. The first move starts at its declared XY. The review assumes the correct tool is mounted at the start of each stage.

The CLI can build a valid review with refused features. Check `pathRefusals` in the CLI JSON and `refusal` on each path. A refused feature has no stages. For example, a Ø8 rougher collapses the pocket corner offset. A 12 mm flute cannot finish the 14 mm hub wall under the reach check. The example uses a 16 mm flute.

## Write a job

Start with the job header and a typed Part include. Use ordinary declaration includes to share your tool inventory and policies. The following is the complete job from the example, with those two dependencies.

```firmament
schema CNC

include Mount: Part = Firmament("../PMI/showcase-bearing-mount").BearingMount;
include "shop";

Static Billet: RectangularStock = RectangularStock {
    material: "6061-T6 aluminum"
    width: 140mm
    depth: 100mm
    bottom: 0mm
    top: 32mm
}

Concept Struct Op10: MillingSetup {
    axis: +Z
    origin: [0mm, 0mm, Billet.top]
    clearance: 5mm
    tools: [Rougher, Finisher, MountDrill]
    roughing: Bulk
    finishing: Finish
}

Job BearingMountProduction {
    target: Mount
    stock: Billet
    setups: [Op10]
}
```

A job takes one rectangular blank centered on the part's XY origin. The blank must contain the complete Compose stack, including bosses. The stock material is a descriptive label. The compiler does not infer material properties or cutting data from it.

List each setup once. The origin is a point in part coordinates. Subtract that point to get work coordinates. Clearance is a positive distance above the blank top. Multiple setups let you review alternative origins, tools and policies against the same stock. Each starts from the full blank. Stock transfer between setups is unsupported.

## Define the shop

Use ordinary [Firmament data and templates](templates.md) for the catalog. Declare a `Record` for each stock or cutter type you use. A `Static` binds a Record value and `with` derives a variant. The [shop example](../../../fixtures/Canonical/CNC/shop.firmament) derives a smaller cutter while retaining its flute count.

```firmament
Record FlatEndMill { diameter: Length; fluteLength: Length; length: Length; flutes: Int }

Static EM6: FlatEndMill = FlatEndMill {
    diameter: 6mm
    fluteLength: 18mm
    length: 55mm
    flutes: 3
}
Static EM4: FlatEndMill = EM6 with {
    diameter: 4mm
    fluteLength: 16mm
    length: 50mm
}
```

Use [Instance](../reference/language/requirements.md#contract-instances) for mounted assemblies, passes, cycles, supports and setups. The [bore study](../../../fixtures/Canonical/CNC/bore-capabilities.firmament) reuses the projection and holder of a mounted tool while changing its cutter, data and slot.

```firmament
Instance PresetTool = BoreTool with {
    cutter: Preset22
    cuttingData: PresetData
    slot: 9
}
```

To change only projection, write `Instance LongTool = BoreTool with { stickout: 46mm }`. Select the desired assembly in the setup and cycle. Two mounted tools need distinct slots. Existing declarations using `Concept Struct` remain supported, including direct stock and cutter declarations.

| CNC type | Required fields |
| --- | --- |
| `RectangularStock` | `material` as String and `width`, `depth`, `bottom`, `top` as Length |
| `FlatEndMill` | `diameter`, `fluteLength`, `length`, positive integer `flutes` |
| `Drill` | `diameter`, `fluteLength`, `length`, `pointAngle` in degrees |
| `Counterbore` | `diameter`, `fluteLength`, `length`, positive integer `flutes` |
| `BoringTool` | `diameter`, `fluteLength`, `length`, positive integer `flutes`. The model uses a cylindrical finish envelope. |
| `ChamferMill` | `diameter`, `tipDiameter`, `pointAngle` of 90 degrees, `fluteLength`, `length`, positive integer `flutes` |
| `BondedPad` | `center` in part XY, `width`, `depth`, `height`, `reliefs` as rows of [X, Y, diameter, depth] in mm |
| `ProfiledPlateCycle` | `facing`, `drill`, `counterbore`, `breakthrough`, `support`, `profile`, optional `chamfer`, optional group of `boreDrill`, `boreFinish`, `boreAllowance` |
| `PlateCycle` | `facing`, `drill`, `counterbore`, `breakthrough`, `exitCenter`, `exitDiameter`, `exitDepth` |
| `ToolAssembly` | `cutter`, positive integer `slot`, `stickout`, `holderDiameter` |
| `MillingSetup` | `axis`, `origin`, `clearance`, `tools`, `roughing`, `finishing` |

Lengths use mm. Keep the flutes exposed and leave part of the shank inside the holder. The simple assembly model requires the holder diameter to be at least the cutter diameter. Slot numbers must be unique within each setup.

### Derive a milling pass

A pass publishes the mounted tool, two increments and two allowances. Its structural contract must match those five members exactly. You can rename or compose the contract. The shop can also contain unrelated structural values.

The fractions below are illustrative. `Roughing` supplies defaults. The finishing configuration inherits the axial fraction, changes the radial fraction and takes the remaining allowances to zero. The following excerpt assumes the shop's `Rougher` and `Finisher` assemblies.

```firmament
Concept MillPass {
    tool: ToolAssembly
    maxStepDown: Length
    maxStepOver: Length
    wallAllowance: Length
    floorAllowance: Length
}

Record PassSpec {
    axial: Float
    radial: Float
    wallAllowance: Length
    floorAllowance: Length
}
Static Roughing: PassSpec = PassSpec {
    axial: 0.5
    radial: 0.3
    wallAllowance: 0.2mm
    floorAllowance: 0.1mm
}
Static Finishing: PassSpec = Roughing with {
    radial: 0.1
    wallAllowance: 0mm
    floorAllowance: 0mm
}

Concept PositiveEngagement(axial: Float, radial: Float) => axial > 0.0 && radial > 0.0
Require ValidFinish => PositiveEngagement(Finishing.axial, Finishing.radial)

Template<Spec: PassSpec>
Concept Struct RoughPass: MillPass {
    Require ValidRoughing => PositiveEngagement(Spec.axial, Spec.radial)
    tool: Rougher
    maxStepDown: tool.cutter.diameter * Spec.axial
    maxStepOver: tool.cutter.diameter * Spec.radial
    wallAllowance: Spec.wallAllowance
    floorAllowance: Spec.floorAllowance
}
Concept Struct Bulk = RoughPass<Spec: Roughing>

Concept Struct Finish: MillPass {
    tool: Finisher
    maxStepDown: tool.cutter.diameter * Finishing.axial
    maxStepOver: tool.cutter.diameter * Finishing.radial
    wallAllowance: Finishing.wallAllowance
    floorAllowance: Finishing.floorAllowance
}
```

To try a different pass, derive a new specification and specialize the existing template. Add these declarations after the shop include and select `roughing: LightBulk` in the setup.

```firmament
Static Light: PassSpec = Roughing with { radial: 0.2 }
Concept Struct LightBulk = RoughPass<Spec: Light>
```

With the 6 mm cutter, the new radial increment is 1.2 mm. Changing the cutter on `Rougher` to `EM4` makes it 0.8 mm. The expression follows the assembly's actual cutter. A named reference such as `Rougher.cutter.length` follows the same links. Unknown members and circular dependencies fail binding.

Use `Require` for predicates on compile-time values, including record fields and template arguments. The compiler resolves mounted tool links later, when it checks milling expressions. For example, a requirement can use `EM6.diameter`. Use `tool.cutter.diameter` inside a pass calculation.

Step-down and step-over must be positive and no larger than flute length and diameter respectively. Both allowances must be nonnegative. The finishing policy must leave zero allowance. Each selected policy must use a mounted flat end mill from the setup. Actual cutting parameters require shop qualification.

## Review limits

- The compiler admits constant XY sections with line and circular boundaries along world +Z. The profiled cycle also supports isolated top-entry 90° countersinks on through holes. Other varying sections and unsupported orientations reject.
- Paths cover isolated axis-aligned rectangular pockets with four equal tangent corner radii and one circular or axis-aligned rectangular island in open rectangular stock. Rectangular islands use raster clearing. The outline must remain constant through the cut. The island strategy allows the cutter to overhang the blank.
- Each individual path assumes its top is exposed. The dependency check traces that assumption through overlapping sections. The review checks flute length and holder height conservatively. It assumes a ramp-capable cutter, open space outside the blank and unobstructed setup clearance. It does not qualify fixtures, entry loads, surface finish, feeds or tool changes.
- The basic plate cycle covers facing, drilling and counterboring from a flat top. The profiled cycle also permits exposed lower faces and a rough and finish bore. Every through cut needs clear space below the blank. Use **Inspection and shop notes** for bore tolerance and surface finish requirements. Complete coverage does not establish process capability.
- A drill match compares diameter only. The shadow calculation checks vertical rays. Neither establishes cutter reach, holder clearance, workholding or machine feasibility.
- The compiler compares the nominal removal volume with the reimported STEP. Downstream features such as the mount's perimeter chamfer are reported separately. A zero net difference cannot establish local agreement.
- `validate` builds the job in memory. `build` writes a directory. Use [dependency locks](inventory.md) to detect changes to the shop or imported part.

## Compare sourcing options

Use [the example sourcing library](../../../fixtures/Canonical/CNC/quoting.firmament) with
`QuoteRouting.Evaluate(library, profile, lots)` or the browser SDK's
`judgeQuotes(library, profile, lots)`. The library is self-contained Firmament.
Each named `QuotePolicy` instance can inherit values through an ordinary `with` update.

Supply comparable direct USD costs for **one complete lot** before margin or minimum,
positive whole delivery days and optional positive whole due days. Make requires
total shop minutes. Buy and Subcontract require an offer reference. Leave unavailable
prices null. The policy limits make time per lot with `maxMakeMinutes`,
gates rough geometry estimates with `allowGeometry`, and can block outsourced
machining through `allowSubcontract`. These limits do not schedule a batch.

JudgmentEngine ranks eligible routes by lowest direct USD plus delivery days times
`dayValueUsd`, the internal value of a day saved. Both numeric policy values
must be finite and nonnegative. Ties use ordinal route names. The result records
all checks and score inputs, the winner and the runner-up. An empty eligible set
returns a null winner. Supplier identity, equivalence, quoted terms and shop
availability require independent confirmation.

See also [Concepts](../reference/language/requirements.md) and [solids and features](../reference/language/solids-and-features.md).
