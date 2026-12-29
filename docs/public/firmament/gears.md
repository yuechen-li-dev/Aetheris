# Gear Standard Library

Firmament can build common gears from engineering parameters. Authors name the family and dimensions; the compiler owns tooth construction, radial ordering, closed BRep materialization, and deterministic AP242 export.

```firmament
Model Drive {
    Units: mm
    SpurGear DriveGear {
        Module: 2mm
        Teeth: 24
        PressureAngle: 20deg
        FaceWidth: 10mm
        BoreDiameter: 8mm
        Backlash: 0.15mm
        Phase: 0deg
    }
}
```

Use `SpurGear` for an external parallel-axis gear and `InternalSpurGear` for a ring. `BevelGear` is the bounded straight-bevel family; `MiterGear` is its equal-tooth 1:1 specialization. `RatchetGear` and `Pawl` describe one-way indexing geometry and are not involute gears. A pinion is a `BevelGear` or `SpurGear` in the smaller-tooth-count role; it is not a separate geometry type.

## Typed gear interfaces

`Interface<Gear>` binds two declared members without repeating a role schema:

```firmament
Model Pair {
    Units: mm
    SpurGear Driver { Module: 2mm Teeth: 24 PressureAngle: 20deg FaceWidth: 10mm BoreDiameter: 8mm }
    SpurGear Driven { Module: 2mm Teeth: 48 PressureAngle: 20deg FaceWidth: 10mm BoreDiameter: 12mm Phase: 3.75deg }
    Interface<Gear> Mesh { A: Driver B: Driven }
}
```

The interface checks family, module, pressure angle, and tooth-count constraints. Inspection reports compatibility, ideal ratio, rotation sign, and parallel-axis center distance. External meshes reverse direction; external/internal meshes retain direction. For bevel pairs, add `ShaftAngle`; pitch-cone angles must sum to it. A miter pair must contain equal tooth counts.

```firmament
Interface<Gear> RightAngle { A: Input B: Output ShaftAngle: 90deg }
```

Ratchet/pawl interfaces reuse the same typed form and add one-way metadata:

```firmament
Interface<Gear> Indexing {
    A: Wheel
    B: Stop
    AllowedDirection: Clockwise
    EngagementPhase: 2deg
}
```

This relationship is ideal geometry and kinematics. It is not a contact, dynamics, torque, wear, or stress solver. It also does not acquire a clutch state automatically: a permanent mesh still transmits reader return motion. See the [Difference Engine storage gate](difference-engine.md) for the corresponding reset counterexample.

## Gear ports in subassemblies

A gear does not stop being a Gear inside a Subassembly. Expose it without copying its parameters, then use ordinary `Interface<Gear>` in the parent:

```firmament
Expose { Gear Output = OutputGear; }

Interface<Gear> Transfer {
    A: RegisterA.Output;
    B: RegisterB.Input;
}
```

The endpoint holds a typed reference to the existing Gear AIR. Definition-level dimensions and phase remain Gear-owned; the Assembly occurrence supplies the world transform. Module, pressure angle, family, ratio, rotation sign, bevel closure, and ratchet rules still come from the one Gear evaluator. Assembly checks the placed axes and center distance, then evaluates spur gear clocking in the resolved tooth frames.

## Assert tooth engagement in an assembly

The [planetary example](../../../fixtures/Canonical/AssemblyInterfaces/planetary-engagement.firmament) uses a 24-tooth sun, three 18-tooth planets and a 60-tooth internal ring. Each planet is clocked by 10°, half of its 20° pitch. Each of the six interfaces requires centered engagement.

```firmament
Interface<Gear> SunEast {
    A: Planetary.East.Teeth;
    B: Planetary.Center;
    EngagementPhase: 0deg;
}
```

`Phase` rotates the teeth on one gear. In a placed spur pair, `EngagementPhase` asserts the **relative** offset from a tooth centered in a space, measured in degrees of A about its positive local axis, modulo one A tooth pitch. It never moves the gears. A nonzero target and the measured pose must both fit the available backlash. The allowed pitch-circle offset is half the sum of the two gears' `Backlash` values, with 0.000001 mm numerical slack. The target comparison allows 0.00001°.

