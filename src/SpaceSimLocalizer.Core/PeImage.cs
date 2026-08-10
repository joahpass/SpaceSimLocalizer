using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SpaceSimLocalizer.Core;

public sealed record PeSection(
    string Name,
    uint VirtualAddress,
    uint VirtualSize,
    uint RawAddress,
    uint RawSize,
    uint Characteristics,
    int HeaderOffset)
{
    public bool Executable => (Characteristics & 0x20000000) != 0;
}

public sealed record PeStringCandidate(
    string Context,
    string Source,
    uint Rva,
    IReadOnlyList<uint> ReferenceRvas,
    IReadOnlyList<uint> AbsoluteReferenceRvas);

public sealed class PeImage
{
    private Dictionary<uint, List<uint>>? _ripLeaIndex;
    private Dictionary<uint, List<uint>>? _absolutePointerIndex;
    public byte[] Bytes { get; }
    public int PeHeaderOffset { get; }
    public int OptionalHeaderOffset { get; }
    public int SectionTableOffset { get; }
    public ushort NumberOfSections { get; }
    public ushort OptionalHeaderSize { get; }
    public ulong ImageBase { get; }
    public uint SectionAlignment { get; }
    public uint FileAlignment { get; }
    public uint SizeOfImage { get; }
    public uint SizeOfHeaders { get; }
    public IReadOnlyList<PeSection> Sections { get; }

    public PeImage(byte[] bytes)
    {
        Bytes = bytes;
        if (bytes.Length < 512 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
            throw new InvalidDataException("Not a PE image.");
        PeHeaderOffset = checked((int)ReadU32(0x3C));
        if (PeHeaderOffset < 0 || PeHeaderOffset + 24 > bytes.Length
            || !bytes.AsSpan(PeHeaderOffset, 4).SequenceEqual("PE\0\0"u8))
            throw new InvalidDataException("Invalid PE signature.");
        NumberOfSections = ReadU16(PeHeaderOffset + 6);
        OptionalHeaderSize = ReadU16(PeHeaderOffset + 20);
        OptionalHeaderOffset = PeHeaderOffset + 24;
        if (ReadU16(OptionalHeaderOffset) != 0x20B)
            throw new InvalidDataException("Only PE32+ images are supported.");
        ImageBase = ReadU64(OptionalHeaderOffset + 24);
        SectionAlignment = ReadU32(OptionalHeaderOffset + 32);
        FileAlignment = ReadU32(OptionalHeaderOffset + 36);
        SizeOfImage = ReadU32(OptionalHeaderOffset + 56);
        SizeOfHeaders = ReadU32(OptionalHeaderOffset + 60);
        SectionTableOffset = OptionalHeaderOffset + OptionalHeaderSize;

        var sections = new List<PeSection>(NumberOfSections);
        for (var i = 0; i < NumberOfSections; i++)
        {
            var offset = SectionTableOffset + i * 40;
            if (offset + 40 > bytes.Length)
                throw new InvalidDataException("Truncated PE section table.");
            var name = Encoding.ASCII.GetString(bytes, offset, 8).TrimEnd('\0');
            sections.Add(new PeSection(
                name,
                ReadU32(offset + 12),
                ReadU32(offset + 8),
                ReadU32(offset + 20),
                ReadU32(offset + 16),
                ReadU32(offset + 36),
                offset));
        }
        Sections = sections;
    }

    public static PeImage Open(string path) => new(File.ReadAllBytes(path));

    public PeSection GetSection(string name) =>
        Sections.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidDataException($"PE section '{name}' was not found.");

    public int RvaToOffset(uint rva)
    {
        foreach (var section in Sections)
        {
            var extent = Math.Max(section.VirtualSize, section.RawSize);
            if (rva >= section.VirtualAddress && rva < section.VirtualAddress + extent)
                return checked((int)(section.RawAddress + rva - section.VirtualAddress));
        }
        if (rva < SizeOfHeaders) return checked((int)rva);
        throw new InvalidDataException($"RVA 0x{rva:X} is not mapped.");
    }

    public uint OffsetToRva(int offset)
    {
        foreach (var section in Sections)
        {
            if (offset >= section.RawAddress && offset < section.RawAddress + section.RawSize)
                return checked(section.VirtualAddress + (uint)offset - section.RawAddress);
        }
        if (offset >= 0 && offset < SizeOfHeaders) return (uint)offset;
        throw new InvalidDataException($"File offset 0x{offset:X} is not mapped.");
    }

    public string ReadAsciiZ(uint rva, int maximum = 16_384)
    {
        var offset = RvaToOffset(rva);
        var end = offset;
        while (end < Bytes.Length && end - offset < maximum && Bytes[end] != 0)
            end++;
        if (end == Bytes.Length || end - offset == maximum)
            throw new InvalidDataException($"Unterminated string at RVA 0x{rva:X}.");
        return Encoding.UTF8.GetString(Bytes, offset, end - offset);
    }

    public IReadOnlyList<(uint Rva, string Section)> FindUtf8Occurrences(string value)
    {
        var pattern = Encoding.UTF8.GetBytes(value);
        if (pattern.Length == 0) return [];
        var result = new List<(uint, string)>();
        foreach (var section in Sections)
        {
            var start = checked((int)section.RawAddress);
            var end = checked((int)Math.Min((ulong)Bytes.Length, section.RawAddress + section.RawSize));
            for (var offset = start; offset + pattern.Length <= end;)
            {
                var relative = Bytes.AsSpan(offset, end - offset).IndexOf(pattern);
                if (relative < 0) break;
                offset += relative;
                result.Add((OffsetToRva(offset), section.Name));
                offset++;
            }
        }
        return result;
    }

    public IReadOnlyList<uint> FindRipRelativeLeaReferences(uint targetRva)
    {
        _ripLeaIndex ??= BuildRipLeaIndex();
        return _ripLeaIndex.TryGetValue(targetRva, out var refs) ? refs : [];
    }

    public IReadOnlyList<uint> FindAbsolutePointerReferences(uint targetRva)
    {
        _absolutePointerIndex ??= BuildAbsolutePointerIndex();
        return _absolutePointerIndex.TryGetValue(targetRva, out var refs) ? refs : [];
    }

    private Dictionary<uint, List<uint>> BuildAbsolutePointerIndex()
    {
        var index = new Dictionary<uint, List<uint>>();
        foreach (var section in Sections.Where(section => !section.Executable))
        {
            var start = checked((int)section.RawAddress);
            var end = checked((int)Math.Min((ulong)Bytes.Length, section.RawAddress + section.RawSize));
            for (var offset = start; offset + 8 <= end; offset++)
            {
                var pointer = BinaryPrimitives.ReadUInt64LittleEndian(Bytes.AsSpan(offset, 8));
                if (pointer < ImageBase || pointer >= ImageBase + SizeOfImage)
                    continue;
                var targetRva = checked((uint)(pointer - ImageBase));
                if (!index.TryGetValue(targetRva, out var refs))
                    index[targetRva] = refs = [];
                refs.Add(OffsetToRva(offset));
            }
        }
        return index;
    }

    private Dictionary<uint, List<uint>> BuildRipLeaIndex()
    {
        var index = new Dictionary<uint, List<uint>>();
        foreach (var section in Sections.Where(s => s.Executable))
        {
            var start = checked((int)section.RawAddress);
            var end = checked((int)Math.Min((ulong)Bytes.Length, section.RawAddress + section.RawSize));
            for (var offset = start; offset + 7 <= end; offset++)
            {
                if (!IsRipRelativeLea(Bytes.AsSpan(offset, 3)))
                    continue;
                var displacement = BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(offset + 3, 4));
                var instructionRva = section.VirtualAddress + (uint)(offset - start);
                var actualTarget = unchecked((uint)((long)instructionRva + 7 + displacement));
                if (!index.TryGetValue(actualTarget, out var refs))
                    index[actualTarget] = refs = [];
                refs.Add(instructionRva);
            }
        }
        return index;
    }

