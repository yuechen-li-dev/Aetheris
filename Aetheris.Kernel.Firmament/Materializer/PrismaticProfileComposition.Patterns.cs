// Patterns of PrismaticProfileComposition.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class PrismaticProfileCompositionPatterns
{
    [GeneratedRegex(@"\bLine2\s+(?<n>\w+)\s*\{\s*From\s*:\s*(?<a>\w+)\s*;?\s*To\s*:\s*(?<b>\w+)", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    internal static partial Regex Line();
    [GeneratedRegex(@"\bCircle2\s+(?<n>\w+)\s*\{\s*Center\s*:\s*(?<c>\w+)\s*;?\s*Radius\s*:\s*(?<r>[-+.\d]+)mm", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    internal static partial Regex Circle();
    [GeneratedRegex(@"\bRect2\s+(?<n>\w+)\s*\{\s*Center\s*:\s*(?:\[|Point2\s*\()\s*(?<x>[-+.\d]+)mm\s*,\s*(?<y>[-+.\d]+)mm\s*(?:\]|\))\s*;?\s*Size\s*:\s*\[(?<w>[-+.\d]+)mm\s*,\s*(?<h>[-+.\d]+)mm\]", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    internal static partial Regex Rect();
    [GeneratedRegex(@"\bProfile\s+(?<n>\w+)\s+Using\s+(?<layout>\w+)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex ProfileHead();
    [GeneratedRegex(@"\bSegment\s+(?<n>\w+)\s*\{\s*Trace\s*:\s*(?<trace>[\w.]+)\s*;?\s*From\s*:\s*(?<from>[\w.]+)\s*;?\s*To\s*:\s*(?<to>[\w.]+)(?:\s*;?\s*Sweep\s*:\s*(?<sweep>Clockwise|CounterClockwise))?", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    internal static partial Regex Segment();
    [GeneratedRegex(@"\bModify\s+(?<target>\w+)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex ModifyHead();
    [GeneratedRegex(@"\b(?<intent>AddOffset|RemoveOffset)\s*<\s*(?<tool>[A-Za-z_]\w*)\s*>\s+(?<n>[A-Za-z_]\w*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex OffsetHeader();
    [GeneratedRegex(@"\bTarget\s*:\s*(?<value>[A-Za-z_]\w*)", RegexOptions.CultureInvariant)]
    internal static partial Regex OffsetTarget();
    [GeneratedRegex(@"\b(?:Along|Axis|Direction)\s*:\s*(?<value>[+-][XYZ])", RegexOptions.CultureInvariant)]
    internal static partial Regex OffsetDirection();
    [GeneratedRegex(@"\b(?:Termination|Extent)\s*:\s*ThroughAll\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex OffsetThroughAll();
    [GeneratedRegex(@"\bProfile\s*:\s*(?<profile>\w+)", RegexOptions.CultureInvariant)]
    internal static partial Regex SemanticProfile();
    [GeneratedRegex(@"\bOn\s*:\s*(?<face>[A-Za-z_]\w*(?:\.Top)?|[+-][XYZ])", RegexOptions.CultureInvariant)]
    internal static partial Regex SemanticSupport();
    [GeneratedRegex(@"\bHeight\s*:\s*(?<value>[-+.\d]+)mm", RegexOptions.CultureInvariant)]
    internal static partial Regex BossHeight();
    [GeneratedRegex(@"\bDepth\s*:\s*(?<value>[-+.\d]+)mm", RegexOptions.CultureInvariant)]
    internal static partial Regex PocketDepth();
    [GeneratedRegex(@"\b[Mm]inimumFloorThickness\s*:\s*(?<value>[-+.\d]+)mm", RegexOptions.CultureInvariant)]
    internal static partial Regex PocketMinimumFloor();
    [GeneratedRegex(@"\bconcept\s+(?<name>minimumFloorThickness|minimumWallThickness)\s*:\s*(?<value>[-+.\d]+)\s*mm", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex TemplateMinimumFloor();
    [GeneratedRegex(@"\bConcept\s+Struct\s+(?<name>[A-Za-z_]\w*)\s*:\s*CncManufacturingPolicy\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex CncPolicyHead();
    [GeneratedRegex(@"\bHole\s*<\s*(?<variant>\w+)\s*>\s+(?<n>\w+)\s*\{", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleHeader();
    [GeneratedRegex(@"\bDiameter\s*:\s*(?<d>[-+.\d]+)mm", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleDiameter();
    [GeneratedRegex(@"\bCounterboreDiameter\s*:\s*(?<d>[-+.\d]+)mm", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleCounterboreDiameter();
    [GeneratedRegex(@"\bCounterboreDepth\s*:\s*(?<d>[-+.\d]+)mm", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleCounterboreDepth();
    [GeneratedRegex(@"\bOn\s*:\s*(?<face>[+-][XYZ]|[A-Za-z_]\w*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleOn();
    [GeneratedRegex(@"\bEnd\s*:\s*(?<end>\w+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleEnd();
    [GeneratedRegex(@"\bEnd\s*:\s*(?:(?<kind>ShaftDepth|TotalDepth)\s*\(\s*(?<depth>[-+.\d]+)mm\s*\)|(?<kind>Blind)\s*(?:\(\s*(?<depth>[-+.\d]+)mm\s*\)|\s(?<depth>[-+.\d]+)mm))", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleDepthEnd();
    [GeneratedRegex(@"\bFrom\s*:\s*(?<plane>\w+(?:\.\w+)?)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleFrom();
    [GeneratedRegex(@"\bTermination\s*:\s*(?:(?<flat>Flat)\b|DrillPoint\b(?:\s*\{\s*PointAngle\s*:\s*(?<angle>[-+.\d]+)deg\s*\})?)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleTermination();
    [GeneratedRegex(@"\bRole\s*:\s*(?<role>\w+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleRole();
    [GeneratedRegex(@"\bSlot\s*<\s*(?<variant>\w+)\s*>\s+(?<n>\w+)\s*\{", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex SlotHeader();
    [GeneratedRegex(@"\bCenter\s*:\s*(?:Point2\s*\()?\[?(?<x>[-+.\d]+)mm\s*,\s*(?<y>[-+.\d]+)mm\]?\)?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex SlotCenter();
    [GeneratedRegex(@"\bDirection\s*:\s*(?:Vector2\s*\()?\[?(?<x>[-+.\d]+)\s*,\s*(?<y>[-+.\d]+)\]?\)?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex SlotDirection();
    [GeneratedRegex(@"\bLength\s*:\s*(?<v>[-+.\d]+)mm", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex SlotLength();
    [GeneratedRegex(@"\bWidth\s*:\s*(?<v>[-+.\d]+)mm", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex SlotWidth();
    [GeneratedRegex(@"\bCornerRadius\s*:\s*(?<v>[-+.\d]+)mm", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex SlotCornerRadius();
    [GeneratedRegex(@"\bExtent\s*:\s*(?<v>ThroughAll|Between\s*\(\s*(?<from>[-+.\d]+)mm\s*,\s*(?<to>[-+.\d]+)mm\s*\))", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex SlotExtent();
}
