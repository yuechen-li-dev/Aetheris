# M11d · Shop allowances and part stack-ups

The [bearing mount](../../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament)
selects an illustrative shop policy using an ordinary typed Firmament record.
It resolves the 18 dimensions left open in [M11c](cam-inspection-m11c.md).
The bore and mounting holes retain their individual tolerances. Basic locations
stay under their position controls. No ISO table is implied.

## Evidence

| Stock thickness minus | Nominal (mm) | Worst-case range (mm) | Required minimum (mm) |
| --- | ---: | ---: | ---: |
| Pocket depth | 8 | 7.8 to 8.2 | 7.5 |
| Counterbore depth | 7.5 | 7.3 to 7.7 | 7 |

Part assertions name signed PMI terms. Assembly assertions still follow the
interface path. Both reverse asymmetric limits on subtraction and use the same
worst-case calculation. Requiring 7.9 mm for the pocket rejected the original
mount with two contributions of −0.1 mm. Overriding the linear allowance to
0.05 mm via `with` yielded 7.9 mm. An override of 0.4 mm failed both assertions.
This also exposed and fixed a scalar binding bug when a later expansion pass
revisited a derived record after erasing its schema.

STEP inspection agreed with all 20 projected limit pairs. The two-sheet reference
drawing showed separate allowances on the shaft, seat diameter and seat depth.
The manufacturing drawing planner still refuses this counterbore family.

The adaptive production variant enabled both inspection and limit checks.
All eight checks were proven and the LinuxCNC program matched M11c byte for byte.
Chrome showed 37 assigned rows, zero missing limits and both floor intervals.
The browser WASM runtime also checked two review-only jobs. Removing the radius
category disproved limit coverage for PocketCorner while all 37 assignments
remained proven. Neither review-only run generated a program or receipt.
Nine notes still require human review.

The `affected --include-slow` lane passed 7,694 tests across 21 projects.
Two drawing tests skipped. The executable template block pair built. The invalid
assembly fixture rejected 44.92 mm against 44.95 mm. The symbolic bearing module
still lacks executable template definitions for full geometry validation.

## Scope

Coverage counts published dimensions only. The engineer chooses the dimension
chain, its physical meaning, the allowances and the minimum. The compiler does
no statistical analysis, GD&T propagation or process capability qualification.
