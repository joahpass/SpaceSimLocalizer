using Microsoft.Win32;
using System.Text.RegularExpressions;

namespace SpaceSimLocalizer.Core;

public static class GameDiscovery
{
    public static string? FindSpaceSim()
    {
        foreach (var steamRoot in FindSteamRoots())
        {
            foreach (var library in FindLibraries(steamRoot))
            {
                var manifest = Path.Combine(library, "steamapps", $"appmanifest_{SupportedGame.AppId}.acf");
                var game = Path.Combine(library, "steamapps", "common", "SpaceSim");
                if (File.Exists(manifest)
                    && File.Exists(Path.Combine(game, "SpaceSim.exe"))
                    && File.Exists(Path.Combine(game, "assets.data")))
                    return Path.GetFullPath(game);
            }
        }
        return null;
    }

    public static IReadOnlyList<string> FindSteamRoots()
    {
        var candidates = new List<string>();
        AddRegistry(candidates, Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        AddRegistry(candidates, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        AddRegistry(candidates, Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFiles))
            candidates.Add(Path.Combine(programFiles, "Steam"));
        return candidates.Where(Directory.Exists)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IEnumerable<string> FindLibraries(string steamRoot)
    {
        yield return steamRoot;
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;
        var text = File.ReadAllText(vdf);
        foreach (Match match in Regex.Matches(
                     text, "\"path\"\\s+\"(?<path>[^\"]+)\"",
                     RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var value = match.Groups["path"].Value.Replace(@"\\", @"\");
            if (Directory.Exists(value))
                yield return value;
        }
    }

    private static void AddRegistry(
        ICollection<string> values,
        RegistryKey root,
        string keyPath,
        string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(keyPath);
            if (key?.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value))
                values.Add(value.Replace('/', Path.DirectorySeparatorChar));
        }
        catch
        {
            // Discovery must remain best-effort.
        }
    }
}
