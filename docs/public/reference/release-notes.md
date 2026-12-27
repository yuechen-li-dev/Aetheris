# Aetheris 2.1.0 release notes

## Before upgrading from 2.0.0

V1 `add`, `subtract` and `intersect` no longer execute. Preserve the old
model and try `aetheris migrate old.firmament --output converted.firmament`
for compatible box and cylinder operations. Review the output before
replacing the original. Intersections and branching histories need a
[manual rewrite](language/compatibility.md). Author hole PMI explicitly.

The document API no longer accepts POST `operations/boolean` under
`/api/documents/{id}` or `/api/v1/documents/{id}`. The client helper
`executeBoolean` and the .NET namespace `Aetheris.Kernel.Core.Brep.Boolean`
have been removed.

Recheck selections and topology assertions on drilled boxes and Compose
parts. Continuous walls can replace several faces, and a bore can now share
its seam vertices with the rims. A through-drilled box can have 10 vertices
where it once had 12. Prefer pattern keys and named selections to face numbers.
The exact volume calculation now subtracts planar openings even when their
loops follow the outline's winding in an older STEP file.

Check the remaining wall below blind holes. The default 118° tip extends
below the full-diameter depth. Use `termination: Flat` to keep a flat floor.

## Install and build

```powershell
dotnet tool install --global Aetheris.CLI --version 2.1.0
aetheris validate fixtures/Canonical/Learn/01-plate.firmament --json
aetheris build fixtures/Canonical/Learn/01-plate.firmament --output artifacts/local/first-plate.step --json
```

Use the first-plate source from the [learning guide](../learn/01-first-part.md).
The compiler supports bounded exact parts, assemblies, Sheet Metal, semantic
PMI, STEP import/export, mesh export, drawings and analysis. See the
[supported features](supported-features.md) and [known issues](known-issues.md)
for the actual capability contracts.

Validation and build share domain selection. Unknown fields and unsupported
units reject at their owning binders. Native V2 `model` is a case alias for
`Model`; historical serialized inputs and `solid` grammar retain their separate
compatibility boundaries. Normal validation includes required engineering
preflight; parse-only validation explicitly reports its limited level.

The managed tool is qualified on Windows x64 and Linux x64. Portable bundles target Windows x64, Linux x64 and macOS arm64. The public NuGet library set includes its
full dependency closure and pins Copeland's managed VTS/WGSL compiler to 0.1.0.
No Copeland checkout or private feed is needed. The core CLI has no third-party
OS-native dependencies; SQLite and 3DM remain optional adapters. Drawing Notes
use pinned PDF.js browser assets; PDF drawing output remains managed.

Forge Host Protocol v1 and the VS Code extension are independently versioned.
Cloth3D and Humanoid packages remain experimental. STEP geometry and explicitly
authored semantic PMI retain their engineering authority. Assembly export keeps
each part's PMI on that part and does not promote it into assembly PMI.

Release assets include an inventory and SHA-256 checksums. See the
[bundle guide](../release-bundle.md) for layout and use.
