using System.Text.Json;
using System.Text.RegularExpressions;
using SpaceSimLocalizer.Core;

return await RunAsync(args);

static async Task<int> RunAsync(string[] args)
{
    try
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        switch (command)
        {
            case "scan":
            {
                var game = Require(args, 1, "game directory");
                var report = GameScanner.Scan(game);
                Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                return report.Supported ? 0 : 2;
            }
            case "export-po":
            {
                var game = Require(args, 1, "game directory");
                var output = Require(args, 2, "output directory");
                var locale = args.Length > 3 ? args[3] : "zh-CN";
                Directory.CreateDirectory(output);
                var catalogs = GameScanner.CreateCatalogs(game, locale);
                catalogs.Exe.Write(Path.Combine(output, "exe.po"));
                catalogs.Assets.Write(Path.Combine(output, "assets.po"));
                Console.WriteLine($"Exported {catalogs.Exe.Entries.Count} EXE and {catalogs.Assets.Entries.Count} asset strings.");
                return 0;
            }
            case "build-pack":
            {
                var source = Require(args, 1, "language pack source directory");
                var output = Require(args, 2, "output .sslpack");
                var manifest = JsonSerializer.Deserialize<LanguagePackManifest>(
                    File.ReadAllText(Path.Combine(source, "manifest.json")),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidDataException("Invalid manifest.json.");
                LanguagePack.Build(
                    output,
                    manifest,
                    Path.Combine(source, "exe.po"),
                    Path.Combine(source, "assets.po"),
                    Optional(source, "glossary.json"),
                    manifest.Font is null ? null : Optional(source, manifest.Font.File),
                    Optional(source, "LICENSE.txt"),
                    Optional(source, "exe-refs.json"),
                    Optional(source, "translation-methods.json"),
                    Optional(source, "display-aliases.json"));
                Console.WriteLine($"Built {output}");
                return 0;
            }
            case "prepare-locale":
            {
                var input = Require(args, 1, "approved source PO");
                var output = Require(args, 2, "output PO");
                var locale = Require(args, 3, "target locale");
                var source = PoCatalog.Read(input);
                var target = new PoCatalog { Language = locale };
                target.Entries.AddRange(source.Entries
                    .Where(entry =>
                        !entry.Fuzzy
                        && !string.IsNullOrWhiteSpace(entry.Translation)
                        && !string.Equals(entry.Source, entry.Translation,
                            StringComparison.Ordinal))
                    .Select(entry => entry with { Translation = "", Fuzzy = true }));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                target.Write(output);
                Console.WriteLine(
                    $"Prepared {target.Entries.Count} approved entries for {locale}.");
                return 0;
            }
            case "export-glyphs":
            {
                var source = Require(args, 1, "language pack source directory");
                var output = Require(args, 2, "glyph text output");
                var characters = new SortedSet<char>(
                    Enumerable.Range(0x20, 0x7F - 0x20).Select(value => (char)value));
                foreach (var poName in new[] { "exe.po", "assets.po" })
                {
                    var catalog = PoCatalog.Read(Path.Combine(source, poName));
                    foreach (var entry in catalog.Entries.Where(entry =>
                                 !entry.Fuzzy && !string.IsNullOrWhiteSpace(entry.Translation)))
                        foreach (var character in entry.Translation)
                            characters.Add(character);
                }
                var aliasPath = Path.Combine(source, "display-aliases.json");
                if (File.Exists(aliasPath))
                {
                    var aliases = JsonSerializer.Deserialize<DisplayAliasDocument>(
                        File.ReadAllText(aliasPath),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (aliases is not null)
                        foreach (var alias in aliases.Aliases)
                            foreach (var character in alias.Translation)
                                characters.Add(character);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                File.WriteAllText(output, new string(characters.ToArray()),
                    new System.Text.UTF8Encoding(false));
                Console.WriteLine($"Exported {characters.Count} glyph characters.");
                return 0;
            }
            case "build-exe-refs":
            {
                var game = Require(args, 1, "game directory");
                var poPath = Require(args, 2, "EXE PO path");
                var output = Require(args, 3, "output exe-refs.json");
                var classificationPath = args.Length > 4 ? args[4] : null;
                BuildExeReferenceMap(game, poPath, output, classificationPath);
                Console.WriteLine($"Built {output}");
                return 0;
            }
            case "promote-mixed-ui":
            {
                var sourcePath = Require(args, 1, "fully translated EXE PO");
                var targetPath = Require(args, 2, "safe EXE PO");
                var classificationPath = Require(args, 3, "UI classification JSON");
                var count = PromoteMixedUi(sourcePath, targetPath, classificationPath);
                Console.WriteLine($"Promoted {count} mixed-reference UI translations.");
                return 0;
            }
            case "locate-text":
            {
                var game = Require(args, 1, "game directory");
                if (args.Length < 3) throw new ArgumentException("Provide at least one text value.");
                var image = PeImage.Open(Path.Combine(game, "SpaceSim.exe"));
                var result = args.Skip(2).Select(text => new
                {
                    text,
                    occurrences = image.FindUtf8Occurrences(text).Select(hit => new
                    {
                        rva = $"0x{hit.Rva:X8}",
                        section = hit.Section,
                        rip_references = image.FindRipRelativeLeaReferences(hit.Rva)
                            .Select(rva => $"0x{rva:X8}"),
                        absolute_references = image.FindAbsolutePointerReferences(hit.Rva)
                            .Select(rva => $"0x{rva:X8}")
                    })
                });
                Console.WriteLine(JsonSerializer.Serialize(result,
                    new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "unpack":
            {
                var input = Require(args, 1, "assets.data path");
                var output = Path.GetFullPath(Require(args, 2, "output directory"));
                Directory.CreateDirectory(output);
                var archive = PackArchive.Read(input);
                foreach (var entry in archive.Entries)
                {
                    var destination = Path.GetFullPath(Path.Combine(
                        output, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(output + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Unsafe archive path: {entry.Path}");
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.WriteAllBytes(destination, entry.Data);
                }
                Console.WriteLine($"Extracted {archive.Entries.Count} entries.");
                return 0;
            }
            case "build-method-map":
            {
                var source = Require(args, 1, "language pack source directory");
                var output = Require(args, 2, "output translation-methods.json");
                var exe = PoCatalog.Read(Path.Combine(source, "exe.po"));
                var assets = PoCatalog.Read(Path.Combine(source, "assets.po"));
                var entries = new List<TranslationMethodEntry>();
                entries.AddRange(exe.Entries.Select(entry => new TranslationMethodEntry
                {
                    Context = entry.Context,
                    Method = TranslationMethods.ExeReferenceScoped,
                    Status = string.IsNullOrWhiteSpace(entry.Translation)
                             || string.Equals(entry.Source, entry.Translation, StringComparison.Ordinal)
                        ? "untranslated"
                        : "supported",
                    Note = "Only reference sites listed in exe-refs.json are redirected."
                }));
                entries.AddRange(assets.Entries.Select(entry => new TranslationMethodEntry
                {
                    Context = entry.Context,
                    Method = entry.Context.EndsWith("#/", StringComparison.Ordinal)
                        ? TranslationMethods.AssetWholeText
                        : TranslationMethods.AssetVisibleJson,
                    Status = string.IsNullOrWhiteSpace(entry.Translation) ? "untranslated" : "supported",
                    Note = "Storage identifiers and enum values are not translated."
                }));
                var aliasesPath = Path.Combine(source, "display-aliases.json");
                if (File.Exists(aliasesPath))
                {
                    var aliases = TranslationMethods.ReadAliases(aliasesPath);
                    entries.AddRange(aliases.Aliases.Select(alias => new TranslationMethodEntry
                    {
                        Context = $"runtime:{alias.Scope}:{alias.Source}",
                        Method = TranslationMethods.RuntimeDisplayAlias,
                        Status = "catalogued",
                        Note = "Display translation is separate from the preserved storage value."
                    }));
                }
                File.WriteAllText(output, JsonSerializer.Serialize(
                    new TranslationMethodDocument { Entries = entries },
                    new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"Wrote {entries.Count} translation-method records.");
                return 0;
            }
            case "audit-ui":
            {
                var game = Require(args, 1, "game directory");
                var screenshots = Require(args, 2, "screenshots directory");
                var output = Require(args, 3, "output audit JSON");
                var report = QualityAndAudit.AuditScreenshots(game, screenshots);
                QualityAndAudit.WriteJson(output, report);
                var residual = report.Screenshots.Sum(item =>
                    item.ResidualEnglish.Count + item.ReplacementMarkers.Count);
                Console.WriteLine(
                    $"Audited {report.Screenshots.Count} screenshot(s); found {residual} review item(s).");
                return residual == 0 && report.Screenshots.All(item =>
                    string.IsNullOrWhiteSpace(item.Error)) ? 0 : 4;
            }
            case "build-display-aliases":
            {
                var game = Require(args, 1, "game directory");
                var reviewPath = Require(args, 2, "UI review JSON");
                var output = Require(args, 3, "output display-aliases.json");
                var review = QualityAndAudit.ReadReview(reviewPath);
                var aliases = DisplayAliasBuilder.Build(game, review);
                QualityAndAudit.WriteJson(output, aliases);
                Console.WriteLine(
                    $"Built {aliases.Aliases.Count} aliases; " +
                    $"{aliases.Aliases.Count(alias => alias.PatchType == "direct-reference")} connected.");
                return 0;
            }
            case "coverage":
            {
                var source = Require(args, 1, "language pack source directory");
                var reviewPath = Require(args, 2, "UI review JSON");
                var quality = QualityAndAudit.CalculateQuality(
                    source, QualityAndAudit.ReadReview(reviewPath));
                if (args.Contains("--json", StringComparer.OrdinalIgnoreCase))
                    Console.WriteLine(JsonSerializer.Serialize(quality,
                        new JsonSerializerOptions { WriteIndented = true }));
                else
                {
                    Console.WriteLine(
                        quality.Translated == quality.VisibleTotal
                            ? "Localization: complete"
                            : "Localization: incomplete");
                    Console.WriteLine(
                        $"Translated: {quality.Translated}; untranslated: " +
                        $"{quality.VisibleTotal - quality.Translated}");
                    Console.WriteLine(
                        $"Display aliases: {quality.AliasConnected} localized; " +
                        $"{quality.AliasTotal - quality.AliasConnected} untranslated");
                    Console.WriteLine(
                        quality.FontCovered == quality.FontRequired
                            ? "Font: complete"
                            : $"Font: missing {quality.FontRequired - quality.FontCovered} glyph(s)");
                }
                return quality.Translated == quality.VisibleTotal
                       && quality.FontCovered == quality.FontRequired
                       && quality.AliasConnected == quality.AliasTotal ? 0 : 5;
            }
            case "review-scaffold":
            {
                var source = Require(args, 1, "language pack source directory");
                var output = Require(args, 2, "output UI review JSON");
                var review = QualityAndAudit.CreateReviewScaffold(
                    source, SupportedGame.BuildId);
                QualityAndAudit.WriteJson(output, review);
                Console.WriteLine($"Created {review.Items.Count} stable UI review item(s).");
                return 0;
            }
            case "diagnostic-export":
            {
                var game = Require(args, 1, "game directory");
                var output = Require(args, 2, "output diagnostic JSON");
                var pack = ReadStringOption(args, "--pack");
                var installer = new SafeInstaller(ReadStringOption(args, "--state-root"));
                var report = installer.CreateDiagnostic(game, pack);
                QualityAndAudit.WriteJson(output, report);
                Console.WriteLine($"Diagnostic report written to {Path.GetFullPath(output)}");
                return report.VerificationErrors.Count == 0 ? 0 : 3;
            }
            case "apply":
            {
                var game = Require(args, 1, "game directory");
                var pack = Require(args, 2, "language pack");
                var result = new SafeInstaller(ReadStringOption(args, "--state-root"))
                    .Apply(game, pack);
                Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "verify":
            {
                var game = Require(args, 1, "game directory");
                var installer = new SafeInstaller(ReadStringOption(args, "--state-root"));
                var failures = installer.Verify(game).ToList();
                var packPath = ReadStringOption(args, "--pack");
                DiagnosticReport? diagnostic = null;
                if (packPath is not null)
                {
                    diagnostic = installer.CreateDiagnostic(game, packPath);
                    if (diagnostic.FontMissingGlyphs.Count > 0)
                        failures.Add(
                            $"Language-pack font is missing {diagnostic.FontMissingGlyphs.Count} required glyph(s).");
                }
                if (args.Contains("--json", StringComparer.OrdinalIgnoreCase))
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        game_directory = Path.GetFullPath(game),
                        valid = failures.Count == 0,
                        errors = failures,
                        language_pack = diagnostic
                    }, new JsonSerializerOptions { WriteIndented = true }));
                    return failures.Count == 0 ? 0 : 3;
                }
                if (failures.Count == 0)
                {
                    Console.WriteLine("Verification passed.");
                    return 0;
                }
                foreach (var failure in failures) Console.Error.WriteLine(failure);
                return 3;
            }
            case "restore":
            {
                var game = Require(args, 1, "game directory");
                new SafeInstaller(ReadStringOption(args, "--state-root")).Restore(game);
                Console.WriteLine("Original game files restored.");
                return 0;
            }
            case "credential-set":
            {
                var name = Require(args, 1, "credential name");
                if (!Console.IsInputRedirected) Console.Write("API key: ");
                var key = Console.IsInputRedirected
                    ? (Console.In.ReadLine() ?? "")
                    : ReadSecret();
                if (string.IsNullOrWhiteSpace(key))
                    throw new ArgumentException("API key is empty.");
                WindowsCredentialStore.Save("SpaceSimLocalizer/" + name, key);
                if (!Console.IsInputRedirected) Console.WriteLine();
                Console.WriteLine("Credential saved in Windows Credential Manager.");
                return 0;
            }
            case "translate-ai":
            {
                var poPath = Require(args, 1, "PO path");
                var baseUrl = Require(args, 2, "base URL");
                var model = Require(args, 3, "model");
                var credential = Require(args, 4, "credential name");
                var key = WindowsCredentialStore.Read("SpaceSimLocalizer/" + credential)
                    ?? throw new InvalidOperationException("Credential was not found.");
                var catalog = PoCatalog.Read(poPath);
                var pending = catalog.Entries.Where(e => string.IsNullOrWhiteSpace(e.Translation)).Take(50).ToArray();
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                var translator = new OpenAiCompatibleTranslator(http, baseUrl, model, key);
                var drafts = await translator.TranslateDraftsAsync(
                    pending.Select(e => e.Source).ToArray(), catalog.Language);
                var map = pending.Select((entry, i) => (entry.Context, Draft: drafts[i]))
                    .ToDictionary(x => x.Context, x => x.Draft, StringComparer.Ordinal);
                var revised = catalog.Entries.Select(e => map.TryGetValue(e.Context, out var draft)
                    ? e with { Translation = draft, Fuzzy = true }
                    : e).ToArray();
                catalog.Entries.Clear();
                catalog.Entries.AddRange(revised);
                catalog.Write(poPath);
                Console.WriteLine($"Added {drafts.Count} fuzzy AI drafts for review.");
                return 0;
            }
            case "translate-ai-all":
            {
                var poPath = Require(args, 1, "PO path");
                var baseUrl = Require(args, 2, "base URL");
                var model = Require(args, 3, "model");
                var credential = Require(args, 4, "credential name");
                var approve = args.Contains("--approve", StringComparer.OrdinalIgnoreCase);
                var batchSize = ReadIntOption(args, "--batch", 30, 1, 100);
                var key = WindowsCredentialStore.Read("SpaceSimLocalizer/" + credential)
                    ?? throw new InvalidOperationException("Credential was not found.");
                var glossaryPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(poPath))!, "glossary.json");
                var glossary = File.Exists(glossaryPath)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(glossaryPath))
                    : null;
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                var translator = new OpenAiCompatibleTranslator(http, baseUrl, model, key);
                var completed = await TranslateAllAsync(
                    poPath, translator, glossary, batchSize, approve);
                Console.WriteLine($"Translated {completed} entries. Approved={approve}.");
                return 0;
            }
            case "polish-ai-pool":
            {
                var inputPath = Require(args, 1, "input PO path");
                var outputPath = Require(args, 2, "output review PO path");
                var baseUrl = Require(args, 3, "base URL");
                var model = Require(args, 4, "model");
                var credential = Require(args, 5, "credential name");
                var workers = ReadIntOption(args, "--workers", 4, 1, 16);
                var batchSize = ReadIntOption(args, "--batch", 16, 1, 50);
                var limit = ReadIntOption(args, "--limit", 80, 1, 10000);
                var key = WindowsCredentialStore.Read("SpaceSimLocalizer/" + credential)
                    ?? throw new InvalidOperationException("Credential was not found.");
                var source = PoCatalog.Read(inputPath);
                var candidates = source.Entries
                    .Where(entry => !entry.Fuzzy
                                    && !string.IsNullOrWhiteSpace(entry.Translation)
                                    && !string.Equals(entry.Source, entry.Translation,
                                        StringComparison.Ordinal))
                    .Where(entry => entry.Translation.Length >= 8)
                    .Take(limit).ToArray();
                var glossaryPath = Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(inputPath))!, "glossary.json");
                var glossary = File.Exists(glossaryPath)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(
                        File.ReadAllText(glossaryPath))
                    : null;
                var proposals = await PolishWithPoolAsync(
                    candidates, source.Language, baseUrl, model, key,
                    glossary, workers, batchSize);
                var review = new PoCatalog { Language = source.Language };
                review.Entries.AddRange(candidates
                    .Where(entry => proposals.TryGetValue(entry.Context, out var polished)
                                    && !string.Equals(polished, entry.Translation,
                                        StringComparison.Ordinal))
                    .Select(entry => entry with
                    {
                        Translation = proposals[entry.Context],
                        Fuzzy = true,
                        Comments =
                        [
                            $"DeepSeek model:{model}",
                            $"Previous translation:{entry.Translation}"
                        ]
                    }));
                TranslationValidator.ThrowIfInvalid(review.Entries);
                review.Write(outputPath);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    provider = "DeepSeek/OpenAI-compatible",
                    model,
                    workers,
                    examined = candidates.Length,
                    proposed = review.Entries.Count,
                    output = Path.GetFullPath(outputPath)
                }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "review-ai-pool":
            {
                var basePath = Require(args, 1, "base PO path");
                var proposalPath = Require(args, 2, "proposal PO path");
                var outputPath = Require(args, 3, "reviewed PO path");
                var baseUrl = Require(args, 4, "base URL");
                var model = Require(args, 5, "model");
                var credential = Require(args, 6, "credential name");
                var workers = ReadIntOption(args, "--workers", 2, 1, 16);
                var batchSize = ReadIntOption(args, "--batch", 12, 1, 50);
                var votes = ReadIntOption(args, "--votes", 3, 2, 7);
                var key = WindowsCredentialStore.Read("SpaceSimLocalizer/" + credential)
                    ?? throw new InvalidOperationException("Credential was not found.");
                var baseCatalog = PoCatalog.Read(basePath);
                var proposal = PoCatalog.Read(proposalPath);
                var baseByContext = baseCatalog.ByContext();
                var candidates = proposal.Entries.Where(entry =>
                        baseByContext.ContainsKey(entry.Context))
                    .Select(entry => (
                        Base: baseByContext[entry.Context],
                        Proposal: entry))
                    .ToArray();
                var glossaryPath = Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(basePath))!, "glossary.json");
                var glossary = File.Exists(glossaryPath)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(
                        File.ReadAllText(glossaryPath))
                    : null;
                var reviewed = await ReviewWithConsensusAsync(
                    candidates, baseCatalog.Language, baseUrl, model, key,
                    glossary, workers, batchSize, votes);
                var output = new PoCatalog { Language = baseCatalog.Language };
                output.Entries.AddRange(candidates
                    .Where(item => reviewed.TryGetValue(
                                       item.Base.Context, out var final)
                                   && !string.Equals(final, item.Base.Translation,
                                       StringComparison.Ordinal))
                    .Select(item => item.Base with
                    {
                        Translation = reviewed[item.Base.Context],
                        Fuzzy = true,
                        Comments =
                        [
                            $"DeepSeek proposal+review model:{model}",
                            $"Previous translation:{item.Base.Translation}",
                            $"First proposal:{item.Proposal.Translation}"
                        ]
                    }));
                TranslationValidator.ThrowIfInvalid(output.Entries);
                output.Write(outputPath);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    provider = "DeepSeek/OpenAI-compatible",
                    model,
                    reviewer_workers = workers,
                    votes_per_entry = votes,
                    reviewed = candidates.Length,
                    accepted_or_repaired = output.Entries.Count,
                    rejected = candidates.Length - output.Entries.Count,
                    output = Path.GetFullPath(outputPath)
                }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "review-ai-working-diff":
            {
                var poPath = Require(args, 1, "working PO path");
                var outputPath = Require(args, 2, "reviewed PO path");
                var baseUrl = Require(args, 3, "base URL");
                var model = Require(args, 4, "model");
                var credential = Require(args, 5, "credential name");
                var workers = ReadIntOption(args, "--workers", 4, 1, 16);
                var batchSize = ReadIntOption(args, "--batch", 12, 1, 50);
                var votes = ReadIntOption(args, "--votes", 3, 2, 7);
                var key = WindowsCredentialStore.Read("SpaceSimLocalizer/" + credential)
                    ?? throw new InvalidOperationException("Credential was not found.");
                var current = PoCatalog.Read(poPath);
                var baseline = ReadGitHeadCatalog(poPath);
                var baselineByContext = baseline.ByContext();
                var changed = current.Entries.Where(entry =>
                        baselineByContext.TryGetValue(entry.Context, out var old)
                        && !string.Equals(entry.Translation, old.Translation,
                            StringComparison.Ordinal))
                    .Select(entry => (
                        Base: baselineByContext[entry.Context],
                        Proposal: entry))
                    .ToArray();
                var glossaryPath = Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(poPath))!, "glossary.json");
                var glossary = File.Exists(glossaryPath)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(
                        File.ReadAllText(glossaryPath))
                    : null;
                var reviewed = await ReviewWithConsensusAsync(
                    changed, current.Language, baseUrl, model, key,
                    glossary, workers, batchSize, votes);
                var output = new PoCatalog { Language = current.Language };
                output.Entries.AddRange(changed
                    .Where(item => reviewed.TryGetValue(item.Base.Context, out var final)
                                   && string.Equals(final, item.Proposal.Translation,
                                       StringComparison.Ordinal))
                    .Select(item => item.Proposal with
                    {
                        Fuzzy = true,
                        Comments =
                        [
                            $"DeepSeek working-diff consensus model:{model}; votes:{votes}",
                            $"Previous translation:{item.Base.Translation}"
                        ]
                    }));
                TranslationValidator.ThrowIfInvalid(output.Entries);
                output.Write(outputPath);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    provider = "DeepSeek/OpenAI-compatible",
                    model,
                    changed = changed.Length,
                    accepted_unchanged = output.Entries.Count,
                    rejected_or_repaired = changed.Length - output.Entries.Count,
                    output = Path.GetFullPath(outputPath)
                }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "apply-ai-consensus":
            {
                var workingPath = Require(args, 1, "working PO path");
                var consensusPath = Require(args, 2, "DeepSeek consensus PO path");
                var outputPath = Require(args, 3, "output PO path");
                var baseline = ReadGitHeadCatalog(workingPath);
                var consensus = PoCatalog.Read(consensusPath);
                var consensusByContext = consensus.ByContext();
                var merged = new PoCatalog { Language = baseline.Language };
                merged.Entries.AddRange(baseline.Entries.Select(entry =>
                    consensusByContext.TryGetValue(entry.Context, out var accepted)
                        ? entry with
                        {
                            Translation = accepted.Translation,
                            Fuzzy = false,
                            Comments = entry.Comments
                        }
                        : entry));
                TranslationValidator.ThrowIfInvalid(merged.Entries);
                merged.Write(outputPath);
                Console.WriteLine(
                    $"Applied {consensus.Entries.Count} DeepSeek consensus translation(s); " +
                    $"reverted all other working changes to Git HEAD.");
                return 0;
            }
            case "analyze-ai-json":
            {
                var inputPath = Require(args, 1, "input JSON path");
                var outputPath = Require(args, 2, "output JSON path");
                var baseUrl = Require(args, 3, "base URL");
                var model = Require(args, 4, "model");
                var credential = Require(args, 5, "credential name");
                var instruction = Require(args, 6, "analysis instruction");
                var workers = ReadIntOption(args, "--workers", 4, 1, 16);
                var key = WindowsCredentialStore.Read("SpaceSimLocalizer/" + credential)
                          ?? throw new InvalidOperationException("Credential was not found.");
                var items = JsonSerializer.Deserialize<List<JsonElement>>(
                                File.ReadAllText(inputPath))
                            ?? throw new InvalidDataException("Input JSON must be an array.");
                using var gate = new SemaphoreSlim(workers);
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
                var translator = new OpenAiCompatibleTranslator(http, baseUrl, model, key);
                var results = await Task.WhenAll(items.Select(async (item, index) =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        var analysis = await translator.AnalyzeJsonAsync(
                            instruction, item.GetRawText());
                        return new { index, input = item, analysis };
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));
                Directory.CreateDirectory(Path.GetDirectoryName(
                    Path.GetFullPath(outputPath))!);
                File.WriteAllText(outputPath, JsonSerializer.Serialize(
                    results.OrderBy(result => result.index),
                    new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine(
                    $"Analyzed {results.Length} JSON item(s) with {model} " +
                    $"using {workers} worker(s).");
                return 0;
            }
            case "approve-po":
            {
                var poPath = Require(args, 1, "PO path");
                var catalog = PoCatalog.Read(poPath);
                TranslationValidator.ThrowIfInvalid(catalog.Entries);
                var revised = catalog.Entries.Select(e =>
                    !string.IsNullOrWhiteSpace(e.Translation) ? e with { Fuzzy = false } : e).ToArray();
                catalog.Entries.Clear();
                catalog.Entries.AddRange(revised);
                catalog.Write(poPath);
                Console.WriteLine($"Approved {revised.Count(e => !string.IsNullOrWhiteSpace(e.Translation))} validated translations.");
                return 0;
            }
            case "sanitize-exe-po":
            {
                var poPath = Require(args, 1, "EXE PO path");
                var catalog = PoCatalog.Read(poPath);
                var excluded = PeTextSafety.Sanitize(catalog);
                TranslationValidator.ThrowIfInvalid(catalog.Entries);
                catalog.Write(poPath);
                Console.WriteLine($"Preserved {excluded} likely internal strings; {catalog.Entries.Count - excluded} remain translated candidates.");
                return 0;
            }
            case "sanitize-exe-po-profile":
            {
                var input = Require(args, 1, "input EXE PO path");
                var output = Require(args, 2, "output EXE PO path");
                var exeHash = Require(args, 3, "pristine EXE SHA-256");
                var catalog = PoCatalog.Read(input);
                var allowed = PePatchSafetyProfile.GetRequired(exeHash);
                var excluded = PeTextSafety.Sanitize(catalog, allowed);
                TranslationValidator.ThrowIfInvalid(catalog.Entries);
                catalog.Write(output);
                var translated = catalog.Entries.Count(e =>
                    !e.Fuzzy
                    && !string.IsNullOrWhiteSpace(e.Translation)
                    && !string.Equals(e.Source, e.Translation, StringComparison.Ordinal));
                Console.WriteLine(
                    $"Safety profile preserved {excluded} entries; {translated} verified UI translations remain.");
                return 0;
            }
            case "subset-po":
            {
                var input = Require(args, 1, "input PO path");
                var output = Require(args, 2, "output PO path");
                if (!int.TryParse(Require(args, 3, "start index"), out var start) || start < 0)
                    throw new ArgumentException("Start index must be a non-negative integer.");
                if (!int.TryParse(Require(args, 4, "count"), out var count) || count < 0)
                    throw new ArgumentException("Count must be a non-negative integer.");
                var source = PoCatalog.Read(input);
                var candidates = source.Entries
                    .Where(e => !e.Fuzzy
                                && !string.IsNullOrWhiteSpace(e.Translation)
                                && !string.Equals(e.Source, e.Translation, StringComparison.Ordinal))
                    .ToArray();
                var subset = new PoCatalog { Language = source.Language };
                subset.Entries.AddRange(candidates.Skip(start).Take(count));
                subset.Write(output);
                Console.WriteLine($"Wrote {subset.Entries.Count} of {candidates.Length} patch candidates.");
                return 0;
            }
            default:
                throw new ArgumentException($"Unknown command '{command}'.");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"ERROR: {ex.Message}");
        return 1;
    }
}

