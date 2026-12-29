# Assemblies and motion

An assembly lists occurrences of parts and subassemblies and the relationships
that place them. [Lesson 6](../../learn/06-assemblies.md) builds a complete
two-part assembly; the [assembly guides](../../firmament/assemblies.md) cover
stack-ups, reusable subassemblies and keyed component sites.

## Occurrences

The tree is written with `<Assembly>` and `<Part>` tags (brace bodies are also
accepted). Each `<Part Name = Definition<args>>` is one occurrence;
occurrences of the same specialized definition share one exact body. Nesting
describes product structure only. It never creates a mate.

`anchor:` fixes an occurrence in place. A `Placement { from: ...; to: ...; }`
block places an occurrence explicitly: `to: Parent` is relative to the parent
occurrence and `to: World` is the assembly root. See
[assembly authoring](../../firmament/assembly-authoring-foundation.md).

## Ports, interfaces and mates

A part is a Template with its values, as `<Part Lid = Cover<wide: 80mm>>`, or a Struct without parameters, as `<Part Lid = Cover>`.
Parts publish ports with `Semantic` blocks, usually inside `expose`. A port is a
reference such as a `DatumFrame`, `Axis` or `Dimension`, never extra material.

### Exposed regions

A part publishes a [named Region](solids-and-features.md#named-regions) with `Region Name;`
inside `expose`. It can stand beside `Semantic` blocks, in a Template, a Struct in its own
file, or a Pattern entry. A Subassembly passes a part's Region on under a name of its own:

```firmament
Template<H: Length> Struct Post {
    Box Body { size: [8mm, 8mm, H] }
    Region TopFace { faces: [Body.face(+Z)] }
    expose {
        Region TopFace;
        Semantic Bottom { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; }
    }
}
// Inside a Subassembly that places a part named Post:
expose { Region Pad = Post.TopFace; }
```

- The port is the exact set of faces on the built body, so it moves with each occurrence.
- A custom `Interface` role accepts it with `requires BoundaryRegionCapable`. It is not a
  frame, so it cannot place a part.
- Exposing a Region does not change the exported geometry.
- Exposing a name the part does not declare rejects. So does a Region with a face the
  built body does not have; the message lists the walls it does have.

### Published numbers

A port can publish numbers beside its Region: `Dimension` for a length and `Int` for a whole number. They may be worked out from
the part's parameters.

```firmament
expose {
    Semantic Face {
        DatumFrame Frame = [0mm, 0mm, 0mm] x [1, 0, 0] y [0, -1, 0] z [0, 0, -1];
        Region FaceSide;
        Dimension Half = pitch / 2; Dimension Thread = 8mm; Int Bolts = 4;
    }
}
```

An Interface compares them:

```firmament
Interface<Fixed> Bolted {
    Role Joint requires DimensionalCapable;
    Role Machine requires DimensionalCapable;
    Require SameSquare => Joint.Half == Machine.Half;
    Require SameBolts => Joint.Bolts == Machine.Bolts;
}
```

- A `Mate` of this Interface checks every `Require`. A [contact](#contacts) does so with `by: Bolted`.
- A `Require` compares with `==`, `!=`, `<`, `<=`, `>` or `>=`, and may use `+`, `-`, `*` and `/`.
- The message has both numbers. A number that a port does not publish is an error, not a pass.
- They are what the part says of itself. Nothing measures them on the body.
- `Turn(Joint, Machine, Joint.Bolts)` is how far the two ports are turned against each other, beyond whole steps of that number in a
  circle. `Require Clocked => Turn(Joint, Machine, Joint.Bolts) == 0;` says that the bolts meet the holes. The angle is between the X
  of the two `DatumFrame`s, which must look along one axis, and is taken from where the parts are placed.

### Typed families

A typed interface family states what two ports must satisfy. Declare a reusable
contract once and apply it with a named `Mate`:

```firmament
Interface<Fixed> Installation { }
// Inside the consuming Assembly:
Mate InstallBracket: Installation {
    A: Machine.Frame.Mount;
    B: Machine.Bracket.Mount;
}
```

Or apply it inline, as in lesson 6:
`Interface<Fixed> Install { a: Machine.Frame.Mount; b: Machine.Bracket.Mount; }`.

- `Fixed` needs ports with datum frames and makes them coincide. `Revolute` and
  `Prismatic` leave one rotation or translation free; they are the joints motion
  can drive.
- `A` and `B` are role names, written as the family declares them. The inline
  form also accepts lowercase `a` and `b`.
- A Mate is applied at compile time. It is not a runtime call.
- Unknown clauses, duplicate assignments and unresolved roles reject.

A `Revolute` or `Prismatic` joint can declare `state:`, its coordinate in the
compiled configuration, in degrees or millimetres:

```firmament
Interface<Prismatic> IntakeLift { a: Unit.Head.IntakeGuide.Frame; b: Unit.IntakeValve.Guide.Frame; state: config.rest.intakeLift; }
```

The two frames still coincide at zero, and every motion is measured from there; the
static model (STEP export, `asm inspect`) shows the joint at its state. A Track
writes the coordinate directly, so a clip's pose at a crank angle does not depend on
the state. `state` also works on a `Mate` that applies a typed family, and in Pattern
entries and reusable Subassemblies. A wrong unit, `state` on a `Fixed` joint or on a
contract with no endpoints, a duplicated `state`, or `state` on a coordinate a Closure
derives all reject.

### Contacts

A joint says how parts are placed and move. A contact says which surfaces meet, and how.
It places nothing. Name the surfaces with [exposed Regions](#exposed-regions). A path may leave out the
assembly's own name: `Arm.Underside` is `Hinge.Arm.Underside`.

```firmament
// On the joint that holds the two parts:
Interface<Revolute> Swing {
    a: Hinge.Pin.Pivot.Frame
    b: Hinge.Arm.Hub.Frame
    contact: Journal { a: Hinge.Pin.Shank; b: Hinge.Arm.EyeBore; clearance: 0.2mm }
}
// Between parts that nothing joins directly:
Interface<Contact> ArmOnBracket { a: Hinge.Arm.Underside; b: Hinge.Bracket.Top; kind: Seated }
```

| Kind | Surfaces | Accepted when |
| --- | --- | --- |
| `Seated` | plane on plane, or cylinder in cylinder of equal radius | they touch |
| `Fused` | the same, or whole parts | they touch, and no joint lets the parts move against each other. Whole parts may also overlap. See [Parts that are one piece](#parts-that-are-one-piece) |
| `Pressed` | cylinder in cylinder | the interference is within `interference` at the parts' tolerance limits, and no joint lets the parts move against each other |
| `Threaded` | cylinder in cylinder | the overlap is what the thread's `pitch` gives, and no joint lets the parts move against each other |
| `Welded` | plane on plane, or cylinder in cylinder of equal radius | they touch and share no space, and no joint lets the parts move against each other. See [Welded frames](../../firmament/structural.md) |
| `Journal` | cylinder in cylinder | the gap equals `clearance` |
| `Guide` | plane on plane, or cylinder in cylinder | the gap equals `clearance` |

- `clearance` is the gap between the two surfaces, so it is half the difference in
  diameter. `Journal` and `Guide` need it, unless the contact is on a `Mate` whose
  Interface has a `Fit`; the gap then comes from the nominal diameters.
- `contact:` goes on a typed joint or a `Mate`, with one Region on each side. `Fixed` takes
  `Seated`, `Pressed`, `Fused`, `Threaded` or `Welded`; `Revolute` takes `Journal`; `Prismatic` takes `Guide`;
  `Axial` takes `Journal` or `Guide`.
- The faces must overlap. A contact between flat faces that are apart, tilted, or side by
  side rejects, and the message gives the measured distance or angle.
- A `Seated` contact across a moving joint may be open in the compiled configuration, like
  a lifted valve. It is reported as open, not rejected.
- `by: Bolted` names an Interface with two Roles. Its `Require`s have to hold for the [numbers](#published-numbers) of the ports that
  the two Regions belong to. The first Role is `a` and the second is `b`.
- `Pressed` needs `interference`. `Threaded` needs `pitch`, unless both parts say their [thread](../../firmament/threads.md#a-thread-that-is-not-modelled). See [Fits](#fits).
- Other surfaces, such as cones and free-form faces, cannot be checked and reject.

For a numbered family, list the Regions and state how many pairs touch:

```firmament
Interface<Contact> RodBearings {
    a: [Engine.Crank.Pin1, Engine.Crank.Pin2]
    b: [Engine.Rod1.BigEnd, Engine.Rod2.BigEnd, Engine.Rod3.BigEnd, Engine.Rod4.BigEnd]
    kind: Journal; clearance: 0.2mm; count: 4
}
```

Every member of `a` is tried against every member of `b`, and each pair that fits becomes
one contact. A different `count` rejects, and so does a member that is in no pair, so a part that
moves cannot drop a contact unnoticed.

A Pattern stands for all of its parts. `a: Bolts.Screw.Seat` is the seat of the `Screw` at every site of the Pattern `Bolts`, and
needs a `count` too. A Subassembly publishes them together:

```firmament
expose { Region Screws = Bolts.Screw.Shaft; }
```

Outside, `Joint.Screws` is all of them, and `Joint.Screws_B0` is the one at the site `B0`.

An [Analysis inside the Assembly](../../firmament/fea.md#assemblies) uses the contacts to pass forces between parts.

Contacts also work inside a Subassembly, where each occurrence gets its own, and in a
Pattern entry.

#### Fits

An Interface can state what a press fit must be. It names no part. Any pin and bore that
satisfy it can use it:

```firmament
Interface<Fixed> DowelPress {
    Role Pin requires DatumFrameCapable, CylinderCapable
    Role Bore requires DatumFrameCapable, CylinderCapable
    Fit Pin inside Bore interference 0.005mm..0.035mm
    Engagement >= 10mm
}
Mate PinInBracket: DowelPress { Pin: Pinned.Pin.Shank; Bore: Pinned.Bracket.Dowel }
```

The Mate places the part, makes the `Pressed` contact, and permits the overlap. Each port
publishes a frame and the surface that fits, together:

```firmament
Region Wall { faces: [Body.Side("profile:Section.Outer.Outline_Curve")] }
Pmi { Dimension Diameter { target: Wall; tolerance: PlusMinus(0.004mm, 0.004mm) } }
expose { Semantic Shank { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; Region Wall; } }
```

| Limit | Meaning, on diameter |
| --- | --- |
| `interference 0.005mm..0.035mm` | How much larger the pin is than the bore |
| `clearance 0.01mm..0.05mm` | How much larger the bore is than the pin. The contact is a `Journal`. |
| `thread 1mm` | The pitch. A screw drawn at its major diameter overlaps the tap drill's hole by half to all of the basic thread. |

- Sizes come from the built faces, and tolerances from each part's own Pmi. The largest pin
  in the smallest bore, and the smallest pin in the largest bore, must both be in the range.
- `interference` and `clearance` need a tolerance on both diameters. A `thread` does not.
- `Engagement` is the least length of full contact. A cross hole or a slot shortens it.
- When a port publishes several Regions, name one: `Fit Pin inside Bore.Seat`.
- For one pair, write the limit on the contact:
  `contact: Pressed { a: Hinge.Pin.Shank; b: Hinge.Bracket.SeatBore; interference: 0mm..0.02mm }`, or
  `contact: Threaded { a: ...; b: ...; pitch: 1mm }`. Both take `engagement: 10mm`.
- The contact fields `clearance` and the reported gap are between the surfaces, so they are
  half of a Fit's numbers.

See [`press-fit.firmament`](../../../../fixtures/Canonical/AssemblyInterfaces/press-fit.firmament).

#### Parts that are one piece

A casting, a glued neck or an overmoulded knob can be drawn as several parts that run into
each other. `Fused` between whole parts says that they are one physical piece:

```firmament
Interface<Contact> Casting { a: Housing; b: [Drum, Yoke]; kind: Fused }
Interface<Contact> SetNeck { a: Neck.Blank; b: Body.Top; kind: Fused; primary: Neck.Blank }
```

- Each named part must meet a part on the other side. How far it goes in is not stated.
- The parts of one piece may overlap each other, also when they are fused by way of a third part.
- The space that two parts share belongs to one of them: to `primary`, or without one to the
  part named first. Parts of different materials that overlap need a `primary`. `asm check
  --contacts` prints the owner.
- The parts stay separate solids in STEP. Nothing is united or cut.
- A joint may not let the parts move against each other.

A Subassembly publishes a part for this in its `expose`. That gives no access to the part's
own ports:

```firmament
expose { Part Blank = Neck; }
```

#### Overlapping parts

Two parts cannot occupy the same space unless something declares it: a Fit, which allows only
the ring between the two radii, or a `Fused` contact between the parts. Any other overlap is
an error, and the Assembly does not export.

- `assembly-solid-volume-interference`: two convex parts with flat faces.
- `assembly-solid-overlap`: any other parts. It gives a point that is inside both solids. For
  gears in a mesh it gives the angle that is missing from `Phase`.

A [Scene](../../firmament/scenes.md) shows an Assembly and does not build it, so for an
Assembly that a Scene places, both are warnings.

The second check looks where the surfaces cross and samples points elsewhere. It reports only overlaps
that it has proved, and it can miss a shallow one: between two round faces that are not coaxial, less than
about 0.2 mm on a 40 mm part. A part with a face that cannot be meshed is not checked, and `asm check
--contacts` names it.

#### Find what is undeclared

```powershell
aetheris asm check fixtures/Canonical/AssemblyInterfaces/hinge-contacts.firmament --contacts
aetheris asm check fixtures/Canonical/EditableV8/engine.firmasm --contacts --json
```

`asm check --contacts` measures the declared contacts, then lists every other pair of parts
that touches or comes within 0.5 mm. Change the distance with `--clearance`. Undeclared
pairs are findings, not errors, and the exit code stays 0. Pairs that involve surfaces it cannot
measure are counted under "Not analysed".

`--emit` prints the missing declarations instead: the Regions for each part, the aliases for
each Subassembly, and the contacts, grouped by where they belong. Check each kind before you
paste it. Geometry cannot tell a seat from a weld, so touching flat faces are always
proposed as `Seated`.

Older source uses custom `Interface` blocks with `Role ... requires ...` and
`Lower ...` clauses. They still compile, but new relationships should use the
typed families, and `Interface<Custom>` only when explicit low-level relations
are really needed.

## Shared datums and articulated motion

An assembly `Concept Struct` can publish derived three-dimensional frames. Use
`from`, `translateLocal` and `rotateLocal` rather than authoring trigonometric
basis components:

```firmament
Concept Struct Layout {
  DatumFrame Shaft { from: World; translateLocal: [3mm,4mm,5mm] }
  DatumFrame Bank { from: Shaft; rotateLocal: { axis: Z; angle: -45deg } }
  DatumFrame Cam { from: Bank; translateLocal: [0mm,100mm,20mm] }
}
```

A local name such as `Bank` resolves within this Concept Struct. A qualified
name can reference another declared datum. Translation is expressed in the
referenced frame. A sibling `rotateLocal` changes orientation without rotating
that translation; derive an intermediate frame when translation should follow
its rotated basis. Required lengths and angles are dimension checked. Unknown
fields, unresolved sources and datum cycles reject. The existing `DatumFrame`
form with `on`, `at` and `X` on a Plane remains supported.

Reusable Subassemblies retain their local Fixed, Revolute and Prismatic joint
graphs. Occurrences share geometry and own independent coordinates. Exposed
geometric ports follow their actual child occurrence when it moves. At the
compiler API boundary, a nested realized Mate is qualified by occurrence, for
example `Articulated.First.Elbow`; a root Mate keeps its declared name. Names in
motion source address those realized Mates, not the shared Interface type.
Reusable definitions publish their motion coordinates explicitly, for example
`expose { Mate Bend = Elbow; }`. A parent Track uses
`Articulated.First.Bend.angle`; the private local `Elbow` name is not a parent
Motion target. A wrapper can re-export a nested public channel with
`Mate Bend = Unit.Bend;`. These aliases retain the realized Mate's stable ID,
so two public aliases cannot become independent writers for one coordinate.

A [planetary Coupling](../../firmament/gears.md#drive-a-planetary-assembly)
exposes the sun as a revolute input. Target `Drive.Sun.angle` for a coupling
named `Drive`. The solver derives the carrier and planet angles from the
engaged tooth counts.

Declare `Motion` and reusable `Keyframes` in the root Assembly or its module:

```firmament
Motion Cycle {
  duration: 2s
  repeat: Loop
  Track Rotation {
    target: Machine.Crank.angle
    interpolation: Linear
    Keyframe Start { at: 0s; value: 0deg }
    Keyframe Finish { at: 2000ms; value: 720deg }
  }
}
```

This fragment requires an admitted Revolute Mate named `Crank` in `Machine`.
`Time` is a compile-time scalar with `s` and `ms`, normalized to seconds; it can
flow through checked Record fields. Time is distinct from Length and Angle.
A Revolute track writes `angle` in degrees; a Prismatic track writes
`translation` in millimetres. Angles remain unwrapped: 720deg means two turns.
Inline keys use Time, start at zero and end at the declared duration.

Reusable curves declare their domain and value dimensions explicitly:

```firmament
Keyframes<Angle,Length> Lift {
  period: 720deg
  interpolation: Cosine
  Keyframe Rest { at: 0deg; value: 0mm }
  Keyframe Open { at: 360deg; value: 0mm }
  Keyframe Peak { at: 450deg; value: 9mm }
  Keyframe Close { at: 540deg; value: 0mm }
  Keyframe End { at: 720deg; value: 0mm }
}
```

A Track can use `values: Lift` with `input: Machine.Crank.angle`. Input
expressions use the existing typed arithmetic owner; for example, negate the
input for a clockwise crank coordinate or divide an angular coordinate by two.
Reusable Time curves use clip time when input is omitted. Curve domains are
Time or Angle; values are Angle or Length. Interpolation is
explicitly Linear, Hold or Cosine. A periodic curve includes zero and period
keys with equal endpoint values. Without `period`, a curve holds its endpoint
values outside its key domain.

Keys must have unique names and strictly increasing finite domain values.
`repeat: Once` clamps clip time; `repeat: Loop` wraps it, including negative
scrub times, and requires matching physical poses at the clip seam. Compiler
sampling can preserve the final endpoint explicitly. Each independent Mate has
one Track writer per clip. Unknown targets, Fixed targets, conflicting writers,
incorrect dimensions and driver cycles reject with source diagnostics.
Sampling is stateless and retains shared geometry; it does not accumulate the
last frame's transforms.

The complete executable witness is
[`articulated-motion.firmament`](../../../../fixtures/Canonical/AssemblyInterfaces/articulated-motion.firmament).
Inspect or sample it with `aetheris asm inspect` and
`aetheris asm motion <file> --clip Cycle --time 1.25 --json`.

### Slider-crank closure

A `Closure` ties a crank, a connecting rod and a slider into one loop, so the
crank angle alone poses the mechanism. The rod angle and the slider travel are
derived: the compiler solves them from geometry at every pose.

```firmament
Closure Loop: SliderCrank {
  crank: Crank
  rod: RodOnPin
  slider: PistonInBore
  wristPin: Engine.Rod.SmallEnd.Frame
}
```

`crank` and `rod` name Revolute joints, `slider` names a Prismatic joint, and
`wristPin` names a DatumFrame on the rod's occurrence. The rod must pivot on
the crank's moving side, the bore must be carried by the crank's fixed side,
and neither the rod nor the slider may carry the crank or the bore
(`assembly-closure-topology-invalid`).
The compiler measures the crank radius, rod length and bore offset from the
authored frames at the zero pose and admits the loop only when:

- the crank and rod axes are parallel;
- the bore runs perpendicular to the crank axis;
- the crankpin, wrist pin and bore lie in one plane normal to the crank axis;
- the rod reaches the bore at every crank angle: `L > r + |offset|` with `r > 0`.

Put the slider's zero where the authored branch is unambiguous. The loop keeps the
closure nearest that zero, so a bore datum at the crank axis would pick the
inverted (piston below the crank) branch for a piston at top dead centre; a datum on
the sleeve or deck does not.

Each rule that fails rejects with a diagnostic naming the measured values
(`assembly-closure-axes-not-parallel`, `-bore-not-perpendicular`,
`-out-of-plane`, `-does-not-close`). The loop keeps the branch nearest the
slider's authored position. The rod coordinate winds against the crank
rather than wrapping, so it stays continuous through every revolution.

The compiled engineering configuration is the closed pose at the crank's
default angle: the derived joints carry their solved coordinates, and their
mates are checked after that motion. Every pose re-checks the loop and rejects
with `assembly-closure-residual` if the wrist pin leaves the slider pin by more
than 1e-9 mm. Writing a derived coordinate, whether through evaluation state or
a Track `target`, rejects with `assembly-closure-derived-write`. A Track `input`
that reads one rejects with `assembly-closure-derived-read`, because inputs are
evaluated before the loop is solved. Drive the crank instead. A joint derived
by two closures, or a crank that another closure derives, rejects with
`assembly-closure-conflict`.

The witness is
[`slider-crank-closure.firmament`](../../../../fixtures/Canonical/AssemblyInterfaces/slider-crank-closure.firmament);
sample it with `aetheris asm motion <file> --clip Turn --time 0.25 --json`.

A Closure can also be declared in a [Pattern](../../firmament/assembly-authoring-foundation.md)
entry, together with the rod, piston and joints it ties. Each entry then owns one loop on a
shared crank, named by the entry's path:

```firmament
Pattern Cylinders over cylinders {
  bank => {
    <Part Rod = RodPart<L:145mm>></Part>
    <Part Piston = PistonPart<H:4mm>></Part>
    Interface<Revolute> RodOnPin { a: bank.pin.Frame; b: Rod.BigEnd.Frame; }
    Interface<Prismatic> Slide { a: bank.bore.Frame; b: Piston.Pin.Frame; }
    Closure Loop: SliderCrank { crank: Crank; rod: RodOnPin; slider: Slide; wristPin: Rod.SmallEnd.Frame }
  }
}
```

`Twin.Cylinders.A.Loop` derives `Twin.Cylinders.A.RodOnPin.angle` and
`Twin.Cylinders.A.Slide.translation`. The slider can also be a reusable Subassembly's
exposed channel, `slider: Cylinder.Slide`. See
[`slider-crank-vtwin.firmament`](../../../../fixtures/Canonical/AssemblyInterfaces/slider-crank-vtwin.firmament).
A Closure cannot be declared inside a reusable Subassembly definition, and SliderCrank
is the only kind.

### Axial springs

A `Spring` keeps a WireForm coil seated on its own winding origin and compresses it
under a retainer that moves:

```firmament
Spring Coil: Axial { winding: Press.Spring.Winding; retainer: Press.Plunger.Face }
```

`winding` names a coil's published `Winding` (its `Frame`, `Height`, `Pitch` and
`WireDiameter`); `retainer` names an exact DatumFrame, or a Semantic with a `Frame`, on
the face of another occurrence that the coil's free end bears on. At the compiled
configuration the face must sit square to the winding axis, on it, and exactly the coil's
height plus half its wire from the winding origin; otherwise the Spring rejects with
`assembly-spring-misaligned` or `assembly-spring-unseated`, naming the measured gap.
Author the coil at that height, for example a Template whose `Helix` takes `height:`.

At any other pose the coil's height is the retainer's distance less half a wire, and its
scale is that over the compiled height. `aetheris asm motion --json` reports each one under
`deformations` as a scale and a non-rigid display matrix about the winding origin; the
occurrence's own placement never changes, and a STEP export stays the compiled
configuration's real coil. A pose that would press the coil below solid height (turns ×
wire diameter) rejects with `assembly-spring-coil-bind`. There is no force, stress,
contact or dynamics model, and a retainer that moves away is not detected as losing
contact. A Spring belongs where a Closure does: the root Assembly or a Pattern entry.
See [`axial-spring.firmament`](../../../../fixtures/Canonical/AssemblyInterfaces/axial-spring.firmament).

Tracks and closures do not export an open Interface contract from a Subassembly, or
create Motion-scoped Patterns. A static STEP
export is the compiled engineering configuration; sampling a clip does not
silently replace it with a different posed artifact.


## A complete mechanism

The [editable V8](../../firmament/editable-mechanisms.md) is a complete Inventory/Part/Subassembly/
Assembly/Scene project. Its construction recipes and product structure are authored
Firmament; typed Records carry dimensions and scalar rest inputs. One `Template<config:
CylinderConfig> Subassembly CylinderUnit` is instantiated eight times by keyed
`Pattern` entries derived with immutable `with`. Pattern mapping blocks admit
occurrences with local Concept Struct, Interface and Mate declarations; each key
owns their scope. No per-Part pose tables are required. Assembly
placements bind scalar Static/Record fields through the same checked value owner.
Assembly-owned Semantic datums bind in the owning occurrence; concrete WireForm
winding ports remain available across module boundaries. See the guide for static
Scene versus prescribed-motion limits and the intentional hierarchical identity
change from the old generated flat source.
