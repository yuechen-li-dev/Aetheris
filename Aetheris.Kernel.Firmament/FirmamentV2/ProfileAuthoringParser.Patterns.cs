// Patterns of ProfileAuthoringParser.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static partial class ProfileAuthoringParserPatterns
{
    [GeneratedRegex(@"\bSegment\s+(?<n>\w+)\s*\{\s*Trace\s*:\s*(?<trace>[\w.]+)\s*;?\s*From\s*:\s*(?<from>[\w.]+)\s*;?\s*To\s*:\s*(?<to>[\w.]+)(?:\s*;?\s*Sweep\s*:\s*(?<sweep>Clockwise|CounterClockwise))?", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    internal static partial Regex Segment();
    [GeneratedRegex(@"\bSpan\s*<\s*(?<type>[A-Za-z_]\w*)\s*>\s+(?<name>[A-Za-z_]\w*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex SpanHeader();
}
