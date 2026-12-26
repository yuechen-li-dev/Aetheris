# FEA against measured parts

Every earlier comparison was with a formula or another program. This one is with laboratory measurements, taken from published
reports. It found a fault that none of the others could.

## The plate on four point supports

Agarwal and Hudson, *Experimental Verification of Discrete-Element Solutions for Plates and Pavement Slabs*, Center for Highway
Research, University of Texas at Austin, report 56-15, April 1970. An aluminium plate, 25 x 25 x 0.25 in, on four rods with rounded ends, 22 in apart. Weights of 40 lbf hung from one
point. Dial gauges read 0.0001 in. The settlement of the supports was measured and subtracted. Rigidity and Poisson's ratio
were measured on straps.

Load 6 in off the centre, mean of tests 292 and 293, inches:

| Gauge | centre | 4 N | 6 N (load) | 10 N | 12.5 N | diagonal | corner |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Measured | -0.0314 | -0.0363 | -0.0373 | -0.0354 | -0.0344 | -0.0296 | +0.0088 |
| Aetheris | -0.0312 | -0.0361 | -0.0372 | -0.0352 | -0.0342 | -0.0291 | +0.0097 |

Load at the centre: 0.0399 in measured, 0.0394 in solved. The centre moves by 0.03124 in under the load at 6 N, and 6 N moves by
0.03124 in under the load at the centre, as reciprocity demands.

The corner is the poorest: 0.0009 in off, 11 % of its own small value and 2.5 % of the largest deflection.

## The fault

With feet of 2 mm the first solves gave 0.013 to 0.037 in where the gauge read 0.0373, depending on the grid and not in order of its
fineness.

A cell that holds only a sliver of material cannot carry unknowns of its own, so its nodes follow a well-filled neighbour. Around
a small foot that neighbour is the plate above. Where a held face lay on a grid plane, the solver held every node of the cells it
touched, and with those nodes everything they followed: whole cells of the plate, in one case a cell 20 mm away. A foot that should
let the plate tilt became a clamp. Now only unknowns of the cells that the face touches are held. A block on one foot went from
1494 to 51 N m/rad, against 43 on a fine grid. The plate gives 0.0366 in on three different grids (feet of 2 mm).

The affected case is a held face smaller than, or comparable to, a cell. Faces that fill their cells were right before.

Three more, found on the way:

- **Coarse cells clamp as well.** One cell cannot tilt about a patch inside it. A study now splits the cells at a narrow support
  first, and a single solve warns with `fea-support-unresolved`. With feet of 2 mm the plate went from 0.475 to 0.914 mm in the default
  study, in the same time. With feet of 1 mm, closer to a rod's rounded end, it gives 0.947 mm. Measured: 0.947.
- **Flat faces of 2 and 4 mm were refused** (`fea-projected-trim-invalid`): the triangulator's tolerances are for millimetres
  and it was given metres.
- **A held or loaded face under 1 mm2 stopped the solver** with a division error, for the same kind of reason.

## The pin-loaded plate

Hyer and Liu, *Stresses in Pin-Loaded Orthotropic Plates Using Photoelasticity*, NASA CR-172498, October 1984, the isotropic case: polycarbonate, 203 x 3 mm, a hole of
50.8 mm with a snug steel pin, 101 mm from the end, 1.56 kN. Photoelastic. S is the load over the pin's projected area. The authors'
stresses balance 90 to 93 % of the load, so the measured values may be some 10 % low.

| | Measured | `Bearing` |
| --- | --- | --- |
| Largest shear on the tear-out line | 0.50 S at 19.0 mm | 0.47 S at 15 to 20 mm |
| Hoop stress at the side of the hole | 1.20 S | 1.40 S |
| Radial stress at the bearing point | 0.87 S | 1.27 S |
| Largest radial stress | 0.93 S at 37.5 degrees | 1.27 S at 0 degrees |

Away from the bore it agrees. At the bore it does not, and the load is the reason: `Bearing` applies a cosine, and the authors point out
that the cosine is only a rough fit. Friction moves the pressure sideways.

Against the usual design curve for close-fitting pins (Frocht and Hill, in Peterson), `Bearing` gives +5 % at d/W = 0.2, and -5, -8, -6
and -11 % at 0.25, 0.35, 0.45 and 0.55. So 10 to 20 % is the honest expectation for a peak at a pin.

## What is still missing

A bonded and a pinned assembly, load against deflection. Searches found joint tests with strengths but without the dimensions, or
with a displacement of the grips and no compliance for them. To close it, record for each part:

- all dimensions as made, with the bond line or the pin's clearance;
- the material, with its modulus measured on the same stock if possible;
- load and displacement for at least five steps within the elastic range, loading and unloading;
- displacement at two points of the part itself, not of the machine's head;
- the same readings with a stiff block in place of the part, which gives the fixture's own compliance.