    public List<PeStringCandidate> ExtractTranslatableStrings()
    {
        var section = GetSection(".rdata");
        var start = checked((int)section.RawAddress);
        var end = checked((int)Math.Min((ulong)Bytes.Length, section.RawAddress + section.RawSize));
        var result = new List<PeStringCandidate>();
        for (var cursor = start; cursor < end;)
        {
            if (!IsPrintable(Bytes[cursor]))
            {
                cursor++;
                continue;
            }
            var valueStart = cursor;
            while (cursor < end && IsPrintable(Bytes[cursor])) cursor++;
            if (cursor >= end || Bytes[cursor] != 0)
                continue;
            var length = cursor - valueStart;
            cursor++;
            if (length < 3 || length > 2048)
                continue;
            var source = Encoding.UTF8.GetString(Bytes, valueStart, length);
            if (!LooksUserFacing(source))
                continue;
            var rva = section.VirtualAddress + (uint)(valueStart - start);
            var refs = FindRipRelativeLeaReferences(rva);
            var absoluteRefs = FindAbsolutePointerReferences(rva);
            if (refs.Count == 0 && absoluteRefs.Count == 0)
                continue;
            var fingerprint = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(source)))[..10];
            result.Add(new PeStringCandidate(
                $"exe:rva=0x{rva:X8};sha1={fingerprint}",
                source,
                rva,
                refs,
                absoluteRefs));
        }
        return result;
    }

    public static bool TryParseContextRva(string context, out uint rva)
    {
        rva = 0;
        const string marker = "exe:rva=0x";
        if (!context.StartsWith(marker, StringComparison.Ordinal))
            return false;
        var end = context.IndexOf(';', marker.Length);
        var value = end < 0 ? context[marker.Length..] : context[marker.Length..end];
        return uint.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out rva);
    }

    public (uint Rva, int Length)? FindEmbeddedProggyFont()
    {
        var rdata = GetSection(".rdata");
        var start = checked((int)rdata.RawAddress);
        var end = checked((int)Math.Min((ulong)Bytes.Length, rdata.RawAddress + rdata.RawSize));
        for (var offset = start; offset + 12 < end; offset++)
        {
            if (!Bytes.AsSpan(offset, 4).SequenceEqual(new byte[] { 0, 1, 0, 0 }))
                continue;
            var tableCount = BinaryPrimitives.ReadUInt16BigEndian(Bytes.AsSpan(offset + 4, 2));
            if (tableCount == 0 || tableCount > 128 || offset + 12 + tableCount * 16 > end)
                continue;
            var length = 12;
            var valid = true;
            for (var i = 0; i < tableCount; i++)
            {
                var record = offset + 12 + i * 16;
                var tableOffset = BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(record + 8, 4));
                var tableLength = BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(record + 12, 4));
                if (tableOffset > int.MaxValue || tableLength > int.MaxValue
                    || (ulong)tableOffset + tableLength > (ulong)(end - offset))
                {
                    valid = false;
                    break;
                }
                length = Math.Max(length, checked((int)(tableOffset + tableLength)));
            }
            if (!valid) continue;
            length = checked((int)Align((uint)length, 4));
            var fontBytes = Bytes.AsSpan(offset, length);
            if (fontBytes.IndexOf("ProggyClean"u8) < 0)
                continue;
            return (rdata.VirtualAddress + (uint)(offset - start), length);
        }
        return null;
    }

    public uint? FindEmbeddedCompressedDefaultFont()
    {
        var section = GetSection(".rdata");
        var start = checked((int)section.RawAddress);
        var end = checked((int)Math.Min((ulong)Bytes.Length, section.RawAddress + section.RawSize));
        for (var offset = start; offset + 16 <= end; offset++)
        {
            if (!Bytes.AsSpan(offset, 4).SequenceEqual(new byte[] { 0x57, 0xBC, 0, 0 }))
                continue;
            var highLength = BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(offset + 4, 4));
            var length = BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(offset + 8, 4));
            var window = BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(offset + 12, 4));
            if (highLength != 0 || length is < 1024 or > 64 * 1024 * 1024
                || window != 0x40000)
                continue;
            var rva = section.VirtualAddress + (uint)(offset - start);
            if (FindRipRelativeLeaReferences(rva).Count > 0)
                return rva;
        }
        return null;
    }

    internal static bool IsRipRelativeLea(ReadOnlySpan<byte> opcode) =>
        opcode.Length == 3
        && (opcode[0] == 0x48 || opcode[0] == 0x4C)
        && opcode[1] == 0x8D
        && (opcode[2] & 0xC7) == 0x05;

    internal static uint Align(uint value, uint alignment) =>
        alignment == 0 ? value : checked((value + alignment - 1) / alignment * alignment);

    private ushort ReadU16(int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(Bytes.AsSpan(offset, 2));
    private uint ReadU32(int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(offset, 4));
    private ulong ReadU64(int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(Bytes.AsSpan(offset, 8));

    private static bool IsPrintable(byte value) => value is >= 0x20 and <= 0x7E;

    private static bool LooksUserFacing(string source)
    {
        if (!source.Any(char.IsLetter) || source.StartsWith(".?", StringComparison.Ordinal)
            || source.Contains("@@", StringComparison.Ordinal)
            || source.Contains('\\') || source.Contains("://", StringComparison.Ordinal)
            || source.Contains(".cpp", StringComparison.OrdinalIgnoreCase)
            || source.Contains(".pdb", StringComparison.OrdinalIgnoreCase)
            || source.Contains("ImGui", StringComparison.Ordinal)
            || source.Contains("ImPlot", StringComparison.Ordinal)
            || source.Contains("OpenGL", StringComparison.Ordinal)
            || source.Contains("Vulkan", StringComparison.Ordinal)
            || source.Contains("assert", StringComparison.OrdinalIgnoreCase)
            || source.Contains("invalid ", StringComparison.OrdinalIgnoreCase)
            || source.Contains("failed ", StringComparison.OrdinalIgnoreCase))
            return false;

        var allowed = source.Count(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c)
            || ".,!?;:'\"()[]{}<>+-_/%#=*".Contains(c));
        return allowed >= source.Length * 0.82;
    }
}
