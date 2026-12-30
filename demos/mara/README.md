# Mara Venn

Mara Venn is a fictional adult character and the base model for the common humanoid runtime: a full body with a 127-joint skeleton, 21 face shapes, eyes, teeth, brows, a crop and long moving hair, drawn in the browser by WebGPU on Three Telos.

Experimental. File formats here can change without notice.

- `web/` is the page: skeleton (`body.js`), hair motion (`locks.js`), the Telos pass that draws her (`character.js`), shaders and packed data.
- `pipeline/` rebuilds that data from reference pictures. Everything needed to restart from any late stage is checked in.

## See her

```
npm --prefix ../../Aetheris.Web.Runtime/telos ci
npm --prefix ../../Aetheris.Web.Runtime/telos run build
python3 pipeline/serve.py
```

Open the address it prints in a browser with WebGPU. The page loads `three` from a CDN for vector math.

## Download her

Rigged models for other engines are on the [`mara-1.0` branch](https://github.com/yuechen-li-dev/Aetheris/tree/mara-1.0): [long hair](https://github.com/yuechen-li-dev/Aetheris/raw/mara-1.0/mara-venn-long-hair.glb) or [crop](https://github.com/yuechen-li-dev/Aetheris/raw/mara-1.0/mara-venn-crop.glb). Standard glTF in metres, 127 joints, 21 face shapes. `python3 pipeline/release.py <folder>` rebuilds them from `web/data`. They leave out what only the page can do: moving hair strands, light bleeding through skin, and the shape corrections for the eight poses. Joints named `_proc` share out arm and leg twist and need a constraint in your engine.

## Change her

Python 3 with `numpy scipy opencv-python-headless embreex mediapipe playwright`, plus .NET 10 for the hair. Set `PY` if `python3` is not the right interpreter. Two third-party inputs are not checked in:

| Put in | Get from |
| --- | --- |
| `pipeline/external/mhr/repo` | https://github.com/facebookresearch/MHR (v1.2.2) |
| `pipeline/external/mhr/assets0` | `lod0.npz` (2.7 GB) and `rig.npz` from that release |
| `pipeline/external/antonia` | `Antonia-1.2.obj` and `README` from https://github.com/odf/Antonia.Polygon at `08c9767` (only to redo `body/antonia_parts.npz`) |
| `pipeline/external/ict` | https://github.com/ICT-VGL/ICT-FaceKit (only to redo the mouth) |

| To change | Edit | Then run, from `pipeline/` |
| --- | --- | --- |
| Poses | `body/poses.py` (limb directions, not angles) | in `body/`: `poses.py`, `touch.py` (does a hand sink into her?), remove `corr.npz`, `exportb.py` |
| Neck, hands, feet | `body/neck.py`, `body/rebind.py`, `body/graft.py`, `body/graftskin.py` | `seat.sh`, then `hair.sh` |
| Body skin, outfit, hems | `body/bakeb.py`, `body/finb.py` | in `body/`: `bakeb.py`, `finb.py`, `exportb.py` |
| Body shape | `body/fitb.py`, `body/splice.py` | in `body/`: both, remove `corr.npz`; `seat.sh`; `hair.sh` |
| Long hair | `longlocks.py` (spines), `hairlong.py` (strands) | `dotnet build hairloft -c Release`, `long.sh` |
| Crop hair | `locks.py`, `hairlofts.py` | `hair.sh` |
| Face, eyes, mouth | `l_bake.py`, `l_lids.py`, `l_parts.py`, `rig.py`, `rig2.py` | `all.sh`, then the body shape steps from `patchrig.py` on |

Order matters: `export.py` rewrites `web/data/mara.json`, so `exportb.py` and then `long.sh` must follow it. `rig2.py` writes `rig.npz`; copy that to `rig_bust.npz` before `patchrig.py`, which reads the bust and writes the body version.

`shot.py` renders stills in headless Chromium without a GPU (about 40 s each with long hair):

```
python3 shot.py '[{"n":"walk","pose":"Walk","view":"whole"}]' '[900,900]'
```

## Put her in another scene

She is one custom pass on a `TelosHost`, so she stands among ordinary models and shades them:

```js
const mara = await Character.join(host);   // host: any TelosHost whose page serves web/data and web/shaders
mara.render(expressionWeights, state, seconds);   // see app.js for the state
```

She casts onto the host's shadow map but does not receive shadows from other models, and she keeps her own
key light (`state.light`).

## Units

Centimetres in head scale, Y up, facing +Z, floor at y = 23.2. She is 148.7 tall in these units; multiply by 1.15 for 170 cm.

## Known limits

- Toes are separate shapes but bend together. Hand and foot skin is painted by rule, not from photos, and is the same on both sides.
- Hair cuts into a fully raised shoulder, and locks do not collide with each other.
- Shape corrections exist for the eight named poses only, not for slider poses.
- The outfit is painted on the body, not separate cloth.

## Sources and licences

She is CC BY 4.0 and the code is AGPL-3.0; see [LICENSE.md](LICENSE.md). The parts below keep their own licences. Full texts are in `web/notices.txt`.

- Body and head topology, skeleton, expressions: Momentum Human Rig, Meta, Apache 2.0. Reshaped and cut.
- Hands and feet: Antonia Polygon 1.2 by Olaf Delgado-Friedrichs, with phantom3D, MikeJ and others, CC BY 3.0. Refitted to her
  joints, subdivided and rejoined. No endorsement is implied.
- Mouth interior and mouth shapes: ICT-FaceKit, USC, MIT.
- Reference pictures in `pipeline/ref` and `pipeline/body/b*.jpg` were made with GPT image generation for this project.
