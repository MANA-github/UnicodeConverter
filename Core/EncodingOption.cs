using System.Text;

namespace UnicordConverter.Core;

/// <summary>
/// 文字コード1種類(BOMの有無を含む)を表す。
/// BOMの出力/除去は Encoding 任せにせず、このクラスで明示的に扱う。
/// </summary>
public sealed class EncodingOption
{
    public string DisplayName { get; }
    public int CodePage { get; }
    public bool WithBom { get; }

    public EncodingOption(string displayName, int codePage, bool withBom)
    {
        DisplayName = displayName;
        CodePage = codePage;
        WithBom = withBom;
    }

    /// <summary>この文字コード系列のBOM(BOMを書かない設定でも、読み込み時の除去に使う)。</summary>
    public byte[] BomBytes => CodePage switch
    {
        65001 => [0xEF, 0xBB, 0xBF],
        1200 => [0xFF, 0xFE],
        1201 => [0xFE, 0xFF],
        12000 => [0xFF, 0xFE, 0x00, 0x00],
        12001 => [0x00, 0x00, 0xFE, 0xFF],
        _ => [],
    };

    /// <summary>
    /// BOMを出さない Encoding を生成する。fallback を指定すると、そのフォールバックを持つ複製を返す。
    /// </summary>
    public Encoding Create(EncoderFallback? encoderFallback = null, DecoderFallback? decoderFallback = null)
    {
        Encoding baseEncoding = CodePage switch
        {
            65001 => new UTF8Encoding(false),
            1200 => new UnicodeEncoding(false, false),
            1201 => new UnicodeEncoding(true, false),
            12000 => new UTF32Encoding(false, false),
            12001 => new UTF32Encoding(true, false),
            _ => Encoding.GetEncoding(CodePage),
        };

        if (encoderFallback is null && decoderFallback is null)
            return baseEncoding;

        var clone = (Encoding)baseEncoding.Clone();
        if (encoderFallback is not null) clone.EncoderFallback = encoderFallback;
        if (decoderFallback is not null) clone.DecoderFallback = decoderFallback;
        return clone;
    }

    public override string ToString() => DisplayName;
}
