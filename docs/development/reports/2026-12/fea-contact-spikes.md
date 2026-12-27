# FEA contact spikes 1 to 5

The pre-implementation spikes of `docs/development/proposals/fea-named-regions-and-assembly-analysis.md`. This is spike
code: nothing here is reachable from Firmament or the CLI. Spike 6 (Spring as a connector) was dropped from this round.

| Spike | Result |
| --- | --- |
| 1. Component-released coupling | `Bonded`, `Sliding` and `Pin` work, `Pin` across a running clearance too |
| 2. Contact census | Done; it changed the contact design |
| 3. Region as a port | Works through placement, Templates and Pattern entries; Subassembly aliases need a parse-time capability |
| 4. Contact-force recovery | Forces within 1 % on every mesh, where local stress is 11 to 109 % off |
| 5. Part materials | Decision proposed: a `structural` reference on the existing `Material` declaration |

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

Production finding, fixed later in `fea-cut-plane-precision.md`, which also brings these witnesses to 1e-7 or better:
- `FittedCutRule` places a cut plane to about 1e-3 of a cell, because of the 7 bisections. That is a 3.0e-3 volume
  error on an axis-aligned planar cut.
- A cell whose body face lies on its own boundary gets Boundary labels. `TryPlanar` refuses it and the rule falls back
  to the depth-4 staircase.
- The earlier cut-cell report's claim of round-off volume for an oblique half-space therefore holds only when the cut
  lands on a bisection point.

### `Pin`, with running clearance

`Aetheris.FEA.Tests/PinCouplingSpikeTests.cs`. P = I − t tᵀ on a cylinder, t circumferential: radial and axial motion are
continuous and spin is released. The quadrature splits the cylinder wherever either body's surface crosses one of its own
cell planes. The spike covers Z-axis cylinders only.

**Bridging the gap.** The proposal said to map points radially from one surface to the other. That is wrong: each body
is then evaluated at a different point, so rigidly tilting the whole pair by ω opens a false axial jump of ω·gap. The
spike evaluates both bodies at the same mid-gap point, extending each cut cell's own basis over half the gap. A rigid
motion of the pair then has no jump by construction.

| Energy of a motion, relative to a radial offset | gap 0 | 0.2 mm | 0.4 mm |
| --- | --- | --- | --- |
| Lug spins on the shaft | round-off | round-off | round-off |
| Whole pair tilts, mid-gap | round-off | round-off | round-off |
| Whole pair tilts, radial mapping | round-off | 4.0e-4 | 1.6e-3 |

| Test | Result |
| --- | --- |
| Hinge lever, load (30, −100, 20) N, gaps 0, 0.2, 0.4 mm | Pin force balances load and roller to about 1e-11 N; moment about the axis under 3e-15 N·m; shaft and lug each balance |
| Free spin | Not positive definite with `Pin` and no roller; definite with a roller, and with `Bonded` |
| `Sliding` on a cylinder | Spin and axial slide both free |
| Equal biaxial tension through a pin, no gap | 1.2e-4 of edge travel at 1 mm cells, 2.1e-5 at 0.5 mm |
| Same, with a gap in a 5 mm radius | 1.0 %, 2.0 %, 4.3 % at 0.1, 0.2, 0.4 mm |
| Gap up to twice the cell size | Sparse Cholesky succeeds, so the system stays positive definite |

Two limits:
- **The gap costs about half of gap/radius in displacement near the joint, and refining does not remove it** (5.4 % at
  0.4 mm with 0.5 mm cells). It is 4 % for a 0.4 mm gap on a 10 mm pin, and would be about 0.5 % for the V8's 0.2 mm on a
  44 mm crankpin.
- **`Pin` pulls as well as pushes.** On the clamped lug the far side of the bore carries as much tension as the loaded
  side carries compression. A real pin with clearance carries none. The pin force is usable; bearing stress at the bore
  is not, and `Pin` is stiffer than the real joint.

**Verdict.** Success. Component-released coupling is stable on cut cells, balances to the solver residual, and detects
mechanisms. With the shipping volume rule the fields are as accurate as that rule, not exact.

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
| Families after collapsing Pattern entries and indices | 29 |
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
   - The coupling must bridge a gap of 0.2–0.4 mm between non-coincident surfaces. Spike 1's `Pin` section shows how.
