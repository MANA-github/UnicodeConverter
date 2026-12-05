using System.Globalization;
using System.Text;

namespace UnicordConverter.Core;

public enum ByteFormat
{
    HexSpaced,
    HexCompact,
    EscapeX,
    UrlEncoded,
    Base64,
    Decimal,
}

/// <summary>バイト列の文字列表現(Hex / Base64 など)との相互変換。</summary>
public static class ByteFormatter
{
    public static IReadOnlyList<KeyValuePair<ByteFormat, string>> OutputFormats { get; } =
    [
        new(ByteFormat.HexSpaced, "Hex (空白区切り)  E3 81 82"),
        new(ByteFormat.HexCompact, "Hex (連続)  E38182"),
        new(ByteFormat.EscapeX, "エスケープ  \\xE3\\x81\\x82"),
        new(ByteFormat.UrlEncoded, "URLエンコード  %E3%81%82"),
        new(ByteFormat.Base64, "Base64"),
        new(ByteFormat.Decimal, "10進数  227 129 130"),
    ];

    public static IReadOnlyList<KeyValuePair<ByteFormat, string>> InputFormats { get; } =
    [
        new(ByteFormat.HexSpaced, "Hex (0x, \\x, %, 空白, カンマ 混在可)"),
        new(ByteFormat.Base64, "Base64"),
        new(ByteFormat.Decimal, "10進数 (空白/カンマ区切り)"),
    ];

    public static string Format(byte[] bytes, ByteFormat format)
    {
        switch (format)
        {
            case ByteFormat.HexSpaced:
                return Join(bytes, b => $"{b:X2} ").TrimEnd();
            case ByteFormat.HexCompact:
                return Convert.ToHexString(bytes);
            case ByteFormat.EscapeX:
                return Join(bytes, b => $"\\x{b:X2}");
            case ByteFormat.UrlEncoded:
                return Join(bytes, b => $"%{b:X2}");
            case ByteFormat.Base64:
                return Convert.ToBase64String(bytes);
            case ByteFormat.Decimal:
                return string.Join(" ", bytes.Select(b => b.ToString(CultureInfo.InvariantCulture)));
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    public static byte[] Parse(string input, ByteFormat format)
    {
        switch (format)
        {
            case ByteFormat.Base64:
                return Convert.FromBase64String(new string(input.Where(c => !char.IsWhiteSpace(c)).ToArray()));

            case ByteFormat.Decimal:
            {
                var parts = input.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                var result = new byte[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                {
                    if (!byte.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out result[i]))
                        throw new FormatException($"\"{parts[i]}\" は 0〜255 の数値ではありません。");
                }
                return result;
            }

            default:
                return ParseHex(input);
        }
    }

    /// <summary>"0x", "\x", "%", 空白, カンマ, "-" などの区切りを無視して16進数を読む。</summary>
    private static byte[] ParseHex(string input)
    {
        string s = input.Replace("0x", " ", StringComparison.OrdinalIgnoreCase)
                        .Replace("\\x", " ", StringComparison.OrdinalIgnoreCase);

        var digits = new StringBuilder();
        foreach (char c in s)
        {
            if (Uri.IsHexDigit(c)) digits.Append(c);
            else if (char.IsWhiteSpace(c) || c is ',' or '%' or '-' or ':' or ';') continue;
            else throw new FormatException($"16進数として読めない文字 '{c}' が含まれています。");
        }

        if (digits.Length % 2 != 0)
            throw new FormatException("16進数の桁数が奇数です。1バイトは2桁で入力してください。");

        return Convert.FromHexString(digits.ToString());
    }

    private static string Join(byte[] bytes, Func<byte, string> selector)
    {
        var sb = new StringBuilder(bytes.Length * 4);
        foreach (var b in bytes) sb.Append(selector(b));
        return sb.ToString();
    }

    /// <summary>各文字の Unicode コードポイント一覧 (U+3042 など)。</summary>
    public static string CodePoints(string text)
    {
        var sb = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append("U+").Append(rune.Value.ToString("X4"));
        }
        return sb.ToString();
    }
}
