# Work plan

Open work, in the order we intend to do it. Tick an item with its commit, and move what turned out to be larger to its own line.
Agreed 2026-12-25.

- [x] **1. STL export refused on NIST parts.** All 16 NIST parts with a B-rep now export. FTC-08 `-tg` is not a fault: the file holds
  only a tessellated shape, and refusing it is intended.
- [x] **2. Crossing points in a Profile pipeline.** Guides that cross once meet there. Two crossings are refused, with both positions
  named. A circle can be traced by its own name.
- [x] **3. Old `Trace` fixtures.** 15 fixtures and one docs page moved to the pipeline, each with the same STEP geometry or the same
  diagnostics as before. Fixtures that test the long form keep it.
- [x] **4. Partdown 3 connector.** Reads versions 2 and 3, any length or angle unit, and runs the current ShapeKit release. Helios
  edits both.
- [x] **5. Syntax worth borrowing from Partdown.** All four parts of the [proposal](syntax-proposal-2026-12.md): inches, unit
  errors that show the fix, parameter ranges, and points measured from a corner. See
  [the report](reports/2026-12/source-lowering.md).
- [x] **6. Rebuild Helios Nightly** on the current kernel. Aetheris 5ceb006e, Helios 72e60f07.
- [x] **7a. Fits and overlaps.** An Interface states a press fit or a thread, checked on the built faces at the tolerance limits, and
  permits that overlap. Overlaps of curved parts are found, as warnings. See [the report](reports/2026-12/fits-and-overlaps.md).
- [x] **7b. Welded frames.** The Structural domain became ordinary Firmament: parts along the lines of a layout, `Welded` contacts that
  cut the ends, and a cut list. See [the report](reports/2026-12/welded-frames.md).
- [x] **7c. `Fused` between whole parts,** for one physical piece modelled as several solids. Shared space has one owner. No depth is
  stated. No report adds up the mass of an assembly yet; when one does, it takes the owner from the contact.
- [x] **7d. Every undeclared overlap is an error,** and a warning where a Scene only places the assembly. The 13 canonical assemblies
  that stand alone were sorted and fixed; the 8 under `Scene/` still overlap. See [the report](reports/2026-12/fused-and-overlap-errors.md).
- [x] **8a. FEA B2:** an Analysis inside an Assembly, with `Bonded` and `Separate` contacts, contact forces, and `structural:` on
  `Material`. See [the report](reports/2026-12/fea-assemblies-b2.md).
- [x] **8b. FEA B3:** `Sliding`, `Pin` and `Hold`, with the load on a held joint's drive. See [the report](reports/2026-12/fea-joints-b3.md).
- [x] **8c. FEA B4:** an Analysis at a Motion pose. See [the report](reports/2026-12/fea-poses-b4.md).
- [x] **8d. Narrow slits were welded shut in FEA.** Fixed: each side of a slit has its own shape functions. Report
  `reports/2026-12/fea-narrow-gaps.md`. The order of the speed work is in `reports/2026-12/fea-fieldcraft-research.md`.
- [x] **9a. Regions on imported STEP parts (A2).** Report `reports/2026-12/fea-imported-regions-a2.md`.
- [x] **9b. Solver speed.** Assembly studies take 25 to 35 % less time. Report `reports/2026-12/fea-solver-speed.md`.
- [x] **9c. Measured reference parts, from the literature.** A plate on four point supports and a pin-loaded plate. The first
  one uncovered a solver fault: a small support froze the part above it. Report `reports/2026-12/fea-measured-parts.md`.
- [ ] **9d. Measured assemblies.** One bonded and one pinned, load against deflection, with the stiffness of the fixture. No
  published set with full dimensions was found, so these must be measured. The report lists what to record.
- [x] **10. Members with holes and copes.** `Modify` on an Extrude with a sloped end, and `cut: Cope` to a round member.
  Report `reports/2026-12/members-holes-and-copes.md`.
- [x] **11a. `Path3`.** Paths through space in a layout, between ports, with corners and `Follow`; `BentTube` and `RoundWire` stand
  along them. Replaces `WireRoute` and `bind`. Report `reports/2026-12/path3-tubes-and-wires.md`, with the findings on Piping.
- [x] **11b. `PipeRun`** along a `Path3`: straight pipe and welded elbows, seated ends, `Clearance` between parts, cut list.
  `PipingSystem` and the `Aetheris.Piping` module are gone. Report `reports/2026-12/pipe-runs.md`.
- [x] **11c. `aetheris asm route`** finds a way along the axes and writes named corners into the source. Report
  `reports/2026-12/pipe-routing.md`.
- [x] **11d-1. `Station` and fittings**: any part with `In` and `Out` stands on a path, at a station or an end; branches start from
  a fitting; `asm route` keeps them. Tried on the feed plumbing of a rocket engine, and what that showed is still needed:
  `reports/2026-12/path-fittings.md`.
