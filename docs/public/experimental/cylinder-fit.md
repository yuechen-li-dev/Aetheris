# How closely does a mesh follow a cylinder?

> **Experimental.** This probe measures one proposed cylinder against an ASCII triangle PLY. It cannot certify a solid or create an editable CAD face.

Use an isolated side wall with a known axis direction. Give the tolerance in the coordinate units of the PLY. For example, the generated samples below use millimetres.

```powershell
dotnet build Aetheris.CLI -c Release
$cli = "Aetheris.CLI/bin/Release/net10.0/aetheris.exe"
python scripts/kernel-differential/reconstruct.py --cli $cli
& $cli reconstruct mesh artifacts/local/k7/tube-64-0.ply --out artifacts/local/k7/example.obj --probe-cylinder Z --fit-tolerance 0.01 --json
```

The probe fits a circle to the source vertices projected perpendicular to X, Y or Z. It checks the shortest and longest distance to that axis over each source triangle. On the 64-sided sample the vertices fit almost exactly, yet the flat facets lie up to 0.00602 mm inside the fitted radius.

Read `cylinderFit` separately from the remesher's `status`. An OBJ can exist even when the probe exits with code 2. Inspect `unresolvedTriangles` in the original PLY face order, starting at zero. Degenerate triangles count as unresolved. An underdetermined fit leaves the radius empty. Code 1 indicates a command or reconstruction failure.

`WithinRadialTolerance` means every supplied facet passed the radial check. A partial wall can pass. The check says nothing about missing material, surface coverage, end caps, orientation or the quality of the output OBJ. The fitted surface stays experimental and `promoted` is always false.
