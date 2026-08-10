using System.Security.Cryptography;

namespace SpaceSimLocalizer.Core;

public static class GameScanner
{
    public static ScanReport Scan(string gameDirectory)
    {
        var directory = Path.GetFullPath(gameDirectory);
        var exePath = Path.Combine(directory, "SpaceSim.exe");
        var assetsPath = Path.Combine(directory, "assets.data");
        if (!File.Exists(exePath) || !File.Exists(assetsPath))
            throw new DirectoryNotFoundException("SpaceSim.exe and assets.data must exist in the game directory.");

        var exeHash = HashFile(exePath);
        var assetsHash = HashFile(assetsPath);
        var archive = PackArchive.Read(assetsPath);
        var assets = AssetTextLocalizer.Extract(archive);
        var exe = PeImage.Open(exePath).ExtractTranslatableStrings();
        return new ScanReport(
            directory,
            exeHash,
            assetsHash,
            IsSupported(exeHash, assetsHash),
            archive.Entries.Count,
            assets.Count,
            exe.Count,
            exe.Count(e => e.ReferenceRvas.Count > 0));
    }

    public static (PoCatalog Exe, PoCatalog Assets) CreateCatalogs(string gameDirectory, string locale = "zh-CN")
    {
        var archive = PackArchive.Read(Path.Combine(gameDirectory, "assets.data"));
        var image = PeImage.Open(Path.Combine(gameDirectory, "SpaceSim.exe"));
        var exe = new PoCatalog { Language = locale };
        exe.Entries.AddRange(image.ExtractTranslatableStrings()
            .Select(c => new TranslationEntry(
                c.Context, c.Source, "",
                Comments:
                [
                    $"RVA 0x{c.Rva:X8}; {c.ReferenceRvas.Count} RIP and " +
                    $"{c.AbsoluteReferenceRvas.Count} absolute verified reference(s)",
                    $"method:{TranslationMethods.ExeReferenceScoped}"
                ])));
        var assets = new PoCatalog { Language = locale };
        assets.Entries.AddRange(AssetTextLocalizer.Extract(archive));
        return (exe, assets);
    }

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static bool IsSupported(string exeHash, string assetsHash) =>
        string.Equals(exeHash, SupportedGame.ExeSha256, StringComparison.OrdinalIgnoreCase)
        && string.Equals(assetsHash, SupportedGame.AssetsSha256, StringComparison.OrdinalIgnoreCase);
}
