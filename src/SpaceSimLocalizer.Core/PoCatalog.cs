using System.Text;
using System.Text.RegularExpressions;

namespace SpaceSimLocalizer.Core;

public sealed class PoCatalog
{
    public string Language { get; set; } = "";
    public List<TranslationEntry> Entries { get; } = [];

    public static PoCatalog Read(string path) => Parse(File.ReadAllText(path, Encoding.UTF8));

    public static PoCatalog Parse(string text)
    {
        var catalog = new PoCatalog();
        var blocks = Regex.Split(text.Replace("\r\n", "\n"), @"\n\s*\n");
        foreach (var block in blocks)
        {
            if (string.IsNullOrWhiteSpace(block))
                continue;
            var lines = block.Split('\n');
            var context = ReadField(lines, "msgctxt");
            var source = ReadField(lines, "msgid");
            var translation = ReadField(lines, "msgstr");
            if (source is null || source.Length == 0)
            {
                if (translation?.Contains("Language:", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var match = Regex.Match(translation, @"Language:[ \t]*([^\r\n]+)");
                    if (match.Success) catalog.Language = match.Groups[1].Value.Trim();
                }
                continue;
            }
            var comments = lines.Where(l => l.StartsWith("#.", StringComparison.Ordinal))
                .Select(l => l[2..].Trim()).ToArray();
            var fuzzy = lines.Any(l => l.StartsWith("#,", StringComparison.Ordinal) && l.Contains("fuzzy"));
            catalog.Entries.Add(new TranslationEntry(context ?? "", source, translation ?? "", fuzzy, comments));
        }
        return catalog;
    }

    public void Write(string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("msgid \"\"");
        sb.AppendLine("msgstr \"\"");
        sb.AppendLine($"\"Language: {Escape(Language)}\\n\"");
        sb.AppendLine("\"Content-Type: text/plain; charset=UTF-8\\n\"");
        sb.AppendLine();
        foreach (var entry in Entries.OrderBy(e => e.Context, StringComparer.Ordinal))
        {
            if (entry.Comments is not null)
                foreach (var comment in entry.Comments)
                    sb.AppendLine($"#. {comment}");
            if (entry.Fuzzy)
                sb.AppendLine("#, fuzzy");
            sb.AppendLine($"msgctxt \"{Escape(entry.Context)}\"");
            sb.AppendLine($"msgid \"{Escape(entry.Source)}\"");
            sb.AppendLine($"msgstr \"{Escape(entry.Translation)}\"");
            sb.AppendLine();
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    public Dictionary<string, TranslationEntry> ByContext() =>
        Entries.GroupBy(e => e.Context, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    private static string? ReadField(string[] lines, string field)
    {
        var index = Array.FindIndex(lines, l => l.StartsWith(field + " ", StringComparison.Ordinal));
        if (index < 0) return null;
        var value = Unquote(lines[index][field.Length..].Trim());
        for (var i = index + 1; i < lines.Length && lines[i].TrimStart().StartsWith('"'); i++)
            value += Unquote(lines[i].Trim());
        return value;
    }

    private static string Unquote(string value)
    {
        if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
            throw new InvalidDataException($"Invalid PO string: {value}");
        return Regex.Unescape(value[1..^1]);
    }

    private static string Escape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace("\t", "\\t", StringComparison.Ordinal);
}
