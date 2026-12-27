# Assembly contacts, B1

Contacts are product data: which surfaces of two parts meet, and how. This is milestone B1 of
`docs/development/proposals/fea-named-regions-and-assembly-analysis.md`. No analysis uses them yet.

## What was built

- `Interface<Contact> Name { a; b; kind; clearance; count }`, with lists and a required `count` for families.
- `contact: Kind { a; b; clearance }` on a typed joint or a Mate. A Mate's `Fit` supplies the clearance when none is stated.
- `aetheris asm check --contacts [--clearance mm] [--emit | --json]`. `asm inspect` lists contacts too.

**How.** `AssemblyContactAuthoring` takes contacts out of the source after Pattern expansion and before Interfaces are
read, so a contact never becomes a Mate or a placement driver. Each definition checks its own ports, families and Fits
once. After the parts have bodies, every occurrence's contacts are measured. `contact:` in a Pattern entry travels with
the Mate that the entry keeps.

**Measuring.** The gap and orientation come from the exact surfaces. The overlap area is the intersection of the two
faces' triangles, in the plane or unrolled for a cylinder, in place of the spike's sampling. It is exact for straight
edges and short by the chord error on round ones. One face is tessellated at a time without the display budget, so the
result does not depend on machine load. Touching means within 1e-6 mm.

**Drafting.** `--emit` finds the scope that holds both parts, names each face the way an author would, adds the
aliases a Subassembly needs, writes repeats once and folds numbered families into sets.

## Evidence

| Check | Result |
| --- | --- |
| Finder on the V8 against the spike's census | The same 182 contacts: 81 touching, 101 clearance |
| `--emit` on the V8, pasted by a script into a copy, nothing edited by hand | Compiles; 184 contacts declared, 0 undeclared |
| The two extra contacts | Valves 9 mm off their seats at this crank angle, reported open |
| AP242 export of the V8 with and without contacts | Byte-identical |
| Hinge areas | 2πrL to 1e-6 mm² for the pressed and running fits |
| Hinge with and without contacts | Same geometry hash, Mates and joints |

The whole `asm check` takes 8.6 s on the V8 before it declares contacts and 10.0 s after.

The canonical V8 now declares its contacts, with the drafted names and kinds reviewed: crank webs, valve stems, piston
lugs and the skirt are `Fused`. It takes 29 declarations. `EngineContactTests` keeps it complete, and replaces the census spike.

## Fixed on the way

`asm inspect` crashed on an Assembly whose imported Subassembly uses an Interface that only its own module declares, the
V8 included.

## Found, not fixed

Without declaration scoping, a `Box` with a `Modify` in one Template cannot be built when another Template in the same
file has a `Profile`: the route is chosen from the text of the whole catalog. Normal builds compile each part against only
the declarations it uses and are not affected. The whole catalog is the fallback when that fails, so there the defect can
surface as a misleading second error. The hinge fixture is the first canonical Assembly to show it, and
`AssemblyDeclarationScopeTests` lists it as the one exception.

## Limits

- Planes and cylinders only. The V8 has 1143 nearby face pairs on free-form surfaces (cam lobes, coils), counted and not
  analysed. Conical seats cannot be declared.
- Imported STEP parts have no Regions until A2, so they can be found but not declared.
- `Pressed` accepts any interference and reports it. The existing solid-overlap check does not see a coaxial pin that is
  too big for its bore: 1.5 mm of overlap passed. The finder reports overlaps up to its clearance distance.
- A `contact:` is not checked against its joint's own two parts; it can name surfaces of other parts.
- `--emit` proposes `Seated` for every touching flat pair, and cannot name revolved walls.
- `bank.firmasm`, `stage-a` and `stage-b` still have undeclared contacts at their root level.

**Lane.** `affected --include-slow --jobs 1`: 22 projects, 21 passed. `Aetheris.Kernel.Firmament.Tests` had one failure in
4,621, the scoping comparison above. After changing that test only, its class was rerun and passed.
