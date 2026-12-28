# Shop selection and STEP section recovery

The [shop demo](../../proposals/cam-shop-demo.md) uses the same supplier geometry throughout planning, stock comparison, controller replay and fixture review. These results are software checks. No machine was connected.

## M18 · One plate, two shops

Both jobs used the same bytes from HeliosCAD `fixtures/cam/Plate-B.step` (SHA-256 `f865343930a63181ae93941518ed641e0dc36954dc38cc470b16e8539d70af5b`). Both used the [same shop module](../../../../fixtures/Canonical/CNC/shop.firmament). Only the selected instance changed. Reproduce with the [supplier STEP commands](../../../public/firmament/cnc.md#select-a-shop) and `--flip`. Generate separate folders, lock both and build with `--post linuxcnc`.

| Shop | Machine | Slots | Facing step down / over, mm | OP10 + OP20 replay events | Programmed feed, min |
| --- | --- | ---: | --- | --- | ---: |
| Production | ReviewMill | 12 | 3 / 6 | 48 + 28 | 2.565 |
| Prototype | BenchMill | 6 | 1 / 4 | 78 + 34 | 6.692 |

Both passed the two-setup stock check on 272,000 columns, XY bound 0.212132 mm. Both removed 9,357.28 mm³ to two decimals. The bench mill used shallower facing cuts, smaller step-over and a slower feed. Feed time excludes rapids, tool changes, setup and handling. The event counts come from Aetheris replay of the posted LinuxCNC programs.

The native regression also places a drill exit 2 mm from an edge on a bonded plate. Production needs more than 1.5 mm for pad inset plus relief. Prototype needs more than 2.25 mm. Only Production accepts that proposal. Missing drills, duplicate slots and an undersized magazine each block the named shop. Manual jobs still diagnose collisions at the setup that mounts both tools.

## M19 · FreeCAD solids without feature history

Each positive specimen started with an 80 × 50 × 12 mm base. FreeCAD checked each single solid before exporting STEP. All nine were imported, proposed, locked, posted with Production and verified against the imported target. The largest absolute difference between the original FreeCAD volume and the imported STEP volume was below 0.000001 mm³. That comparison checks the geometry independently of the sampled stock test.

| Geometry | Holding | Events |
| --- | --- | ---: |
| 20 × 16 R4 pocket | Vise | 171 |
| 28 × 10 closed slot | Vise | 109 |
| Ø10 flat bore, 5 deep | Vise | 135 |
| Ø16 boss, 6 high | Vise | 585 |
| All four features | Vise | 925 |
| Four R4 outside corners | Bonded | 95 |
| Vertical slot and flat bore | Vise | 220 |
| Rectangular island and pocket | Vise | 746 |
| R4 outside, pocket, slot and flat bore | Bonded | 436 |

A cut that broke the side wall was refused at the interrupted face. An R1 pocket was recognized but needed a smaller cutter or a radius above 2.2 mm with these passes. The flat bore was milled to its floor, leaving 7 mm of material. Pointed drill bottoms, arbitrary profiles, nested pockets and flipping a part with these milled sections remain outside this workflow.

HeliosCAD keeps the mixed and rounded examples in `fixtures/cam`. Its browser suite imports both, checks access with proposed datums, and downloads the locked packages. It also selects both shops on Plate B and regenerates from a third instance typed in the shop editor. Without semantic PMI the nest result qualifies nominal probe access only.
