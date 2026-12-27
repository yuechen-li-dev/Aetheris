# Welded frames as ordinary Firmament

The Structural domain had its own names for things the language already had. `Structure`, `Node`, `Path`, `Section`, `Member`, `Joint` and `Weld` are gone. A skeleton is a `Concept Struct`, a member is a `Struct` Template, a weldment is an Assembly or Subassembly, and a weld is an `Interface<Contact>` of the new kind `Welded`. 625 lines of domain compiler, its report type and its command routes were deleted.

## How a member is made

`Placement { along: frame.Rail }` and a contact's `cut:` are settled in `AssemblyMembers`, from lines and sections, before any part is built. Each becomes something the compiler already had:

- the placement becomes `from: Origin; to: World` with a translation and a basis,
- the length becomes the Template argument that was left out,
- a sloped end becomes a copy of the Struct whose Extrude ends on a `Plane`.

The last one needed a language feature, which any part can use: an Extrude's `from` and `to` take a `Plane` of a layout. Lines stay lines and a cylinder ends in an exact ellipse, so round tubes and rounded rectangular tubes miter too. The old domain refused both.

A cut reads only lines and sections, never moves anything, and an end is cut once. There is no order among the cuts and nothing to solve.

## Kept from the old domain, and not

- Kept: the check that a miter's two faces match, raw and finished length, the end treatments, one cut for each end, the cut list with its groups, and mass.
- Dropped: choosing the miter plane by scoring two candidates. The difference of the two directions always has each member on its own side, and the other bisector never does, so there was never a choice.
- Dropped: joints and welds as columns of strings in a table. A `Pattern` over sites does this with checked names.

The workbench gives the same numbers both ways: 10 members, 4 groups, 25.931376 kg. Its STEP file now has 4 part definitions instead of 10.

## What the old domain let through

- Two crossing tubes with no joint built with no message.
- A round tube butted flat against a round tube left gaps of up to 20 mm and was reported as fitting. It is now refused.
- A 400 mm fillet on a 3 mm wall was accepted. A leg is now at most the thinnest wall. The canonical bench asked for 4 mm on 3 mm and was changed.
- A weldment could not be used inside an Assembly, and could not take parameters except through the Forge library.

## Silent losses found on the way

- A `Concept Struct` accepted any declaration, and a line to a point that does not exist. Both are refused.
- An Assembly body accepted any declaration and ignored it, including a false `Require`. An unknown one is refused. A document's own `Require` is now checked for an Assembly; before, it was only seen by a part that happened to use it.
- `Loop<Void>` in a Profile was dropped, so a tube became a solid bar. It is refused.
- `aetheris analyze volume` gave wrong volumes marked exact: a tube counted its opening wrongly (242,933 for 88,800 mm³), and a cylinder cut aslant was measured to its seam. Both now go through the boundary integral.

## Limits

- No coping of an end to a round member.
- No joint of three members cut on common planes. Two cuts on one end are refused.
- An Extrude with a sloped end cannot carry holes yet, so a mitred member with drilled holes cannot be written.
- The weld list gives the length all round the cut end. Which part of it is welded is not modelled, and the STEP file carries no weld symbols.
- Pieces that are mirror images, or the same piece turned end for end, are listed apart.
- The Piping domain has the same debt and was left alone.
