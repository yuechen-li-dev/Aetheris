# Junction round near its spindle limit; sphere caps in the wireframe

**Junction round (axial compose).** Sweeping the round between a post's wall and its dome toward the
radius at which its torus closes onto the axis (`domed-post-cap-turned-rounds-deleted`, limit 4 mm):

| ρ (mm) | before | after |
| --- | --- | --- |
| 1 … 3.998, 3.9995 … 3.999999 | exact torus | exact torus, major radius 4 − ρ to 1e-12 |
| 3.999 | "Rim and Dome cross or overlap" | exact torus |
| 3.9999999 | "Rim and '' cross or overlap" | refused: leaves 5E-07 mm of 'Dome'; names 4 mm as the limit |
| 3.99999999, 3.999999999 | "Keep a through passage open …" | refused: the round replaces 'Dome'; names the sphere to trace |
| ≥ 3.9999999999 | "radius is too large" | the same, naming the 4 mm limit |

Causes and changes:
- The section check intersected every pair of spans numerically. Neighbours tangent at their shared
  vertex (the round and the dome) split their one contact by about sqrt(eps·R) under rounding, which
  read as a crossing. `TangentCarriers` decides tangent neighbours from their circles and lines.
- The round is traced at 1e-9 and the section judged at 1e-7, so remnants between those tolerances
  produced crossing and closure failures about geometry the author never wrote. A remnant under
  10 × the section tolerance is now refused by name, with the limit radius found by bisection.
- At the limit the round takes a declared face's whole extent. Every declared face must be built
  (feature accounting), so the round no longer builds there; it is refused, saying which face it
  replaces and what to trace instead. Admitting the consumption would need a language rule for a
  finish that consumes a declared face; not done here.

**Wireframe.** A sphere face bounded only by rings round its axis covers a pole no edge marks. Its
parameter window was taken from its loops, so it was empty and the face was skipped: a ball cap
on a stack vanished from `aetheris wireframe`, while the B-rep was right (the tree's exact volume
124697.0172890 mm³ against the closed form 124697.0172885). The window now runs to the covered
pole, chosen from the ring's direction and the face's orientation, and the band parity is inverted
for a cap over the +v pole.

**Evidence.**
- `SpindleRoundLimitTests` (14): exact tori to ρ = 3.999999 (both seam-split patches), and named refusals.
- `WireframeCliTests.SphereCapIsolinesReachTheCoveredPole`: a dome and a bowl.
- Lane: `affected --include-slow`, 20 projects, 0 failed.

**Verdict.** Success for the tracer and the renderer; the exact limit (a hemisphere) remains a refusal.
