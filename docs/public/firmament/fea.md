# Linear-elastic FEA

The default solid FEA path is `Analysis LinearElastic` with the `LinearElasticIsotropic` material model. It supports a native body or bounded canonical `inlineSTEP`, catalog material lookup, `Fixed` component constraints, total-resultant `Force`, requested displacement/strain/stress/reaction results, and an explicit vector-lattice resolution.

Each lattice cell is a trilinear hexahedron enhanced with nine internal incompatible modes, condensed out of the global system. A plain trilinear cell cannot bend without spurious shear, so it reports deflections far below the true value on slender parts; the enhanced cell follows beam theory to a few percent with one or two cells through the depth. On a cut cell the modes are corrected over its occupied part, so constant strain is still reproduced exactly. `MechanicsSolveOptions.IncompatibleModes = false` restores the plain cell for comparison.

A cell the surface cuts is integrated with a 27-point rule fitted to the moments of its occupied part, so every stiffness term of the cell is integrated as it is over the true region rather than over a staircase of sub-cells. The moments come from bisection toward the surface: where the surface crosses a small box as one nearly flat sheet, the box is clipped to a plane, with a quadratic correction when the surface curves; edges, corners and thin walls bisect further. A flat cut is placed to about a millionth of a cell, including where other faces of the body lie on the lattice. A body at any orientation to the lattice therefore carries uniform stress exactly up to small errors along its edges; a bar rotated off all three axes stays within 0.1% of the exact displacement field. Classification of an imported STEP body is the costly step, hundreds to a few thousand point queries per cut cell, and runs in parallel across cells. `CutCellQuadraturePerAxis` sets the density of the occupied sample points used to read stress inside cut cells, not the stiffness integration.

Stress is recovered by a weighted least-squares fit over the cells around each node, using the quadrature points of every cell at least a fifth full. Slivers of cut cells are left out because their strain is poorly determined. Values between nodes are trilinear. `RecoveredPeakStress` and `maxVonMises` report the largest von Mises value of this field over material points: nodes inside the body, cut-cell quadrature points and points located on the surface. Because the field is continuous, the peak's value and position depend on the solution rather than on where cell centres fall, and a refinement study can judge it. Under refinement the recovered peak approaches a stress concentration from below. On a finite plate with a central hole ([`hole-plate-tension.firmament`](../../../fixtures/Canonical/FEA/hole-plate-tension.firmament)) a uniform lattice with four cells per hole radius reads about 11% low, and about 7% low at six; [adaptive refinement](#refine-where-the-stress-concentrates) reaches 3% with a tenth of the unknowns. A peak that keeps rising under refinement marks a singularity, such as a sharp re-entrant corner or the edge of a fully clamped face.

### Linear and quadratic cells

`aetheris fea part.firmament --cells quadratic` solves with twenty-node cells. The default is `linear`, with eight nodes.

- A linear cell holds nearly constant stress, so peaks read low until several cells fit in the radius of a hole.
- In a quadratic cell stress varies linearly. It is read from the cells directly and averaged where they meet.
- On one lattice, quadratic cells have three to four times as many unknowns. Use a coarser lattice: they need far fewer for the same peak.

Add `--adapt` to refine at the peak. On the plate with a hole in `fixtures/Canonical/FEA`, whose peak is about 31.4 MPa:

| Cells | Starting lattice | Unknowns | Peak |
| --- | --- | --- | --- |
| Linear | 40 × 20 × 2 | 7,704 | 22.1 MPa |
| Linear | 80 × 40 × 4 | 49,260 | 28.1 MPa |
| Linear, `--adapt` | 60 × 30 × 3 | 24,627 | 30.6 MPa |
| Quadratic | 40 × 20 × 2 | 27,636 | 30.5 MPa |
| Quadratic, `--adapt` | 24 × 12 × 1 | 9,228 | 31.3 MPa |

`--cells` applies to solids. Shell and plate modes have their own elements.

The solver factors the constrained system directly (sparse Cholesky, minimum-degree ordering) and falls back to Jacobi-preconditioned CG when the factor would be too large or the system is not positive definite; `SolverConvergence.Method` records which ran.

