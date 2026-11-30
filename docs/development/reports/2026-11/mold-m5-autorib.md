# M5 step 3: AutoRib on the Mold path

Date: 2026-11-29

## What changed

- **`AutoRib` declaration in the Mold block.** Fields: `supports` (standoff names), `gate`, `keepOut`, `height`,
  `draft`. Parsing and declaration errors go to `mold-autorib-invalid`. Those errors are an unknown or non-standoff
  support, a non-round standoff, fewer than two supports, supports on different closed ends or frames, an unknown
  gate, an unknown keepOut, or an unknown field.
- **`MoldAutoRib.Judge`** (PlasticShell) runs once per review on the part as built. It uses the compiler's interior
  report (step 2) for the standoffs' centres and radii and the Mold's gate.
  - **Candidates:** `perimeter-ring`, `gate-fan` (from the support nearest the gate) and `shortest-tree` (Prim).
    - Ribs run between standoff centres and end halfway into each boss wall: (outer + core)/2, or outer/2 when solid.
    - Width is RibThicknessRatio × nominal.
    - Height is min(RibHeightRatio × nominal, shortest support), unless given.
    - Draft is the supports' shared draft, unless given.
  - **Eligibility:**
    - each rib's corners lie in the boss walls;
    - it clears the other standoffs;
    - its clear length is at least 2 walls;
    - keepOut;
    - from the rib's tip toward the closed end, sampled along its clear length, the first mesh crossing is a rib
      height away (attached to the closed end, inside the cavity, not through a wall);
    - **the part builds with the ribs spliced in.** The Mold's source is spliced (profiles before the Compose, Ribs at
      the end of its body) and compiled. Every kernel refusal becomes that candidate's rejection.
  - **Utility** (the X0a terms, adapted): support 0.30 (connectivity 0.7, redundancy 0.3), flow 0.25 (rib midpoints
    to the gate, over the ring's length), sink 0.15 (largest boss degree), length 0.20 (against twice the ring), and
    simplicity 0.10. The Judgment Engine selects, with ties by candidate order.
  - **Rejections** are listed from the candidates, so they are kept when a network is selected too. The engine
    returns them only on failure.
  - **Status** of each selected rib against the part: `Declared` (same name, footprint to 1e-6 after the emitted
    4-decimal rounding, height, draft), `Proposed`, or `Differs`.
- **Report:** `MoldReport.AutoRibs` (`MoldAutoRibEvidence`) holds the candidates with all terms, the selection, and
  the emitted `Polygon2`/`Profile` declarations and `Rib` lines. `aetheris build` writes the whole source with the
  proposed ribs spliced in as `<output>.autorib-<name>.firmament`.
- **Findings:** `mold-autorib-proposed` and `mold-autorib-no-eligible-network`, each a warning, and an error at
  Tooling.
- **Kernel (`DraftedSectionStack.CheckJunctions`).** A junction between two operations' walls where one is curved was
  always refused in a drafted stack. It is now admitted when both walls are vertical (each curve is the same in the
  slab's two sections), which meet along a vertical line. Drafted-meets-curved is still refused.

## Evidence

- `fixtures/Canonical/Mold/autorib-cover.firmament`: four vertical 2.4/1.25 mm standoffs under a drafted 1.5° cover,
  with an edge gate at (0, −25, 0).
  - All three candidates build. Utilities: ring 0.673, fan 0.657, tree 0.705. The tree (98 mm: a_d, a_b, b_c) is
    selected and proposed.
  - Ribs are 1.2 mm wide, 6 mm tall, at 0°, ending at 1.825 mm from each centre.
- `fixtures/Canonical/Mold/autorib-cover-ribbed.firmament` is the build's spliced output.
  - The test checks the emitted part source equals this fixture, so they cannot drift.
  - Its review reports all three ribs `Declared` with no proposal, and each rib at 1.2 mm (0.6 of the wall) with 3
    faces and no problem.
- **Volume:** ribbed − bare equals Σ 6 mm × (strip − the two circular segments inside the standoffs), in closed form
  within 1e-4.
- **Drafted standoffs (0.5°):** every candidate is rejected with the kernel's `compose-draft-curved-junction`, and
  the finding lists all three. Drafting the declared ribs to 0.5° is still refused by the kernel.
- `keepOut: [shortest-tree]` selects the ring (4 ribs) and keeps the tree's rejection.
- At Tooling, an undeclared proposal is an error.
- Declaration errors are tested one by one.

## Limits

- Drafted ribs cannot join drafted or round standoffs: the junction is a conic, which the drafted section stack does
  not build. AutoRib therefore defaults to the supports' draft, and the canonical part uses vertical standoffs, which
  the draft check reports at 0°. This is the same decision X0a reports for its constant-section ribs.
- Supports must be round standoffs on one closed end. Ribs to walls (gussets) are not proposed.
- The buildability gate compiles the part once per candidate with pending ribs: three extra builds.

## Verdict

Step 3 is in. AutoRib on the Mold path emits declared, buildable ribs, and its judgment is visible end to end. Next:
reproduce X0a and retire `Model{PlasticShell}` (step 4).
