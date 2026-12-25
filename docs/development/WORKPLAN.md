# Work plan

Open work, in the order we intend to do it. Tick an item with its commit, and move what turned out to be larger to its own line.
Agreed 2026-12-25.

- [ ] **1. STL export refused on NIST parts.** STC-07 and FTC-06 fold over at small sphere corners. FTC-08 `-tg` tessellates into
  disconnected triangles, probably a separate fault.
- [ ] **2. Crossing points in a Profile pipeline.** `horizontal.Top |> vertical.Right` is refused as disconnected where the two edges
  cross. The pipeline should work out that corner. Two crossings are ambiguous: refuse, and ask for a named point.
- [ ] **3. Old `Trace` fixtures.** 23 fixtures and 2 docs pages use the long `Segment { Trace; From; To }` form. Move them to the
  pipeline, except those that exist to test the long form.
- [ ] **4. Partdown 3 connector.** The reader knows version 2's `param name: length = 30`. Version 3 writes `param name = 30 mm`.
- [ ] **5. Syntax worth borrowing from Partdown.** A proposal for review. Nothing is built before that.
- [ ] **6. Rebuild Helios Nightly** on the current kernel.
- [ ] **7. Oversized pins pass the overlap check.** A coaxial pin 1.5 mm too large for its bore is not reported as an overlap.
- [ ] **8. FEA B2:** `Bonded` and `Separate` contacts, and `structural:` on `Material`. Then B3 and B4.
- [ ] **9. FEA leftovers:** Regions on imported STEP parts (A2), gap 3 of the interface plan, solver speed.
