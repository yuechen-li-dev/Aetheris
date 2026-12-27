# Built-body DFM: MinimumFeatureSize and concave tool radius

## What changed

- Manufacturing policies gain two checks on the finished body (`FirmamentBuildAndExport.BuiltDfm.cs`).
  Both `BuildFile` and `CompileSourceCore` run them after `ExportSource`.
  - `MinimumFeatureSize` (any policy contract). Each face's width, 2·area/perimeter, uses the exact
    boundary-integral area. Each edge's length uses the sampled polyline. A violation fails with
    `firmament-v2-dfm-feature-below-process-resolution`.
  - `MinimumToolRadius` (CNC). Concave cylinders, spheres and tori (tori judged by tube radius) below the
    cutter radius fail with `firmament-v2-dfm-concave-radius-below-tool-radius`. This covers rounds and
    bores, not just `Hole` declarations.
- `Model` documents can now publish a policy as a top-level `Concept Struct X: <PolicyContract>`.
  Before this change, such a declaration passed conformance and was then **silently ignored**: concept IR
  is materialized only for the Struct/Box document path. `ConceptIrResolver.TopLevelDataInstances` reads
  these declarations, and `FirmamentManufacturingPolicyResolver.Resolve(..., source)` falls back to them.
  The pre-build hole check (`FirmamentV2DfmEnforcement.Validate`) still sees only the Struct path. For a
  Model document, the built concave-radius check covers the same holes.
- Runtime bodies may carry no pcurves. When any face lacks one, the check traces pcurves on a clone
  (`BrepPcurveRecovery.Populate`), so the face areas are exact.
- Faces are named by their correspondence `StableId` (`'Dome'`, `'Rim'`), not by the construction they
  trace (`Layout.Ball`).

## Evidence

`BuiltBodyDfmTests` (Suite Language, 6 tests):

- The domed post with ρ = 3.999 mm builds when there is no policy.
- The same post fails under CNC `MinimumFeatureSize 0.05mm`. The 'Dome' cap is about 5 µm wide, and the
  Rim/Dome edge is 0.031 mm long.
- ρ = 3.9 mm passes the same policy.
- A 1.5 mm hole fails `MinimumToolRadius 1mm` with "concave with radius 0.75 mm". A 4 mm hole builds.
- A policy that declares neither member checks nothing.

The face areas were checked against closed forms. The base is 16π. The ρ = 3.999 dome cap is 7.84e-5 mm²,
which matches π·(0.001·5/1.001)².

Lane: `affected --include-slow`: 20 projects, 1 failed (Firmament.Tests 4528/4530). The 2 failures were
`AssemblyKinematicsX0Tests.ExternalStepDefinitionsStaySharedWhenPoseChanges` and
`AssemblyGlbExportTests.PlanetaryGlbHasClosedOutwardWheelsAndRoundAnnulus`. They are known to fail only under load
(the second is already in `usd-brep-web-export.md`). Neither reproduced: 2/2 alone, and the Assembly suite 492/492.

## Verdict

The near-limit round stays legal geometry. A document that declares a process now cannot ship a part with
faces or edges finer than that process resolves, or with concave radii tighter than its cutter. Documents
with no policy, such as benchmarks and geometry studies, are not checked.
