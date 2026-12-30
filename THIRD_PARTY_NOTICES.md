# Third-party notices and data provenance

Aetheris source code is licensed separately under the GNU Affero General
Public License v3.0 (`AGPL-3.0`), with some libraries also offered under GPLv3
and Three Telos under MIT;
see [LICENSING.md](LICENSING.md). The assets below retain their respective
licenses, terms, and provenance and are not relicensed as Aetheris source code.

## CADability triangulation predicates

`Aetheris.Kernel.Core/Numerics/RobustPredicates.cs` adapts the orientation
and incircle filters and expansion sum from [CDTPredicates](https://github.com/FriendsOfCADability/CADability/blob/9e9ece0ac8a30e9d921c6f6b167532d18e28ff9e/CADability/CDTriangulation.cs#L8-L131).
The following [MIT notice](https://github.com/FriendsOfCADability/CADability/blob/9e9ece0ac8a30e9d921c6f6b167532d18e28ff9e/LICENSE) applies to that code.

Copyright (c) 2020 SOFA GmbH

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## Earcut polygon triangulation

`Aetheris.Kernel.Core/Brep/Tessellation/EarCutTriangulator.cs` adapts the
Mapbox Earcut algorithm. X4 reuses this existing C# utility; it adds no binary
geometry dependency. Upstream source and license:
https://github.com/mapbox/earcut (ISC).

ISC License

Copyright (c) 2026, Mapbox

Permission to use, copy, modify, and/or distribute this software for any purpose
with or without fee is hereby granted, provided that the above copyright notice
and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH
REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF MERCHANTABILITY AND
FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT,
INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS
OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER
TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF
THIS SOFTWARE.

## Stride rendering functions

The GGX distribution, Fresnel and environment polynomial in
`Aetheris.Web.Runtime/telos/src/shaders/mesh.wgsl`, and the box-against-frustum test in
`Aetheris.Web.Runtime/telos/src/surfaces.ts`, were rewritten for WGSL and TypeScript from
[Stride](https://github.com/stride3d/stride).

MIT License. Copyright (c) .NET Foundation and Contributors, and Silicon Studio Corp.

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the
following conditions: The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A
PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR
ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Mara Venn character demo

`demos/mara` contains geometry, skeleton, weights and expression shapes derived
from **Momentum Human Rig v1.2.2** (Copyright Meta Platforms, Inc. and
affiliates, Apache License 2.0), reshaped and cut, and mouth geometry derived
from **ICT-FaceKit** (University of Southern California, MIT License), scaled
and fitted. Both keep their own licenses and are not relicensed as AGPL code.
Full texts: `demos/mara/web/notices.txt`.
Her hands and feet are adapted from **Antonia Polygon** (CC BY 3.0, credited below).

## Antonia Polygon original base figure

The HUMANOID-X1 adoption candidate is based on **Antonia Polygon** by
**Olaf Delgado-Friedrichs**, with contributions from phantom3D, MikeJ and
others credited in the original package. The original figure is licensed under
[Creative Commons Attribution 3.0 Unported](https://creativecommons.org/licenses/by/3.0/).
Source: [Antonia 1.2.0](https://github.com/odf/Antonia.Polygon/tree/08c9767691daad1382dfc6980ee83e31514b4879).
The original notice is preserved without modification at
`fixtures/Canonical/Humanoid/antonia-original-LICENSE.txt`; exact input hashes
and component scope are in the adjacent `antonia-original.sidecar.json`.

Aetheris modifies/adapts selected original body and eye geometry by converting
the coordinate frame, freezing binding triangles, assigning stable identities
and provisional semantic regions, constructing joint proxies and skin weights,
and testing a neutral A-pose conversion. Original vertex/polygon mappings are
retained. **No endorsement is implied**, and Aetheris makes no exclusive
authorship claim over the adopted topology. These derived geometric assets
retain their source license and attribution; they are not relicensed as AGPL code.

Source and expanded derived geometry are generated under ignored
`artifacts/local/humanoid-x1/`; this repository tracks the original notice,
admission manifest, reproducible implementation and compact evidence. The
candidate has **not** been promoted to the canonical adult runtime. No
CharMorph/Blender conversion, source rig/weights, textures, morph arrays,
shared libraries, or separately distributed extras are consumed by this path.

## Stanford Bunny

The reconstructed Bunny evidence under
`docs/development/milestones/geometry/artifacts/bunny-m4/` derives from the Stanford Bunny
`bun_zipper.ply`, credited to the Stanford University Computer Graphics
Laboratory. The repository's existing provenance record states that Stanford
permits free mirroring and redistribution with acknowledgment and that
commercial use requires Stanford's permission. The dataset terms and original
model are linked from the preserved provenance record:
`docs/development/milestones/geometry/artifacts/bunny-m4/README.md`.

The original Stanford Bunny archive/model is not bundled in this repository;
the M4 directory contains Aetheris-generated derived evidence. Those derived
assets remain subject to the recorded Stanford dataset terms.

## NIST STEP AP242 test models

The STEP files under `testdata/step242/nist/` retain their original filenames
and identify themselves in their STEP headers as originating from the NIST MBE
PMI Validation and Conformance Testing Project. One preserved copy is also
distributed with the PMI injection demo at
`demos/Aetheris.PmiInjectionDemo/assets/nist_ftc_11_asme1_ap242-e2.stp`; its
path-level provenance is documented in that demo's `README.md`.

These test models are reference/test data made available by the National
Institute of Standards and Technology. NIST does not endorse Aetheris, no NIST
code is represented as part of Aetheris, and the models are not represented as
AGPL-licensed or authored by Aetheris.

## SO-101 robot arm part (TheRobotStudio SO-ARM100)

`testdata/step242/community/so101/Under_arm_SO101.step` is an unmodified part
of the SO-101 arm from TheRobotStudio's SO-ARM100 project
(https://github.com/TheRobotStudio/SO-ARM100), licensed under the Apache
License, Version 2.0. It is used as import test data only; it is not
represented as AGPL-licensed or authored by Aetheris.

## GarmentCode sewing-pattern reference and interchange

The GarmentCode curve-coordinate and stitch conventions used by
`Aetheris.Kernel.Firmament/Garment/GarmentCodeImport.cs`, and the generated
shirt/dress reference patterns under `fixtures/Canonical/Garment/GarmentCode/`,
derive from Maria Korosteleva's MIT-licensed GarmentCode:
https://github.com/maria-korosteleva/GarmentCode/tree/d449629979028123a5c4dc9e732a2ec19b7fce31.
Copyright (c) 2024 Maria Korosteleva. The complete unmodified MIT license is
preserved in `fixtures/Canonical/Garment/GarmentCode/LICENSE.txt` and must
accompany copies or substantial portions of these derivatives.

Reference recipes: `assets/garment_programs/bodice.py` (`Shirt`, non-fitted),
`tee.py`, `sleeves.py`, `collars.py`; conventions: `pygarment/pattern/utils.py`
and `pygarment/meshgen/boxmeshgen.py`. `provenance.json`, design presets and
body measurements identify the exact upstream experiment. The two Firmament
dress fixtures are Aetheris translations/adaptations of this reference, not
independently invented sewing patterns.

Credit the research: Maria Korosteleva and Olga Sorkine-Hornung,
*GarmentCode: Programming Parametric Sewing Patterns*, SIGGRAPH Asia 2023.
https://igl.ethz.ch/projects/garmentcode/.

No upstream simulator, Python runtime, body mesh, SMPL/CAESAR data or
GarmentCodeData dataset is bundled by this adoption. The upstream body README
describes body-asset provenance separately; dataset/body terms are not
replaced by the code's MIT license. External body meshes used for local
research remain external inputs and their original terms still apply.

## Other dependencies

Cadmata's managed WGSL compilation graph includes Copeland.Markdown,
Copeland.Profile, Copeland.SpanAllocation, Copeland.TS, Copeland.TS.Mir,
Copeland.TS.Workspace and Copeland.TS.Backend.Wgsl, licensed under GPLv3 by the
original project. The pinned source is
https://github.com/yuechen-li-dev/Copeland/tree/70b6cbe742ecfb2947c9c6a31cfa8e1d3a89067b.
The unmodified GPL text is checked in at
`Aetheris.Cadmata.Desktop/licenses/copeland-GPL-3.0.txt` and included for each
distributed package. `CORRESPONDING-SOURCE.md` in the portable ZIP provides
revision-specific source and archive links for both projects. GPLv3 and AGPLv3
section 13 permit this combination while each project retains its license.

Frontend notices are selected from the emitted production chunks, including
the lazy WebGL fallback. `wwwroot/bundled-packages.json` records their package
identities and retained modules. Installed packages whose code is absent from
the distributed chunks are listed separately in `licenses/AUDIT.json`.

Cadmata's portable Windows package bundles the Microsoft WebView2 Fixed Version
Runtime and WebView2 SDK under Microsoft's supplied terms. It preserves their
LICENSE/NOTICE files, the .NET runtime notices, and resolved frontend/NuGet
dependency notices under `licenses/`. The npm archive for React Three Fiber
9.7.0 omits its MIT text; the unmodified upstream v9.7.0 license is preserved
at `Aetheris.Cadmata.Desktop/licenses/react-three-fiber-LICENSE.txt`.
Additional package omissions are supplied from the pinned upstream sources in
`Aetheris.Cadmata.Desktop/licenses/supplemental-sources.json`. The portable
package includes an explicit `licenses/AUDIT.json`; incomplete notices hold
the candidate from public distribution.

Drawing Notes uses the MIT-licensed `PDFtoImage` .NET package, which wraps the
BSD-licensed PDFium renderer and MIT-licensed SkiaSharp graphics library. Their
binary packages and license metadata are restored from NuGet and retain their
authors' terms.

NuGet dependencies and JavaScript dependencies resolved by TSPack are restored
from their respective package feeds and retain the licenses and notices
supplied by their authors. This file does not attempt to replace the dependency
metadata carried by those ecosystems.
