// Patterns of SemanticTopologySelections.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class SemanticTopologySelectionsPatterns
{
    [GeneratedRegex(@"\bSelection\s+(?<name>\w+)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex Header();
    [GeneratedRegex(@"\bSource\s*:\s*(?<profile>\w+)\.ProfileSegments\s*\(\s*\[(?<members>[\w\s,]+)\]\s*\)", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    internal static partial Regex Source();
    [GeneratedRegex(@"\bSource\s*:\s*(?<profile>\w+)\.ProfileLoop\s*\(\s*(?<loop>\w+)\s*\)", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    internal static partial Regex LoopSource();
    [GeneratedRegex(@"\bSource\s*:\s*Hole\s*\(\s*(?<hole>\w+)\s*\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex HoleSource();
    [GeneratedRegex(@"\bSource\s*:\s*Slot\s*\(\s*(?<slot>\w+)\s*\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex SlotSource();
    [GeneratedRegex(@"\bTarget\s*:\s*(?<role>TopBoundary|BottomBoundary|SideBoundary|HoleEntry|HoleExit|HoleWall|ShaftToDrillPoint|DrillPoint|Tip|SlotEntry|SlotExit|SlotWall|SlotStraightWall|SlotEndWall)", RegexOptions.CultureInvariant)]
    internal static partial Regex Target();
    [GeneratedRegex(@"\bRequire\s*:\s*(?<shape>ExactlyOne|OneOrMore|ConnectedChain|ClosedLoop|NonEmptyFaceSet)", RegexOptions.CultureInvariant)]
    internal static partial Regex Require();
}
