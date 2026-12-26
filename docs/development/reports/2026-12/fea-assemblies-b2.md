# FEA on assemblies (B2)

An `Analysis LinearElastic` can now sit inside an `Assembly`. The product states which surfaces meet and how. The Analysis states what each kind of contact is taken to do, `Bonded` or `Separate`, and there is no default. Results come per part and per contact.

## How it is built

- **One solver.** A single part is a list of one body. Old and new builds give identical results on 20 single-part fixtures, on one grid and with the study.
- **Each part has its own grid.** A bonded contact is a two-sided Nitsche term over the exact overlap of the two faces. The averaged traction leans toward the softer part.
- **Fused parts of one material are a union,** not a contact. Two materials that overlap are refused, because someone has to own the shared space.
- **A part that is left out** holds still through its contacts (`Rigid`) or is ignored (`Separate`). The author has to say which.

## Checks

| Case | Result |
| --- | --- |
| Two bars in a row, 70 and 210 GPa | Displacement exact to 6e-13 of the travel, force 400 N |
| The same bar cut at 45 degrees, unrelated grids | Uniform stress to 4e-5, tension and shear on the cut right to 1e-3 N |
| Cantilever of two bonded parts | Tip 0.03% from the one-piece bar, which is 0.6% from beam theory |
| Two fused parts, touching or 20 mm into each other | The same tip to 1e-9 |
| Shaft in a sleeve in a wall, axis tilted 35 degrees | Thrust and torque pass both contacts |
| Loaded post, 200 N | Floor contacts add up to 200 N, bending at the peak within 10% of a hand calculation |

## Found by the checks

- **The oblique cut failed first,** by 10 to 25% in stress, while the force through it was exact. The overlap was cut along the cells with a test on the middle of the remaining piece. Each cut moves that middle, so later cuts were skipped, and a piece across three cells went to one. A joint along the grid never shows this. Parts of the contact were also left without a penalty, which made a refined system indefinite.
- **A part that is loaded only through a contact** was held to a force balance of 1e-10 N, because the limit counted only its own loads. It counts contact forces now.
- **Round contacts were slow.** The faces' own triangles gave about 700 points per pair of cells. A fitted rule of 16 points for each part of a cell gives the same results.

## Changed besides

- Every contact path may leave out the assembly's own name. Before, only `Fused` and `Welded` could.
- `aetheris build` on such a file exports the assembly. `aetheris fea` runs the Analysis.
- Renaming something in the editor lost track of it when it was used above its declaration. Fixed.

## Open

- `Sliding`, `Pin`, `Slider` and `Hold` are B3. Until then a hinge can only be locked or left out.
- Helios does not show assembly results. It says to use the CLI.
- The four-part post takes 50 s. No single step dominates.
- A Template parameter named `X`, `Y` or `Z` also replaces the letter in `Body.face(-Z)`, and the message does not say so.
