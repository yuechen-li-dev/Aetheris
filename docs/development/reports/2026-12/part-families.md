# Families of declared parts (spike)

2026-12-23

Question: can a Firmament Template use ShapeKit to make variants of a Partdown part?

Answer: yes, for values. `Template<bore: Length> Declare Pedestal …` and `<Part Housing = Pedestal<bore: 24mm>>` work, with no new syntax at the use.

## How it works

Firmament binds the arguments, computes each `Param`, and looks for that member's STEP file in `parts/pedestal.variants/`. If it is missing or older than its source, the compiler refuses the occurrence and records a request: file, parameter values and face names. `DeclaredPartFamilies.Inspect` returns the requests. `aetheris-partdown build` runs ShapeKit for them and asks the compiler again. The compiler never starts another program.

This is instantiation, like C++ templates: one solid for each distinct set of arguments, shared by the occurrences that use it. Each member is checked on its own body. Nothing is proved for the sizes that nobody asked for.

## Evidence

- Three sizes, 24, 30 and 34 mm, each with a shaft: built in 5.7 s. OCCT reads six valid solids and all nine annotations. The 30 mm member has the volume of the part exported by hand, 83 721.52 mm³.
- A second build runs nothing. After an edit of the `.part` file, all three are refused, and rebuilt.
- 38 mm: refused by the part's own range. A 5 mm wall: refused by a requirement on the parameters, before anything is built. A shaft of the wrong size: refused by the contact, 2.02 mm against 0.02 mm.
- With the bolts closer in, 24 and 30 mm pass and 36 mm is refused, because the foot round of the boss reaches the bolt heads. That solid is valid. It is the case that makes a contract on a family worth having.

## Limits

- One family was tried. ShapeKit was run on Linux only.
- Parameters are numbers. There is no family over parts yet (`type H satisfies BearingHousing`).
- An argument must be known where it is written, so a family cannot be used inside a Template with that Template's parameter. The module graph binds occurrences before Templates are expanded.
- A member can change only the plain-number parameters of its `.part` file, within their ranges.
- Helios cannot build a member. It reports the ones that are missing.
- Unused members stay in the folder.
