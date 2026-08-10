using System.Text.Json;

namespace SpaceSimLocalizer.Core;

public static class TranslationMethods
{
    public const string AssetWholeText = "asset-whole-text";
    public const string AssetVisibleJson = "asset-visible-json";
    public const string ExeSourceUiOnly = "exe-source-ui-only";
    public const string ExeReferenceScoped = "exe-reference-scoped";
    public const string RuntimeDisplayAlias = "runtime-display-alias";
    public const string InternalUnsupported = "internal-unsupported";

    public static TranslationMethodDocument Read(string path)
    {
        var document = JsonSerializer.Deserialize<TranslationMethodDocument>(
                           File.ReadAllText(path),
                           new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                       ?? throw new InvalidDataException("Invalid translation-methods.json.");
        if (document.SchemaVersion != 1)
            throw new InvalidDataException(
                $"Unsupported translation-method schema {document.SchemaVersion}.");
        if (document.Entries.GroupBy(entry => entry.Context, StringComparer.Ordinal)
            .Any(group => group.Count() > 1))
            throw new InvalidDataException("translation-methods.json contains duplicate contexts.");
        return document;
    }

    public static DisplayAliasDocument ReadAliases(string path)
    {
        var document = JsonSerializer.Deserialize<DisplayAliasDocument>(
                           File.ReadAllText(path),
                           new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                       ?? throw new InvalidDataException("Invalid display-aliases.json.");
        if (document.SchemaVersion != 1)
            throw new InvalidDataException($"Unsupported display-alias schema {document.SchemaVersion}.");
        if (document.Aliases.Any(alias =>
                string.IsNullOrWhiteSpace(alias.Scope)
                || string.IsNullOrWhiteSpace(alias.Source)
                || string.IsNullOrWhiteSpace(alias.Translation)
                || !string.Equals(alias.Source, alias.StorageValue, StringComparison.Ordinal)))
            throw new InvalidDataException(
                "Display aliases must preserve their original storage_value.");
        return document;
    }
}
