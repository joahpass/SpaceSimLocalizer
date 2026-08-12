using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SpaceSimLocalizer.Core;

public sealed class ExeReferenceMap
{
    private readonly Dictionary<uint, ResolvedEntry> _entries;

    public string ExeSha256 { get; }
    public IReadOnlyCollection<uint> SourceRvas => _entries.Keys;

    private ExeReferenceMap(string exeSha256, Dictionary<uint, ResolvedEntry> entries)
    {
        ExeSha256 = exeSha256;
        _entries = entries;
    }

    public static ExeReferenceMap Read(string path)
    {
        var document = JsonSerializer.Deserialize<ExeReferenceMapDocument>(
                           File.ReadAllText(path),
                           new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                       ?? throw new InvalidDataException("Invalid exe-refs.json.");
        if (document.SchemaVersion != 1)
            throw new InvalidDataException($"Unsupported EXE reference-map schema {document.SchemaVersion}.");
        if (document.ExeSha256.Length != 64 || !document.ExeSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("exe-refs.json contains an invalid EXE SHA-256.");

        var entries = new Dictionary<uint, ResolvedEntry>();
        foreach (var item in document.Entries)
        {
            var sourceRva = ParseRva(item.SourceRva);
            if (item.SourceSha1.Length != 40 || !item.SourceSha1.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Invalid source SHA-1 at RVA 0x{sourceRva:X8}.");
            var sites = item.References.Select(site => new ResolvedSite(
                ParseKind(site.Kind),
                ParseRva(site.Rva),
                site.Fingerprint.ToUpperInvariant(),
                site.Classification)).ToArray();
            if (sites.Length == 0)
                throw new InvalidDataException($"Reference map entry 0x{sourceRva:X8} has no sites.");
            if (!entries.TryAdd(sourceRva,
                    new ResolvedEntry(sourceRva, item.SourceSha1.ToUpperInvariant(), sites)))
                throw new InvalidDataException($"Duplicate reference map entry 0x{sourceRva:X8}.");
        }
        return new ExeReferenceMap(document.ExeSha256.ToUpperInvariant(), entries);
    }

    public static void Write(
        string path,
        byte[] pristineExe,
        IEnumerable<(uint SourceRva, IEnumerable<uint> RipReferences)> entries)
        => Write(path, pristineExe, entries.Select(entry => (
            entry.SourceRva,
            entry.RipReferences.Select(reference => new ResolvedSite(
                ExeReferenceKind.RipLea, reference, "", "ui")))));

    public static void Write(
        string path,
        byte[] pristineExe,
        IEnumerable<(uint SourceRva, IEnumerable<ResolvedSite> Sites)> entries)
    {
        var image = new PeImage(pristineExe);
        var document = new ExeReferenceMapDocument
        {
            ExeSha256 = Convert.ToHexString(SHA256.HashData(pristineExe)),
            Entries = entries.OrderBy(entry => entry.SourceRva).Select(entry =>
            {
                var source = image.ReadAsciiZ(entry.SourceRva);
                return new ExeReferenceMapEntry
                {
                    SourceRva = $"0x{entry.SourceRva:X8}",
                    SourceSha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(source))),
                    References = entry.Sites
                        .DistinctBy(site => (site.Kind, site.Rva))
                        .OrderBy(site => site.Rva)
                        .Select(site =>
                        new ExeReferenceSite
                        {
                            Rva = $"0x{site.Rva:X8}",
                            Kind = site.Kind == ExeReferenceKind.RipLea ? "rip_lea" : "abs64",
                            Fingerprint = Fingerprint(image.Bytes.AsSpan(
                                image.RvaToOffset(site.Rva),
                                site.Kind == ExeReferenceKind.RipLea ? 7 : 8)),
                            Classification = site.Classification
                        }).ToList()
                };
            }).ToList()
        };
        File.WriteAllText(path, JsonSerializer.Serialize(
            document, new JsonSerializerOptions { WriteIndented = true }));
    }

    public bool TryGet(uint sourceRva, out ResolvedEntry entry) =>
        _entries.TryGetValue(sourceRva, out entry!);

    public static ExeReferenceMap Merge(
        ExeReferenceMap primary,
        byte[] pristineExe,
        DisplayAliasDocument? aliases)
    {
        if (aliases is null || aliases.SchemaVersion < 2) return primary;
        var entries = primary._entries.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var alias in aliases.Aliases.Where(alias =>
                     string.Equals(alias.PatchType, "direct-reference",
                         StringComparison.OrdinalIgnoreCase)))
        {
            var sourceRva = ParseRva(alias.SourceRva);
            var sites = alias.References.Select(site => new ResolvedSite(
                ParseKind(site.Kind), ParseRva(site.Rva),
                site.Fingerprint.ToUpperInvariant(), site.Classification)).ToArray();
            var resolved = new ResolvedEntry(
                sourceRva, alias.SourceSha1.ToUpperInvariant(), sites);
            // A display alias grants authority only to its reviewed display sites.
            // Replacing an existing mapping prevents same-source internal consumers
            // from inheriting the alias translation.
            entries[sourceRva] = resolved;
        }
        var merged = new ExeReferenceMap(primary.ExeSha256, entries);
        merged.ValidateFor(pristineExe);
        return merged;
    }

