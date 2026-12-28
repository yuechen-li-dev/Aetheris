# One-shape fillet builders, retired

Fillets and chamfers used to have one builder per shape. `LocalRounding` now builds most of them, and the special ones are
deleted: about 4,100 fewer lines, tests included.

## Gone

| Builder | Did | Now |
| --- | --- | --- |
| `BrepMitredFootFillet` | feet of drafted walls | leaning mitres in `LocalRounding.Mitres.cs` |
| `BrepCylinderRootFillet` | foot of a boss | general |
| `BrepPocketMouthChamfer` | chamfer round a pocket's mouth | general, as one more finish of the Compose |
| `AirLocalized…` (five compilers) | one, two or three named edges of a Box | `BuildBoxEdgeStock` |
| `CombinedTopBoundaryEdgeFinishThroughHoleBuilder` | the rim of a Box face | `BuildBoxEdgeStock` |
| `AirCylinderTopRimChamferCompiler`, `CylinderTopRimFinish` | a Cylinder's top rim | general |
| `AirDeferredChamferLowerer`, `ProfileVertexChamferExtrudeEmitter` | nothing outside their tests | – |

A Box takes any set of edges and face rims in one construction, with through holes from any face. The old routes took one
edge, a fixed pair, a fixed triple, parallel edges, or one rim.

## Bugs found on the way

- **Parts in the wrong place.** A Box with two finished edges, and a Cylinder with a chamfered top rim, were written half
  their height below Z = 0. The old routes built about the centre and never moved the body back.
- **A chamfer on a tilted plane.** Where two chamfers mitred, the strip's plane could lean along its edge, depending on the
  order of its two faces. This was in the general code. It is now fuzzed against the exact polytope.
- **A wall read as a round.** `BlendRecognition` could take a cylinder's or cone's wall between two rounds for a round
  itself. An analytic face is now a round only at its own radius; planes and cones never are.

## More that builds

- Fillets on drafted Composes: feet, caps, `ConvexEdges`.
- A rim round wider than half the cylinder, and a blind hole's floor round up to the hole's radius. The torus crosses the
  axis, but the strip keeps to its outer side.
- A square corner's sphere has its axis on a face normal, so its trims are exact.

## Checks

- CTC-04 and CTC-05: volumes within 1e-9 of the old ones, valid in OpenCascade.
- 60 random boxes with 1 to 8 chamfers against the convex polytope: all equal to 1e-7.
- Ten Box and Cylinder cases against OpenCascade and closed forms.

## Still separate

- `BrepCrownedBridgeFillet`: a round between two cylinders has no exact surface and needs a fitted one.
- `AirTopFaceBoundaryChamferCompiler`: chamfers with two different distances, and the rim of a four-sided Profile.
- `BrepBoundedChamfer`: cuts whole corners off, for the older primitive executor.
- `RoundedBoxBRepPlanner`: the RoundedBox primitive.
- The planners for the rims of extruded Profiles, about 3,100 lines. They also carry the names of Profile edges into the
  result, which the general rounding would have to do first.

## Open

- Three chamfers at one corner, and two sizes or kinds at one corner, are refused.
- A Cylinder's finish that uses up its whole top (a dome or a point) gives no warning, unlike on a Compose.
