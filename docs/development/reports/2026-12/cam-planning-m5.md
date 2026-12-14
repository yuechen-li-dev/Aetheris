# CAM M5 · Explicit process planning

Both single-setup examples pass `--require-planned`. This check requires coverage, motion replay, stock verification and an eligible process for every pass. The [shop](../../../../fixtures/Canonical/CNC/shop.firmament) uses synthetic inputs for software tests. `canPost` remains false.

The setup selects a machine and each mounted assembly selects cutting data. The existing coverage scheduler orders prerequisites and resolves ties by ordinal operation ID. Replay checks that order, the selected tool, slot, pass settings and each feed. JudgmentEngine keeps its path choices for the selected tool, including ShortReturns around the hub. There is no automatic tool substitution or time optimization.

## Reproduce

```sh
aetheris build fixtures/Canonical/CNC/plate-cycle.firmament --require-planned --output artifacts/local/cam-m5/plate-cycle
aetheris build fixtures/Canonical/CNC/bearing-mount-production.firmament --require-planned --output artifacts/local/cam-m5/bearing-mount-production
```

| Job | Passes ready | Tool selections including first | Feed moves | Events | SHA-256 of job.json |
| --- | ---: | ---: | ---: | ---: | --- |
| Plate | 3/3 | 3 | 166 | 180 | `6e6c77f2e751809b1d37e9f6649aa6a01fd2ff1aefe8f609cdba9d8cb3090a83` |
| Mount | 22/22 | 13 | 2,089 | 2,235 | `45d83550f4ead5e575b186851379fe5f67022b2a479ebbe6b5446903761ef57b` |

Locked copies reproduced each JSON file byte for byte. Compared with saved [M4.5](cam-language-m45.md) outputs, coverage, paths and stock verification matched exactly. Every event matched after removing only the added slot, cutting data and feed fields.

Lowering the plate machine limit to 5,000 rpm left geometry verified. The 8,000 rpm request failed strict planning with `cnc-spindle`, named Finisher and FinishData and blocked the dependent passes. Removing only the drill data kept facing eligible and blocked both drilling and its seat. The original partial mount still failed with `cnc-incomplete`.

## Checks and limits

The six CNC test classes passed 98 tests. The overlapping scoped fast lane passed 4,215 tests across CLI, FrictionLab and Firmament (Language, Profile, Pmi, EdgeFinish, Assembly and Holes). Slow, corpus and full release lanes were outside this run. Chrome checked playback, pass settings, blocked dependencies, incomplete coverage and narrow layout in local reviews.

This qualifies the two +Z fixtures for software review. It does not establish real cutting loads, workholding strength, setup transfers or controller behavior. M6 needs an independent replay of actual controller output.
