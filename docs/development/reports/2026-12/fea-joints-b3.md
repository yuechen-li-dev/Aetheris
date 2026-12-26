# FEA with joints that move (B3)

A contact in an assembly analysis can now be `Sliding` or `Pin`, and `Hold` keeps a joint where it is and reports what its drive must supply.

## Decisions

- **`Slider` is gone from the plan.** It passed the normal force on a guide and nothing else, which is what `Sliding` does.
- **`Sliding` is also allowed on a `Journal`,** for a shaft that can move along its bearing. `Pin` holds it along the axis.
- **A rigid neighbour follows the `idealize` map.** In B2 `boundary: { Rigid: [Floor] }` also bonded the contact. A shaft in a rigid housing needs a `Pin`, so `Rigid` now says only that the part stands still. This changes what B2 files need: a contact kind that only a rigid part has must be in the map too.
- **`Hold` acts through the joint's own contact.** It passes on the one motion that the idealization let go, so the moment about the axis through that contact is the holding load. A drive that grips somewhere else on the part gives another stress at the bearing, and the same load.
- **`Axial` cannot be held.** It places two axes on each other and has no coordinate.

## How it is built

The coupling of B2 with a projection on the directions that pass force. Before the solve, the parts and the contacts between them are checked as rigid bodies. A motion that nothing resists is reported with the part, the axis and the point.

## Checks

| Case | Result |
| --- | --- |
| Two unlike materials pressed end to end, `Sliding` | Uniform stress in both, displacement within 1e-10 m, no shear. A bond could not do this |
| The same, pulled | Solved, with a warning that the contact pulls with 400 N |
| Shaft in a rigid sleeve, axis tilted 35 degrees, 0.2 mm gap | Thrust through the pin; the hold gives the torque about the axis |
| Block on a rail | The hold gives the 50 N along it, the contact the 200 N across it |
| Hinge with a pressed pin, 200 N at 30 mm | 6 N m on the drive, 200 N on the pin, no shear on the seat |
| Each of these without its hold or a support | Refused, with the free motion named |

## Found on the way

- **The hinge study took six minutes.** At 46,000 unknowns the sparse factor needed 64.5 million entries, above a limit of 60 million, and the solver fell back to 6,600 iterations. The limit is now 120 million (about 1 GB; unchanged in a browser). The study takes 100 s.
- **A part between two contacts that cancel** was held to a balance of 1e-10 N. The B2 fix counted the net force. It now counts both.
- **Axis mates were placed in single precision.** On a tilted axis the compiler threw an exception. An axis opposed along X was not turned round at all. Both are fixed, and the placement is exact to rounding.

The spike code and its tests are removed; the cases above replace them.

## Open

- Every contact that presses can pull. The seat of the hinge does, and the study warns. A contact that opens needs a nonlinear solve, which is not planned.
- Joint roles want the full path (`Hinge.Pin.Pivot.Frame`), while contacts may leave out the assembly's name.
- `Pin` uses the joint of the file as compiled. Motion poses are B4.
