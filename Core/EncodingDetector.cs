using System.Text;

namespace UnicordConverter.Core;

public sealed record DetectionResult(EncodingOption? Encoding, string Note, bool IsBinary = false);

/// <summary>
/// バイト列から文字コードを推定する。
/// BOM → ISO-2022-JP → ASCII → BOMなしUTF-16 → UTF-8 → Shift_JIS / EUC-JP の順に判定する。
/// </summary>
public static class EncodingDetector
{
    private const int SampleSize = 256 * 1024;

    public static DetectionResult Detect(byte[] bytes)
    {
        if (bytes.Length == 0)
            return new(EncodingCatalog.Utf8, "空ファイル");

        // 1. BOM (UTF-32 LE は UTF-16 LE と先頭が同じなので先に見る)
        if (TextConverter.StartsWith(bytes, EncodingCatalog.Utf8Bom.BomBytes)) return new(EncodingCatalog.Utf8Bom, "BOM");
        if (TextConverter.StartsWith(bytes, EncodingCatalog.Utf32LeBom.BomBytes)) return new(EncodingCatalog.Utf32LeBom, "BOM");
        if (TextConverter.StartsWith(bytes, EncodingCatalog.Utf32BeBom.BomBytes)) return new(EncodingCatalog.Utf32BeBom, "BOM");
        if (TextConverter.StartsWith(bytes, EncodingCatalog.Utf16LeBom.BomBytes)) return new(EncodingCatalog.Utf16LeBom, "BOM");
        if (TextConverter.StartsWith(bytes, EncodingCatalog.Utf16BeBom.BomBytes)) return new(EncodingCatalog.Utf16BeBom, "BOM");

        var sample = bytes.Length > SampleSize ? bytes.AsSpan(0, SampleSize) : bytes.AsSpan();

        bool hasHighByte = false, hasEsc = false;
        int zeroCount = 0;
        foreach (byte b in sample)
        {
            if (b >= 0x80) hasHighByte = true;
            else if (b == 0x1B) hasEsc = true;
            else if (b == 0x00) zeroCount++;
        }

        // 2. BOMなし UTF-16 / UTF-32 (0x00 を含むテキスト)。
        //    実際に読んでみて、普通の文字がほとんどを占めるものを採用する。
        if (zeroCount > 0)
        {
            EncodingOption[] wide =
            [
                EncodingCatalog.Utf32Le, EncodingCatalog.Utf32Be,
                EncodingCatalog.Utf16Le, EncodingCatalog.Utf16Be,
            ];
            EncodingOption? bestWide = null;
            double bestRatio = 0, bestWideScore = 0;
            foreach (var candidate in wide)
            {
                int unit = candidate.CodePage is 12000 or 12001 ? 4 : 2;
                int length = sample.Length - sample.Length % unit;
                if (length == 0) continue;
                var (ratio, asciiRatio) = PlausibleRatio(candidate, sample[..length]);
                // エンディアンを逆に読むと ASCII が CJK 文字に化けるため、ASCII が多い方を少し優遇する
                double score = ratio + asciiRatio * 0.02;
                if (score > bestWideScore + 0.0001) // 同点なら先 (UTF-32 → UTF-16, LE → BE) を優先
                {
                    bestWideScore = score;
                    bestRatio = ratio;
                    bestWide = candidate;
                }
            }

            if (bestWide is not null && bestRatio >= 0.95)
                return new(bestWide, "推定 (BOMなし)");
            return new(null, "バイナリの可能性", IsBinary: true);
        }

        // 3. ISO-2022-JP (7bit + エスケープシーケンス)
        if (!hasHighByte && hasEsc && ContainsIso2022Escape(sample))
            return new(EncodingCatalog.Iso2022Jp, "エスケープシーケンス");

        // 4. ASCII のみ
        if (!hasHighByte)
            return new(EncodingCatalog.Utf8, "ASCII のみ (UTF-8 として扱う)");

        // 5. UTF-8 として正しいか (サンプルの末尾で文字が切れている可能性は許容)
        if (IsValidUtf8(sample, isTruncated: sample.Length < bytes.Length))
            return new(EncodingCatalog.Utf8, "UTF-8 として妥当");

        // 6. Shift_JIS と EUC-JP を比較
        var candidates = new[] { EncodingCatalog.ShiftJis, EncodingCatalog.EucJp };
        EncodingOption? best = null;
        double bestScore = double.MinValue;
        foreach (var candidate in candidates)
        {
            var decoded = candidate.Create(decoderFallback: new DecoderReplacementFallback("�"))
                                   .GetString(sample);
            double score = JapaneseScore(decoded);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return new(best ?? EncodingCatalog.ShiftJis, "推定 (日本語らしさ)");
    }

    /// <summary>厳密に読めた場合に、文字・数字・記号・空白・CJK など「普通の文字」が占める割合。</summary>
    private static (double Plausible, double Ascii) PlausibleRatio(EncodingOption encoding, ReadOnlySpan<byte> bytes)
    {
        string text;
        try
        {
            text = encoding.Create(decoderFallback: DecoderFallback.ExceptionFallback).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return (0, 0);
        }

        if (text.Length == 0) return (0, 0);
        int good = 0, ascii = 0, total = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            total++;
            int v = rune.Value;
            if (v is >= 0x20 and < 0x7F) ascii++;
            bool plausible =
                v is '\r' or '\n' or '\t' ||
                (v >= 0x20 && v < 0x7F) ||                 // ASCII 印字可能
                (v >= 0xA0 && v < 0x2000) ||               // ラテン拡張・ギリシャ・キリルなど
                (v >= 0x2000 && v < 0x2C00) ||             // 記号類
                (v >= 0x3000 && v < 0xA000) ||             // CJK・かな
                (v >= 0xAC00 && v < 0xD7B0) ||             // ハングル
                (v >= 0xFF00 && v < 0xFFF0) ||             // 全角/半角形
                (v >= 0x1F000 && v < 0x1FB00);             // 絵文字
            if (plausible) good++;
        }
        return ((double)good / total, (double)ascii / total);
    }

