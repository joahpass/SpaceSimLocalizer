namespace SpaceSimLocalizer.Core;

public static class AssetFontInjector
{
    public static int ReplaceFonts(PackArchive archive, byte[] fontBytes, IEnumerable<string> targets)
    {
        ValidateFont(fontBytes);
        var targetSet = targets.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (targetSet.Count == 0)
            throw new InvalidDataException("The language pack font has no asset targets.");

        var replaced = 0;
        foreach (var entry in archive.Entries)
        {
            if (!targetSet.Contains(entry.Path)) continue;
            entry.Data = fontBytes.ToArray();
            replaced++;
        }
        if (replaced != targetSet.Count)
        {
            var missing = targetSet
                .Where(target => archive.Entries.All(e => !string.Equals(e.Path, target, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            throw new InvalidDataException("Font target(s) are missing from assets.data: " + string.Join(", ", missing));
        }
        return replaced;
    }

    private static void ValidateFont(byte[] bytes)
    {
        if (bytes.Length < 12 || bytes.Length > 64 * 1024 * 1024)
            throw new InvalidDataException("Font size is outside the supported range.");
        var valid = bytes.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 1, 0, 0 })
                    || bytes.AsSpan(0, 4).SequenceEqual("OTTO"u8)
                    || bytes.AsSpan(0, 4).SequenceEqual("ttcf"u8);
        if (!valid)
            throw new InvalidDataException("Only TrueType/OpenType fonts are supported.");
    }
}
