# Web USDA export carries the B-rep

**Change.** A part built in the web runtime is compiled under `FirmamentUsdParts.Capture`, which
records its STEP export like `aetheris build --usd`. The resulting `FirmamentUsdPartState` is kept
with the build revision. `exportArtifacts(['usda'])` for a part now writes the display mesh plus the
Aetheris B-rep layer (format 1.0), without the Firmament source, as CLI export does by default. Bodies
the layer refuses (`usd-brep-unsupported`: import reports, certified intersections) keep the mesh-only
file. Assemblies and scenes are unchanged. The export option text for parts says so.

**Evidence.** `UsdBrepRoundTripTests.InMemoryBuildSavesUsdaThatWritesTheBuildsStep`: an in-memory build
saves a USDA whose stored body and inputs write the build's STEP text byte for byte.
Lane: `affected --include-slow`, 13 projects, 0 failed.

**Verdict.** Success: Helios Export → OpenUSD on a part now yields the exact-B-rep USDA.
