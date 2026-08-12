using System.Security.Cryptography;
using System.Text;
using System.IO.Compression;
using System.Text.Json;
using SpaceSimLocalizer.Core;

var tests = new List<(string Name, Action Test)>
{
    ("PACK round trip", PackRoundTrip),
    ("PO round trip", PoRoundTrip),
    ("Placeholder validation", PlaceholderValidation),
    ("Asset translation", AssetTranslation),
    ("Asset font injection", AssetFontInjection)
    ,("Display alias storage preservation", DisplayAliasValidation)
    ,("Multiple language-pack discovery", MultipleLanguagePackDiscovery)
    ,("Display alias schema v2 safety", DisplayAliasSchemaV2Safety)
    ,("Runtime lookup wrapper encoding", RuntimeLookupWrapperEncoding)
    ,("Display alias schema v3 safety", DisplayAliasSchemaV3Safety)
    ,("Font cmap coverage", FontCmapCoverage)
    ,("Structured UI review validation", StructuredUiReviewValidation)
    ,("Screenshot sidecar audit", ScreenshotSidecarAudit)
};

if (args.Length >= 2 && args[0] == "--game-dir")
{
    var gameDirectory = args[1];
    tests.Add(("Real assets.data byte round trip", () => RealPackRoundTrip(gameDirectory)));
    tests.Add(("Real PE scan and patch", () => RealPePatch(gameDirectory)));
    tests.Add(("Exact EXE reference patch", () => ExactReferencePatch(gameDirectory)));
    tests.Add(("Direct display alias patch", () => DirectDisplayAliasPatch(gameDirectory)));
    tests.Add(("Runtime display lookup patch", () => RuntimeDisplayLookupPatch(gameDirectory)));
    if (args.Length >= 4 && args[2] == "--integration-pack")
        tests.Add(("Safe installer apply and restore", () => SafeInstallerIntegration(gameDirectory, args[3])));
}

var failed = 0;
foreach (var (name, test) in tests)
{
    try
    {
        test();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {name}: {ex}");
    }
}
return failed == 0 ? 0 : 1;

static void PackRoundTrip()
{
    var temp = TempDirectory();
    try
    {
        var archive = new PackArchive();
        archive.Entries.Add(new PackEntry { Path = "a.txt", Data = "hello"u8.ToArray() });
        archive.Entries.Add(new PackEntry { Path = "folder/image.png", Data = new byte[] { 0x89, 0x50, 0x4E, 0x47 } });
        var first = Path.Combine(temp, "first.data");
        var second = Path.Combine(temp, "second.data");
        archive.Write(first);
        PackArchive.Read(first).Write(second);
        Assert(File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(second)), "Round trip differs.");
    }
    finally { Directory.Delete(temp, true); }
}

static void PoRoundTrip()
{
    var catalog = new PoCatalog { Language = "zh-CN" };
    catalog.Entries.Add(new TranslationEntry("exe:rva=0x1", "Save \"file\"\nNow", "保存“文件”\n现在", Comments: ["test"]));
    var temp = Path.GetTempFileName();
    try
    {
        catalog.Write(temp);
        var loaded = PoCatalog.Read(temp);
        Assert(loaded.Language == "zh-CN", "Language lost.");
        Assert(loaded.Entries.Single().Translation == "保存“文件”\n现在", "PO escaping failed.");
    }
    finally { File.Delete(temp); }
}

static void PlaceholderValidation()
{
    Assert(TranslationValidator.Validate(new TranslationEntry("x", "Mass: {} kg", "质量：{} 千克")).Count == 0, "Valid placeholder rejected.");
    Assert(TranslationValidator.Validate(new TranslationEntry("x", "Mass: {} kg", "质量：千克")).Count == 1, "Missing placeholder accepted.");
    Assert(TranslationValidator.Validate(new TranslationEntry("x", "Name##object", "名称##other")).Count == 1, "Changed ImGui ID accepted.");
    Assert(TranslationValidator.Validate(new TranslationEntry(
        "x", "in front of Earth", "在 地球前方")).Count == 1,
        "CJK internal ASCII whitespace was accepted.");
}

