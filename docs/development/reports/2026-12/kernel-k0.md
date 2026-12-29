# K0 · Predicate signs and volume intervals

[Kernel plan](../../proposals/kernel-hardening.md) · [Original witnesses](cadability-audit.md)

## Topology decisions

Edge-bound tessellation and Earcut now ask for orientation **sign** separately from area and sliver thresholds. The [predicate implementation](../../../../Aetheris.Kernel.Core/Numerics/RobustPredicates.cs) adapts the CADability filters and expansion sum. Aetheris uses fused multiply-add for product tails, a stack buffer for ambiguous ordinary inputs and exact integer units of 2⁻¹⁰⁷⁴ outside the safe product range. Uncertain incircle tests preserve the diagonal. This last filter is for quality flips only. See [upstream credit and MIT terms](../../../../THIRD_PARTY_NOTICES.md).

All six cancellation cases in the audit now have the correct sign under all six permutations at three translations. An additional local stress test checked 60,000 deliberately ill-conditioned triples against an independent Int128 determinant. The new predicate disagreed zero times. The raw double determinant gave an incorrect sign or a nonfinite result 59,501 times. This sample intentionally targets cancellation and extreme scales. It cannot estimate normal workload frequency.

To reproduce the stress distribution, use .NET Random(1701), 10,000 triples per scale exponent in −620, −330, −42, 0, 290, 500. Draw each integer component of A from [−2⁴⁸, 2⁴⁸), dx from [1, 2⁴⁸) with NextInt64 and dy = dx + Next(−50, 51). Set B = A + (dx,dy) and C = A + 2(dx,dy) + (1,1). Multiply each coordinate by the same power of two. The unscaled integer determinant has the same sign.

## Why the crossed-cylinder interval failed

A 3D edge and its face-local parameter curves (pcurves) can differ slightly. The boundary integral uses those pcurves. Its uncertainty estimate includes quadrature error and the measured edge-to-surface gap swept along the edge. STEP reimport validated the lifts, then retained a placeholder zero for the declared source qualification. The volume calculation consequently counted only the quadrature term for the example.

The importer now keeps the measured maximum and count for each source use. It supplements the uniform validation grid with a midpoint per nonempty polynomial span inside the trim. The declared tolerance remains the admission threshold. The public validation path is read-only. No cylinder-specific correction enters the kernel.

The [regression](../../../../Aetheris.Kernel.Firmament.Tests/RegionTemplateTests.cs) builds [two perpendicular cylinders](../../../../fixtures/Regression/Region/crossed-cylinders.firmament), reimports STEP through FirmamentMeasurements and checks the reported interval and central error separately. For radii a ≤ b, sections normal to the common transverse axis have area 4√(a²−y²)√(b²−y²). Substitute y = a sin(t) and integrate. At equality use 16a³/3.

### CLI replay

The audit's eleven cases all retained the same central values. Independent Simpson estimates at 32,768 and 65,536 panels agreed within 1e−10 mm³. Interval coverage went from 5/11 to 11/11. Units are mm and mm³.

| Second radius | Absolute error | Old half-width | New half-width |
| ---: | ---: | ---: | ---: |
| 4.9975 | 1.9151e−5 | 1.1670e−8 | 1.9728e−3 |
| 4.99999 | 1.9710e−5 | 1.1083e−5 | 5.8949e−4 |
| 4.999999 | 1.8890e−5 | 1.4282e−5 | 5.3025e−4 |
| 4.9999997 | 1.8168e−5 | 3.0470e−5 | 5.8917e−4 |
| 4.9999999 | 1.5593e−5 | 1.0571e−4 | 7.1379e−4 |
| 5 | 1.3954e−4 | 1.5117e−9 | 4.5995e−4 |
| 5.0000001 | 2.3366e−6 | 1.1190e−5 | 5.4874e−4 |
| 5.0000003 | 4.4595e−6 | 3.3670e−6 | 4.8377e−4 |
| 5.000001 | 6.6844e−6 | 1.1684e−5 | 4.0151e−4 |
| 5.00001 | 1.2749e−6 | 3.1386e−6 | 5.9040e−4 |
| 5.0025 | 9.1478e−7 | 9.4874e−9 | 2.3673e−3 |

### Isolating the central error

At equality the 3D ellipse samples agreed with both carriers to about 2e−14 mm. The fitted UV curves deviated by 1.809e−6 mm. In a scratch copy, removing only the pcurve bindings and running BrepPcurveRecovery.Populate again with tighter tolerances produced these results.

| Fit tolerance (mm) | Spans | Absolute volume error (mm³) |
| ---: | ---: | ---: |
| 1e−5 | 32 | 1.3954e−4 |
| 1e−6 | 64 | 1.8760e−5 |
| 1e−7 | 128 | 3.6822e−6 |
| 1e−8 | 256 | 8.3912e−7 |
| 1e−9 | — | Fit refused |

Production fit settings stay unchanged. The interval is still a numerical estimate. Sampling cannot certify a supremum, and the existing length and reach estimates are approximate. For tighter guaranteed enclosures, investigate whole-span lift bounds and certified arc length and reach before changing the precision contract.

Run the focused regressions from the repository root after a Release build.

```powershell
dotnet test Aetheris.Kernel.Core.Tests -c Release --no-build --filter "FullyQualifiedName~RobustPredicatesTests|FullyQualifiedName~BrepBoundaryVolumeTests|FullyQualifiedName~Pcurve"
dotnet test Aetheris.Kernel.Firmament.Tests -c Release --no-build --filter "FullyQualifiedName~CrossedCylinderInterval"
```

## Qualification on Windows

- Focused Core and Firmament runs passed 94 and 11 tests respectively. The local Core NuGet package contained a byte-identical copy of THIRD_PARTY_NOTICES.md.
- `affected` passed 8,088 tests across 23 projects with two optional renderer skips. With AETHERIS_TEST_PDFTOPPM set to the installed renderer, the Drawing project passed all 16.
- `affected --include-slow --no-build --jobs 4` passed 8,657 with two renderer skips and **two failures**. All 1,401 Core tests passed. Both lanes omit Release and the opt-in Cnc and Sculpting suites.
- [AssemblyDeclarationScopeTests](../../../../Aetheris.Kernel.Firmament.Tests/Assembly/AssemblyDeclarationScopeTests.cs#L73-L86) failed on `tool-inventory.firmament` and `fastener-access.firmament`. Both failures reproduced with an isolated build of Aetheris.Kernel.Core from pre-K0 commit `2ef99b48` and the same test binaries. In both builds the STEP hash of `Spacer<T: 40mm>` begins F9A43A2F for the whole catalog and 5122B3C8 for the scoped definition. This is separate from K0. The two hashes alone do not establish a geometric difference.
