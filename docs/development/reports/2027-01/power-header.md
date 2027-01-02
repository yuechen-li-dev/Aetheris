# Power header: a part designed against the mold review

**Purpose.** Design a small connector housing for molding, with our own checks as the reviewer, and fix what the work exposed.

**Result.** `fixtures/Canonical/PowerHeader` passes at the Tooling stage with no findings and no side actions. The inserts and
the part add up to the block. Sizes with 4 and 6 columns and a 4.2 mm pitch pass too. Open CASCADE finds all 11 solids and both inserts valid.

**What the review caught in the design.** Bosses with 0.55 mm walls, and a 0.05 mm ledge beside the pegs.

**What the design caught in Aetheris, now fixed.**

- An `Add` inside a `Remove` vanished without a word. It warns (`compose-add-lost`).
- A recipe could not return an `Add` or `Remove`, could not repeat over points with an outline of its own, and lost the Model's Statics on export.
- `-name` was refused in a Static.
- The underside of an addition that stands out from a wall belonged to no operation, so `where: Latch meets Shell` left that edge sharp.
- The corner of a round was meshed by its angle read as millimetres: 130,000 triangles for 0.15 mm, 8.4 million for the part. It is meshed by its edges: 182,000 for the part.
- The mold review called tangent rounds sharp corners, called outside edges inside corners, and called rounded tips thin walls.
- The fill sampling stopped on a microscopic triangle.
- An assembly could not include a part whose file has a Mold.

**Open.**

- A size across drafted walls, and the location of an `Add` or `Remove`, cannot be dimensioned.
- `Pressed` is checked for round in round only. The square pin is declared `Fused`.
- A file that only includes a drafted part with edge finishes does not build: it takes the older path.
- A Static named `x` or `y` is substituted into `DatumFrame` axes.
- The inserts take no shrinkage.
