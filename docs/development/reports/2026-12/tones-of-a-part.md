# Tones of a part

`Analysis Vibration` finds the natural tones of a part, checks requirements on them and renders the sound of a strike. Helios plays it on a click.

## What was built

- **Solver** (`LinearElasticSolver.Vibration.cs`). Stiffness as in the static solver. The mass matrix uses the same moment-fitted rule of each cut cell, whose
  125 points are exact for products of two quadratic shape functions. Block inverse iteration on `K + sM` with the sparse Cholesky factor; four vectors at a time,
  so tones that coincide are both found. The six rigid motions of a free part are projected out.
- **Study** (`VibrationStudy.cs`). Grids grow by 2.5 until tones that something is required of hold still to a quarter of their tolerance.
- **Sizing** (`ToneSolver.cs`). Newton in logarithms on one coarse grid, slopes updated after each step and handed from bar to bar. A full study at the end measures
  what the coarse grid gets wrong, and the search aims off by that. Eight bars take about three minutes.
- **Helios** (`RingView.tsx`, `sound.ts`) and the runtime's `ring`.

## What Musica gave

From `Aurelian.Musica` and `Aurelian.Audio` in the Copeland repository:

- the names and numbers of notes (`FSharp5`, C4 = 60, A4 = 440 Hz);
- `InstrumentBank`, whose JSON and WAV `aetheris fea` now writes. No code is shared. *Ode to Joy* was played on the eight solved bars with an unchanged
  Musica, and an F sharp 5 was refused with MUS1501 because no such bar exists;
- its synthetic mallet, which has one overtone at 4.01 times the pitch. That is the tuned bar, so the fixture asks for 4.

## Found on the way

- `Tone(2)` alone means nothing on a wide bar: at 190 mm the second tone is a twist. `Strike` in the source settles which tones count.
- Running a full study at every step of the search took over ten minutes for the set.

## Next

- A tongue drum or a bell, where no simple formula exists.
- Slits are handled as in the static solver but have no vibration test yet.
- A measured bar. The solver agrees with theory; nothing has been compared with a real strike.
- Several parts playable at once in Helios.
