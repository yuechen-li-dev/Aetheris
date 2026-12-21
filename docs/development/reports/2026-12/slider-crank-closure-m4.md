# Slider-crank closure, milestone 4: V8 valve springs

Milestone 4 of `docs/development/proposals/slider-crank-closure.md` compresses the editable V8's valve
springs in the compiler. The motion work it belongs to is now closed.

## Decisions (with the user)

- **Scope: checked and compiler-owned.**
  - The spring's coil height is a Firmament expression of its valve's rest lift.
  - A relation checks the coil against its gap at the compiled configuration, and reports the compression
    at every other pose.
  - Not done: pose-derived coil baking, which would re-specialize geometry after kinematics. STEP stays the
    compiled configuration's real coil.
- **Syntax: `Spring Name: Axial { winding; retainer }`**, beside `Closure`, instead of the relations
  proposal's `Interface<AxialSpring>`. A spring has no degree of freedom and no frame coincidence, so it
  stays out of placement.

## What changed

**Compiler**

- **`Winding` measures.** A WireForm `Winding` publishes `Height` (turns × pitch), `Pitch` and
  `WireDiameter` next to `Axis`, `Frame` and `ClearDiameter`. They come from the same coil AIR that builds
  the geometry.
- **The `Spring` relation** (`AssemblySpring.cs`):
  - Allowed in the root Assembly and Pattern entries, hoisted and named like closures.
  - Binding resolves the coil and retainer ports through exposed aliases. At the compiled configuration it
    requires the retainer face to be square to the winding axis, on it, and at the coil height plus half
    a wire from the winding origin. Failures: `assembly-spring-misaligned` / `-unseated`, with measured
    values.
  - It also rejects `-kind-unsupported`, `-field-missing`, `-winding-unresolved` / `-invalid`,
    `-retainer-invalid` and `-conflict`.
- **Compression at each pose.**
  - `AssemblyKinematics.Evaluate` returns `Deformations`: per spring, a scale (gap less half a wire, over
    the compiled height) and a non-rigid row-major display matrix about the winding origin.
  - The occurrence's placement never changes, and `Transform3D` refuses the affine matrix, so deformation
    cannot leak into placement.
  - Below solid height (turns × wire diameter) the pose rejects with `assembly-spring-coil-bind`.
- **CLI.** `asm motion --json` gains `deformations`.

**V8** (engine and bank)

- `ValveSpring` takes `height:` (Helix `height:`, pitch derived).
- `CylinderUnit`:
  - The spring height is `d.springFreeHeight - config.rest.intakeLift` (and the exhaust equivalent).
  - The unit exposes each coil and its retainer cap.
- `SpringRetainer` publishes its underside `Seat`.
- Each Pattern entry declares `Spring IntakeCoil` and `Spring ExhaustCoil`.
- `CylinderRest` drops `intakePitch` and `exhaustPitch`. The valve rest lift is now its only motion
  state.
- The generator emits `d.springFreeHeight`.
- `EngineMotion.Evaluate` is deleted. `EngineMotion.Sample` takes every pose and deformation from the
  compiled `Cycle` clip.
- C# keeps bindings, the analytical clearance sweep (`Validate`) and the spring-alignment check. It
  computes no poses.

## Evidence

- **Static pose.** Every V8 occurrence is identical to the milestone-3 compile, with 0 difference. All 16
  springs seat exactly. The display mesh triangle count is unchanged: 61,796 baseline, 61,752 revised.
- **`EngineTests.CompilerPosesEveryPartAsTheAnalyticalLawsDo`** (Slow): every 1° over 720°, against the
  analytical laws, for:
  - crank and cam parts;
  - 48 rod and piston parts;
  - 48 valve-train parts;
  - 16 compressed springs.

  Measured worst: 2.0e-13 mm.
- **Demo generation.** All variants generate. The spring-alignment sweep passes on compiler-deformed springs:
  11,536 samples, axis distance 2.1e-14 mm, seat drift 0.
- **Browser parity.** The JavaScript evaluator matches compiler samples: 27,360 values per engine, maximum
  7.1e-14.
- **`AssemblySpringTests`** (11), on the `axial-spring.firmament` witness (a coil under a plunger on a
  Prismatic):
  - Admission from the published winding.
  - A 201-step sweep: seat fixed, free end half a wire below the plunger face, rigid placement unchanged.
  - Eight rejections, and coil bind under a 25 mm stroke.
- Lane: `affected --include-slow`, 22 projects, 0 failed (Firmament 4571/4571, EditableV8 5/5).

## Limits

- **Free length isn't published**, so a retainer that moves away from the coil is reported as extension,
  not as lost contact.
- **No force, stress, contact or dynamics model.**
- **Spring definition identity** now reads `<height: 36mm - 9mm>` instead of `<pitch: 4.5mm>`. Template
  identities key on argument text, not value. Sharing is unaffected here, but two spellings of the same
  height would not share.
- **The browser** still plays its own JavaScript copy, checked against compiler samples.

## Verdict

Success. The V8's crank, rods, pistons, cams, valves and springs are all posed by the compiler from one
Motion clip, and C# computes no poses. Motion is closed.
