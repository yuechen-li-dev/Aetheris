# Concept points and Functions

Implemented: keyed local `Points<Point2>` / `Points<Point3>` collections and pure,
expression-bodied typed `Function` declarations. Functions always evaluate
during compilation. There is no `Comptime` keyword or runtime execution.

## Nut crossings

```firmament
Concept Struct NutLayout {
 Points<Point2> Crossings {
  Keys: [String0, String1, String2, String3, String4, String5];
  Linear {
   Start: Point2(-18mm, 0mm);
   Step: [7.2mm, 0mm];
  }
 }
}
```

The six points are local millimeter coordinates. Named references such as
`NutLayout.Crossings.String0.X` and `.Y` resolve to checked scalar values.
`NutLayout.Crossings.String0` resolves to `Point2(-18mm,0mm)`; `.Position` is
an equivalent explicit point projection. A Point2 has no Z coordinate.
Moving the nut does not change this scaffold. A physical placement must name
the frame that gives these local coordinates their spatial meaning.

Function expressions and point-recipe fields use explicit semicolon terminators
in this bounded grammar.

Manual collections use `Key: Point2(...);` or `Key: Point3(...);` members:

```firmament
Concept Struct Supports {
 Points<Point3> Seats {
  Bass: Point3(-18mm,0mm,2mm);
  Treble: Point3(18mm,0mm,2mm);
 }
}
```

## Explicit stations along a line

An alternative Linear recipe declares independent, keyed distances rather than
equal pitch. It produces the same Point2/Point3 collection:

```firmament
Concept Struct FretboardLayout {
 Points<Point2> InlayPositions {
  Linear {
   Start: Point2(0mm,0mm);
   Direction: [0,-1];
   Stations {
    Fret3: 84.2mm;
    Fret5: 143.5mm;
    Fret7: 196.4mm;
    Fret9: 243.5mm;
    Fret12: 304.7mm;
    Fret15: 356.1mm;
    Fret17: 385.8mm;
    Fret19: 412.2mm;
    Fret21: 435.7mm;
   }
  }
 }
}
```

Each station computes `Start + normalized(Direction) * Distance`. Direction is
a nonzero dimensionless vector with the same dimensionality as the collection.
Distances are finite Length expressions; negative distances and explicitly
coincident stations are permitted. Keys are unique identifiers. Declaration
order supplies ordinals; stable identities depend on keys, so reordering does
not reassign positions. Keys/Step and Direction/Stations are mutually exclusive.
The existing 1024-point per-collection and 4096-point total bounds apply.

Guitar station distances are authored at **0.1mm resolution**, following the
default physical authoring convention when no tighter tolerance is stated.
Rounding to a tenth moves an old station by at most 0.05mm. This convention
does not round compiler intermediates or change kernel numerical tolerances.

The Board template publishes its top-surface marker frame:

```firmament
Expose {
 Semantic MarkerOrigin {
  DatumFrame Frame = [0mm,658mm,H] x [1,0,0] y [0,1,0] z [0,0,1];
 }
}
```

Inside GuitarNeck, consume stations using the existing Pattern and Placement:

```firmament
FrameTransform InlayDatum { From: GuitarNeck.Rosewood.MarkerOrigin.Frame; }

Pattern PearlInlays Over FretboardLayout.InlayPositions {
 point => <Part Inlay = Panel<L:25mm,W:12mm,H:0.3mm,R:1mm>>
  Placement {
   From: BottomSeat.Frame; To: InlayDatum.Frame;
   TranslateLocal: [point.Position.X,point.Position.Y,0mm];
  }
 </Part>
}
```

Collinearity follows from the recipe, and seating/orientation follows from the
board-owned frame. Moving or rotating that board carries its inlays. This is
datum seating; footprint containment and recessed pearl pockets are separate
geometry concerns. The current inlays remain decorative panels on the board.
Inspection preserves the authored Stations recipe and keyed point coordinates;
ordinary pattern inspection supplies occurrence associations and provenance.

## Stations along a Concept guide

Use `Along` when a line or arc already defines the layout. A station is a
Length measured along the guide from its `from` point. A `Pattern` can use
the resulting keyed points like any other point collection.

```firmament
Model MountingPlate {
    units: mm
    Concept Struct Layout {
        Point2 First { position: [-25mm, 0mm] }
        Point2 Last { position: [25mm, 0mm] }
        Line2 DrillRow { from: First; to: Last }
        Points<Point2> Sites {
            Along {
                guide: DrillRow
                Stations { Near: 5mm; Far: 45mm }
            }
        }
    }
    Profile Footprint = Rect2 { center: [0mm, 0mm]; size: [60mm, 20mm] }
    Compose Plate { Base Blank { profile: Footprint; from: 0mm; to: 8mm } }
    Feature Drill(site: Point2) -> Hole<Shaft> {
        return Hole<Shaft> { on: +Z; center: site; diameter: 4mm; end: ThroughAll }
    }
    Modify Plate {
        Pattern Mounts over Layout.Sites { site => Drill(site: site) }
    }
}
```

