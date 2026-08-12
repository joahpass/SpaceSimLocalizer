using System.Security.Cryptography;
using System.Text;

namespace SpaceSimLocalizer.Core;

public static class DisplayAliasBuilder
{
    public static DisplayAliasDocument Build(string gameDirectory, UiReviewDocument review)
    {
        var exePath = Path.Combine(Path.GetFullPath(gameDirectory), "SpaceSim.exe");
        var bytes = File.ReadAllBytes(exePath);
        var image = new PeImage(bytes);
        var aliases = new List<DisplayAliasEntry>();
        foreach (var item in review.Items.Where(item =>
                     string.Equals(item.SourceType, "display-alias", StringComparison.OrdinalIgnoreCase)))
        {
            if (!string.Equals(item.Status, "passed", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(item.Translation)
                || !TryParseRva(item.SourceRva, out var sourceRva)
                || item.References.Count == 0)
            {
                aliases.Add(new DisplayAliasEntry
                {
                    Scope = string.IsNullOrWhiteSpace(item.Control) ? item.Page : item.Control,
                    Source = item.Source,
                    Translation = item.Translation,
                    StorageValue = item.Source,
                    PatchType = "catalog-only",
                    ReviewStatus = item.Status
                });
                continue;
            }

            var actual = image.ReadAsciiZ(sourceRva);
            if (!string.Equals(actual, item.Source, StringComparison.Ordinal))
                throw new InvalidDataException(
                    $"Reviewed alias source changed at RVA 0x{sourceRva:X8}.");
            var references = item.References.Select(reference =>
            {
                if (!TryParseRva(reference.Rva, out var referenceRva))
                    throw new InvalidDataException($"Invalid reference RVA '{reference.Rva}'.");
                var kind = reference.Kind.ToLowerInvariant() switch
                {
                    "rip_lea" => ExeReferenceKind.RipLea,
                    "abs64" => ExeReferenceKind.Absolute64,
                    _ => throw new InvalidDataException(
                        $"Unsupported alias reference kind '{reference.Kind}'.")
                };
                var site = new ExeReferenceMap.ResolvedSite(
                    kind, referenceRva, reference.Fingerprint, "display-alias");
                ExeReferenceMap.ValidateSite(image, sourceRva, site);
                return reference with { Classification = "display-alias" };
            }).ToList();
            aliases.Add(new DisplayAliasEntry
            {
                Scope = string.IsNullOrWhiteSpace(item.Control) ? item.Page : item.Control,
                Source = item.Source,
                Translation = item.Translation,
                StorageValue = item.Source,
                PatchType = "direct-reference",
                SourceRva = $"0x{sourceRva:X8}",
                SourceSha1 = Convert.ToHexString(
                    SHA1.HashData(Encoding.UTF8.GetBytes(item.Source))),
                References = references,
                ReviewStatus = "approved"
            });
        }
        return new DisplayAliasDocument { SchemaVersion = 2, Aliases = aliases };
    }

    private static bool TryParseRva(string value, out uint rva)
    {
        var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        return uint.TryParse(text, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out rva);
    }
}
