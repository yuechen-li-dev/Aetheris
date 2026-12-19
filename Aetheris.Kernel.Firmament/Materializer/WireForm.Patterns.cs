// Patterns of WireForm.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class WireFormPatterns
{
    [GeneratedRegex(@"\bWireForm\s+(?<name>[A-Za-z_]\w*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex Declaration();
    [GeneratedRegex(@"\b(?<kind>Straight|Bend|Helix|AxisCoil|SurfaceCoil|Coil|Knot)\s+(?<name>[A-Za-z_]\w*)\s*\{", RegexOptions.CultureInvariant)]
    internal static partial Regex Operation();
}
