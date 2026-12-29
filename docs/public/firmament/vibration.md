# Tones of a part

Declare an `Analysis Vibration` beside a part to find the tones it rings at, to require some of them, and to hear it.

```powershell
aetheris fea fixtures/Canonical/FEA/Vibration/plain-bar.firmament --out-dir artifacts/local/bar
```

```text
Ring: Bar, Aluminum 6061-T6, 77.8 g, floating free
tone         Hz  nearest note          to first  error     loudness  dies in
   1      544.2  CSharp5 -32 cents        1.000   0.0 cents     100%    4.0 s
   2     1495.7  FSharp6 +18 cents        2.748   0.1 cents       0%    1.5 s
...
Sound: artifacts/local/bar/Ring.wav
```

In Helios open **FEA**, choose **Tuned bars** and run it. Click the part to strike it there. The colours show how far one tone
moves each place. Drill, hold or hang the part where the tone is still.

## Declare it

```firmament
Analysis Vibration Ring {
    body: Bar
    material: Standard.Materials.Aluminum.6061_T6
    modes: 3
    lossFactor: 0.001
    Strike End { at: [length / 2, -15mm, 8mm]; along: -Z }
    Require pitch => Tone(1) == A5 tol 3cents
    Require twoOctaves => Tone(2) / Tone(1) == 4 tol 0.02
}
```

| Field | Meaning |
| --- | --- |
| `body`, `material` | As in [linear-elastic FEA](fea.md). The material needs a density |
| `Fixed` | Holds a face, as in linear-elastic FEA. With none the part floats free, like a bar on cords |
| `modes` | How many tones to report. Default 6, at most 40 |
| `Strike` | Where the part is struck and which way: `+X`, `-X`, `+Y`, `-Y`, `+Z` or `-Z`. Tones that this cannot move are skipped |
| `lossFactor` | How fast it dies away: about 0.001 for a metal bar and 0.01 for hardwood. It changes the sound, never a tone |
| `Require` | What a tone must be, below |

A bar twists as well as it bends, and the twist may come between two bending tones. `Strike` at the end of its centreline leaves
the twists out, so `Tone(2)` is the second tone you would hear. A tone counts when the struck point takes at least 2% of its largest motion.

Points are in the analysis frame. As in linear-elastic FEA, a plain `Box` starts at the origin there.

## Require a tone

| Form | |
| --- | --- |
| `Tone(1) == A5 tol 5cents` | A note, or a frequency such as `440Hz`. The tolerance is in `cents` or `Hz` |
| `Tone(2) / Tone(1) == 4 tol 0.02` | A ratio of two tones. The tolerance is a number or in `cents` |
| `Tone(1) >= 200Hz`, `Tone(1) <= 1kHz` | A limit, for a bracket that must not resonate with its motor |

Notes are equal-tempered with `A4` at 440 Hz and spelled as in Aurelian Musica: `FSharp5`, `EFlat4`. `C4` is middle C. A
Template can take one as a `String`. 100 cents are a semitone.

Each requirement is `met`, `NOT MET`, or `UNRESOLVED` when the tone is closer to its limit than its error. Anything but `met` makes the command exit nonzero.

## Size a part from its note

```powershell
aetheris fea fixtures/Canonical/FEA/Vibration/tuned-bars.firmament --solve length,deep --source-out artifacts/local/retuned.firmament
```

`--solve` names values of the Template, one for each `Tone … ==`. It changes them until the requirements are met and writes them
into a copy of the source, to a hundredth of a millimetre. The sizes are then stated there like any others, and a build solves nothing. When the file names
[several parts](../reference/language/reuse.md#several-parts-of-one-template), each is sized for its own note.

The [set of eight](../../../fixtures/Canonical/FEA/Vibration/tuned-bars.firmament) was made this way. The arch below each bar brings its second tone from
2.75 times the first to 4 times, two octaves up.

## Play it

`--out-dir` writes the sound of one part as a WAV file. For a file with several parts it writes an instrument: one WAV
and a bank that Aurelian Musica loads as it is.

```csharp
var bank = InstrumentBank.Load("XylophoneBar.json");
var take = MusicCompiler.Compile(score).WithInstruments(bank, new InstrumentBinding(MusicTone.Mallet, "XylophoneBar"));
```

A bank has exactly the notes that you made parts for. Musica refuses a score that needs another. Each part keeps its own mistuning.
Keep the bank's folder together. Aetheris and Musica share these two files and no code.

## How close it gets

| Shape | Theory | `aetheris fea` |
| --- | --- | --- |
| Free bar, 200 × 12 × 4 mm steel, first three tones | Euler–Bernoulli | up to 1.5% lower, as a bar that is not infinitely slender should be |
| Reed held at one end, 100 × 10 × 2 mm, first two | Euler–Bernoulli | within 2% |
| Free round plate, 120 × 2 mm, first five | Leissa | within 1.5%, each pair of equal tones found |

`error` is how far a tone moved at the last refinement of the grid, not a bound. It says nothing of the material: a stiffness or a density
that is 1% off moves every tone by 9 cents, and a printed or wooden part can be far further off. Expect to cut the bar slightly long and tune it.

The sound adds up the tones, each as loud as the strike moves it, after a mallet that stays on for half a millisecond. It leaves
out the air, the room, resonators and what the part lies on. Tone and overtones are right; loudness and decay are only plausible.

## Options

| Option | Effect |
| --- | --- |
| `--strike x,y,z` | Strike elsewhere for the sound, in mm. The requirements keep the `Strike` of the source |
| `--solve a,b --source-out file` | Size the part from its notes |
| `--budget 60000` | Unknowns that the finest grid may have |
| `--out-dir dir`, `--json` | Sound files, and the results for a program |

One part at a time. Assemblies, preload and layered plates are not covered.
