using System.Text;

namespace NarcoNet.Utilities.Settings;

/// <summary>A setting in a file of BepInEx, with what the file says about it.</summary>
/// <param name="Section">Empty for settings before the first section.</param>
/// <param name="Key">The name of the setting.</param>
/// <param name="Value">The current serialized value.</param>
/// <param name="Description">The description comment lines above the setting.</param>
/// <param name="Type">The name of its .NET type, or empty.</param>
/// <param name="Default">The declared default value, or null.</param>
/// <param name="Choices">Acceptable discrete values, or empty.</param>
/// <param name="Several">Whether more than one of the choices can be set.</param>
/// <param name="Min">Lower bound of an acceptable range, or null.</param>
/// <param name="Max">Upper bound of an acceptable range, or null.</param>
public sealed record CfgEntry(string Section, string Key, string Value, string Description, string Type,
    string? Default, IReadOnlyList<string> Choices, bool Several, string? Min, string? Max);

/// <summary>
/// The settings file of a client mod, read as BepInEx reads it. A change leaves everything but its own line as it is.
/// Also used by SPT Server Manager, which has its own copy.
/// </summary>
public sealed class CfgText
{
    private const string TypeMark = "# Setting type:";
    private const string DefaultMark = "# Default value:";
    private const string ChoicesMark = "# Acceptable values:";
    private const string RangeMark = "# Acceptable value range: From ";
    private const string SeveralMark = "# Multiple values can be set";

    /// <summary>Whether BepInEx takes this as the name of a section or setting. It fails on a file with any other.</summary>
    public static bool IsName(string name) => name == name.Trim() && name.IndexOfAny(['=', '\n', '\t', '\\', '"', '\'', '[', ']']) < 0;

    private readonly record struct Line(string Text, string End);

    private readonly List<Line> _lines;
    private readonly List<CfgEntry> _entries = [];
    private readonly Dictionary<(string Section, string Key), int> _lineOf = [];
    private readonly Dictionary<string, int> _lastLineOf = new() { [""] = -1 }; // Of each section, without empty lines.

    public CfgText(string text)
    {
        _lines = Split(text);
        Read();
    }

    /// <summary>In the order of the file. Of a setting that is there twice only the last counts.</summary>
    public IReadOnlyList<CfgEntry> Entries => _entries;

    /// <summary>The text with this value. A setting that is missing is added at the end of its section.</summary>
    public string With(string section, string key, string value)
    {
        if ((section + key + value).AsSpan().ContainsAny('\r', '\n')) throw new ArgumentException("A setting is one line.");
        value = value.Trim();
        var lines = _lines.ToList();
        if (_lineOf.TryGetValue((section, key), out var at))
        {
            var (text, end) = lines[at];
            var old = text[(text.IndexOf('=') + 1)..];
            if (old.Trim() == value) return Join(lines);
            var space = old[..^old.TrimStart().Length];
            lines[at] = new(text[..^old.Length] + space + value, end);
            return Join(lines);
        }

        var lineEnd = _lines.Any(line => line.End == "\r\n") ? "\r\n" : "\n";
        var added = new Line($"{key} = {value}", lineEnd);
        if (_lastLineOf.TryGetValue(section, out var last)) lines.Insert(last + 1, added);
        else
        {
            if (lines.Count > 0) lines.Add(new("", lineEnd));
            lines.AddRange([new($"[{section}]", lineEnd), new("", lineEnd), added]);
        }
        // The line above may have been the last one, without an end.
        for (var i = 0; i < lines.Count - 1; i++)
            if (lines[i].End == "") lines[i] = lines[i] with { End = lineEnd };
        return Join(lines);
    }

    private void Read()
    {
        var section = "";
        var about = new List<string>();
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i].Text.Trim();
            if (line == "")
            {
                about.Clear(); // What the top of the file says does not belong to a setting.
                continue;
            }
            var isSection = line[0] == '[' && line[^1] == ']';
            if (isSection) section = line[1..^1];
            _lastLineOf[section] = i;
            if (line[0] == '#')
            {
                about.Add(line);
                continue;
            }

            var split = line.IndexOf('=');
            if (!isSection && split > 0) Add(i, section, line[..split].Trim(), line[(split + 1)..].Trim(), about);
            about.Clear();
        }
    }

    private void Add(int line, string section, string key, string value, List<string> about)
    {
        string? After(string mark) => about.Find(l => l.StartsWith(mark, StringComparison.Ordinal))?[mark.Length..].Trim();

        var range = After(RangeMark)?.Split(" to ") is [var min, var max] ? (Min: min, Max: max) : default((string Min, string Max)?);
        var entry = new CfgEntry(section, key, value,
            string.Join('\n', about.Where(l => l.StartsWith("##")).Select(l => l[2..].Trim())),
            After(TypeMark) ?? "", After(DefaultMark), After(ChoicesMark)?.Split(", ") ?? [],
            After(SeveralMark) is not null, range?.Min, range?.Max);
        if (!_lineOf.TryAdd((section, key), line))
        {
            _entries.RemoveAll(e => e.Section == section && e.Key == key);
            _lineOf[(section, key)] = line;
        }
        _entries.Add(entry);
    }

    private static List<Line> Split(string text)
    {
        var lines = new List<Line>();
        for (var start = 0; start < text.Length;)
        {
            var stop = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (stop < 0)
            {
                lines.Add(new(text[start..], ""));
                break;
            }
            stop += start;
            var end = text[stop] == '\r' && stop + 1 < text.Length && text[stop + 1] == '\n' ? "\r\n" : text[stop].ToString();
            lines.Add(new(text[start..stop], end));
            start = stop + end.Length;
        }
        return lines;
    }

    private static string Join(List<Line> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines) text.Append(line.Text).Append(line.End);
        return text.ToString();
    }
}
