# M8a and M8b · Bearing mount tool comparison

The selected plan saves 71.07 programmed feed minutes (50.23%) while adding 177.69 mm of rapid travel. The part, blank, allowances, magazine, cutting data and operation order are unchanged. The example uses synthetic process data. These numbers measure the program, not a machine cycle.

## Reproduce

Follow [Compare island tools](../../../public/firmament/cnc.md#compare-island-tools) with the production bearing mount. Keep the two optional lists commented for the control. For the comparison enable both, lock, build and run the independent LinuxCNC check on the output folder. Helios exposes the same choice in CAM under **Tool plan**.

| Hub roughing | Hub floor clearing | Feed min, whole setup | Rapid mm | Selections including first |
|---|---|---:|---:|---:|
| Ø6 | Ø4 | 141.50 | 3714.32 | 13 |
| Ø6 | Ø12 | 92.39 | 3758.21 | 14 |
| Ø12 | Ø4 | 119.53 | 3841.68 | 12 |
| Ø12 | Ø12 | 70.42 | 3892.01 | 12 |

Changing floor clearing alone saves 49.11 minutes. Changing roughing alone saves 21.97. Both changes together meet the 90-minute target. The Ø12 profile tool takes the bulk of the floor skin. The Ø4 finisher retains the wall, the final strip and the R4 pockets.

## What the compiler checks

- M8a sums motion length divided by the event's commanded feed, including entry moves and true arc lengths. Missing rates or an incomplete program suppress the estimate. Rapid travel is a distance. Acceleration, tool changes and spindle transitions have no modeled duration.
- M8b compares shop-declared passes in one +Z setup, capped at six combinations including the original. The original must already pass. The compiler regenerates paths, links, coverage, motion, process checks and stock verification. JudgmentEngine ranks eligible jobs on programmed minutes. An alternative must improve on the original to replace it.
- The floor pass retains the rough wall allowance and removes the remaining floor skin. CIR tracks the sweep. A separate sweep check credits previously cleared material before allowing a rest contour. The selected job still goes through the normal post and decoded stock replay.
- Negative controls cover inconsistent allowances, a short-fluted tool and a slower process. They preserve the original motion program. The baseline has 2,235 events. The selected plan has 1,381 events across 23 passes.
- LinuxCNC rs274 matched the selected program with 992 linear feeds, 242 arcs, 112 rapid moves and 12 selections. Maximum coordinate difference in its printed trace was 0.0000498 mm. Program SHA-256 was `05044dd1286da61d22fafaa6a72a010ba6c02ac52cb5afe855ca3b21374df26d`.

The independent script also measures feed time from rs274's rounded endpoints, arc centers, turn directions and rates. See `traceFeedMinutes` and `feedDeltaSeconds` in `comparison.json`. The original trace measured 141.497950 minutes (+0.001124 s), the selected trace 70.423465 minutes (+0.001062 s). These deltas reflect trace precision. They are diagnostics, separate from full-precision replay.

Island tool selection covers isolated circular islands. Pocket-tool selection, fixture qualification and physical cutting results remain open.

## Passing work between tools

M8c adds an independent `passOrder: "MinimizeToolChanges"` policy to a milling setup. With both island options enabled, use the same procedure above and compare the original and scheduled orders.

| Verified plan | Selections | Rapid mm | Feed min | Events |
|---|---:|---:|---:|---:|
| Original passes | 13 | 3714.32 | 141.50 | 2235 |
| WideRough / WideFloor | 12 | 3892.01 | 70.42 | 1381 |
| Same passes, scheduled | 10 | 3684.45 | 70.42 | 1378 |

The two pockets now share one roughing visit and one finishing visit. The drill visits A, D, C, B and the counterbore visits B, C, D, A. All 23 pass bodies match the unscheduled version after stripping the incoming clearance transfer. Total removed volume and both bounds match. An independent forward search on the exported passes found the same minimum of 10 selections and 3684.448078 mm of rapid travel.

Ten selections are necessary for this setup. All eight tools must appear. T7 faces the blank and returns to profile the outside after the internal work. T2 must finish the hub before T1 can rough the pockets and must return to finish them. The selected sequence is T7 → T2 → T4 → T5 → T1 → T2 → T3 → T6 → T7 → T8.

The scheduler fixes the first pass, follows the operation prerequisites and preserves each operation's stage order. Its dynamic program tracks the completed passes and last pass. When D distinct tools remain, at least D−1 transitions remain after choosing the next tool. This bound reduced the four-hole search from 18,814 to 760 states and brought a six-hole variant from over 100,000 states to 3,640. Only strict losses on tool count are pruned. Ties on tool count compete on clearance distance.

The six-hole variant went from 12 to 10 selections and from 4263.91 to 3840.88 mm of rapid travel. Renaming the four original mounts changed the original distance but produced identical scheduled program bytes. A twelve-hole negative control exceeded the state budget and retained the complete verified original. Replay rejects skipped, repeated, out-of-range or out-of-order passes.

LinuxCNC matched the scheduled program with 992 linear feeds, 242 arcs, 107 rapid moves and 10 selections. Its trace measured 70.423465 minutes. Program SHA-256 was `114f0ec48fad0f055c719bd4a444819c2c4240207db401202fd1ae2e708c6452`. This ranking treats tool selections as the primary cost without assigning a machine-specific duration.
