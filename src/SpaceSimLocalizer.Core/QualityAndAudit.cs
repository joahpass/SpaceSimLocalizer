using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpaceSimLocalizer.Core;

public static partial class QualityAndAudit
{
    private static readonly HashSet<string> AllowedEnglish = new(StringComparer.OrdinalIgnoreCase)
    {
        "CPU", "GPU", "FPS", "Lua", "URL", "HTTP", "HTTPS", "MB", "GB", "KB",
        "RGB", "RGBA", "ID", "UI", "Steam", "SpaceSim", "Workshop"
    };

    public static UiReviewDocument ReadReview(string path)
    {
        var review = JsonSerializer.Deserialize<UiReviewDocument>(
                         File.ReadAllText(path),
                         JsonOptions())
                     ?? throw new InvalidDataException("Invalid UI review document.");
        if (review.SchemaVersion != 1)
            throw new InvalidDataException($"Unsupported UI review schema {review.SchemaVersion}.");
        if (review.Items.Any(item => string.IsNullOrWhiteSpace(item.Id)
                                     || string.IsNullOrWhiteSpace(item.Page)
                                     || string.IsNullOrWhiteSpace(item.Source)))
            throw new InvalidDataException("Every UI review item needs id, page and source.");
        if (review.Items.GroupBy(item => item.Id, StringComparer.Ordinal).Any(group => group.Count() > 1))
            throw new InvalidDataException("UI review contains duplicate ids.");
        return review;
    }

    public static LanguagePackQuality CalculateQuality(
        string packSourceDirectory,
        UiReviewDocument review)
    {
        var exe = PoCatalog.Read(Path.Combine(packSourceDirectory, "exe.po"));
        var assets = PoCatalog.Read(Path.Combine(packSourceDirectory, "assets.po"));
        var refsPath = Path.Combine(packSourceDirectory, "exe-refs.json");
        var allowedExeContexts = File.Exists(refsPath)
            ? ExeReferenceMap.Read(refsPath).SourceRvas
                .Select(rva => $"0x{rva:X8}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        var visibleExe = exe.Entries.Where(entry =>
            PeImage.TryParseContextRva(entry.Context, out var rva)
            && allowedExeContexts.Contains($"0x{rva:X8}")).ToArray();
        var aliasesPath = Path.Combine(packSourceDirectory, "display-aliases.json");
        var aliases = File.Exists(aliasesPath)
            ? TranslationMethods.ReadAliases(aliasesPath).Aliases
            : [];
        var visibleTotal = visibleExe.Length + assets.Entries.Count + aliases.Count;
        var retained = ReadRetainedSources(packSourceDirectory);
        var translated = visibleExe.Count(entry => IsTranslated(entry, retained))
                         + assets.Entries.Count(entry => IsTranslated(entry, retained))
                         + aliases.Count(alias => !string.IsNullOrWhiteSpace(alias.Translation));
        var visibleContexts = visibleExe.Select(entry => entry.Context)
            .Concat(assets.Entries.Select(entry => entry.Context))
            .Concat(aliases.Select(alias => $"runtime:{alias.Scope}:{alias.Source}"))
            .ToHashSet(StringComparer.Ordinal);
        var reviewed = review.Items.Count(item =>
            visibleContexts.Contains(item.Context)
            && string.Equals(item.Status, "passed", StringComparison.OrdinalIgnoreCase));
        var nativeReviewed = review.Items.Count(item =>
            visibleContexts.Contains(item.Context)
            && string.Equals(item.Status, "passed", StringComparison.OrdinalIgnoreCase)
            && item.NativeReviewed);

        var requiredRunes = CollectRequiredRunes(exe, assets, aliases);
        var fontPath = ResolveFont(packSourceDirectory);
        var covered = fontPath is null
            ? new HashSet<int>()
            : SfntFontCoverage.ReadSupportedCodePoints(File.ReadAllBytes(fontPath));
        var missing = requiredRunes.Where(codePoint => !covered.Contains(codePoint))
            .Select(char.ConvertFromUtf32).ToList();
        var untranslated = visibleExe.Concat(assets.Entries)
            .Where(entry => !IsTranslated(entry, retained))
            .Select(entry => entry.Context)
            .Concat(aliases.Where(alias => string.IsNullOrWhiteSpace(alias.Translation))
                .Select(alias => $"runtime:{alias.Scope}:{alias.Source}"))
            .Order(StringComparer.Ordinal).ToList();
        return new LanguagePackQuality
        {
            VisibleTotal = visibleTotal,
            Translated = translated,
            InGameReviewed = Math.Min(reviewed, visibleTotal),
            NativeReviewed = Math.Min(nativeReviewed, visibleTotal),
            FontRequired = requiredRunes.Count,
            FontCovered = requiredRunes.Count(covered.Contains),
            FontMissingGlyphs = missing,
            UntranslatedContexts = untranslated,
            AliasTotal = aliases.Count,
            AliasConnected = aliases.Count(alias =>
                string.Equals(alias.PatchType, "direct-reference",
                    StringComparison.OrdinalIgnoreCase))
        };
    }

