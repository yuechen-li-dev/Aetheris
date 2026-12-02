# Migrating PlasticShell files

Firmament builds molded shells with `Compose<Hollow>` and reviews tooling in a separate `Mold` block.
The [round cup](../../../fixtures/Canonical/Mold/drafted-round-cup.firmament) is a complete example.
The [drafted enclosure](../../../fixtures/Canonical/Mold/drafted-electronics-enclosure.firmament) adds
annular standoffs, ribs and protected mounting faces.

- Declare the outside profile and draft in `Compose<Hollow>`. Keep the wall thickness, opening and parting station.
- Use `Standoff` profiles with an inner loop for bores, and `Rib` profiles for reinforcement.
- Declare the material, pull direction, parting, gates and ejectors in `Mold`. The physical ejecting core is the
  negative-pull half. A top-opening shell that ejects toward `+Z` therefore uses `pull: -Z`.
- Use `Protect` to name the surfaces that must stay free of gate and pin contact. `AutoRib` reviews proposed
  edits, and the part declares any ribs that are adopted.

Run `aetheris validate part.firmament --json` to see the findings, and `aetheris build part.firmament --json`
to export the STEP and the Mold report. See [Mold tooling review](mold.md) for selectors, policies, and limits.
