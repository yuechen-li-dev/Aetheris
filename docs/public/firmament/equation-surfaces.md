# Equation-driven surfaces

Use a `Surface` in a Concept Struct when a point depends on two parameters.
A surface can locate features or support a Panel. Its equation remains available
even if the display or engineering support uses an approximation.

## Try a crown

The [complete crown example](../../../fixtures/Canonical/EquationSurfaces/crown.firmament)
uses a Record for dimensions, places three stations and builds a solid gauge.
Run these commands in the repository root.

```sh
aetheris inspect fixtures/Canonical/EquationSurfaces/crown.firmament --json
aetheris build fixtures/Canonical/EquationSurfaces/crown.firmament --output artifacts/local/crown-gauge.step
```

The crown law is a Function with two dimensionless inputs and a typed design value.

```firmament
Record CrownSpec { span: Length; halfWidth: Length; rise: Length }
Function Crown(station: Float, across: Float, spec: CrownSpec) -> Point3 =
    Point3(spec.span * station, spec.halfWidth * across, spec.rise * (1 - across * across));
```

Inside `Concept Struct Layout`, bind the law using the model's `Design` Record.

```firmament
Surface Hood {
    parameters: [s, t]
    domainU: [0, 1]
    domainV: [-1, 1]
    from: Crown(s, t, Design)
    representation: Exact
}
```

`Layout.Hood.At(0.5, 0.5)` gives `Point3(300mm, 200mm, 33.75mm)`.
The second parameter is halfway from the crown to the right edge. A normalized
spline evaluator would use 0.75 for that same position. `.At` always accepts
authored parameters, including the endpoints. A parameter outside the declared
interval fails. `.X`, `.Y` and `.Z` return lengths. The exported gauge measures
300 × 15 × 33.75 mm. The construction surface itself creates no solid.

## Fit and inspect a twisted strip

The [twist example](../../../fixtures/Canonical/EquationSurfaces/twist.firmament)
uses a rotating span to define a sheet. `Panel Strip { surface: Layout.Skin }`
consumes the named surface. Set `orientation: Back` to reverse the Panel's
orientation while retaining the original equation.

```sh
aetheris inspect fixtures/Canonical/EquationSurfaces/twist.firmament --json
```

Read `equationSurfaces` for the parameter names, domain, equation, representation
and certificate. `inspect` binds the sheet. Ordinary solid validation and STEP
build reject a Panel-only document. Thickness on a Panel is metadata.

## Fields and limits

- Declare up to 32 named surfaces in plain, unplaced Concept Structs. The frame
  is `World` in definition coordinates. Specify `on: World` or omit it.
- `parameters` gives two distinct local Float names in U, V order. `domainU`
  and `domainV` are finite increasing dimensionless pairs.
- `from` returns a Point3 with three Length coordinates. Ordinary typed Functions,
  nested calls and Records are inlined. The surface expression subset admits
  arithmetic, integer `Pow` from −32 to 32, `Sin` and `Cos`. Use radians for
  dimensionless angles or explicit degree/radian quantities. A manufacturing
  tolerance cannot silently disappear into a nominal coordinate.
- `Exact` is the default. The compiler checks polynomial structure up to degree
  three in each parameter, including mixed terms. It constructs a cubic Bézier
  net from corner positions and derivatives. Unsupported exact laws are refused.
- `Approximate` requires a positive `maxDeviation` length. A polynomial with an
  exact lowering can still use it. Otherwise the compiler bounds the position
  error of bilinear interpolation using directional second derivatives. It refines
  each direction up to 129 controls and refuses if the bound exceeds the budget
  or the denominator cannot be separated from zero. Try a smaller domain.
- `interpolationErrorBound` covers interpolation in the mathematical model,
  excluding floating-point roundoff. `maximumSampledPositionResidual` is the
  largest observed position error in mm. Its witness uses normalized U and V.
  `maximumNormalDeviationDegrees` is sampled within spans. It does not constrain
  seam continuity or promise smooth shading. Singular inspection samples block
  a Concept surface. These checks do not establish global injectivity or a
  watertight solid.

See [equation curves](equation-curves.md) for the one-parameter form and
[section chains](section-chains.md) for construction from successive profiles.