static async Task<int> TranslateAllAsync(
    string poPath,
    OpenAiCompatibleTranslator translator,
    IReadOnlyDictionary<string, string>? glossary,
    int batchSize,
    bool approve)
{
    var translatedCount = 0;
    while (true)
    {
        var catalog = PoCatalog.Read(poPath);
        var existingBySource = catalog.Entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Translation))
            .GroupBy(e => e.Source, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Translation, StringComparer.Ordinal);

        var propagated = false;
        var current = catalog.Entries.ToArray();
        for (var i = 0; i < current.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(current[i].Translation)
                && ShouldKeepSource(current[i].Source))
            {
                current[i] = current[i] with { Translation = current[i].Source, Fuzzy = false };
                propagated = true;
                translatedCount++;
            }
            else if (string.IsNullOrWhiteSpace(current[i].Translation)
                && existingBySource.TryGetValue(current[i].Source, out var known))
            {
                current[i] = current[i] with { Translation = known, Fuzzy = !approve };
                propagated = true;
                translatedCount++;
            }
        }
        if (propagated)
        {
            catalog.Entries.Clear();
            catalog.Entries.AddRange(current);
            catalog.Write(poPath);
        }

        var pendingSources = current
            .Where(e => string.IsNullOrWhiteSpace(e.Translation))
            .Select(e => e.Source)
            .Distinct(StringComparer.Ordinal)
            .Take(batchSize)
            .ToArray();
        if (pendingSources.Length == 0)
            return translatedCount;

        IReadOnlyList<string>? drafts = null;
        Exception? lastError = null;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                drafts = await translator.TranslateDraftsAsync(
                    pendingSources, catalog.Language, glossary);
                break;
            }
            catch (Exception ex) when (attempt < 5)
            {
                lastError = ex;
                Console.Error.WriteLine($"Batch failed ({attempt}/5): {ex.Message}");
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)));
            }
        }
        if (drafts is null)
            throw new InvalidOperationException("Translation batch failed after 5 attempts.", lastError);

        var translatedBySource = pendingSources
            .Select((source, i) => (source, translation: drafts[i]))
            .ToDictionary(x => x.source, x => x.translation, StringComparer.Ordinal);
        catalog = PoCatalog.Read(poPath);
        current = catalog.Entries.ToArray();
        var batchApplied = 0;
        for (var i = 0; i < current.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(current[i].Translation)
                && translatedBySource.TryGetValue(current[i].Source, out var translated))
            {
                current[i] = current[i] with { Translation = translated, Fuzzy = !approve };
                batchApplied++;
            }
        }
        TranslationValidator.ThrowIfInvalid(current);
        catalog.Entries.Clear();
        catalog.Entries.AddRange(current);
        catalog.Write(poPath);
        translatedCount += batchApplied;
        var remaining = current.Count(e => string.IsNullOrWhiteSpace(e.Translation));
        Console.WriteLine($"Saved batch: +{batchApplied}, remaining {remaining}");
    }
}

