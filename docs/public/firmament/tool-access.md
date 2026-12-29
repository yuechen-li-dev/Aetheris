# Socket and wrench access

A straight pull can pass even when a fastener cannot be tightened. Give a
[removal step](gears.md#check-a-removal-sequence) a tool to check it in the
state in which the fastener is serviced. Reverse that order for installation.

## Try a real bolt

[Open the M8 example](../../../fixtures/Canonical/AssemblyInterfaces/fastener-access.firmament).
The screw passes through a 9 mm bore. A guard stands 17 mm off axis.

```powershell
aetheris asm inspect fixtures/Canonical/AssemblyInterfaces/fastener-access.firmament --json
```

Change `start: 45deg` to `start: -45deg`. Both ends of the 90° stroke
still clear the guard. Halfway through, the handle hits it. Read
`removalPlan.toolChecks` for the occurrence, phase, limiting obstacle,
signed radial gap, required clearance and tool frame. Use **Tool access** in
Helios or Cadmata to see the outline. The slider changes the displayed angle.
The result always covers the full stroke.

To check another order, insert `Remove GuardFirst { part: Guard; direction: +Z }`
before the screw step. This models tightening the screw before installing
the guard. Earlier removals are outside the work area. The fixed base and
other remaining occurrences are still checked.

To try a socket instead, replace the plan with this one.

```firmament
Assert AssemblyPlan Service {
    base: Plate
    Remove FastenerFirst {
        part: Screw
        direction: +Z
        tool: Socket
        acrossFlats: 13mm
        outerDiameter: 19mm
        engagement: 4mm
        clearance: 0.5mm
    }
}
```

Move the guard's X translation from 17 to 11 mm. The bolt still passes,
but the socket now overlaps the guard by 0.5 mm radially.

## What to specify

- `part` names a single external-hex occurrence. `direction` points out of
  the head, along one signed world axis. Tool entry travels the opposite way.
- Use the nominal head size for `acrossFlats`. The compiler checks for six
  matching corners at the specified `engagement` depth below the top and
  checks containment within those flats up to the top. Use a centered,
  coaxial head. A wrong size, wrong end or unsupported seat is unresolved.
- Measure `outerDiameter` on the outside of the socket or ring. The full
  axial corridor from the seating depth to open space must be clear.
  This conservatively models a straight socket or coaxial extension of
  constant diameter. The drawing shows a short section of the corridor.
- `clearance` is an explicit nonnegative allowance in mm. The envelope grows
  axially by this distance and the radial gap must exceed it. Exact contact
  fails. A negative gap means the tool envelope intrudes into the obstacle.
  A missing gap means there was no limiting surface in the checked range.
- For `tool: BoxWrench`, supply `handleLength` from drive axis to the center
  of the rounded end, `handleWidth`, and `thickness` in mm. The straight
  handle starts at the ring's seating plane and extends up by its thickness.
  Supply `start` and a signed `swing` of more than 0° and at most 180° in
  magnitude. Zero points along +X for a Z drive, +Y for X, +Z for Y.
  Positive angles follow the right-hand rule about the outward axis.
  The handle must enter axially at the start and withdraw at the end.
  Reversing the stroke checks the same swept area.

## Interpretation

Only explicitly tooled steps receive this check. `AssemblyPlan` keeps a
blocked model available for review. `Assert AssemblyPlan` stops the build
with `assembly-tool-blocked` or `assembly-tool-unresolved`. An obstructed
part pull fails before tool access is attempted.

The compiler intersects closed display triangles with the tool's axial
range, then checks the complete swept sector of the rounded handle. Results
depend on the mesh and the external envelope you supply. This is a clearance
screen for one stroke. Choose a start angle available on your actual drive.
It does not infer keying, re-indexing, side-entry open-end wrenches, ratchet
heads, fingers, tightening torque, thread motion, fits or assembly support.
