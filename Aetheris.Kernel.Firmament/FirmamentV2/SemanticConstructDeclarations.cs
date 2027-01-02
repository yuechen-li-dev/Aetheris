namespace Aetheris.Kernel.Firmament.FirmamentV2;

// These are opt-in public Firmament surfaces. The parser remains the execution authority.
[FirmamentConstruct("Model", "Model", Context = "Document", Entry = "Model part {\n  units: mm\n  Box body { size: [40mm, 30mm, 8mm] }\n}", Description = "One engineered part and its construction. A mechanical Model contains one material body.")]
[FirmamentField("Units", "Units", FirmamentSchemaValueKind.Choice, Required = true, Choices = ["mm"], Description = "Mechanical model length unit; dimensional values still carry explicit units.")]
[FirmamentField("Material", "Material", FirmamentSchemaValueKind.ConstructReference, Description = "Physical material identity; does not change the body's geometry.")]
public static class ModelSemanticDeclaration { }

[FirmamentConstruct("Cylinder", "Cylinder", Context = "Model or Struct", Entry = "Cylinder body { radius: 10mm; height: 20mm }", Description = "Round solid on the Z axis, from Z = 0 to height.")]
[FirmamentField("Radius", "Radius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
[FirmamentField("Height", "Height", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
public static class CylinderSemanticDeclaration { }

[FirmamentConstruct("Cone", "Cone", Context = "Model or Struct", Entry = "Cone body { bottomRadius: 10mm; topRadius: 0mm; height: 20mm }", Description = "Coaxial cone or truncated cone on the Z axis.")]
[FirmamentField("BottomRadius", "BottomRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
[FirmamentField("TopRadius", "TopRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true, Description = "Zero makes a pointed cone.")]
[FirmamentField("Height", "Height", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
public static class ConeSemanticDeclaration { }

[FirmamentConstruct("Frustum", "Frustum", Context = "Model or Struct", Entry = "Frustum body { bottomRadius: 10mm; topRadius: 6mm; height: 20mm }", Description = "Truncated coaxial cone on the Z axis.")]
[FirmamentField("BottomRadius", "BottomRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
[FirmamentField("TopRadius", "TopRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
[FirmamentField("Height", "Height", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
public static class FrustumSemanticDeclaration { }

[FirmamentConstruct("Sphere", "Sphere", Context = "Model or Struct", Entry = "Sphere body { radius: 10mm }", Description = "Sphere centered on the origin.")]
[FirmamentField("Radius", "Radius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
public static class SphereSemanticDeclaration { }

[FirmamentConstruct("Torus", "Torus", Context = "Model or Struct", Entry = "Torus body { majorRadius: 15mm; minorRadius: 3mm }", Description = "Ring centered on the origin, with its axis on Y.")]
[FirmamentField("MajorRadius", "MajorRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
[FirmamentField("MinorRadius", "MinorRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
public static class TorusSemanticDeclaration { }

[FirmamentConstruct("RoundedBox", "RoundedBox", Context = "Model or Struct", Entry = "RoundedBox body { size: [40mm, 30mm, 8mm]; cornerRadius: 3mm }", Description = "Box centered on the origin with rounded vertical corners.")]
[FirmamentField("Size", "Size", FirmamentSchemaValueKind.Vector, Unit = FirmamentUnitKind.Length, Required = true)]
[FirmamentField("CornerRadius", "CornerRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true)]
public static class RoundedBoxSemanticDeclaration { }

[FirmamentConstruct("Modify", "Modify", Context = "Model or Struct", Entry = "Modify body {\n  Hole<Shaft> hole { on: +Z; center: Point2(0mm, 0mm); diameter: 6mm; end: ThroughAll }\n}", Description = "Features applied to a named material body.")]
public static class ModifySemanticDeclaration { }

[FirmamentConstruct("Box", "Box", Context = "Model or Struct", Entry = "Box Body { Size: [10mm, 10mm, 10mm] }", Description = "Rectangular solid.")]
[FirmamentField("Size", "Size", FirmamentSchemaValueKind.Vector, Unit = FirmamentUnitKind.Length, Description = "Three lengths for the box dimensions; supply Size or Bounds.")]
[FirmamentField("Bounds", "Bounds", FirmamentSchemaValueKind.Box3, Description = "A semantic Box3 bound instead of Size.")]
public static class BoxSemanticDeclaration { }

[FirmamentConstruct("Rib", "Rib", Context = "Modify Box top", Entry = "Rib<Rectangular> Stiffener { on: +Z; path: Layout.Guide; thickness: 3mm; height: 8mm; draft: 2deg }", Description = "Manual analytic reinforcement following a named line, arc or circle; integrated into the host.")]
[FirmamentField("On", "On", FirmamentSchemaValueKind.FaceSelector, Required = true, Description = "Qualified support face; currently +Z on direct Box stock.")]
[FirmamentField("Path", "Path", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "Named Concept line, arc, circle, or single-segment Path.")]
[FirmamentField("Thickness", "Thickness", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true, Description = "Full thickness at the attachment plane; centered on the guide.")]
[FirmamentField("Height", "Height", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true, Description = "Positive height above the support.")]
[FirmamentField("Draft", "Draft", FirmamentSchemaValueKind.Angle, Unit = FirmamentUnitKind.Angle, Default = "0deg", Description = "Nonnegative side draft; positive angles narrow the top.")]
[FirmamentField("Ends", "Ends", FirmamentSchemaValueKind.Choice, Choices = ["Flat", "Round"], Default = "Flat", Description = "Open-guide end treatment. Round is admitted on straight guides; omit for closed guides.")]
public static class RibSemanticDeclaration { }

[FirmamentConstruct("Groove", "Groove", Context = "Modify Box top or cylindrical wall", Entry = "Groove<Semicircular> Channel { on: +Z; path: Layout.Guide; radius: 2mm }", Description = "Analytic rectangular, semicircular, or bull-nose channel with material beneath the cut.")]
[FirmamentField("On", "On", FirmamentSchemaValueKind.FaceSelector, Required = true, Description = "Qualified support face.")]
[FirmamentField("Path", "Path", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "Named Concept line, arc, circle, or Path. Closed grooves on Box Top also accept tangent chains or traced Profile loops.")]
[FirmamentField("Width", "Width", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Variants = ["Rectangular", "BullNose"], Description = "Opening width, centered on the guide.")]
[FirmamentField("Depth", "Depth", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Variants = ["Rectangular", "BullNose"], Description = "Positive removal depth into the host.")]
[FirmamentField("CornerRadius", "CornerRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Variants = ["BullNose"], Description = "Radius of both rounds where the walls meet the floor.")]
[FirmamentField("Radius", "Radius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Variants = ["Semicircular"], Description = "Semicircle radius; opening width is twice radius and depth equals radius.")]
[FirmamentField("Ends", "Ends", FirmamentSchemaValueKind.Choice, Choices = ["Flat", "Round"], Default = "Flat", Description = "Open-guide end treatment; omit for closed guides.")]
[FirmamentField("Station", "Station", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Axial station for a qualified circumferential cylindrical groove.")]
public static class GrooveSemanticDeclaration { }

[FirmamentConstruct("Ellipsoid", "Ellipsoid", Context = "Model or Struct", Entry = "Ellipsoid Body { radii: [18mm, 12mm, 25mm] }", Description = "Centered ellipsoid with local X/Y/Z semiaxes. Ellipsoid<Hollow> takes equal X/Y radii and wallThickness for a sealed spheroid.")]
[FirmamentField("Region", "Region", FirmamentSchemaValueKind.Choice, Default = "Full", Choices = ["Full", "UpperHalf"], Description = "Keep the full ellipsoid or its upper half capped at Z = 0.")]
[FirmamentField("Radii", "Radii", FirmamentSchemaValueKind.Vector, Unit = FirmamentUnitKind.Length, Required = true, Description = "Three positive X/Y/Z semiaxes, not diameters.")]
public static class EllipsoidSemanticDeclaration { }

[FirmamentConstruct("Polyhedron", "Polyhedron", Context = "Model or Struct", Entry = "Polyhedron<12> Body { edgeLength: 12mm }", Description = "Regular convex solid with 4, 6, 8, 12 or 20 faces, centered on its origin.")]
[FirmamentField("EdgeLength", "EdgeLength", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Required = true, Description = "Length of each original straight edge.")]
public static class PolyhedronSemanticDeclaration { }

[FirmamentConstruct("ConvexHull", "ConvexHull", Context = "Model or Struct", Entry = "ConvexHull Body { points: [Point3(0mm,0mm,0mm), Point3(10mm,0mm,0mm), Point3(0mm,10mm,0mm), Point3(0mm,0mm,10mm)] }", Description = "Convex planar solid from its corner points in model coordinates.")]
[FirmamentField("Points", "Points", FirmamentSchemaValueKind.PointList, Required = true, Description = "List of 4 to 32 Point3 corners spanning a solid.")]
public static class ConvexHullSemanticDeclaration { }

[FirmamentConstruct("Hole", "Hole", Context = "Modify body", Entry = "Modify Body { Hole<Shaft> H { On: +Z; Center: Point2(0mm, 0mm); Diameter: 6mm; End: ThroughAll } }", Description = "Semantic drilled hole.")]
[FirmamentField("On", "On", FirmamentSchemaValueKind.FaceSelector, Required = true, Choices = ["+Z", "-Z"], Description = "Entry face. On an oriented Extrude or Compose, +Z is the Profile's local extrusion axis; only a Shaft with ThroughAll is admitted there. Source Side faces also support separated through shafts, counterbores and countersinks, with circular openings retained as clearance exclusions. Center X/Y are local support coordinates, not screen coordinates.")]
[FirmamentField("Center", "Center", FirmamentSchemaValueKind.Point, Required = true, Description = "Center in the support face.")]
[FirmamentField("Diameter", "Diameter", FirmamentSchemaValueKind.Length, Required = true, Description = "Shaft diameter.", SourceEditable = true, ProjectionMember = nameof(ProjectDiameter))]
[FirmamentField("End", "End", FirmamentSchemaValueKind.String, Required = true, Choices = ["ThroughAll", "ThroughNext", "Blind(5mm)"], Description = "ThroughAll cuts through the body, every wall in the way. ThroughNext, in the side of a body, cuts to the first opening, such as another hole. Blind(5mm) cuts to a finite depth; edit the expression for another depth.")]
[FirmamentField("CounterboreDiameter", "CounterboreDiameter", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Variants = ["Counterbore"], Description = "Relief diameter for Hole<Counterbore>; larger than the shaft diameter.")]
[FirmamentField("CounterboreDepth", "CounterboreDepth", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Variants = ["Counterbore"], Description = "Positive relief depth for Hole<Counterbore>.")]
[FirmamentField("CountersinkDiameter", "CountersinkDiameter", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Variants = ["Countersink"], Description = "Entry diameter for Hole<Countersink>; larger than the shaft diameter.")]
[FirmamentField("CountersinkAngle", "CountersinkAngle", FirmamentSchemaValueKind.Angle, Unit = FirmamentUnitKind.Angle, Variants = ["Countersink"], Description = "Included angle for Hole<Countersink>, strictly between 0deg and 180deg.")]
[FirmamentField("Steps", "Steps", FirmamentSchemaValueKind.Vector, Variants = ["Stepped"], Description = "Hole<Stepped>: diameter and depth of each step from the mouth inward; the last goes Through.")]
[FirmamentField("PatternIdentity", "PatternIdentity", FirmamentSchemaValueKind.String, Description = "Optional pattern identity.")]
[FirmamentOutput("Wall", "Wall", "Face", SourceAddressable = true, SourceRole = nameof(Materializer.SemanticTopologyRole.HoleWallFace))]
[FirmamentField("Draft", "Draft", FirmamentSchemaValueKind.Angle, Unit = FirmamentUnitKind.Angle, Variants = ["Shaft", "Counterbore"], Description = "Draft of a molded hole in a Compose, narrowing away from its entry; defaults to the Compose's draft.")]
public static class HoleSemanticDeclaration
{
    public static double ProjectDiameter(FirmamentV2SemanticHoleDecl instance) => instance.ShaftDiameter;
}

[FirmamentConstruct("EdgeFinish", "EdgeFinish", Context = "Modify body", Entry = "EdgeFinish TopChamfer { Face: +Z; Target: Boundary; Kind: Chamfer; Distance: 1mm }", Description = "A fillet or chamfer on an admitted boundary. Face: Longitudinal with Target: Profile.Outer.Segment.Start finishes a full extrusion corner, including a concave inside bend. Boundary targets finish a face rim. Preview checks geometry and feature combinations.")]
[FirmamentField("Face", "Face", FirmamentSchemaValueKind.FaceSelector, Choices = ["+Z", "-Z", "+X", "-X", "+Y", "-Y", "Longitudinal"], Description = "Support face whose boundary is finished, or Longitudinal for a full-length profile corner. Supported faces depend on the body and existing features.")]
[FirmamentField("Target", "Target", FirmamentSchemaValueKind.Choice, Required = true, Choices = ["Boundary", "AllEdges", "SingleEdge", "BothBoundaries"], Description = "Boundary finishes the selected perimeter. BothBoundaries selects both bore rims in an overhanging post. SingleEdge selects one pinned STEP edge through On. AllEdges applies to supported authored stock.")]
[FirmamentField("On", "On", FirmamentSchemaValueKind.ConstructReference, Description = "Pinned STEP selection for an InlineStep body. Use Body.Edge for SingleEdge or Body.Face for Boundary.")]
[FirmamentField("Clearance", "Clearance", FirmamentSchemaValueKind.Length, Default = "0.1mm", Unit = FirmamentUnitKind.Length, Description = "Minimum clearance to unrelated geometry for imported edge finishes.")]
[FirmamentField("Kind", "Kind", FirmamentSchemaValueKind.Choice, Choices = ["Chamfer", "Fillet"], Description = "Chamfer makes a bevel; Fillet makes a circular round. May also be specified by EdgeFinish<Chamfer> or EdgeFinish<Fillet>.")]
[FirmamentField("Distance", "Distance", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Constant chamfer setback on the selected face. Also applies on the adjacent face unless SideDistance is given.")]
[FirmamentField("SideDistance", "SideDistance", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Variants = ["Chamfer"], Description = "Setback on the adjacent support.")]
[FirmamentField("Corner", "Corner", FirmamentSchemaValueKind.Choice, Variants = ["Chamfer"], Choices = ["Flat", "Miter"], Description = "Required for an all-edge chamfer. Flat cuts an extra planar corner face; Miter extends bevels to meet.")]
[FirmamentField("Radius", "Radius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Fillet radius. Supply Radius or Distance, not both.")]
public static class EdgeFinishSemanticDeclaration { }

[FirmamentConstruct("Perforation", "Perforation", Context = "Modify body", Entry = "Modify Body { Perforation Vent { On: +Z; Diameter: 6mm; Layout: Hex; Pitch: 9mm; Margin: 8mm } }", Description = "One semantic field of circular through openings on a planar Box or cylindrical Hollow body.")]
[FirmamentField("On", "On", FirmamentSchemaValueKind.FaceSelector, Required = true, Description = "Semantic support face: +Z on Box or OuterWall on Cylinder<Hollow>.")]
[FirmamentField("Diameter", "Diameter", FirmamentSchemaValueKind.Length, Required = true, Description = "Circular opening diameter.")]
[FirmamentField("Layout", "Layout", FirmamentSchemaValueKind.Choice, Required = true, Choices = ["Grid", "Hex", "CylindricalGrid", "CylindricalStaggered"], Description = "Planar or cylindrical grid and staggered layouts.")]
[FirmamentField("Pitch", "Pitch", FirmamentSchemaValueKind.Length, Required = true, Description = "Center spacing; Hex row spacing is sqrt(3)/2 times Pitch.")]
[FirmamentField("Margin", "Margin", FirmamentSchemaValueKind.Length, Default = "0mm", Description = "Clear material from each support edge to opening rim.")]
[FirmamentField("MinimumLigament", "MinimumLigament", FirmamentSchemaValueKind.Length, Default = "0mm", Description = "Additional minimum material between opening rims.")]
[FirmamentField("OffsetX", "OffsetX", FirmamentSchemaValueKind.Length, Default = "0mm", Description = "Pattern shift in support X.")]
[FirmamentField("OffsetY", "OffsetY", FirmamentSchemaValueKind.Length, Default = "0mm", Description = "Pattern shift in support Y.")]
[FirmamentField("CircumferentialPitch", "CircumferentialPitch", FirmamentSchemaValueKind.Length, Description = "Nominal circumferential pitch; full wrap is resolved to an integer number of columns.")]
[FirmamentField("MarginTop", "MarginTop", FirmamentSchemaValueKind.Length, Description = "Minimum material between top opening rim and vessel top.")]
[FirmamentField("MarginBottom", "MarginBottom", FirmamentSchemaValueKind.Length, Description = "Minimum material between bottom opening rim and vessel base.")]
[FirmamentField("StartAngle", "StartAngle", FirmamentSchemaValueKind.Angle, Description = "Angular phase of the first cylindrical column.")]
[FirmamentOutput("InstanceCount", "InstanceCount", "Count")]
[FirmamentOutput("Wall", "Wall", "Face", SourceRole = nameof(Materializer.SemanticTopologyRole.HoleWallFace))]
public static class PerforationSemanticDeclaration { }

[FirmamentConstruct("Thread", "Thread", Context = "Model on one cylindrical solid", Entry = "Thread MainThread {\n    Surface: face(Shank.OuterWall)\n    MajorDiameter: 8mm\n    Pitch: 1.25mm\n    Length: 30mm\n    StartOffset: 1mm\n}", Description = "Modeled right-hand, single-start external metric-style thread on cylindrical stock.")]
[FirmamentField("Surface", "Surface", FirmamentSchemaValueKind.FaceSelector, Required = true, Description = "Semantic cylindrical support, such as face(Shank.OuterWall).")]
[FirmamentField("MajorDiameter", "MajorDiameter", FirmamentSchemaValueKind.Length, Required = true, Description = "Crest envelope diameter.")]
[FirmamentField("Pitch", "Pitch", FirmamentSchemaValueKind.Length, Required = true, Description = "Axial advance per turn; lead equals pitch.")]
[FirmamentField("Length", "Length", FirmamentSchemaValueKind.Length, Required = true, Description = "Finite axial thread span. With RunoutLength this includes the taper and ends at a square axial cut.")]
[FirmamentField("StartOffset", "StartOffset", FirmamentSchemaValueKind.Length, Description = "Axial start of the groove centerline, or of the shank taper with RunoutLength.")]
[FirmamentField("RunoutLength", "RunoutLength", FirmamentSchemaValueKind.Length, Description = "On cylindrical stock, the axial taper from the major radius to the metric basic profile's minor radius.")]
[FirmamentField("Hand", "Hand", FirmamentSchemaValueKind.Choice, Default = "Right", Choices = ["Right"], Description = "Right-hand thread in X1.")]
[FirmamentOutput("RootDiameter", "RootDiameter", "Length")]
[FirmamentOutput("TurnCount", "TurnCount", "Count")]
[FirmamentOutput("Crest", "Crest", "Face", SourceRole = "ThreadCrest")]
[FirmamentOutput("LeadingFlank", "LeadingFlank", "Face", SourceRole = "ThreadLeadingFlank")]
[FirmamentOutput("TrailingFlank", "TrailingFlank", "Face", SourceRole = "ThreadTrailingFlank")]
public static class ThreadSemanticDeclaration { }

[FirmamentConstruct("Helix", "Helix", Context = "WireForm", Entry = "Model HelixWitness {\n    Units: mm\n    WireForm Spring {\n        Diameter: 2mm\n        Material: Standard.Materials.StainlessSteel.304_Annealed\n        StartFrame { Origin: [0mm, 0mm, 0mm]; Tangent: [1, 0, 0]; Up: [0, 0, 1] }\n        Helix Winding { Radius: 6mm; Turns: 1; Pitch: 5mm; Handedness: RightHanded; StartPhase: 0deg }\n    }\n}\n", CompatibilityAlias = "AxisCoil", Description = "WireForm centerline helix.")]
[FirmamentField("Radius", "Radius", FirmamentSchemaValueKind.Length, Required = true, Description = "Centerline radius.")]
[FirmamentField("Turns", "Turns", FirmamentSchemaValueKind.Scalar, Required = true, Description = "Number of winding turns.")]
[FirmamentField("Pitch", "Pitch", FirmamentSchemaValueKind.Length, Description = "Axial distance per turn; supply Pitch or Height.")]
[FirmamentField("Height", "Height", FirmamentSchemaValueKind.Length, Description = "Total axial span; supply Height or Pitch.")]
[FirmamentField("Handedness", "Handedness", FirmamentSchemaValueKind.Choice, Default = "RightHanded", Choices = ["RightHanded", "LeftHanded"], Description = "Winding direction.")]
[FirmamentField("StartPhase", "StartPhase", FirmamentSchemaValueKind.Angle, Default = "0deg", Description = "Starting radial rotation.")]
public static class HelixSemanticDeclaration { }

[FirmamentConstruct("Loft", "Loft", Context = "Model with two authored profiles and frames", Entry = "schema SectionChain\nModel RuledSolidLoft {\n    Units: mm\n    Concept Struct Stations {\n        Lower: Plane { Origin: [0mm, 0mm, 0mm]; Normal: [0, 0, 1]; Up: [0, 1, 0] }\n        Upper: Plane { Origin: [0mm, 0mm, 50mm]; Normal: [0, 0, 1]; Up: [0, 1, 0] }\n    }\n    Construction Plane LowerFrame { Trace: Stations.Lower }\n    Construction Plane UpperFrame { Trace: Stations.Upper }\n    Circle2 LowerCircle { Center: [0mm, 0mm] Radius: 25mm }\n    Ellipse2 UpperEllipse { Center: [0mm, 0mm] AxisLengths: [60mm, 40mm] Rotation: 25deg }\n    Profile LowerOutline { Loop Outer { LowerCircle |> TraceLoop } }\n    Profile UpperOutline { Loop Outer { UpperEllipse |> TraceLoop } }\n    Loft Body {\n        RearProfile: LowerOutline\n        RearFrame: LowerFrame\n        FrontProfile: UpperOutline\n        FrontFrame: UpperFrame\n        Rule: Ruled\n        Correspondence: CommonRay\n        Reference: [1, 0, 0]\n    }\n}\n", Description = "Two-section ruled loft.")]
[FirmamentField("RearProfile", "RearProfile", FirmamentSchemaValueKind.Profile, Required = true, Description = "Closed rear section profile.")]
[FirmamentField("RearFrame", "RearFrame", FirmamentSchemaValueKind.ConstructionPlane, Required = true, Description = "Placement of the rear section.")]
[FirmamentField("FrontProfile", "FrontProfile", FirmamentSchemaValueKind.Profile, Required = true, Description = "Closed front section profile.")]
[FirmamentField("FrontFrame", "FrontFrame", FirmamentSchemaValueKind.ConstructionPlane, Required = true, Description = "Placement of the front section.")]
[FirmamentField("Guide", "Guide", FirmamentSchemaValueKind.ConstructReference, Description = "XY circular Path that places both centered square sections. Replaces explicit frames and correspondence.")]
[FirmamentField("Rule", "Rule", FirmamentSchemaValueKind.Choice, Required = true, Choices = ["Ruled"], Description = "Section interpolation rule.")]
[FirmamentField("Correspondence", "Correspondence", FirmamentSchemaValueKind.Choice, Required = true, Choices = ["CommonRay", "Auto"], Description = "CommonRay for conics or Auto for parallel polygons.")]
[FirmamentField("Reference", "Reference", FirmamentSchemaValueKind.Vector, Description = "World direction required for CommonRay. Omit for Auto.")]
[FirmamentField("Twist", "Twist", FirmamentSchemaValueKind.Angle, Default = "0deg", Description = "Relative section rotation.")]
public static class LoftSemanticDeclaration { }

[FirmamentConstruct("Concept", "Concept", Context = "Document", Entry = "Concept MountingFrame { Bounds: Box3; TopPlane: Plane }", Description = "Named semantic requirements; member names and types are authored per Concept.")]
public static class ConceptSemanticDeclaration { }

[FirmamentConstruct("InterfaceFixed", "Interface<Fixed>", Context = "Assembly", Entry = "Interface<Fixed> Mount { A: Assembly.Base.Mount; B: Assembly.Link.Socket; }", Description = "Two semantic frames, or members seated on a shared Concept datum, define a rigid relationship.")]
[FirmamentField("A", "A", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "Parent occurrence's source-addressable DatumFrame-capable semantic port.")]
[FirmamentField("B", "B", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "Child occurrence's source-addressable DatumFrame-capable semantic port.")]
[FirmamentField("Gap", "Gap", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Default = "0mm", Description = "Seat translation along A's positive Z.")]
[FirmamentField("Clocking", "Clocking", FirmamentSchemaValueKind.Angle, Unit = FirmamentUnitKind.Angle, Default = "0deg", Description = "Right-handed rotation about A's positive Z.")]
[FirmamentField("Orientation", "Orientation", FirmamentSchemaValueKind.Choice, Default = "SameDirection", Choices = ["SameDirection", "OpposedDirection"])]
[FirmamentField("Datum", "Datum", FirmamentSchemaValueKind.ConstructReference, Description = "Shared Concept plane or axis instead of A/B.")]
[FirmamentField("Members", "Members", FirmamentSchemaValueKind.Vector, Description = "Checked published member seats on the common Datum.")]
public static class FixedInterfaceSemanticDeclaration { }

[FirmamentConstruct("AssemblyPlacement", "Placement", Context = "Assembly", Entry = "Placement { From: Origin; To: World; TranslateLocal: [0mm,0mm,0mm]; }", Description = "Where an occurrence stands: a frame of it on another frame, or along a line of a layout.")]
[FirmamentField("From", "From", FirmamentSchemaValueKind.ConstructReference, Description = "A frame of this occurrence, or Origin. Needed unless Along is given.")]
[FirmamentField("To", "To", FirmamentSchemaValueKind.ConstructReference, Description = "The frame it lands on, or World or Parent. Needed unless Along is given.")]
[FirmamentField("TranslateLocal", "TranslateLocal", FirmamentSchemaValueKind.Vector, Unit = FirmamentUnitKind.Length)]
[FirmamentField("Normal", "Normal", FirmamentSchemaValueKind.Vector)]
[FirmamentField("Up", "Up", FirmamentSchemaValueKind.Vector, Description = "The direction of +Y. With Along, needed for a section that looks different when it is turned.")]
[FirmamentField("RotateLocal", "RotateLocal", FirmamentSchemaValueKind.ConstructReference)]
[FirmamentField("Along", "Along", FirmamentSchemaValueKind.ConstructReference, Description = "A Line3 of a Concept Struct. The part starts at its From, runs to its To, and takes its length from it.")]
public static class AssemblyPlacementSemanticDeclaration { }

[FirmamentConstruct("AssemblyFrameTransform", "FrameTransform", Context = "Assembly", Entry = "FrameTransform Mount { From: World; TranslateLocal: [0mm,0mm,0mm]; }", Description = "A named definition-local composition of an exact published frame.")]
[FirmamentField("From", "From", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("TranslateLocal", "TranslateLocal", FirmamentSchemaValueKind.Vector, Unit = FirmamentUnitKind.Length)]
[FirmamentField("Normal", "Normal", FirmamentSchemaValueKind.Vector)]
[FirmamentField("Up", "Up", FirmamentSchemaValueKind.Vector)]
[FirmamentField("RotateLocal", "RotateLocal", FirmamentSchemaValueKind.ConstructReference)]
[FirmamentOutput("Frame", "Frame", "DatumFrame", SourceAddressable = true)]
public static class AssemblyFrameTransformSemanticDeclaration { }

[FirmamentConstruct("InterfaceRevolute", "Interface<Revolute>", Context = "Assembly", Entry = "Interface<Revolute> Hinge { A: Assembly.Base.Hinge; B: Assembly.Link.Hinge; }", Description = "One angular DOF about frame Z; frame X defines the zero angle.")]
[FirmamentField("A", "A", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "Parent occurrence's source-addressable DatumFrame-capable semantic port.")]
[FirmamentField("B", "B", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "Child occurrence's source-addressable DatumFrame-capable semantic port.")]
public static class RevoluteInterfaceSemanticDeclaration { }

[FirmamentConstruct("InterfacePrismatic", "Interface<Prismatic>", Context = "Assembly", Entry = "Interface<Prismatic> Slide { A: Assembly.Rail.Slide; B: Assembly.Carriage.Slide; }", Description = "One translational DOF along frame Z; coincident frames define zero displacement.")]
[FirmamentField("A", "A", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "Parent occurrence's source-addressable DatumFrame-capable semantic port.")]
[FirmamentField("B", "B", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "Child occurrence's source-addressable DatumFrame-capable semantic port.")]
public static class PrismaticInterfaceSemanticDeclaration { }

[FirmamentConstruct("InterfaceContact", "Interface<Contact>", Context = "Assembly", Entry = "Interface<Contact> Corner { a: Rail.End; b: Side.Start; kind: Welded; cut: Miter; weld: Fillet(3mm) }", Description = "Two surfaces that meet, or whole parts that are one piece, checked on the built parts. It places nothing. A Welded contact may cut the ends of members placed along lines.")]
[FirmamentField("A", "A", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "A Region that a part publishes, for Welded a member or its Start or End, or for Fused a whole part.")]
[FirmamentField("B", "B", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "The other side.")]
[FirmamentField("Kind", "Kind", FirmamentSchemaValueKind.Choice, Required = true, Choices = ["Seated", "Pressed", "Journal", "Guide", "Fused", "Threaded", "Welded"])]
[FirmamentField("Clearance", "Clearance", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Journal and Guide: the gap between the surfaces.")]
[FirmamentField("Interference", "Interference", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Pressed: the allowed interference on diameter, as 0.005mm..0.035mm.")]
[FirmamentField("Pitch", "Pitch", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Threaded: the pitch of the thread.")]
[FirmamentField("Engagement", "Engagement", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Pressed and Threaded: the least length.")]
[FirmamentField("Count", "Count", FirmamentSchemaValueKind.Scalar, Description = "How many pairs touch, when A or B is a list.")]
[FirmamentField("Cut", "Cut", FirmamentSchemaValueKind.Choice, Choices = ["Miter", "Butt", "Cope"], Description = "Welded: how the members' ends are cut to meet. Cope shapes an end to a round member.")]
[FirmamentField("Primary", "Primary", FirmamentSchemaValueKind.ConstructReference, Description = "Butt and Cope: the member that runs through, when both sides name an end. Fused: the part whose material fills the space that the parts share.")]
[FirmamentField("Weld", "Weld", FirmamentSchemaValueKind.String, Description = "Welded: the weld, as Fillet(3mm). The leg is no larger than the thinnest wall.")]
public static class ContactInterfaceSemanticDeclaration { }

[FirmamentConstruct("NamedRegion", "Region", Context = "Model or Struct", Entry = "Region clamp { faces: [body.face(-X)] }", Description = "Names faces of the part for analyses and Pmi targets. It never changes geometry. Use exactly one of faces or feature.")]
[FirmamentField("Faces", "Faces", FirmamentSchemaValueKind.String, Description = "Faces such as body.face(-X), body.face(#170) on an imported body, or other Regions.")]
[FirmamentField("Feature", "Feature", FirmamentSchemaValueKind.String, Description = "A Hole, Slot or Pocket, as body.name: the faces it made.")]
public static class NamedRegionSemanticDeclaration { }
