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
};

if (args.Length >= 2 && args[0] == "--game-dir")
{
    var gameDirectory = args[1];
    tests.Add(("Real assets.data byte round trip", () => RealPackRoundTrip(gameDirectory)));
    tests.Add(("Real PE scan and patch", () => RealPePatch(gameDirectory)));
    tests.Add(("Exact EXE reference patch", () => ExactReferencePatch(gameDirectory)));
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

static string TempDirectory()
{
    var path = Path.Combine(Path.GetTempPath(), "SpaceSimLocalizer.Tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path);
    return path;
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
