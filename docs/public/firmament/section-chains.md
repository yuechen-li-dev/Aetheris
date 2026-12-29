# Section chains

A SectionChain builds a surface or closed body from an ordered sequence of framed profiles. G1 is the normal freeform authoring default; explicit G0/Ruled remains available when straight generators are intentional.

[`Loft` and `Loft<Hollow>`](loft.md) provide concise ruled authoring. Two framed circle or ellipse profiles use explicit point correspondence and optional twist. Two square profiles can use a circular guide to taper around a bend. Both lower into the SectionChain path.

## Circular stations and checked dimensions

Use a capped `SectionChain` when framed profiles and their correspondence express the design. The complete [circular-station witness](../../../fixtures/Regression/CodeNativeAssembly/fastener-sections.firmament) uses named `Static` lengths, `Circle2` guides, traced Profiles and four named Sections. For a shaft built from cylindrical and conical masses, [primitive Compose](../reference/language/solids-and-features.md#coaxial-primitive-compose) and a named edge finish express that intent more directly. Build the SectionChain witness through the normal command:

```powershell
aetheris build fixtures/Regression/CodeNativeAssembly/fastener-sections.firmament --out artifacts/local/fastener-sections.step --json
```

The shared compile-time binder checks scalar `Static` values before their nominal dimensions reach profiles and station frames. Manufacturing tolerances on those values are currently rejected with `section-chain-tolerance-consumer-unsupported`; this domain does not project them into PMI.

Declare Concept plane values as fields when tracing them into construction frames:

```firmament
Concept Struct stations {
    tip: Plane { origin: [0mm, 0mm, 0mm]; normal: [0, 0, 1]; up: [0, 1, 0] }
}
Construction Plane tipFrame { trace: stations.tip }
```

A full circular profile gets four exact arc spans named `CircleQuadrant0` through `CircleQuadrant3`, starting at local +X and progressing counterclockwise. Corresponding circles share these span identities even when their guide names differ. In the `G0`/`Ruled` lane, coaxial matching arc spans produce exact cylindrical or conical supports. Rotated phase, different sweeps or noncoaxial stations do not qualify for that analytic recognition. Existing explicitly segmented profiles retain their authored span names.

For assembly placement, expose a terminal frame such as `Body.Section.Head.Frame` and bind it through an Interface and Mate. The [bracket and fastener assembly](../../../fixtures/Regression/CodeNativeAssembly/assembly.firmasm) uses primitive Compose with an explicit design-owned seating frame instead. A mathematical seating frame identifies placement; it does not itself assert planar material at the frame origin.

## Sections and correspondence

```text
Section0 -> Section1 -> Section2 -> Section3
```

Each `Section` owns a stable `SectionId`, a complete right-handed frame (`Origin`, `XAxis`, `YAxis`, `Normal`), and one closed outer `SectionProfile`. A profile is an ordered loop of semantic spans such as `South`, `East`, `North`, and `West`; its declared seam identifies the first span. X3's qualified profile curves are line, circular arc, and non-rational polynomial B-spline.

Adjacent sections normally use one-to-one semantic span correspondence. Two parallel, straight-sided sections with unequal counts can instead use [automatic polygon matching](loft.md#polygons-with-different-corner-counts) with `continuity: G0` and `transition: Ruled`. The matcher splits spans before building the ruled faces. For this case a `seam` pins the start of that span to the opposite seam (the first vertex by default). A `Correspond` row pins a pair of span starts. Missing or conflicting pins fail the build.

For example, replace the `Loft` in the [triangle-to-square source](../../../fixtures/Regression/Loft/triangle-to-square.firmament) with this block to fix the first corners together. For a case that needs two independent pins, see the [octagon-to-decagon transition](../../../fixtures/Regression/Loft/anchored-octagon-to-decagon.firmament). Removing the second row of `Correspond Corners` leaves a tie on the far side.

```firmament
SectionChain Body {
    continuity: G0
    transition: Ruled
    Section Bottom { at: 0mm; profile: Inlet; seam: Vertex0_Vertex1 }
    Section Top { at: 3mm; profile: Outlet; seam: Vertex0_Vertex1 }
    start: Cap
    end: Cap
}
```

Continuity intent and transition law are separate. `Continuity: G0` selects the existing `Ruled` law. `Continuity: G1` selects local `SmoothPolynomial` transitions. G0 makes adjacent surfaces meet. G1 also makes their tangent planes agree, so highlights and silhouettes flow smoothly across section boundaries.

For G1, Aetheris transforms corresponding polynomial controls into world space and derives a shared tangent field at every section. Interior tangents use a nonuniform three-section quadratic-derivative stencil; cumulative frame-origin chord length is the station metric, and endpoints default to a bounded one-sided chord derivative. Three deterministic magnitude policies are qualified for foldover and overshoot before the Judgment Engine compares bending energy and normal variation. Continuity is a hard eligibility constraint, never an aesthetic score.

Each matched span becomes an exact non-rational cubic transition in the longitudinal direction. Lines are exactly degree-elevated to cubic when needed; compatible polynomial B-splines retain their boundary geometry and knot structure. Circular arcs used in G1 now enter the bounded surfacing-only normalization described below. Mixed incompatible existing polynomial knot structures still fail with `section-chain-g1-degree-limit`; Aetheris never introduces rational weights or a faceted fallback. The G0 path still preserves exact plane/cylinder/cone recognition where applicable.

Every internal section edge is allocated once. The preceding and following transition faces use that same edge, curve, vertices, and parameter direction. For G0, editing one section rebuilds its two adjacent transitions. G1 has a bounded dependency neighborhood: editing section `i` recomputes tangent fields `i-1..i+1` and may rebuild transitions `i-2->i-1` through `i+1->i+2`. Distant transitions and terminal conditions remain preserved in `SectionChainEditDelta`; there is no global loft solve.

With `end: Cap`, a G1 chain can request `endContinuity: G2`. Its final
transition uses a non-rational quartic in the longitudinal direction. The
transition meets the planar cap with the same surface normal and with zero
curvature at the seam. This preserves the planar termination and suppresses
the break in reflections around its outline. Inspection reports the sampled
tangent and curvature residuals. An open end or ruled chain rejects G2 end
continuity. The [mouse crown](../../../fixtures/Canonical/Sculpting/compact-mouse.firmament)
is a buildable example.

Every transition and cap coedge also owns a face-local pcurve. Aetheris builds these through the same bounded Plane/Cylinder/non-rational-B-spline machinery used by trimmed SURF faces, then independently checks reconstruction deviation, surface-domain containment, both oriented endpoints, and UV loop closure. The two faces meeting at an internal section therefore share one authoritative 3D edge while retaining separate local 2D representations.

The terminal vocabulary is `Cap` and `Open`. `Cap/Cap` closes the two planar profile loops and yields a closed solid. Any open terminal is truthfully classified as `OpenShell`; the general STEP command currently emits only the capped witnesses.

## Sweep relationship

A Sweep transports one profile through a trajectory. A SectionChain allows the profile itself to change at explicitly framed stations. Both use ordered geometry and stable parameter correspondence, but the current circular Sweep keeps its specialized line/arc-path materializer. That path preserves Paperclip's exact cylinders and tori, planar transported-frame policy, and sweep-specific clearance checks; forcing it through generic ruled faces would weaken the representation.

## Firmament authoring

For parallel world-XY sections, write `Section Bottom { at: 0mm; profile: BaseProfile }`
and give each section a Z elevation. Use `frame` for a named construction frame
with its own origin and axes. A section takes exactly one placement field. The
[tapered box edge](../../../fixtures/Regression/Chamfer/BrepBench/variable-distance-edge.firmament)
uses corresponding pentagons with a ruled transition and planar end caps. Its
changing corner produces an exact bilinear face.

SectionChain authoring reuses ordinary `Concept Path` and `Profile` declarations, including `Profile ... Using` an explicit `Concept Struct ... On XY` sketch. A `Section` associates that reusable 2D profile with a named right-handed `Construction Plane`; it does not expose vertices, faces, or raw BRep surfaces. The [explicit sketch fixture](../../../fixtures/Canonical/SectionChain/explicit-sketch-ruled.firmament) shows two differently sized sections on tilted frames.

```firmament
Concept Path NoseOutline {
    Start: Point2(-5mm, -3mm)
    Heading: 0deg
    Line Bottom { Length: 10mm }
    Line Right { Turn: 90deg; Length: 6mm }
    Line Top { Turn: 90deg; Length: 10mm }
    Close Left
}
Profile NoseProfile From NoseOutline

SectionChain Fairing {
    Continuity: G1
    Section Nose {
        Frame: NoseFrame
        Profile: NoseProfile
        Seam: Bottom
    }
    Section Front {
        Frame: FrontFrame
        Profile: FrontProfile
        Seam: Bottom
    }
    Start: Cap
    End: Cap
}
```

For equal span counts, matching ordered identities infer correspondence. When identities differ, author a `Correspond` block with `From`, `To`, and explicit `Source -> Target` rows. Missing, incomplete, reordered, or duplicate mappings fail before BRep construction. Omit `Continuity` for the G1 default, or write `Continuity: G0` and `Transition: Ruled` for straight generators. G1 applies to the internal section joins. `Cap` and `Open` remain separate termination intent. Planar caps default to G0.

```firmament
Correspond NoseToFront {
    From: Nose
    To: Front
    Bottom -> South
    Right -> East
    Top -> North
    Left -> West
}
```

Profile coordinates use the construction plane's local axes: profile X follows frame `XAxis`, profile Y follows `YAxis`, and the chain progresses between section origins/normals. If one Profile is referenced by several Sections, editing it changes each of those yielded states; locality is the union of their adjacent transitions. The current CLI reports one compiled state but does not yet compare two authored files or serialize `SectionChainEditDelta`.

A SectionChain is useful as a geometric generator: each framed profile is an ordered state, and Aetheris materializes the transition between adjacent yielded states. This is a mental model, not a general-purpose iterator language.

## CLI

For an authored standalone SectionChain, use the domain command:

```powershell
aetheris section-chain build fixtures/Canonical/SectionChain/eight-section-ergonomic.firmament --out artifacts/local/handle.step --json
```

Ordinary `build` currently routes standalone Profile/SectionChain source into the extrusion parser and can report `profile-extrude-missing-or-mismatched`. This does not mean the chain needs an Extrude. BodyState `AddSectionChain` and `RemoveSectionChain` use ordinary `build` as shown below. A Section's `Frame` currently names a `Construction Plane` alias; a direct `ConceptStruct.PlaneMember` reference is not accepted there.

Generate and inspect the eight-section flagship through the production BRep/STEP path:

```powershell
aetheris section-chain inspect flagship --json
aetheris section-chain build flagship-g0 --out artifacts/local/surf-x4/surf-x4-ergonomic-g0.step --json
aetheris section-chain build flagship --out artifacts/local/surf-x4/surf-x4-ergonomic-g1.step --json
```

On a source checkout where the tool is not installed, replace `aetheris` with `dotnet run --project Aetheris.CLI -c Release --`.

The compatibility command supports `flagship` (G1), `flagship-g0`, `twist`, and `two-profile`. Its structured inspection/evidence includes continuity intent, tangent derivation, candidate/rejection metrics, the selected policy, measured G0/G1 errors, representation, pcurves, topology, SHA-256, and STEP reimport. Its sibling preview uses the same general [BRep wireframe renderer](../reference/wireframe.md) exposed by `aetheris wireframe`; SectionChains no longer own a private visualization implementation.

A bounded `BodyState` composition lane. `AddSectionChain` retains the chain, terminal Section, semantic support, span correspondence, authorized envelope, preservation contracts, and requirements as one typed replay operation. `RemoveSectionChain` retains the changing-profile tool and both explicit penetration supports. Neither lowers to public `Union` or `Difference`; a SectionChain-specific builder emits the known shared topology directly.

The admitted additive lane attaches an `Open` first terminal to the complete planar `HousingSideEast` boundary, progresses in support-relative +X, and caps the free end. The admitted subtractive lane runs an `Open/Open` four-line-span chain monotonically from `HousingSideWest` to `HousingSideEast`, strictly inside the housing Y/Z boundary. These restrictions make intended attachment, remote intersection, connectedness, and opening topology explicit and deterministic.

Canonical BodyState sources are [`surf-x3b-add-section-chain-grip.firmament`](../../../fixtures/Canonical/BodyState/surf-x3b-add-section-chain-grip.firmament) and [`surf-x3b-remove-section-chain-duct.firmament`](../../../fixtures/Canonical/BodyState/surf-x3b-remove-section-chain-duct.firmament). Build them with the ordinary command:

```powershell
aetheris build fixtures/Canonical/BodyState/surf-x3b-add-section-chain-grip.firmament --out artifacts/local/surf-x3b-add-section-chain-grip.step --json
aetheris build fixtures/Canonical/BodyState/surf-x3b-remove-section-chain-duct.firmament --out artifacts/local/surf-x3b-remove-section-chain-duct.step --json
```

The current canonical grip qualifies 24 faces, 50 edges, 28 vertices, and 100 pcurves after STEP reimport. The canonical duct qualifies 24 faces, 54 edges, 32 vertices, and 108 pcurves. These are regression evidence for the named fixtures, not general formulas for arbitrary chains.

## Current limits

Standalone chains support one closed outer loop, G0/G1 pairwise transitions and Cap/Open terminals. They check frame handedness, loop closure and orientation, profile self-intersection, spacing, mapping order, foldover, overshoot, non-neighbour crossings, remote cap penetration, pcurves and continuity. Parallel ruled polygons also undergo an interval check for crossing edges and backtracking between stations. Other transitions use sampled checks that cannot prove global separation. BodyState composition remains limited to planar housing supports. Branching and changes in loop count are unsupported.

Stable diagnostic families include `section-chain-correspondence-missing`, `section-chain-correspondence-duplicate`, `section-chain-profile-orientation-mismatch`, `section-chain-transition-foldover`, `section-chain-self-intersection`, and `section-chain-pcurve-error`. `section-chain validate` returns a nonzero exit status and emits no STEP when any of these blocks materialization. Transition identities are formatted `SourceSection->TargetSection` in structured evidence and diagnostic detail.

## Bounded profile normalization and curvature inspection

The [rounded-section fixture](../../../fixtures/Canonical/SectionChain/normalized-rounded-sections.firmament) admits ordinary line/circular-corner profiles to the G1 lane. `ApproximationTolerance: 0.00001mm` is the default optional SectionChain field. Source arcs remain semantic arcs; only the smooth surfacing construction uses their normalized counterparts. Ordinary profile extrusion and the G0 route are unchanged.

Each arc uses degree-5 non-rational Hermite polynomials that match its endpoints, tangents, and second derivatives. The Judgment Engine selects from 1, 2, 4, 8, or 16 segments, admitting only candidates whose error bound meets tolerance, then preferring fewer segments. Corresponding curves share segmentation across the chain. A line corresponding to an arc is represented exactly in the same degree/knot basis. Existing polynomial tracks remain unchanged; an existing polynomial opposite an arc must already have the selected compatible degree and knots. Arbitrary degree/knot conversion is not inferred.

The positional bound is `sqrt(2) * radius * abs(segmentSweep)^6 / (720 * 64)`, plus a coordinate-scale roundoff allowance. This follows the componentwise quintic Hermite remainder; dense sample error is reported separately. Endpoints and endpoint tangent directions are also checked numerically. The hard limit is degree 5 and 16 spans per source arc. A tighter unachievable tolerance fails with `section-chain-normalization-tolerance-unmet`, without STEP or a modified body.

`section-chain inspect`, `validate`, and `build` report `profileNormalization`: source identities/types, degree, segment count, tolerance, bound, sampled deviation, endpoint position/tangent error, control hash, and deterministic segment choices. `geometricJoins` reports both internal section joins and neighboring profile-span seams. It evaluates analytic first/second B-spline derivatives and compares second fundamental forms in a shared orthonormal world tangent basis. The curvature residual has units 1/mm; it is not a comparison of raw second parameter derivatives. G0 and tangent-plane checks must pass before a curvature status is assigned. Caps are not included in this join report.

`G2WithinSampledTolerance` is an inspection result at the reported samples, not a new G2 construction guarantee. The samples include endpoints, 33 regular parameters, and applicable spline knots. The rounded-section fixture measures zero position/normal mismatch but a 0.125/mm curvature jump at its R8 line/arc seams. Those joins are G1. Arc normalization does not smooth away source curvature jumps. `Continuity: G2` remains rejected for SectionChain.

Editing a section normally retains the existing bounded G1 derivative neighborhood. If an edit changes the common normalization segment count, all transitions on that chain must be regenerated; the edit delta truthfully reports this wider dependency and does not claim the terminations are preserved. Source semantic span identities remain stable. See the [SURF-G2-X1 progression report](../../development/history/eras/08-domain-expansion.md) for the remaining G2 boundary-condition work.

## Owl authoring update

Generic Profile recipes and keyed Section Patterns now lower inline Concept frame/Profile values through this same binder. Generated section keys and associations appear in root-aware inspection. See [source-owned guitar authoring](source-owned-guitar-authoring.md).
