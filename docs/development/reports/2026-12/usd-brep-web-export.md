# Web USDA export carries the B-rep

**Change.** A part built in the web runtime is compiled under `FirmamentUsdParts.Capture`, which
records its STEP export like `aetheris build --usd`. The resulting `FirmamentUsdPartState` is kept
with the build revision. `exportArtifacts(['usda'])` for a part now writes the display mesh plus the
Aetheris B-rep layer (format 1.0), without the Firmament source, as CLI export does by default. Routes that keep no runtime body (the gear route writes STEP and drops it) now save the body of the
single export call that wrote the build's STEP, in the CLI (`build --usd`) and on the web. Bodies
the layer refuses (`usd-brep-unsupported`: import reports, certified intersections) keep the mesh-only
file. Assemblies and scenes are unchanged. The export option text for parts says so.

**Evidence.** `UsdBrepRoundTripTests.InMemoryBuildSavesUsdaThatWritesTheBuildsStep`: an in-memory build
saves a USDA whose stored body and inputs write the build's STEP text byte for byte.
The gear fixture (`Regression/FrontendMigration/gear.firmament`, no runtime body) is the second case.
Helios's spur gear through `aetheris build --usd`: 195 faces; `build g.usda` writes STEP identical to the build's.
Lane: `affected --include-slow`, 13 projects, 1 failed: `AssemblyGlbExportTests.PlanetaryGlbHasClosedOutwardWheelsAndRoundAnnulus`
(assertion text cut from the lane tail). Not reproduced: 2/2 alone, and the Assembly suite 492/492 under concurrent Core tests.

**Verdict.** Success: Helios Export → OpenUSD on a part now yields the exact-B-rep USDA.