Helios can run the solid and layered examples locally. From Design choose **FEA**, select the study and choose **Run analysis**. The web SDK exposes `draftFea(source)` for an editable copy and `solveFea(source)` for a single-grid solve. It returns separate nodal motion in mm and recovered stress in MPa. Use the CLI for qualification, STEP and shell studies.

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

The A36 witness [`material-resolved-cantilever.firmament`](../../../fixtures/Canonical/FEA/material-resolved-cantilever.firmament) is a 100 × 30 × 15 mm beam under a 500 N tip load. At `Lattice: [16, 2, 2]`, Preview 3 reports `25.0619 µm`; Euler–Bernoulli beam theory with the catalog's 200 GPa modulus predicts about `24.7 µm`. This is a narrow sanity comparison, not a general accuracy claim.

Native selectors preserve the body identifier: the example uses `Beam.face(-X)` and `Beam.face(+X)`. Imported selectors use AP242 identity such as `body.face(#170)` after bounded inline import. [`inline-step-cantilever.firmament`](../../../fixtures/Canonical/FEA/inline-step-cantilever.firmament) is a supported imported example. Arbitrary imported containment is not promised; affected bodies fail loudly with `firmament-analysis-inline-step-containment-unsupported`.

## Perforated stock and distributed boundaries

For a Box, use named `Hole<Shaft>` cuts with `On: +Z` or `On: -Z` and
`End: ThroughAll`. For a rectangular XY Compose in mm, use a straight
four-sided Base and through shafts or `Slot<Capsule>` cuts. The analysis
origin is at the stock's minimum corner. Keep positive material between
openings and around the outside. The solid solver accepts rotated slots.
Use side faces for loads and restraints on slotted or multiply drilled stock.
The broad faces would require integration around every trim. Blind cuts,
side drilling, recesses and edge finishes remain outside this native path.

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
- A `Bearing` takes one shaft.

On an imported part, declare the body with `InlineStep Source { path: "..." }`
and name its faces as `Source.face(#170)`.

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

`--adapt` replaces the single solve with an adaptive study. After each solve every occupied cell is judged, and the higher utility wins:

- **Refine at the peak.** A cell touching the peak recovered stress is split first, since the peak is the quantity being resolved.
- **Refine.** Scores the cell's share of the largest error indicator (the energy norm of recovered minus element stress) and, squared, its share of the peak stress, less a small cost per level.
- **Keep.** Scores a fixed threshold.

Splitting is refused at the maximum level and once the degree-of-freedom budget is spent; cells are offered in order of value. Split cells are halved in each axis, neighbouring occupied cells differ by at most one level, and a node on the face or edge of a larger neighbour follows that neighbour's field, so the mesh stays conforming.

```powershell
aetheris fea fixtures/Canonical/FEA/hole-plate-tension.firmament --adapt
aetheris fea part.firmament --adapt --adapt-levels 5 --adapt-budget 400000 --json
```

Each cycle prints its unknowns, cells, deepest level, peak, strain energy, global error estimate and the number of cells refined; `adaptive.cycles` carries the same rows with the leading decisions. The study is `converged` when the peak and strain energy change less than 2% and 0.5% in a cycle that followed refining the peak's own cells; a peak that stops moving only because nothing near it was refined does not count. It stops `unresolved` at the cycle limit (8), at the maximum level (`--adapt-levels`, default 4, at most 6) or at the budget (`--adapt-budget`, default 250,000). When the peak keeps growing by a similar factor each cycle while the energy has settled, the stop reason names the likely cause: a stress singularity, such as the edge of a fully clamped face or a sharp re-entrant corner, where no mesh gives a finite answer.

| Fixture | Uniform lattice | Adaptive |
| --- | --- | --- |
| Plate with a central hole | 29.2 MPa at 109,000 unknowns | 30.4 MPa at 9,500 unknowns, converged |
| Pin-loaded plate | 4.26 MPa at 63,000 unknowns, still rising | 4.40 MPa at 6,100 unknowns, converged |
| Clamped cantilever | rising | rising into the clamped edge, unresolved |

Adaptive refinement applies to the solid lattice and does not combine with `--qualify`. It writes no Abaqus deck, because the exporter describes the unrefined lattice. A STEP body refines more slowly than an analytic one, because each new cut cell is classified against the imported surfaces.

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
