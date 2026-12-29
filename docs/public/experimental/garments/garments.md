# Writing garment patterns

> **Experimental.** Garment work is research, not part of the supported product. Its APIs, syntax and results may change or be withdrawn. See [experimental modules](../README.md).

This page is about the pattern: panels, seams, measurements and poses. To put a garment on a body, see
[fitting a garment](fit.md). To start from an existing sewing pattern, see [GarmentCode import](garmentcode.md).

`schema Garment` composes flat 2D Profiles into panels, joins their edges with stitches and lays them out around a body. The pattern is
the truth: rest lengths and weight come from the flat cut, never from where a panel is placed or how it ends up hanging.

```firmament
schema Garment

Pose fitting { figure: Anatolia; from: TPose; }
Pose wearing { figure: Anatolia; from: APose; }
PoseTransition lowerArms { from: fitting; to: wearing; duration: 1.2s; easing: SmoothStep; }

Rect2 cut { center: [0mm, 225mm]; size: [612mm, 450mm] }
Profile skirtCut { Loop Outer { cut |> TraceLoop } }

Garment GatheredSkirt {
  meshSize: 20mm;
  Fabric cloth { kind: Cotton; }
  Panel front { profile: skirtCut; origin: [0mm, 150mm, 710mm]; u: [1, 0, 0]; v: [0, 0, 1]; }
  Panel back { profile: skirtCut; origin: [0mm, -210mm, 710mm]; u: [-1, 0, 0]; v: [0, 0, 1]; }
  Interface<Stitch> leftSide { a: front.edges.Left; b: back.edges.Right; orientation: Reversed; }
  Interface<Stitch> rightSide { a: front.edges.Right; b: back.edges.Left; orientation: Reversed; }
  Stay waist { edges: [front.edges.Top, back.edges.Top]; length: 0.62; }
  Drape { figure: Anatolia; pose: fitting; transition: lowerArms; clearance: 3mm; }
}
```

## Panels

`profile` names a resolved Profile with one outer loop of lines, arcs and cubic Beziers. `origin`, `u` and `v` place it; `u` and `v` are
perpendicular unit vectors, and the outside of the cloth is on the side of `v` cross `u`. `grain` is the warp direction in the flat
pattern and defaults to `[0, 1]`.

`wrapRadius` rolls a panel around its `v` direction. Use it for a sleeve around an arm, not for a torso. `wrapTopRadius`,
`wrapTopOrigin` and `wrapTopAngle` blend to another ring at the top.

Reuse `Feature (...) -> Profile`, `Mirrored Profile` and `Pattern ... over Set` instead of copying coordinates. An edit made with
`Replace` also names its result: `front.edges.neckline` can cover several curves.

## Seams and tapes

`Interface<Stitch>` joins two named edges, `Same` or `Reversed`. Both sides are cut with matching points, whatever curves they are drawn
with. If their lengths differ, state how much with `ease`; an unstated difference is an error. Each edge takes one seam. Edges without
a seam stay open.

`Stay` sews a tape along named edges so they cannot stretch. A `length` below 1 gathers the edge like elastic.

## Looking at the pattern

```sh
aetheris garment preview garment.firmament --body antonia.gameplay-body.json
aetheris garment inspect garment.firmament --body antonia.gameplay-body.json --json
```

`preview` writes `patterns.svg`: every panel with its edge names, lengths, grain, matching seam colours and tapes. `inspect` reports the
cut mesh, seams and measurements. Neither simulates anything.

## Measuring the body

```firmament
Concept Struct dressLayout {
  FigureFit body {
    figure: Anatolia;
    pose: Rest;
    chestHeight: 1280mm;
    hipHeight: 960mm;
  }
  Points<Point3> arrangement {
    front: Point3(0mm, dressLayout.body.frontY + 40mm, 690mm);
    back: Point3(0mm, dressLayout.body.backY - 40mm, 690mm);
  }
}
```

The host supplies `GarmentFigureBinding`, or CLI supplies `--body` and optional
`--figure` (default `Anatolia`). FigureFit publishes checked Length values before
ordinary Features and Concept point recipes expand. Published members are
`shoulderWidth`, `shoulderHeight`, `neckHeight`, `centerX`, `centerY`,
`chestHeight`, `hipHeight`, `chestCircumference`, `hipCircumference`,
`torsoCircumference`, `frontY` and `backY`. The torso circumference is the greater
of the two measured sections. Front/back Y values bound those sections.

Chest/hip measurements are closed horizontal sections of the supplied OuterSkin
mesh, selected by containing the torso joint's XY probe. Endpoints weld at
0.0001mm; open, branched, ambiguous and vertex-coincident sections reject with
diagnostics. Explicit section heights select the design's measurement protocol;
omitting them uses Chest/Pelvis joint heights. Shoulder and neck guides are
joint proxies, not newly invented surface landmarks or standard anthropometry.
These declarations do not promote the gameplay candidate to canonical status.

Ease, hem height and cut dimensions stay your design choices. A fit on a body other than the one the pattern was measured on is refused;
compile the pattern again for the new body, and it is cut again to its measurements. Checks without a body, such as `validate`,
report `garment-fit-body-required` for patterns that measure one.

## Poses and motion

`Pose` is a finite anatomical recipe lowered through the existing humanoid
kinematic solver and dual-quaternion skinning. `Rest` preserves the loaded bind
pose, `APose` requests the canonical 35-degree shoulder abduction, and `TPose`
requests 90 degrees. Neither preset changes the original bind skeleton.

```firmament
Pose fitting {
  figure: Anatolia;
  from: TPose;
}
Pose wearing {
  figure: Anatolia;
  from: APose;
  Joint LeftElbow { flexion: 5deg; }
}
PoseTransition lowerArms {
  from: fitting;
  to: wearing;
  duration: 2s;
  easing: SmoothStep;
}
// Inside the Garment declaration:
Drape {
  figure: Anatolia;
  pose: fitting;
  transition: lowerArms;
  clearance: 4mm;
}
```

Named poses can inherit another named pose of the same figure. Forward references
are allowed; cycles, duplicate declarations and inheritance beyond 32 levels
reject. Joint `flexion`, `abduction` and `twist` use absolute degree-valued
anatomical coordinates. Omitted coordinates inherit, including the measured
original bind pose when starting from `Rest`. The existing solver owns supported
joints and limits: shoulder/hip ball joints and elbow/knee hinges. This is not
yet arbitrary finger, spine or facial posing. Invalid requests reject rather
than silently clamping into a different pose.
The current center-based anatomical observer measures flexion and abduction;
it does not independently recover axial twist. Twist requests use the existing
solver, but its reported twist residual is not a separate orientation proof.

Transition endpoints must be named poses of the same figure, and `Drape.pose` must be the transition's `from`. Duration is between 1/60 and
10 seconds. `SmoothStep` is the default; `Linear` is also available. `aetheris garment pose` writes the posed body alone.

## Bounds

One outer loop per panel, mesh sizes from 5 to 150 mm, one fabric and one figure per garment. Holes and ellipse edges stop with a
diagnostic. No layers, thickness, hems, pleats or seam allowances yet. `aetheris build` refuses a garment: cloth is a surface, not a
STEP solid.
