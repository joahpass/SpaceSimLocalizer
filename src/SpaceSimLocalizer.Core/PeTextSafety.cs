using System.Text.RegularExpressions;

namespace SpaceSimLocalizer.Core;

public static partial class PeTextSafety
{
    public static bool ShouldPatch(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;
        if (string.Equals(source, "PACK", StringComparison.Ordinal))
            return false;

        var visible = ProtectedTokenRegex().Replace(source, "");
        if (!visible.Any(char.IsLetter))
            return false;

        if (IdentifierRegex().IsMatch(source)
            || IdentifierListRegex().IsMatch(source)
            || PathOrFileRegex().IsMatch(source)
            || source.Contains("://", StringComparison.Ordinal)
            || source.StartsWith("#define ", StringComparison.Ordinal)
            || source.StartsWith("uniform ", StringComparison.Ordinal)
            || source.StartsWith("layout ", StringComparison.Ordinal)
            || source.StartsWith("void ", StringComparison.Ordinal)
            || source.Contains("::", StringComparison.Ordinal)
            || source.Contains("@@", StringComparison.Ordinal))
            return false;

        return true;
    }

    public static int Sanitize(PoCatalog catalog)
        => Sanitize(catalog, null);

    public static int Sanitize(PoCatalog catalog, IReadOnlySet<uint>? allowedSourceRvas)
    {
        var changed = 0;
        var entries = catalog.Entries.ToArray();
        for (var i = 0; i < entries.Length; i++)
        {
            var allowedByProfile = allowedSourceRvas is null
                || (PeImage.TryParseContextRva(entries[i].Context, out var sourceRva)
                    && allowedSourceRvas.Contains(sourceRva));
            if (string.IsNullOrWhiteSpace(entries[i].Translation)
                || (allowedByProfile && ShouldPatch(entries[i].Source))
                || string.Equals(entries[i].Source, entries[i].Translation, StringComparison.Ordinal))
                continue;
            entries[i] = entries[i] with { Translation = entries[i].Source, Fuzzy = false };
            changed++;
        }
        catalog.Entries.Clear();
        catalog.Entries.AddRange(entries);
        return changed;
    }

    [GeneratedRegex(@"##[A-Za-z0-9_.:-]+|\{(?:[^{}]|\{\{|\}\})*\}|%(?:\d+\$)?[-+ #0]*(?:\d+|\*)?(?:\.(?:\d+|\*))?[hlLjzt]*[diuoxXfFeEgGaAcspn%]")]
    private static partial Regex ProtectedTokenRegex();

    [GeneratedRegex(@"^[a-z_][a-z0-9_.:/-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex(@"^[a-z0-9_]+(?:,\s*[a-z0-9_]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierListRegex();

    [GeneratedRegex(@"(?:^|[\\/])[A-Za-z0-9_.-]+\.(?:json|txt|lua|png|jpg|glsl|vert|frag|sim|dll|exe|pdb)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PathOrFileRegex();
}
