# CNC setup and stock removal review

Use `schema CNC` to check a milling job against an existing Firmament part. You can inspect the remaining material at each height, find regions hidden from above, and review the mounted tools and pass settings in work coordinates. The output is a planning review. It contains no toolpaths or machine commands.

## Try the bearing mount

Run these commands from the repository root with a CLI built from this checkout. Keep the [job](../../../fixtures/Canonical/CNC/bearing-mount.firmament), [shop library](../../../fixtures/Canonical/CNC/shop.firmament) and [part](../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) in their relative locations.

```sh
aetheris validate fixtures/Canonical/CNC/bearing-mount.firmament --json
aetheris build fixtures/Canonical/CNC/bearing-mount.firmament --output artifacts/local/cnc/mount
```

Open `review.html` in a browser. Select `mountA` to see the larger counterbore narrow to its shaft. The stock top is work Z zero. The counterbore opens at −18 mm and ends at −24.5 mm. Its shaft continues to −32 mm. The pocket floors are at −24 mm.

The same directory contains `job.json`. Its `removal` section uses part coordinates, with XY paths in millimetres, positive Y up and even-odd fill. Each setup has its own work-coordinate bands and holes. The bands describe simultaneous cross-sections of the target at different heights. They do not prescribe a cutting sequence.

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
- A drill match compares diameter only. The shadow calculation checks vertical rays. Neither establishes cutter reach, holder clearance, workholding or machine feasibility.
- The compiler compares the nominal removal volume with the reimported STEP. Downstream features such as the mount's perimeter chamfer are reported separately. A zero net difference cannot establish local agreement.
- `validate` builds the job in memory. `build` writes a directory. Use [dependency locks](inventory.md) to detect changes to the shop or imported part.

See also [Concepts](../reference/language/requirements.md) and [solids and features](../reference/language/solids-and-features.md).