- [x] **11d-2. A hole that opens into another hole**, in a block and in a round tube. Report `reports/2026-12/crossing-holes.md`.
- [x] **11d-3a. Joints that compare numbers**: openings measured at the welds of a run; bolt pattern published by a port and checked by
  an Interface, with `by` on a contact.
- [x] **11d-3b. Bolted joints**: one bolt circle for holes and bolts, threads as PMI that is checked and matched, the seat under a
  bolt head.
- [x] **11d-3c. Library**: `Standard.Fasteners` and `Standard.Flanges`. Bolts are plain solids with the thread as PMI. Report
  `reports/2026-12/library-parts.md`.
- [x] **11d-4. Reducers and tees**, by way of holes and bosses on a Revolve. Same report, with what it closed on the way: clocking, a
  Pattern's Regions, thread class and length, closed rings, the mass of an assembly.
- [ ] **11d-5.** Valves; socket welds and screwed pipe as joints on a path.
- [x] **12. Regions of any Concept volumes.** `AnyOf`, `AllOf` and `Except` nest freely over boxes, cylinders, cones, balls and rings.
  Report `reports/2026-12/regions-in-general.md`. An axis is a value,
  `Axis(point, direction)`, and both Pattern forms take volumes and holes: `reports/2026-12/axis-values.md`. Profiles are volumes too, and
  rounds take any junction where they are exact: `reports/2026-12/cswp-practice-cold-run.md`. Open: rounds that need a fitted surface.
- [x] **14. Rounds that use faces up**: full rounds, risers and flats narrower than the ball, strip ends past short edges and on slants;
  `mayConsume`. Report `reports/2026-12/rounds-that-use-faces-up.md`.
- [x] **15. One-shape fillet builders retired**: Compose feet and mouths, Box edges and rims, Cylinder rims all go through the general
  rounding. Report `reports/2026-12/one-shape-fillet-builders.md`. Left: the Profile rim planners, two-distance chamfers.
- [ ] **13. Connectors to other CAD.** AutoCAD add-in in HeliosCAD: a dimensioned plan view becomes a Template (`src/autocad`, not yet run
  inside AutoCAD). DXF: `Profile X = Dxf { … }` and `aetheris dxf` (`reports/2026-12/dxf-and-placement-pmi.md`). Revit, out:
  a Template becomes a family and each named part a type (`src/revit`, not yet run inside Revit; `reports/2026-12/revit-families.md`).
  Then Revit in; NX by journal.
- [x] **16. Tones of a part.** `Analysis Vibration`, sizing from a note, sound in Helios and banks for Musica (`reports/2026-12/tones-of-a-part.md`). Left: a drum or bell,
  a measured bar.
- [ ] **17. Garments.** `aetheris garment fit`: a T-shirt with set-in sleeves and a full-circle skirt fit Anatolia, with pictures an agent can
  read. Report `reports/2026-12/garments-that-fit.md`. The earlier solver is removed. Then: Templates, layers, game and DAZ export.
- [ ] **18. Mara Venn and Telos for characters.** Full posable body, hair and expressions are checked in under `demos/mara`, page and pipeline,
  and she is a custom pass on the shared Telos host. Report `reports/2026-12/telos-passes-and-batching.md`. Next: garments on her; instanced fields; fields in shadows.
- [x] **19. Automotive surfacing.** Checkpoint `7860de20`. The [editable coupe](../../fixtures/Canonical/EquationSurfaces/claude-mobile.firmament)
  builds directly in Firmament. Its adaptive body uses 28,620 poles and passed both reflection grids after STEP exchange.
  See [surface measurements and limits](architecture/equation-surfacing.md) and the [original car pipeline](reports/2026-12/master-surface-cars.md).
  Resume when a downstream job needs low-pole panels, full flanges or physical gaps.
- [ ] **19b. Deferred fixture cleanup.** Check coverage and consumers before retiring the older sports-coupe fixtures.
- [x] **20. Supplier STEP gaps.** Model sheets, `aetheris check`, `diff` and `mcp`, DXF and 3MF, `SurfaceFinish` and `Weld`, and Compare
  revisions in Helios. Report `reports/2027-01/supplier-step-gaps.md`. Open: AP242 surface texture entities, faster hidden lines.
- [x] **20b. Move any planar face of an imported solid**, with constant topology, its rounds, and the source PMI through every edit.
  Report `reports/2027-01/imported-face-moves.md`.
- [x] **20d. A tolerance per imported edge.** Every single-solid NIST part is editable at 0.01 mm. Report
  `reports/2027-01/imported-edge-gaps.md`. Open: a gap at a vertex beyond the requested tolerance, multi-body files.
- [ ] **21. Decompile imported parts** into landmarks that an agent models against (`aetheris decompile`). First round on CTC-02, which is now
  rebuilt: reports `reports/2027-01/decompile-landmarks.md` and `reports/2027-01/ctc-02-rebuilt.md`. Next: a supplier's own part. Direct editing stays as it is; this is the direction for anything larger.
- [ ] **20c. Moves that change topology** (paused in favour of 21): a face that vanishes or appears, chamfers that follow their face, replace and rotate a face.