static void AssetTranslation()
{
    var archive = new PackArchive();
    archive.Entries.Add(new PackEntry { Path = "sims/demo.txt", Data = "A demo."u8.ToArray() });
    archive.Entries.Add(new PackEntry { Path = "sims/demo.sim", Data = """{"state":{"name":"Earth","object_type":"planet"},"script":"name='do not translate'"}"""u8.ToArray() });
    var extracted = AssetTextLocalizer.Extract(archive);
    var catalog = new PoCatalog();
    catalog.Entries.AddRange(extracted.Select(e => e with { Translation = e.Source switch { "A demo." => "演示。", "Earth" => "地球", _ => e.Source } }));
    var count = AssetTextLocalizer.Apply(archive, catalog);
    Assert(count == 2, $"Expected 2 translations, got {count}.");
    Assert(Encoding.UTF8.GetString(archive.Get("sims/demo.sim").Data).Contains("\"object_type\":\"planet\""), "Internal ID changed.");
}

static void AssetFontInjection()
{
    var archive = new PackArchive();
    archive.Entries.Add(new PackEntry { Path = "fonts/test.ttf", Data = new byte[32] });
    var font = new byte[64];
    Encoding.ASCII.GetBytes("OTTO").CopyTo(font, 0);
    var replaced = AssetFontInjector.ReplaceFonts(archive, font, ["fonts/test.ttf"]);
    Assert(replaced == 1, "Font target was not replaced.");
    Assert(archive.Get("fonts/test.ttf").Data.SequenceEqual(font), "Font bytes differ.");
}

static void DisplayAliasValidation()
{
    var temp = Path.GetTempFileName();
    try
    {
        File.WriteAllText(temp, """
        {
          "schema_version": 1,
          "aliases": [
            {
              "scope": "history.content",
              "source": "Minimal",
              "translation": "最小数据",
              "storage_value": "Minimal"
            }
          ]
        }
        """);
        var aliases = TranslationMethods.ReadAliases(temp);
        Assert(aliases.Aliases.Single().StorageValue == "Minimal",
            "Display alias changed its persisted value.");
        File.WriteAllText(temp, """
        {
          "schema_version": 1,
          "aliases": [
            {
              "scope": "history.content",
              "source": "Minimal",
              "translation": "最小数据",
              "storage_value": "最小数据"
            }
          ]
        }
        """);
        var rejected = false;
        try { _ = TranslationMethods.ReadAliases(temp); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "Unsafe localized storage value was accepted.");
    }
    finally { File.Delete(temp); }
}

static void MultipleLanguagePackDiscovery()
{
    var root = TempDirectory();
    try
    {
        WriteManifestPack(Path.Combine(root, "zh.sslpack"), "zh-CN", "简体中文");
        WriteManifestPack(Path.Combine(root, "ja.sslpack"), "ja-JP", "日本語");
        File.WriteAllText(Path.Combine(root, "broken.sslpack"), "not a zip");
        var packs = LanguagePackDiscovery.Find(root);
        Assert(packs.Count == 2, $"Expected 2 discoverable packs, got {packs.Count}.");
        Assert(packs.Select(pack => pack.Locale).Order().SequenceEqual(["ja-JP", "zh-CN"]),
            "Language locales were not preserved.");
    }
    finally { Directory.Delete(root, true); }
}

static void DisplayAliasSchemaV2Safety()
{
    var temp = Path.GetTempFileName();
    try
    {
        File.WriteAllText(temp, """
        {
          "schema_version": 2,
          "aliases": [{
            "scope": "history.content",
            "source": "Minimal",
            "translation": "最小数据",
            "storage_value": "Minimal",
            "patch_type": "direct-reference",
            "source_rva": "0x00787700",
            "source_sha1": "0000000000000000000000000000000000000000",
            "review_status": "approved",
            "references": [{
              "kind": "rip_lea",
              "rva": "0x0027DBA2",
              "fingerprint": "0000000000000000",
              "classification": "internal"
            }]
          }]
        }
        """);
        var rejected = false;
        try { _ = TranslationMethods.ReadAliases(temp); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "A non-display alias reference was accepted.");
    }
    finally { File.Delete(temp); }
}

