# Dimensioned drawings for plates with a bored boss

The [bearing mount](../../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament)
previously stopped at `drawing-pmi-family-unsupported` for the first counterbore
diameter. A reference drawing preserved the PMI but required readers to match
numbered balloons to registers. The [new plan](../../../public/drawings.md#dimension-a-plate-with-a-bored-boss)
checks the manufactured features against the finished AP242 boundary.
It groups the two A3 sheets by the tasks a reader needs to perform.

- Set up the stock and machine the external form and pockets from sheet 1.
  The front elevation separates stock thickness from the height above stock.
  A local right section establishes the pocket floor.
- Locate the bore and pattern from sheet 2. Read the two mounting diameters
  and the seat depth directly on one enlarged cut. The basic coordinates
  and position limits use the same axis group names.

A matching plate needs all its feature associations. Additional shapes and
unplaced controls cannot silently become a nominally complete drawing.
The clearance screen uses conservative envelopes on ideal datum planes.
A mismatch between a seat's STEP dimension and its floor stops generation
even through the automatic reference fallback.

## Check from the visible PDF

The review run used the drawing option `--angular-tolerance 0.5` as an
illustration. The part itself supplies no angle tolerance. Without the
option the planner marks this missing and prints the nominal 45 degrees.
The shaft position control does not independently qualify the seat alignment.
No signoff or process capability was supplied.

For two runs, a local script took only the printed text obtained with
`pdftotext -bbox`, selected by paper region. It used the known sheet
conventions for the feature types, datum origins and entry direction.
It wrote new nominal Firmament sources with different identifiers and
calculated the analytic volume separately. This was a layout-specific
readback check, not a blind test of an unfamiliar engineer or a generic
PDF importer.

| Case | Volume from dimensions (mm³) | Rebuilt vs original |
| --- | ---: | --- |
| Canonical mount | 163212.64251223 | Equal bounds, topology, hole geometry and measured volume |
| Asymmetric variant | 160992.66747950 | Equal bounds, topology, hole geometry and measured volume |

The variant moves one mounting axis to (13.875, 13.75) from B and C,
moves a pocket center to (29, 47), reduces boss rise to 12 and seat depth
to 6.25 mm. Both rebuilt parts had 48 faces, 111 edges, 72 vertices and
one shell. The sorted face signatures matched after STEP import. Each
signature included the surface family, loop membership and nine samples
per trimmed edge rounded to eight decimal places. Finite samples do not
prove continuous surface equality.

The review run checked 115 printed labels in PDF, SVG and PPTX. The
layout audit found zero text collisions. Both pages were visually reviewed
in Poppler, Chrome (SVG) and LibreOffice Impress (PPTX). A separate
standalone STEP carrying the pinned dimensional and geometric policies
also generated dimensioned sheets.

The affected lane with slow tests enabled (`python scripts/test-lane.py
affected --include-slow --jobs 2`) ran 21 projects with 7,735 passes,
zero failures and zero skips. The PDF rendering tests used the local
Poppler executable through `AETHERIS_TEST_PDFTOPPM`.
