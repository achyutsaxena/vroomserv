using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Vroomserv.Server.Web;

namespace Vroomserv.Server.Branding;

/// <summary>Checks a picture by its content. An SVG is refused, never cleaned.</summary>
public static partial class PictureCheck
{
    private const string Svg = "http://www.w3.org/2000/svg";
    private const string Xhtml = "http://www.w3.org/1999/xhtml";
    private const string Script = "This SVG has a script in it, so it was not used. Choose another file.";
    private const string Link = "This SVG links to something outside the file, so it was not used. Choose another file.";
    private const string Page = "This SVG has a web page or media inside it, so it was not used. Choose another file.";
    private const string Entities = "This SVG declares its own entities, so it was not used. Choose another file.";
    private const string Damaged = "This SVG file is damaged or not saved as UTF-8, so it was not used. Choose another file.";

    private static readonly HashSet<string> Scripting = new(["script", "handler", "listener"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Embedding =
        new(["foreignObject", "iframe", "embed", "object", "audio", "video"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Animating = new(["animate", "set", "animateMotion", "animateTransform"]);

    public static int MaxBytes(string part) => (part == "background" ? 5 : 1) * 1024 * 1024;

    /// <summary>The file extension that fits the content. Throws when the picture cannot be used for this part.</summary>
    public static string Check(string part, byte[] bytes)
    {
        var label = part == "background" ? "sign-in background" : part == "icon" ? "tab icon" : "logo";
        if (bytes.Length > MaxBytes(part))
            throw Refuse(part, $"The {label} can be {MaxBytes(part) / (1024 * 1024)} MB at most.");
        var type = TypeOf(bytes);
        var allowed = part switch
        {
            "background" => type is ".png" or ".jpg" or ".webp",
            "icon" => type is ".png" or ".svg",
            _ => type is not null,
        };
        if (!allowed)
            throw Refuse(part, $"The {label} must be a " + part switch
            {
                "background" => "PNG, JPEG or WebP picture.",
                "icon" => "PNG or SVG picture.",
                _ => "PNG, JPEG, WebP or SVG picture.",
            });
        if (type == ".svg" && SvgProblem(bytes) is { } problem) throw Refuse(part, problem);
        return type!;
    }

    public static string ContentType(string extension) => extension switch
    {
        ".png" => "image/png",
        ".jpg" => "image/jpeg",
        ".webp" => "image/webp",
        _ => "image/svg+xml",
    };

    private static ApiException Refuse(string part, string message) => new(400, message, part);

    private static string? TypeOf(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return ".png";
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ".jpg";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8)) return ".webp";
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        return bytes.TrimStart(" \t\r\n"u8).StartsWith("<"u8) ? ".svg" : null;
    }

    private static string? SvgProblem(byte[] bytes)
    {
        try
        {
            var text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse, // Illustrator writes a DOCTYPE
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
            });
            var style = new StringBuilder();
            var styleDepth = -1;
            var root = true;
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.XmlDeclaration:
                        // A browser reads the file in the encoding it names.
                        if (reader.GetAttribute("encoding") is { } encoding &&
                            !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase) &&
                            !encoding.Equals("us-ascii", StringComparison.OrdinalIgnoreCase))
                            return Damaged;
                        break;
                    case XmlNodeType.DocumentType:
                        if (!string.IsNullOrWhiteSpace(reader.Value)) return Entities; // an internal subset
                        break;
                    case XmlNodeType.ProcessingInstruction:
                        if (reader.Name.Equals("xml-stylesheet", StringComparison.OrdinalIgnoreCase)) return Link;
                        break;
                    case XmlNodeType.Element:
                        if (root && (reader.LocalName != "svg" || reader.NamespaceURI != Svg)) return Damaged;
                        root = false;
                        if (Scripting.Contains(reader.LocalName)) return Script;
                        if (Embedding.Contains(reader.LocalName) || reader.NamespaceURI == Xhtml) return Page;
                        if (styleDepth < 0 && !reader.IsEmptyElement &&
                            reader.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase))
                            styleDepth = reader.Depth;
                        if (AttributeProblem(reader) is { } problem) return problem;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (styleDepth >= 0) style.Append(reader.Value);
                        break;
                    case XmlNodeType.EndElement:
                        if (reader.Depth != styleDepth) break;
                        if (CssProblem(style.ToString(), true) is { } css) return css;
                        style.Clear();
                        styleDepth = -1;
                        break;
                }
            }
            return root ? Damaged : null;
        }
        catch (Exception e) when (e is XmlException or DecoderFallbackException)
        {
            return Damaged;
        }
    }

    private static string? AttributeProblem(XmlReader reader)
    {
        var animates = Animating.Contains(reader.LocalName);
        while (reader.MoveToNextAttribute())
        {
            if (reader.Prefix == "xmlns" || reader.Name == "xmlns") continue;
            var name = reader.LocalName.ToLowerInvariant();
            var value = reader.Value.Trim();
            if (name.StartsWith("on")) return Script;
            if (name is "href" or "src" && value.Length > 0 && !value.StartsWith('#') && !DataPicture().IsMatch(value))
                return Link;
            if (name == "base" && reader.Prefix == "xml") return Link;
            if (animates && name == "attributename")
            {
                var target = value.ToLowerInvariant();
                if (target.StartsWith("on")) return Script;
                if (target.Split(':')[^1] == "href") return Link;
            }
            // Only the drawing's own attributes are read as CSS; editors keep Windows paths in theirs.
            var css = reader.NamespaceURI.Length == 0 && !name.StartsWith("data-");
            if (CssProblem(value, css) is { } problem) return problem;
        }
        reader.MoveToElement();
        return null;
    }

    private static string? CssProblem(string value, bool isCss)
    {
        if (value.Contains("javascript:", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("expression(", StringComparison.OrdinalIgnoreCase)) return Script;
        if (isCss && value.Contains('\\') || value.Contains("@import", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("image-set(", StringComparison.OrdinalIgnoreCase)) return Link;
        return OutsideUrl().IsMatch(value) ? Link : null;
    }

    [GeneratedRegex(@"^data:image/(png|jpeg|webp|gif)[;,]", RegexOptions.IgnoreCase)]
    private static partial Regex DataPicture();

    /// <summary>A url(...) that is neither a part of this file nor an embedded picture.</summary>
    [GeneratedRegex(@"url\((?!\s*[""']?\s*(#|data:image/(png|jpeg|webp|gif)[;,]))", RegexOptions.IgnoreCase)]
    private static partial Regex OutsideUrl();
}
