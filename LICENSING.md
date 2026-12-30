# Aetheris licensing

Aetheris is licensed under the GNU Affero General Public License, version 3 only
([LICENSE](LICENSE)). Three Telos, the display layer, is MIT. Five libraries are also
offered under the GNU General Public License, and files that Aetheris exports are yours.
Commercial licences are available on request.

## Three Telos is MIT

The display layer in [Aetheris.Web.Runtime/telos](Aetheris.Web.Runtime/telos) is under the
[MIT License](Aetheris.Web.Runtime/telos/LICENSE), including its shaders. So are two
Visual TypeScript shader sources kept elsewhere:
`Aetheris.Kernel.Firmament/Display/telos-field.v.ts`, which defines how a field shader plugs
into Telos, and `fixtures/three-telos/temporal-policy.v.ts`.

## Libraries also available under GPLv3

You may use each of these under **either** the GNU General Public License, version 3
only ([LICENSE-GPL-3.0](LICENSE-GPL-3.0)), **or** the GNU Affero General Public License,
version 3 only ([LICENSE](LICENSE)), at your choice (`GPL-3.0-only OR AGPL-3.0-only`):

| Library | What it is |
| --- | --- |
| `Aetheris.Kernel.Core` | Exact geometry, B-rep, STEP AP242 and math |
| `Aetheris.Modules` | Capability and module contracts |
| `Aetheris.Fields` | Analytic distance fields and shader source generation |
| `Aetheris.Humanoid` | Humanoid rig, pose and skinning |
| `Aetheris.Cloth3D` | Cloth topology, constraints and solver |

The choice covers every file in those project directories, except third-party code, which
keeps its own terms as listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). It
starts with the revision that added this file. Published packages up to 2.1.0 carry the
licence stated in their metadata.

Everything else is AGPL-3.0-only unless its own directory says otherwise. That includes
Firmament, Forge, Continuum, the analysis and manufacturing libraries, the command line,
Cadmata, and the web SDK. A program that combines a GPLv3 library with
one of these is allowed by section 13 of both licences; the AGPL's network clause then
applies to the combination.

## Files Aetheris exports

This is an additional permission under section 7 of the GNU GPL version 3 and of the GNU
AGPL version 3. It applies to all Aetheris code, including the parts that are AGPL-only.

> Output is any file or data that an Aetheris program or library produces from your input:
> for example STEP, mesh, drawing and G-code files, baked scenes, generated field and
> shader source, and reports. The copyright holder of Aetheris permits you to use, copy,
> modify and convey Output under terms of your choice, even where Aetheris has copied
> portions of its own code into that Output in the course of producing it.

The permission does not cover:

- Aetheris programs and libraries themselves, or source files copied from this repository
  by hand;
- the web SDK and Three Telos files that accompany an exported web page, which keep their
  own licences;
- your input, or third-party models, data and code, which keep their own terms.

## Other parts

- [Mara Venn](demos/mara/LICENSE.md), the example character, is CC BY 4.0.
- Bundled third-party code, models and data: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
