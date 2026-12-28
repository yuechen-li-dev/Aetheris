// Patterns of FirmamentV2Parser.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static partial class FirmamentV2ParserPatterns
{
    [GeneratedRegex(@"\blet\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?<type>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?<literal>[^\r\n{}]+)", RegexOptions.CultureInvariant)]
    internal static partial Regex LetRegex();
    [GeneratedRegex(@"^\s*let\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    internal static partial Regex LetRecordHeaderRegex();
    [GeneratedRegex(@"^\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?<type>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?<literal>.+?)\s*$", RegexOptions.CultureInvariant)]
    internal static partial Regex LetRecordFieldRegex();
    [GeneratedRegex(@"^(?<record>[A-Za-z_][A-Za-z0-9_]*)\.(?<field>[A-Za-z_][A-Za-z0-9_]*)$", RegexOptions.CultureInvariant)]
    internal static partial Regex DottedReferenceRegex();
    [GeneratedRegex(@"\bsize\s*:\s*\[(?<values>[^\]]*)\]", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    internal static partial Regex SizeRegex();
    [GeneratedRegex(@"(?<field>@[A-Za-z_][A-Za-z0-9_]*|[A-Za-z_][A-Za-z0-9_\.]*)\s*:", RegexOptions.CultureInvariant)]
    internal static partial Regex FieldRegex();
    [GeneratedRegex(@"^face\((?<axis>[+-][XYZ])\)(?<sub>\.[A-Za-z_][A-Za-z0-9_]*)?$", RegexOptions.CultureInvariant)]
    internal static partial Regex FaceSelectorRegex();
    [GeneratedRegex(@"\bcenter\s*:\s*\[(?<values>[^\]]*)\]", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    internal static partial Regex CenterRegex();
    [GeneratedRegex(@"\brecognize\s+(?<body>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex RecognizeHeaderRegex();
    [GeneratedRegex(@"\bregion\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex RecognitionRegionHeaderRegex();
    [GeneratedRegex("\\bkind\\s*:\\s*(?<kind>\"[^\"]+\"|[A-Za-z_][A-Za-z0-9_]*(?:\\s*<\\s*[A-Za-z_][A-Za-z0-9_]*\\s*>)?)", RegexOptions.CultureInvariant)]
    internal static partial Regex KindRegex();
    [GeneratedRegex(@"\bfaces\s*:\s*\[(?<faces>[^\]]*)\]", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    internal static partial Regex FacesRegex();
    [GeneratedRegex(@"\bconfidence\s*:\s*(?<confidence>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    internal static partial Regex ConfidenceRegex();
    [GeneratedRegex(@"\bevidence\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex EvidenceHeaderRegex();
    [GeneratedRegex(@"\bproposes\s+(?<kind>[A-Za-z_][A-Za-z0-9_]*(?:\s*<\s*[A-Za-z_][A-Za-z0-9_]*\s*>)?)\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)?\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex ProposalHeaderRegex();
    [GeneratedRegex(@"\bsurfaceFamily\s*:\s*(?<value>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    internal static partial Regex SurfaceFamilyRegex();
    [GeneratedRegex(@"\baxis\s*:\s*(?<value>[+-][XYZ])", RegexOptions.CultureInvariant)]
    internal static partial Regex AxisRegex();
    [GeneratedRegex(@"\bthrough\s*:\s*(?<value>true|false)", RegexOptions.CultureInvariant)]
    internal static partial Regex BooleanThroughRegex();
    [GeneratedRegex(@"\bend\s*:\s*(?<value>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    internal static partial Regex EndConditionRegex();
    [GeneratedRegex("\\breplace\\s+(?<target>[A-Za-z_][A-Za-z0-9_]*\\.region\\(\"[A-Za-z_][A-Za-z0-9_]*\"\\))\\s+with\\s+(?<kind>[A-Za-z_][A-Za-z0-9_]*(?:\\s*<\\s*[A-Za-z_][A-Za-z0-9_]*\\s*>)?)\\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\\s*\\{", RegexOptions.CultureInvariant)]
    internal static partial Regex ReplaceHeaderRegex();
    [GeneratedRegex("\\bon\\s*:\\s*(?<target>[A-Za-z_][A-Za-z0-9_]*\\.face\\(\"#[0-9]+\"\\)|face\\([^)]+\\)|[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    internal static partial Regex OnRegex();
    [GeneratedRegex(@"\bhostSize\s*:\s*\[(?<values>[^\]]*)\]", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    internal static partial Regex HostSizeRegex();
    [GeneratedRegex(@"\b(?:Pmi|pmi)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex PmiHeaderRegex();
    [GeneratedRegex(@"\b(?<kind>[A-Za-z_][A-Za-z0-9_]*)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex PmiEntryHeaderRegex();
    [GeneratedRegex(@"\btarget\s*:\s*(?<target>[A-Za-z_][A-Za-z0-9_]*\.(?:face|region)\(""[#A-Za-z0-9_]+""\)|[A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_]*\([^)]*\)|face\([^)]+\)|[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    internal static partial Regex TargetRegex();
    [GeneratedRegex("^(?<body>[A-Za-z_][A-Za-z0-9_]*)\\.face\\(\\\"(?<entity>#[0-9]+)\\\"\\)$", RegexOptions.CultureInvariant)]
    internal static partial Regex ImportedFaceTargetRegex();
    [GeneratedRegex("^(?<body>[A-Za-z_][A-Za-z0-9_]*)\\.edge\\(\"(?<entity>#[0-9]+)\"\\)$", RegexOptions.CultureInvariant)]
    internal static partial Regex ImportedEdgeTargetRegex();
    [GeneratedRegex(@"^(?<profile>[A-Za-z_]\w*)\.(?<segment>[A-Za-z_]\w*)\.Radius$", RegexOptions.CultureInvariant)]
    internal static partial Regex SegmentRadiusRegex();
    [GeneratedRegex("^face\\((?<owner>[A-Za-z_][A-Za-z0-9_]*)\\.(?<port>[A-Za-z_][A-Za-z0-9_]*)(?:\\((?<arg>\"(?:[^\"\\\\]|\\\\.)*\")\\))?\\)$", RegexOptions.CultureInvariant)]
    internal static partial Regex ConstructionFaceTargetRegex();
    [GeneratedRegex("^(?<body>[A-Za-z_][A-Za-z0-9_]*)\\.region\\(\\\"(?<region>[A-Za-z_][A-Za-z0-9_]*)\\\"\\)$", RegexOptions.CultureInvariant)]
    internal static partial Regex RecognizedRegionTargetRegex();
    [GeneratedRegex(@"\b(?:value|diameter)\s*:\s*(?<value>[^\s}]+)", RegexOptions.CultureInvariant)]
    internal static partial Regex ValueRegex();
    [GeneratedRegex(@"\bmanufacturing\s+(?<family>[A-Za-z_][A-Za-z0-9_]*)\s*<\s*(?<concept>[A-Za-z_][A-Za-z0-9_]*)\s*>\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex ManufacturingConceptHeaderRegex();
    [GeneratedRegex(@"\bfeature\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?<family>[A-Za-z_][A-Za-z0-9_]*)\s*<\s*(?<concept>[A-Za-z_][A-Za-z0-9_]*)\s*>\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex FeatureConceptHeaderRegex();
    [GeneratedRegex(@"^\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?<value>.+?)\s*$", RegexOptions.CultureInvariant)]
    internal static partial Regex ConceptFieldLineRegex();
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*\.(?:region|face)\(""[^""]+""\)$", RegexOptions.CultureInvariant)]
    internal static partial Regex TargetExpressionRegex();
    [GeneratedRegex(@"\btemplate\s*<\s*(?<process>[A-Za-z_][A-Za-z0-9_]*)\s*>\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex TemplateHeaderRegex();
    [GeneratedRegex(@"\bconcept\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?<value>[-+0-9.eE]+)\s*(?<unit>[A-Za-z_][A-Za-z0-9_]*)?", RegexOptions.CultureInvariant)]
    internal static partial Regex ConceptRegex();
    [GeneratedRegex("\\bpath\\s*:\\s*\"(?<path>[^\"]+)\"", RegexOptions.CultureInvariant)]
    internal static partial Regex PathRegex();
    [GeneratedRegex(@"\bregion\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex FillRegionHeaderRegex();
    [GeneratedRegex(@"\bfill\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex FillHeaderRegex();
    [GeneratedRegex(@"^\s*Model\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex CanonicalModelRegex();
    [GeneratedRegex(@"\bInlineStep\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex CanonicalInlineStepHeaderRegex();
    [GeneratedRegex(@"\bPerforation\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex CanonicalPerforationHeaderRegex();
    [GeneratedRegex(@"\bThread\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex CanonicalThreadHeaderRegex();
}
