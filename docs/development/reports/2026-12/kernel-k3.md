# K3 · Unequal polygon lofts

The [original audit](shapeit-audit.md) found that a triangle-to-square transition failed with `section-chain-correspondence-topology-mismatch`. The [new source](../../../../fixtures/Regression/Loft/triangle-to-square.firmament) uses `Loft` with `correspondence: Auto`. The original two-station G0 ruled SectionChain also works unchanged. Both commands produced the same STEP bytes (SHA-256 prefix `34198ae0`) and one closed six-face shell.

## How the choice is made

[PolygonLoftPlanner](../../../../Aetheris.Surfacing/PolygonLoftPlanner.cs) searches cyclic, order-preserving common refinements of the two boundaries. A step consumes at least one vertex. Its partner is either a vertex or a perpendicular projection strictly inside the other straight span. A split retains the parent span ID and fractional limits in the CLI evidence. Reversing a boundary preserves the authored start vertex of every anchor. The original chain remains the edit authority.

For each cyclic cut, dynamic programming retains the two cheapest paths by normalized squared displacement and edge-vector mismatch. The latter charges for both differential stretching and rotation. A second search with separately normalized width and height runs only if the first search produced no ordered path. The generated geometry always uses the original profiles. JudgmentEngine selects among admissible paths. A cost tie within 1e-10 requires an anchor. This is a bounded candidate search, not a global optimum over every possible correspondence.

The materializer rejects opposed or orthogonal paired directions. For parallel polygons, every generator reaches the same height at the same fraction of its travel. Edge vectors in that section are linear in the fraction. The planner uses quadratic Bernstein bounds on cross and dot products to exclude nonlocal crossings and adjacent backtracking over intervals. It bisects inconclusive intervals and refuses unresolved separation. The ordinary surface checks, BRep binding validation and pcurve checks still run. The exact full chord replaces the small finite difference for a bilinear isoparameter. This avoids misclassifying a short valid derivative as zero.

## Evidence

The affected lane passed 8,068 tests in 23 projects with zero skips. It excludes slow, corpus, release, CNC and sculpting suites. After adding the two-pin source regression, the focused polygon and section-chain run passed 42 tests. These totals overlap.

* [Regression tests](../../../../Aetheris.Kernel.Firmament.Tests/PolygonLoftTests.cs) cycle every triangle and square start, in both station orders, with and without a collinear square vertex. All 54 combinations passed watertightness, outward orientation and signed volume before and after STEP. This correspondence splits the hypotenuse in half. Section areas are 8, 12 and 16 mm² at the ends and midpoint, yielding 36 mm³ at 3 mm height. The mesh check allows 0.02 mm³. A clockwise octagon on a square also passed at 45 mm³.
* Two opposing 0.2 mm wide notches move past each other near 20% height. The sections at 0%, 25%, 50%, 75% and 100% are individually simple. The interval check rejects the crossing before stitching. The separated control builds. Crossed and missing pins also fail without a body.
* Local sweep of 162 profile pairs. For n = 3…8 and m = n+1…10, use radius 10 mm and heights 0 and 10 mm. Vary the upper phase over 0, π/m and 0.221 radians and the upper Y scale over 1 and 0.4. Advance both starts by i = 0…m−1 modulo their respective counts (1,284 runs). Compare refusal code or cost to seven decimals and strip count. Initially 47 families changed result with start index. Computing a fractional closing cut in two addition orders could lose an entire path. Snapping only that endpoint within 1e-12 of its known parameter eliminated the variation.
* Final sweep produced 151 automatic matches and 11 ambiguous pairs. One authored vertex pair resolved ten ties. The [8-to-10 fixture](../../../../fixtures/Regression/Loft/anchored-octagon-to-decagon.firmament) needed two pins to resolve both sides. All eleven pinned cases exported and reimported. These anchors demonstrate feasibility. Only a designer can decide which correspondence the part requires.

## Limits

Two parallel stations, one closed straight-sided loop of 3–64 edges each, ruled G0. Curved unmatched spans, branching, singular edge-to-point fans and automatic correspondence over longer chains remain outside this policy. The continuous crossing check uses floating-point bounds and conservative refusal. The sweep measured correspondence stability. It did not independently certify volume for all 162 shapes.
