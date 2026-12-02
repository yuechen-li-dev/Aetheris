# Mold tooling suggestions

`Mold.suggest` requests gate placement, an ejector layout, or a planar parting suggestion. JudgmentEngine ranks eligible candidates. The report retains each candidate's measurements and rejections, including comparisons with authored tooling. CLI builds emit deterministic declaration sidecars. Authoring those declarations is a separate step, so suggestions do not change checks, inserts, or STEP output.

## Evidence

- Drafted hollow cover. All three suggestions are proposed when the tooling is omitted. Two CLI builds produce identical sidecars. Copying them into the source produces one gate, two valid and separated pins, and a parting line on the declared plane. The resulting STEP opens through CLI inspection.
- Drafted electronics enclosure and rib–standoff junction. Both produce gate and ejector alternatives and retain the authored parting plane. Requesting suggestions produces byte-identical STEP to the regular build.
- Gated plate. The selected gate reduces sampled maximum flow length from 130.4 mm to 79.0 mm. The selected and declared layouts each retain the same cosmetic knit count. A two-gate variant measures the voxel share of each gate and retains the second gate in the alternatives.
- Round rod. A perpendicular pull finds the plane through the axis. Authoring the proposal enables the existing splitter to build core and cavity. An oblique pull produces a silhouette spanning 20 mm in pull height and refuses planar parting.
- Cosmetic cover. The gate and ejector requests retain the rejection reasons and emit no placements.

Run the comparison with `aetheris build <source> --out artifacts/local/<name>.step --json`. The JSON points to the report and sidecars. The CLI routing test builds twice, compares sidecar bytes, and rebuilds with the proposed declarations. The Mold suggestion tests exercise the canonical cover, enclosure, plate, and rod.

Gate and ejector search is bounded and uses sampled clearance and fill. Stepped or contoured parting remains unsupported. A request can also return unavailable when a part's silhouette does not determine a plane.

The full Release lane passed 7,191 tests across 20 projects, with 9 skipped.
