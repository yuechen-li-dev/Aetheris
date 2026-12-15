# M12 · Selecting a bore preset from declared capability

The bearing mount needs a diameter between 22.000 and 22.021 mm. The quicker
process has 0.016 mm spread, yet its lower endpoint misses by 0.008 mm.
Switching to a preset centered at 22.011 mm costs 10.28 seconds at feed and
leaves 0.002 mm at the tighter end. The mechanical definition stays at 22 mm.

Replay the [authoring example](../../../public/firmament/cnc.md#compare-declared-bore-processes)
with the [synthetic shop declarations](../../../../fixtures/Canonical/CNC/bore-capabilities.firmament).
The values below describe software tests. No shop or machine was qualified.

## Diameter evidence

The planner follows `BoreSize` to the single 28 mm deep shaft, then to
`Shaft/bore` and its axial `BoreFinish` pass. Signed endpoint arithmetic uses
the same decimal summation as worst-case tolerance stacks. The comparison
reads the resolved dimensional limits from the existing inspection row.
The stock grid has 0.1 mm pitch. It checks removal separately and cannot
resolve this tolerance.

| Case | Predicted diameter (mm) | Margin (mm) | Decision |
| --- | --- | ---: | --- |
| Fast, T5, 22.98 s | 21.992–22.008 | −0.008 | Disproven. A 22.008–22.013 mm preset could fit. |
| Precision, T9, 33.26 s | 22.003–22.019 | +0.002 | Proven against the declaration. Selected. |
| Precision with ±0.013 mm deviations | 21.998–22.024 | −0.003 | Disproven. Changing the center cannot rescue this spread. |
| Missing data or depth or adjustment beyond scope | — | — | Unknown. Supply applicable evidence. |

The axial tool cuts at its effective diameter. A different target requires
a declared mounted assembly. The planner keeps the original pilot, rebuilds
the changed paths, links, motion and process, then runs stock verification
and the existing island comparison and scheduler. JudgmentEngine ranks
eligible jobs by programmed feed minutes. A passing size interval can still
lose on process limits. The first preset trial inherited an entry feed
above its working feed and was blocked. A regression retains that failure.

Removing Precision, widening the process spread and omitting declarations
all retained a review with no program or receipt. The removal report and
mechanical source hash agreed across all four builds. Chrome displayed each
decision and exposed the original Ra 0.8 note. Orientation, position,
form and finish remain unknown. Assigning an inspection method gives no
process evidence for those controls.

## Independent replay

Both selected packages passed Aetheris controller readback and a fresh stock
sweep. The [LinuxCNC cross-check](cam-linuxcnc.md) compared the program bytes
with standalone rs274 canonical actions using synthetic tool lengths.

| Plan | Tool loads | Programmed feed (min) | rs274 feed delta (s) | Largest coordinate delta (mm) |
| --- | ---: | ---: | ---: | ---: |
| T9 with original milling passes | 13 | 141.669216 | 0.001124 | 0.00004986 |
| T9 with island alternatives and pass scheduling | 10 | 70.594733 | 0.001062 | 0.00004978 |

The second run enabled both island option lists and `MinimizeToolChanges`,
with limits of ten tool loads and 90 minutes at feed. These times exclude
rapids, acceleration and tool changes. Both programs reached PROGRAM_END.
Changing the evidence to admit T5 invalidated the dependency lock. After a
lock update T5 won. Replaying the old T9 file against that plan failed on
line 1795 at the expected tool slot.

## Regression checks

The [nine CLI cases](../../../../Aetheris.CLI.Tests/CncBoreCapabilityTests.cs)
cover selection, boundary contact, invalidated plans and blocked posts.
Renaming a setup used to throw during feed attribution. Completeness now
checks that motion and coverage belong to the setup before attribution.
`python scripts/test-lane.py affected --include-slow --jobs 2` passed
7,744 tests across 21 projects with no skips.

## Limits

One named diameter, one profiled setup and one finish-bored shaft are
supported. The declaration describes a bounded output interval for a
particular process. Its source and revision are traceable assertions by
the author. There is no statistical inference, automatic tool offset,
tolerance relaxation or qualification of unpublished controls. The shop
must reassess a declaration when its tools or conditions change.
