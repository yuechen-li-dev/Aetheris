# FEA at a Motion pose (B4)

`pose: { motion: Turn; at: 0.5s }` analyses an assembly as it stands at one moment of a Motion. This completes the B series.

## How it is built

The pose is applied to the compiled assembly, not to the analysis. `AssemblyM1Pipeline.At` gives back the same compiled result with the parts moved, and contacts and overlaps measured again. Everything after it is the code that analyses an assembly as compiled.

The proposal wrote `pose: Open at 0.5s`. That is not an expression in Firmament, and a block of two fields is.

## Checks

| Case | Result |
| --- | --- |
| Eccentric press at 60 and 250 degrees, 1000 N on the slider | Torque on the disc equal to virtual work within 1e-4 N m, through a closure, three pins, a press fit and two guides |
| Hinge posed at 30 degrees, and the same file compiled with `state: 30deg` | Stress, displacement and holding moment agree |
| Block moved along its rail | The contact is measured where the block stands |
| Block lifted off its rail | The seat is open and nothing holds the block, which is refused |
| Block moved into a stop | Refused, with the time and the overlap |
| Compressed spring | Has no body at the pose, and is reported |

## Decisions

- **A list of seats does not have to match its `count` at a pose.** The count is a check of the compiled configuration, and valves open.
- **A deformed Spring is left out with a warning,** because only its drawing is deformed. Its force needs a stiffness and a free height, which a Spring does not state yet.
- **A time outside the Motion is an error,** not the nearest end.

## Open

- One Analysis has one pose. The torque over a whole stroke takes one run for each time.
- Names in a `Track` such as `From` and `To` are reserved words, and the parser only says that it expected an expression.
