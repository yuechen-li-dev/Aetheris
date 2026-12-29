# Linear-elastic FEA

Declare an `Analysis LinearElastic` beside a part: its material, what holds it and what loads it. `aetheris fea` solves it and prints the largest von Mises stress with an estimate of its error.

```powershell
aetheris fea fixtures/Canonical/FEA/hole-plate-tension.firmament
```

```text
Starting grid 22 x 11 x 1, chosen from the shape. Quadratic cells, refined where the stress is least resolved.
...
Tension: ... max von Mises=30954245 Pa (estimated error 0.5%); converged
```

For the tones a part rings at, see [Tones of a part](vibration.md).

You do not mesh the part. A regular grid is laid over it, cells that the surface cuts are integrated over their occupied part, and the grid is refined where the stress needs it. The peak is reported as `converged` or `unresolved`.

### How close it gets

These shapes have known answers. They are part of the test suite, each from two starting grids.

| Fixture | Known peak, von Mises | `aetheris fea` | Estimated error |
| --- | --- | --- | --- |
| [Plate with a hole](../../../fixtures/Canonical/FEA/hole-plate-tension.firmament) | 30.98 MPa (fitted fine mesh) | 30.95 | 0.5% |
| [Tube under pressure](../../../fixtures/Canonical/FEA/Textbook/pressurised-tube.firmament) | 116.67 MPa (Lamé) | 116.82 | 0.8% |
| [Curved bar](../../../fixtures/Canonical/FEA/Textbook/curved-bar.firmament) | 64.41 MPa (Golovin) | 64.65 | 0.9% |
| [Twisted shaft](../../../fixtures/Canonical/FEA/Textbook/twisted-shaft.firmament) | 110.27 MPa (Coulomb) | 110.36 | 0.5% |

The [bent rod](../../../fixtures/Canonical/FEA/Textbook/bent-rod.firmament) and the [cantilever](../../../fixtures/Canonical/FEA/cantilever.firmament) agree with beam theory at half length to 1%, and at the end to 1.5%.

The estimate is not a bound. Over 37 combinations of these four shapes and starting grids the error was at most 2.5%, and within the estimate each time.

Two parts were measured in a laboratory. Both are in the test suite.

| Fixture | Measured | `aetheris fea` |
| --- | --- | --- |
| [Plate on four point supports](../../../fixtures/Canonical/FEA/Measured/point-supported-plate.firmament), deflection under the load, dial gauges | 0.0373 in | 0.0373 in |
| The same plate, six other gauges | | within 0.001 in |
| [Plate pulled by a pin](../../../fixtures/Canonical/FEA/Measured/pin-loaded-plate.firmament), largest shear on the tear-out line, photoelastic | 0.50 of the mean bearing stress | 0.47 |
| The same plate, stress at the side of the hole | 1.20 | 1.40 |

The second plate shows the limit of `Bearing`. It assumes how the pin presses on the bore. A real pin has friction and presses more evenly, so near the bore expect 10 to 20% and not 2%.

### Which solids