Try changing the example's satellite phase from 10° to 0°. `asm inspect --json` reports `firmament-gear-engagement-mismatch` for every mesh, and STEP export fails. The correction applies to A while holding B fixed. A shared definition affects every occurrence, so recheck all meshes after an edit.

Read `gearResult.engagement` separately from `compatibilityStatus`. Without an explicit assertion a bad pose produces a warning and the original ratio remains available. This check covers parallel-axis external and external/internal spur gears with coincident axial starts. It checks pitch-circle indexing, not continuous tooth contact or clearance elsewhere on the profiles. Unplaced model pairs have no occurrence pose to test. Ratchet/pawl indexing keeps its separate meaning above.

## Drive a planetary assembly

The [4:1 reduction](../../../fixtures/Canonical/AssemblyInterfaces/planetary-drive.firmament)
uses two 20-tooth planets, a 20-tooth sun and a 60-tooth ring. Its root assembly
declares the moving members after the gear interfaces.

```firmament
Coupling Drive: Planetary {
    sun: Input
    ring: FixedRing
    carrier: Arm
    fixed: Ring
}
```

Use occurrence paths, including subassembly names for nested parts. Each planet
needs an aligned `EngagementPhase` with both the sun and the ring. The compiler
finds the planets from those pairs. Keep the sun and ring coaxial, with all
gear axes pointing in the same direction. Attach pins to the carrier's frames.

