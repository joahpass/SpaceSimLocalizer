using System.Text.RegularExpressions;

namespace SpaceSimLocalizer.Core;

public static partial class TranslationValidator
{
    public static IReadOnlyList<string> Validate(TranslationEntry entry)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(entry.Translation))
            return errors;

        var sourceTokens = ExtractTokens(entry.Source);
        var translatedTokens = ExtractTokens(entry.Translation);
        if (!sourceTokens.SequenceEqual(translatedTokens, StringComparer.Ordinal))
            errors.Add($"Placeholder mismatch: [{string.Join(", ", sourceTokens)}] != [{string.Join(", ", translatedTokens)}]");

        var sourceIds = ImGuiIdRegex().Matches(entry.Source).Select(m => m.Value).ToArray();
        var translatedIds = ImGuiIdRegex().Matches(entry.Translation).Select(m => m.Value).ToArray();
        if (!sourceIds.SequenceEqual(translatedIds, StringComparer.Ordinal))
            errors.Add("ImGui hidden IDs (##...) must remain unchanged.");

        if (entry.Translation.IndexOf('\0') >= 0)
            errors.Add("Translations may not contain NUL characters.");
        if (CjkInternalSpaceRegex().IsMatch(entry.Translation))
            errors.Add("Translations may not insert an ASCII space between CJK characters.");
        return errors;
    }

    public static void ThrowIfInvalid(IEnumerable<TranslationEntry> entries)
    {
        var failures = entries.SelectMany(entry =>
            Validate(entry).Select(error => $"{entry.Context}: {error}")).ToArray();
        if (failures.Length > 0)
            throw new InvalidDataException("Translation validation failed:\n" + string.Join("\n", failures));
    }

    private static string[] ExtractTokens(string value) =>
        PlaceholderRegex().Matches(value)
            .Select(m => m.Value)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();

    [GeneratedRegex(@"\{(?:[^{}]|\{\{|\}\})*\}|%(?:\d+\$)?[-+ #0]*(?:\d+|\*)?(?:\.(?:\d+|\*))?[hlLjzt]*[diuoxXfFeEgGaAcspn%]")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"##[A-Za-z0-9_.:-]+")]
    private static partial Regex ImGuiIdRegex();

    [GeneratedRegex(@"[\p{IsCJKUnifiedIdeographs}\p{IsCJKSymbolsandPunctuation}]\x20+[\p{IsCJKUnifiedIdeographs}\p{IsCJKSymbolsandPunctuation}]")]
    private static partial Regex CjkInternalSpaceRegex();
}
