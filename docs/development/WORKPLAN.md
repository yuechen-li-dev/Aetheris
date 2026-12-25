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
- [ ] **5. Syntax worth borrowing from Partdown.** A proposal for review. Nothing is built before that.
- [ ] **6. Rebuild Helios Nightly** on the current kernel.
- [ ] **7. Oversized pins pass the overlap check.** A coaxial pin 1.5 mm too large for its bore is not reported as an overlap.
- [ ] **8. FEA B2:** `Bonded` and `Separate` contacts, and `structural:` on `Material`. Then B3 and B4.
- [ ] **9. FEA leftovers:** Regions on imported STEP parts (A2), gap 3 of the interface plan, solver speed.
