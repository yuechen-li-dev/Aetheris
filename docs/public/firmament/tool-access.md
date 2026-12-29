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

## Let the planner choose from a tool inventory

[Open the inventory example](../../../fixtures/Canonical/AssemblyInterfaces/tool-inventory.firmament).
Run `aetheris asm inspect fixtures/Canonical/AssemblyInterfaces/tool-inventory.firmament --json`.
The 12 mm socket cannot seat on the 13 mm head. The ring wrench hits the
guard from −45° and clears it from +45°. In **Tool access**, expand the list
to compare the tested positions.

```firmament
ToolInventory Bench {
    Tool Small12 { kind: Socket; acrossFlats: 12mm; outerDiameter: 16mm }
    Tool Ring13 {
        kind: BoxWrench
        acrossFlats: 13mm
        outerDiameter: 19mm
        handleLength: 75mm
        handleWidth: 8mm
        thickness: 6mm
        starts: [-45deg, 45deg]
    }
}

AssemblyPlan Service {
    base: Plate
    order: Fixed
    Remove Undo {
        part: Screw
        direction: +Z
        inventory: Bench
        engagement: 4mm
        clearance: 0.5mm
        swing: 90deg
    }
    Remove Lift { part: Guard; direction: +Z }
}
```

List tools in shop preference order. Each `Remove` can refer to one inventory
or specify one inline tool. The step sets the required engagement and clearance.
Give it a signed swing if any wrench is listed. Supply only starts your drive
can actually engage in the indicated frame. The compiler checks up to 24
distinct starts per wrench and 64 positions per inventory. A socket counts
as one position.

JudgmentEngine admits only clear positions. It prefers the first usable tool,
then the largest radial gap on that tool, then the first tied position.
`removalPlan.toolChecks[].decision` records all alternatives in order and
the zero-based `selectedIndex` when one clears. A seat mismatch is unresolved.
If at least one tool seats but all seated tools hit something, the step is blocked.

Try keeping only `starts: [-45deg]`. The written order is fixed by default.
Change `order` to `Flexible` to let the planner remove the guard first.
It will recheck the screw with the guard out of the workspace, then reverse
the verified removals for installation. Read `removalPlan.orderChanges` for
the original obstruction and the step moved ahead. Use `Assert AssemblyPlan`
to require a complete sequence.

Only opt in when the listed removals are independent. The planner keeps the
base, directions and tool requirements fixed. It tries the written order first,
then a movable blocker, then other listed steps in order. Unlisted parts stay
in place until all listed steps finish. This assumes removing a part can only
free space. It cannot infer that one part holds another up or that a hidden
fastener must be undone first.

To compare sockets, set the guard X translation to 11 mm and put these tools
at the start of `Bench`. The regular wall overlaps the guard by 0.5 mm.
The slim one leaves 0.75 mm and preserves the original sequence.

```firmament
Tool Regular { kind: Socket; acrossFlats: 13mm; outerDiameter: 19mm }
Tool Slim { kind: Socket; acrossFlats: 13mm; outerDiameter: 16.5mm }
```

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
