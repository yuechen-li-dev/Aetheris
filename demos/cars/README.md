# Cars

An original rear-engined fastback for games, built from master surfaces, in three versions: street, race and the Claude-mobile. Each comes at three levels of detail, as glTF.

Experimental. The builder is Python beside Aetheris and not yet Firmament.

![The three cars](preview.jpg)

## Build

Python 3 with `numpy scipy scikit-image matplotlib pillow meshoptimizer`.

```
mkdir -p ../../artifacts/local/demos/cars
python3 pipeline/build.py ../../artifacts/local/demos/cars            # all three
python3 pipeline/build.py ../../artifacts/local/demos/cars street     # one
```

`pipeline/shot.py model.glb picture.png f34,r34,side,name` takes studio pictures (add `zebra` for reflection lines). It needs Playwright, and `THREE` pointing at an installed `three` package.

## Change the shape

| To change | Edit |
| --- | --- |
| Proportions, roofline, wings, nose, tail | the named curves at the top of `coupe.py`, a few (station, value) points each |
| Blend sizes | the radii in `lower`, `cabin` and `__call__` in `coupe.py` |
| Doors, glass, lamps, intakes, shut lines | the outlines in `build.py`, each drawn in one view and cut into the surface |
| Paintwork | `livery.py`, in car metres |
| The name | `letters.py` holds the letters; `build.py` places them |

## The files

Metres, +Y up, nose towards -Z. Each wheel is its own node with the pivot at the hub, turning about X; calipers are separate and do not turn. Paint has a UV atlas with separate left and right sides. The glass and lamp lenses are transparent. Meshes are visual only: there is no collision shape and no baked lighting.