static async Task<Dictionary<string, string>> PolishWithPoolAsync(
    IReadOnlyList<TranslationEntry> entries,
    string targetLanguage,
    string baseUrl,
    string model,
    string apiKey,
    IReadOnlyDictionary<string, string>? glossary,
    int workers,
    int batchSize)
{
    var batches = entries.Chunk(batchSize).ToArray();
    var queue = new System.Collections.Concurrent.ConcurrentQueue<TranslationEntry[]>(batches);
    var result = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(
        StringComparer.Ordinal);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30));
    var tasks = Enumerable.Range(0, Math.Min(workers, batches.Length)).Select(async worker =>
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var translator = new OpenAiCompatibleTranslator(http, baseUrl, model, apiKey);
        while (queue.TryDequeue(out var batch))
        {
            var polished = await translator.PolishDraftsAsync(
                batch.Select(entry => (entry.Source, entry.Translation)).ToArray(),
                targetLanguage, glossary, cancellation.Token);
            for (var index = 0; index < batch.Length; index++)
                result[batch[index].Context] = polished[index];
            Console.Error.WriteLine(
                $"DeepSeek worker {worker + 1}: completed {batch.Length} entries.");
        }
    });
    await Task.WhenAll(tasks);
    return result.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
}

static async Task<Dictionary<string, string>> ReviewWithPoolAsync(
    IReadOnlyList<(TranslationEntry Base, TranslationEntry Proposal)> entries,
    string targetLanguage,
    string baseUrl,
    string model,
    string apiKey,
    IReadOnlyDictionary<string, string>? glossary,
    int workers,
    int batchSize)
{
    var batches = entries.Chunk(batchSize).ToArray();
    var queue = new System.Collections.Concurrent.ConcurrentQueue<
        (TranslationEntry Base, TranslationEntry Proposal)[]>(batches);
    var result = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(
        StringComparer.Ordinal);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30));
    var tasks = Enumerable.Range(0, Math.Min(workers, batches.Length)).Select(async worker =>
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var reviewer = new OpenAiCompatibleTranslator(http, baseUrl, model, apiKey);
        while (queue.TryDequeue(out var batch))
        {
            var reviewed = await reviewer.ReviewPolishDraftsAsync(
                batch.Select(item => (
                    item.Base.Source,
                    item.Base.Translation,
                    item.Proposal.Translation)).ToArray(),
                targetLanguage, glossary, cancellation.Token);
            for (var index = 0; index < batch.Length; index++)
                result[batch[index].Base.Context] = reviewed[index];
            Console.Error.WriteLine(
                $"DeepSeek reviewer {worker + 1}: completed {batch.Length} entries.");
        }
    });
    await Task.WhenAll(tasks);
    return result.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
}

