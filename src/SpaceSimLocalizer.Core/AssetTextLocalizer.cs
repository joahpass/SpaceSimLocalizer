using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpaceSimLocalizer.Core;

public static class AssetTextLocalizer
{
    private static readonly HashSet<string> VisibleJsonProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "name", "title", "description", "group_name", "display_name"
    };

    public static List<TranslationEntry> Extract(PackArchive archive)
    {
        var result = new List<TranslationEntry>();
        foreach (var entry in archive.Entries)
        {
            if (IsWholeText(entry.Path))
            {
                var source = DecodeUtf8(entry);
                if (!string.IsNullOrWhiteSpace(source))
                    result.Add(new TranslationEntry(
                        $"asset:{entry.Path}#/", source,
                        Comments: [$"method:{TranslationMethods.AssetWholeText}"]));
            }
            else if (entry.Path.StartsWith("sims/", StringComparison.OrdinalIgnoreCase)
                     && entry.Path.EndsWith(".sim", StringComparison.OrdinalIgnoreCase))
            {
                var root = JsonNode.Parse(entry.Data);
                if (root is not null)
                    ExtractJsonStrings(entry.Path, root, "", result);
            }
        }
        return result;
    }

    public static int Apply(PackArchive archive, PoCatalog catalog)
    {
        var translations = catalog.Entries
            .Where(IsApproved)
            .ToDictionary(e => e.Context, e => e.Translation, StringComparer.Ordinal);
        var applied = 0;

        foreach (var entry in archive.Entries)
        {
            if (IsWholeText(entry.Path))
            {
                var context = $"asset:{entry.Path}#/";
                if (translations.TryGetValue(context, out var translated))
                {
                    entry.Data = new UTF8Encoding(false).GetBytes(translated);
                    applied++;
                }
            }
            else if (entry.Path.StartsWith("sims/", StringComparison.OrdinalIgnoreCase)
                     && entry.Path.EndsWith(".sim", StringComparison.OrdinalIgnoreCase))
            {
                var root = JsonNode.Parse(entry.Data);
                if (root is null) continue;
                applied += ApplyJsonStrings(entry.Path, root, "", translations);
                entry.Data = JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions
                {
                    WriteIndented = false
                });
            }
        }
        return applied;
    }

    private static bool IsWholeText(string path) =>
        string.Equals(path, "changelog.txt", StringComparison.OrdinalIgnoreCase)
        || (path.StartsWith("sims/", StringComparison.OrdinalIgnoreCase)
            && path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith("preset_list.txt", StringComparison.OrdinalIgnoreCase));

    private static string DecodeUtf8(PackEntry entry)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(entry.Data);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"Asset '{entry.Path}' is not valid UTF-8.", ex);
        }
    }

    private static void ExtractJsonStrings(
        string assetPath, JsonNode node, string pointer, List<TranslationEntry> result)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                if (pair.Value is null) continue;
                var childPointer = pointer + "/" + EscapePointer(pair.Key);
                if (VisibleJsonProperties.Contains(pair.Key)
                    && pair.Value is JsonValue value
                    && value.TryGetValue<string>(out var text)
                    && !string.IsNullOrWhiteSpace(text))
                {
                    result.Add(new TranslationEntry(
                        $"asset:{assetPath}#{childPointer}", text,
                        Comments: [$"method:{TranslationMethods.AssetVisibleJson}"]));
                }
                else
                {
                    ExtractJsonStrings(assetPath, pair.Value, childPointer, result);
                }
            }
        }
        else if (node is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
                if (array[i] is not null)
                    ExtractJsonStrings(assetPath, array[i]!, pointer + "/" + i, result);
        }
    }

    private static int ApplyJsonStrings(
        string assetPath, JsonNode node, string pointer, IReadOnlyDictionary<string, string> translations)
    {
        var applied = 0;
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(p => p.Key).ToArray())
            {
                var child = obj[key];
                if (child is null) continue;
                var childPointer = pointer + "/" + EscapePointer(key);
                var context = $"asset:{assetPath}#{childPointer}";
                if (VisibleJsonProperties.Contains(key)
                    && child is JsonValue value
                    && value.TryGetValue<string>(out _)
                    && translations.TryGetValue(context, out var translated))
                {
                    obj[key] = translated;
                    applied++;
                }
                else
                {
                    applied += ApplyJsonStrings(assetPath, child, childPointer, translations);
                }
            }
        }
        else if (node is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
                if (array[i] is not null)
                    applied += ApplyJsonStrings(assetPath, array[i]!, pointer + "/" + i, translations);
        }
        return applied;
    }

    private static bool IsApproved(TranslationEntry entry) =>
        !entry.Fuzzy && !string.IsNullOrWhiteSpace(entry.Translation);

    private static string EscapePointer(string value) =>
        value.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
