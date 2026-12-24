using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vroomserv.Helper.Core;

/// <summary>Reads the game's hand-written JSON: raw line breaks in strings, mixed encodings, stray commas.</summary>
public static class LenientJson
{
    private static readonly Encoding Utf8OrAnsi;

    static LenientJson()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Utf8OrAnsi = Encoding.GetEncoding(65001, EncoderFallback.ReplacementFallback, new AnsiFallback());
    }

    /// <summary>UTF-8, or whatever the byte order mark says. Bytes that are not UTF-8 are read as Windows-1252.</summary>
    public static string ReadText(string path)
    {
        using var reader = new StreamReader(ContentFiles.OpenRead(path), Utf8OrAnsi, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>The parsed document, or null when it is beyond repair.</summary>
    public static JsonElement? Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(EscapeControlCharacters(text), new JsonDocumentOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The named top level values of a JSON object file, as text. Never throws for bad content.</summary>
    public static Dictionary<string, string> ReadFields(string path, params string[] names)
    {
        var result = new Dictionary<string, string>();
        var text = ReadText(path);
        var root = Parse(text);
        foreach (var name in names)
        {
            string? value = null;
            if (root is { ValueKind: JsonValueKind.Object } json)
            {
                if (json.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    value = p.ToString();
            }
            else
            {
                // Broken beyond the parser: pick the value out by hand.
                var match = Regex.Match(text, $"\"{name}\"\\s*:\\s*(?:\"(?<s>(?:\\\\.|[^\"\\\\\r\n])*)\"|(?<n>[0-9.]+))");
                if (match.Success) value = match.Groups["s"].Success ? Unescape(match.Groups["s"].Value) : match.Groups["n"].Value;
            }
            value = value is null ? null : Regex.Replace(value, "\\s+", " ").Trim();
            if (!string.IsNullOrEmpty(value)) result[name] = value;
        }
        return result;
    }

    private static string Unescape(string value) =>
        Parse($"[\"{value}\"]") is { } array ? array[0].GetString()! : value;

    private static string EscapeControlCharacters(string text)
    {
        var result = new StringBuilder(text.Length);
        bool inString = false, escaped = false;
        foreach (var c in text)
        {
            if (inString && c < ' ')
            {
                if (escaped) result.Length--; // a backslash before a raw line break
                result.Append($"\\u{(int)c:x4}");
                escaped = false;
                continue;
            }
            result.Append(c);
            if (escaped) escaped = false;
            else if (inString && c == '\\') escaped = true;
            else if (c == '"') inString = !inString;
        }
        return result.ToString();
    }

    private sealed class AnsiFallback : DecoderFallback
    {
        public override int MaxCharCount => 4;
        public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer();

        private sealed class Buffer : DecoderFallbackBuffer
        {
            private string _chars = "";
            private int _position;

            public override int Remaining => _chars.Length - _position;

            public override bool Fallback(byte[] bytesUnknown, int index)
            {
                _chars = Encoding.GetEncoding(1252).GetString(bytesUnknown);
                _position = 0;
                return true;
            }

            public override char GetNextChar() => _position < _chars.Length ? _chars[_position++] : '\0';

            public override bool MovePrevious()
            {
                if (_position == 0) return false;
                _position--;
                return true;
            }
        }
    }
}