static PoCatalog ReadGitHeadCatalog(string workingPath)
{
    var fullPath = Path.GetFullPath(workingPath);
    var directory = new DirectoryInfo(Path.GetDirectoryName(fullPath)!);
    while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, ".git")))
        directory = directory.Parent;
    if (directory is null)
        throw new DirectoryNotFoundException("Git repository root was not found.");
    var relative = Path.GetRelativePath(directory.FullName, fullPath)
        .Replace(Path.DirectorySeparatorChar, '/');
    var start = new System.Diagnostics.ProcessStartInfo("git")
    {
        WorkingDirectory = directory.FullName,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };
    start.ArgumentList.Add("show");
    start.ArgumentList.Add($"HEAD:{relative}");
    using var process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("Could not start git.");
    var text = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"git show failed: {error.Trim()}");
    return PoCatalog.Parse(text);
}

static async Task<Dictionary<string, string>> ReviewWithConsensusAsync(
    IReadOnlyList<(TranslationEntry Base, TranslationEntry Proposal)> entries,
    string targetLanguage,
    string baseUrl,
    string model,
    string apiKey,
    IReadOnlyDictionary<string, string>? glossary,
    int workers,
    int batchSize,
    int votes)
{
    var allVotes = new List<Dictionary<string, string>>();
    for (var round = 0; round < votes; round++)
    {
        var result = await ReviewWithPoolAsync(
            entries, targetLanguage, baseUrl, model, apiKey,
            glossary, workers, batchSize);
        allVotes.Add(result);
        Console.Error.WriteLine($"DeepSeek consensus round {round + 1}/{votes} completed.");
    }
    var accepted = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var entry in entries)
    {
        var options = allVotes
            .Where(vote => vote.TryGetValue(entry.Base.Context, out _))
            .Select(vote => vote[entry.Base.Context])
            .GroupBy(value => value, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToArray();
        if (options.Length == 0) continue;
        var winner = options[0];
        if (winner.Count() > votes / 2)
            accepted[entry.Base.Context] = winner.Key;
        else
            accepted[entry.Base.Context] = entry.Base.Translation;
    }
    return accepted;
}

