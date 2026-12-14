# CNC setup and stock removal review

Use `schema CNC` to check a milling job against an existing Firmament part. You can inspect material at each height, find regions hidden from above and replay compensated cutter paths for rounded pockets and circular islands. The review contains no machine commands.

## Try the bearing mount

Run these commands from the repository root with a CLI built from this checkout. Keep the [job](../../../fixtures/Canonical/CNC/bearing-mount.firmament), [shop library](../../../fixtures/Canonical/CNC/shop.firmament) and [part](../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) in their relative locations.

```sh
aetheris validate fixtures/Canonical/CNC/bearing-mount.firmament --json
aetheris build fixtures/Canonical/CNC/bearing-mount.firmament --output artifacts/local/cnc/mount
```

Open `review.html` in a browser. Select `mountA` to see the larger counterbore narrow to its shaft. The stock top is work Z zero. The counterbore opens at −18 mm and ends at −24.5 mm. Its shaft continues to −32 mm. The pocket floors are at −24 mm.

The same directory contains `job.json`. Its `removal` section uses part coordinates, with XY paths in millimetres, positive Y up and even-odd fill. Each setup has its own work-coordinate bands and holes. The bands describe simultaneous cross-sections of the target at different heights. They do not prescribe a cutting sequence.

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

Each `stock` entry gives the nominal floor and wall volumes remaining in that feature after one depth. For a checked fill the planner represents the cleared section as an extrusion, then subtracts it from the feature's removal volume using CIR. Wall finishing reduces the remaining sleeve. This model assumes ideal flat-end cuts and records stock at level boundaries.

Try setting `Bulk.floorAllowance` to `0mm` in a copy of the shop library. That asks the rougher to produce the final floor surface. When the floor is already open and the wall strip fits the finishing cutter, **Finish floor** uses a rest contour. The planner checks the CIR core and replays the earlier swept disks on the finishing grid. A point credited to a prior cut must pass both checks. Any positive floor allowance requires a floor raster. Keep the original allowance if the floor needs a separate finishing cut.

For an ordered replay, visit paths, stages and depth levels in array order. At a given zero-based `level`, play the `links` with `beforeChain` equal to the next chain index in order, then the chain at constant Z. Index `chains.length` is the final retract. `travelLength` adds the three-dimensional lengths of these links to the XY cutting length. Distance does not predict cycle time.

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

Concept Struct Billet: RectangularStock {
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

| Concept Struct type | Required fields |
| --- | --- |
| `FlatEndMill` | `diameter`, `fluteLength`, `length`, positive integer `flutes` |
| `Drill` | `diameter`, `fluteLength`, `length`, `pointAngle` in degrees |
| `ToolAssembly` | `cutter`, positive integer `slot`, `stickout`, `holderDiameter` |
| `MillingSetup` | `axis`, `origin`, `clearance`, `tools`, `roughing`, `finishing` |

Lengths use mm. Keep the flutes exposed and leave part of the shank inside the holder. The simple assembly model requires the holder diameter to be at least the cutter diameter. Slot numbers must be unique within each setup.

Declare a structural Concept for a milling policy and implement it with a Concept Struct. This fragment uses the mounted assembly named `Rougher` from the shop library.

```firmament
Concept MillPass {
    tool: ToolAssembly
    maxStepDown: Length
    maxStepOver: Length
    wallAllowance: Length
    floorAllowance: Length
}

Concept Struct Bulk: MillPass {
    tool: Rougher
    maxStepDown: tool.cutter.diameter * 0.5
    maxStepOver: tool.cutter.diameter * 0.3
    wallAllowance: 0.2mm
    floorAllowance: 0.1mm
}
```

The policy's own tool supplies `tool.cutter.diameter`, `tool.cutter.fluteLength` and `tool.stickout`. Changing the assembly's cutter updates dependent expressions. Step-down and step-over must be positive and no larger than flute length and diameter respectively. Both allowances must be nonnegative. The finishing policy must leave zero allowance. Each policy must use a mounted flat end mill from the setup. These examples illustrate binding only. Actual cutting parameters require shop qualification.

## Review limits

- The compiler admits constant XY sections with line and circular boundaries along world +Z. Unsupported orientations and varying sections such as countersinks reject.
- Paths cover isolated axis-aligned rectangular pockets with four equal tangent corner radii and a single circular island in open rectangular stock. The outline must remain constant through the cut. The island strategy allows the cutter to overhang the blank.
- Each feature assumes its top is exposed. The review checks flute length and holder height conservatively. It assumes a ramp-capable cutter, open space outside the blank and unobstructed setup clearance. It does not qualify fixtures, entry loads, surface finish, feeds or tool changes. Facing, outside profiling, drilling and chamfering are excluded.
- A drill match compares diameter only. The shadow calculation checks vertical rays. Neither establishes cutter reach, holder clearance, workholding or machine feasibility.
- The compiler compares the nominal removal volume with the reimported STEP. Downstream features such as the mount's perimeter chamfer are reported separately. A zero net difference cannot establish local agreement.
- `validate` builds the job in memory. `build` writes a directory. Use [dependency locks](inventory.md) to detect changes to the shop or imported part.

See also [Concepts](../reference/language/requirements.md) and [solids and features](../reference/language/solids-and-features.md).
