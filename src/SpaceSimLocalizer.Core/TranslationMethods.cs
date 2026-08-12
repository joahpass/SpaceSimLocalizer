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
        if (document.SchemaVersion is < 1 or > 2)
            throw new InvalidDataException($"Unsupported display-alias schema {document.SchemaVersion}.");
        if (document.Aliases.Any(alias =>
                string.IsNullOrWhiteSpace(alias.Scope)
                || string.IsNullOrWhiteSpace(alias.Source)
                || string.IsNullOrWhiteSpace(alias.Translation)
                || !string.Equals(alias.Source, alias.StorageValue, StringComparison.Ordinal)))
            throw new InvalidDataException(
                "Display aliases must preserve their original storage_value.");
        if (document.SchemaVersion >= 2)
        {
            foreach (var alias in document.Aliases)
            {
                if (alias.PatchType is not ("catalog-only" or "direct-reference"))
                    throw new InvalidDataException(
                        $"Unsupported display alias patch type '{alias.PatchType}'.");
                if (alias.PatchType == "direct-reference"
                    && (string.IsNullOrWhiteSpace(alias.SourceRva)
                        || alias.SourceSha1.Length != 40
                        || alias.References.Count == 0
                        || !string.Equals(alias.ReviewStatus, "approved",
                            StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException(
                        $"Display alias '{alias.Scope}:{alias.Source}' is not an approved direct-reference patch.");
                if (alias.References.Any(reference =>
                        !string.Equals(reference.Classification, "display-alias",
                            StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException(
                        $"Display alias '{alias.Scope}:{alias.Source}' contains a non-alias reference.");
            }
        }
        return document;
    }

    public static PoCatalog BuildExecutableCatalog(
        PoCatalog baseCatalog,
        DisplayAliasDocument? aliases)
    {
        var catalog = new PoCatalog { Language = baseCatalog.Language };
        catalog.Entries.AddRange(baseCatalog.Entries);
        if (aliases is null) return catalog;
        foreach (var alias in aliases.Aliases.Where(alias =>
                     string.Equals(alias.PatchType, "direct-reference",
                         StringComparison.OrdinalIgnoreCase)))
        {
            var context = $"exe:rva={alias.SourceRva};sha1={alias.SourceSha1[..10]}";
            var existing = catalog.Entries.FindIndex(entry =>
                PeImage.TryParseContextRva(entry.Context, out var existingRva)
                && TryParseRva(alias.SourceRva, out var aliasRva)
                && existingRva == aliasRva);
            var entry = new TranslationEntry(context, alias.Source, alias.Translation);
            if (existing >= 0) catalog.Entries[existing] = entry;
            else catalog.Entries.Add(entry);
        }
        return catalog;
    }

    private static bool TryParseRva(string value, out uint rva)
    {
        var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        return uint.TryParse(text, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out rva);
    }
}
