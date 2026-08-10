using System.Buffers.Binary;
using System.Text;

namespace SpaceSimLocalizer.Core;

public sealed class PackEntry
{
    public required string Path { get; init; }
    public required byte[] Data { get; set; }
}

public sealed class PackArchive
{
    public const byte XorKey = 0xAB;
    public List<PackEntry> Entries { get; } = [];

    public static PackArchive Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(5).SequenceEqual("PACK\0"u8.ToArray()))
            throw new InvalidDataException("File is not a valid PACK\\0 archive.");

        var count = reader.ReadUInt32();
        if (count > 1_000_000)
            throw new InvalidDataException($"Unreasonable pack entry count: {count}.");

        var index = new List<(string Path, ulong Offset, ulong Size)>((int)count);
        for (var i = 0; i < count; i++)
        {
            var nameBytes = new List<byte>();
            byte current;
            while ((current = reader.ReadByte()) != 0)
            {
                nameBytes.Add(current);
                if (nameBytes.Count > 32_768)
                    throw new InvalidDataException("Pack entry path is too long.");
            }

            var name = Encoding.UTF8.GetString(nameBytes.ToArray());
            var offset = reader.ReadUInt64();
            var size = reader.ReadUInt64();
            if (offset > (ulong)stream.Length || size > (ulong)stream.Length - offset)
                throw new InvalidDataException($"Entry '{name}' points outside the archive.");
            index.Add((name, offset, size));
        }

        var archive = new PackArchive();
        foreach (var item in index)
        {
            if (item.Size > int.MaxValue)
                throw new InvalidDataException($"Entry '{item.Path}' is too large.");
            stream.Position = (long)item.Offset;
            var data = reader.ReadBytes((int)item.Size);
            for (var i = 0; i < data.Length; i++)
                data[i] ^= XorKey;
            archive.Entries.Add(new PackEntry { Path = item.Path, Data = data });
        }

        return archive;
    }

    public void Write(string path)
    {
        var names = Entries.Select(e => Encoding.UTF8.GetBytes(e.Path)).ToArray();
        ulong offset = 5 + 4;
        for (var i = 0; i < Entries.Count; i++)
            offset += (ulong)names[i].Length + 1 + 16;

        var offsets = new ulong[Entries.Count];
        for (var i = 0; i < Entries.Count; i++)
        {
            offsets[i] = offset;
            offset += (ulong)Entries[i].Data.Length;
        }

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write("PACK\0"u8.ToArray());
        writer.Write((uint)Entries.Count);
        for (var i = 0; i < Entries.Count; i++)
        {
            writer.Write(names[i]);
            writer.Write((byte)0);
            writer.Write(offsets[i]);
            writer.Write((ulong)Entries[i].Data.Length);
        }

        foreach (var entry in Entries)
        {
            var encoded = new byte[entry.Data.Length];
            for (var i = 0; i < entry.Data.Length; i++)
                encoded[i] = (byte)(entry.Data[i] ^ XorKey);
            writer.Write(encoded);
        }
        stream.Flush(flushToDisk: true);
    }

    public PackEntry Get(string path) =>
        Entries.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.Ordinal))
        ?? throw new KeyNotFoundException(path);
}
