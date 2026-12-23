# Requirements and interfaces

This page covers how a part states what must be true of it: dimensional
tolerances, compile-time conditions, structural contracts, and the named
engineering interfaces other parts and tools refer to.

## Tolerances

A tolerance is a requirement attached to a dimensional value:

```firmament
Model TolerancedPlate {
  units: mm
  Static drillDiameter: Length = 8mm tol +0.10mm -0.05mm
  Box Body { size: [40mm, 30mm, 8mm] }
  Modify Body {
    Hole<Shaft> Mount {
      on: +Z
      center: Point2(0mm, 0mm)
      diameter: drillDiameter
      end: ThroughAll
    }
  }
  Pmi {
    HoleDiameter MountSize { target: Mount dimension: drillDiameter }
  }
}
```

- `tol 0.1mm` means ±0.1 mm. `tol +0.10mm -0.05mm` gives separate upper and
  lower allowances. Allowances are finite, non-negative, may be zero, and use the
  value's unit: mm for `Length`, deg for `Angle`. Tolerances on Int, Float, Bool
  or String reject.
- `tol` applies to the whole initializer, after any arithmetic.
- **Geometry uses the nominal value.** A tolerance never loosens the kernel's
  geometric precision.
- **A hole publishes its size.** When a hole's `diameter` names a toleranced
  value, that size goes into AP242 without a `Pmi` record, named after the value.
  Holes that share the value are one requirement with a quantity (`4X`). An
  authored `HoleDiameter` or `HoleCallout` on a hole takes its place there.
- **Other sizes are published explicitly.** A tolerance on anything but a hole
  diameter emits nothing by itself; `Pmi` projects it into AP242. See [PMI](../../firmament/pmi.md) for targets and
  export limits. Angle allowances can be bound and inspected, but angular PMI
  export from a Model is not supported yet.
