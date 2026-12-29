# Native CAD parts and Open CASCADE queries

Use an Inventory name for a supplier part throughout a project. Translate it once in the licensed desktop application, lock the checked AP242 geometry, then use the same name in Firmament, the CLI and C# inspections. The CAD host runs only during translation. The independent checks run in a local FreeCAD Python process.

## Try a drilled plate

Start with the [SOLIDWORKS sample job](parasolid-exchange.md#try-both-formats-on-a-known-part) in `artifacts/local/pair`. Create a new project directory, copy its `0.x_t` and `1.x_b` there and save this as `review.firmament` beside them.

```firmament
Inventory Record Supplier {
  plate: Part = Parasolid("0.x_t")
  alternate: Part = Parasolid("1.x_b")
}

Model Review {
  units: mm
  InlinePart Source { from: Supplier.plate }
}
```

From the project directory, set `$job` to the absolute path of the translated job. Run the following with the Aetheris CLI.

```powershell
aetheris lock review.firmament --exchange $job --json
aetheris validate review.firmament --locked
aetheris measure review.firmament --json
aetheris build review.firmament --locked --output review.step
aetheris interop inspect "review.firmament#Supplier.plate"
aetheris interop compare "review.firmament#Supplier.plate" "review.firmament#Supplier.alternate"
aetheris interop locate "review.firmament#Supplier.plate" 6 5.9 0
```

On the sample with a 6 mm bore at (6, 3), the probe lies inside the bore, 0.1 mm outside the solid. Its nearest surface is cylindrical. The CLI returns the projected point, face number, surface type, UV coordinates and normal when defined. Several faces can tie at a corner. Face numbers apply to that read only.

## Send a part to SOLIDWORKS or Fusion

Start with a single-solid Firmament model or a local STEP file. For example,
run these commands from the checkout with the Release CLI on your path.
Use a fresh job directory each time.

```powershell
$part = "fixtures/Regression/Assertions/named-holes.firmament"
$tool = "tools/Aetheris.Connectors/bin/Release/net10.0/Aetheris.Connectors.dll"
aetheris exchange out solidworks artifacts/local/sw-out $part
dotnet $tool translate-solidworks artifacts/local/sw-out
aetheris exchange qualify artifacts/local/sw-out --json

aetheris exchange out fusion artifacts/local/fusion-out $part
# In Fusion run AetherisExchange and select fusion-out/request.json.
aetheris exchange qualify artifacts/local/fusion-out --json
```

Build the [SOLIDWORKS connector](parasolid-exchange.md) and leave a single
licensed session idle. For [Fusion](fusion-exchange.md) use the checkout's
local script. Neither command installs an add-in. The host opens the staged
`0.input.step`, saves a local `0.SLDPRT` or `0.f3d`, reopens that document,
measures the solid and exports `0.step`. Each job handles one part.
These are imported solids. Authored sketches, mates and feature history
remain in Firmament. Keep the job folder together for host file references.

Read `job.items[0].part.native` for the checked native path and SHA-256.
An output file by itself is insufficient evidence. Aetheris checks the
reopened solid against both the original staged geometry and the returned
STEP. FreeCAD checks the STEP representations, including bidirectional
samples against the staged part. The licensed host is responsible for
reading its own native format. For local review without FreeCAD use
`exchange convert` after running the host. It also generates a pinned
Firmament source for the returned part.

In C# call `CadExchange.PrepareOutbound(directory, ExchangeHost.Fusion, name, stepText)`,
run the translator, then call `CadExchange.QualifyAsync(directory)`.
The outbound and interactive SOLIDWORKS document jobs use
`aetheris.exchange/2` with directions `out` and `document`.
Existing native Inventory jobs continue to use version 1.
The Helios add-in calls `exchange receive-solidworks` with its AP214 file
and measured capture to create the document job. Both routes use the same
receipt validation, AP242 conversion and optional independent check.

## Send an assembly to SOLIDWORKS or Fusion

Build a static native assembly from a Firmament assembly in a `.firmasm` or
`.firmament` file. Repeated parts and subassemblies share definitions. Try
[a pin reused under rotated parents](../../../fixtures/Canonical/AssemblyInterfaces/nested-occurrence-frames.firmament).

```powershell
$model = "fixtures/Canonical/AssemblyInterfaces/nested-occurrence-frames.firmament"
$tool = "tools/Aetheris.Connectors/bin/Release/net10.0/Aetheris.Connectors.dll"
aetheris exchange out solidworks artifacts/local/sw-assembly $model
dotnet $tool translate-solidworks artifacts/local/sw-assembly
aetheris exchange qualify artifacts/local/sw-assembly --json

aetheris exchange out fusion artifacts/local/fusion-assembly $model
# In Fusion run AetherisExchange and select fusion-assembly/request.json.
aetheris exchange qualify artifacts/local/fusion-assembly --json
```

SOLIDWORKS needs a local default assembly template. Keep all the native files
and staged STEP references together and open the root `.SLDASM` named by
`job.native.path`. Fusion writes one local `assembly.f3d`. Static jobs use
direct modeling. Jobs with joints use parametric mode.
Both hosts reopen the saved assembly and record its references, local transforms
and measurements. Display names can differ. The report maps each source path
to the native occurrence name and definition.

For assemblies, `exchange convert` checks file hashes, shared references, host
measurement presence and all world poses. Translation must agree within 0.001 mm
and each rotation matrix entry within 1e-8. `exchange qualify` also compares each
reopened part's volume, area, centroid and bounds with FreeCAD's independent
measurement of its staged STEP. FreeCAD reads STEP. The licensed host reads
the native files. The typed equivalents are `CadExchange.PrepareAssembly` with
structured AP242 text and `CadExchange.VerifyAssemblyAsync`.

Use one closed solid per part, up to 256 definitions including the root,
4096 occurrences and 64 levels. The default exchange transfers a solved pose.
Part feature history, material appearance and PMI stay in the source.
Direct STEP file input to the CLI remains single-part.

## Transfer native mates

Add `--mates` to preserve the degrees of freedom of a Firmament mechanism.
Try the [indexing slide](../../../fixtures/Canonical/AssemblyInterfaces/indexing-slide.firmament).
Its table starts at 30° on a carriage 20 mm along the rail. The spindle
sits 8 mm ahead of the carriage origin.

```powershell
$model = "fixtures/Canonical/AssemblyInterfaces/indexing-slide.firmament"
aetheris exchange out solidworks artifacts/local/sw-slide $model --mates
dotnet tools/Aetheris.Connectors/bin/Release/net10.0/Aetheris.Connectors.dll translate-solidworks artifacts/local/sw-slide
aetheris exchange qualify artifacts/local/sw-slide --json

aetheris exchange out fusion artifacts/local/fusion-slide $model --mates
# Run AetherisExchange in Fusion and choose fusion-slide/request.json.
aetheris exchange qualify artifacts/local/fusion-slide --json
```

Use a physical base and top-level parts. Parts without drivers are grounded.
The connector takes each axis from the parent port's Z direction.

| Firmament | SOLIDWORKS | Fusion |
| --- | --- | --- |
| Fixed | Lock | Rigid |
| Revolute | Coincident pivot points and parallel axes | Revolute |
| Prismatic | Collinear guides and parallel transverse references | Slider |
| SliderCrank wrist | Rod point on piston pin axis | Revolute |

For a [slider-crank](../../../fixtures/Canonical/AssemblyInterfaces/slider-crank-closure.firmament),
drive the crank. The host solves the rod angle and piston travel through
the wrist connection. The connector uses the wrist location on the rod
and the axis of the crank. The wrist removes two transverse freedoms in
SOLIDWORKS because the other mates already keep the pin axes parallel.

Each host reopens the result and drives one independent joint at a time,
15° or 2 mm beyond the authored pose. The motion check compares every
occurrence with Firmament's kinematic solution, including stationary parts
and followers. The archive stays at the authored pose. `nativeJoints`
counts the joint relations and `motionChecks` counts the probes. The
reported maximum errors include the default pose and all probes.

These samples check placement and motion transfer. They do not establish
clearance throughout travel. Motion clips, end stops, contact simulation,
gear coupling, other loop types, springs and articulated subassemblies are
outside this path. A Gear interface checks engagement at a pose. It does
not specify how the shafts are mounted or which member drives a carrier.
Omit motion options when you need only the solved pose.

## Drive a planetary stage

For an authored [planetary coupling](../firmament/gears.md#drive-a-planetary-assembly),
use `--mates`. For a static stage use `--planetary` followed by the carrier's
part path relative to the assembly root. Both use the same kinematics, with
the internal ring grounded and the sun as input. In the
[two-planet example](../../../fixtures/Canonical/AssemblyInterfaces/planetary-drive.firmament),
one turn of the 20-tooth sun advances the arm a quarter turn inside a 60-tooth ring.

```powershell
$model = "fixtures/Canonical/AssemblyInterfaces/planetary-drive.firmament"
aetheris exchange out solidworks artifacts/local/sw-drive $model --mates
dotnet run --project tools/Aetheris.Connectors -- translate-solidworks artifacts/local/sw-drive
aetheris exchange qualify artifacts/local/sw-drive --json

aetheris exchange out fusion artifacts/local/fusion-drive $model --mates
# Run AetherisExchange in Fusion and select fusion-drive/request.json.
aetheris exchange qualify artifacts/local/fusion-drive --json
```

Each planet must have aligned `Interface<Gear>` engagements with the same sun
and internal ring. Declare `EngagementPhase` on both meshes. Use parallel,
consistently directed spur axes, a coaxial sun and ring, and a separate carrier.
The ring needs as many teeth as the sun plus twice the planet tooth count.
Attach pins and other rigid followers to carrier frames. Start with a static
assembly without other drivers, closures or springs.

The staged STEP keeps the product hierarchy. In the native mechanism, nested
parts move independently at the top level and retain their source paths and
shared part definitions. SOLIDWORKS uses external gear mates for every sun
mesh and one internal mesh to constrain the orbit. Fusion links the rotary
joints, measuring each planet's spin relative to its moving spindle.

The host reopens the archive and drives only the sun by 35°. For tooth counts
S, R and P the carrier angle is `35° × S / (S + R)`. Each planet spins
`−R / P` times that angle relative to the carrier. The verifier compares
the resulting world pose of every part, including the grounded ring.
The saved assembly stays at the starting pose. This is ideal gearing at one
test angle. It does not simulate backlash, tooth contact or torque.

## Send a family to Revit

> The Revit add-in compiles against the Revit 2027 API but has not yet been run inside Revit.
> The job and its check are tested with a stand-in for Revit.

```sh
aetheris exchange out revit bracket-job fixtures/Regression/Reuse/bracket-family.firmament
# In Revit run Aetheris family and select bracket-job/request.json.
aetheris exchange convert bracket-job --json
```

A file with [several parts of one Template](language/reuse.md#several-parts-of-one-template) becomes one family
with a type for each part. A list of single-part files, `.firmament` or STEP, does too. Up to 64 types are allowed.

- **The types are a fixed list.** Each one carries its own solid. The values of the Template appear as parameters
  so that they can be scheduled, but editing one in Revit does not change the shape. Add a named part instead.
- **Short edges.** Revit may refuse a shape with an edge under about 0.8 mm. `out` warns about them and says where they are.
- **Not transferred:** tolerances, datums, threads, materials and Revit categories. The family is a Generic Model.

The add-in saves `family.rfa`, opens it again and records points on every face, edge and corner of each type.
Aetheris then compares them with the parts it sent:

| Check | Limit |
|---|---|
| Every returned face lies on a face of the part, and every face of the part is there | 0.001 mm |
| Every corner is there; every edge lies on the part | 0.001 mm |
| Volume | 0.5 % |

The volume limit is wide because Revit does not promise an exact volume for curved solids. The points carry the check.
The add-in shows the result; `exchange convert` and `exchange qualify` repeat it without Revit. A type that differs makes them exit nonzero.
Neither uses FreeCAD for a family. The add-in is in [HeliosCAD](https://github.com/yuechen-li-dev/HeliosCAD).

## Convert a supplier job without FreeCAD

Use this path to open and inspect a single-solid part when the translator is
available and you want to review the geometry before independent qualification.

```sh
aetheris exchange prepare job plate.x_t
# Run the desktop translator indicated by the command.
aetheris exchange convert job --json
```

For SOLIDWORKS use the connector's `translate-solidworks job` command with an
idle licensed session. For Fusion run AetherisExchange on `job/request.json`.
Each successful item has a `source` field pointing to a Firmament model with
a pinned `InlineStep` and a neighboring AP242 file. Open that source or pass
the path to `aetheris validate`. The JSON includes through-hole candidates and
recognized blend faces for review. Their presence does not establish the
author's original feature sequence.

The conversion report records source and STEP digest checks, API or file units,
host volume, area and centroid comparisons, enforced AP242 export preflight
and exact B-rep reimport. Failed items include the reason. A batch with any
failure exits nonzero and preserves the successful items.

Use `aetheris exchange qualify job --json` for the independent FreeCAD checks
of closure, validity, bounds and sampled boundary distances. Native Inventory
locks still require this stronger check, run automatically by `lock --exchange`.
If you request qualification and the worker is missing, the command fails.
Existing qualified locks remain usable offline.

## Inputs and lock rules

| Part binding | Desktop translation |
|---|---|
| `Parasolid("vendor/body.x_t")` or `Parasolid("vendor/body.x_b")` | [SOLIDWORKS](parasolid-exchange.md) |
| `Acis("vendor/body.sat")` | [Fusion](fusion-exchange.md) |
| `ShapeManager("vendor/body.smt")` | [Fusion](fusion-exchange.md) |

For existing vendor files, run `aetheris interop prepare new-job vendor/body.x_t` to stage
a job. This needs no CAD application. Use the desktop connector above for the returned
host, then supply the translated job directory to `aetheris lock --exchange`.

Use explicit extensions. A short binding such as `include plate: Part = Acis("plate.sat");` works in the same places. Use the name directly in an Assembly occurrence, or use `InlinePart Source { from: plate }` inside a Model. `InlineStep` also accepts these references. Only `InlineStep` accepts a direct STEP path. Inbound native files must resolve to one solid. Inbound exchange cannot recover assemblies, history, colors or semantic PMI.

- Supply one `--exchange` per translated job. Each job needs its request, host receipt, input copies and intermediate STEP files. Use trusted jobs. Checksums detect changes but cannot authenticate suppliers.
- The lock command rechecks the jobs with Aetheris and FreeCAD and writes fresh evidence under each job's `check-*` directory. A failed job prevents lock publication. Match by file format and original SHA-256. If two distinct translations match, select one job. Review the host warnings and evidence before accepting a revision.
- The version 2 lock records native hashes, provider and host revision, OCCT version, source unit scale, maximum sampled boundary gap and normalized AP242 hash. The normalized `cad-<sha256>.ap242.step` has its own exact-byte entry. Keep its bytes unchanged, including line endings. Treat these files as confidential part data.
- File builds require the original native files, the generated STEP files and the lock. Normal builds work offline without a CAD application. An explicit `Assert OpenCascade` additionally requires a local FreeCAD worker. Text project snapshots carry the lock and STEP files and omit binary inputs. Preserve root-relative paths. Ordinary projects without native dependencies retain the version 1 lock.
- For a revision, translate the changed input, review the result and run `aetheris lock review.firmament --update --exchange $newJob`. A changed part with bound surgery requires new selections in a reviewed revision. Updating checksums cannot establish face identity.

## Check a supplier revision

Use [supplier-fit.firmasm](../../../fixtures/Regression/Assertions/supplier-fit.firmasm)
and [supplier-pin.firmament](../../../fixtures/Regression/Assertions/supplier-pin.firmament)
from the checkout. This example uses the SOLIDWORKS sample of the 40 × 26 × 8 mm
plate with its 6 mm through bore at (6, 3). Its Z limits are −4 and +4 mm.
The assembly places a 12 mm pin from Z = −6 to +6 mm. The pin is a separate STEP
dependency so you can replace it in place, as you would a new vendor revision.

Starting at the repository root, set `$job` to the translated sample directory
and choose a fresh working folder.

```powershell
$work = 'artifacts/local/fit-review'
New-Item -ItemType Directory $work
Copy-Item fixtures/Regression/Assertions/supplier-fit.firmasm $work
Copy-Item "$job/0.x_t" "$work/plate.x_t"
aetheris build fixtures/Regression/Assertions/supplier-pin.firmament --output "$work/pin.step"
aetheris lock "$work/supplier-fit.firmasm" --exchange $job
aetheris validate "$work/supplier-fit.firmasm" --locked --json
aetheris build "$work/supplier-fit.firmasm" --locked --output "$work/fit.step" --json
```

The two checks share one OCCT measurement of the placed pair. Try making a copy
of the pin source outside the locked directory, changing its radius and rebuilding
`pin.step`. Validation rejects changed bytes first. After reviewing the change,
run `aetheris lock "$work/supplier-fit.firmasm" --update` and repeat validation.
For a changed native part also provide the new `--exchange` job. Updating a lock
records identity. It does not approve the fit.

| Pin diameter | Radial gap | Common volume | 0.05 mm minimum | No interference |
|---|---:|---:|---|---|
| 5.80 mm | 0.10 mm | 0 | Pass | Pass |
| 5.96 mm | 0.02 mm | 0 | Fail | Pass |
| 6.00 mm | 0 | 0 | Fail | Pass |
| 6.20 mm | 0 | 15.331 mm³ | Fail | Fail |

Read `openCascadeAssertions` in validation and build JSON for the occurrence paths,
status, distance, common volume, witness points when available, transferred STEP
hashes, provider versions and source span. An unresolved measurement or failure
blocks export. An older export can remain on disk, so check the exit code.
Each build checks the current pose. This does not check continuous motion.
A negative result from a numerical Boolean depends on the geometry and tolerances
accepted by the external kernel.

C# hosts opt in by installing a factory for the current execution context.
Reference the same two projects as in [Query from C#](#query-from-c).
The compiler creates and disposes a session only when a pair needs measurement.

```csharp
using System;
using Aetheris.Interop;
using Aetheris.Kernel.Firmament.Assembly;

using var checks = AssemblyOpenCascade.Use(() => new OpenCascadeSession());
var build = new AssemblyM1Pipeline().CompileFile("supplier-fit.firmasm");
foreach (var check in build.Ir?.OpenCascadeAssertions ?? [])
    Console.WriteLine($"{check.Name} {check.Status} {check.Measurement?.DistanceMm} mm");
foreach (var diagnostic in build.Diagnostics)
    Console.Error.WriteLine(diagnostic.Message);
return build.IsSuccess ? 0 : 1;
```

See [assertion rules](language/checks.md#clearance-and-interference-between-placed-parts).

## Query from an agent

Run `aetheris interop version` to check the provider. Windows looks for FreeCAD under Program Files. Set `AETHERIS_FREECAD_PYTHON` to a Python executable that can import FreeCAD and Part in isolated mode. Query output is JSON. A nonzero exit means the query failed.

| Command after `aetheris interop` | Result |
|---|---|
| `inspect A` | Validity, closure, counts, area, volume, bounds and single-solid centroid |
| `locate A X Y Z` | Inside, outside or boundary and nearest trimmed faces |
| `distance A B` | Distance and closest point pairs |
| `clearance A B` | Separation, contact within tolerance or positive common volume for two solids |
| `section A B` | Edge and vertex counts, wire lengths and closure |
| `compare A B` | Sample counts and maximum sampled boundary gap in each direction |
| `common A B`, `cut A B`, `fuse A B` | Measurements of the Boolean result |

Use a STEP path or a quoted `"project.firmasm#Catalog.member"` as each operand. Queries inspect imported definitions in their local coordinates, before occurrence placement or edits. To check the finished model, query its exported STEP. No query writes a Boolean result into the design. Sampling cannot prove global equivalence. Touching surfaces and interference can both have zero distance. Use `clearance` when the distinction matters.

## Query from C#

Reference `Aetheris.Interop` and `Aetheris.Kernel.Firmament` in a .NET 10 project. Run this program from the example directory. The pin spans the entire plate.

```csharp
using System;
using System.Linq;
using Aetheris.Interop;
using Aetheris.Kernel.Firmament.Modules;

var project = FirmamentDependencies.InspectFile("review.firmament");
if (!project.IsSuccess)
    throw new InvalidOperationException(string.Join(" | ", project.Diagnostics.Select(d => d.Message)));
var part = project.StepParts.Single(p => p.Name == "Supplier.plate");
var plate = CadShape.Step(part.Path, part.Sha256);
using var occt = new OpenCascadeSession();
foreach (double radius in new[] { 2.9, 3.0, 3.1 })
{
    var pin = CadShape.Cylinder(radius, 12, new(6, 3, -6));
    var fit = await occt.ClearanceAsync(plate, pin, toleranceMm: 1e-7);
    Console.WriteLine($"{fit.Kind} {fit.Separation.DistanceMm} mm {fit.CommonVolumeMm3} mm³");
}
```

`CadExchange.Prepare` stages a new single-provider job. After desktop translation, `CadExchange.QualifyAsync` returns per-item errors or qualified parts usable with `CadShape.Step(part)`. `OpenCascadeSession` also accepts points, boxes, cylinders, spheres, tori and polynomial B-splines. Use `InspectStlAsync` for mesh orientation and volume. Reuse one session across queries. Operations are serialized and STEP files are reread on each query. Cancellation during a request or a two-minute worker timeout requires a new session.

See [Inventory](../firmament/inventory.md), [STEP import](../firmament/step-import.md) and [the CLI reference](cli.md).
