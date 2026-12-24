using System.Globalization;
using System.Text;

namespace Vroomserv.Server.Events;

/// <summary>An ini file that keeps the order of sections and keys, including ones the app does not know.</summary>
public class IniFile
{
    public class Section(string name)
    {
        public string Name { get; set; } = name;
        private readonly List<(string? Key, string Value)> _lines = []; // Key is null for comments

        public string? Get(string key) => Index(key) is var i && i >= 0 ? _lines[i].Value : null;

        public bool Has(string key) => Index(key) >= 0;

        public Section Set(string key, object value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (text.Any(char.IsControl) || key.Any(char.IsControl))
                throw new ArgumentException($"A line break is not allowed in {key}.");
            var i = Index(key);
            if (i >= 0) _lines[i] = (_lines[i].Key, text);
            else _lines.Add((key, text));
            return this;
        }

        public void Remove(string key) => _lines.RemoveAll(l => Same(l.Key, key));

        internal void AddRaw(string? key, string value) => _lines.Add((key, value));

        public void Write(StringBuilder text)
        {
            text.Append('[').Append(Name).Append("]\r\n");
            foreach (var (key, value) in _lines)
                text.Append(key is null ? value : key + "=" + value).Append("\r\n");
        }

        private int Index(string key) => _lines.FindIndex(l => Same(l.Key, key));
        private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public List<Section> Sections { get; } = [];

    public static IniFile Parse(string text)
    {
        var ini = new IniFile();
        Section? section = null;
        foreach (var raw in text.TrimStart('\uFEFF').Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
                ini.Sections.Add(section = new Section(trimmed[1..^1]));
            else if (section is null || trimmed.Length == 0)
                continue;
            else if (trimmed.StartsWith(';') || line.IndexOf('=') < 0)
                section.AddRaw(null, line);
            else
                section.AddRaw(line[..line.IndexOf('=')].Trim(), line[(line.IndexOf('=') + 1)..]);
        }
        return ini;
    }

    public Section? Find(string name) =>
        Sections.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The section with this name, added at the end if there is none.</summary>
    public Section this[string name]
    {
        get
        {
            var section = Find(name);
            if (section is null) Sections.Add(section = new Section(name));
            return section;
        }
    }

    public void Remove(string name) =>
        Sections.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    public override string ToString()
    {
        var text = new StringBuilder();
        foreach (var section in Sections)
        {
            section.Write(text);
            text.Append("\r\n");
        }
        return text.ToString();
    }

    public void Save(string path) => File.WriteAllText(path, ToString(), new UTF8Encoding(false));
}