    private static bool ContainsIso2022Escape(ReadOnlySpan<byte> s)
    {
        for (int i = 0; i + 2 < s.Length; i++)
        {
            if (s[i] != 0x1B) continue;
            // ESC $ @ / ESC $ B / ESC ( B / ESC ( J / ESC ( I
            if (s[i + 1] == (byte)'$' && (s[i + 2] == (byte)'@' || s[i + 2] == (byte)'B')) return true;
            if (s[i + 1] == (byte)'(' && (s[i + 2] == (byte)'B' || s[i + 2] == (byte)'J' || s[i + 2] == (byte)'I')) return true;
        }
        return false;
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> s, bool isTruncated)
    {
        int i = 0;
        while (i < s.Length)
        {
            byte b = s[i];
            int need;
            if (b < 0x80) { i++; continue; }
            else if (b >= 0xC2 && b <= 0xDF) need = 1;
            else if (b >= 0xE0 && b <= 0xEF) need = 2;
            else if (b >= 0xF0 && b <= 0xF4) need = 3;
            else return false;

            for (int k = 1; k <= need; k++)
            {
                // サンプルの末尾で文字が途切れた場合は、続きがあるなら妥当とみなす
                if (i + k >= s.Length) return isTruncated;
                if ((s[i + k] & 0xC0) != 0x80) return false;
            }

            // 冗長表現・サロゲート・範囲外を除外
            if (b == 0xE0 && s[i + 1] < 0xA0) return false;
            if (b == 0xED && s[i + 1] > 0x9F) return false;
            if (b == 0xF0 && s[i + 1] < 0x90) return false;
            if (b == 0xF4 && s[i + 1] > 0x8F) return false;

            i += need + 1;
        }
        return true;
    }

    /// <summary>
    /// 日本語テキストとしての自然さ。ひらがな・カタカナ・漢字・全角記号は加点、
    /// 半角カナ・外字・置換文字・制御文字は減点する。
    /// </summary>
    public static double JapaneseScore(string text)
    {
        double score = 0;
        foreach (char c in text)
        {
            if (c is >= '぀' and <= 'ゟ') score += 2;       // ひらがな
            else if (c is >= '゠' and <= 'ヿ') score += 2;  // カタカナ
            else if (c is >= '一' and <= '鿿') score += 1;  // 漢字
            else if (c is >= '　' and <= '〿') score += 1;  // 全角記号
            else if (c is >= '！' and <= '～') score += 0.5; // 全角英数
            else if (c is >= '｡' and <= 'ﾟ') score -= 1;  // 半角カナ
            else if (c == '�') score -= 5;                     // 不正バイト
            else if (c is >= '' and <= '') score -= 3;  // 外字
            else if (char.IsControl(c) && c is not ('\r' or '\n' or '\t')) score -= 3;
        }
        return score;
    }
}
