# Fits and overlapping parts

An overlap between two parts is legal when an Interface declares it, with the range it allows. The Interface is a contract: it names no part, the parts satisfy it through what they publish, and a pair that does not conform is refused.

## What was wrong

- `contact: Pressed` accepted any interference. A pin oversized by 1 mm all round passed.
- `Fit` called every interference a mistake, and read typed-in `Dimension` values. A square bar that claimed `Diameter = 10.024mm` was evaluated as a pin.
- `ClearancePolicy` was parsed and never checked.
- Overlaps were only looked for between convex solids with flat faces. Two 40 mm sleeves 5 mm apart exported with no message.
- A turned pin could not carry a diameter tolerance. `HoleDiameter` was lost on export and `Dimension` refused the face.

## What was built

- `Fit Pin inside Bore interference lo..hi`, `clearance lo..hi`, `thread pitch`, and `Engagement >= length`.
- A `Region` inside a published `Semantic`, so one port gives the frame that places the part and the surface that fits.
- `Pressed` needs `interference`. `Threaded` is new and needs `pitch`.
- `Dimension` takes a round face and reads its diameter.
- `ClearancePolicy` is enforced, except beside a `Variation`: there the sheet-metal product report judges it and names the repair.
- `AssemblySolidOverlap` finds overlaps between any two solids.

## The thread rule

A screw is drawn at its major diameter, and the hole at its tap drill. The basic thread is 5/4 of the triangle height on diameter, 1.0825 times the pitch. The rule admits half to all of that. For M6 it means a drill of 4.92 to 5.46 mm; the usual 5.0 mm is inside. Thread tolerance classes are not checked.

## How an overlap is proved

A point must be inside both display meshes, and farther from each than that mesh can be from its true surface. Flat and coaxial round faces are compared exactly, so a 0.005 mm undeclared interference is found although a mesh could not show it.

The first error bound took a long triangle on a cylinder to curve along its whole length. It hid real overlaps: two crossed rods were not reported. The bound now follows how far each edge leaves the tangent plane.

To look for false findings, 16 assemblies were checked again on finer meshes, 3 times finer for 15 and 1.5 times for the guitar. All 287 overlapping pairs were found both ways, and no other.

## What it found

21 of 65 canonical assembly files have at least one overlap.

- The V8's connecting rods ran into the piston crown as they tilted: the rod's top corners swing 27.8 mm from the wrist pin and the crown is at 25 mm. The rod is now 4 mm shorter at the top.
- Three gear pairs overlap by 0.01 to 0.03 mm. The files already warn that their phase does not mesh.
- Most of the rest are deliberate: shelf beams through posts, robot links through their joints, and the guitar's neck, scarf and headstock, whose own note calls the overlap intentional.

That is why these are warnings. As errors they would refuse 21 working files, and most of them need a way to say "these are one piece", not a change of shape.

## Cost

About 2 s on the V8 (557 near pairs) and on the guitar, in a new process. An editing session keeps its meshes and results, so an edit pays only for the pairs it changes.

## Limits

- The check samples points and can miss a small overlap.
- It looks at the compiled configuration, not at other poses of a mechanism.
- A Fit is one cylinder in another. Cones, splines and keys are not covered.
- ISO classes such as `H7/p6` are not read. Write the range.
