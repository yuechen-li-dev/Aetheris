# M5 step 1: interior ribs and standoffs on `Compose<Hollow>`

Date: 2026-11-29

## What changed

- `Rib` and `Standoff` are admitted inside `Compose<Hollow>` (`profile`, `height`, optional `draft`, defaulting to
  the Compose's). In a solid Compose they are refused with `compose-interior-feature-needs-hollow`.
- `HollowInterior.Place` puts each one against the cavity's closed end: from the ceiling down when the body opens at
  the bottom, from the floor up when it opens at the top. The draft neutral is that end and the feature narrows
  toward the opening, so the core forming it releases toward the opening.
- Lowering: interior features are `Add` ops placed after the cavity `Remove`s, both on the undrafted path
  (`PrismaticHollowCavity`) and the drafted one (`DraftedSectionStack.DeriveHollow`). They are left out of critical
  levels and hole hosts until they are placed. `ProfileArrangementBuilder.Compose` is order-independent
  (material = any positive ∧ ¬any negative), so an interior op is an override there: a point inside one is material
  whatever removes it.
- Feature accounting issues a receipt for each interior feature that is placed.
- **Drafted slab emission fix (`PrismaticSectionStackCompiler`).** Drafted wall faces were emitted with one bottom
  and one top edge per section segment. When a rib meets a drafted cavity wall at its lower end (z = 8 in the probe),
  the wall below kept one edge spanning −34..34 while the transition cap and the slab above were split at the rib's
  junctions (x = ±0.513). That left eight open edges and a zero-volume body. Each drafted wall's edges are now split
  at the region points of their own level, which is what undrafted slabs and transition caps already did.
- Refusals with named causes: `hollow-interior-outside-body`, `hollow-interior-too-tall`,
  `hollow-interior-needs-closed-end`, `hollow-interior-missing-required-field`,
  `hollow-interior-height-must-be-positive`, `hollow-interior-invalid-profile`.

## Evidence

- `fixtures/Canonical/Hollow/ribbed-enclosure.firmament`: undrafted, 100×60×20 with a 2 mm wall, a 1.2 mm rib wall to
  wall 10 mm tall, and a 3.5/1.25 mm standoff 12 mm tall. Volume 23764.3958 mm³, equal to the closed form
  (shell + 1.2·56·10 + π(3.5² − 1.25²)·12) to 1e-9. The body is enclosed and consistently oriented.
- `fixtures/Canonical/Mold/ribbed-cover.firmament`: drafted 1.5°, with the rib and standoff at 0.5°.
  - Rib vertices sit on the draft law: 1.2 mm wide at the ceiling and 1.02546 mm at its foot
    (1.2 − 2·10·tan 0.5°). The cavity half-span is 25 − 2/cos 1.5° − z·tan 1.5°.
  - Volumes of the rib alone, the standoff alone, and both, each above the shell, match Simpson's rule over their
    linear-in-z sections (exact for these integrands) within 1e-4.
  - Mold review: every 0.5° face (rib planes and standoff cones) is −pull, exact analytic, and nothing is undercut.
    The rib reads 1.084 mm at mid-height against ABS's 1.14 mm minimum wall, a warning. That is the rib-to-wall rule's
    job (step 2).
- Invalid fixtures: `interior-rib-too-tall`, `interior-rib-outside`, `interior-rib-open-tube`,
  `interior-rib-on-solid`.
- Tests: `ComposeHollowTests` (canonical volume, refusals,
  `DraftedInteriorFeaturesNarrowFromTheCeilingAtTheirOwnDraft`) and
  `MoldTests.InteriorRibAndStandoffReleaseIntoTheCore`.

## Limits

- `Compose<Hollow>` only. `Extrude<Hollow>` has no operation list to declare them in.
- The cavity is not moved around a feature, so where one meets a wall or the closed end the material is thicker than
  the wall. No root fillet yet.
- A rib is checked against the minimum wall like any other face until the rib rules land.

## Verdict

Step 1 is in. Undrafted and drafted interior features build closed at exact volumes, and the Mold review sees their
faces on the core half at their own draft. Next: rib-to-wall and boss-wall rules (step 2).
