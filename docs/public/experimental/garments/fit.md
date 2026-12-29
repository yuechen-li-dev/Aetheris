# Fitting a garment

> **Experimental.** Garment work is research, not part of the supported product. Its APIs, syntax and results may change or be
> withdrawn. See [experimental modules](../README.md).

`aetheris garment fit` sews a pattern on a body, moves the body into the pose the garment is worn in, lets the cloth hang until it is
still, and draws the result.

```sh
aetheris garment fit fixtures/Canonical/Garment/tee.firmament --body antonia.gameplay-body.json --out-dir out
```

| File | What it is |
| --- | --- |
| `sheet.png` | Four views, where the cloth is tight, how much room it has, and four horizontal cuts through body and cloth |
| `film.png` | The panels as laid out, then every stage up to the finished garment, front and back |
| `garment.obj` | One closed sheet, metres, Z up, grouped by panel. Texture coordinates are the flat cut in metres, so the weave runs along the real grain |
| `garment.usda` | The same sheet for USD, with a face subset for each panel |
| `body.obj` | The body in the finished pose |
| `fit.json` | The measurements, and under `problems` what still has to be put right, in words |

The command returns 0 when there are no problems and 2 when there are.

## When it does not fit

Look at `film.png` first. Its first frame is the layout you wrote, and most failures start there.

- **Lay panels in front of and behind the body, not wrapped around it.** Only a sleeve is wrapped, around its arm.
- **Sew with the arms out and lower them afterwards**, with a `PoseTransition`. With the arms down, a wide skirt is sewn over the hands
  and a sleeve starts outside its arm.
- **Start high.** Shoulder seams have to close over the shoulder. If the panels start below it, they jam against the arm.
- **Tape edges that carry the garment.** A curved waist or neckline is cut across the grain and stretches a third longer under its own
  weight. `Stay` sews in a tape, as a tailor would:

```firmament
Stay waist { edges: [front.edges.Waist, back.edges.Waist]; }
Stay cuff { edges: [sleeve.edges.Cuff]; length: 0.8; }   // elastic: gathers the edge to 80%
```

- **Leave room for the cloth itself.** With `clearance: 3mm` a waistband has to be about 19 mm longer than the waist.

## Fabrics

`Fabric cloth { kind: Linen; }` with `Cotton`, `Linen`, `Denim`, `Wool`, `Silk` or `Jersey`. `arealDensity` and `thickness` can be set
over it. Weights and bending are typical values for each cloth, not measurements of a bolt.

## How it works

Both sides of a seam get matching points, so a closed seam becomes one continuous sheet: it cannot gap later. Cloth resists stretch
along warp and weft and shear between them separately, and gives way in compression, which is what makes folds. Between two contact
checks no point may move more than 45% of its distance to the nearest other piece of cloth, so layers do not pass through each other.
Where a seam closed over something already crossed, contact lets go until it comes free. Garments finer than about 19 mm are sewn on a
coarser cut first and then refined through the flat pattern.

## Limits

- One fabric per garment and one garment at a time: no layers yet.
- Finer cloth behaves slightly stretchier than coarse cloth of the same fabric.
- The shape is the simulation mesh: triangles, no thickness, no hems, and not yet a game or DAZ asset.
- About one minute for a T-shirt of 7,400 points on two processor cores.
