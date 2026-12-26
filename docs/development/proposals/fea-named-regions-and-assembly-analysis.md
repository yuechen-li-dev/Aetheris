# FEA: named regions and assembly analysis

Status: proposal, syntax for review. Nothing here is implemented.

## Is the gap list complete?

The two gaps raised in conversation are real:

1. **Analyses name geometry by selector, not by meaning.**
   - Native bodies resolve only `Body.face(±X)`, plus named bores for `Bearing`
     (`FirmamentAnalysisSemanticProducer`).
   - Imported bodies resolve only raw `body.face(#170)`.
   - A revised STEP file that renumbers entities either fails or silently re-targets a different face.
2. **There is no assembly analysis.**
   - `AnalysisBodyIr` is a single body with a single `material`.
   - Mates carry no structural meaning.

Checked against `reports/2026-12/fea-readiness.md`, its five build items stand as follows.

| Item | Status |
| --- | --- |
| 1 Trustworthy accepted jobs | In code: duplicate condition/restraint ids, `fea-force-imbalance`, `fea-moment-imbalance` (`AnalysisChecks`). |
| 2 Invalid assumptions | In code: `fea-rigid-body-mode`, `fea-no-free-load`, `fea-elastic-range-exceeded`, `fea-large-displacement`. |
| 3 Evidence bound to the run | In code: FEA package manifest (`FeaPackage`). |
| 4 Quantity qualification | Done (`fea-quantity-qualification.md`). |
| 5 Useful envelope | Partly done. Slots, openings, bearing loads and the U-channel are covered. **Open: a measured load–deflection reference set with documented fixture compliance.** |

So the honest list before initial production readiness is three items, not two. The third is validation
work, not syntax:

- **Gap 3: physical reference data.** Every comparison so far is numerical (hand solutions, CalculiX,
  scikit-fem). Engineering sign-off needs a few measured parts.

The numerical items left open in `fea-cut-cell-consistency-and-adaptive-refinement.md` are quality work,
not release blockers:

- the peak near tangential cuts depends on sample density;
- imported B-rep classification is slow;
- the fitted rule is first order at edges.

## A. Named regions

One naming construct, `Region`, owned by the geometry. Analyses, PMI datums and assemblies all consume
it. A region name is a claim about the geometry, and the compiler checks it. Raw selectors stay
available as the escape hatch.

### Native parts

```firmament
Model PinPlate {
    units: mm
    Box Plate { size: [100mm, 50mm, 10mm] }
    Modify Plate {
        Hole<Shaft> Pin { on: +Z; center: Point2(25mm, 0mm); diameter: 20mm; end: ThroughAll }
    }

    Region Clamp { faces: [Plate.face(-X)] }
    Region Tip { faces: [Plate.face(+X)] }
    Region PinBore { feature: Plate.Pin }           // every face the feature created

    Analysis LinearElastic Pull {
        body: Plate
        material: Standard.Materials.Steel.ASTM_A36
        Fixed Root { region: Clamp; components: [X, Y, Z] }
        Bearing PinLoad { region: PinBore; vector: [400N, 0N, 0N] }
        results: [Displacement, Stress, ReactionForce]
    }

    expose { Region Clamp; Region Tip; Region PinBore }   // reachable from assemblies
}
```

- `faces:` takes any face selectors the Model already resolves:
  - `face(±X)`;
  - profile sides such as `Plate.Side("profile:...")`;
  - another Region (union).
- `feature:` takes a named feature (Hole, Slot, Pocket) and means exactly the faces that feature produced.
- A Region is not geometry. It never changes the body, and it is empty only by error
  (`analysis-region-empty`).
- `region:` in `Fixed`, `Force`, `Pressure`, `Bearing` and `Foundation` accepts a Region name.
  `Datum A { target: Clamp }` accepts one too, so PMI and FEA share the same faces.
- **A Region port is published in two steps.** Its name and `BoundaryRegionCapable` exist at parse, because
  Subassembly aliases are resolved then; its faces are bound once the body exists.
- **A Region is a port.** It carries the existing `BoundaryRegionCapable` (today's FEA regions are already
  produced with it), so an Interface role can require one. It is exposed and aliased through Subassemblies
  like any other `Semantic`. That is what lets section B name surfaces.

### Imported parts

`Recognize` already names imported hole groups. It gains general face kinds:

```firmament
InlineStep Source { path: "bracket.stp"; textSha256: "..."; importTolerance: 0.01mm }
Recognize Source {
    Region MountHole { kind: HoleShaft; stepFaceEntities: ["#764", "#765"]; evidence: { radius: 12.5mm; through: true } }
    Region Base      { kind: Planar;    stepFaceEntities: ["#170"];         evidence: { normal: [0, 0, -1]; area: 6400mm2 } }
    Region Lugs      { kind: FaceSet;   stepFaceEntities: ["#212", "#215"]; evidence: { area: 310mm2 } }
}
Analysis LinearElastic Load {
    body: Source
    Fixed Mount { region: Source.Base; components: [X, Y, Z] }
    Bearing Pin { region: Source.MountHole; vector: [0N, -1500N, 0N] }
}
```

- `Planar`, `Cylindrical` and `FaceSet` join the existing hole kinds.
- **Evidence is checked on every import.** A revised file whose `#170` is no longer a 6,400 mm² plane
  facing −Z fails with `recognize-evidence-mismatch`, and the message names the measured values. That
  check is the point of naming: an upstream change cannot silently move a support.
- `FaceSet` claims no shape, so it requires at least `area`.
- `body.face(#170)` still works. When it is used in an Analysis, the compiler warns
  (`analysis-region-unnamed`) and suggests the matching Recognize line.
- Discovery: `aetheris imported-features inspect` already lists cylindrical groups. It gains planar
  groups. `aetheris fea regions <file> --json` lists every nameable region with its area and normal, so an
  agent writes names instead of entity numbers.

### Results

Every quantity that today keys on a condition id also reports its region name and area: reactions, applied
loads, region stress maxima. A report then reads "reaction at `Clamp`: 400.0 N", not a face path.

## B. Assembly analysis

### Principle: the product states contacts, the analysis states idealizations

An earlier draft put `Connect Seat: Bonded { mate: SeatPin }` inside the Analysis. That draft was not
coherent with the Interface system, for three reasons:

- It duplicated the Interface's job of saying what a relationship means.
- Mates bind frames, axes and dimensions, never faces, so a `Pin` would have had to guess its journal
  surfaces.
- Most real contacts have no part-to-part Mate. In the V8, the head and the sleeve both seat on the Concept
  axis `Layout.Bore`, and nothing relates them to each other.

The revised split:

- **What touches what, and how, is a fact about the product.** It is declared once on Interfaces as a
  **contact**, checked by the compiler, and visible to every consumer: FEA, interference and contact
  lint, drawings.
- **How a contact is idealized is an analysis assumption.** It is declared per Analysis by contact kind.

The word *contact* is the physical relation. *Joint* already means a kinematic degree of freedom
(`AssemblyJointIr`), so it is not reused.

### Declaring contacts

On a placing typed family, a `contact:` field names the two surfaces. They are Region ports, from A.

```firmament
Interface<Revolute> Swing {
    a: Hinge.Pin.Axis.Frame
    b: Hinge.Arm.Eye.Frame
    contact: Journal { a: Hinge.Pin.Shank; b: Hinge.Arm.EyeBore }
}
Interface<Fixed> Seat {
    a: Hinge.Base.Top.Frame
    b: Hinge.Bracket.Foot.Frame
    contact: Seated { a: Hinge.Base.Top; b: Hinge.Bracket.Underside }
}
```

A contact between parts that something else places, like the V8's Concept-seated head on its sleeve, uses a
non-placing typed family. The census (spike 2) shows this is the **main** form, not the exception:
- Placement is a tree: each part is placed against its subassembly root or a Concept axis.
- Contact is a graph: most contacts are between siblings that nothing relates.
- In the V8 only 70 of 182 contacts coincide with a Mate, joint or placement.

```firmament
Interface<Contact> HeadOnSleeve { a: Unit.Head.Underside; b: Unit.Sleeve.Top; kind: Seated }
```

The specialist clause form gets the same thing for contracts like `JournalBoreSeat`:
`Contact Journal Moving.Bore Fixed.Journal;`.

| Kind | Surfaces | Checked at the compiled configuration |
| --- | --- | --- |
| `Seated` | face on face | Normals opposed, gap ≤ tolerance, overlap area > 0 (reported). |
| `Pressed` | cylinder in cylinder | Coaxial, shaft radius ≥ bore radius (interference, consistent with a `Fit` if one is declared). |
| `Journal` | cylinder in cylinder | Coaxial; radial clearance equals the declared `Fit`'s, or a stated `clearance:`. |
| `Guide` | parallel planes or cylinder | Parallel; gap equals the declared or stated clearance. |
| `Fused` | any touching faces | Touching. For welds, adhesive and one-piece parts modelled as two. |