- **Arithmetic drops allowances.** A direct alias keeps the tolerance. An
  arithmetic result is nominal, and the compiler warns that it dropped an
  allowance. If the result is a new requirement, give it its own `tol`. There is
  no inferred interval propagation and no tolerance-stack certification in
  scalar arithmetic; assembly stack-ups are a separate, explicit check (see
  [checks](checks.md#tolerance-stack-ups)).

Requirements travel through Records, Template parameters and Feature arguments
and locals:

```firmament
Record BoreSpec { diameter: Length }
Static production: BoreSpec { diameter: 8mm tol +0.10mm -0.05mm }

Template<spec: BoreSpec> Model PlateFamily {
  units: mm
  Feature Drill(spec: BoreSpec) -> Hole<Shaft> {
    let inspection: Length = spec.diameter
    return Hole<Shaft> {
      on: +Z
      center: Point2(0mm, 0mm)
      diameter: inspection
      end: ThroughAll
    }
  }
  Box Body { size: [40mm, 30mm, 8mm] }
  Modify Body { Feature Mount = Drill(spec: spec) }
  Pmi { HoleDiameter MountSize { target: Mount dimension: spec.diameter } }
}
Model ProductionPlate = PlateFamily<spec: production>
```

Passing a scalar field or a whole Record keeps the requirement, as do nested
Records, `with` overrides, Template defaults and nested specialization. Feature
locals stay local: PMI in the enclosing Model names a Static or Record value it
can see. `validate --json` reports where each requirement came from and how it
was bound.

Where tolerances are not accepted:

- inline on a geometry field (`diameter: 8mm tol 0.1mm` rejects; name the value
  with a Static or Record field instead);
- in Table cells and other collection elements;
- in scalar positions of domains that take their inputs through typed Templates,
  such as Profile/Compose recipes, Sweep and WireForm. These reject unsupported
  scalar consumers rather than discarding the allowance.

## Conditions: `Concept` and `Require`

A predicate `Concept` is a named yes/no check over compile-time values. A
bundle `Concept` names several checks, each with a label. `Require` applies one:

```firmament
Concept Positive(value: Length) => value > 0mm

Concept PlateRequirements(width: Length, height: Length) {
  positiveWidth: Positive(width)
  positiveHeight: Positive(height)
  aspect: width >= height
}

Template<width: Length, height: Length> Model Plate {
  units: mm
  Require dimensions => PlateRequirements(width, height)
  Box Body { size: [width, height, 5mm] }
}
Model Product = Plate<width: 40mm, height: 20mm>
```

- Defining a Concept checks nothing; applying it does. `Concept AlwaysFalse => false`
  is legal until a `Require` uses it. Definitions are type-checked even when
  unused.
- `Require` works in Templates and directly in a mechanical Model with literal or
  Static inputs. It runs before any geometry is built.
- Predicate parameters are scalar `Length`, `Angle`, `Time`, `Int`, `Float`,
  `Bool` or `String`. Calls may be positional or named. Pass Record members, not
  whole Records.
- A bundle's labels name the failed check in the diagnostic, which beats a long
  chain of `&&`. `&&`, `||`, `!`, comparisons and dimensional arithmetic are all
  available, and every operand must resolve and type-check even if it would not
  change the answer.
- Numeric predicate expressions can use the scalar intrinsics
  `Pow`, `Sqrt`, `Sin`, `Cos` and `Tan` with their usual unit rules.
- Zero-argument predicates can be referenced by name or called with `()`.
- Toleranced inputs are checked at their nominal values. This is not an interval
  proof.

Concepts are not runtime functions, do not convert units, cannot query arbitrary
geometry, and are not a constraint solver.

## Structural contracts

A structural `Concept` lists the typed members its instances must provide.

```firmament
Concept Bounded { Bounds: Box3 }
Concept Planar { TopPlane: Plane }
Concept PlateContract : Bounded && Planar { }
```

Use `type T satisfies PlateContract` to constrain a Template parameter.
Use `Instance Design: PlateContract` to check one value. Composition with
`&&` accepts identical shared members and rejects conflicting types, missing
contracts and cycles. An instance publishes exactly the members of its
contract. To publish more, compose a larger contract. Member names are
case-sensitive. Concept names resolve within the part being compiled.

## Contract instances

Choose a `Record` when you own the shape of the data. Choose an `Instance`
when a consumer specifies the members it needs. For example, the CNC shop
stores cutting data in a Record and connects a cutter to that data in a
`ToolAssembly` instance.

The [mounting plate](../../../../fixtures/Canonical/Concepts/instance-variant.firmament)
defines a contract for a box, a plane and mounting points. Inside the
Template, the derived design replaces just the box.

```firmament
Instance Seed: MountingPlateContract {
    Bounds: Box3 { size: [60mm, Height, Thickness] }
    TopPlane: Bounds.Face(+Z)
    MountPoints: Grid {
        within: Bounds.Face(+Z).Inset(10mm)
        columns: 1
        rows: 1
    }
}
Instance Design = Seed with {
    Bounds: Box3 { size: [Width + 2 * Thickness, Height, Thickness] }
}
```

`Seed` keeps its 60 mm width. `Design` adds one plate thickness on each
side of the requested width. With a 64 mm width and 8 mm thickness,
the finished plate is 80 mm wide. The inherited `TopPlane` and `MountPoints`
use the new bounds. The compiler checks the result against the same
contract, including instances that nobody uses.

- Name a typed source in the same scope. Repeat its contract if useful,
  as in `Instance Design: MountingPlateContract = Seed with { ... }`.
- Replace whole fields by name. Unknown and duplicate names produce errors.
  Chains may contain up to 64 declarations and must be acyclic.
- For a named Template specialization, [derive another family member](reuse.md#derive-a-variant-with-with)
  by overriding its Template arguments. This preserves its requirements.
- `Concept Struct Name: Contract` remains valid, including as the source
  of an instance variant. Bare `Struct` still defines reusable construction.

### Expressions in spatial members

Both `Instance` and `Concept Struct` accept arithmetic in spatial fields.
Use Template inputs, checked numeric `Static` values or numeric members of
the same instance. A member can refer to a later member. Local names take
precedence over outer values and cycles are errors. A contract-backed box
cannot carry a tolerance from a `Static` input, so the compiler rejects that
case.

| Field | Example | Required result |
| --- | --- | --- |
| `Box3.size` | `[Width + 10mm, Height / 2, Thickness]` | Three positive lengths |
| `Plane.origin` | `[0mm, 0mm, Thickness / 2]` | Three coordinates in mm. Bare numbers use mm. |
| `Plane.normal` and optional `up` | `[Cos(Angle), Sin(Angle), 0]` | Three unitless components |
| `Grid.within` | `Bounds.Face(+Z).Inset(2.5mm * Pow(2, 2))` | A nonnegative inset that fits the face |
| `Grid.columns` and `rows` | `Count + 1` | Positive `Int` values, at most 1,024 points total |

Each result must be finite. Division produces a floating-point result for
two integers, so `4 / 2` cannot serve as a grid count. Use `2` or an
integer expression instead.

## Construction data: `Concept Struct`

Use `Concept Struct layout on XY` for an open group of guides or a frame.
It can publish the members the design needs without declaring a contract.
Inside a layout, write plain `Rect2`, `Circle2` and other guide declarations.
Older spellings such as `Concept Circle2 circle { ... }` bind to the same
shapes with the same fields.

## Engineering interfaces: `Semantic`

`Semantic Name { ... }` groups references that consumers can name, such as a
mounting `DatumFrame` and a toleranced `Dimension`. It is usually published
through `expose`, or attached to an assembly occurrence. A Semantic is not a
second body, not a free-form metadata bag, and not a way to recognize arbitrary
BRep faces. Published values keep their types and source identity.

PMI selects which requirements to export; a Semantic alone exports nothing as
PMI. [Assembly authoring](../../firmament/assembly-authoring-foundation.md)
explains ports and placement.

## Paths

`Path` is an ordered chain of construction segments, open or closed. It creates
no material. An open Path can guide a Sweep; a Profile traced from a Path must be
closed. `Concept Path Name { ... }` is an older spelling of the same thing. See
[profiles](profiles.md).
