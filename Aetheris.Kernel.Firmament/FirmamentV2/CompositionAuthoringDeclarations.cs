namespace Aetheris.Kernel.Firmament.FirmamentV2;

// Editor metadata for implemented authoring forms. Execution stays with their
// existing profile, point, section and wire binders; these are not new parsers.
[FirmamentConstruct("Path3", "Path3", Context = "Concept Struct", Entry = "Model BentWire { Units: mm Concept Struct Lines { Path3 Lead { from: Point3(0mm, 0mm, 0mm) Corner Turn { at: Point3(40mm, 0mm, 0mm) } to: Point3(40mm, 40mm, 0mm) } } Sweep Wire { path: Lines.Lead; diameter: 1mm; bend: 10mm } }", Description = "A path in space: from, then Corner and Follow steps with names, then to. A Sweep goes along it, and a part of an Assembly stands along it. In an Assembly its ends may be ports of placed parts.")]
[FirmamentField("From", "From", FirmamentSchemaValueKind.Point, Required = true, Description = "Where it starts: a Point3, a point of the layout, or a port, which it leaves along the port's Z.")]
[FirmamentField("To", "To", FirmamentSchemaValueKind.Point, Required = true, Description = "Where it ends, written last. It arrives at a port against the port's Z.")]
public static class Path3SemanticDeclaration { }

[FirmamentConstruct("Path3Corner", "Corner", Context = "Path3", Description = "A turn. The path is rounded inside the corner and does not pass through its point.")]
[FirmamentField("At", "At", FirmamentSchemaValueKind.Point, Required = true, Description = "Where the two legs would meet. Coordinates may use a port's, as Pump.Discharge.X.")]
[FirmamentField("Radius", "Radius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Centreline radius of this turn, instead of the bend of what goes along the path.")]
public static class Path3CornerSemanticDeclaration { }

[FirmamentConstruct("Path3Follow", "Follow", Context = "Path3", Description = "Keeps to a stretch of a Line3. The bends onto it and off it lie outside the stretch.")]
[FirmamentField("Along", "Along", FirmamentSchemaValueKind.ConstructReference, Required = true, Description = "A Line3 of a layout.")]
[FirmamentField("From", "From", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Default = "0mm", Description = "Where the stretch starts, along the line. Larger than To to go the other way.")]
[FirmamentField("To", "To", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "Where the stretch ends, along the line. The line's end by default.")]
public static class Path3FollowSemanticDeclaration { }

[FirmamentConstruct("Path3Station", "Station", Context = "Path3", Description = "A named place on a straight of the path, where a fitting can stand. It bends nothing.")]
[FirmamentField("After", "After", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "How far past the step before it. Use either After or Before.")]
[FirmamentField("Before", "Before", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "How far short of the step after it.")]
public static class Path3StationSemanticDeclaration { }

[FirmamentConstruct("Section", "Section", Context = "SectionChain or keyed Pattern", Description = "A closed profile at a Concept frame, with stable span correspondence.")]
[FirmamentField("Frame", "Frame", FirmamentSchemaValueKind.ConstructReference, Description = "Named construction frame. A SectionChain can supply At instead for a world XY station.")]
[FirmamentField("At", "At", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Description = "SectionChain elevation along world +Z with the profile in world XY. Use either At or Frame.")]
[FirmamentField("Profile", "Profile", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Seam", "Seam", FirmamentSchemaValueKind.ConstructReference, Description = "Optional explicit first span; omission uses the first authored span.")]
public static class SectionSemanticDeclaration { }

[FirmamentConstruct("ConceptPoints", "Points", Context = "Concept Struct", Description = "Finite keyed Point2 scaffolding from Linear, Series, or explicit Stations.")]
[FirmamentField("Keys", "Keys", FirmamentSchemaValueKind.Vector)]
public static class ConceptPointsSemanticDeclaration { }

[FirmamentConstruct("PointLinear", "Linear", Context = "Concept Points", Description = "Use Start and Step with Keys, or Start and Direction with explicit keyed Stations.")]
[FirmamentField("Start", "Start", FirmamentSchemaValueKind.Point, Required = true)]
[FirmamentField("Step", "Step", FirmamentSchemaValueKind.Vector)]
[FirmamentField("Direction", "Direction", FirmamentSchemaValueKind.Vector)]
public static class PointLinearSemanticDeclaration { }

[FirmamentConstruct("PointSeries", "Series", Context = "Concept Points", Description = "A bounded compile-time function-driven sequence; no runtime or Comptime keyword.")]
[FirmamentField("Index", "Index", FirmamentSchemaValueKind.String, Required = true)]
[FirmamentField("First", "First", FirmamentSchemaValueKind.Scalar, Required = true)]
[FirmamentField("Count", "Count", FirmamentSchemaValueKind.Scalar, Required = true)]
[FirmamentField("KeyPrefix", "KeyPrefix", FirmamentSchemaValueKind.String, Required = true)]
[FirmamentField("Position", "Position", FirmamentSchemaValueKind.Point, Required = true)]
public static class PointSeriesSemanticDeclaration { }
