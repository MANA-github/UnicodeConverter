using System.Text;

namespace UnicordConverter.Core;

/// <summary>アプリで扱える文字コードの一覧。</summary>
public static class EncodingCatalog
{
    static EncodingCatalog()
    {
        // .NET (Core) では Shift_JIS / EUC-JP などを使うのにプロバイダ登録が必要
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        Utf8 = new("UTF-8", 65001, false);
        Utf8Bom = new("UTF-8 (BOM付き)", 65001, true);
        Utf16LeBom = new("UTF-16 LE (BOM付き)", 1200, true);
        Utf16Le = new("UTF-16 LE (BOMなし)", 1200, false);
        Utf16BeBom = new("UTF-16 BE (BOM付き)", 1201, true);
        Utf16Be = new("UTF-16 BE (BOMなし)", 1201, false);
        Utf32LeBom = new("UTF-32 LE (BOM付き)", 12000, true);
        Utf32Le = new("UTF-32 LE (BOMなし)", 12000, false);
        Utf32BeBom = new("UTF-32 BE (BOM付き)", 12001, true);
        Utf32Be = new("UTF-32 BE (BOMなし)", 12001, false);
        ShiftJis = new("Shift_JIS (CP932)", 932, false);
        EucJp = new("EUC-JP", 51932, false);
        // 50221: 半角カナを ESC ( I で出力する ISO-2022-JP (50220 だと全角に変換されてしまう)
        Iso2022Jp = new("ISO-2022-JP (JIS)", 50221, false);
        Ascii = new("ASCII", 20127, false);
        Latin1 = new("ISO-8859-1 (Latin-1)", 28591, false);
        Windows1252 = new("Windows-1252 (西欧)", 1252, false);

        All =
        [
            Utf8, Utf8Bom,
            Utf16LeBom, Utf16Le, Utf16BeBom, Utf16Be,
            Utf32LeBom, Utf32Le, Utf32BeBom, Utf32Be,
            ShiftJis, EucJp, Iso2022Jp,
            Ascii, Latin1, Windows1252,
            new("GBK (簡体字中国語 CP936)", 936, false),
            new("Big5 (繁体字中国語 CP950)", 950, false),
            new("韓国語 (CP949)", 949, false),
        ];
    }

    public static EncodingOption Utf8 { get; }
    public static EncodingOption Utf8Bom { get; }
    public static EncodingOption Utf16LeBom { get; }
    public static EncodingOption Utf16Le { get; }
    public static EncodingOption Utf16BeBom { get; }
    public static EncodingOption Utf16Be { get; }
    public static EncodingOption Utf32LeBom { get; }
    public static EncodingOption Utf32Le { get; }
    public static EncodingOption Utf32BeBom { get; }
    public static EncodingOption Utf32Be { get; }
    public static EncodingOption ShiftJis { get; }
    public static EncodingOption EucJp { get; }
    public static EncodingOption Iso2022Jp { get; }
    public static EncodingOption Ascii { get; }
    public static EncodingOption Latin1 { get; }
    public static EncodingOption Windows1252 { get; }

    public static IReadOnlyList<EncodingOption> All { get; }

    /// <summary>文字化け修復で総当たりする候補。</summary>
    public static IReadOnlyList<EncodingOption> MojibakeCandidates =>
        [Utf8, ShiftJis, EucJp, Windows1252, Latin1];
}
