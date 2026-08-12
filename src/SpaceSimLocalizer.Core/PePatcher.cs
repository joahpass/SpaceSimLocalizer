using System.Buffers.Binary;
using System.Text;

namespace SpaceSimLocalizer.Core;

public sealed record PePatchResult(
    byte[] Image,
    int TranslationCount,
    bool FontPatched,
    bool GlyphRangesPatched,
    IReadOnlyList<string> Warnings);

public static class PePatcher
{
    private const uint ReadInitializedData = 0x40000040;

    public static PePatchResult Patch(
        byte[] original,
        PoCatalog catalog,
        byte[]? replacementFont = null,
        bool patchGlyphRanges = false,
        IReadOnlySet<uint>? allowedSourceRvas = null,
        ExeReferenceMap? exactReferences = null,
        IEnumerable<int>? additionalGlyphCodePoints = null,
        DisplayAliasDocument? displayAliases = null)
    {
        TranslationValidator.ThrowIfInvalid(catalog.Entries);
        var image = new PeImage(original);
        exactReferences?.ValidateFor(original);
        if (image.Sections.Any(s => s.Name == ".l10n"))
            throw new InvalidDataException("The executable already contains a .l10n section; restore the original first.");

        var warnings = new List<string>();
        var excludedByProfile = 0;
        var approved = new List<(
            TranslationEntry Entry,
            uint SourceRva,
            IReadOnlyList<ExeReferenceMap.ResolvedSite> Sites)>();
        foreach (var entry in catalog.Entries.Where(e =>
                     !e.Fuzzy
                     && !string.IsNullOrWhiteSpace(e.Translation)
                     && !string.Equals(e.Source, e.Translation, StringComparison.Ordinal)))
        {
            if (!PeImage.TryParseContextRva(entry.Context, out var sourceRva))
                continue;
            if (!PeTextSafety.ShouldPatch(entry.Source))
            {
                excludedByProfile++;
                continue;
            }
            var actual = image.ReadAsciiZ(sourceRva);
            if (!string.Equals(actual, entry.Source, StringComparison.Ordinal))
                throw new InvalidDataException($"Source text changed at RVA 0x{sourceRva:X}: '{entry.Source}' != '{actual}'.");
            IReadOnlyList<ExeReferenceMap.ResolvedSite> sites;
            if (exactReferences is not null)
            {
                if (!exactReferences.TryGet(sourceRva, out var exact))
                {
                    excludedByProfile++;
                    continue;
                }
                sites = exact.Sites;
            }
            else
            {
                if (allowedSourceRvas is not null && !allowedSourceRvas.Contains(sourceRva))
                {
                    excludedByProfile++;
                    continue;
                }
                sites = image.FindRipRelativeLeaReferences(sourceRva)
                    .Select(reference => new ExeReferenceMap.ResolvedSite(
                        ExeReferenceKind.RipLea, reference, "", "legacy-ui-only"))
                    .ToArray();
            }
            if (sites.Count == 0)
                throw new InvalidDataException($"No verified reference for '{entry.Source}'.");
            approved.Add((entry, sourceRva, sites));
        }
        if (excludedByProfile > 0)
            warnings.Add(
                $"Safety profile excluded {excludedByProfile} EXE translations that were not verified as UI-only.");

        var payload = new List<byte>();
        var translationOffsets = new Dictionary<uint, uint>();
        foreach (var item in approved)
        {
            translationOffsets[item.SourceRva] = (uint)payload.Count;
            payload.AddRange(Encoding.UTF8.GetBytes(item.Entry.Translation));
            payload.Add(0);
        }

        uint? fontOffset = null;
        uint? embeddedCompressedFontRva = null;
        if (replacementFont is { Length: > 0 })
        {
            ValidateSfnt(replacementFont);
            embeddedCompressedFontRva = image.FindEmbeddedCompressedDefaultFont()
                ?? throw new InvalidDataException(
                    "Could not locate the referenced ImGui compressed default-font block.");
            var compressedFont = StbCompressor.Compress(replacementFont);
            Pad(payload, 4);
            fontOffset = (uint)payload.Count;
            payload.AddRange(compressedFont);
        }

        uint? glyphRangesOffset = null;
        if (patchGlyphRanges || replacementFont is not null)
        {
            Pad(payload, 2);
            glyphRangesOffset = (uint)payload.Count;
            var glyphRanges = BuildGlyphRanges(
                approved.SelectMany(a => a.Entry.Translation.EnumerateRunes()).Select(r => r.Value)
                    .Concat(additionalGlyphCodePoints ?? []));
            foreach (var value in glyphRanges)
            {
                payload.Add((byte)(value & 0xFF));
                payload.Add((byte)(value >> 8));
            }
        }

        var lastSection = image.Sections.MaxBy(s => s.RawAddress + s.RawSize)!;
        var newRawAddress = PeImage.Align(
            Math.Max((uint)original.Length, lastSection.RawAddress + lastSection.RawSize),
            image.FileAlignment);
        var newVirtualAddress = PeImage.Align(
            image.Sections.Max(s => s.VirtualAddress + Math.Max(s.VirtualSize, s.RawSize)),
            image.SectionAlignment);
        var runtimeWrappers = RuntimeLookupPatcher.Append(
            payload, newVirtualAddress, image, displayAliases);

        if (approved.Count == 0 && fontOffset is null && runtimeWrappers.Count == 0)
            return new PePatchResult(original.ToArray(), 0, false, false, warnings);

        var virtualSize = checked((uint)payload.Count);
        var rawSize = PeImage.Align(virtualSize, image.FileAlignment);

        var newHeaderOffset = image.SectionTableOffset + image.NumberOfSections * 40;
        if (newHeaderOffset + 40 > image.SizeOfHeaders)
            throw new InvalidDataException("PE header has no room for another section.");
        var outputLength = checked((int)(newRawAddress + rawSize));
        var output = new byte[outputLength];
        Buffer.BlockCopy(original, 0, output, 0, original.Length);
        payload.CopyTo(output, checked((int)newRawAddress));

        foreach (var item in approved)
        {
            var target = newVirtualAddress + translationOffsets[item.SourceRva];
            PatchExactReferences(image, output, item.Sites, target);
        }
        RuntimeLookupPatcher.PatchCalls(image, output, runtimeWrappers);

        var fontPatched = false;
        if (fontOffset is not null && embeddedCompressedFontRva is not null)
        {
            var target = newVirtualAddress + fontOffset.Value;
            var refs = image.FindRipRelativeLeaReferences(embeddedCompressedFontRva.Value);
            if (refs.Count == 0)
                throw new InvalidDataException(
                    "Compressed default font has no verified RIP-relative references.");
            PatchRipReferences(image, output, refs, target);
            fontPatched = true;
        }

        var glyphPatch = glyphRangesOffset is not null
            ? PatchDefaultGlyphRanges(image, output, newVirtualAddress + glyphRangesOffset.Value)
            : (Patched: false, OverridesDisabled: 0);
        var glyphPatched = glyphPatch.Patched;
        if (!glyphPatched && replacementFont is not null)
            warnings.Add("Font was replaced, but the default ImGui glyph-range table was not found.");
        if (replacementFont is not null && glyphPatch.OverridesDisabled == 0)
            throw new InvalidDataException(
                "Could not verify and disable the active fonts' custom Latin-only glyph-range override.");

        var sectionCharacteristics = runtimeWrappers.Count > 0
            ? 0x60000020u // readable executable code; payload also contains read-only data
            : ReadInitializedData;
        WriteSectionHeader(output, newHeaderOffset, ".l10n", virtualSize, newVirtualAddress,
            rawSize, newRawAddress, sectionCharacteristics);
        BinaryPrimitives.WriteUInt16LittleEndian(
            output.AsSpan(image.PeHeaderOffset + 6, 2), checked((ushort)(image.NumberOfSections + 1)));
        BinaryPrimitives.WriteUInt32LittleEndian(
            output.AsSpan(image.OptionalHeaderOffset + 56, 4),
            PeImage.Align(newVirtualAddress + virtualSize, image.SectionAlignment));
        BinaryPrimitives.WriteUInt32LittleEndian(
            output.AsSpan(image.OptionalHeaderOffset + 64, 4), 0);

        _ = new PeImage(output);
        return new PePatchResult(output, approved.Count, fontPatched, glyphPatched, warnings);
    }