    public void ValidateFor(byte[] pristineExe)
    {
        var actual = Convert.ToHexString(SHA256.HashData(pristineExe));
        if (!string.Equals(actual, ExeSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("exe-refs.json does not match the pristine executable.");
        var image = new PeImage(pristineExe);
        foreach (var entry in _entries.Values)
        {
            var source = image.ReadAsciiZ(entry.SourceRva);
            var sourceSha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(source)));
            if (!string.Equals(sourceSha1, entry.SourceSha1, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Source fingerprint changed at RVA 0x{entry.SourceRva:X8}.");
            foreach (var site in entry.Sites)
                ValidateSite(image, entry.SourceRva, site);
        }
    }

    internal static void ValidateSite(PeImage image, uint sourceRva, ResolvedSite site)
    {
        var offset = image.RvaToOffset(site.Rva);
        var length = site.Kind == ExeReferenceKind.RipLea ? 7 : 8;
        if (offset + length > image.Bytes.Length)
            throw new InvalidDataException($"Reference at RVA 0x{site.Rva:X8} is truncated.");
        var bytes = image.Bytes.AsSpan(offset, length);
        if (!string.Equals(Fingerprint(bytes), site.Fingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Reference fingerprint changed at RVA 0x{site.Rva:X8}.");
        if (site.Kind == ExeReferenceKind.RipLea)
        {
            if (!PeImage.IsRipRelativeLea(bytes[..3]))
                throw new InvalidDataException($"Reference 0x{site.Rva:X8} is not a RIP-relative LEA.");
            var displacement = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes[3..]);
            var target = unchecked((uint)((long)site.Rva + 7 + displacement));
            if (target != sourceRva)
                throw new InvalidDataException($"Reference 0x{site.Rva:X8} targets a different string.");
        }
        else
        {
            var pointer = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            if (pointer != image.ImageBase + sourceRva)
                throw new InvalidDataException($"Absolute reference 0x{site.Rva:X8} targets a different string.");
        }
    }

    internal static string Fingerprint(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes))[..16];

    private static uint ParseRva(string value)
    {
        var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        if (!uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rva))
            throw new InvalidDataException($"Invalid RVA '{value}'.");
        return rva;
    }

    private static ExeReferenceKind ParseKind(string value) =>
        value.ToLowerInvariant() switch
        {
            "rip_lea" => ExeReferenceKind.RipLea,
            "abs64" => ExeReferenceKind.Absolute64,
            _ => throw new InvalidDataException($"Unsupported EXE reference kind '{value}'.")
        };

    public sealed record ResolvedEntry(
        uint SourceRva, string SourceSha1, IReadOnlyList<ResolvedSite> Sites);

    public sealed record ResolvedSite(
        ExeReferenceKind Kind, uint Rva, string Fingerprint, string Classification);
}

public enum ExeReferenceKind
{
    RipLea,
    Absolute64
}