Drive `Drive.Sun.angle` in a [Motion](../reference/language/assemblies-and-motion.md#shared-datums-and-articulated-motion).
`Drive.Carrier.angle` and the numbered `Drive.Planet1.angle` coordinates are
derived. For sun, ring and planet tooth counts S, R and P, the carrier turns
S / (S + R) times the sun travel. Each planet turns −R / P times the carrier
travel **relative to the carrier**. Add the carrier angle for the planet's
orientation in the assembly.

```sh
aetheris asm motion fixtures/Canonical/AssemblyInterfaces/planetary-drive.firmament --clip Turn --time 1 --json
```

At one second, expect 360° at the sun, 90° at the arm and −270° at each
spindle. Angles retain whole turns. Use `--endpoint` to inspect the end of
a loop before it wraps. A loop must return every occurrence to its starting
orientation, including the planets. Use `repeat: Once` for shorter strokes.

This supports one simple fixed-ring spur stage without other movable joints,
springs or closures. It models ideal motion. Tooth forces, backlash take-up
and collision response are outside the solver.

## Check a removal sequence

On a rigid assembly, name the part to leave on the bench. The compiler finds
an order and a direction for each remaining part. For example, the Helios
planetary gearset can leave the carrier fixed and withdraw the east pin first.

```firmament
Assert AssemblyPlan Service {
    base: Spider
    Remove FirstPin { part: East.Pin; direction: +Z }
}
```

Use occurrence paths relative to the root or fully qualified. Each optional
`Remove` fixes one more step at the beginning of disassembly, in source order
unless you permit reordering with `order: Flexible`. Use
[gravity and required parts](tool-access.md#check-what-stays-supported)
to check what must stay in place.
Leave out every `Remove` to let the planner choose the whole sequence. Switching
the first pull to `-Z` drives the head into the wheel. The diagnostic names
the wheel and suggests a clear direction when one exists.

Use `AssemblyPlan` alone to keep a blocked or unresolved assembly open for
inspection. `Assert AssemblyPlan` makes either result a build error. One plan
is allowed per root. The assembly display JSON includes `removalPlan`, with
the base, status, obstruction witnesses and world-space offsets in mm.
Read the steps backwards for installation. The offsets are measured from the
original assembled pose. They leave room for previously withdrawn parts.

The check covers independent rigid parts moving one at a time along world
`+X`, `-X`, `+Y`, `-Y`, `+Z` or `-Z` from the rest pose. It uses projected
triangle intersections over the entire pull, with a numerical threshold of
1e-8 mm. Nominal sliding contact is allowed. Results depend on tessellation.
For a specific fastener, add a [socket or box wrench check](tool-access.md)
to its removal step. Straight pulls alone do not establish fits, tool access, gravity support, fastener release,
rotating paths or the feasibility of moving a whole subassembly together.
Open meshes, a spent comparison budget, or more than 48 parts or 180,000
instanced triangles give an unresolved result.

## Parameters and boundaries

| Family | Status | Required | Optional | Boundary |
|---|---|---|---|---|
| `SpurGear` | Supported | `Module`, `Teeth`, `PressureAngle`, `FaceWidth` | `BoreDiameter`, `Backlash`, `Phase` | Standard full-depth external involute; tooth counts below 17 rejected |
| `InternalSpurGear` | Supported | `Module`, `Teeth`, `PressureAngle`, `FaceWidth`, `OutsideDiameter` | `Backlash`, `Phase` | Reversed internal involute flanks and ring stock |
| `BevelGear` | Bounded | `Module`, `Teeth`, `PressureAngle`, `FaceWidth`, `PitchConeAngle` | `BoreDiameter`, `Phase` | Straight bevel only; pitch-cone ruled tooth loft |
| `MiterGear` | Bounded | `Module`, `Teeth`, `PressureAngle`, `FaceWidth` | `PitchConeAngle`, `BoreDiameter`, `Phase` | Equal-pair bevel specialization, normally 45-degree cones |
| `RatchetGear` | Bounded | `Teeth`, `OutsideDiameter`, `FaceWidth` | `BoreDiameter`, `DriveFaceAngle`, `Phase` | At least 8 asymmetric radial teeth |
| `Pawl` | Bounded | `Width`, `Length`, `Thickness`, `PivotDiameter`, `NoseLength` | `EngagementAngle` | Prismatic companion with axial pivot bore |

All lengths are millimetres. Pressure angles from 14 through 30 degrees are admitted. `BoreDiameter: 0mm` intentionally creates a solid member. A positive bore must leave root structure. `Backlash` is a linear reduction of circular tooth thickness at the pitch circle, divided symmetrically between the two flanks; it is not a scale factor.

Gear AIR always carries an explicit axis. Omitted source uses `[0,0,1]`; The current implementation also accepts `Axis: [0,0,1]` explicitly and rejects other frames until frame-aware gear placement is qualified.

`HubDiameter` and `HubLength` are reserved but fail with `firmament-gear-hub-geometry-not-qualified` for now. This prevents product-specific hub intent from being discarded. Keyways, set screws, profile shift, custom root fillets, helical/worm/spiral-bevel/hypoid gears, contact, and manufacturing quality classes are deferred.

## Inspect and build

```powershell
aetheris validate fixtures/Canonical/Gears/spur-basic.firmament --json
aetheris inspect fixtures/Canonical/GearInterfaces/spur-pair.firmament --json
aetheris build fixtures/Canonical/Gears/spur-basic.firmament --out artifacts/local/spur.step --json
aetheris asm inspect fixtures/Canonical/AssemblyInterfaces/exposed-gear-port.firmament --json
aetheris asm export-glb fixtures/Canonical/AssemblyInterfaces/planetary-engagement.firmament artifacts/local/planetary.glb --json
```

The planetary example exports separate wheels with three instances of the same satellite. The assembly viewer and GLB share the same mesh. The tooth flanks meet the end faces along shared samples, and the inside of the ring is visible with ordinary back-face culling. Use STEP for exact geometry.

`inspect` reports the authored and derived diameters, axis, phase, backlash, stable `Tooth0` through `ToothN-1` identities, and interface results. `build` adds topology and surface counts, involute approximation error, manifold STEP re-import evidence, and a SHA-256 digest. A build emits one gear body; use the typed interfaces as assembly/placement authority for trains rather than treating a multi-gear source as one fused solid.

See the compact executable examples in [`fixtures/Canonical/Gears`](../../../fixtures/Canonical/Gears) and [`fixtures/Canonical/GearInterfaces`](../../../fixtures/Canonical/GearInterfaces).
