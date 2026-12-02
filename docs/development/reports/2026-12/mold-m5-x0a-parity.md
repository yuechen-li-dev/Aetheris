# Compose and Mold parity for the drafted enclosure and rib junction

The [drafted electronics enclosure](../../../../fixtures/Canonical/Mold/drafted-electronics-enclosure.firmament) and the
[rib–standoff junction](../../../../fixtures/Canonical/Mold/rib-standoff-junction.firmament) are the Compose and Mold twins of
`plastic-shell-enclosure.firmament` and `plastic-shell-rib-standoff-junction.firmament`. Both build and validate at `Prototype`
with the original gate and ejector coordinates and the fan ribs selected and materialized by PlasticShell X0a.

| Check | Drafted enclosure | Rib–standoff junction |
| --- | --- | --- |
| Wall | X0a checks the exact 2.2 mm cone offset and floor. Mold finds 2.200 mm nominal and a 2.331 mm local maximum. Five faces exceed 2.3 mm. | X0a checks the exact 2.0 mm cone offset and floor. Mold finds 2.000 mm nominal and a 2.181 mm local maximum. One face exceeds 2.1 mm. |
| Draft | Both routes measure the shell at 5.710593°, above the required 3°. X0a reports zero draft on seven features. Mold reports 72 zero-draft face pieces using its 0.5° interior threshold. | Both measure the shell at 6.340192°, above 3°. X0a reports zero draft on five features. Mold reports 56 zero-draft face pieces using 0.5°. |
| Pull and parting | Both admit release. Mold finds zero undercut faces and one closed rim loop at Z = 20 mm. | Both admit release. Mold finds zero undercut faces and one closed rim loop at Z = 18 mm. |
| Gate and flow | Original edge gate is on the rim. X0a's maximum geometric proxy is 111.8 mm. Mold's voxel flow length is 145.85 mm, with a flow ratio of 66.29 and 21 knit lines. | Original edge gate is on the rim. X0a's proxy is 92.0 mm. Mold reports 122.92 mm flow length, a flow ratio of 61.46 and 11 knit lines. |
| Ejectors | All four 4 mm ejectors pass both checks. Mold also checks a 0.5 mm clearance ring. | The 3 mm ejector passes both checks, including Mold's 0.5 mm clearance ring. |
| AutoRib | X0a picks its fan (0.674 versus 0.660 for its perimeter). Mold admits the fan (0.616) and picks the perimeter ring (0.626, versus 0.618 for the shortest tree). The twin retains the built fan. | Both pick the same fan. In Mold it ties the shortest tree at 0.559 with the same two links. Candidate order selects the fan. The two precise rib declarations report `Differs` due to footprint rounding. |

The fixture pull is `-Z` because Mold calls its negative-pull half the ejecting core. The physical core still withdraws
toward the `+Z` opening as it did in X0a. Changing the enclosure twin to `pull: +Z` rejects all four original ejector seats.
Both twins retain 7 mm outer and 3 mm inner standoff diameters, vertical ribs and standoffs, and the original rib widths and
heights (2.2 × 5 mm for the enclosure, 2 × 4 mm for the junction). The widths are measured in cross-section.

Mold reviews local rolling-ball wall thickness beyond X0a's cone-and-floor witnesses. It compares against the specified
limits directly. X0a applies a 0.05 mm tolerance to its two measurements. Mold also flags the 2 mm boss walls against the
default ABS ratio of 0.6 and reports sharp inside corners. The preserved parts carry prototype findings. The enclosure
checked at `Tooling` fails on the interior draft, local thick-wall findings and proposed rib changes.

## Baseline STEP and measurement evidence

All four STEP files reimport in Aetheris as one manifold body with matching bounding boxes within 1e-12 mm. Shape comparison
matches all 21 enclosure and 17 junction analytic carriers. Compose splits some of those supports into more faces
(36 to 114 and 27 to 95, respectively). The sampled overlap check is 99.52% and 99.49% respectively at 170 columns along
the longest axis. Its inputs are two different tessellations of the curved boundary.

Open CASCADE independently reads both pairs as valid. Its integrated volumes agree with the frustum, boss annulus and
rib-strip volume formula within 3e-8 mm³. For that formula, subtract the offset inner frustum starting at the floor.
Add the standoff annuli over their height and the rib strips outside the boss circles over the rib height.

| Volume (mm³) | Closed form and OCCT | Aetheris compound X0a | Aetheris compound Compose |
| --- | ---: | ---: | ---: |
| Enclosure | 37248.364158 | 36844.891493 | 37223.045824 |
| Junction | 23020.133221 | 22764.155181 | 23004.074018 |

At baseline, the Aetheris compound and Mold paths called `BrepMassProperties.Evaluate`, which skipped the general exact boundary-integration
lane and returned `DeterministicTrimmedFaceTriangulationBoundaryIntegral` for these parts. The compound JSON set
`volumeExact: true` for all four files. Calling `TryEvaluateExactVolume` directly took the `ExactBoundaryIntegral` path for
all four and agreed with OCCT within 4e-7 mm³. This isolates a reporting and call-path gap.

## Gaps found in the baseline

- The enclosure's AutoRib sidecar adds two perimeter ribs and retains the diagonal from the authored fan. Its five ribs
  are a change to the part and need a design decision before adoption.
- AutoRib's declaration check compares against its four-decimal emitted footprint at a 1e-6 mm tolerance. The precise
  junction ribs pass width but report `Differs`. Replacing just their corners with the emitted literals changes the status
  to `Declared` and makes the width 2.0000165 mm, which triggers two `mold-rib-too-thick` warnings. The twins keep the
  precise footprints.