Any part with one solid body whose build succeeds: extrusions, revolves, cylinders, drilled and finished stock, or an imported STEP body (`inlineSTEP`). Boxes and plates with through openings are read directly. Every other solid is built and read from its exact surfaces. A part with several bodies is refused. For several parts, see [Assemblies](#assemblies).

The analysis uses the part's own coordinates, except that a `Box` or a rectangular `Compose` starts at the origin.

### Near a rigid support

Where a `Fixed` face meets a free one, the elastic stress has no finite value: every finer grid reports more. The peak therefore leaves out one starting cell around faces that are held sideways, and a line of the output names the larger stress there. A face held only along its own normal, as on a symmetry plane, has no such edge.

A sharp inner corner has no finite stress either. The study says so and stays `unresolved`. Round the corner in the model, or read the stress a short distance away.

### Narrow supports

A part should be able to tilt on a small support, such as the end of a rod. Inside one large cell it cannot, and the part is solved too stiff. A study therefore first splits the cells at each support until they are no wider than the support. A solve on one grid cannot, and neither can a study without room for enough cells. Then the result carries the warning `fea-support-unresolved`, which names the support and the cell size it needs. A wall held over its whole end is clamped in truth and is left alone.

### Cells and single grids

A study uses twenty-node quadratic cells and picks its own starting grid. `Lattice` in the source sets the grid of a single solve, not of the study.

| Option | Effect |
| --- | --- |
| `--lattice 24,12,2` | Start from this grid |
| `--uniform` | Solve one grid once, with no error estimate. Uses `Lattice` from the source. Also writes the Abaqus deck |
| `--cells linear` | Eight-node cells, for comparison. One grid unless `--adapt` is given |

A linear cell holds nearly constant stress, so its peaks read low: 22.1 MPa for the plate on 40 × 20 × 2 cells. `--qualify`, `--rotate` and `--auto-mode` still use linear cells on uniform grids unless `--cells quadratic` is given. Shell and plate modes have their own elements.

### How it works

A linear cell is a trilinear hexahedron with nine internal incompatible modes, condensed out of the global system. Without them it could not bend without spurious shear. `MechanicsSolveOptions.IncompatibleModes = false` restores the plain cell.

A cell the surface cuts is integrated with a rule fitted to the moments of its occupied part: 27 points for linear cells and 125 for quadratic ones. The moments come from bisection toward the surface. Where the surface crosses a small box as one nearly flat sheet, the box is clipped to a plane, with a quadratic correction when the surface curves. A flat cut is placed to about a millionth of a cell, so a body at any orientation to the grid carries uniform stress almost exactly.

A slit can be narrower than a cell. Where a quadratic cell holds both sides of one, each side gets shape functions of its own, and two cells share the nodes of a face only where material continues through it, so the slit can open however thin it is. A hole or a rounded slot does not count as a slit where the material meets again just past the cell. A linear cell cannot do this: it solves the slit as solid, and the result carries the warning `fea-gap-closed`.

A solid other than a box is read by which side of each nearby surface a point is on. The winding number of its fine mesh settles which combinations of sides are material.

In quadratic cells stress is read from the cells and averaged where they meet. Around cut cells a quadratic is fitted to the stress inside the material instead, because nodes there can lie outside it. In linear cells stress is a least-squares fit over the cells around each node. `RecoveredPeakStress` is the largest value of this field over points of the material, and `maximumDisplacementMeters` the largest displacement of one.

The solver factors the constrained system directly (sparse Cholesky, ordered by planes through the grid) and falls back to Jacobi-preconditioned CG when the factor would be too large or the system is not positive definite; `SolverConvergence.Method` records which ran.

Helios can run the solid and layered examples locally. From Design choose **FEA**, select the study and choose **Run analysis**. The web SDK exposes `draftFea(source)` for an editable copy and `solveFea(source)` for the same refinement study with fewer unknowns than the CLI allows. It returns the peak with its estimated error, nodal motion in mm and recovered stress in MPa. Its contour view draws boxes and plates with through openings. Use the CLI for other solids, STEP, qualification and shell studies.

Run the aluminum cantilever example with

```powershell
aetheris fea fixtures/Canonical/FEA/cantilever.firmament --out-dir artifacts/local/cantilever --json
```

The complete canonical shape is:

```firmament
Model CantileverWitness {
    units: mm
    Box Beam { size: [120mm, 20mm, 20mm] }

    Analysis LinearElastic Cantilever {
        body: Beam
        material: Standard.Materials.Aluminum.6061_T6
        Fixed Root {
            region: Beam.face(-X)
            components: [X, Y, Z]
        }
        Force Tip {
            region: Beam.face(+X)
            vector: [0N, -100N, 0N]
        }
        results: [Displacement, Strain, Stress, ReactionForce]
        lattice: [12, 2, 2]
    }
}
```

`Force`'s `Vector` is the total resultant distributed across the selected boundary, not a force per node. Native FEA consumes ordinary Model geometry such as `Box Beam { Size: [...] }`; it does not require a separate `solid` declaration dialect. The solver uses a cut-cell/vector-lattice formulation over the occupied body; it is not a conventional user-authored finite-element mesh. The fixture's simple cantilever provides a physically interpretable sanity witness, but it does not imply general solver qualification for nonlinear, anisotropic, plastic, contact, thermal, or dynamic physics.

The A36 witness [`material-resolved-cantilever.firmament`](../../../fixtures/Canonical/FEA/material-resolved-cantilever.firmament) is a 100 × 30 × 15 mm beam under a 500 N tip load. With `--uniform --cells linear` its `Lattice: [16, 2, 2]` reports `25.06 µm`; Euler–Bernoulli beam theory with the catalog's 200 GPa modulus predicts about `24.7 µm` along the axis.

Native selectors preserve the body identifier: the example uses `Beam.face(-X)` and `Beam.face(+X)`. Imported selectors use AP242 identity such as `body.face(#170)` after bounded inline import. [`inline-step-cantilever.firmament`](../../../fixtures/Canonical/FEA/inline-step-cantilever.firmament) is a supported imported example. A body whose inside cannot be told from its outside fails with `firmament-analysis-inline-step-containment-unsupported`.

## Assemblies

Put the `Analysis` inside the `Assembly`. The product already states [which surfaces meet and how](../reference/language/assemblies-and-motion.md#contacts); the Analysis states what each kind of contact is taken to do. The product builds and exports as before.

```firmament
Assembly LoadedPost {
    ...
    Interface<Contact> Bolted { a: Floor.Top; b: Base.Bottom; kind: Seated }
    Interface<Contact> PadWeld { a: Base; b: Pad; kind: Fused }
    Interface<Contact> Grip { a: Base.Bore; b: Post.Shank; kind: Pressed; interference: 0mm..0.02mm }

    Analysis LinearElastic SidePush {
        bodies: [Base, Pad, Post]
        boundary: { Rigid: [Floor] }
        idealize: { Pressed: Bonded; Fused: Bonded; Seated: Bonded }
        Force Push { region: Post.Tip; vector: [200N, 0N, 0N] }
    }
}
```

```text
part  peak von Mises  at (mm)                     largest move
Base        2.27 MPa  (-11.2, 0.0, 7.5)           0.0004273 mm  one piece: Base, Pad
Post       29.00 MPa  (-6.0, 0.1, 14.5)           0.01058 mm

contact  kind      taken as        along       across      moment about its centre
Bolted   Seated    bonded, rigid   1.92 N      268.84 N    7.588 N m
Grip     Pressed   bonded          1.92 N      268.84 N    5.975 N m
Rest     Seated    bonded, rigid   -1.92 N     68.84 N     0.412 N m
PadWeld  Fused     one piece       no force
```

The whole file is [loaded-post.firmament](../../../fixtures/Canonical/FEA/loaded-post.firmament).

| Field | Meaning |
| --- | --- |
| `idealize` | One answer for each kind of contact that the analysed parts have, from the table below. A kind that is missing is an error. Nothing is bonded unless you say so |
| `override: { Separate: [Seat, Hinge.Rest] }` | Exceptions, by contact name |
| `bodies: [Hinge.Arm, Hinge.Pin]` | The parts to analyse. A Subassembly stands for all its parts. Default: every part |
| `boundary: { Rigid: [Floor] }` | What a part does that is left out but in contact with one that is not. `Rigid` makes it a body that stands still, and `idealize` still says how the contact holds on to it. `Separate` ignores it. There is no default |
| `Hold Drive { joint: Swing }` | Keeps a joint from moving, as its drive would. See [Moving joints](#moving-joints) |
| `pose: { motion: Turn; at: 0.5s }` | Where the parts stand. Default: as compiled. See [At a moment of a Motion](#at-a-moment-of-a-motion) |
| `spacing: 4mm` | The starting grid of every part. Default: chosen from each shape |
| `Fixed`, `Foundation`, `Force`, ... | As for one part, on a Region that the part exposes |

| Answer | The parts move together | For |
| --- | --- | --- |
| `Bonded` | in every direction | every kind: a press fit, a weld, a joint that is clamped hard |
| `Sliding` | square to the surface only, without friction | `Seated`, `Guide`, `Journal` |
| `Pin` | in all but the turn about the axis | `Journal` |
| `Separate` | not at all | every kind |

- **Materials.** A part takes its properties from the `Material` it is given in the assembly, through `structural:`, or from its own catalog `material:`. A free name such as `"steel"` is never turned into numbers. To set one for the Analysis alone, write a `Material` with `bodies:` in it.

  ```firmament
  Material Stainless { identity: "304 bar"; appearance: Brushed; structural: Standard.Materials.StainlessSteel.304_Annealed; }

  Analysis LinearElastic Case {
      Material Pins { bodies: [Hinge.Pin]; material: Standard.Materials.Steel.ASTM_A36 }
      Material Bush { bodies: [Hinge.Bush]; youngsModulus: 3GPa; poissonRatio: 0.38 }
  }
  ```

- **Every touching pair must be declared**, or the Analysis refuses. `aetheris asm check --contacts --emit` writes the declarations. Pairs on surfaces that are neither flat nor round are not measured, and a warning counts them.
- **Fused parts of one material are one solid**, also where they run into each other. Fused parts of two materials are joined at their surface and must not overlap.
- **Contact forces** act on side `a`, or on the analysed part when the other is left out. "Along" is along the contact's normal, or its axis when it is round. With `--json`, `contacts` has the vectors.
- **Everything is linear, so every contact that presses can also pull.** The real one would open. For `Sliding` contacts a warning gives the force that pulls. A `Pin` pulls on the far side of its bore: use its force, not the stress at the bore. Clamping force, press-fit stress and friction are not modelled.
- **A clearance is bridged halfway,** so each part reaches over half the gap. That adds an error near the joint of about half of gap over radius, which a finer grid does not remove: 2% for 0.2 mm on a 10 mm shaft.
- **The peak leaves out one starting cell around a contact that passes force**, as it does around a rigid support, because the stress at the edge of a perfect joint has no finite value.

### Moving joints

`Pin` and `Sliding` let parts move, and a load must not find a free motion. The study stops when it does, and names it:

```text
fea-rigid-body-mode: Arm can turn about (0, 0, 1) through (0, 0, 0) mm: no contact or restraint resists it.
Add a restraint, or hold a joint with Hold Name { joint: Swing }.
```

`Hold` keeps a `Revolute` or `Prismatic` joint where it is and reports what its drive must supply. That is the number to size a motor, a cylinder or a brake from.

```firmament
Analysis LinearElastic SideLoad {
    idealize: { Pressed: Bonded; Journal: Pin; Seated: Sliding }
    Fixed Ground { region: Bracket.Bottom }
    Hold Drive { joint: Swing }
    Force Push { region: Arm.Tip; vector: [0N, -200N, 0N] }
}
```

```text
contact       kind      taken as        along       across      moment about its centre
PressFit      Pressed   bonded          0.14 N      200 N       6.128 N m
Swing         Journal   pin             -0.14 N     200 N       6.047 N m
ArmOnBracket  Seated    sliding         0.14 N      0 N         0.753 N m
Drive holds Swing with 6 N m on Arm about (0, 0, 1)
```

The load is 200 N at 30 mm from the pin. The whole file is [held-hinge.firmament](../../../fixtures/Canonical/FEA/held-hinge.firmament).

- The value is the force or moment that the drive puts on the part the joint moves, along or about the joint's axis.
- The drive acts through the joint's own contact: a round contact around the axis for `Revolute`, and any `Sliding` contact along the axis for `Prismatic`. A joint with no such contact cannot be held.

### At a moment of a Motion

`pose` puts the parts where a [Motion](../reference/language/assemblies-and-motion.md) of the assembly has them at one time, and analyses them standing still there. Loads keep their directions in the assembly.

```firmament
Analysis LinearElastic Working {
    pose: { motion: Turn; at: 60s/360 }
    bodies: [Disc, Rod, Pin, Slider]
    boundary: { Rigid: [Post, RailA, RailB] }
    idealize: { Journal: Pin; Pressed: Bonded; Guide: Sliding }
    Hold Brake { joint: Drive }
    Force Work { region: Slider.Crown; vector: [0N, -1000N, 0N] }
}
```

```text
The parts stand as at 0.166667 s of Turn.
...
Brake holds Drive with -14.0844 N m on Disc about (0, 0, 1)
```

This is an [eccentric press](../../../fixtures/Canonical/FEA/eccentric-press.firmament) with its disc turned 60 degrees. The force on the slider times its travel per turn of the disc gives 14.0844 N m.

- The contacts are measured again at that moment. A `Seated` contact that has opened passes nothing. Any other contact that no longer meets is an error, and so are parts that run into each other.
- Nothing accelerates. Mass and speed are not part of it.
- A Spring that is compressed or stretched there is left out, with a warning, because its force is not known. Put that force on the parts it presses on.

Helios does not run an `Analysis` of an assembly; use the CLI. `aetheris fea` takes `--uniform`, `--cells`, `--adapt-levels`, `--adapt-budget`, `--out-dir` and `--json` here.

## Perforated stock and distributed boundaries

For a Box, use named `Hole<Shaft>` cuts with `On: +Z` or `On: -Z` and
`End: ThroughAll`. For a rectangular XY Compose in mm, use a straight
four-sided Base and through shafts or `Slot<Capsule>` cuts. The analysis
origin is at the stock's minimum corner. Keep positive material between
openings and around the outside. The solid solver accepts rotated slots.
Use side faces for loads and restraints on slotted or multiply drilled stock.
The broad faces would require integration around every trim. A stock with
blind cuts, side drilling, recesses or edge finishes is built and analysed
as its exact solid.

The [pin plate](../../../fixtures/Canonical/FEA/pin-plate.firmament)
has a 20 mm pin bore and a separate 10 mm relief. Its solid analysis uses

```firmament
Foundation Backing {
    Region: Plate.face(-X)
    Pressure: 10MPa
    Compression: 0.01mm
}
Bearing PinLoad {
    Region: Plate.Pin
    Vector: [400N, 0N, 0N]
}
```

`Bearing` takes the total in-plane force on a named round bore. The solver
integrates radial pressure proportional to the cosine of the angle from
the force direction on the loaded half, constant through the thickness.
It prescribes this distribution without solving for pin clearance or friction.
`Foundation` uses pressure divided by compression as bonded spring stiffness
per area in all three directions. It carries tension and shear as well as
compression. Both conditions require `ProductionSolid`. Native results
remain available but Abaqus deck export is unavailable for these cases.

### Name the faces

A condition's `Region` also accepts a [named region](../reference/language/solids-and-features.md#named-regions)
of the part, or `Datum(A)` for the face a PMI datum targets.

```firmament
Region Clamp { faces: [Plate.face(-X)] }
Region PinBore { feature: Plate.Pin }
Analysis LinearElastic Pull {
    ...
    Foundation Backing { region: Clamp; pressure: 10MPa; compression: 0.01mm }
    Bearing PinLoad { region: PinBore; vector: [400N, 0N, 0N] }
}
```

The [named pin plate](../../../fixtures/Canonical/FEA/pin-plate-regions.firmament)
gives exactly the same results as the first one. The JSON report adds the name as
`regionName` beside each condition's `region`.

A `Fixed`, `Foundation`, `Force`, `Traction` or `Pressure` also accepts a Region with
several flat faces:

- A `Force` vector is the total. Each face takes a share in proportion to its area.
  `Traction` and `Pressure` act on every face at the stated value.
- The reaction is one total for the condition. In the JSON report each face is listed
  separately, as `Clamp[face(-X)]`, with the declared name as `condition`.
- A `Bearing` takes one shaft, and a `Moment` one face.

### Curved faces and moments

On a solid that is built first, a condition can name a curved wall: cylindrical, conical,
spherical or toroidal. `Pressure` acts along the wall's own normals. `Force` spreads its
total over the wall. `Fixed` holds a wall in all three directions; holding only some of them
there is refused.

```firmament
Region Bore { faces: [Tube.Side("profile:Section.Outer.bore")] }
Analysis LinearElastic Pressurised {
    ...
    Pressure Inside { region: Bore; value: 50MPa }
}
```

If a name does not match, the message lists the walls the part has. Some constructions
report only their axis faces, such as `Part.face(+Z)`.

`Moment` turns a face about its own centre without pushing it. Its `Vector` is in `Nm` or
`Nmm`, along the axis of the turn.

```firmament
Moment Twist { region: Bar.face(+Z); vector: [0Nm, 0Nm, 100Nm] }
```

The traction grows linearly from the centre. On the end of a round shaft this is the exact
torsion stress, and about a line in a flat face it is the exact bending stress. Curved
walls and moments require `ProductionSolid` and have no Abaqus deck.

### Faces of an imported part

Declare the body with `InlineStep` and name its faces in `Recognize`:

```firmament
InlineStep Source { path: "bracket.step" }
Recognize Source {
    Region Mount { kind: Planar; stepFaceEntities: ["#170"]; evidence: { normal: [-1, 0, 0]; area: 48mm2 } }
    Region Bore { kind: Cylindrical; stepFaceEntities: ["#191"]; evidence: { radius: 1mm; area: 37.69911mm2 } }
}
Analysis LinearElastic Pull {
    body: Source
    material: Standard.Materials.Aluminum.6061_T6
    Fixed Wall { region: Source.Mount }
    Bearing Pin { region: Source.Bore; vector: [300N, 100N, 0N] }
}
```

You don't measure anything yourself. `aetheris fea regions bracket.step` lists every face with a line like these to copy.

STEP entity numbers change whenever a file is exported again, so `#170` can become another face without any error. The
evidence is measured on every import, by `validate` and `build` as well, and the source is refused if it doesn't hold. The
message gives the measured value and, if exactly one face now fits, its number.

| Kind | Must state | Also takes |
| --- | --- | --- |
| `Planar` | `normal` (out of the material), `area` | `center`, the middle of the face |
| `Cylindrical` | `radius`, `area` | `center`, on the axis halfway along the face |
| `FaceSet`, one or more faces of any shape | total `area` | |

- An area may differ by 0.1%, a radius by 0.01 mm, a center by 0.05 mm and a normal by 0.1 degrees.
- If two faces fit the same evidence, the region is refused until it states a `center`.
- `area` is in `mm2` or `in2`.
- `Source.face(#170)` still works directly in a condition, with the warning `fea-region-unnamed`.

`Bearing` presses on a round bore with a pressure that follows the cosine of the angle from the load. It works on the named
opening of a plate, and on any cylindrical wall of an imported or built solid. The load must be at right angles to the axis.
Name every face of the wall: many exporters split a bore into two halves.

The [imported lug](../../../fixtures/Canonical/FEA/imported-lug.firmament) is a complete example.

Try a second example with a [slotted strap](../../../fixtures/Canonical/FEA/slotted-strap.firmament).

```powershell
aetheris fea fixtures/Canonical/FEA/pin-plate.firmament --json
aetheris fea fixtures/Canonical/FEA/slotted-strap.firmament --json
```


`validate` binds an Analysis through its production AST owner and reports `BoundNotSolved`, not unqualified geometry/solver success. `build` recognizes the same Analysis source and runs the existing solver; its `--out` is an analysis artifact directory. `fea --out-dir` remains supported. Unknown settings, malformed geometry, unsupported native features and unresolved selections reject before solving. Solver convergence still requires execution. For a shared geometry and analysis demonstration, export the geometry file first and analyze that exact file with `inlineSTEP`; the report records the geometry hash. See [the reproducible investor demonstration](../../release/investor-demonstration.md).

## How to check a result

Use these results for preliminary linear-elastic comparisons. A successful
solve does not establish mesh accuracy, material suitability or safety.
Check the exit code, `responseStatus` and `diagnostics` together.

- Give loads and restraints distinct names. Split a face restraint across
  declarations only when each constrains different components. On adjoining
  faces a shared constrained degree of freedom contributes to the first
  matching support. Compare the **total** reaction when the corner split
  is arbitrary.
- Restrain all rigid translations and rotations. Provide a nonzero load on
  free degrees of freedom. The solver checks for unloaded systems, reactions
  against the applied force and moment, and duplicate conditions. A pure
  couple can have zero resultant force and still do work.
- Read `equilibrium.residualNewton` and `equilibrium.moment` together.
  Moments use analysis axes and the origin listed in metres. On a curved
  shell the vertex moment can be approximate. An unresolved moment check
  produces `review-required`. Refine the bend before using support reactions.
- A recovered von Mises value above catalog yield rejects the elastic result.
  A missing yield property leaves this check unavailable. The 5% displacement
  warning is a screening heuristic relative to a characteristic model span.
  A local deformation can invalidate linear analysis below that threshold.
- Refine the mesh and compare the same quantity at the same physical
  location. A stable displacement or energy can coexist with a changing
  local stress. Track the location of the maximum too. A stress peak at
  the edge of a fully clamped face or at a sharp inner corner grows without
  bound under refinement; read stress a short distance away instead.
- A centered circular hole under a single remote axial X load can have
  a signed infinite-plate Kirsch comparison. Bending or other unsupported
  loading leaves its reference and error null. Even under uniaxial loading,
  finite width affects the answer.

### Decide which quantities to use

Run a refinement study on the [loaded plate](../../../fixtures/InvestorPitch/loaded-plate-native.firmament).
This example measures X displacement at the center of the loaded end.

```powershell
$part = 'fixtures/InvestorPitch/loaded-plate-native.firmament'
aetheris fea $part --probe-mm tip,120,20,4,X --require probe.tip --json
aetheris fea $part --probe-mm tip,120,20,4,X --require probe.tip --require hole-top --json
```

The second command also requires the stress at the hole. Each missing or
unresolved requirement makes the command exit nonzero. Inspect `unmet` and
`study.quantities` even on failure. To survey the model, use `--qualify`
alone. It can return success with `partially-converged` if at least one
quantity passed. Use explicit requirements for automated decisions.

The top-level solver, mesh, fields and deck describe the starting solve.
Read the finest unshifted value from each decision in `study.quantities`.
Each row gives units, status, reason, two successive relative changes,
sensitivity to the alternate grid and a position when applicable. The
per-grid methods and values are in `study.runs[].measurements`. The model
frame is fixed. Rotated lattice studies are unsupported.

| Quantity | What it measures |
| --- | --- |
| `probe.tip` | Signed displacement interpolated at the named point. Repeat `--probe-mm name,x,y,z,axis` with unique names and X, Y or Z. Enter millimetres in analysis coordinates. A native Box starts at the origin. Plate probes must lie on the midsurface. Shell point probes are unavailable. |
| `normal.tip`, `vonMises.tip` | Solid stress from the recovered field at the same point when Stress is requested. The first follows the specified axis. |
| `meanTravel`, `tipZ` | Work-conjugate mean along a single uniform force or traction with zero supports and elastic energy available. Plate `tipZ` gives signed Z travel. |
| `reaction.Root.X`, `supportMoment.Y` | Named reaction component and total support moment about the analysis origin with ReactionForce requested. |
| `section.force.Z`, `section.moment.Y` | Free-body resultants transmitted across the middle plane of native block stock with a uniform end load and restraints on the opposite face. These follow directly from equilibrium. They cannot validate local stress. |
| `hole-top`, `hole-right`, `rimUpper`, `rimPeak` | Solid mid-thickness hoop stress or plate top-surface hoop stress at the uppermost Y station and absolute peak over the sampled rim. |
| `recovered.hole-top`, `recovered.hole-right` | Signed mid-thickness tangent stress from a separate fitted annular solve on one free circular bore. Request both Displacement and Stress. |
| `rimPeak.<opening>` | Layered tangent stress magnitude on one named rim of slotted or multiply drilled stock. Local interaction and ligament resolution remain unqualified. |
| `maxVonMises` | Largest recovered von Mises stress over material points, with its position. Converges like any other quantity unless the peak sits on a singularity. Layered and shell modes still report a sampled cell maximum, which stays unresolved because it can move between cell centres. |
| `yieldFactor.tip`, `yieldFactor` | Catalog yield divided by local or largest von Mises stress. Neither ratio covers fatigue or buckling. |

For the [loaded plate](../../../fixtures/InvestorPitch/loaded-plate-native.firmament), try

```powershell
aetheris fea fixtures/InvestorPitch/loaded-plate-native.firmament --lattice 32,11,3 --require recovered.hole-top --json
```

Recovery transfers the 3D displacement field from the solid to an outer
cylinder. It requires a free bore and free broad faces, with boundary
conditions only on stock sides. Each run checks two local meshes of
12 × 72 × 4 and 18 × 108 × 6 radial, angular and axial cells
(`recoveryChange`) and moves the transfer cylinder toward the wall
(`transferChange`). The combined screen adds the last two global changes,
alternate-grid sensitivity and both final local changes. This prevents
several independent checks from each consuming the full tolerance. Raw
`hole-top` and `hole-right` retain their own results and decisions.

The screening limits are 2% for global quantities and 5% for local quantities.
Both successive relative changes and the sensitivity comparison must pass.
Each change uses the absolute difference divided by the magnitude on the
finer unshifted grid. Near zero the denominator has a floor of 1e−12 m,
1e−5 N, 1e−7 N m, 1e−3 Pa or 1e−14 for energy and ratios. Hole stress also
requires at least two nominal rim cell widths across the smallest ligament.
These choices screen numerical sensitivity within one formulation. They
cannot establish an error bound or validate the physical model.

`--refinements 2` is the default. Allow up to four for automatic retries when
a testable quantity misses the limit. Perforated plates refine around the
opening as well as in plane. When the leaf budget precludes another local
split, the study tries in-plane refinement at the prior depth. Plate
sensitivity shifts the interior grid by +0.37 and −0.29 cells. Solids and
shells use one additional cell per active grid axis, which changes both
spacing and alignment. Further grids are capped at 32,000 solid cells,
4,096 plate master cells or 256 shell master cells per patch. Insufficient
evidence, failed solves and unresolved equilibrium prevent qualification.

`--auto-mode` permits a change from solid to experimental plate mechanics
for an eligible transverse cantilever with thickness at most 10% of the
smaller in-plane dimension. It uses a 20 × 8 initial span grid, order 5
and two local splits. Plate rotations are clamped. Review `strategy` for
the decision and the candidates. Declared plates and shells retain their
kinematics. The selector never infers a shell map. Omit the flag to keep
the original formulation. Automatic mode excludes lattice and rotation
overrides.

### Refine where the stress concentrates

After each solve the study judges every occupied cell, and the higher utility wins:

- **Refine at the peak.** Cells within one cell of the peak stress are split first, since the peak is the quantity being resolved. Where their stress error is above 4% of the peak they are halved twice.
- **Refine.** Scores the cell's share of the largest error indicator (the energy norm of the cell's own stress less the continuous one) and, squared, its share of the peak stress, less a small cost per level.
- **Keep.** Scores a fixed threshold.

A cell is not split once its stress error is below 0.3% of the peak, at the maximum level, or when the unknowns run out. Beside a rigid support cells are split once. Neighbouring cells differ by at most one level, and a node on the face or edge of a larger neighbour follows that neighbour's field, so the mesh stays conforming.

```powershell
aetheris fea part.firmament --adapt-levels 6 --adapt-budget 120000 --json
```

Each cycle prints its unknowns, cells, deepest level, peak, strain energy, global error estimate and the number of cells refined; `adaptive.cycles` carries the same rows with the leading decisions.

The study is `converged` when, after the peak's own cells were refined, the peak changed less than 2%, the strain energy less than 0.5%, and the stress error in the peak's cells is under 3%. It also ends `converged` when no cell worth refining is above 0.3%. It stops `unresolved` after 8 cycles, at the maximum level (`--adapt-levels`, default 5, at most 6) or at the budget (`--adapt-budget`, default 60,000 unknowns). When the peak keeps growing while the energy has settled, the stop reason names a stress singularity.

`adaptive.peakErrorEstimate` is twice the larger of the last change in the peak and the stress error in its cells, and never below 0.5%. `adaptive.vonMisesAtSupportsPascal` and `adaptive.supportClearanceMeters` describe what was left out at supports.

The study applies to solids and does not combine with `--qualify`. It writes no Abaqus deck, because the exporter describes one unrefined grid.

### Analysis packages

Use a separate directory for each job you want to keep. When reusing a
managed directory the CLI retires unchanged files from its previous run.
Untracked or modified files with reserved names block reuse. Choose a fresh
directory for results from older versions.

A package is usable only after a successful command and a `complete`
status in `fea-run.json`. The manifest records the run, input hash, resource
identity where applicable, solver identity, settings and artifact hashes.
A new managed run invalidates the prior publication before binding. Consumers
should verify the run ID and hashes before relying on a directory, especially
when a command fails before reaching the analysis pipeline.

The optional Abaqus deck uses full elements and omits partially occupied
cells. See `abaqus.diagnostics` for the approximation. Deck validation checks
structure without running an independent solver or checking shape equivalence.

## Experimental layered plate bending

The [perforated plate](../../../fixtures/Canonical/FEA/layered-plate.firmament)
uses `Mode: LayeredPlate` inside `Analysis LinearElastic`. Run it with

```powershell
$part = 'fixtures/Canonical/FEA/layered-plate.firmament'
aetheris inspect $part --json
aetheris fea $part --out-dir artifacts/local/plate --json
```

`inspect` and `validate` bind the source. `fea`, `build` and Forge's
`Analyze()` run the native solver. Omitting the mode still selects
`ProductionSolid`. The plate mode accepts a constant-thickness rectangular XY stock
with Z shorter than both in-plane dimensions, up to 32 interior through
openings (round or X/Y-aligned capsule), one isotropic elastic
material and one full clamp on a ±X or ±Y face. Fix all three translations.
The clamp also restrains rotations. Use one transverse Z force (N total)
or uniform traction (Pa) on the opposite face. A load on the broad top face,
gravity, material stacks, membrane loading, arbitrary transforms, formed
panels and imported STEP are outside this mode. If two openings share a
cut cell, increase MasterGrid or local subdivision to separate them.

| Setting | Meaning |
| --- | --- |
| `MasterGrid: [40, 16]` | Default cells along the clamp-to-load direction and across it. Minimum two per axis, maximum 4096 base cells. Omit `Lattice` and `--lattice`. |
| `MaxSubdivisionDepth: 3` | Default number of balanced local splits at rim stations, from 0 to 4. No opening means no splits. The solver limits the refined grid to 12,000 leaves. |
| `Order: 5` | Highest odd Legendre mode for surface recovery. Choose 3, 5 or 7. |
| `Thickness` | Inferred from the Box. If supplied it must agree with the Z size. |

### Reading the results

`analysis-ir.json` describes the location, recovery and unit of each requested
field. `section-fields.json` contains requested values. Positions are in the
native analysis frame, from zero to the Box size in metres. Tensor components
are in analysis axes, with tensor shear. A section sample identifies its patch,
positive normal, in-plane axes and normalized thickness. Use these and the
physical position to locate samples. Integer cell addresses are mesh-local.

| Quantity | Interpretation |
| --- | --- |
| Displacement | Plate midsurface values at material nodes. Mean tip displacement is the load-weighted edge average. |
| Stress and strain | Free-surface estimates at material cell centers, bottom −1 and top +1. Strain uses plane-stress compliance. The surface von Mises maximum excludes rim probes. |
| Reaction and energy | Clamp reaction and base plate energy. The enrichment leaves the base solution unchanged. |
| `layered-plate-evidence.json` | Solver checks, bending moments per unit width and a separate signed tangent stress profile at 1,440 stations per opening when stress is requested. An unperforated plate has an empty rim and a null peak. |

At the rim, `linearTopHoopPascal` multiplies P1. `higherOddHoopPascal`
holds P3, P5 and optionally P7 in ascending order, truncated to the requested
order. Evaluate at −1 and +1 for the two surfaces. The higher modes leave the
bending moment unchanged. The fixture gives about 22.84 MPa peak absolute rim
stress and 21.59 MPa maximum surface von Mises stress. These answer different
questions.

For comparison, `ExperimentalShell` samples the full displacement gradient
at −1, 0 and +1. Its strain fields now consistently use half the engineering
shear. Solid cell centers have no section coordinate. Both experimental modes
use native results without an Abaqus verification deck. Converged sparse solves alone do not establish
stress convergence. Compare successive refinements at the same physical stations
before interpreting a local peak.

## Experimental thin-wall analysis of native Sheet Metal

`Mode: ExperimentalShell` is a separate research lane. For an authored native `SheetMetal` body it derives thickness, material, planar panels, finite-radius cylindrical bends, openings, and adjacency from semantic Sheet Metal authority. Do not repeat thickness or construct a midsurface in the `Analysis` block. Imported/reconstructed BRep is not accepted as native thin-wall authority.

```firmament
Analysis LinearElastic NativeBracketLoad {
    Body: LBracket
    Mode: ExperimentalShell
    MasterGrid: [2, 2]
    Order: 2
    Fixed Clamp { Region: LBracket.Main.r-max }
    Force Tip {
        Region: LBracket.Wall.s-max
        Vector: [0N, 0N, -10N]
    }
    Results: [Displacement, Strain, Stress, ReactionForce, StrainEnergy]
}
```

Native patch boundaries use `<Body>.<Patch>.r-min|r-max|s-min|s-max`. Adjacent conforming panel/bend traces share global displacement degrees of freedom; opposite edge orientation is handled explicitly. Unsupported partial-edge interfaces and openings crossing a bend fail rather than being approximated.

Uniform gravity-like loading is available in this experimental lane when the material has density:

```firmament
BodyForce Gravity {
    Acceleration: [0m/s2, 0m/s2, -9.81m/s2]
}
```

On formed shells with bends, patch axes with more than two cells use
symmetric cosine spacing. This concentrates cells near patch edges and
leaves wider cells in the middle. Inspect section samples on every
load-carrying panel, especially around openings in the middle of a patch.
Run at least two refinements and compare the displacement where the load acts.
A coarse formed channel can be much too stiff even when force balance and
the linear solve pass. Retain any moment warning when comparing with another
solver.

The default experimental solver uses symmetric diagonal equilibration. For formed shells with bends it first tries a bounded skyline Cholesky factor after reverse Cuthill–McKee ordering. Other shells use a sparse Cholesky factor with a minimum-degree ordering. Either factor serves as the PCG preconditioner, so PCG converges in one or two iterations and still recomputes the residual. Systems whose factor would exceed 20 million entries, and matrices with a nonpositive pivot, use shifted IC(0). A low iteration count does not settle moment balance or displacement convergence. CLI-only diagnostic overrides can compare `identity`, `jacobi`, `block-jacobi`, and `ic0`. Output remains labeled `Experimental - not production-qualified` and includes the midsurface patch graph, selected solver policy, residual trace, and deterministic SVG/JSON diagnostics.
