// Patterns of FirmamentLanguageEdit.cs, compiled at build time ([GeneratedRegex]) so that a cold process does not parse them.
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static partial class FirmamentLanguageEditPatterns
{
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    internal static partial Regex Identifier();
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\s*\.\s*[A-Za-z_][A-Za-z0-9_]*)*", RegexOptions.CultureInvariant)]
    internal static partial Regex DottedChain();
}
