# Slider-crank closure, milestone 1

Milestone 1 of `docs/development/proposals/slider-crank-closure.md` covers closure admission, derived
coordinates and diagnostics, with a single-cylinder witness.

## What changed

- **Syntax.** `Closure <Name>: SliderCrank { crank; rod; slider; wristPin }` on the root Assembly.
  - Bound by `AssemblyClosureAuthoring`, giving `AssemblyIr.Closures`.
  - Admission measures r, L, bore offset, bank and crankpin phase from the zero-pose frames.
  - It rejects:
    - non-parallel axes, a non-perpendicular bore, an out-of-plane wrist, or `L ≤ r + |offset|`;
    - bad topology, unresolved or wrong-family joints, a wrist pin not on the rod, conflicts between closures.
  - The branch is the root nearest the slider's authored state.
- **Evaluation** (`AssemblyKinematics.Evaluate`) is a two-pass pose. Pass 1 poses the independent
  coordinates. Each closure is then solved by line–circle intersection, and pass 2 poses with the derived
  values. No iterative solver.
  - The residual (wrist pin to slider pin) is checked on every pose, ≤ 1e-9 mm, giving `assembly-closure-residual`.
  - Writes to derived coordinates reject (`-derived-write`) through state and through Track targets.
  - Track inputs that read a derived coordinate reject (`-derived-read`).
  - The rod angle winds against the crank, so the coordinate is continuous (no 360° jumps).
- **Compiled configuration.** This is the closed pose at the crank default.
  - Derived joints carry their solved `DefaultState`.
  - `ValidateResiduals` measures a displaced joint's mate after that joint's own motion. Before this
    change, any compiled joint state other than zero failed its FrameCoincident mate.
- **Motion clips.** The default state no longer seeds derived joints.

## Evidence

- Witness: `fixtures/Canonical/AssemblyInterfaces/slider-crank-closure.firmament` (r = 44, L = 145, bore +Y).
  - `asm inspect` succeeds.
  - `asm motion --clip Turn` at 90° gives slider travel −61.8371 = √(145² − 44²) − 200, and rod −107.665°.
- `AssemblyClosureTests` (14):
  - 0–720° at 1° through `AssemblyMotion.Evaluate`. Crankpin, wrist pin, piston position and rod angle
    all match `SliderCrank(44,145)` within 1e-9 mm and 1e-9 rad. The rod coordinate is continuous.
  - Ten admission and authoring rejections, each asserting its named diagnostic, plus the derived read and
    the evaluation-state write.
- Lane: `affected --include-slow`, 22 projects. One failure: `IncrementalCompilationTests.PlanetaryEditRebuildsOnlyTheChangedGearAndRecoversAfterBadEngagement`. Its fixture has no closure, and every changed path is inert without one. Rerun alone: passed 14/14; the Assembly suite passed 507/507. Same planetary flake as seen under concurrent load earlier this month.

## Verdict

Milestone 1 is a success for root-level closures. What it does not cover:

- Closures inside a reusable Subassembly (the V8's `CylinderUnit`): milestone 2.
- Moving the V8 adapter onto closures and clips: milestone 3.
- General loop closure (four-bar and others), interference over motion, velocity and acceleration outputs.
