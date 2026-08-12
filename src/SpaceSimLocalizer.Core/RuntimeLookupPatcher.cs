using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SpaceSimLocalizer.Core;

internal static class RuntimeLookupPatcher
{
    internal sealed record Wrapper(int PayloadOffset, uint Rva, RuntimeLookupPatchSite Site);

    public static IReadOnlyList<Wrapper> Append(
        List<byte> payload,
        uint sectionRva,
        PeImage image,
        DisplayAliasDocument? document)
    {
        if (document is null || document.SchemaVersion < 3
            || document.RuntimeLookups.Count == 0)
            return [];

        var aliases = document.Aliases
            .Where(alias => alias.PatchType == "runtime-lookup")
            .ToDictionary(alias => alias.Source, StringComparer.Ordinal);
        var translationRvas = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var alias in aliases.Values)
        {
            translationRvas[alias.Source] = sectionRva + checked((uint)payload.Count);
            payload.AddRange(Encoding.UTF8.GetBytes(alias.Translation));
            payload.Add(0);
        }

        Pad(payload, 16);
        var wrappers = new List<Wrapper>();
        foreach (var site in document.RuntimeLookups)
        {
            ValidateSite(image, site);
            var allowed = site.AllowedSources.Select(source =>
            {
                if (!aliases.TryGetValue(source, out var alias))
                    throw new InvalidDataException(
                        $"Runtime lookup authorizes unknown source '{source}'.");
                return (alias.Source, TranslationRva: translationRvas[source]);
            }).ToArray();
            var offset = payload.Count;
            var wrapperRva = sectionRva + checked((uint)offset);
            payload.AddRange(EmitWrapper(
                wrapperRva, ParseRva(site.TargetRva),
                site.InputRegister, allowed));
            wrappers.Add(new Wrapper(offset, wrapperRva, site));
            Pad(payload, 16);
        }
        return wrappers;
    }

    public static void PatchCalls(
        PeImage image,
        byte[] output,
        IReadOnlyList<Wrapper> wrappers)
    {
        foreach (var wrapper in wrappers)
        {
            var callRva = ParseRva(wrapper.Site.CallRva);
            var offset = image.RvaToOffset(callRva);
            var displacement = checked((int)((long)wrapper.Rva - (callRva + 5L)));
            output[offset] = 0xE8;
            BinaryPrimitives.WriteInt32LittleEndian(
                output.AsSpan(offset + 1, 4), displacement);
        }
    }

    internal static byte[] EmitWrapper(
        uint wrapperRva,
        uint targetRva,
        string inputRegister,
        IReadOnlyList<(string Source, uint TranslationRva)> aliases)
    {
        var register = inputRegister switch
        {
            "rcx" => 1,
            "rdx" => 2,
            _ => throw new InvalidDataException(
                $"Unsupported runtime lookup register '{inputRegister}'.")
        };
        var code = new List<byte>();
        // A null display pointer is passed through unchanged.
        code.AddRange(register == 1
            ? new byte[] { 0x48, 0x85, 0xC9 }
            : new byte[] { 0x48, 0x85, 0xD2 });
        var nullJump = EmitNearJump(code, 0x84);
        foreach (var alias in aliases)
        {
            if (!alias.Source.All(character => character is > '\0' and <= '\x7F'))
                throw new InvalidDataException(
                    "Runtime lookup sources must be non-empty ASCII strings.");
            var mismatchJumps = new List<int>();
            var source = Encoding.ASCII.GetBytes(alias.Source + "\0");
            for (var index = 0; index < source.Length; index++)
            {
                EmitCompareByte(code, register, index, source[index]);
                mismatchJumps.Add(EmitNearJump(code, 0x85));
            }
            var leaOffset = code.Count;
            code.AddRange(register == 1
                ? new byte[] { 0x48, 0x8D, 0x0D, 0, 0, 0, 0 }
                : new byte[] { 0x48, 0x8D, 0x15, 0, 0, 0, 0 });
            WriteRel32(code, leaOffset + 3,
                alias.TranslationRva,
                wrapperRva + checked((uint)leaOffset) + 7);
            EmitTailJump(code, wrapperRva, targetRva);
            var next = code.Count;
            foreach (var jump in mismatchJumps)
                WriteRel32(code, jump + 2,
                    wrapperRva + checked((uint)next),
                    wrapperRva + checked((uint)jump) + 6);
        }
        var fallback = code.Count;
        WriteRel32(code, nullJump + 2,
            wrapperRva + checked((uint)fallback),
            wrapperRva + checked((uint)nullJump) + 6);
        EmitTailJump(code, wrapperRva, targetRva);
        return code.ToArray();
    }

    private static void ValidateSite(PeImage image, RuntimeLookupPatchSite site)
    {
        var callRva = ParseRva(site.CallRva);
        var targetRva = ParseRva(site.TargetRva);
        var returnRva = ParseRva(site.ReturnRva);
        if (returnRva != callRva + 5)
            throw new InvalidDataException(
                $"Runtime lookup return RVA is invalid at 0x{callRva:X8}.");
        var offset = image.RvaToOffset(callRva);
        var bytes = image.Bytes.AsSpan(offset, 5);
        if (bytes[0] != 0xE8)
            throw new InvalidDataException(
                $"Runtime lookup site 0x{callRva:X8} is not a relative call.");
        var actualTarget = unchecked((uint)(
            (long)callRva + 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes[1..])));
        if (actualTarget != targetRva)
            throw new InvalidDataException(
                $"Runtime lookup call target changed at 0x{callRva:X8}.");
        var fingerprint = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        if (!string.Equals(fingerprint, site.Fingerprint,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Runtime lookup fingerprint changed at 0x{callRva:X8}.");
    }

    private static void EmitCompareByte(
        List<byte> code, int register, int displacement, byte value)
    {
        code.Add(0x80);
        if (displacement == 0)
            code.Add((byte)(0x38 + register));
        else
        {
            code.Add((byte)(0x78 + register));
            code.Add(checked((byte)displacement));
        }
        code.Add(value);
    }

    private static int EmitNearJump(List<byte> code, byte condition)
    {
        var offset = code.Count;
        code.Add(0x0F);
        code.Add(condition);
        code.AddRange(new byte[4]);
        return offset;
    }

    private static void EmitTailJump(
        List<byte> code, uint wrapperRva, uint targetRva)
    {
        var offset = code.Count;
        code.Add(0xE9);
        code.AddRange(new byte[4]);
        WriteRel32(code, offset + 1, targetRva,
            wrapperRva + checked((uint)offset) + 5);
    }

    private static void WriteRel32(
        List<byte> code, int displacementOffset, uint target, uint nextInstruction)
    {
        var displacement = checked((int)((long)target - nextInstruction));
        var bytes = BitConverter.GetBytes(displacement);
        for (var index = 0; index < 4; index++)
            code[displacementOffset + index] = bytes[index];
    }

    private static uint ParseRva(string value)
    {
        var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? value[2..] : value;
        if (!uint.TryParse(text,
                System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture,
                out var rva))
            throw new InvalidDataException($"Invalid RVA '{value}'.");
        return rva;
    }

    private static void Pad(List<byte> payload, int alignment)
    {
        while (payload.Count % alignment != 0)
            payload.Add(0);
    }
}
