using System.Reflection;
using System.Text.Json;

namespace SpaceSimLocalizer.Core;

public static class PePatchSafetyProfile
{
    private sealed record ProfileDocument(
        string SteamAppId,
        string BuildId,
        string ExeSha256,
        string[] AllowedSourceRvas);

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlySet<uint>>> Profiles =
        new(LoadProfiles);

    public static IReadOnlySet<uint> GetRequired(string exeSha256)
    {
        if (Profiles.Value.TryGetValue(exeSha256, out var allowed))
            return allowed;
        throw new InvalidDataException(
            $"No verified UI-reference safety profile exists for EXE SHA-256 {exeSha256}.");
    }

    private static IReadOnlyDictionary<string, IReadOnlySet<uint>> LoadProfiles()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var result = new Dictionary<string, IReadOnlySet<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var resourceName in assembly.GetManifestResourceNames()
                     .Where(name => name.Contains(".Profiles.", StringComparison.Ordinal)
                                    && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidDataException($"Embedded safety profile is missing: {resourceName}");
            var profile = JsonSerializer.Deserialize<ProfileDocument>(
                              stream,
                              new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                          ?? throw new InvalidDataException($"Invalid safety profile: {resourceName}");
            var rvas = new HashSet<uint>();
            foreach (var value in profile.AllowedSourceRvas)
            {
                var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? value[2..]
                    : value;
                if (!uint.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out var rva))
                    throw new InvalidDataException(
                        $"Invalid RVA '{value}' in safety profile {resourceName}.");
                rvas.Add(rva);
            }
            result[profile.ExeSha256] = rvas;
        }
        return result;
    }
}