static void RuntimeLookupWrapperEncoding()
{
    var code = RuntimeLookupPatcher.EmitWrapper(
        0x00950000, 0x0016EBE0, "rdx",
        [("Minimal", 0x0094F000)]);
    Assert(code.AsSpan().IndexOf("Minimal\0"u8) < 0,
        "Wrapper unexpectedly embeds or mutates the English storage value.");
    Assert(code[0] == 0x48 && code[1] == 0x85 && code[2] == 0xD2,
        "RDX null guard was not emitted.");
    Assert(code.Contains((byte)0xE9), "Wrapper does not tail-call the original function.");
}

static void DisplayAliasSchemaV3Safety()
{
    var root = FindRepositoryRoot();
    var source = Path.Combine(root, "translations", "zh-CN-safe-expanded",
        "display-aliases.json");
    var valid = TranslationMethods.ReadAliases(source);
    Assert(valid.SchemaVersion == 3 && valid.RuntimeLookups.Count == 2,
        "The release runtime lookup document was not accepted.");
    var temp = Path.GetTempFileName();
    try
    {
        var duplicate = valid with
        {
            RuntimeLookups = [valid.RuntimeLookups[0], valid.RuntimeLookups[0]]
        };
        File.WriteAllText(temp, JsonSerializer.Serialize(duplicate));
        var rejected = false;
        try { _ = TranslationMethods.ReadAliases(temp); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "Duplicate runtime lookup call sites were accepted.");

        var wrongRegister = valid with
        {
            RuntimeLookups =
            [
                valid.RuntimeLookups[0] with { InputRegister = "rcx" },
                valid.RuntimeLookups[1]
            ]
        };
        File.WriteAllText(temp, JsonSerializer.Serialize(wrongRegister));
        rejected = false;
        try { _ = TranslationMethods.ReadAliases(temp); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "A runtime lookup with the wrong input register was accepted.");
    }
    finally { File.Delete(temp); }
}

static void FontCmapCoverage()
{
    var root = FindRepositoryRoot();
    var font = Path.Combine(root, "translations", "zh-CN-safe-expanded",
        "NotoSansSC-SpaceSim.ttf");
    var supported = SfntFontCoverage.ReadSupportedCodePoints(File.ReadAllBytes(font));
    Assert(supported.Contains('中'), "Chinese glyph was not found in cmap.");
    Assert(supported.Contains('A'), "Latin glyph was not found in cmap.");
}

static void StructuredUiReviewValidation()
{
    var root = FindRepositoryRoot();
    var review = QualityAndAudit.ReadReview(
        Path.Combine(root, "docs", "ui-review.json"));
    Assert(review.Items.Count >= 10, "The UI review does not cover all major screens.");
    Assert(review.Items.Select(item => item.Id).Distinct().Count() == review.Items.Count,
        "UI review ids are not stable and unique.");
}

static void ScreenshotSidecarAudit()
{
    var root = TempDirectory();
    try
    {
        var screenshot = Path.Combine(root, "solver.png");
        File.WriteAllBytes(screenshot, [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllText(Path.ChangeExtension(screenshot, ".txt"),
            "求解器 CPU Solver parameters ??");
        var report = QualityAndAudit.AuditScreenshots(root, root);
        var item = report.Screenshots.Single();
        Assert(item.TextSource == "sidecar", "OCR sidecar was not preferred.");
        Assert(item.ResidualEnglish.Contains("Solver", StringComparer.OrdinalIgnoreCase),
            "Residual English was not detected.");
        Assert(item.ReplacementMarkers.Contains("??"),
            "Question-mark replacement was not detected.");
    }
    finally { Directory.Delete(root, true); }
}

static void WriteManifestPack(string path, string locale, string displayName)
{
    using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
    var entry = archive.CreateEntry("manifest.json");
    using var stream = entry.Open();
    JsonSerializer.Serialize(stream, new LanguagePackManifest
    {
        SchemaVersion = 2,
        Locale = locale,
        DisplayName = displayName,
        PackVersion = "1.0.0"
    });
}

static void RealPackRoundTrip(string gameDirectory)
{
    var source = Path.Combine(gameDirectory, "assets.data");
    var temp = Path.GetTempFileName();
    try
    {
        PackArchive.Read(source).Write(temp);
        Assert(SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(temp))), "Real pack round trip differs.");
    }
    finally { File.Delete(temp); }
}

