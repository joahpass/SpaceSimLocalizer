using System.Diagnostics;
using System.Text.Json;

namespace SpaceSimLocalizer.Core;

public sealed class SafeInstaller
{
    private readonly string _stateRoot;
    private readonly string _statePath;

    public SafeInstaller(string? stateRoot = null)
    {
        _stateRoot = stateRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SpaceSimLocalizer");
        _statePath = Path.Combine(_stateRoot, "state.json");
    }

    public ApplyResult Apply(string gameDirectory, string languagePackPath)
    {
        EnsureGameStopped();
        var directory = Path.GetFullPath(gameDirectory);
        var exePath = Path.Combine(directory, "SpaceSim.exe");
        var assetsPath = Path.Combine(directory, "assets.data");
        using var pack = LanguagePack.Open(languagePackPath);

        var pristine = ResolvePristine(directory, exePath, assetsPath);
        var exeHash = GameScanner.HashFile(pristine.ExePath);
        var assetsHash = GameScanner.HashFile(pristine.AssetsPath);
        if (!pack.Supports(exeHash, assetsHash))
            throw new InvalidDataException("The language pack does not support this pristine game build.");

        var archive = PackArchive.Read(pristine.AssetsPath);
        var assetsApplied = AssetTextLocalizer.Apply(archive, pack.AssetCatalog);
        var fontReplacements = 0;
        byte[]? replacementFont = null;
        if (pack.FontPath is not null && pack.Manifest.Font is not null)
        {
            replacementFont = File.ReadAllBytes(pack.FontPath);
            fontReplacements = AssetFontInjector.ReplaceFonts(
                archive,
                replacementFont,
                pack.Manifest.Font.AssetTargets);
        }
        var pristineExe = File.ReadAllBytes(pristine.ExePath);
        var allowedSourceRvas = PePatchSafetyProfile.GetRequired(exeHash);
        var assetGlyphCodePoints = pack.AssetCatalog.Entries
            .Where(entry => !entry.Fuzzy && !string.IsNullOrWhiteSpace(entry.Translation))
            .SelectMany(entry => entry.Translation.EnumerateRunes())
            .Select(rune => rune.Value)
            .ToArray();
        var peResult = PePatcher.Patch(
            pristineExe,
            pack.ExeCatalog,
            replacementFont: replacementFont,
            patchGlyphRanges: replacementFont is not null,
            allowedSourceRvas: allowedSourceRvas,
            exactReferences: pack.ExeReferences,
            additionalGlyphCodePoints: assetGlyphCodePoints);
        var warnings = peResult.Warnings.ToList();
        if (replacementFont is not null && !peResult.FontPatched)
            warnings.Add("The language-pack font was not connected to the default ImGui font loader.");
        if (fontReplacements > 0 && !peResult.GlyphRangesPatched)
            warnings.Add("CJK font assets were replaced, but the ImGui default glyph-range reference was not found.");

        var tempAssets = Path.Combine(directory, $".assets.{Guid.NewGuid():N}.tmp");
        var tempExe = Path.Combine(directory, $".SpaceSim.{Guid.NewGuid():N}.tmp");
        try
        {
            archive.Write(tempAssets);
            File.WriteAllBytes(tempExe, peResult.Image);
            _ = PackArchive.Read(tempAssets);
            var patchedPe = PeImage.Open(tempExe);
            if (peResult.TranslationCount > 0 && patchedPe.Sections.All(s => s.Name != ".l10n"))
                throw new InvalidDataException("Patched executable validation failed.");

            File.Move(tempAssets, assetsPath, overwrite: true);
            File.Move(tempExe, exePath, overwrite: true);
            SaveState(new InstallState
            {
                GameDirectory = directory,
                Locale = pack.Manifest.Locale,
                BackupDirectory = pristine.Directory,
                ExeSha256 = exeHash,
                AssetsSha256 = assetsHash,
                AppliedAtUtc = DateTimeOffset.UtcNow
            });
        }
        catch
        {
            TryDelete(tempAssets);
            TryDelete(tempExe);
            File.Copy(pristine.ExePath, exePath, overwrite: true);
            File.Copy(pristine.AssetsPath, assetsPath, overwrite: true);
            throw;
        }

        return new ApplyResult(
            pack.Manifest.Locale,
            assetsApplied,
            peResult.TranslationCount,
            pristine.Directory,
            warnings);
    }