Use a `Line2` or a counterclockwise `Arc2` defined in the same unplaced
`Concept Struct`. Stations can land anywhere between the guide's endpoints,
including the endpoints. A collection can contain several `Along` blocks,
with unique keys across the collection. Editing the guides moves the
evaluated points and preserves their keys. The guides produce no material
geometry. The [CTC-04 fixture](../../../fixtures/Regression/Decompile/ctc-04.firmament)
uses five guides for the perimeter bolt layout and reuses one drill row
for both rails.

## Spherical point layouts

`Polyhedron<N>` generates keyed `Points<Point3>` from the vertices, edge
midpoints, or face centers of a regular polyhedron. It projects the selected
sites radially onto a sphere of the given positive `radius` about the origin.
The supported face counts are 4, 6, 8, 12, and 20. List each desired sample
type once in `samples`.

```firmament
Concept Struct Layout {
  Points<Point3> Sites {
    Polyhedron<20> {
      radius: 10.6mm
      samples: [Vertices, EdgeMidpoints, FaceCenters]
    }
  }
}
```

This layout generates 12 vertex, 30 edge, and 20 face sites. The keys are
stable when the radius changes. The [golf-ball fixture](../../../fixtures/Regression/Boolean/BrepBench/golf-ball.firmament)
passes `Layout.Sites` to a `Pattern` that places one spherical pocket per site.

## Equation-driven frets

```firmament
Function FretDistance(n: Int, scale: Length) -> Length =
 scale * (1.0 - Pow(2.0, -n / 12.0));
Function FretWidth(distance: Length) -> Length =
 42mm + 13mm * ((distance + 2mm) / 540mm);

Concept Struct FretboardLayout {
 Points<Point2> Positions {
  Series {
   Index: n;
   First: 1;
   Count: 22;
   KeyPrefix: Fret;
   Position: Point2(0mm, -FretDistance(n,628mm));
  }
 }
}
```

