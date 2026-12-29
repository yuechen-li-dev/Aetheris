using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Garment;

[FirmamentConstruct("Garment", "Garment", Context = "Document", Entry = "schema Garment\nRect2 cut { center: [0mm, 100mm]; size: [200mm, 200mm] }\nProfile pattern { Loop Outer { cut |> TraceLoop } }\nGarment Outfit {\n  meshSize: 60mm;\n  Fabric cotton { thickness: 2mm; arealDensity: 0.2; }\n  Panel front { profile: pattern; origin: [0mm, 160mm, 1000mm]; }\n}", Description = "An assembly of material-space panels and distributed stitch interfaces, compiled for cloth simulation.")]
[FirmamentField("MeshSize", "MeshSize", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length, Default = "60mm")]
public static class GarmentDeclaration { }

[FirmamentConstruct("Panel", "Panel", Context = "Garment", Entry = "Panel front { profile: cut; origin: [0mm, 160mm, 1000mm]; u: [1, 0, 0]; v: [0, 0, 1]; }", Description = "Resolved 2D Profile plus a separate initial 3D arrangement. Named profile boundary spans remain addressable as panel.edges.name.")]
[FirmamentField("Profile", "Profile", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Origin", "Origin", FirmamentSchemaValueKind.Vector, Required = true, Unit = FirmamentUnitKind.Length)]
[FirmamentField("U", "U", FirmamentSchemaValueKind.Vector)]
[FirmamentField("V", "V", FirmamentSchemaValueKind.Vector)]
[FirmamentField("Grain", "Grain", FirmamentSchemaValueKind.Vector)]
[FirmamentField("Pin", "Pin", FirmamentSchemaValueKind.ConstructReference)]
[FirmamentField("WrapRadius", "WrapRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length)]
[FirmamentField("WrapAngle", "WrapAngle", FirmamentSchemaValueKind.Angle, Unit = FirmamentUnitKind.Angle)]
[FirmamentField("WrapTopRadius", "WrapTopRadius", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length)]
[FirmamentField("WrapTopOrigin", "WrapTopOrigin", FirmamentSchemaValueKind.Vector, Unit = FirmamentUnitKind.Length)]
[FirmamentField("WrapTopAngle", "WrapTopAngle", FirmamentSchemaValueKind.Angle, Unit = FirmamentUnitKind.Angle)]
public static class GarmentPanelDeclaration { }

[FirmamentConstruct("InterfaceStitch", "Interface<Stitch>", Context = "Garment", Entry = "Interface<Stitch> side { a: front.edges.leftSide; b: back.edges.rightSide; orientation: Reversed; }", Description = "Distributed material-boundary correspondence, lowered to weighted cloth constraints rather than rigid frame mates.")]
[FirmamentField("A", "A", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("B", "B", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Orientation", "Orientation", FirmamentSchemaValueKind.Choice, Choices = ["Same", "Reversed"], Default = "Reversed")]
[FirmamentField("Ease", "Ease", FirmamentSchemaValueKind.Scalar, Default = "0")]
[FirmamentField("Compliance", "Compliance", FirmamentSchemaValueKind.Scalar, Default = "0.00000001")]
public static class GarmentStitchDeclaration { }

[FirmamentConstruct("Fabric", "Fabric", Context = "Garment", Entry = "Fabric cotton { arealDensity: 0.2; thickness: 2mm; }", Description = "One shared fabric per garment. Density is kg/m2; compliance controls are authoring parameters, not calibrated textile moduli.")]
[FirmamentField("Kind", "Kind", FirmamentSchemaValueKind.Choice, Choices = ["Cotton", "Linen", "Denim", "Wool", "Silk", "Jersey"], Default = "Cotton")]
[FirmamentField("ArealDensity", "ArealDensity", FirmamentSchemaValueKind.Scalar)]
[FirmamentField("Thickness", "Thickness", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length)]
[FirmamentField("WarpCompliance", "WarpCompliance", FirmamentSchemaValueKind.Scalar)]
[FirmamentField("WeftCompliance", "WeftCompliance", FirmamentSchemaValueKind.Scalar)]
[FirmamentField("DiagonalCompliance", "DiagonalCompliance", FirmamentSchemaValueKind.Scalar)]
[FirmamentField("BendCompliance", "BendCompliance", FirmamentSchemaValueKind.Scalar)]
public static class GarmentFabricDeclaration { }

[FirmamentConstruct("Drape", "Drape", Context = "Garment", Entry = "Drape { figure: Anatolia; pose: Rest; clearance: 4mm; }", Description = "A figure and authored pose binding, with an optional finite transition sampled during cloth simulation.")]
[FirmamentField("Figure", "Figure", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Pose", "Pose", FirmamentSchemaValueKind.ConstructReference, Default = "Rest")]
[FirmamentField("Clearance", "Clearance", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length)]
[FirmamentField("Transition", "Transition", FirmamentSchemaValueKind.ConstructReference)]
public static class GarmentDrapeDeclaration { }

[FirmamentConstruct("FigureFit", "FigureFit", Context = "Concept Struct", Entry = "FigureFit body { figure: Anatolia; pose: Rest; }", Description = "Checked surface sections and joint guides of an explicitly supplied gameplay body and measurement pose. Publishes Length values for ordinary Features and Concept placement.")]
[FirmamentField("Figure", "Figure", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Pose", "Pose", FirmamentSchemaValueKind.ConstructReference, Default = "Rest")]
[FirmamentField("ChestHeight", "ChestHeight", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length)]
[FirmamentField("HipHeight", "HipHeight", FirmamentSchemaValueKind.Length, Unit = FirmamentUnitKind.Length)]
public static class GarmentFigureFitDeclaration { }

[FirmamentConstruct("Fitting", "Fitting", Context = "Garment", Entry = "Fitting collar { on: guides.collarFloor; edges: [front.edges.collar]; compliance: 0.000001; releaseAfter: 20; }", Description = "Temporary named-edge half-space constraints compiled from an erased Concept plane. Released after the declared number of settling frames, with at least 15 unsupported frames before qualification.")]
[FirmamentField("On", "On", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Edges", "Edges", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Compliance", "Compliance", FirmamentSchemaValueKind.Scalar, Default = "0.000001")]
[FirmamentField("ReleaseAfter", "ReleaseAfter", FirmamentSchemaValueKind.Scalar, Required = true)]
public static class GarmentFittingDeclaration { }

[FirmamentConstruct("Stay", "Stay", Context = "Garment", Entry = "Stay waist { edges: [front.edges.Waist, back.edges.Waist]; }", Description = "A tape sewn along named edges so that they cannot stretch. A length below 1 gathers the edge like elastic.")]
[FirmamentField("Edges", "Edges", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Length", "Length", FirmamentSchemaValueKind.Scalar, Default = "1")]
[FirmamentField("Stiffness", "Stiffness", FirmamentSchemaValueKind.Scalar, Default = "4000")]
public static class GarmentStayDeclaration { }
