using System.IO.Compression;
using System.Text.Json;

namespace SpaceSimLocalizer.Core;

public sealed class LanguagePack : IDisposable
{
    private readonly string _workingDirectory;
    public LanguagePackManifest Manifest { get; }
    public PoCatalog ExeCatalog { get; }
    public PoCatalog AssetCatalog { get; }
    public string? FontPath { get; }
    public string? LicensePath { get; }
    public ExeReferenceMap? ExeReferences { get; }
    public TranslationMethodDocument? TranslationMethods { get; }
    public DisplayAliasDocument? DisplayAliases { get; }

    private LanguagePack(
        string workingDirectory,
        LanguagePackManifest manifest,
        PoCatalog exeCatalog,
        PoCatalog assetCatalog,
        string? fontPath,
        string? licensePath,
        ExeReferenceMap? exeReferences,
        TranslationMethodDocument? translationMethods,
        DisplayAliasDocument? displayAliases)
    {
        _workingDirectory = workingDirectory;
        Manifest = manifest;
        ExeCatalog = exeCatalog;
        AssetCatalog = assetCatalog;
        FontPath = fontPath;
        LicensePath = licensePath;
        ExeReferences = exeReferences;
        TranslationMethods = translationMethods;
        DisplayAliases = displayAliases;
    }

    public static LanguagePack Open(string path)
    {
        var temp = Path.Combine(Path.GetTempPath(), "SpaceSimLocalizer", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            ZipFile.ExtractToDirectory(path, temp);
            var manifestPath = Path.Combine(temp, "manifest.json");
            var manifest = JsonSerializer.Deserialize<LanguagePackManifest>(
                File.ReadAllText(manifestPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Missing language pack manifest.");
            if (manifest.SchemaVersion is < 1 or > 2)
                throw new InvalidDataException($"Unsupported language pack schema {manifest.SchemaVersion}.");
            if (manifest.SteamAppId != SupportedGame.AppId)
                throw new InvalidDataException($"Language pack targets Steam App {manifest.SteamAppId}.");

            var exePo = Path.Combine(temp, "exe.po");
            var assetsPo = Path.Combine(temp, "assets.po");
            var exe = PoCatalog.Read(exePo);
            var assets = PoCatalog.Read(assetsPo);
            TranslationValidator.ThrowIfInvalid(exe.Entries.Concat(assets.Entries));

            var font = Path.Combine(temp, manifest.Font?.File ?? "font.ttf");
            var refsPath = Path.Combine(temp, "exe-refs.json");
            var refs = File.Exists(refsPath) ? ExeReferenceMap.Read(refsPath) : null;
            if (manifest.SchemaVersion >= 2 && refs is null)
                throw new InvalidDataException("Schema v2 language packs require exe-refs.json.");
            var methodsPath = Path.Combine(temp, "translation-methods.json");
            var aliasesPath = Path.Combine(temp, "display-aliases.json");
            return new LanguagePack(
                temp, manifest, exe, assets,
                File.Exists(font) ? font : null,
                File.Exists(Path.Combine(temp, "LICENSE.txt")) ? Path.Combine(temp, "LICENSE.txt") : null,
                refs,
                File.Exists(methodsPath) ? Core.TranslationMethods.Read(methodsPath) : null,
                File.Exists(aliasesPath) ? Core.TranslationMethods.ReadAliases(aliasesPath) : null);
        }
        catch
        {
            Directory.Delete(temp, recursive: true);
            throw;
        }
    }

    public static void Build(
        string outputPath,
        LanguagePackManifest manifest,
        string exePo,
        string assetsPo,
        string? glossaryJson = null,
        string? fontPath = null,
        string? licensePath = null,
        string? exeReferencesPath = null,
        string? translationMethodsPath = null,
        string? displayAliasesPath = null)
    {
        var temp = Path.Combine(Path.GetTempPath(), "SpaceSimLocalizer", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            File.WriteAllText(
                Path.Combine(temp, "manifest.json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.Copy(exePo, Path.Combine(temp, "exe.po"));
            File.Copy(assetsPo, Path.Combine(temp, "assets.po"));
            File.Copy(glossaryJson ?? CreateEmptyGlossary(temp), Path.Combine(temp, "glossary.json"), overwrite: true);
            if (fontPath is not null)
                File.Copy(fontPath, Path.Combine(temp, manifest.Font?.File ?? "font.ttf"));
            if (licensePath is not null)
                File.Copy(licensePath, Path.Combine(temp, "LICENSE.txt"));
            if (exeReferencesPath is not null)
                File.Copy(exeReferencesPath, Path.Combine(temp, "exe-refs.json"));
            if (translationMethodsPath is not null)
                File.Copy(translationMethodsPath, Path.Combine(temp, "translation-methods.json"));
            if (displayAliasesPath is not null)
                File.Copy(displayAliasesPath, Path.Combine(temp, "display-aliases.json"));
            if (manifest.SchemaVersion >= 2 && exeReferencesPath is null)
                throw new InvalidDataException("Schema v2 language packs require exe-refs.json.");
            if (File.Exists(outputPath)) File.Delete(outputPath);
            ZipFile.CreateFromDirectory(temp, outputPath, CompressionLevel.Optimal, includeBaseDirectory: false);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    public bool Supports(string exeHash, string assetsHash) =>
        Manifest.SupportedBuilds.Any(b =>
            string.Equals(b.ExeSha256, exeHash, StringComparison.OrdinalIgnoreCase)
            && string.Equals(b.AssetsSha256, assetsHash, StringComparison.OrdinalIgnoreCase));

    public static LanguagePackDescriptor ReadDescriptor(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("manifest.json")
                    ?? throw new InvalidDataException("Language pack is missing manifest.json.");
        using var stream = entry.Open();
        var manifest = JsonSerializer.Deserialize<LanguagePackManifest>(
                           stream,
                           new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                       ?? throw new InvalidDataException("Invalid language pack manifest.");
        return new LanguagePackDescriptor(
            Path.GetFullPath(path),
            manifest.Locale,
            manifest.DisplayName,
            manifest.PackVersion,
            manifest.ReleaseChannel,
            manifest.Completion,
            manifest.Quality);
    }

    public void Dispose()
    {
        if (Directory.Exists(_workingDirectory))
            Directory.Delete(_workingDirectory, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static string CreateEmptyGlossary(string directory)
    {
        var path = Path.Combine(directory, ".empty-glossary.json");
        File.WriteAllText(path, "{}");
        return path;
    }
}