4. **Seats can open with motion.** A `Seated` contact across a moving joint must be checked at the pose being analysed.
   At the compiled configuration it is reported, not rejected.
5. **The lint must say what it could not see.** Pairs involving free-form surfaces have to be counted as "not analysed".
   Cam–follower contact is there and invisible to an analytic finder.

**Verdict.** Success, with design changes. These are written into the proposal.

## Spike 3: Region as a port

`Aetheris.Kernel.Firmament.Tests/Assembly/RegionPortSpikeTests.cs`. There is no Region syntax yet, so the authored port is
a placeholder and the part materializer supplies a `BoundaryRegionCapable` value bound to exact faces. That is the order a
real Region would arrive in: its name at parse, its faces only once the body exists.

- **Placement keeps the faces.** A placed occurrence shares its definition's topology, so the definition's FaceIds read
  directly on the occurrence body. No remapping is needed.
- **Templates** get one region identity per specialization, shared by that specialization's occurrences.
- **Pattern entries** are addressable by key (`Many.Posts.M.P.Wall`).
- **Subassembly aliases reach the right faces but lose the capability.** Public ports are resolved at parse, so the alias
  keeps what the port was then. A Region must therefore publish `BoundaryRegionCapable` at parse and bind faces later;
  consumers follow the alias to the binding, as closures and springs already do.
- **A contact cannot be a Mate.** A Mate binds Region roles correctly today, but every Mate counts as a placement driver,
  even when its Interface lowers nothing (`assembly-placement-authority-conflict`). `Interface<Contact>` needs its own
  record in the assembly IR.

Not covered: turning `faces:` and `feature:` into FaceIds on a native body. That is milestone A1's own work.

**Verdict.** Success, with two constraints on the implementation.

## Spike 4: contact-force recovery

On a statically determinate joint the total is exact on any mesh, so it says nothing about convergence. This case clamps
the lug at its far end, so the pin's share of 100 N depends on stiffness. The reference is the 0.8 mm mesh, not an exact
solution.

| Cell (mm) | Pin force (N) | off | Radial stress at its peak, off |
| --- | --- | --- | --- |
| 4.00 | −41.31 | 0.75 % | 109 % |
| 2.67 | −41.38 | 0.92 % | 29 % |
| 2.00 | −41.11 | 0.27 % | 58 % |
| 1.60 | −41.14 | 0.35 % | 11 % |
| 1.33 | −41.04 | 0.10 % | 46 % |
| 1.00 | −41.03 | 0.07 % | 17 % |
| 0.80 | −41.00 | reference | reference |

Each body balances to 3e-8 N or better on every mesh. The stress is raw and pointwise in cut cells, with no recovery, so
it jumps as the lattice moves across the bore.

**Verdict.** Success. `ContactForce` is the result to size pins, bolts and welds from.

## Spike 5: part materials

Nothing was built; this is a survey and a proposed decision, written into the proposal.

- Fixtures mix catalog paths, quoted paths and free text (`Oak`, `ABS`, `"6061-T6 aluminum"`).
- Assemblies already have `Material Steel { identity; appearance }` with a per-occurrence selection. It carries no
  mechanical properties, on purpose.
- FEA already resolves a catalog path, or takes an inline block, and rejects unknown names.
- The structural catalog has four materials: Aluminum 5052-H32 and 6061-T6, Steel ASTM A36, and Stainless 304. The
  proposal's examples cited two that do not exist (`Steel.A36`, `Steel.4140`).

## Lanes

- Spikes 1 (planar) and 2: `affected --include-slow`.
- The rest: `affected --include-slow --jobs 1`, 8 projects, all passed.

With projects in parallel on two cores the same lane failed twice, in Assembly export tests that differ from run to run:
`Display tessellation exceeded the bounded execution budget`. It also fails with the new tests excluded (one run in four),
so these spikes did not introduce it, though the extra FEA load makes it likelier. The cause is that
`DisplayTessellationExecutionBudget` allows 5 s of elapsed time, which includes time spent waiting for a core. The GLB and
USD exporters use the same budget, so an export on a loaded machine can fail the same way. Not changed here.
