namespace SpaceSimLocalizer.Core;

public static class LanguagePackDiscovery
{
    public static IReadOnlyList<LanguagePackDescriptor> Find(params string[] roots)
    {
        var result = new List<LanguagePackDescriptor>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            foreach (var path in Directory.EnumerateFiles(root, "*.sslpack",
                         SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var descriptor = LanguagePack.ReadDescriptor(path);
                    if (descriptor is { Locale.Length: > 0, DisplayName.Length: > 0 })
                        result.Add(descriptor);
                }
                catch
                {
                    // Invalid packs are reported when explicitly selected, not during discovery.
                }
            }
        }
        return result.GroupBy(pack => (pack.Locale, pack.PackVersion))
            .Select(group => group.First())
            .OrderBy(pack => pack.DisplayName, StringComparer.CurrentCulture)
            .ToArray();
    }
}
