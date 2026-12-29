# C13 and C14 · planetary service sequence

## What the check establishes

The input is a set of rigid part occurrences at their assembled transforms.
For a candidate pull, intersect the projections of the moving and stationary
triangles on the plane normal to travel. A positive-area intersection has
an affine depth difference. Its extrema at polygon vertices say which signs
of travel encounter material. Edge and point contact are allowed within the
numerical threshold. This checks the whole translation, including a thin
obstruction between two clear positions.

Cache both directions for each occurrence pair and axis. Reject obstructed
moves before scoring the rest with JudgmentEngine. Once a part has left,
it can only remove constraints on the remaining parts. This monotonicity
depends on the single-part, straight-to-infinity model. It does not extend
to a bounded workspace.

Assign parking distances in reverse. On one side of an axis, an earlier
withdrawal with an overlapping transverse box parks beyond the later part's
entire travel. Different sides and perpendicular directions occupy disjoint
exterior regions. The two viewers reverse those translations for installation.

## Reproduce the independent check

From HeliosCAD with a built Aetheris CLI and FreeCAD's Python:

```powershell
$stage = 'fixtures/showcase/planetary/stage.firmasm'
$run = 'artifacts/local/removal-check'
New-Item -ItemType Directory -Path $run
aetheris mesh $stage --format assembly-json --output "$run/stage.json" --json
aetheris exchange out solidworks "$run/brep" $stage
& 'C:\Program Files\FreeCAD 1.0\bin\python.exe' scripts/check-planetary-removal.py "$run/stage.json" "$run/brep"
```

The exchange command only stages STEP definitions and instance transforms.
FreeCAD 1.0.2 read all nine solids. With Spider fixed, the planner withdrew
the three pins, three wheels, sun and ring along +Z. FreeCAD found no common
volume above 1e-6 mm³ in 32 pair checks after bounding-box rejection at the
start, 1 mm, midpoint and end of each move, with earlier parts parked.
Forcing the east pin 1 mm down instead produced 91.892 mm³ of common volume
with the wheel and 25.164 mm³ with Spider. The compiler refused the -Z
instruction and suggested +Z.

These samples check the example independently. The continuous result applies
to closed tessellations. A named obstacle is a witness, not necessarily the
first contact. An unobstructed nominal slide says nothing about installation
force, tolerance, threaded joints, fastener access or support under gravity.
