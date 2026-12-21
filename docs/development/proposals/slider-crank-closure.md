# Slider-crank closure in assemblies

Proposed design, 2026-12-16. Not implemented.

**Goal.** Let an assembly state that a crank, a rod and a slider form one closed
loop, so the rod angle and slider travel follow the crank declaratively. The
editable V8 then drops the rod and piston rest data its C# computes today, and
Motion clips drive the whole engine from one crank coordinate.

## Today

The pose evaluator (`AssemblyKinematics`) is a tree: every occurrence has at
most one driving joint, and a cycle is rejected with
`assembly-kinematic-loop-unsupported`. A slider-crank is a loop (case, crank,
rod, piston, back to the case through the bore), so the V8's cylinder unit seats
its rod and piston with `Interface<Fixed>` at coordinates from `CylinderRest`.
`Aetheris.Kernel.Core.Mechanisms.SliderCrank` already evaluates the exact
closure (not a sinusoid), including bank angle, crankpin phase and an offset
bore.

## Design: derived coordinates, the tree unchanged

Author the joints that exist physically, then one closure that ties them:

```firmament
// The crank turns in the case; the rod turns on its crankpin; the piston slides in its bore.
Interface<Revolute> Crank { a: Engine.Crankcase.Main; b: Engine.Crankshaft.Main; }
Interface<Revolute> RodOnPin { a: Engine.Crankshaft.Pin1; b: Cylinder.Rod.BigEnd; }
Interface<Prismatic> PistonInBore { a: Cylinder.Bore; b: Cylinder.Piston.Pin; }

Closure Loop: SliderCrank {
  crank: Crank
  rod: RodOnPin
  slider: PistonInBore
  wristPin: Cylinder.Rod.SmallEnd
}
```

- `crank` stays an independent coordinate: state and Motion tracks write it.
- `rod` and `slider` become **derived**: before posing, the evaluator computes
  their coordinates from the crank's with `SliderCrank`, then evaluates the tree
  exactly as today. No loop enters the dependency graph.
- Writing a derived coordinate from state or a Track is rejected:
  `assembly-closure-derived-write`. A coordinate derived by two closures is
  rejected: `assembly-closure-conflict`.
- Defaults follow: the compiled engineering configuration (STEP, USD, drawings)
  is the pose at the crank's default angle.

### Measured, not authored

The closure takes its numbers from the geometry it connects, so an edit to a
part moves the mechanism with it:

| Quantity | Source |
| --- | --- |
| crank radius r | distance from the crank axis to the crankpin axis |
| rod length L | distance between the rod's big-end and small-end axes |
| bank angle, bore offset | the slider's axis relative to the crank axis |
| crankpin phase | the crankpin's angle about the crank axis at crank 0 |

Admission requires parallel crank, crankpin, big-end and small-end axes, a bore
axis perpendicular to them, and `L > r + |offset|` so the loop closes at every
angle. Each failure has its own diagnostic naming the measured values.

### Checked, not assumed

At compile time the closure samples a full turn (360 steps) and checks that the
rod's small end and the slider's wrist pin coincide within 1e-9 mm. A residual
names the angle and the distance. The same check runs for every pose evaluated
at runtime and reports a diagnostic, never a silently wrong pose.

## The V8 after closure

- Crankshaft: one `Revolute` on the crankcase. Its angle is the only state.
- Each cylinder: `Revolute` rod on its crankpin, `Prismatic` piston in its bore
  and one `Closure`. `CylinderRest` loses `rodX`, `rodY`, `rodSin`, `rodCos` and
  `pistonY`, and the C# no longer computes them.
- Cams: `Revolute` driven by `input: Crankshaft.Main.angle / 2` (admitted today).
- Valves: `Prismatic` driven by `Keyframes<Angle,Length>` lift curves. Cosine
  keys at opening, half duration and closing reproduce the current sin² pulse
  exactly: `L(1 − cos(2πt/T))/2 = L·sin²(πt/T)`.
- Springs: their pitch still follows valve lift through rest data, because
  WireForm deformation is not admitted. That is the one remaining baked value,
  and the next proposal.
- The demo's `EngineMotion` adapter is replaced by compiler sampling
  (`asm motion`), and the browser consumes those samples.

## Acceptance

1. A single-cylinder witness fixture: closure admitted, compiled configuration
   at crank 0, `asm motion` sampled at 1° over 720° matches `SliderCrank` to
   1e-9 mm and 1e-9 rad.
2. Each admission rule rejects with its named diagnostic.
3. The V8 at crank 0 places every occurrence where the current rest data does,
   within 1e-9 mm. The existing 0–720° qualification sweep passes unchanged.
4. `CylinderRest` no longer has rod or piston fields, and the C# computes no
   poses.

## Milestones

1. Closure admission, derived coordinates and diagnostics, with the witness. Done
   (`reports/2026-12/slider-crank-closure-m1.md`).
2. V8 rods and pistons on closures. Done (`reports/2026-12/slider-crank-closure-m2.md`):
   acceptance 3 met; acceptance 4 met for rods and pistons, while the C# adapter still
   poses cams and valves and drives the browser until milestone 3.
3. V8 cams and valves on Motion and Keyframes. Done (`reports/2026-12/slider-crank-closure-m3.md`):
   acceptance 4 met; C# computes no rigid poses. The browser keeps its JavaScript
   evaluator, now qualified against compiler samples, and C# still compresses springs.
4. Spring deformation. Done (`reports/2026-12/slider-crank-closure-m4.md`), as a checked
   `Spring Name: Axial { winding; retainer }` relation beside Closure rather than the relations
   proposal's `Interface<AxialSpring>`: a spring has no degree of freedom or frame coincidence,
   so it stays out of placement. Pose-derived coil baking (exporting any pose as a real coil) is
   not implemented; STEP is the compiled configuration's coil.