    private static void PatchRipReferences(
        PeImage image, byte[] output, IEnumerable<uint> referenceRvas, uint targetRva)
    {
        foreach (var reference in referenceRvas)
        {
            var offset = image.RvaToOffset(reference);
            if (!PeImage.IsRipRelativeLea(output.AsSpan(offset, 3)))
                throw new InvalidDataException($"Instruction at RVA 0x{reference:X} is no longer a verified LEA.");
            var displacement = checked((int)((long)targetRva - (reference + 7L)));
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset + 3, 4), displacement);
        }
    }

    private static void PatchExactReferences(
        PeImage image,
        byte[] output,
        IEnumerable<ExeReferenceMap.ResolvedSite> sites,
        uint targetRva)
    {
        foreach (var site in sites)
        {
            var offset = image.RvaToOffset(site.Rva);
            if (site.Kind == ExeReferenceKind.RipLea)
            {
                if (!PeImage.IsRipRelativeLea(output.AsSpan(offset, 3)))
                    throw new InvalidDataException(
                        $"Instruction at RVA 0x{site.Rva:X} is no longer a verified LEA.");
                var displacement = checked((int)((long)targetRva - (site.Rva + 7L)));
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset + 3, 4), displacement);
            }
            else
            {
                BinaryPrimitives.WriteUInt64LittleEndian(
                    output.AsSpan(offset, 8), image.ImageBase + targetRva);
            }
        }
    }

    private static int PatchFontSizeImmediates(
        PeImage image, byte[] output, IEnumerable<uint> refs, int oldSize, int newSize)
    {
        var patched = new HashSet<int>();
        foreach (var rva in refs)
        {
            var center = image.RvaToOffset(rva);
            var start = Math.Max(0, center - 96);
            var end = Math.Min(output.Length - 4, center + 96);
            for (var offset = start; offset <= end; offset++)
            {
                if (BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(offset, 4)) != oldSize)
                    continue;
                var validMovImmediate = offset >= 1 && output[offset - 1] is >= 0xB8 and <= 0xBF;
                var validExtendedMov = offset >= 2 && output[offset - 2] == 0x41
                    && output[offset - 1] is >= 0xB8 and <= 0xBF;
                var validPush = offset >= 1 && output[offset - 1] == 0x68;
                if (!validMovImmediate && !validExtendedMov && !validPush)
                    continue;
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset, 4), newSize);
                patched.Add(offset);
            }
        }
        return patched.Count;
    }

    private static (bool Patched, int OverridesDisabled) PatchDefaultGlyphRanges(
        PeImage image, byte[] output, uint targetRva)
    {
        var rdata = image.GetSection(".rdata");
        var pattern = new byte[] { 0x20, 0x00, 0xFF, 0x00, 0x00, 0x00 };
        var start = checked((int)rdata.RawAddress);
        var end = checked((int)Math.Min((ulong)output.Length, rdata.RawAddress + rdata.RawSize));
        var patched = false;
        var overridesDisabled = 0;
        for (var offset = start; offset + pattern.Length <= end; offset++)
        {
            if (!output.AsSpan(offset, pattern.Length).SequenceEqual(pattern))
                continue;
            var rva = rdata.VirtualAddress + (uint)(offset - start);
            var refs = image.FindRipRelativeLeaReferences(rva);
            if (refs.Count == 0) continue;
            PatchRipReferences(image, output, refs, targetRva);
            foreach (var reference in refs)
            {
                var instructionOffset = image.RvaToOffset(reference);
                var overridePattern = new byte[]
                {
                    0x48, 0x85, 0xC0,       // test rax, rax
                    0x48, 0x0F, 0x45, 0xD0 // cmovne rdx, rax
                };
                var following = instructionOffset + 7;
                if (following + overridePattern.Length > output.Length
                    || !output.AsSpan(following, overridePattern.Length)
                        .SequenceEqual(overridePattern))
                    continue;
                output.AsSpan(following + 3, 4).Fill(0x90);
                overridesDisabled++;
            }
            patched = true;
        }
        return (patched, overridesDisabled);
    }

    private static ushort[] BuildGlyphRanges(IEnumerable<int> codePoints)
    {
        var points = new SortedSet<int>(codePoints.Where(c => c is > 0 and <= 0xFFFF))
        {
            0x20, 0xFF
        };
        var result = new List<ushort> { 0x20, 0xFF };
        var nonLatin = points.Where(p => p > 0xFF).ToArray();
        for (var i = 0; i < nonLatin.Length;)
        {
            var start = nonLatin[i];
            var end = start;
            while (++i < nonLatin.Length && nonLatin[i] == end + 1)
                end = nonLatin[i];
            result.Add((ushort)start);
            result.Add((ushort)end);
        }
        result.Add(0);
        return result.ToArray();
    }

    private static void ValidateSfnt(byte[] font)
    {
        if (font.Length < 12)
            throw new InvalidDataException("Font file is too small.");
        var tag = Encoding.ASCII.GetString(font, 0, 4);
        var valid = font.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 1, 0, 0 })
                    || tag is "OTTO" or "ttcf";
        if (!valid)
            throw new InvalidDataException("Only TrueType/OpenType fonts are supported.");
        if (font.Length > 64 * 1024 * 1024)
            throw new InvalidDataException("Font file exceeds 64 MiB.");
    }

    private static void WriteSectionHeader(
        byte[] output, int offset, string name, uint virtualSize, uint virtualAddress,
        uint rawSize, uint rawAddress, uint characteristics)
    {
        output.AsSpan(offset, 40).Clear();
        Encoding.ASCII.GetBytes(name).CopyTo(output, offset);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 8, 4), virtualSize);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 12, 4), virtualAddress);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 16, 4), rawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 20, 4), rawAddress);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 36, 4), characteristics);
    }

    private static void Pad(List<byte> payload, int alignment)
    {
        while (payload.Count % alignment != 0)
            payload.Add(0);
    }
}
