namespace Aetheris.Kernel.Firmament.FirmamentV2;

// The schema generator and the formatter use the same acronym boundary.
internal static class FieldSpelling
{
    internal static string Preferred(string name)
    {
        var count = 0;
        while (count < name.Length && char.IsUpper(name[count])) count++;
        if (count > 1 && count < name.Length) count--;
        return count == 0 ? name : name.Substring(0, count).ToLowerInvariant() + name.Substring(count);
    }
}
