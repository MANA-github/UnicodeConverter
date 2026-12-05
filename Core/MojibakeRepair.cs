using System.Text;

namespace UnicordConverter.Core;

public sealed record MojibakeCandidate(string WrongEncoding, string CorrectEncoding, string Result, double Score);

/// <summary>
/// 文字化けした文字列を「誤って読んだ文字コードでバイト列に戻し、正しい文字コードで読み直す」ことで復元する。
/// </summary>
public static class MojibakeRepair
{
    public static IReadOnlyList<MojibakeCandidate> FindCandidates(string garbled)
    {
        var results = new List<MojibakeCandidate>();
        if (string.IsNullOrEmpty(garbled)) return results;

        var candidates = EncodingCatalog.MojibakeCandidates;
        foreach (var wrong in candidates)
        {
            byte[] bytes;
            try
            {
                bytes = wrong.Create(encoderFallback: EncoderFallback.ExceptionFallback).GetBytes(garbled);
            }
            catch (EncoderFallbackException)
            {
                continue; // この文字コードで読まれた文字列ではない
            }

            foreach (var correct in candidates)
            {
                if (correct.CodePage == wrong.CodePage) continue;

                string restored;
                try
                {
                    restored = correct.Create(decoderFallback: DecoderFallback.ExceptionFallback).GetString(bytes);
                }
                catch (DecoderFallbackException)
                {
                    continue;
                }

                if (restored == garbled) continue;

                double score = EncodingDetector.JapaneseScore(restored) / Math.Max(1, restored.Length);
                results.Add(new MojibakeCandidate(wrong.DisplayName, correct.DisplayName, restored, score));
            }
        }

        return results.OrderByDescending(r => r.Score).ToList();
    }
}
