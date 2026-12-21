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
        material: Standard.Materials.Steel.A36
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

An analysis of an Assembly takes the compiled configuration (or a sampled Motion pose). Each Part
occurrence with a solid is a body. Mates become connections only when declared.

```firmament
Assembly Hinge {
    <Assembly Hinge>
        <Part Base = Parts.base></Part>
        <Part Arm  = Parts.arm></Part>
        <Part Pin  = Parts.pin></Part>
    </Assembly>
    anchor: Hinge.Base.Mount;
    Mate SeatPin: PressFit { Shaft: Hinge.Pin.Shank; Bore: Hinge.Base.PinBore }
    Interface<Revolute> Swing { a: Hinge.Pin.Axis.Frame; b: Hinge.Arm.Eye.Frame; }
}

Analysis LinearElastic HingeLoad on Hinge {
    configuration: Compiled                          // or: pose: Open at 0.5s  (a Motion clip sample)
    bodies: [Hinge.Base, Hinge.Arm, Hinge.Pin]       // default: every Part occurrence with a solid
    materials: { Hinge.Pin: Standard.Materials.Steel.4140 }   // overrides only; default: each Part's material

    Connect Seat:  Bonded { mate: SeatPin }          // tie the touching faces
    Connect Swivel: Pin   { mate: Swing }            // rigid but for rotation about the joint axis

    Fixed Ground { region: Hinge.Base.Mount; components: [X, Y, Z] }
    Force Lift   { region: Hinge.Arm.Tip; vector: [0N, -200N, 0N] }
    results: [Displacement, Stress, ReactionForce, ConnectionForce]
    spacing: 2mm                                     // one target spacing; each body gets its own lattice
}
```

### Connections

| `Connect` kind | Admitted on | Meaning |
| --- | --- | --- |
| `Bonded` | a Fixed seat or fit mate whose faces touch | Displacement continuity across the shared faces. |
| `Pin` | Revolute | The ring faces move rigidly together except rotation about the axis. |
| `Slider` | Prismatic | The same, except translation along the axis. |
| `Fastener` (later) | a fastener pattern mate | A connector per fastener with axial and shear stiffness from size and grade, and an optional preload. |
| `Contact` | any | Rejected: `fea-contact-unsupported`. Separation and friction are nonlinear and out of scope. |

**No implicit bonding.** Every pair of analysed bodies whose surfaces touch within the import tolerance must
be covered by a `Connect` or by `Separate { bodies: [A, B] }`. Otherwise the job rejects with
`fea-assembly-touching-undeclared`, naming the pair, the touching area and the mate if one exists. An
engineer who wants every Fixed seat bonded says so once: `connect: { Fixed: Bonded }`. Silently bonding
everything is the most common way assembly FEA lies (a bolted flange that behaves like one casting).

**Mechanisms are caught, not solved.** A Pin left free by every support makes the system singular. The
existing `fea-rigid-body-mode` check reports it, naming the free joint rather than a node.

**Region paths are Part A's exposed Regions.** `Hinge.Arm.Tip` is the `Tip` Region the arm part exposes, so a
part's analysis and its assembly analysis use the same names.

**Results** are per body, plus `ConnectionForce` for each `Connect`: the force and moment carried through
that interface, in the connection's frame. This is what pin and bolt sizing actually needs. Force and moment
balance is checked per body as well as globally.

**Poses.** `pose: Clip at t` analyses the statically loaded configuration at that sample. Springs
deformed at that pose are not analysable bodies (their geometry is the compiled coil); listing one
rejects with `fea-assembly-deformed-body`.

### How it maps to the solver

- Each body keeps its own cut-cell lattice, sized from `spacing`.
- `Bonded` is a two-sided symmetric Nitsche coupling across the shared faces between non-matching lattices.
  It is the same quadrature and penalty machinery as today's Nitsche supports, with the body on the other
  side in place of a prescribed value.
- `Pin` and `Slider` are multipoint constraints from each ring face to a shared joint frame with the free
  component released.
- The bodies are solved as one global system (Cholesky as today).

## Witnesses and milestones

1. **A1. Native `Region`.** `faces:`, `feature:`, `expose`, consumption in every condition and in `Datum`.
   Witness: the pin plate with Regions gives bit-identical results to its selector form.
2. **A2. Imported Regions.** `Planar` / `Cylindrical` / `FaceSet`, evidence checks, `fea regions`.
   Witness: CTC-01 with a renumbered copy, which must reject naming the moved face.
3. **B1. Two bonded bodies.** Witness: a bar split in two and `Bonded` across the cut must reproduce the
   monolithic bar's displacement and reactions within the single-body tolerances. This is an equivalence
   test with no hand-solution doubt.
4. **B2. `Pin` and `Slider`, and `ConnectionForce`.** Witness: a hinge whose pin reaction matches statics
   exactly, and a free mechanism rejected by name.
5. **B3. Motion poses and `Fastener`.**
6. **Gap 3.** Three to five measured load–deflection parts with documented fixture compliance.

## Questions for review

1. Should assembly analyses be `Analysis ... on Hinge` at module level (as written), or a block inside the
   `Assembly`?
2. Should `region: Datum(A)` be accepted as sugar? Engineers say "fix it on datum A". As written, a Datum
   targets a Region and FEA names the Region.
3. Should explicit `Connect` per touching pair be the default, with `connect: { Fixed: Bonded }` as the
   opt-in policy? Or should Fixed-seat bonding be the default, with a listed report?
4. Is `Contact` deferred acceptably for the first assembly release? Linear only means a clamped joint
   that would open under load reads stiffer than it is.