    public void Restore(string gameDirectory)
    {
        EnsureGameStopped();
        var directory = Path.GetFullPath(gameDirectory);
        var state = LoadState();
        if (state is null || !string.Equals(
                Path.GetFullPath(state.GameDirectory), directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("No matching SpaceSimLocalizer backup is registered.");
        var backupExe = Path.Combine(state.BackupDirectory, "SpaceSim.exe");
        var backupAssets = Path.Combine(state.BackupDirectory, "assets.data");
        if (!File.Exists(backupExe) || !File.Exists(backupAssets))
            throw new FileNotFoundException("The registered pristine backup is incomplete.");
        if (!string.Equals(GameScanner.HashFile(backupExe), state.ExeSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(GameScanner.HashFile(backupAssets), state.AssetsSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The pristine backup hash does not match the saved state.");

        AtomicCopy(backupAssets, Path.Combine(directory, "assets.data"));
        AtomicCopy(backupExe, Path.Combine(directory, "SpaceSim.exe"));
        SaveState(state with { Locale = "", AppliedAtUtc = DateTimeOffset.UtcNow });
    }

    public IReadOnlyList<string> Verify(string gameDirectory)
    {
        var errors = new List<string>();
        var directory = Path.GetFullPath(gameDirectory);
        var exe = Path.Combine(directory, "SpaceSim.exe");
        var assets = Path.Combine(directory, "assets.data");
        try { _ = PeImage.Open(exe); } catch (Exception ex) { errors.Add($"EXE: {ex.Message}"); }
        try { _ = PackArchive.Read(assets); } catch (Exception ex) { errors.Add($"assets.data: {ex.Message}"); }
        var state = LoadState();
        if (state is not null && string.Equals(state.GameDirectory, directory, StringComparison.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(state.BackupDirectory))
                errors.Add("Registered backup directory is missing.");
        }
        return errors;
    }

    public InstallationStatus GetStatus(string gameDirectory)
    {
        var directory = Path.GetFullPath(gameDirectory);
        var exe = Path.Combine(directory, "SpaceSim.exe");
        var assets = Path.Combine(directory, "assets.data");
        if (!File.Exists(exe) || !File.Exists(assets))
            return new InstallationStatus(directory, InstallationKind.Missing, "", "", "", false,
                "未找到 SpaceSim.exe 或 assets.data。");
        var exeHash = GameScanner.HashFile(exe);
        var assetsHash = GameScanner.HashFile(assets);
        if (GameScanner.IsSupported(exeHash, assetsHash))
            return new InstallationStatus(directory, InstallationKind.Original, exeHash, assetsHash, "", false,
                "已检测到受支持的原版游戏。");
        var state = LoadState();
        var matchingState = state is not null
                            && string.Equals(Path.GetFullPath(state.GameDirectory), directory,
                                StringComparison.OrdinalIgnoreCase);
        var hasBackup = matchingState
                        && File.Exists(Path.Combine(state!.BackupDirectory, "SpaceSim.exe"))
                        && File.Exists(Path.Combine(state.BackupDirectory, "assets.data"));
        try
        {
            var image = PeImage.Open(exe);
            if (matchingState && image.Sections.Any(section => section.Name == ".l10n"))
                return new InstallationStatus(directory, InstallationKind.Localized, exeHash, assetsHash,
                    state!.Locale, hasBackup, "简体中文汉化已应用。");
        }
        catch
        {
            // Report as unknown below.
        }
        return new InstallationStatus(directory, InstallationKind.Unknown, exeHash, assetsHash,
            matchingState ? state!.Locale : "", hasBackup,
            "游戏文件版本未知或已被其他工具修改。");
    }

    private PristineFiles ResolvePristine(string directory, string exePath, string assetsPath)
    {
        if (!File.Exists(exePath) || !File.Exists(assetsPath))
            throw new FileNotFoundException("SpaceSim.exe or assets.data is missing.");

        var currentExeHash = GameScanner.HashFile(exePath);
        var currentAssetsHash = GameScanner.HashFile(assetsPath);
        if (GameScanner.IsSupported(currentExeHash, currentAssetsHash))
        {
            var key = currentExeHash[..12] + "-" + currentAssetsHash[..12];
            var backupDir = Path.Combine(_stateRoot, "backups", key);
            Directory.CreateDirectory(backupDir);
            var backupExe = Path.Combine(backupDir, "SpaceSim.exe");
            var backupAssets = Path.Combine(backupDir, "assets.data");
            CopyAndVerify(exePath, backupExe, currentExeHash);
            CopyAndVerify(assetsPath, backupAssets, currentAssetsHash);
            return new PristineFiles(backupDir, backupExe, backupAssets);
        }

        var state = LoadState();
        if (state is null || !string.Equals(state.GameDirectory, directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unknown or modified game build and no pristine backup is registered.");
        var savedExe = Path.Combine(state.BackupDirectory, "SpaceSim.exe");
        var savedAssets = Path.Combine(state.BackupDirectory, "assets.data");
        if (!File.Exists(savedExe) || !File.Exists(savedAssets)
            || !string.Equals(GameScanner.HashFile(savedExe), state.ExeSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(GameScanner.HashFile(savedAssets), state.AssetsSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The registered pristine backup is missing or corrupt.");
        return new PristineFiles(state.BackupDirectory, savedExe, savedAssets);
    }

    private static void CopyAndVerify(string source, string destination, string expectedHash)
    {
        if (!File.Exists(destination))
            File.Copy(source, destination);
        if (!string.Equals(GameScanner.HashFile(destination), expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Backup verification failed: {destination}");
    }

    private static void AtomicCopy(string source, string destination)
    {
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        File.Copy(source, temp, overwrite: true);
        File.Move(temp, destination, overwrite: true);
    }

    private static void EnsureGameStopped()
    {
        if (Process.GetProcessesByName("SpaceSim").Length > 0)
            throw new InvalidOperationException("SpaceSim is running. Close the game before applying or restoring.");
    }

    private InstallState? LoadState()
    {
        if (!File.Exists(_statePath)) return null;
        return JsonSerializer.Deserialize<InstallState>(File.ReadAllText(_statePath));
    }

    private void SaveState(InstallState state)
    {
        Directory.CreateDirectory(_stateRoot);
        var temp = _statePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _statePath, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private sealed record PristineFiles(string Directory, string ExePath, string AssetsPath);

    private sealed record InstallState
    {
        public string GameDirectory { get; init; } = "";
        public string Locale { get; init; } = "";
        public string BackupDirectory { get; init; } = "";
        public string ExeSha256 { get; init; } = "";
        public string AssetsSha256 { get; init; } = "";
        public DateTimeOffset AppliedAtUtc { get; init; }
    }
}
