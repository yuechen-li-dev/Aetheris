// Patterns of FirmamentV2HoleWallSelector.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static partial class FirmamentV2HoleWallSelectorPatterns
{
    [GeneratedRegex(@"^face\((?<hole>[A-Za-z_][A-Za-z0-9_]*)\.Wall\)$", RegexOptions.CultureInvariant)]
    internal static partial Regex Syntax();
}
