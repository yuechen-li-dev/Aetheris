# Slider-crank closure, milestone 2: V8 rods and pistons

Milestone 2 of `docs/development/proposals/slider-crank-closure.md` puts the editable V8's rods and pistons
on compiler closures.

## What changed

**Compiler**

- A Pattern entry may declare `Closure`. It is renamed and hoisted like the entry's Interfaces, so its
  fields resolve against that entry's own joints.
- Typed joints in Pattern entries are now realized.
  - Before: `Interface<Revolute> X { a; b }` inside an entry was hoisted whole, but Mates are bound only
    from the Assembly body, so the joint was silently dropped. Pattern `Interface<Fixed>` stacks were
    unaffected only because their Mates stay in the entry.
  - Now: the expander hoists the contract and leaves `Mate X: X { A; B }` in the entry.
- Pattern-entry declarations get public names.
  - The expander maps each private `__Pattern_<hash>_X` to its occurrence path, `Root.Pattern.Entry.X`.
  - Realized joints and closures take that path as their name; the private name stays a resolvable alias.
  - Motion state now reads `EditableV8.Cylinders.C1.RodOnPin`.
- The closure compile check sweeps once per crank, not once per closure. Eight loops on one crank were
  costing 2,880 full poses at compile.
- `CrankpinPhaseDegrees` is now measured from +Y toward +X, as SliderCrank and `BankDegrees` already
  were. It had been measured from +X. Nothing read it.

**V8 fixture** (`fixtures/Canonical/EditableV8`; the 4-cylinder `bank.firmasm` is changed the same way)

- The crank is `Interface<Revolute> Crank` on the crankcase, replacing the Fixed `InstallCrankshaft`.
- `PairedCrankpin` publishes rod pivots `RodA` and `RodB` at ∓8 mm: the generator's `bank * 8` stagger.
- `CylinderUnit`:
  - The crown slides on `Interface<Prismatic> PistonSlide` from the sleeve's `Mount` frame to a new
    `PistonCrown.Pin` frame. The slide is exposed as `Mate Slide`.
  - The skirt, lugs and wrist pin are placed on the crown's frame and ride with it.
  - The Layout's `Rod` and `PistonPin` axes are gone.
- The rod moved out of the unit into the Pattern entry, as `Cylinders.Cn.Rod`. It turns on the
  crankshaft, and a template may not leave an internal part unplaced.
- Each entry declares `RodOnPin`, the rod's `PinBoreFit` with the unit's exposed wrist pin, and
  `Closure Loop: SliderCrank`.
- `Motion Cycle` turns the crank 0 → −720°, the direction the playback adapter turns it.
- `CylinderRest` loses `rodX`, `rodY`, `rodSin`, `rodCos` and `pistonY`.
- `CylinderConfig` gains `rodPivot`.
- `EngineProject` stops generating those five fields, emits `rodPivot`, and maps the rod binding to its
  new path.

**Bore datum choice.** The loop keeps the branch nearest the slider's authored zero. A bore datum at the
crank axis would have picked the inverted root for the top-dead-centre cylinders: −101 mm instead of
+189 mm. The sleeve's `Mount` puts the zero between the two roots. The public guide now says so.

## Evidence

- **Closed pose.**
  - V8: all 193 occurrences match the pre-change compile to 4.3e-14 mm.
  - Bank: all 111 occurrences match theirs to 4.3e-14 mm.
  - Compared by path, with the rod mapped from `Cn.Cylinder.Rod` to `Cn.Rod`.
- **Compile time.** V8 9.2 s, against 10.1 s before.
- `EngineTests.ClosuresPoseEveryRodAndPistonAsTheAnalyticalAdapterDoes` (Slow):
  - All 171 bindings of `geometry-reference.expected.json` match within 1e-9.
  - `Cycle` sampled every 1° over 720° matches `EngineMotion.Evaluate` within 1e-9 for the 48 rod and
    piston-stack parts and the crank parts. Measured worst: 2.0e-13 mm.
- The existing V8 tests pass unchanged. That includes the 0–720° qualification sweep in
  `EngineMotion.Validate`.
- `AssemblyClosureTests`, new V-twin witness `slider-crank-vtwin.firmament`:
  - Pattern joints and closures are realized and named by path, with bank 0° and 90°.
  - Both banks match `SliderCrank` with their bank angle every 1° over 720°, within 1e-9 mm.
  - A derived write by public name is rejected.
- Lane: `affected --include-slow`, 22 projects, 0 failed (Firmament 4550/4550, EditableV8 5/5).

## Found, not fixed

In a Pattern-entry witness, naming the configuration Record `Cylinder` made the entry block parse as
something other than a statement block (`assembly-pattern-body-invalid`). That happened once the entry's
Closure had two or more fields; renaming the Record fixed it. `Cylinder` is also a built-in construct
name. Repro: `slider-crank-vtwin.firmament` with `Record Bank` renamed to `Record Cylinder`.

## Verdict

Success for milestone 2. Proposal acceptance 3 is met. Acceptance 4 is met for rods and pistons only:
`EngineMotion` still poses cams and valves and drives the browser. That is milestone 3, along with
Keyframes for valve lift and compiler samples for the browser.