Every cylindrical pair in the V8 is a 0.2–0.4 mm clearance fit; none touches exactly. So `Journal` and `Guide`
are clearance contacts, and their idealizations bridge a gap (see the solver section).

**Contacts across moving joints are checked at the analysed pose.** In the V8, two valves are off their seats at
the compiled configuration. At the compiled configuration, a `Seated` contact whose bodies a moving joint relates
is reported, not rejected. Any other contact that fails is rejected.

**Set form.** `a` and `b` accept lists. The compiler pairs every member of `a` with every member of
`b` that it touches, and `count` is required:

```firmament
Interface<Contact> ShaftWebs {
    a: [CrankWeb1A.Cheeks, CrankWeb1B.Cheeks, CrankWeb2A.Cheeks /* ... */]
    b: [MainJournal1.Ends, Crankpin1.Ends, MainJournal2.Ends /* ... */, Flywheel.Face]
    kind: Fused
    count: 17
}
```

- A different number of touching pairs rejects with `assembly-contact-count-mismatch` and lists the pairs, so a moved
  part can neither drop a contact nor add one silently.
- Every listed member must take part in at least one pair.
- Each pair becomes its own contact with a stable name built from both paths, so `override` can address one.
- For the V8, five set declarations cover the 48 (shaft webs, crankcase rails, main bearings, and one per camshaft), and
  eight Pattern-scoped ones cover the other 64.

**A contact is not a Mate.** Every Mate counts as a placement driver, even when its Interface places nothing, so
`Interface<Contact>` gets its own record in the assembly IR.

Failures reject with `assembly-contact-not-touching` or `assembly-contact-kind-mismatch`, naming the measured
gap, area, radii or angle. A contact whose family disagrees with its kinematics also rejects: `Journal` on a
`Fixed` mate, or `Seated` on a `Revolute`.

**Undeclared contacts are found, not assumed.** A geometric pass finds every pair of occurrence faces that
touch at the compiled configuration. `aetheris asm check --contacts` lists the undeclared ones, as a lint
that's useful well beyond FEA (it is how an unintended interference shows up). An Analysis requires every
touching pair among its bodies to be declared.

Declaring them must be cheap:
- **Contacts are admitted in Pattern entries.** 64 of the V8's 112 undeclared contacts are 8 Pattern-scoped
  declarations.
- **A set form covers numbered families** (crank webs, main supports, cam lobes: 48 contacts in 12 families). See below.
- **`asm check --contacts --emit`** writes grouped, ready-to-paste `Interface<Contact>` declarations.
- **The lint states what it could not analyse.** Face pairs on free-form surfaces (cam lobes, coils: 1142 in the
  V8) are counted as not analysed, never silently passed.

### Analysing

The Analysis sits inside the `Assembly`, as a part's Analysis sits inside its `Model`.

```firmament
Assembly Hinge {
    ...
    Analysis LinearElastic Lift {
        configuration: Compiled                    // or: pose: Open at 0.5s, a Motion clip sample
        bodies: [Hinge.Base, Hinge.Arm, Hinge.Pin, Hinge.Bracket]   // default: every Part occurrence with a solid
        materials: { Hinge.Pin: Standard.Materials.StainlessSteel.304_Annealed }  // overrides only; default: each Part's own
        idealize: { Seated: Bonded; Pressed: Bonded; Journal: Pin; Fused: Bonded }
        override: { Seat: Sliding }                // per-contact exceptions, by Mate name

        Fixed Ground { region: Hinge.Base.Mount; components: [X, Y, Z] }
        Hold Actuator { joint: Swing }             // lock a joint at its pose; report the holding moment
        Force Load { region: Hinge.Arm.Tip; vector: [0N, -200N, 0N] }
        results: [Displacement, Stress, ReactionForce, ContactForce, HoldingLoad]
        spacing: 2mm
    }
}
```

**Idealizations are linear.** Each one says which displacement components stay continuous across the
contact, in the contact's own frame.