    public static UiAuditReport AuditScreenshots(string gameDirectory, string screenshotsDirectory)
    {
        if (!Directory.Exists(screenshotsDirectory))
            throw new DirectoryNotFoundException(screenshotsDirectory);
        var report = new UiAuditReport { GameDirectory = Path.GetFullPath(gameDirectory) };
        foreach (var screenshot in Directory.EnumerateFiles(screenshotsDirectory)
                     .Where(IsScreenshot).Order(StringComparer.OrdinalIgnoreCase))
        {
            var item = AuditScreenshot(screenshot);
            report.Screenshots.Add(item);
        }
        if (report.Screenshots.Count == 0)
            throw new InvalidDataException("No PNG, JPG, JPEG or BMP screenshots were found.");
        return report;
    }

    public static void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions()));
    }

    public static IReadOnlyList<string> MissingGlyphs(string packSourceDirectory)
    {
        var exe = PoCatalog.Read(Path.Combine(packSourceDirectory, "exe.po"));
        var assets = PoCatalog.Read(Path.Combine(packSourceDirectory, "assets.po"));
        var aliasPath = Path.Combine(packSourceDirectory, "display-aliases.json");
        var aliases = File.Exists(aliasPath) ? TranslationMethods.ReadAliases(aliasPath).Aliases : [];
        var required = CollectRequiredRunes(exe, assets, aliases);
        var fontPath = ResolveFont(packSourceDirectory)
                       ?? throw new FileNotFoundException("Language-pack font was not found.");
        var supported = SfntFontCoverage.ReadSupportedCodePoints(File.ReadAllBytes(fontPath));
        return required.Where(codePoint => !supported.Contains(codePoint))
            .Select(codePoint => char.ConvertFromUtf32(codePoint))
            .ToArray();
    }

    private static UiAuditScreenshot AuditScreenshot(string screenshot)
    {
        var sidecar = Path.ChangeExtension(screenshot, ".txt");
        string text;
        string source;
        string error = "";
        if (File.Exists(sidecar))
        {
            text = File.ReadAllText(sidecar);
            source = "sidecar";
        }
        else
        {
            try
            {
                text = RunTesseract(screenshot);
                source = "tesseract";
            }
            catch (Exception ex)
            {
                text = "";
                source = "unavailable";
                error = ex.Message;
            }
        }
        var english = EnglishWord().Matches(text)
            .Select(match => match.Value)
            .Where(word => !AllowedEnglish.Contains(word))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var markers = ReplacementMarker().Matches(text)
            .Select(match => match.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return new UiAuditScreenshot
        {
            Path = Path.GetFullPath(screenshot),
            TextSource = source,
            ResidualEnglish = english,
            ReplacementMarkers = markers,
            Error = error
        };
    }

    private static string RunTesseract(string screenshot)
    {
        var executable = FindOnPath("tesseract.exe") ?? FindOnPath("tesseract")
            ?? throw new FileNotFoundException(
                "Tesseract was not found. Install it or add a UTF-8 .txt sidecar beside each screenshot.");
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(screenshot);
        start.ArgumentList.Add("stdout");
        start.ArgumentList.Add("-l");
        start.ArgumentList.Add("eng+chi_sim");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Tesseract.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Tesseract failed: {error.Trim()}");
        return output;
    }

    private static string? FindOnPath(string file)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim(), file);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static HashSet<int> CollectRequiredRunes(
        PoCatalog exe,
        PoCatalog assets,
        IEnumerable<DisplayAliasEntry> aliases)
    {
        var result = new HashSet<int>();
        foreach (var text in exe.Entries.Concat(assets.Entries)
                     .Where(entry => IsTranslated(entry, null)).Select(entry => entry.Translation)
                     .Concat(aliases.Select(alias => alias.Translation)))
            foreach (var rune in text.EnumerateRunes())
                if (!Rune.IsControl(rune) && rune.Value is not 0xFE0E and not 0xFE0F)
                    result.Add(rune.Value);
        return result;
    }

    public static UiReviewDocument CreateReviewScaffold(
        string packSourceDirectory,
        string buildId)
    {
        var exe = PoCatalog.Read(Path.Combine(packSourceDirectory, "exe.po"));
        var assets = PoCatalog.Read(Path.Combine(packSourceDirectory, "assets.po"));
        var refsPath = Path.Combine(packSourceDirectory, "exe-refs.json");
        var allowed = ExeReferenceMap.Read(refsPath).SourceRvas.ToHashSet();
        var items = exe.Entries.Where(entry =>
                PeImage.TryParseContextRva(entry.Context, out var rva) && allowed.Contains(rva))
            .Select(entry => ReviewItem(entry, "EXE 界面", "exe-reference"))
            .Concat(assets.Entries.Select(entry =>
                ReviewItem(entry, AssetPage(entry.Context), "asset-text")))
            .ToList();
        var aliasesPath = Path.Combine(packSourceDirectory, "display-aliases.json");
        if (File.Exists(aliasesPath))
        {
            items.AddRange(TranslationMethods.ReadAliases(aliasesPath).Aliases.Select(alias =>
                new UiReviewItem
                {
                    Id = StableId($"runtime:{alias.Scope}:{alias.Source}"),
                    Page = alias.Scope,
                    Control = alias.Scope,
                    Source = alias.Source,
                    Context = $"runtime:{alias.Scope}:{alias.Source}",
                    Translation = alias.Translation,
                    SourceType = "display-alias",
                    Status = "pending",
                    Note = alias.PatchType == "direct-reference"
                        ? "已接入，等待实机截图审校。"
                        : "已翻译但未接入真实 UI 调用点。"
                }));
        }
        return new UiReviewDocument
        {
            BuildId = buildId,
            Items = items.OrderBy(item => item.Page, StringComparer.Ordinal)
                .ThenBy(item => item.Context, StringComparer.Ordinal).ToList()
        };
    }

    private static UiReviewItem ReviewItem(
        TranslationEntry entry, string page, string sourceType) => new()
    {
        Id = StableId(entry.Context),
        Page = page,
        Control = "",
        Source = entry.Source,
        Context = entry.Context,
        Translation = entry.Translation,
        SourceType = sourceType,
        SourceRva = PeImage.TryParseContextRva(entry.Context, out var rva)
            ? $"0x{rva:X8}" : "",
        FontCovered = false,
        Status = "pending",
        NativeReviewed = false
    };

    private static string AssetPage(string context)
    {
        var separator = context.IndexOf('#');
        var path = separator >= 0 ? context[..separator] : context;
        return path.Replace('\\', '/');
    }

    private static string StableId(string context) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(context)))[..16].ToLowerInvariant();

    private static string? ResolveFont(string directory)
    {
        var manifest = JsonSerializer.Deserialize<LanguagePackManifest>(
            File.ReadAllText(Path.Combine(directory, "manifest.json")), JsonOptions());
        if (manifest?.Font is null) return null;
        var path = Path.Combine(directory, manifest.Font.File);
        return File.Exists(path) ? path : null;
    }

    private static bool IsTranslated(
        TranslationEntry entry,
        IReadOnlySet<string>? retainedSources) =>
        !entry.Fuzzy && !string.IsNullOrWhiteSpace(entry.Translation)
        && (!string.Equals(entry.Source, entry.Translation, StringComparison.Ordinal)
            || retainedSources?.Contains(entry.Source) == true);

    private static HashSet<string> ReadRetainedSources(string directory)
    {
        var path = Path.Combine(directory, "glossary.json");
        if (!File.Exists(path)) return [];
        var glossary = JsonSerializer.Deserialize<Dictionary<string, string>>(
                           File.ReadAllText(path), JsonOptions())
                       ?? [];
        return glossary.Where(pair => string.Equals(
                pair.Key, pair.Value, StringComparison.Ordinal))
            .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsScreenshot(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp";

    private static JsonSerializerOptions JsonOptions() =>
        new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    [GeneratedRegex(@"(?<![A-Za-z])[A-Za-z][A-Za-z0-9+._-]{2,}(?![A-Za-z])")]
    private static partial Regex EnglishWord();

    [GeneratedRegex(@"\?{2,}|\uFFFD|□|▯")]
    private static partial Regex ReplacementMarker();
}

public static class SfntFontCoverage
{
    public static HashSet<int> ReadSupportedCodePoints(byte[] font)
    {
        if (font.Length < 12) throw new InvalidDataException("Font is truncated.");
        var faceOffset = ReadTag(font, 0) == "ttcf" ? checked((int)ReadUInt32(font, 12)) : 0;
        var tableCount = ReadUInt16(font, faceOffset + 4);
        var cmapOffset = -1;
        for (var index = 0; index < tableCount; index++)
        {
            var record = faceOffset + 12 + index * 16;
            if (ReadTag(font, record) == "cmap")
            {
                cmapOffset = checked((int)ReadUInt32(font, record + 8));
                break;
            }
        }
        if (cmapOffset < 0) throw new InvalidDataException("Font has no cmap table.");
        var subtableCount = ReadUInt16(font, cmapOffset + 2);
        var result = new HashSet<int>();
        for (var index = 0; index < subtableCount; index++)
        {
            var record = cmapOffset + 4 + index * 8;
            var subtable = cmapOffset + checked((int)ReadUInt32(font, record + 4));
            var format = ReadUInt16(font, subtable);
            if (format == 4) ReadFormat4(font, subtable, result);
            else if (format == 12) ReadFormat12(font, subtable, result);
        }
        return result;
    }

    private static void ReadFormat12(byte[] font, int offset, HashSet<int> result)
    {
        var groups = ReadUInt32(font, offset + 12);
        for (var index = 0u; index < groups; index++)
        {
            var record = offset + 16 + checked((int)index * 12);
            var start = ReadUInt32(font, record);
            var end = ReadUInt32(font, record + 4);
            if (end < start || end > 0x10FFFF || end - start > 0x20000) continue;
            for (var codePoint = start; codePoint <= end; codePoint++)
                result.Add(checked((int)codePoint));
        }
    }

    private static void ReadFormat4(byte[] font, int offset, HashSet<int> result)
    {
        var segCount = ReadUInt16(font, offset + 6) / 2;
        var endCodes = offset + 14;
        var startCodes = endCodes + segCount * 2 + 2;
        for (var index = 0; index < segCount; index++)
        {
            var start = ReadUInt16(font, startCodes + index * 2);
            var end = ReadUInt16(font, endCodes + index * 2);
            if (end < start || end == 0xFFFF) continue;
            for (var codePoint = start; codePoint <= end; codePoint++) result.Add(codePoint);
        }
    }

    private static ushort ReadUInt16(byte[] data, int offset)
    {
        if (offset < 0 || offset + 2 > data.Length) throw new InvalidDataException("Font table is truncated.");
        return (ushort)((data[offset] << 8) | data[offset + 1]);
    }

    private static uint ReadUInt32(byte[] data, int offset)
    {
        if (offset < 0 || offset + 4 > data.Length) throw new InvalidDataException("Font table is truncated.");
        return ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16)
               | ((uint)data[offset + 2] << 8) | data[offset + 3];
    }

    private static string ReadTag(byte[] data, int offset)
    {
        if (offset < 0 || offset + 4 > data.Length) throw new InvalidDataException("Font tag is truncated.");
        return Encoding.ASCII.GetString(data, offset, 4);
    }
}
