# Geometry, field and display-compiler boundaries

`Aetheris.Kernel.Core` owns native geometry and BRep operations and has no project
or package dependency. `Aetheris.Fields` owns the analytic field expression tree,
deterministic evaluator tape, capability analysis and Visual TypeScript source
lowering. It depends only on Core. Both are offered under GPLv3 or AGPLv3, at your choice.

`Aetheris.Continuum` owns broader analysis, discretization and solver coordination.
It consumes Fields and retains the existing public field namespace and assembly
type forwarding. `Aetheris.Kernel.Firmament` owns authoring and display-artifact
coordination; its shader compiler is the pinned Copeland WGSL backend.

The current backend pin is `0.1.0-preview.1-a3.16c0ce996358af80`. Its seven NuGet
packages are Copeland.Markdown, Copeland.Profile, Copeland.SpanAllocation,
Copeland.TS, Copeland.TS.Mir, Copeland.TS.Workspace and Copeland.TS.Backend.Wgsl.
They are package dependencies for this downstream display path, not embedded
Copeland source projects or a dependency of native field evaluation. Building
the complete application restores them; packaging Fields/Core does not.

Consumers that need fields should reference `Aetheris.Fields`, not Continuum or
Firmament. See [fields](fields.md) for the package build, numerical admission and
source provenance contracts. GPU compilation remains the consuming renderer's
responsibility; Fields emits VTS source without depending on a shader compiler.

## Licence composition

[LICENSING.md](https://github.com/yuechen-li-dev/Aetheris/blob/master/LICENSING.md) is
the authority. Core, Modules, Fields, Humanoid and Cloth3D are offered under GPLv3 or
AGPLv3, so a GPLv3 application can use them without the AGPL's network clause. They
depend only on each other. Three Telos is MIT. Every other component is AGPL-3.0-only.

Copeland packages retain their own GPL grants. [GPLv3 section 13](https://www.gnu.org/licenses/gpl-3.0.html#section13)
and [AGPLv3 section 13](https://www.gnu.org/licenses/agpl-3.0.html#section13) allow
combining GPLv3 code with the AGPL-only components. Each part retains its licence, and
the AGPL's network clause applies to the combination.

Files that Aetheris exports, including meshes, baked scenes and shader source generated
from fields, may be used under any terms. Third-party and user input keeps its own terms.

Aurelian's optional package adapter lives in Copeland at
`src/Integrations/Aurelian.Lighting.Aetheris`. It is GPL and
uses Fields and Core under GPLv3. Aurelian's core does
not acquire a direct CAD project dependency. Existing humanoid and full bake
development bridges have separate, explicit source-checkout dependencies.
