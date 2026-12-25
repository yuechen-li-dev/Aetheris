# Lighter tests

The slow lane had grown past half an hour. This pass profiled every test, removed work nothing asserted on, shared repeated builds, and fixed two kernel causes.

## Result

Old and new commits, run in turn on the same two-core machine, in seconds. CLI and PlasticShell with Slow are the mean of two runs; the rest ran once. Runs vary by about 15%.

| Project | With Slow, before | after | Default, before | after |
| --- | --- | --- | --- | --- |
| Kernel.Firmament | 389 | 273 | 200 | 174 |
| CLI | 205 | 174 | 83 | 82 |
| FEA | 231 | 127 | 52 | 45 |
| Kernel.Core | 128 | 105 | 39 | 36 |
| PlasticShell | 71 | 67 | 59 | 36 |
| Total | 1024 | 746 | 433 | 373 |

About half of the default lane's gain is nine tests over 5 s that lacked the `Slow` tag. They still run with `--include-slow`.

## Kernel changes

- **STEP import.** Face orientation integrated each solid's volume to 1e-10 to learn its sign. It now asks for 1e-6 and falls back to full precision when the sign is not clear of the error. Spline-trimmed parts import 4 to 10 times faster (13.5 s to 1.1 s on the coil and rod).
- **Tessellation time limit.** The 5 s limit counted time spent waiting for a pool thread, so a plain cylinder could fail on a busy machine. Queue time no longer counts, and phases inside a face no longer queue again. `TessellationBudgetTests` fails on the old code.

## Test changes

- **Work without an assertion.** The biaxial pin test solved two grids it never checked.
- **Duplicate claims.** A mesh whose every edge is used twice has no gaps between faces, so eight of ten NIST daylight cases repeated the watertight test. The plate with a hole was solved in two classes.
- **Repeated builds.** `GuitarWitness`, `MoldFixtures` and two shared CNC builds replace compiles of the same source.
- **Finer than the claim.** `ClosureMesh` replaces the STL export setting where a test only asks for closure and volume. Several FEA tests use coarser grids.
- **End to end for a library rule.** Six of seven bore refusals now ask the planner; one still goes through the CLI.
- **One long class.** The CNC controller tests are split by file, because xUnit runs a class serially.
- **Release tier.** The CTC-05 mesh at the STL setting and the CTC-04 drawing set run only in the `full` lane, so in CI on every push.

## Coverage given up

- The sharp-corner study no longer runs a second load, which only scaled the first.
- Pin coupling drops its finest grids (1 and 0.8 mm) and two of four gap ratios.
- Countersinks drop three of six angle and finish pairs; text plates drop one word.
- The default study's CLI test uses the cantilever, no longer the pin plate.

## Found, not fixed

- At a 0.02 mm chord and 5 degrees the CTC-05 stack does not mesh ("chart did not meet tolerances after 8 levels"), nor does the coil and rod at 0.01 mm and 3 degrees. Both mesh at 0.002 mm and 2 degrees. Fixed since: [curved-face-meshing.md](curved-face-meshing.md).
- A full-precision volume of a spline-trimmed solid still takes about 12 s. Cutting the integral at the trims' knots made it slower.
- Sculpting and CNC tests spend their time in the product: about 2 s to compile the mouse and 1 s for each stock replay.
