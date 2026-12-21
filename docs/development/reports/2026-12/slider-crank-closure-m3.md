# Slider-crank closure, milestone 3: V8 cams and valves on Motion

Milestone 3 of `docs/development/proposals/slider-crank-closure.md` moves the editable V8's cams and valves
onto compiler joints, Keyframes and its `Cycle` clip, and takes rigid posing out of C#.

## What changed

**Compiler**

- Joint `state:` gives a Revolute or Prismatic its coordinate in the compiled configuration, in deg or mm.
  - The frame coincidence is still the zero that motion is measured from.
  - It is accepted on typed joints, on Mates of typed families, in Pattern entries (carried into the
    realized Mate) and in reusable Subassemblies.
  - These reject with `assembly-joint-state-invalid`: a wrong unit, `Fixed`, a contract without endpoints,
    or a duplicate. On a closure-derived coordinate it rejects with `assembly-closure-derived-write`.
- The compiled configuration is posed whenever any joint is off zero, not only when closures exist.
  Posing is skipped once errors exist.
- Two joints driving one occurrence used to crash `Pose` with a duplicate-key exception. It now reports
  `assembly-kinematic-duplicate-child`. The crash was latent in the pre-closure `Evaluate`; `state:` made it
  reachable from ordinary compiles. The closure binder also returns early when there are graph errors.
- Diagnostics name Pattern-entry declarations by occurrence path (`Twin.Cylinders.A.Spare`) rather than
  `__Pattern_<hash>_Spare`.

**V8 fixture.** `bank.firmasm` gets the same changes for its four cylinders and one cam.

- Each camshaft turns on a datum `Interface<Revolute>` at its bank's cam `DatumFrame`.
  - `RightCam` and `LeftCam` replace the Fixed installs.
  - The `HalfSpeed` Keyframes map crank angle −720…0° to −360…0°.
- `CylinderHead` publishes `IntakeGuide` and `ExhaustGuide` frames pointing down the bore. Each valve
  publishes a matching `Guide` frame.
- `CylinderUnit`:
  - `Interface<Prismatic> IntakeLift` and `ExhaustLift` take `state: config.rest.intakeLift` and
    `exhaustLift`.
  - They are exposed as `Mate Intake` and `Mate Exhaust`.
  - Stem and retainer are placed on the valve and ride with it.
  - Six valve-train seats are gone.
- `Motion Cycle` gains the two cam tracks and 16 valve tracks.
  - The tracks share periodic `IntakeLift` and `ExhaustLift` Keyframes: Cosine keys at opening, peak and
    closing, with `value: d.valveLift`.
  - Each track's input is `-Crank.angle - <firing angle>`.
- The generator emits `d.valveLift`.

**C# adapter**

- `EngineMotion.Evaluate` keeps fixed parts and spring compression. Rigid kinds throw
  `engine-motion-compiler-owned`.
- The new `EngineMotion.Sample` reads every rigid pose from the compiled `Cycle` clip and adds spring
  compression.
- `ValidateSpringAlignment` checks springs against compiler stem poses.
- `Program`'s `samples.json` comes from `Sample`.
- The analytical slider-crank, cam and valve laws now live in the V8 test as its independent oracle.

## Evidence

- **Static pose.** All 193 V8 occurrences match the milestone-2 compile to 2.8e-14 mm. C3's intake and C8's
  exhaust compile open at their 9 mm rest lift.
- **`EngineTests.CompilerPosesEveryRigidPartAsTheAnalyticalAdapterDoes`** (Slow):
  - Rest pose against the 171-binding reference: within 1e-9.
  - `EngineMotion.Sample`, every 1° over 720°, against the analytical laws for the crank parts, 18 cam
    parts, 48 rod and piston parts and 48 valve-train parts. Measured worst: 2.0e-13 mm.
- **Demo generation** (`dotnet run --project demos/Aetheris.EditableV8`):
  - Stage A, stage B, stage C (bank), baseline and revised all generate. The revised engine's regenerated
    project compiles and samples through the compiler.
  - The spring-alignment sweep passes on compiler stems.
- **Browser parity.** `Verify-Browser.mjs` compares the browser's JavaScript evaluator with the
  compiler-produced samples. Baseline and revised: 27,360 values each, maximum 7.1e-14.
- **Tests.**
  - `AssemblyJointStateTests` (9): stated Prismatic and Revolute poses, motion measured from zero, each
    rejection, Pattern-entry state.
  - `AssemblyClosureTests`: a stated derived slider rejects.
- Lane: `affected --include-slow`, 22 projects, 0 failed (Firmament 4559/4559, EditableV8 5/5).

## Not done

- **Springs.** Compression is a deformation the compiler doesn't model. `EngineMotion` still applies it,
  and spring pitch and valve rest lift remain rest data. This is milestone 4 (separate proposal).
- **Browser.** It still plays its JavaScript copy of the motion laws, now checked against compiler samples
  instead of C#. Driving it from compiler output would mean shipping joint coordinates and the joint graph
  to the viewer; that is a viewer change, not a compiler one.

## Verdict

Success for milestone 3: C# computes no rigid poses, which meets proposal acceptance 4. The two items
above are open and stated.
