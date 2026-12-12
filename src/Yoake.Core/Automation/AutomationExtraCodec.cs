using System.Globalization;
using System.Text;

namespace Yoake.Core.Automation;

// ASS extradata is a byte string, not necessarily UTF-8. Invalid UTF-8 is
// represented internally by isolated low surrogates; the Lua bridge sends hex
// rather than passing binary strings through JSON. Valid text stays Unicode.
public static class AutomationExtraCodec
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public static string FromBytes(byte[] bytes)
    {
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { return new string(bytes.Select(b => (char)(0xDC00 + b)).ToArray()); }
    }
    public static byte[] ToBytes(string text) =>
        text.Length > 0 && text.All(c => c is >= '\uDC00' and <= '\uDCFF')
            ? text.Select(c => (byte)(c - 0xDC00)).ToArray() : Utf8.GetBytes(text);
    public static string ToHex(string text) => Convert.ToHexString(ToBytes(text));
    public static string FromHex(string text) => FromBytes(Convert.FromHexString(text));

    internal static string EncodeInline(string text)
    {
        var output = new StringBuilder();
        foreach (var b in ToBytes(text))
            if (b < 32 || b >= 127 || b is 35 or 44 or 58 or 124)
                output.Append('#').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            else output.Append((char)b);
        return output.ToString();
    }
    internal static string DecodeInline(string text)
    {
        var bytes = new List<byte>();
        var start = 0;
        for (var i = 0; i + 2 < text.Length; i++)
        {
            if (text[i] != '#' || !byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) continue;
            bytes.AddRange(Utf8.GetBytes(text[start..i]));
            bytes.Add(value); i += 2; start = i + 1;
        }
        bytes.AddRange(Utf8.GetBytes(text[start..]));
        return FromBytes(bytes.ToArray());
    }
    internal static string DecodeValue(string text)
    {
        if (text.Length == 0) return "";
        if (text[0] == 'e') return DecodeInline(text[1..]);
        if (text[0] != 'u') return "";
        var bytes = new List<byte>();
        var bits = 0; var accumulator = 0;
        foreach (var c in text.AsSpan(1))
        {
            if (c < 33 || c > 96) throw new FormatException("Invalid ASS extradata encoding.");
            accumulator = (accumulator << 6) | (c - 33); bits += 6;
            if (bits >= 8) { bits -= 8; bytes.Add((byte)(accumulator >> bits)); accumulator &= (1 << bits) - 1; }
        }
        return FromBytes(bytes.ToArray());
    }
}
