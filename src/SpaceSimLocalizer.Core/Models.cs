using System.Text.Json.Serialization;

namespace SpaceSimLocalizer.Core;

public static class SupportedGame
{
    public const string AppId = "4055380";
    public const string BuildId = "24640309";
    public const string ExeSha256 = "7CC5CDF0F5F4BD2DF5F8EBB834C713503620A36408576268A5BE24CA69232CA6";
    public const string AssetsSha256 = "2A37E15EF4FC4FE895E948B8E0CCECA4299BED318003B68523931A3FF82C7A44";
}

public sealed record TranslationEntry(
    string Context,
    string Source,
    string Translation = "",
    bool Fuzzy = false,
    IReadOnlyList<string>? Comments = null);

public sealed class LanguagePackManifest
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("locale")]
    public string Locale { get; set; } = "zh-CN";

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = "简体中文";

    [JsonPropertyName("steam_app_id")]
    public string SteamAppId { get; set; } = SupportedGame.AppId;

    [JsonPropertyName("source_catalog_version")]
    public string SourceCatalogVersion { get; set; } = "1";

    [JsonPropertyName("supported_builds")]
    public List<SupportedBuild> SupportedBuilds { get; set; } = [];

    [JsonPropertyName("font")]
    public FontInfo? Font { get; set; }

    [JsonPropertyName("completion")]
    public double Completion { get; set; }

    [JsonPropertyName("localization_status")]
    public string LocalizationStatus { get; set; } = "unlocalized";

    [JsonPropertyName("quality")]
    public LanguagePackQuality? Quality { get; set; }

    [JsonPropertyName("pack_version")]
    public string PackVersion { get; set; } = "1.0.0";

    [JsonPropertyName("minimum_tool_version")]
    public string MinimumToolVersion { get; set; } = "1.0.0";

    [JsonPropertyName("release_channel")]
    public string ReleaseChannel { get; set; } = "stable";

    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; set; } =
    [
        "asset-visible-text",
        "exe-reference-scoped",
        "font-cjk"
    ];
}

public sealed record TranslationMethodDocument
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("entries")]
    public List<TranslationMethodEntry> Entries { get; init; } = [];
}

public sealed record TranslationMethodEntry
{
    [JsonPropertyName("context")]
    public string Context { get; init; } = "";

    [JsonPropertyName("method")]
    public string Method { get; init; } = "";

    [JsonPropertyName("status")]
    public string Status { get; init; } = "supported";

    [JsonPropertyName("note")]
    public string Note { get; init; } = "";
}

public sealed record DisplayAliasDocument
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("aliases")]
    public List<DisplayAliasEntry> Aliases { get; init; } = [];

    [JsonPropertyName("runtime_lookups")]
    public List<RuntimeLookupPatchSite> RuntimeLookups { get; init; } = [];
}

public sealed record DisplayAliasEntry
{
    [JsonPropertyName("scope")]
    public string Scope { get; init; } = "";

    [JsonPropertyName("source")]
    public string Source { get; init; } = "";

    [JsonPropertyName("translation")]
    public string Translation { get; init; } = "";

    [JsonPropertyName("storage_value")]
    public string StorageValue { get; init; } = "";

    [JsonPropertyName("patch_type")]
    public string PatchType { get; init; } = "catalog-only";

    [JsonPropertyName("source_rva")]
    public string SourceRva { get; init; } = "";

    [JsonPropertyName("source_sha1")]
    public string SourceSha1 { get; init; } = "";

    [JsonPropertyName("references")]
    public List<ExeReferenceSite> References { get; init; } = [];

    [JsonPropertyName("review_status")]
    public string ReviewStatus { get; init; } = "catalogued";
}

public sealed record RuntimeLookupPatchSite
{
    [JsonPropertyName("call_rva")]
    public string CallRva { get; init; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    [JsonPropertyName("target_rva")]
    public string TargetRva { get; init; } = "";

    [JsonPropertyName("overwrite_length")]
    public int OverwriteLength { get; init; } = 5;

    [JsonPropertyName("fingerprint")]
    public string Fingerprint { get; init; } = "";

    [JsonPropertyName("calling_convention")]
    public string CallingConvention { get; init; } = "windows-x64";

    [JsonPropertyName("input_register")]
    public string InputRegister { get; init; } = "";

    [JsonPropertyName("return_rva")]
    public string ReturnRva { get; init; } = "";

    [JsonPropertyName("allowed_sources")]
    public List<string> AllowedSources { get; init; } = [];

    [JsonPropertyName("review_status")]
    public string ReviewStatus { get; init; } = "catalogued";
}

public sealed record LanguagePackDescriptor(
    string Path,
    string Locale,
    string DisplayName,
    string PackVersion,
    string ReleaseChannel)
{
    public string DisplayLabel => DisplayName;
}

public sealed record LanguagePackQuality
{
    [JsonPropertyName("visible_total")]
    public int VisibleTotal { get; init; }

    [JsonPropertyName("translated")]
    public int Translated { get; init; }

    [JsonPropertyName("font_required")]
    public int FontRequired { get; init; }

    [JsonPropertyName("font_covered")]
    public int FontCovered { get; init; }

    [JsonPropertyName("font_missing_glyphs")]
    public List<string> FontMissingGlyphs { get; init; } = [];

    [JsonPropertyName("untranslated_contexts")]
    public List<string> UntranslatedContexts { get; init; } = [];

    [JsonPropertyName("alias_total")]
    public int AliasTotal { get; init; }

    [JsonPropertyName("alias_connected")]
    public int AliasConnected { get; init; }

