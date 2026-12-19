// Patterns of StaticGeometryExpansion.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class StaticGeometryExpansionPatterns
{
    [GeneratedRegex(@"\bRecord\s+LobeSpec\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex RecordHeader();
    [GeneratedRegex(@"\bLet\s+Lobes\s*:\s*LobeSpec\[\]\s*=\s*\[", RegexOptions.CultureInvariant)]
    internal static partial Regex ArrayHeader();
    [GeneratedRegex(@"\bTemplate\s+RoundedLobe\s*<\s*Spec\s*:\s*LobeSpec\s*>", RegexOptions.CultureInvariant)]
    internal static partial Regex TemplateHeader();
    [GeneratedRegex(@"\bExpand\s+Lobes\s+With\s+RoundedLobe\b", RegexOptions.CultureInvariant)]
    internal static partial Regex ExpandHeader();
    [GeneratedRegex(@"^\[\s*(?<x>[-+.\d]+)mm\s*,\s*(?<y>[-+.\d]+)mm\s*\]$", RegexOptions.CultureInvariant)]
    internal static partial Regex Point();
}
