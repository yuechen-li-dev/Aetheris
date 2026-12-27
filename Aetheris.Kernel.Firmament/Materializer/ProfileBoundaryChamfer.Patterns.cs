// Patterns of ProfileBoundaryChamfer.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class ProfileBoundaryChamferPatterns
{
    [GeneratedRegex(@"\bTarget\s*:\s*(?<value>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*){0,2})", RegexOptions.CultureInvariant)]
    internal static partial Regex Target();
    [GeneratedRegex(@"\bKind\s*:\s*(?<value>\w+)\b", RegexOptions.CultureInvariant)]
    internal static partial Regex Kind();
    [GeneratedRegex(@"\bRadius\s*:\s*(?<value>[-+.\deE]+)mm\b", RegexOptions.CultureInvariant)]
    internal static partial Regex Radius();
    [GeneratedRegex(@"\bEndClearance\s*:\s*(?<value>[-+.\deE]+)mm\b", RegexOptions.CultureInvariant)]
    internal static partial Regex EndClearance();
    [GeneratedRegex(@"\bReflexJunction\s*:\s*(?<value>\w+)\b", RegexOptions.CultureInvariant)]
    internal static partial Regex ReflexJunction();
}