static bool ShouldKeepSource(string source)
{
    var visible = Regex.Replace(
        source,
        @"##[A-Za-z0-9_.:-]+|\{(?:[^{}]|\{\{|\}\})*\}|%(?:\d+\$)?[-+ #0]*(?:\d+|\*)?(?:\.(?:\d+|\*))?[hlLjzt]*[diuoxXfFeEgGaAcspn%]",
        "",
        RegexOptions.CultureInvariant);
    return !visible.Any(char.IsLetter);
}

static string Require(string[] args, int index, string name) =>
    args.Length > index ? args[index] : throw new ArgumentException($"Missing {name}.");

static string? Optional(string directory, string name)
{
    var path = Path.Combine(directory, name);
    return File.Exists(path) ? path : null;
}

static string? ReadStringOption(string[] args, string option)
{
    var index = Array.FindIndex(args,
        value => string.Equals(value, option, StringComparison.OrdinalIgnoreCase));
    return index >= 0
        ? Require(args, index + 1, option + " value")
        : null;
}

static string ReadSecret()
{
    var result = new System.Text.StringBuilder();
    ConsoleKeyInfo key;
    while ((key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter)
    {
        if (key.Key == ConsoleKey.Backspace && result.Length > 0) result.Length--;
        else if (!char.IsControl(key.KeyChar)) result.Append(key.KeyChar);
    }
    return result.ToString();
}

static int ReadIntOption(string[] args, string name, int defaultValue, int minimum, int maximum)
{
    var index = Array.FindIndex(args, value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
    if (index < 0) return defaultValue;
    if (index + 1 >= args.Length || !int.TryParse(args[index + 1], out var value)
        || value < minimum || value > maximum)
        throw new ArgumentException($"{name} must be between {minimum} and {maximum}.");
    return value;
}

static void BuildExeReferenceMap(
    string gameDirectory,
    string poPath,
    string output,
    string? classificationPath)
{
    var exePath = Path.Combine(gameDirectory, "SpaceSim.exe");
    var bytes = File.ReadAllBytes(exePath);
    var image = new PeImage(bytes);
    var catalog = PoCatalog.Read(poPath);
    var explicitReferences = classificationPath is null
        ? new Dictionary<uint, uint[]>()
        : ReadUiReferences(classificationPath);
    var legacyAllowed = PePatchSafetyProfile.GetRequired(GameScanner.HashFile(exePath));
    var entries = new List<(
        uint SourceRva,
        IEnumerable<ExeReferenceMap.ResolvedSite> Sites)>();
    foreach (var entry in catalog.Entries.Where(entry =>
                 !entry.Fuzzy
                 && !string.IsNullOrWhiteSpace(entry.Translation)
                 && !string.Equals(entry.Source, entry.Translation, StringComparison.Ordinal)))
    {
        if (!PeImage.TryParseContextRva(entry.Context, out var sourceRva)
            || !PeTextSafety.ShouldPatch(entry.Source))
            continue;
        IReadOnlyList<ExeReferenceMap.ResolvedSite> refs;
        if (explicitReferences.TryGetValue(sourceRva, out var selected) && selected.Length > 0)
            refs = selected.Select(reference => new ExeReferenceMap.ResolvedSite(
                ExeReferenceKind.RipLea, reference, "", "ui")).ToArray();
        else if (legacyAllowed.Contains(sourceRva))
            refs = image.FindRipRelativeLeaReferences(sourceRva)
                .Select(reference => new ExeReferenceMap.ResolvedSite(
                    ExeReferenceKind.RipLea, reference, "", "ui-only"))
                .Concat(image.FindAbsolutePointerReferences(sourceRva)
                    .Select(reference => new ExeReferenceMap.ResolvedSite(
                        ExeReferenceKind.Absolute64, reference, "", "ui-only")))
                .ToArray();
        else
            continue;
        if (refs.Count > 0)
            entries.Add((sourceRva, refs));
    }
    ExeReferenceMap.Write(output, bytes, entries);
}

static Dictionary<uint, uint[]> ReadUiReferences(string path)
{
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    var root = document.RootElement;
    var result = new Dictionary<uint, uint[]>();
    foreach (var groupName in new[] { "approved", "rejected" })
    {
        if (!root.TryGetProperty(groupName, out var group)) continue;
        foreach (var item in group.EnumerateArray())
        {
            if (!item.TryGetProperty("source_rva", out var sourceValue)
                || !TryHex(sourceValue.GetString(), out var sourceRva)
                || !item.TryGetProperty("references", out var references))
                continue;
            var selected = new List<uint>();
            foreach (var reference in references.EnumerateArray())
            {
                if (reference.ValueKind == JsonValueKind.Object)
                {
                    var classification = reference.TryGetProperty("class", out var classValue)
                        ? classValue.GetString()
                        : null;
                    if (classification is not ("ui" or "neutral")
                        || !reference.TryGetProperty("reference_rva", out var rvaValue)
                        || !TryHex(rvaValue.GetString(), out var objectRva))
                        continue;
                    selected.Add(objectRva);
                }
                else
                {
                    var value = reference.GetString() ?? "";
                    if (!value.Contains("class=ui", StringComparison.OrdinalIgnoreCase)
                        && !value.Contains("class=neutral", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var match = Regex.Match(value, @"reference_rva=(0x[0-9A-Fa-f]+)");
                    if (match.Success && TryHex(match.Groups[1].Value, out var referenceRva))
                        selected.Add(referenceRva);
                }
            }
            if (selected.Count > 0)
                result[sourceRva] = selected.Distinct().ToArray();
        }
    }
    return result;
}

static bool TryHex(string? value, out uint result)
{
    var text = value?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true
        ? value[2..]
        : value;
    return uint.TryParse(text, System.Globalization.NumberStyles.HexNumber,
        System.Globalization.CultureInfo.InvariantCulture, out result);
}

static int PromoteMixedUi(string sourcePath, string targetPath, string classificationPath)
{
    var permitted = ReadUiReferences(classificationPath).Keys.ToHashSet();
    var source = PoCatalog.Read(sourcePath);
    var target = PoCatalog.Read(targetPath);
    var sourceByContext = source.Entries.ToDictionary(entry => entry.Context, StringComparer.Ordinal);
    var revised = target.Entries.ToArray();
    var changed = 0;
    for (var index = 0; index < revised.Length; index++)
    {
        var current = revised[index];
        if (!PeImage.TryParseContextRva(current.Context, out var rva)
            || !permitted.Contains(rva)
            || !sourceByContext.TryGetValue(current.Context, out var translated)
            || translated.Fuzzy
            || string.IsNullOrWhiteSpace(translated.Translation)
            || string.Equals(translated.Source, translated.Translation, StringComparison.Ordinal))
            continue;
        if (string.Equals(current.Translation, translated.Translation, StringComparison.Ordinal)
            && !current.Fuzzy)
            continue;
        revised[index] = current with { Translation = translated.Translation, Fuzzy = false };
        changed++;
    }
    TranslationValidator.ThrowIfInvalid(revised);
    target.Entries.Clear();
    target.Entries.AddRange(revised);
    target.Write(targetPath);
    return changed;
}

static void PrintHelp()
{
    Console.WriteLine("""
SpaceSimLocalizer CLI

  scan <game-dir>
  export-po <game-dir> <output-dir> [locale]
  prepare-locale <approved-source.po> <output.po> <target-locale>
  export-glyphs <pack-source-dir> <output.txt>
  build-pack <pack-source-dir> <output.sslpack>
  build-exe-refs <game-dir> <exe.po> <output.json> [ui-classification.json]
  promote-mixed-ui <full-exe.po> <safe-exe.po> <ui-classification.json>
  locate-text <game-dir> <text> [text...]
  unpack <assets.data> <output-dir>
  build-method-map <pack-source-dir> <output.json>
  audit-ui <game-dir> <screenshots-dir> <output.json>
  build-display-aliases <game-dir> <review.json> <output.json>
  coverage <pack-source-dir> <review.json> [--json]
  review-scaffold <pack-source-dir> <output.json>
  diagnostic-export <game-dir> <output.json> [--pack <pack.sslpack>] [--state-root <directory>]
  apply <game-dir> <pack.sslpack> [--state-root <directory>]
  verify <game-dir> [--json] [--pack <pack.sslpack>] [--state-root <directory>]
  restore <game-dir> [--state-root <directory>]
  credential-set <name>
  translate-ai <po-path> <base-url> <model> <credential-name>
  translate-ai-all <po-path> <base-url> <model> <credential-name> [--batch 30] [--approve]
  polish-ai-pool <input.po> <output.po> <base-url> <model> <credential-name> [--workers 4] [--batch 16] [--limit 80]
  review-ai-pool <base.po> <proposal.po> <output.po> <base-url> <model> <credential-name> [--workers 2] [--batch 12] [--votes 3]
  review-ai-working-diff <working.po> <output.po> <base-url> <model> <credential-name> [--workers 4] [--batch 12] [--votes 3]
  apply-ai-consensus <working.po> <consensus.po> <output.po>
  analyze-ai-json <input.json> <output.json> <base-url> <model> <credential-name> <instruction> [--workers 4]
  approve-po <po-path>
  sanitize-exe-po <exe.po>
  sanitize-exe-po-profile <input.po> <output.po> <pristine-exe-sha256>
  subset-po <input.po> <output.po> <start> <count>
""");
}
