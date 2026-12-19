// Patterns of FirmamentBuildAndExport.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament;

internal static partial class FirmamentBuildAndExportPatterns
{
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*\\.face\\(\"#[0-9]+\"\\)$", RegexOptions.CultureInvariant)]
    internal static partial Regex ImportedFaceSelector();
}
