# K2 · Replaying Forge operations

The [optional recorder](../../../public/forge/interop.md#reproduce-an-agents-cad-operation) uses the normal Forge MCP stdio dispatcher. Only the replay project takes a direct dependency on Dominatus.Core. Each replay starts a new agent. The Dominatus replay driver delivers ordered external events containing the tool and arguments. Expected results stay outside the event stream.

## What the session caught

The agent sequence was list, describe, plate A, A again, plate B, a rejected change, then B again. The two A files had SHA-256 prefix `d17f0c17`. The B files had prefix `77e210a1` before and after the refusal. The files in the shared output slot also matched immediately after the refusal. CLI inspection of B reported a single enclosed manifold, 135 × 85 × 10 mm, 18 faces and no missing pcurves.

* The [counterbore fixture](../../../../fixtures/Regression/ForgeReplay/mounting-plate-counterbore.json) retains one call and two of the seven supplied dimensions. At 90 mm pitch on a 115 mm plate the side margin is 12.5 mm. An entry radius of 13.5 mm breaks out by 1 mm. All four named counterbores fail containment. Deleting either override makes the build succeed.
* The [pitch fixture](../../../../fixtures/Regression/ForgeReplay/mounting-plate-spacing.json) needs only `HoleSpacingX = 110 mm`. Before the fix, changing A from 90 to 110 mm produced the same STEP bytes. The template checked spacing but drew fixed centers. It now uses half the specified pitch on each axis. Even on the default 120 mm plate, a 5.5 mm radius exceeds the remaining 5 mm margin. The positive control reimports an 84 × 46 mm pattern and checks all eight shaft and recess cylinders at X = ±42, Y = ±23 mm.
* In a separate filesystem test, blocking the second file of a folded and flat STEP pair caused a refused job to replace the prior body or leave a new partial body. Forge now stages the full set beside the destination and rolls back earlier writes if a later one fails. The test exercises both initial states. This covers ordinary write failures on one host. Concurrent external writers and process crashes during publication are outside the guarantee.

## What constitutes a match

[Tests](../../../../Aetheris.Forge.Host.Tests/ForgeReplayTests.cs) cover fresh and reused hosts, typed flags, changed capabilities, output redirection and altered hashes. Replay compares discovery digests, template identities, diagnostics, success flags and artifact receipts, then reads back the files. Elapsed time, host build revision and absolute destination are excluded. Catalog versions hash LF-normalized source so checkout line endings do not invalidate a regression. Existing CRLF catalog versions change once.

Reduction first tries the refused call alone. If history matters, it tries dropping earlier calls. It then removes argument fields or array items while preserving the entire refusal. This is greedy deletion with a 128-trial cap. No numeric search or claim of global minimality. A non-reproducible failure retains its original recording. A replay success means the recorded behavior was reproduced. Independent geometry checks are still needed to decide whether the behavior is correct.

## Stdio controls

The affected Release build and test lane passed 8,107 tests in 23 projects, including all 48 Forge Host tests. Both optional drawing checks skipped in that run passed with Poppler enabled (16/16 drawing tests). Slow, SlowCorpus, Release-category, CNC and Sculpting suites were excluded by the lane.

The seven-call recording and both reduced fixtures passed two fresh hosts and one repeat on the second host. Prepending 128 catalog reads also passed. Substituting B's receipt for A's stopped replay at call 3 with exit code 1. Pre-creating the failure fixture in a new recording directory left the file intact, returned both CAD responses, and reported capture failure on stderr with exit code 1 at shutdown. Recording writes no chat content. Treat model parameters and diagnostic text as potentially sensitive.
