namespace SpaceSimLocalizer.Core;

internal static class StbCompressor
{
    private const int Window = 0x40000;
    private const int HashSize = 32768;

    public static byte[] Compress(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty)
            throw new ArgumentException("Input must not be empty.", nameof(input));
        if (input.Length > int.MaxValue - 1024)
            throw new ArgumentOutOfRangeException(nameof(input));
        var data = input.ToArray();

        var output = new List<byte>(data.Length + 512 + data.Length / 4);
        WriteByte(output, 0x57);
        WriteByte(output, 0xBC);
        WriteU16BigEndian(output, 0);
        WriteU32BigEndian(output, 0);
        WriteU32BigEndian(output, checked((uint)data.Length));
        WriteU32BigEndian(output, Window);

        var hash = new int[HashSize];
        Array.Fill(hash, -1);
        var cursor = 0;
        var literalStart = 0;
        while (cursor < data.Length && cursor + 12 < data.Length)
        {
            var matchMax = Math.Min(65536, data.Length - cursor);
            var best = 2;
            var distance = 0;

            uint h = Hash3(data, cursor, 0, 1, 2);
            var h1 = Scramble(h);
            TryMatch(hash[h1], false);
            h = Hash2(data, cursor, h, 3, 4);
            var h2 = Scramble(h);
            TryMatch(hash[h2], true);
            h = Hash2(data, cursor, h, 5, 6);
            var h3 = Scramble(h);
            h = Hash2(data, cursor, h, 7, 8);
            TryMatch(hash[h3], true);
            h = Hash2(data, cursor, h, 9, 10);
            var h4 = Scramble(h);
            h = Hash2(data, cursor, h, 11, 12);
            TryMatch(hash[h4], true);
            hash[h1] = hash[h2] = hash[h3] = hash[h4] = cursor;

            if (best > 2 && best <= 0x80 && distance <= 0x100)
            {
                WriteLiterals(output, data, literalStart, cursor - literalStart);
                cursor += best;
                literalStart = cursor;
                WriteByte(output, 0x80 + best - 1);
                WriteByte(output, distance - 1);
            }
            else if (best > 5 && best <= 0x100 && distance <= 0x4000)
            {
                WriteLiterals(output, data, literalStart, cursor - literalStart);
                cursor += best;
                literalStart = cursor;
                WriteU16BigEndian(output, 0x4000 + distance - 1);
                WriteByte(output, best - 1);
            }
            else if (best > 7 && best <= 0x100 && distance <= 0x80000)
            {
                WriteLiterals(output, data, literalStart, cursor - literalStart);
                cursor += best;
                literalStart = cursor;
                WriteU24BigEndian(output, 0x180000 + distance - 1);
                WriteByte(output, best - 1);
            }
            else if (best > 8 && best <= 0x10000 && distance <= 0x80000)
            {
                WriteLiterals(output, data, literalStart, cursor - literalStart);
                cursor += best;
                literalStart = cursor;
                WriteU24BigEndian(output, 0x100000 + distance - 1);
                WriteU16BigEndian(output, best - 1);
            }
            else if (best > 9 && distance <= 0x1000000)
            {
                best = Math.Min(best, 65536);
                WriteLiterals(output, data, literalStart, cursor - literalStart);
                cursor += best;
                literalStart = cursor;
                if (best <= 0x100)
                {
                    WriteByte(output, 0x06);
                    WriteU24BigEndian(output, distance - 1);
                    WriteByte(output, best - 1);
                }
                else
                {
                    WriteByte(output, 0x04);
                    WriteU24BigEndian(output, distance - 1);
                    WriteU16BigEndian(output, best - 1);
                }
            }
            else
            {
                cursor++;
            }

            continue;

            void TryMatch(int candidate, bool skipDuplicate)
            {
                if (candidate < 0)
                    return;
                var candidateDistance = cursor - candidate;
                if (candidateDistance <= 0 || candidateDistance > Window
                    || (skipDuplicate && candidateDistance == distance))
                    return;
                var length = MatchLength(data, candidate, cursor, matchMax);
                if (length <= best || !IsUseful(length, candidateDistance))
                    return;
                best = length;
                distance = candidateDistance;
            }
        }

        WriteLiterals(output, data, literalStart, data.Length - literalStart);
        WriteU16BigEndian(output, 0x05FA);
        WriteU32BigEndian(output, Adler32(data));
        return output.ToArray();
    }

    private static bool IsUseful(int length, int distance) =>
        (length > 2 && distance <= 0x100)
        || (length > 5 && distance <= 0x4000)
        || (length > 7 && distance <= 0x80000);

    private static int MatchLength(
        ReadOnlySpan<byte> input, int first, int second, int maximum)
    {
        var length = 0;
        while (length < maximum && input[first + length] == input[second + length])
            length++;
        return length;
    }

    private static uint Hash3(
        ReadOnlySpan<byte> input, int offset, int c, int d, int e) =>
        unchecked(((uint)input[offset + c] << 14)
                  + ((uint)input[offset + d] << 7)
                  + input[offset + e]);

    private static uint Hash2(
        ReadOnlySpan<byte> input, int offset, uint hash, int c, int d) =>
        unchecked((hash << 14) + (hash >> 18)
                  + ((uint)input[offset + c] << 7)
                  + input[offset + d]);

    private static int Scramble(uint hash) =>
        checked((int)(unchecked(hash + (hash >> 16)) & (HashSize - 1)));

    private static void WriteLiterals(
        List<byte> output, ReadOnlySpan<byte> input, int offset, int count)
    {
        while (count > 65536)
        {
            WriteLiterals(output, input, offset, 65536);
            offset += 65536;
            count -= 65536;
        }
        if (count == 0)
            return;
        if (count <= 32)
            WriteByte(output, 0x20 + count - 1);
        else if (count <= 2048)
            WriteU16BigEndian(output, 0x0800 + count - 1);
        else
            WriteU24BigEndian(output, 0x070000 + count - 1);
        for (var i = 0; i < count; i++)
            output.Add(input[offset + i]);
    }

    private static uint Adler32(ReadOnlySpan<byte> input)
    {
        const uint modulus = 65521;
        uint first = 1;
        uint second = 0;
        var offset = 0;
        while (offset < input.Length)
        {
            var count = Math.Min(5552, input.Length - offset);
            for (var i = 0; i < count; i++)
            {
                first += input[offset++];
                second += first;
            }
            first %= modulus;
            second %= modulus;
        }
        return (second << 16) + first;
    }

    private static void WriteByte(List<byte> output, int value) =>
        output.Add(unchecked((byte)value));

    private static void WriteU16BigEndian(List<byte> output, int value)
    {
        WriteByte(output, value >> 8);
        WriteByte(output, value);
    }

    private static void WriteU24BigEndian(List<byte> output, int value)
    {
        WriteByte(output, value >> 16);
        WriteByte(output, value >> 8);
        WriteByte(output, value);
    }

    private static void WriteU32BigEndian(List<byte> output, uint value)
    {
        WriteByte(output, (int)(value >> 24));
        WriteByte(output, (int)(value >> 16));
        WriteByte(output, (int)(value >> 8));
        WriteByte(output, (int)value);
    }
}
