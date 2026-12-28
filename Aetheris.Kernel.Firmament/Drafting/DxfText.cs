using System.Text;

namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>The text of a DXF file. Since 2007 it is UTF-8; before, one byte is one letter, and only ASCII matters to a part.</summary>
public static class DxfText
{
    public static string Decode(byte[] bytes)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }
}