static void RealPePatch(string gameDirectory)
{
    var path = Path.Combine(gameDirectory, "SpaceSim.exe");
    var image = PeImage.Open(path);
    var candidate = image.ExtractTranslatableStrings().First(c =>
        !c.Source.Contains("##", StringComparison.Ordinal)
        && TranslationValidator.Validate(new TranslationEntry(c.Context, c.Source, "测试文本")).Count == 0);
    var catalog = new PoCatalog();
    catalog.Entries.Add(new TranslationEntry(candidate.Context, candidate.Source, "测试文本"));
    var result = PePatcher.Patch(File.ReadAllBytes(path), catalog, patchGlyphRanges: true);
    var patched = new PeImage(result.Image);
    Assert(result.TranslationCount == 1, "Translation was not patched.");
    Assert(patched.Sections.Any(s => s.Name == ".l10n"), "Missing .l10n section.");
    Assert(result.GlyphRangesPatched, "The ImGui default glyph range was not patched.");
}

static void SafeInstallerIntegration(string gameDirectory, string languagePack)
{
    var root = TempDirectory();
    var gameCopy = Path.Combine(root, "game");
    var state = Path.Combine(root, "state");
    Directory.CreateDirectory(gameCopy);
    try
    {
        File.Copy(Path.Combine(gameDirectory, "SpaceSim.exe"), Path.Combine(gameCopy, "SpaceSim.exe"));
        File.Copy(Path.Combine(gameDirectory, "assets.data"), Path.Combine(gameCopy, "assets.data"));
        var originalExe = GameScanner.HashFile(Path.Combine(gameCopy, "SpaceSim.exe"));
        var originalAssets = GameScanner.HashFile(Path.Combine(gameCopy, "assets.data"));
        var installer = new SafeInstaller(state);
        var result = installer.Apply(gameCopy, languagePack);
        Assert(result.ExeTranslations > 0, "No EXE translations were applied.");
        Assert(result.AssetTranslations > 0, "No asset translations were applied.");
        Assert(GameScanner.HashFile(Path.Combine(gameCopy, "SpaceSim.exe")) != originalExe, "EXE did not change.");
        Assert(GameScanner.HashFile(Path.Combine(gameCopy, "assets.data")) != originalAssets, "Assets did not change.");
        Assert(installer.Verify(gameCopy).Count == 0, "Patched copy did not verify.");
        installer.Restore(gameCopy);
        Assert(GameScanner.HashFile(Path.Combine(gameCopy, "SpaceSim.exe")) == originalExe, "EXE restore failed.");
        Assert(GameScanner.HashFile(Path.Combine(gameCopy, "assets.data")) == originalAssets, "Asset restore failed.");
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void ExactReferencePatch(string gameDirectory)
{
    var path = Path.Combine(gameDirectory, "SpaceSim.exe");
    var original = File.ReadAllBytes(path);
    var image = new PeImage(original);
    var candidate = image.ExtractTranslatableStrings().First(c =>
        c.ReferenceRvas.Count >= 2
        && !c.Source.Contains("##", StringComparison.Ordinal)
        && TranslationValidator.Validate(new TranslationEntry(c.Context, c.Source, "测试")).Count == 0);
    var temp = Path.GetTempFileName();
    try
    {
        ExeReferenceMap.Write(temp, original,
            [(candidate.Rva, candidate.ReferenceRvas.Take(1))]);
        var map = ExeReferenceMap.Read(temp);
        var catalog = new PoCatalog();
        catalog.Entries.Add(new TranslationEntry(candidate.Context, candidate.Source, "测试"));
        var result = PePatcher.Patch(original, catalog, exactReferences: map);
        var firstOffset = image.RvaToOffset(candidate.ReferenceRvas[0]);
        var secondOffset = image.RvaToOffset(candidate.ReferenceRvas[1]);
        Assert(!result.Image.AsSpan(firstOffset, 7).SequenceEqual(original.AsSpan(firstOffset, 7)),
            "Selected reference was not redirected.");
        Assert(result.Image.AsSpan(secondOffset, 7).SequenceEqual(original.AsSpan(secondOffset, 7)),
            "Unlisted reference was modified.");
    }
    finally
    {
        File.Delete(temp);
    }
}

static void DirectDisplayAliasPatch(string gameDirectory)
{
    var path = Path.Combine(gameDirectory, "SpaceSim.exe");
    var original = File.ReadAllBytes(path);
    var image = new PeImage(original);
    var candidate = image.ExtractTranslatableStrings().First(c =>
        c.ReferenceRvas.Count >= 2
        && PeTextSafety.ShouldPatch(c.Source)
        && !c.Source.Contains("##", StringComparison.Ordinal));
    var sites = candidate.ReferenceRvas.Take(1).Select(rva =>
        new ExeReferenceMap.ResolvedSite(
            ExeReferenceKind.RipLea, rva,
            Convert.ToHexString(SHA256.HashData(
                original.AsSpan(image.RvaToOffset(rva), 7)))[..16],
            "display-alias")).ToArray();
    var aliases = new DisplayAliasDocument
    {
        SchemaVersion = 2,
        Aliases =
        [
            new DisplayAliasEntry
            {
                Scope = "test.alias",
                Source = candidate.Source,
                Translation = "显示别名",
                StorageValue = candidate.Source,
                PatchType = "direct-reference",
                SourceRva = $"0x{candidate.Rva:X8}",
                SourceSha1 = Convert.ToHexString(
                    SHA1.HashData(Encoding.UTF8.GetBytes(candidate.Source))),
                References = sites.Select(site => new ExeReferenceSite
                {
                    Kind = "rip_lea",
                    Rva = $"0x{site.Rva:X8}",
                    Fingerprint = site.Fingerprint,
                    Classification = "display-alias"
                }).ToList(),
                ReviewStatus = "approved"
            }
        ]
    };
    var temp = Path.GetTempFileName();
    try
    {
        ExeReferenceMap.Write(temp, original,
            [(candidate.Rva, candidate.ReferenceRvas.Skip(1).Take(1))]);
        var merged = ExeReferenceMap.Merge(ExeReferenceMap.Read(temp), original, aliases);
        var catalog = TranslationMethods.BuildExecutableCatalog(new PoCatalog(), aliases);
        var result = PePatcher.Patch(original, catalog, exactReferences: merged);
        var selected = image.RvaToOffset(candidate.ReferenceRvas[0]);
        var unselected = image.RvaToOffset(candidate.ReferenceRvas[1]);
        Assert(!result.Image.AsSpan(selected, 7).SequenceEqual(original.AsSpan(selected, 7)),
            "Display alias reference was not redirected.");
        Assert(result.Image.AsSpan(unselected, 7).SequenceEqual(original.AsSpan(unselected, 7)),
            "Display alias modified an unlisted same-source reference.");
        Assert(Encoding.UTF8.GetString(result.Image).Contains("显示别名", StringComparison.Ordinal),
            "Display alias translation was not written to .l10n.");
    }
    finally { File.Delete(temp); }
}

static void RuntimeDisplayLookupPatch(string gameDirectory)
{
    var path = Path.Combine(gameDirectory, "SpaceSim.exe");
    var original = File.ReadAllBytes(path);
    var image = new PeImage(original);
    var previewSite = RuntimeSite(
        image, original, 0x00279A96, 0x0016EBE0,
        "begin-combo-preview", "rdx");
    var itemSite = RuntimeSite(
        image, original, 0x00279B29, 0x0017E8B0,
        "selectable-label", "rcx");
    var aliases = new DisplayAliasDocument
    {
        SchemaVersion = 3,
        Aliases =
        [
            new DisplayAliasEntry
            {
                Scope = "history.content",
                Source = "Minimal",
                Translation = "最小",
                StorageValue = "Minimal",
                PatchType = "runtime-lookup",
                ReviewStatus = "approved"
            }
        ],
        RuntimeLookups =
        [
            previewSite with { AllowedSources = ["Minimal"] },
            itemSite with { AllowedSources = ["Minimal"] }
        ]
    };
    var result = PePatcher.Patch(
        original, new PoCatalog(), displayAliases: aliases);
    var previewOffset = image.RvaToOffset(0x00279A96);
    var itemOffset = image.RvaToOffset(0x00279B29);
    Assert(!result.Image.AsSpan(previewOffset, 5)
            .SequenceEqual(original.AsSpan(previewOffset, 5)),
        "BeginCombo call was not redirected.");
    Assert(!result.Image.AsSpan(itemOffset, 5)
            .SequenceEqual(original.AsSpan(itemOffset, 5)),
        "Selectable call was not redirected.");
    Assert(original.AsSpan(image.RvaToOffset(0x007A46B0), 16)
            .SequenceEqual(result.Image.AsSpan(image.RvaToOffset(0x007A46B0), 16)),
        "Original UTF-16 storage label was modified.");
    foreach (var rva in new uint[]
             {
                 0x00789DA0, 0x007A6640, 0x007A66D8, 0x007A46B0,
                 0x007A46C0, 0x00771CF8, 0x007A4668,
                 0x00928639, 0x009286B4, 0x0092874A,
                 0x00928829, 0x0092890B, 0x009289EB
             })
    {
        var offset = image.RvaToOffset(rva);
        Assert(original.AsSpan(offset, 16)
                .SequenceEqual(result.Image.AsSpan(offset, 16)),
            $"Original enum/RTTI data changed at RVA 0x{rva:X8}.");
    }
    Assert(Encoding.UTF8.GetString(result.Image).Contains("最小", StringComparison.Ordinal),
        "Runtime lookup translation was not written to .l10n.");

    var rejected = false;
    try
    {
        _ = PePatcher.Patch(original, new PoCatalog(),
            displayAliases: aliases with
            {
                RuntimeLookups =
                [
                    previewSite with
                    {
                        Fingerprint = "0000000000000000",
                        AllowedSources = ["Minimal"]
                    }
                ]
            });
    }
    catch (InvalidDataException) { rejected = true; }
    Assert(rejected, "Changed runtime call fingerprint was accepted.");
}

static RuntimeLookupPatchSite RuntimeSite(
    PeImage image, byte[] original, uint callRva, uint targetRva,
    string kind, string register)
{
    var bytes = original.AsSpan(image.RvaToOffset(callRva), 5);
    return new RuntimeLookupPatchSite
    {
        CallRva = $"0x{callRva:X8}",
        Kind = kind,
        TargetRva = $"0x{targetRva:X8}",
        OverwriteLength = 5,
        Fingerprint = Convert.ToHexString(SHA256.HashData(bytes))[..16],
        CallingConvention = "windows-x64",
        InputRegister = register,
        ReturnRva = $"0x{callRva + 5:X8}",
        ReviewStatus = "approved"
    };
}

static string TempDirectory()
{
    var path = Path.Combine(Path.GetTempPath(), "SpaceSimLocalizer.Tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path);
    return path;
}

static string FindRepositoryRoot()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "SpaceSimLocalizer.sln")))
            return directory.FullName;
        directory = directory.Parent;
    }
    throw new DirectoryNotFoundException("Repository root was not found.");
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
