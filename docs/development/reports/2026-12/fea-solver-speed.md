# FEA solver speed

26 December 2026. Workplan 9, speed part. Follows the list in `fea-fieldcraft-research.md`.

Whole command, two runs each on two cores (Xeon, 2.1 GHz). Printed results are identical for all three assemblies. Single parts
differ past the ninth digit, from the new elimination order.

| Study | Before | After | Peak memory before | after |
| --- | --- | --- | --- | --- |
| Held hinge, 49,095 unknowns | 78, 71 s | 48, 47 s | 3.4 to 3.7 GB | 2.7 to 3.2 GB |
| Eccentric press, 59,430 | 66, 66 s | 45, 44 s | 3.8 to 4.0 GB | 3.3 to 3.4 GB |
| Loaded post, 41,790 | 46, 45 s | 34, 34 s | 2.5 GB | 2.7 GB |

Single parts change little: the longest, `inline-step-cantilever`, went from 28 to 24 s and the rest are within a second.

## What worked

- **Ordering by cells** (`ElementDissection`, after George 1973 and FieldCraft's rule for the cut). Entries in the factor: 65.0M to
  56.8M for the hinge, 72.2M to 57.4M for the press.
- **Factoring subtrees side by side.** With the ordering, the factor steps of a study take 22 % less time for the hinge, 16 % for
  the press and 3 % for the post. More cores should
  gain more; that is not measured.
- **Waste in our own code gave the larger half.** Strains and tractions were read through a 6 x 60 matrix that is mostly zeros.
  The symmetry check of the assembled matrix ran once per body, now once. A cell's row is added in one pass, not entry by entry.
  Two copies of the matrix are gone.
- **Memory.** Less for the two larger studies, slightly more for the post. The factorization keeps the packed triangle each front passes on, not the whole square front.

## What did not

- Spreading contact points over threads gained nothing. The cost was in one small function, now rewritten.
- Vectors of 512 bits (`DOTNET_MaxVectorTBitWidth=512`) made the factor about 15 % faster on this machine. It is a switch of the
  runtime, not of the code, and is left alone.

## Not tried

- **The iterative path** for factors over 120M entries. The three studies above converged with under 60M. A study may use up to
  250,000 unknowns, though (`--adapt-budget`), and one that needs more than about 90,000 will meet the limit and fall back to
  plain conjugate gradients, which is slow. So this is worth having for hard parts.
- **Cell matrices from moments, and cells of degree three.** Cell matrices are under a second of a ten-second level.
- **Refining for curvature before the first solve.** Early levels are the cheap ones.

The factor is now about 40 % of a study. The rest is spread over many small parts.

Lane: `affected --include-slow`, 16 projects, 0 failed.
