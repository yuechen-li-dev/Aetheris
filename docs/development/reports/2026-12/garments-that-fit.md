# Garments that fit

Goal: an agent can model clothes reliably, first for game assets. The earlier work passed two skirts and a tube top in nine notes.

## What was wrong

| Earlier | Now |
| --- | --- |
| A net of nearly inextensible springs | Warp, weft and shear per triangle, soft in compression |
| Passed only below 15% stretch of any link, which plain shear reaches at 19 degrees | Stretch along threads, shear, skin through, crossings, seam gap, stillness, and a picture |
| Seams as constraints that can open | Matching points on both sides, joined into one sheet |
| Self-contact for up to 128 points | Any size; movement bounded by the distance to the next piece of cloth |
| No friction | Friction on skin and between layers |
| Torso panels wrapped as a tube, so sleeves started outside the arms | Panels laid in front and behind, arms out, then lowered |

The last row mattered most, and no measurement showed it. The first picture did.

## Results on the rebuilt Anatolia, two processor cores

| Garment | Points | Time | Thread stretch, 99% below | Skin through | Crossings |
| --- | --- | --- | --- | --- | --- |
| T-shirt with set-in sleeves, jersey | 7,424 | 52 s | 5.5% | 0 | 0 |
| Full-circle skirt, cotton, held by its waist tape | 10,464 | 80 s | 3.9% | 0 | 0 |

## What failed on the way

- The skirt slid off three times: started below the hips, had no tape, and then the tape itself stretched because one pass per step does
  not carry tension around a loop. Tapes are now solved as whole loops against the skin.
- Sewing without contact left 837 crossings in the skirt; sewing with contact left none.
- A 12 mm T-shirt sewed one sleeve wrong when its panels started below the shoulder. Raising them fixed it at 25, 18 and 12 mm.
- A picture sent earlier in this work showed the clothes back to front on another body: Aetheris bodies face +Y.

## Anatolia

The finished gameplay body was not in `artifacts/local` any more. `scripts/rebuild-antonia-gameplay.sh` makes it again from the pinned
original and the scripts in this repository; all 53 qualified poses pass with no reversals. The file is not byte-identical to the earlier
one, which was made with another Blender version.

## The earlier solver is gone

Removed with its quad, spline and offset-contact experiments, the Vulkan twin and scene agent in Copeland, temporary fitting guides, pins,
compliances, `garment drape` and `garment build`: about 12,000 lines in the two repositories. The compiler now keeps its own small `GarmentCut`.
Nine experiment notes went too; they are in git history before this change. Aurelian has no moving cloth until a new bridge is written.

Two old specimens fit after being laid out properly: the straight skirt, now gathered by elastic instead of pinned in space, and the T-shirt
dress. The shorts do not: a straight rise bunches at the crotch.

## Next

Templates for shirt, skirt and trousers (with a curved rise); layers; clean quads, thickness and hems for export.
