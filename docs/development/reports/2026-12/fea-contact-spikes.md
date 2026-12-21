# FEA contact spikes 1 and 2

Spikes 1 and 2 of `docs/development/proposals/fea-named-regions-and-assembly-analysis.md`. Both are spike code: nothing
here is reachable from Firmament or the CLI.

## Spike 1: component-released two-sided Nitsche on cut cells

**What.** `Aetheris.FEA/Mechanics/LinearElasticSolver.ContactSpike.cs` (internal), tested by
`Aetheris.FEA.Tests/ContactCouplingSpikeTests.cs`.
- Each body is discretised exactly as production does it: classification, uniform mesh, fitted cut quadrature,
  aggregation.
- Bodies are coupled by a symmetric two-sided Nitsche term on the shared surface, restricted to a projector P:
  `Bonded` (I), `Sliding` (n nᵀ) or a single component.
  - Flux is the average stress.
  - Penalty is 100·max E / min cell edge.
- The surface quadrature splits the interface polygon along every cell plane of both lattices, then uses a collapsed
  5×5 Gauss rule on each piece.
- `ContactForce` is the recovered Nitsche flux P({σn} − penalty·[u]), with its total, moment and area.

**Witnesses.** All five pass against the shipping solver.

| Test | Result |
| --- | --- |
| Split bar, non-matching cut lattices (8×4×4 and 11×5×3, interface at x = 0.037), `Bonded` | Exact field within 5e-4 (displacement) and 3e-2 (stress); contact force 400 N; clamp reaction −400 N |
| Oblique bonded cut, n = (1, 0.4, 0.3) | Uniform stress passes through within 2e-5 and 1e-3; force 400 N; area 4e-4/nₓ |
| Stacked blocks, `Sliding` | Compression within 1e-3; seat force (0, 0, −900) N; lateral supports carry about 1e-13 |
| Stacked blocks, mechanism check | Dense Cholesky: `Sliding` is not positive definite, `Bonded` is |
| Cantilever split in two and `Bonded` | Matching lattices: 0.000 % from one piece; non-matching cut lattices: 0.654 %; contact force −100 N exact |

**The remaining error is the production volume rule, not the coupling.** A reverted experiment made two changes:
- 40 plane bisections in `FittedCutRule`, instead of 7;
- relabelling boundary points from just inside the cell.

With both changes every coupling witness was exact (2e-8 for the split bar, 2.6e-8 oblique, 5.7e-8 sliding, about 5e-7
in stress). This was not landed, because it shifts every FEA number and the extra bisections cost classification time on
imported STEP.

Production finding, recorded here and not fixed:
- `FittedCutRule` places a cut plane to about 1e-3 of a cell, because of the 7 bisections. That is a 3.0e-3 volume
  error on an axis-aligned planar cut.
- A cell whose body face lies on its own boundary gets Boundary labels. `TryPlanar` refuses it and the rule falls back
  to the depth-4 staircase.
- The earlier cut-cell report's claim of round-off volume for an oblique half-space therefore holds only when the cut
  lands on a bisection point.

**Not done:** `Pin` on a cylindrical interface. It needs curved-surface quadrature. Planar `Sliding` and the single-component
projector already prove component release.

**Verdict.** Success. Component-released coupling is consistent and stable on cut cells, gives exact contact forces, and
mechanism detection works. The proposal's full idealization table stands.

## Spike 2: contact census

**What.** `demos/Aetheris.EditableV8.Tests/ContactCensusSpike.cs`, in two parts.
- A touching-face finder over a compiled assembly:
  - broad phase on boxes;
  - plane–plane pairs must be coplanar with opposed normals;
  - cylinder–cylinder pairs must be coaxial, with gap |ra − rb|;
  - "touching" means a gap ≤ 1e-6 mm; "clearance" means a gap ≤ 0.5 mm;
  - overlap area is estimated by projecting refined tessellation samples of the smaller face onto the other face.
- One test, `V8Census_FindsEveryAnalyticContactAndShowsWhichAreUndeclared`.

**V8 (193 occurrences).**

| Measure | Value |
| --- | --- |
| Contacts found | 182: 81 touching (all planar), 101 clearance fits (all cylindrical, 0.2–0.4 mm) |
| Exactly touching cylinders | 0. Every journal, pin, stem, bore and lobe bore is modelled with clearance |
| Families after collapsing Pattern entries and indices | 30 |
| Coinciding with a declared Mate, joint or placement | 70 of 182 (54 of 81 touching) |
| Undeclared | 112, in 20 families |
| Valve seats touching at the compiled configuration | 14 of 16: two valves are open |
| Face pairs not analysed | 1142, every one involving a B-spline surface (cam lobes, coils): 605 against planes, 537 against cylinders |
| Area accuracy | Crankpin end disc 1518.1 vs π·22² = 1520.5 mm², journal 1960.3 vs 1963.5 mm²: −0.16 %, the tessellation chord deficit |
| Runtime | 16–20 s, unoptimised (linear triangle scans) |

The first version estimated area from the larger face's facets and was off by +54 % (2340 mm² for the pin disc). It was
fixed by refining samples and sampling the smaller face.

The other canonical assembly fixtures are deliberately spaced apart. They have 0 or 1 contacts each, and every one they
have coincides with a Mate, so they say nothing about scale. The bearing module has no materialized geometry.

**What the census changes in the design:**
1. **Contacts are a graph; placements are a tree.**
   - Placement relates each part to its subassembly root or to a Concept axis. Most physical contacts are between
     siblings that nothing relates.
   - The kinematic model also collapses physical chains. For example, the Rod–Piston revolute stands for
     Rod–WristPin–Lug–Piston.
   - So `contact:` on a typed family covers 38 % of the V8. `Interface<Contact>` is the main form, not the exception.
2. **"Declare every contact" is livable only with grouping:**
   - 64 of the 112 undeclared contacts sit inside the cylinder Pattern, and 8 Pattern-scoped declarations cover them.
   - The other 48 are in 12 indexed families (crank webs, main supports, cam lobes). Each family needs a loop or Pattern
     form, otherwise 48 hand-written lines.
   - Without grouping, the V8 needs 112 new lines.
   - `asm check --contacts` should emit ready-to-paste, grouped declarations.
3. **`Journal` and `Guide` are clearance contacts.**
   - The check must take the clearance from the declared `Fit` (or a stated value), not require touching.
   - The coupling must bridge a gap of 0.2–0.4 mm between non-coincident surfaces. Spike 1 only covered coincident
     surfaces, so this is new solver work. The likely route is to map quadrature points radially from one surface to
     the other.
4. **Seats can open with motion.** A `Seated` contact across a moving joint must be checked at the pose being analysed.
   At the compiled configuration it is reported, not rejected.
5. **The lint must say what it could not see.** Pairs involving free-form surfaces have to be counted as "not analysed".
   Cam–follower contact is there and invisible to an analytic finder.

**Verdict.** Success, with design changes. These are written into the proposal.

## Lanes

`python3 scripts/test-lane.py affected --include-slow`, recorded in the commit.
