# Garment specimens

Sources for `schema Garment`. See `docs/public/experimental/garments/fit.md`. Results are for the Anatolia gameplay body, which
`scripts/rebuild-antonia-gameplay.sh` makes from the pinned original.

| Source | Shows | `garment fit` |
| --- | --- | --- |
| `tee.firmament` | Measured T-shirt with set-in sleeves and a taped neckline | Fits |
| `circle-skirt.firmament` | Full circle held by its waist tape | Fits |
| `skirt.firmament` | Straight skirt gathered by elastic; one panel placed by a Pattern | Fits |
| `tshirt-dress.firmament` | Sleeves cut in one with the body; Profile Replace edits | Fits |
| `shorts.firmament` | Four panels, mirrored Profile | Does not fit yet: the straight rise bunches at the crotch, which needs a curve |
| `garmentcode-dress.firmament`, `garmentcode-dress-template.firmament` | Imported pattern, and the same with a hem parameter | Pattern only, no `Drape` |

`qualification.json` checks that the sources compile. `GarmentCode/` holds the pinned MIT-licensed upstream patterns, their design inputs and
independent curve samples.