    [JsonIgnore]
    public bool IsLocalized =>
        Translated == VisibleTotal
        && FontCovered == FontRequired
        && AliasConnected == AliasTotal;
}

public sealed record UiReviewDocument
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("build_id")]
    public string BuildId { get; init; } = SupportedGame.BuildId;

    [JsonPropertyName("items")]
    public List<UiReviewItem> Items { get; init; } = [];
}

public sealed record UiReviewItem
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("page")]
    public string Page { get; init; } = "";

    [JsonPropertyName("control")]
    public string Control { get; init; } = "";

    [JsonPropertyName("source")]
    public string Source { get; init; } = "";

    [JsonPropertyName("context")]
    public string Context { get; init; } = "";

    [JsonPropertyName("translation")]
    public string Translation { get; init; } = "";

    [JsonPropertyName("screenshot")]
    public string Screenshot { get; init; } = "";

    [JsonPropertyName("source_type")]
    public string SourceType { get; init; } = "";

    [JsonPropertyName("source_rva")]
    public string SourceRva { get; init; } = "";

    [JsonPropertyName("references")]
    public List<ExeReferenceSite> References { get; init; } = [];

    [JsonPropertyName("font_covered")]
    public bool FontCovered { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = "pending";

    [JsonPropertyName("native_reviewed")]
    public bool NativeReviewed { get; init; }

    [JsonPropertyName("note")]
    public string Note { get; init; } = "";
}

public sealed record UiAuditReport
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("game_directory")]
    public string GameDirectory { get; init; } = "";

    [JsonPropertyName("created_at_utc")]
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("screenshots")]
    public List<UiAuditScreenshot> Screenshots { get; init; } = [];
}

public sealed record UiAuditScreenshot
{
    [JsonPropertyName("path")]
    public string Path { get; init; } = "";

    [JsonPropertyName("text_source")]
    public string TextSource { get; init; } = "";

    [JsonPropertyName("residual_english")]
    public List<string> ResidualEnglish { get; init; } = [];

    [JsonPropertyName("replacement_markers")]
    public List<string> ReplacementMarkers { get; init; } = [];

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";
}

public sealed record DiagnosticReport
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("created_at_utc")]
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("game_directory")]
    public string GameDirectory { get; init; } = "";

    [JsonPropertyName("status")]
    public string Status { get; init; } = "";

    [JsonPropertyName("locale")]
    public string Locale { get; init; } = "";

    [JsonPropertyName("pack_version")]
    public string PackVersion { get; init; } = "";

    [JsonPropertyName("pristine_exe_sha256")]
    public string PristineExeSha256 { get; init; } = "";

    [JsonPropertyName("pristine_assets_sha256")]
    public string PristineAssetsSha256 { get; init; } = "";

    [JsonPropertyName("backup_available")]
    public bool BackupAvailable { get; init; }

    [JsonPropertyName("alias_total")]
    public int AliasTotal { get; init; }

    [JsonPropertyName("alias_connected")]
    public int AliasConnected { get; init; }

    [JsonPropertyName("font_missing_glyphs")]
    public List<string> FontMissingGlyphs { get; init; } = [];

    [JsonPropertyName("verification_errors")]
    public List<string> VerificationErrors { get; init; } = [];
}

public sealed record ExeReferenceMapDocument
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("exe_sha256")]
    public string ExeSha256 { get; init; } = "";

    [JsonPropertyName("entries")]
    public List<ExeReferenceMapEntry> Entries { get; init; } = [];
}

public sealed record ExeReferenceMapEntry
{
    [JsonPropertyName("source_rva")]
    public string SourceRva { get; init; } = "";

    [JsonPropertyName("source_sha1")]
    public string SourceSha1 { get; init; } = "";

    [JsonPropertyName("references")]
    public List<ExeReferenceSite> References { get; init; } = [];
}

public sealed record ExeReferenceSite
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "rip_lea";

    [JsonPropertyName("rva")]
    public string Rva { get; init; } = "";

    [JsonPropertyName("fingerprint")]
    public string Fingerprint { get; init; } = "";

    [JsonPropertyName("classification")]
    public string Classification { get; init; } = "ui";
}

public sealed class SupportedBuild
{
    [JsonPropertyName("build_id")]
    public string BuildId { get; set; } = "";

    [JsonPropertyName("exe_sha256")]
    public string ExeSha256 { get; set; } = "";

    [JsonPropertyName("assets_sha256")]
    public string AssetsSha256 { get; set; } = "";
}

public sealed class FontInfo
{
    [JsonPropertyName("file")]
    public string File { get; set; } = "font.ttf";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("license")]
    public string License { get; set; } = "";

    [JsonPropertyName("asset_targets")]
    public List<string> AssetTargets { get; set; } =
    [
        "fonts/B612.ttf",
        "fonts/B612-Bold.ttf",
        "fonts/DejaVuSans.ttf",
        "fonts/DroidSans.ttf",
        "fonts/DroidSans-Bold.ttf",
        "fonts/Inconsolata-Regular.ttf"
    ];
}

public sealed record ScanReport(
    string GameDirectory,
    string ExeSha256,
    string AssetsSha256,
    bool Supported,
    int PackEntryCount,
    int AssetTextCount,
    int ExeTextCount,
    int ExeReferencedTextCount);

public sealed record ApplyResult(
    string Locale,
    int AssetTranslations,
    int ExeTranslations,
    int DisplayAliasesConnected,
    string BackupDirectory,
    IReadOnlyList<string> Warnings);

public enum InstallationKind
{
    Original,
    Localized,
    Unknown,
    Missing
}

public sealed record InstallationStatus(
    string GameDirectory,
    InstallationKind Kind,
    string ExeSha256,
    string AssetsSha256,
    string Locale,
    bool HasBackup,
    bool IsFullyLocalized,
    string Message);
