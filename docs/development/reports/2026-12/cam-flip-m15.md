# M15 · Two vise setups with a registered X flip

[Run the example](../../../public/firmament/cnc.md#turn-a-drilled-plate-over) · [Shop demo plan](../../proposals/cam-shop-demo.md)

The qualification part is the independently authored 68 × 40 × 11 mm FreeCAD plate used in M13 and M14. It has a shaft, a counterbore and a countersink. The supplied STEP remains the final reference. The test suite also generates a different 64 × 36 mm plate from the repository fixture.

## What crosses the flip

The billet starts at finished width and depth, with 2 mm above and 1 mm below the part. OP10 faces the top, drills the recessed cores through the entire stock and cuts their seats. Their extra 1 mm of cylindrical removal belongs to OP10. Subtract it from the back facing operation's share of the same removal band. OP20 skims the back and drills the plain shafts.

The rotation maps part (x, y, z) to (x, −y, −z) before subtracting the rotated origin. The stock grid stays indexed in part XY. Reverse Y on back-side paths and reverse the sign of arc sweeps. The operator re-establishes G54 on the center of the raw back. The off-center shaft at (0, −5) becomes (0, 5) on the example. A declared registration that reverses X instead, names the wrong predecessor or uses the wrong face for zero fails binding. A through opening must also exist at the declared witness in the OP10 replay.

Each column has at most one solid interval. If OP10 leaves its top at h, OP20 cannot cut below −h in rotated coordinates. An empty column has coincident start and stop planes. Apply that rule independently to the center sample and both conservative bounds. Convert the surviving thickness back to part Z after checking the lower face datum. Compare the result with the reimported STEP and check the swept removal interval. The compressed open rows in the verification report drive the OP20 preview. They are a display of the replay. The verifier consumes the column arrays directly.

## What the checks found

| Quantity | Result |
| --- | ---: |
| Starting volume | 38,080.00 mm³ |
| OP10, 5 operations and 48 events | 6,382.76 mm³ removed |
| Stock at turnover | 31,697.24 mm³ |
| Through columns at 0.1 mm pitch | 5,656 of 272,000 |
| OP20 back skim | 2,663.44 mm³ removed |
| OP20 final shaft | 311.08 mm³ removed |
| OP20, 2 operations | 28 events |
| Combined swept estimate | 9,357.28 mm³ |
| STEP removal | 9,356.95 mm³ |
| Swept removal interval | 9,305.25 to 9,412.29 mm³ |

The OP20 face pass would remove 2,720 mm³ from fresh material. The 56.56 mm³ difference equals the 5,656 through columns times 0.01 mm² times 1 mm. The volume interval comes from the sampling bounds. It is not a manufacturing tolerance.

## Workholding and rejection cases

* Both setups generate their own jaws. The back support calculation uses the wide openings of the earlier recesses and the exits of upcoming drills. It then checks the actual OP10 seating plane under both ledges. Moving the countersink to Y = 8 mm on the 36 mm plate shortened the opposite seat to 3 mm. A stale 6 mm ledge failed the stock contact check. Moving the hole to 10 mm left too little support.
* Separate OP20-only cutter, shank and holder conflicts stopped publication of both files. On the FreeCAD plate a 61 mm carrier blocked the holder during the OP20 facing approach at event 4.
* Mirroring the plain hole while keeping the old motion preserved final volume. The independent STEP comparison found a gouge and a residual.
* Swapping the two programs, truncating OP20, reversing the datum or attempting to verify OP20 alone all failed.

## Controller and scope

The CLI stages two files and publishes the package after decoding both and replaying the stock transfer. The receipt includes each program digest and a digest of the two binary hashes in setup order. Run `scripts/qualify-cnc-linuxcnc.py` on the package to check both files in separate offline interpreter sessions. LinuxCNC reported 24 and 18 straight feeds and 17 and 7 straight traverses. The largest coordinate delta for either trace was 0.000043 mm. The WebAssembly SDK produced identical program bytes.

The demonstrated case uses two opposing approaches to an axis-aligned drilled plate and a single X flip. The fixture model cannot observe the real clamp, probe the datum, establish the work offset, predict distortion or validate motion between programs. Stock transfer here means simulated remaining material. An unmodeled cut or a manual setup error requires independent inspection. Re-entrant sections and arbitrary rotations need a different stock representation.