- Mold carries gate kind and position, with no gate-size field corresponding to X0a's 1.2 mm and 1.0 mm gate metadata.
  X0a's named protected regions and tooling targets have no direct equivalent in Mold's geometry-derived contacts and
  cosmetic selectors. These declarations need a deliberate migration policy.
- Measure reports need to distinguish boundary integration from tessellation fallback. The remaining X0a fixtures still
  need their own parity checks before retirement.

## Parity after the fixes

AutoRib now compiles and reviews each candidate's actual source edit. It retains authored ribs by default. The
`replaceRibs` field authorizes removing or changing specific ribs of the network. Wall, voxel flow and knit lines
come from the edited part. Connectivity, redundancy, total length and simplicity use the actual active network.

- The enclosure keeps its three authored fan ribs. The add-only ring and tree both produce the same five-rib model.
  It raises the sampled maximum wall from 2.331 to 2.386 mm and the knit line count from 21 to 24, with the same
  145.846 mm maximum flow length. Both score 0.726 versus the fan's 0.763.
- Moving only E1 to `[0mm, -25mm, 2.2mm]` reproduces the former bad sidecar. The existing fan clears E1. The
  ring and tree edits each fail Mold with `mold-ejector-misplaced` because E1 is 1.1 mm off the edited part.
  The fan remains selected and requires no sidecar.
- The junction reports both precise 2 mm ribs as `Declared`. An explicit `width: 1.8mm` and
  `replaceRibs: [Support_A_C, Support_B_C]` replaces those two ribs. The generated sidecar validates
  through the CLI and reports them as `Declared` at 1.8 mm.
- Both twins carry gate size. `Protect` resolves the base bottom and exterior sides through exported STEP face
  entities in both cases. The enclosure additionally resolves all four standoff seats and bores. Moving the
  junction gate to its protected outside bottom fails the tool-contact check.

| Boundary-integral volume (mm³) | X0a STEP | Compose STEP | Compose shot mass (g) |
| --- | ---: | ---: | ---: |
| Enclosure | 37248.364157227 | 37248.364157517 | 39.110782 |
| Junction | 23020.133220903 | 23020.133221162 | 24.171140 |

Before the AP242 note migration, both Compose STEP files had the same SHA-256 as their baseline exports. All four volumes agree with
OCCT within 4e-7 mm³. The part, cavity, and core in the split rod and pierced-block fixtures now use boundary
integration. Their volumes balance to the mold block. The split rod's cavity and core STEP reimport and contain
zero pcurves. The UV traces recovered for integration are internal to Mold.
On the legacy OCCT nut-and-bolt fixture's `bolt.step`, `analyze compound` reports 3667.3793 mm³ as an estimate
and reports its available bound.

## X0a retirement

The CLI now builds, validates, inspects and verifies the migrated parts through Compose and Mold. Legacy source
and the old schema receive a migration diagnostic. The specialized product compiler and its dependent experimental
height-field export are removed. The built-in module keeps its existing ID and advertises the Mold capabilities.

| Legacy input | Replacement | Boundary-integral volume (mm³) | Analytic carriers matched |
| --- | --- | ---: | ---: |
| Basic | `drafted-round-cup.firmament` | 10592.532184 | 5 of 5 |
| Materialized standoff | `drafted-cover-standoff.firmament` | 18442.164532 | 8 of 8 |
| Materialized rib | `drafted-cover-rib.firmament` | 20332.680944 | 13 of 13 |
| AutoRib materialized | `drafted-cover-rib-fan.firmament` | 32000.274877 | 21 of 21 |
| Enclosure and materialized enclosure | `drafted-electronics-enclosure.firmament` | 37248.364158 | 21 of 21 each |
| Rib/standoff junction | `rib-standoff-junction.firmament` | 23020.133221 | 17 of 17 |
| Language burn-in enclosure, 9 mm posts | `molded-enclosure.firmament` | 37374.027864 | 21 of 21 |

The duplicate enclosure fixtures share one replacement. The cup retains the rim location and size of the legacy
point gate using Mold's edge gate. All eight comparisons match bounding endpoints within 1e-12 mm and exact-boundary
volume within 5.5e-7 mm³. Mesh overlap at 85 columns is 99.42 to 99.59 percent. Open CASCADE validated every
legacy and migrated STEP independently. Each migrated product is one closed solid with analytical supports and zero
rational B-spline surfaces.

Mold now emits AP242 notes for the review, gate and pin contacts, molded standoffs and wholly declared rib networks.
The exported face map keeps the associations separate, including distinct standoff groups. Authored PMI is retained.
The sidecar carries the measured checks and proposed edits. All 23 canonical Mold fixtures build through the CLI.

The replacement regressions cover cavity collapse, an exterior-breaking standoff, undercut, insufficient draft,
bad parting, misplaced gate and ejector, oversized bosses, no eligible rib network, and drafted curved junction
and ejector collisions during candidate review. Mold applies its stage policy to manufacturability findings.
The two legacy oversized-boss inputs share one regression. The former disconnected-network input admits the
modern shortest-tree candidate, which proves it connects both supports. Drafted ribs that require a conic
intersection with a round standoff still receive an explicit kernel refusal.

## Reproduce

Build each original fixture from revision `3df3d642` and its current twin with `aetheris build <source> --output <evidence-dir>/<name>.step --json`.
Compare the `.plastic-shell.json` and `.mold.json` sidecars. Run
`aetheris analyze compare <legacy.step> <compose.step> --shape --shape-resolution 170 --json` for bounds, topology and
carriers. Run `aetheris analyze compound <part.step> --json` to reproduce the reported Aetheris volume. The OCCT check used
STEPControl transfer, BRepCheck validity and adaptive BRepGProp volume integration with triangulation disabled.
BREPBench's analytic reader measured both Compose STEP files but rejected legacy face loops on X0a faces #482 and #363.
