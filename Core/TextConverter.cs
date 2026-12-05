using System.Text;

namespace UnicordConverter.Core;

public enum LineEnding
{
    Keep,
    CrLf,
    Lf,
    Cr,
}

public sealed record DecodeResult(string Text, bool HadInvalidBytes);

public sealed record EncodeResult(byte[] Bytes, int UnencodableCount, IReadOnlyList<string> UnencodableChars);

/// <summary>バイト列 ⇔ 文字列の変換処理。</summary>
public static class TextConverter
{
    public const string Replacement = "?";

    /// <summary>
    /// バイト列を文字列へ。先頭にその文字コードのBOMがあれば取り除く。
    /// 不正なバイト列は U+FFFD に置き換え、その旨を結果に含める。
    /// </summary>
    public static DecodeResult Decode(byte[] bytes, EncodingOption encoding)
    {
        int offset = StartsWith(bytes, encoding.BomBytes) ? encoding.BomBytes.Length : 0;

        try
        {
            var strict = encoding.Create(decoderFallback: DecoderFallback.ExceptionFallback);
            return new DecodeResult(strict.GetString(bytes, offset, bytes.Length - offset), false);
        }
        catch (DecoderFallbackException)
        {
            var lenient = encoding.Create(decoderFallback: new DecoderReplacementFallback("�"));
            return new DecodeResult(lenient.GetString(bytes, offset, bytes.Length - offset), true);
        }
    }

    /// <summary>
    /// 文字列をバイト列へ。WithBom ならBOMを先頭に付ける。
    /// 変換先で表現できない文字は "?" に置き換え、その数と文字を結果に含める。
    /// </summary>
    public static EncodeResult Encode(string text, EncodingOption encoding)
    {
        var fallback = new CountingEncoderFallback(Replacement);
        var enc = encoding.Create(encoderFallback: fallback);
        byte[] body = enc.GetBytes(text);

        byte[] result;
        if (encoding.WithBom && encoding.BomBytes.Length > 0)
        {
            result = new byte[encoding.BomBytes.Length + body.Length];
            encoding.BomBytes.CopyTo(result, 0);
            body.CopyTo(result, encoding.BomBytes.Length);
        }
        else
        {
            result = body;
        }

        return new EncodeResult(result, fallback.Count, fallback.Characters);
    }

    public static string NormalizeLineEndings(string text, LineEnding lineEnding)
    {
        if (lineEnding == LineEnding.Keep) return text;

        string unified = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return lineEnding switch
        {
            LineEnding.CrLf => unified.Replace("\n", "\r\n"),
            LineEnding.Cr => unified.Replace('\n', '\r'),
            _ => unified,
        };
    }

    /// <summary>テキスト中で使われている改行コードを判定する(表示用)。</summary>
    public static string DescribeLineEndings(string text)
    {
        int crlf = 0, lf = 0, cr = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
                else cr++;
            }
            else if (text[i] == '\n')
            {
                lf++;
            }
        }

        var kinds = new List<string>();
        if (crlf > 0) kinds.Add("CRLF");
        if (lf > 0) kinds.Add("LF");
        if (cr > 0) kinds.Add("CR");
        return kinds.Count switch
        {
            0 => "改行なし",
            1 => kinds[0],
            _ => "混在 (" + string.Join("/", kinds) + ")",
        };
    }

    public static bool StartsWith(byte[] bytes, byte[] prefix)
    {
        if (prefix.Length == 0 || bytes.Length < prefix.Length) return false;
        for (int i = 0; i < prefix.Length; i++)
            if (bytes[i] != prefix[i]) return false;
        return true;
    }

    /// <summary>
    /// 置換しつつ、変換できなかった文字を数えるフォールバック。
    /// Encoding.GetBytes は内部で GetByteCount と GetBytes の2回フォールバックを呼ぶことがあるため、
    /// 位置で重複を除いて数える。
    /// </summary>
    private sealed class CountingEncoderFallback : EncoderFallback
    {
        private readonly string _replacement;
        private readonly HashSet<int> _indexes = [];
        private readonly List<string> _chars = [];
        private readonly HashSet<string> _charSet = [];

        public CountingEncoderFallback(string replacement) => _replacement = replacement;

        public int Count => _indexes.Count;
        public IReadOnlyList<string> Characters => _chars;
        public string ReplacementText => _replacement;
        public override int MaxCharCount => _replacement.Length;

        public override EncoderFallbackBuffer CreateFallbackBuffer() => new Buffer(this);

        private void Record(string ch, int index)
        {
            _indexes.Add(index);
            if (_charSet.Add(ch)) _chars.Add(ch);
        }

        private sealed class Buffer : EncoderFallbackBuffer
        {
            private readonly CountingEncoderFallback _owner;
            private int _pos;
            private bool _active;

            public Buffer(CountingEncoderFallback owner) => _owner = owner;

            public override bool Fallback(char charUnknown, int index)
            {
                _owner.Record(charUnknown.ToString(), index);
                _active = true;
                _pos = 0;
                return true;
            }

            public override bool Fallback(char charUnknownHigh, char charUnknownLow, int index)
            {
                _owner.Record(new string([charUnknownHigh, charUnknownLow]), index);
                _active = true;
                _pos = 0;
                return true;
            }

            public override char GetNextChar()
            {
                if (!_active || _pos >= _owner.ReplacementText.Length) return '\0';
                return _owner.ReplacementText[_pos++];
            }

            public override bool MovePrevious()
            {
                if (_pos == 0) return false;
                _pos--;
                return true;
            }

            public override int Remaining => _active ? _owner.ReplacementText.Length - _pos : 0;

            public override void Reset()
            {
                _active = false;
                _pos = 0;
            }
        }
    }
}
