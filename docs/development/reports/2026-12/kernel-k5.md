# Dimension witnesses and dense PMI on the bearing mount

Compared the same [source](../../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) at `719a92fe` and on the K5 branch. Run these with a Release CLI at each revision.

```text
aetheris drawing generate fixtures/Canonical/PMI/showcase-bearing-mount.firmament --out-dir out --json
aetheris build fixtures/Canonical/PMI/showcase-bearing-mount.firmament --output out/mount.step
aetheris mesh out/mount.step --format glb --output out/mount.glb --json
```

## Read the sheets

The two A3 sheets still assign 28 geometric records across eight bundles. Sheet 2 now has three radial leaders in place of three detached captions. Trace the Ø44 hub and Ø22 bore to different circles, then follow the 4X note to a counterbore mouth. Its axial section supplies the Ø11 seat, 6.5 depth and Ø6.6 shaft. Each leader searches both sides and several angles and margins. Labels and strokes already placed exclude candidates. Fewer outline crossings take priority over a short leader.

On the exported sheets, the three leaders have no mutual crossings. The layout validator found zero text/model, text/text or text/leader collisions and zero failed annotations. The long segment and shoulder of each leader match the drawing IR within 0.0011 mm in PDF paths read via Poppler, SVG paths and PPTX line transforms. The asymmetric regression moves one mounting hole and one pocket and changes both heights. It checks the selected tips against the revised axes and radii.

## Read the 3D drawing

The STEP bytes and the GLB body positions and indices matched across runs. All 37 PMI nodes survived. Only the anchor and label position fields changed in the node PMI metadata. The 78 mm mounting coordinate now starts at the near hole, avoiding 106 mm of extension line across the part. The two pockets and the hub share a 3X location label in the unbundled export. The basic bore coordinate stays boxed and separate. In a bundled projection the pocket pair and hub receive independent labels. A changed limit splits the pair again.

| Orthographic eye direction | Overlapping panel pairs, before → after | Other annotation line segments entering a panel, before → after |
| --- | ---: | ---: |
| Top (0, 0, 1) | 9 → 0 | 12 → 0 |
| Front left (−1, −1.27, 1.1) | 9 → 0 | 21 → 0 |
| Front right (1, −1, 1) | 9 → 0 | 25 → 0 |

Measured from GLB position buffers with Z up. Project backing quads and drafting lines, exclude edge-on panels, part edges and same-mesh lines, and test for interior overlap using separating axes. In each projection the five principal feature leaders had zero mutual crossings in both versions. Dimension lines can still cross extension lines. The checks cover three viewing directions, without depth filtering. The layout is static and does not guarantee clearance from every camera or after manual moves.

## Qualification

The Release `affected --base 719a92fe` lane passed 6,491 tests in 14 projects. The default filter excludes slow, corpus, release and opt-in suites. The two PDFs contained the same words with the same frequencies. Both kept five views, five tables and 24 annotations. The GLB regression projects the emitted display meshes independently of the placement search and checks every panel against other panels and drafting strokes.

The CAD definition still lacks an angle tolerance on the perimeter break. Review the seat-to-shaft relationship separately. The drawing retains **INCOMPLETE REQUIREMENTS**. Layout clearance gives no manufacturing approval.
