# CAM · LinuxCNC cross-check

Both original [controller packages](cam-controller-m6.md) reached PROGRAM_END through LinuxCNC's [standalone rs274](https://linuxcnc.org/docs/stable/html/man/man1/rs274.1.html). Their job and program hashes matched their receipts. The run used Debian trixie's linuxcnc-uspace 2.9.4-2+deb13u1 on x86-64 Linux under WSL. Neither program needed editing.

| Package | Tool changes | Passes | Straight feeds | XY arcs | Traverses | Largest printed coordinate difference |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Plate | 3 | 3 | 166 | 0 | 10 | 0.00004004 mm |
| Bearing mount | 13 | 22 | 1,719 | 370 | 114 | 0.00004986 mm |

The [comparison](../../../../scripts/qualify-cnc-linuxcnc.py) checks canonical calls against the plan in order. The trace rounds to four decimal places. Coordinates, arc centers and directions, feeds, spindle speeds, coolant, tool selections and length offsets agreed within that precision. Traverses include the two explicit clearance moves for each tool change. LinuxCNC does not run the Aetheris stock verifier.

## What the external interpreter caught

The first standalone invocation omitted the machine INI. The tool table used synthetic metric offsets. The mount's T7 offset came back as 685.8 mm instead of 27 mm. Repeating with an explicitly inch-based machine reproduced this 25.4× error. G21 controls the program. The machine configuration separately specifies [linear units](https://linuxcnc.org/docs/stable/html/config/ini-config.html). The test now sets LINEAR_UNITS to mm, starts from private default parameters and uses a distinct test offset for each H number.

LinuxCNC accepted a valid but incorrect H selection, a deleted first feed and the reversed first mount arc. The comparator rejected each edit, including the reversed arc at plan event 112, canonical call 255. LinuxCNC itself rejected a deliberately inconsistent radius. These controls ran on temporary copies.

## Commit check

The affected lane selected 21 projects. The first parallel run failed three planetary assembly tests and one USD export test. All four passed in isolation. The full affected selection passed with two workers and DOTNET_PROCESSOR_COUNT=2 using the same Release binaries. There were 7,091 passes and two skips in Drawing. The cause of the first failures is unconfirmed. Slow and corpus tests were excluded.

## Reproduce

Use two freshly posted packages or the original packages below. The optional tool requires LinuxCNC 2.9's standalone interpreter and Python 3. Run from the repository root on Linux.

```sh
python3 scripts/qualify-cnc-linuxcnc.py artifacts/local/cam-m6/final/plate artifacts/local/cam-m6/final/mount
```

Use `--rs274 /path/to/rs274` for a non-default executable. Each run writes the INI, synthetic table, parameter files, trace, stderr and comparison under a fresh directory. Use only trusted inputs. No machine was connected. Physical tool lengths, work offsets, starting pose, tool changer travel, workholding and inspection remain unqualified.
