// Patterns of WireRoute.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class WireRoutePatterns
{
    [GeneratedRegex(@"\bWireRoute\s+(?<name>[A-Za-z_]\w*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex Declaration();
}
