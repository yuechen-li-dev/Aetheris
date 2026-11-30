# M5 step 2: rib and boss rules in the Mold review

Date: 2026-11-29

## What changed

- **Compiler report.** A Compose with interior features now reports each one in
  `FirmamentStepExportResult.Interior` (`HollowInterior.Report`). Each entry has:
  - name, kind, root and tip levels, height, draft;
  - the frame;
  - the footprint loops as polylines;
  - **root thickness:** the diameter of the largest circle inside the footprint. For a rib that is its width; for a
    standoff, its wall between core and outside. The distance to the boundary is exact on lines, arcs and circles
    (ellipses and Béziers are sampled finely). The maximum is found by a coarse grid, then a pattern search to 1e-13
    mm, which lands on the ridge of a strip or a ring;
  - **tip thickness:** root − 2·height·tan(draft).
- **The review reads it.** `MoldFirmament` puts the report on `MoldIntent.Interior` (JSON-ignored; it comes with the
  part, not the Mold block). `MoldAnalysis.InteriorFaces` assigns a face to a feature when every mesh triangle of the
  face lies between the feature's root and tip, and on or inside its footprint to within 3 chords. Core holes are
  outside the footprint.
- **Rules**, each with its own code and the Severity(stage, soft) scale:
  - `mold-rib-too-thick`: rib root over `RibThicknessRatio` × nominal wall;
  - `mold-rib-too-tall`: rib height over `RibHeightRatio` (3) walls;
  - `mold-boss-wall-too-thick`: standoff wall over `BossWallRatio` × nominal wall. A standoff without a core is
    reported as solid.
- **Interior faces leave the wall rules.** They take `MinimumRibDraft` (0.5°; 0.25° in PA66, PA66_GF30 and POM)
  instead of the wall draft. They are left out of thin/thick walls and of `wall.minimum`, `wall.maximum` and
  `wall.nominal`. A rib at 0.6 t no longer drags the nominal wall down or reads as thin.
- **Policy.** `RibThicknessRatio` and `BossWallRatio` are 0.6 for ABS, PC, PC_ABS and PMMA, and 0.5 for PP, HDPE,
  PA66, PA66_GF30 and POM. All four rib fields can be overridden from a policy Static.
- **Measurements** `rib.ratio` and `boss.wallRatio` exist for `Require` when the part has ribs or standoffs.
- **Report:** `MoldReport.Interior` (`MoldInteriorEvidence`) lists each feature's sections, ratios, faces and problem.

## Evidence

- `fixtures/Canonical/Mold/ribbed-cover.firmament` was changed so it passes the rules: the rib is 1.2 mm and 6 mm
  tall, the standoff is 2.4/1.25 mm.
  - Rib: root 1.2 mm and tip 1.2 − 12·tan 0.5° to 1e-9; ratio 0.6; three walls.
  - Standoff: wall 1.15 mm, ratio 0.575.
  - Rib faces: 2 sides + tip. Standoff faces: outer and core cones in their slabs, + tip. All are −pull, at 0.5°
    exactly, draft satisfied.
  - Nominal wall is 2 mm. The only findings are sharp inside edges.
- `fixtures/Invalid/Mold/ribbed-cover-sinks.firmament` (Tooling): a 1.6 mm rib 10 mm tall and a solid 7 mm
  standoff. Three errors (rib too thick at 0.8, rib too tall at 5 walls, solid standoff), and no wall-thin/thick
  findings on interior faces.
- The same fixture in PP gives rib-too-thick (limit 1 mm) and boss-wall-too-thick.
- A policy Static with `RibThicknessRatio: 0.8` and `RibHeightRatio: 5` clears both rib findings and leaves the boss
  finding.
- The step-1 drafted volume test follows the fixture's new dimensions and still matches its closed forms within 1e-4.

## Limits

- Faces are found geometrically. A face of another feature lying wholly inside a footprint between root and tip
  would be taken as interior. None of the canonical parts has one.
- Rib spacing, gussets, root fillets and the screw-specific boss rules (core depth, OD to screw) are not checked.
- The ratios are to the measured nominal wall, not the declared `wallThickness`. On a constant-wall hollow they are
  the same.

## Verdict

Step 2 is in. Next: AutoRib on the Mold path (step 3).