`first` and `count` define checked integer bounds. Part and assembly recipes
resolve checked Static/Record inputs and specialized Template inputs through the
shared lexical binder. Function parameters and the Series index shadow unrelated
Statics with the same name. Pass design values explicitly to pure Functions.
See [Patterns](patterns.md#helios-layout-recipe-instances) for source-preserving
visual editing, evaluated keyed rows and full-project Preview/Apply.

The example produces Fret1 through Fret22, in ascending index order; Fret12 is
exactly `[0mm,-314mm]`.
The authored recipe and each point's key, ordinal, dimensionality, coordinates
and stable identity remain in inspection evidence.

The guitar consumes the series with the existing assembly Pattern syntax:

```firmament
Pattern Frets Over FretboardLayout.Positions {
 point => <Part Fret = Panel<L:FretWidth(-point.Position.Y),W:1.2mm,H:1mm,R:0.5mm>>
  Placement {
   From: BottomSeat.Frame;
   To: FretboardDatum.Frame;
   TranslateLocal: [point.Position.X, point.Position.Y, 0mm];
  }
 </Part>
}
```

In `GuitarNeck`, the placement frame is explicitly derived from the nut:

```firmament
FrameTransform FretboardDatum { From: GuitarNeck.Nut.BottomSeat.Frame; }
```

Occurrences have paths such as `GuitarX0.Neck.Frets.Fret12.Fret`. Changing
scale length moves the keyed occurrences without changing their occurrence
identities. Definition identities still reflect their actual geometry arguments.
Patterns preserve the logical collection name in expanded associations.

## One layout for holes and bolts

A layout may be a Template. Each use has a name, and a Pattern goes over the points of that name:

```firmament
Template<across: Length, count: Int>
Concept Struct BoltCircle {
    Points<Point2> Sites { Series { index: n; first: 0; count: count; keyPrefix: B;
        position: Point2(across / 2 * Cos(360deg * (n + 0.5) / count), across / 2 * Sin(360deg * (n + 0.5) / count)); } }
}

// In a part:
Concept Struct Ring = BoltCircle<across: 68mm, count: 4>;
Modify Body { Pattern Holes over Ring.Sites { p => Drill(center: p) } }

// In the Assembly that bolts it down:
Concept Struct Ring = BoltCircle<across: 68mm, count: 4>;
Pattern Bolts over Ring.Sites { p => <Part Bolt = Bolt<long: 30mm>> Placement { from: Origin; to: World; translateLocal: [p.X, p.Y, 0mm]; } </Part> }
```

- Keep the numbers in one `Record`, and pass it to the parts and through a Subassembly to its parts. Then one change moves both.
- A layout without parameters may stand at the top of the document, for the parts and the Assembly alike.
- Each part and each Subassembly has its own names. Two of them may both have a `Ring` and a `Bolts`.
- The points have no angle of their own in space. Parts that are turned against each other still have to be clocked, with `up` for
  instance.

The [feed section](../../../fixtures/Canonical/Piping/feed-section.firmament) of an engine has all of its flanges on one Record.

## Compilation contract

- Functions have unique names in the compiled source catalog, at most 16
  parameters each, and `Int`, `Float`, `Length`, `Angle`, `Point2`, `Point3` or declared Record arguments/results.
  Calls use positional arguments. Forward calls are permitted; recursive
  dependency cycles are rejected.
- Expressions admit literals, parameters, parentheses, unary signs, arithmetic,
  other declared Functions, dimensionless `Pow(base,exponent)`, and `Sin`/`Cos` with bare radians or explicit deg/rad angles.
  Division is real division, including when both operands are integral.
- Lengths use `mm`, angles use `deg`. Addition/subtraction require matching
  dimensions. Multiplication admits at most one dimensional operand. Dividing
  matching dimensions produces a dimensionless result. `Pow` requires both
  arguments to be dimensionless. Int arguments/results must be integral and
  exactly representable within the checked range ±(2^53 − 1).
- Each collection has 1–1024 points; total expansion is limited to 4096 points.
  Linear keys are unique identifiers, and the step must be nonzero. Series
  indices are nonnegative with checked integer bounds.
- Function catalogs have at most 128 declarations. Evaluation limits are
  32 active Function calls, 10000 AST binding work items per evaluation, 8192 characters
  per scalar expression and 128 nested scalar atoms. Non-finite results fail.
- There are no loops, mutation, recursion, I/O, reflection, host C# callbacks
  or arbitrary source evaluation. New errors use `firmament-concept-points-*`;
  assembly parsing wraps them in `assembly-pattern-invalid` diagnostics.

The shared scalar evaluator owns arithmetic and units. Checked Concept point
recipes project to the existing finite keyed Set frontend; the existing Pattern
expander remains the occurrence expansion authority. Concept collections retain
typed `ConceptIrKeyedPointSetValue` inspection data, are erased before geometry
construction, and contribute no bodies to STEP or display meshes. Point2 is
never silently promoted to Point3.

## Guitar dogfood and evidence

The directly authored `fixtures/Canonical/AssemblyInterfaces/GuitarX0/neck-assembly.firmament`
replaces 22 explicit fret tags and world positions with the declarations above.
The Python witness generator now preserves that module rather than overwriting
its fret authoring. The inlays now use the explicit station recipe and board-owned
marker datum above. Nut crossings feed the [paths](paths.md) of the strings.

CLI inspection, AP242 export and USD export succeed with 91 visible parts and
53 shared geometry definitions. The original fret-series milestone added 23 assembly nodes
(130 → 153 total occurrences); it adds no visible geometry. Comparison against
the previous witness preserves all mesh index arrays. Only fret coordinates
and widths change, by less than 0.000001mm, because the compiler evaluates the
formula at full precision rather than reading six-decimal Python output. These
counts/comparisons describe that earlier milestone. The inlay pattern additionally
adds 10 containment nodes (163 total display occurrences), retains nine visible
inlays and their shared geometry, and moves them only by the authored 0.1mm rounding.

Generated evidence lives under ignored `artifacts/local/concept-points/`:
`inspect.json`, `comparison.json`, `guitar.step`, `guitar.usda`, `display.json`,
focused test TRX/logs and full-suite logs. The reusable qualification fixture is
`fixtures/Canonical/AssemblyInterfaces/AuthoringFoundation/concept-points.firmament`.

Equation-driven curves and typed point/Record Function results are described in
[equation-driven curves](equation-curves.md). Paths through points in space are
covered by [paths](paths.md). Closures and a general
collection programming language remain deferred.

Final qualification: Release solution build passed; 32 focused authoring/guitar
tests passed; the fast kernel lane passed 1004 tests; the serial full solution
gate passed 4160 tests across 20 projects with tests, with 7 existing skips.
The Python generator was syntax-checked without regenerating the authored
witness. The final CLI exports and comparison use the same qualified build.
