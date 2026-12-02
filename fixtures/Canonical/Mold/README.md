# Mold canonical fixtures

Each file is an ordinary part `Model` plus one `Mold` block that reads it. Build any of them with
`aetheris build <file>`: the part STEP and a `.mold.json` report are written side by side.

- `drafted-cup.firmament`: a 2° cup at the `Tooling` stage; releases, with one sharp inside corner (a warning) where
  the floor meets the inner wall.
- `drafted-cover.firmament`: a solid pierced cover extruded with `draft: 1.5deg` at the `Prototype` stage; every
  wall, the bore included, releases into the cavity half; it is 12 mm through, so its faces back onto thick sections
  (warnings).
- `tray-concept.firmament`: a hollow tray with vertical walls at the `Concept` stage; every wall is short of draft
  (warnings), nothing is undercut.
- `cup-textured-policy.firmament`: a typed policy Static and a textured −pull half raise the required draft.
- `drafted-compose-block.firmament`: a solid drafted Compose with a boss and a pocket at the `Prototype` stage;
  releases, with thick sections and sharp inside edges (warnings).
- `drafted-hollow-cover.firmament`, `drafted-housing.firmament`: drafted hollow Compose shells that release at the
  `Tooling` stage with an even 2 mm wall; the only findings are sharp inside edges (warnings).
- `ribbed-cover.firmament`: the drafted hollow cover with a rib (0.6 of the wall, three walls tall) and a screw
  standoff (a 1.15 mm wall) under its ceiling, each drafted 0.5°; within the rib and boss rules, their faces release
  into the −pull half, and only sharp inside edges remain (warnings).
- `autorib-cover.firmament`: four vertical screw standoffs under a drafted cover, edge-gated, with an `AutoRib` over
  them; the shortest tree is selected and proposed (a warning), and the build writes the part with it spliced in.
- `autorib-cover-ribbed.firmament`: the same part with those ribs declared verbatim; AutoRib reports each as declared,
  and the ribs pass the rib rules.
- `drafted-round-cup.firmament`: a round drafted cup with a sized edge gate and a central ejector.
- `drafted-cover-standoff.firmament`, `drafted-cover-rib.firmament` and `drafted-cover-rib-fan.firmament`:
  round drafted covers with one annular post, a two-post rib, and a four-post fan.
- `drafted-electronics-enclosure.firmament` and `rib-standoff-junction.firmament`: top-open drafted shells with
  annular standoffs and vertical fan ribs, reviewed with their rim gates and floor ejectors at the Prototype stage.
  Both reviews select the declared fan. They carry their original gate sizes and resolve the protected exterior faces.
  The enclosure also protects the standoff seats and bores used for PCB mounting.
- `cover-tool-layout.firmament`: the hollow cover with an edge gate, two ejector pins on its ceiling, a cosmetic
  top, and a house fill standard (flow ratio, knit lines on cosmetic faces) as a `Require`.
- `gated-plate.firmament`: a plate with a hole gated at one end; the knit line behind the hole runs across the
  cosmetic top (a warning at the `Prototype` stage).
- `cover-requirements.firmament`: the hollow cover held to a house standard: two Concepts applied by `Require`
  over the review's wall, draft and undercut measurements.
- `side-action-latch.firmament`: a pin hole drilled from the side is an undercut formed by the side action
  `pinCore`, which withdraws along −Y; cut into a core, a cavity and the slide's pin.
- `rod-split.firmament`: a rod molded across its axis; the parting plane splits its cylinder along the silhouette,
  and the inserts are cut after the rod's faces are split at the plane.
- `block-mid-parting.firmament`: a straight-walled pierced block parted at mid-height; its walls, corners and bore
  are cut at the plane for the inserts, and the bore's section is a shut-off.
- `housing-inserts.firmament`: the drafted housing with a vent, cut into `.cavity.step` and `.core.step` inserts;
  the vent is a shut-off.

The invalid fixtures (`fixtures/Invalid/Mold`) show undercuts (a bottle shoulder, a pulley groove, a side hole
without its action), an action that releases nothing, an unknown material, and a `Require` that fails at its
Concept's `rounded` check, an edge gate off the parting line, an ejector pin on the +pull half, and ribs and a standoff that sink at the
`Tooling` stage (`ribbed-cover-sinks`).