| Idealization | Continuous | Admitted for | Use |
| --- | --- | --- | --- |
| `Bonded` | all three | every kind | A pressed, fused or heavily clamped joint. |
| `Sliding` | normal | `Seated`, `Guide` | A frictionless bilateral seat: it carries compression and also (wrongly) tension. |
| `Pin` | radial and axial | `Journal` | Turns freely about the axis. Holds both ways, so it also pulls: use its force, not the bearing stress at the bore. |
| `Slider` | normal only, on a guide | `Guide` | Translates freely along the guide. |
| `Separate` | none | every kind | Excluded from load paths. |
| `Unilateral` | normal, compression only | — | Rejected: `fea-contact-nonlinear-unsupported`. |

- **The map must be total.** Every declared contact among the bodies resolves to an admitted
  idealization, or the job rejects with `fea-contact-idealization-missing`. There is no default bonding.
- **Every result states its idealizations**, so "Bonded" is never a hidden assumption in a stiffness claim.

**Materials.** A body's structural material resolves in this order:
1. the Analysis's `materials:` override, a catalog path or an inline `material` block;
2. the occurrence's `Material` selection, through a new optional `structural:` field on the existing declaration:
   `Material Steel { identity: "steel"; appearance: PolishedSteel; structural: Standard.Materials.Steel.ASTM_A36 }`;
3. the part definition's own `material:`, when it is a catalog path.

Otherwise the job rejects with `fea-body-material-missing`, naming the body. Free text stays legal for CAD and is never
guessed into properties: `Steel` alone does not mean A36.

**Body subsets.** A contact between an analysed body and an excluded one must say what the excluded side
is: `boundary: { Hinge.Frame: Rigid }` (a support on that contact surface) or `Separate`. Otherwise the job
rejects with `fea-contact-boundary-undeclared`.

**Mechanisms.** A `Pin` or `Slider` can leave the assembly free to move. The existing `fea-rigid-body-mode`
check reports it, naming the joint. `Hold` fixes a joint's coordinate at the analysed pose (a static
actuator) and reports the holding moment or force: the number you size an actuator from.

**Results** are per body and per contact:
- `ContactForce` is the force and moment carried through each contact, in its frame (axial, radial,
  tangential), for pin, bolt and weld sizing.
- `HoldingLoad` is reported per `Hold`.
- Force and moment balance is checked per body as well as globally.

**Poses.** `pose: Clip at t` analyses the static configuration at that sample. Contacts are re-checked at
the pose. A Spring-deformed occurrence is not an analysable body; listing one rejects with
`fea-assembly-deformed-body`.

### How it maps to the solver

- **Per-body lattices.** Each body keeps its own cut-cell lattice, sized from `spacing`, with existing
  adaptive refinement per body.
- **One coupling for every idealization.** All of them are a two-sided symmetric Nitsche coupling over the
  contact surface, restricted to the continuous components. Quadrature points on the shared B-rep surface
  evaluate both bodies' bases. It is the same penalty and trace-cell machinery as today's Nitsche
  supports, with the other body in place of a prescribed value. `Bonded`, `Sliding`, `Pin` and `Slider` are
  the same operator with different component projectors.
- **Clearance contacts.** `Pin` and `Slider` on a `Journal` or `Guide` couple two coaxial surfaces 0.2–0.4 mm
  apart. Both bodies are evaluated at the same mid-gap point, each extending its own cells over half the gap, so
  a rigid motion of the pair costs nothing. The gap adds a displacement error near the joint of about half of
  gap/radius that refinement does not remove; the result states it.
- **One global solve,** as today.

## Spikes before implementation

Each spike settles a design question with evidence. Nothing in the syntax should be frozen until they pass.

**Status (2026-12-21):**
- **Spikes 1 to 4 passed**, and their findings are written into the sections above.
- **Spike 5** is the decision under "Materials" in section B.
- **Spike 6** (Spring as a connector) is dropped from this round.
- Evidence: `docs/development/reports/2026-12/fea-contact-spikes.md`.

1. **Component-released two-sided Nitsche on cut cells.** This is the main numerical risk. Prototype it
   in `Aetheris.FEA` behind a test flag, with these witnesses:
   - **Split bar, `Bonded`:** matches the monolithic bar's displacement and reactions to solver tolerance.
   - **Oblique bonded cut, rotated like the patch test:** uniform stress passes through the interface
     exactly. This is Nitsche consistency with slivers on both sides.
   - **Stacked blocks, `Sliding`:** compression equals the monolithic result; a shear load reports a rigid
     mode.
   - **Hinge, `Pin`:** the pin force matches statics exactly, and the moment about the axis is zero to
     tolerance.

   If component release is unstable in cut cells, the idealization table shrinks to `Bonded` and
   `Separate` for the first release.
2. **Contact census.** Write the touching-face finder and run it on the V8 (193 occurrences), the bearing
   module and the hinge. Record pair counts, area accuracy and runtime. If the V8 has hundreds of
   undeclared pairs, "declare every contact" needs bulk forms before it is livable: contacts on Pattern
   entries and Subassembly definitions, and a `contact:` default on a reusable contract.
3. **Region as a port.** Expose a Region from a Part, alias it through a Subassembly and a Pattern entry,
   and bind it to a role that requires `BoundaryRegionCapable`. Check that Template specialization keeps
   one region identity per definition.
4. **Contact-force recovery.** On the spike-1 cases, show that integrated interface traction converges
   faster than local stress (as integrated quantities should), and that per-body force balance closes to
   the existing balance tolerance.
5. **Part materials.** Settle the `material:` field on a Model as a catalog reference (today the CNC models
   use a free string), and how Inventory and Template parts carry it.
6. **Spring as a connector (idea, not required).** The `Spring` relation already knows wire diameter,
   pitch, height and coil radius, so `k = G d⁴ / (8 D³ n)` gives a linear axial connector. Preload needs a
   free height, which the coil does not publish yet. If it did, valve spring loads at a Motion pose would
   become FEA loads with no hand entry.

## Milestones (after the spikes)

1. **A1. Native `Region` and Region ports.** Witness: the pin plate with Regions gives bit-identical
   results to its selector form. *Done* (`fea-named-regions-a1.md`): Regions in Models and Structs, analysis
   conditions on one or several faces, `Datum(A)`, PMI targets, `expose` and assembly ports, profile sides. Remaining:
   revolved walls, and region names on every reported quantity.
2. **A2. Imported Regions.** Witness: CTC-01 with a renumbered copy, which must reject naming the moved
   face. *Done* (`fea-imported-regions-a2.md`).
3. **B1. Contacts.** `contact:`, `Interface<Contact>`, compile checks and `asm check --contacts`. No FEA
   yet: this is product data and lint. *Done* (`assembly-contacts-b1.md`), except the `Contact Journal ...` clause in a
   contract with `Role`s: a `Semantic` port cannot hold a Region. A Mate of such a contract takes `contact:` instead.
4. **B2. Two bodies.** `Bonded` and `Separate`, `ContactForce`, body subsets. Witness: spike 1's split bar
   and oblique cut. *Done* (`fea-assemblies-b2.md`). The exceptions and boundaries are lists under the answer,
   `override: { Separate: [Seat] }` and `boundary: { Rigid: [Hinge.Frame] }`, because a name with dots cannot be a field
   name. A material for the Analysis alone is a nested `Material` with `bodies:`.
5. **B3. Released idealizations and mechanisms.** `Sliding`, `Pin`, `Slider`, `Hold`, `HoldingLoad`.
   Witness: hinge statics and a free mechanism rejected by name. *Done* (`fea-joints-b3.md`). `Slider` was dropped: it is
   `Sliding` on a guide.
6. **B4. Motion poses.** *Done* (`fea-poses-b4.md`), written `pose: { motion: Open; at: 0.5s }`.
7. **Gap 3.** Three to five measured load–deflection parts with documented fixture compliance, including
   one two-part bonded and one pinned assembly. *Two single parts done* from published measurements
   (`fea-measured-parts.md`). The two assemblies are still to be measured.

## Review decisions (2026-12-21)

1. Analysis goes inside the `Assembly`, for now.
2. `region: Datum(A)` is accepted as shorthand for the Region the Datum targets.
3. `Interface<Contact>` is the form for contacts that place nothing, beside `Interface<Fixed>` and the others.
4. The first release is linear only. Every result that uses `Sliding` says that it carries tension.
5. Numbered contact families use the set form of `Interface<Contact>`, with its required `count`.
6. Structural materials resolve in the order under "Materials", through `structural:` on the existing `Material`.
7. The volume-rule fix lands before native Regions. Done: `fea-cut-plane-precision.md`.

## Open, from the spikes

- `Pin` was proven on Z-axis cylinders. Any other axis needs quadrature panels that follow the lattice crossings of a
  tilted cylinder.
- The structural catalog has four materials.
