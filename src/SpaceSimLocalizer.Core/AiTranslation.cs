using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpaceSimLocalizer.Core;

public sealed class OpenAiCompatibleTranslator
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _model;

    public OpenAiCompatibleTranslator(HttpClient http, string baseUrl, string model, string apiKey)
    {
        _http = http;
        _endpoint = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), "chat/completions");
        _model = model;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
    }

    public async Task<IReadOnlyList<string>> TranslateDraftsAsync(
        IReadOnlyList<string> sources,
        string targetLanguage,
        IReadOnlyDictionary<string, string>? glossary = null,
        CancellationToken cancellationToken = default)
    {
        if (sources.Count == 0) return [];
        var protectedItems = sources.Select(ProtectTokens).ToArray();
        var inputMap = protectedItems
            .Select((item, index) => (Key: index.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Text))
            .ToDictionary(item => item.Key, item => item.Text, StringComparer.Ordinal);
        var glossaryText = glossary is null ? "{}" : JsonSerializer.Serialize(glossary);
        var body = new
        {
            model = _model,
            temperature = 0.1,
            thinking = new { type = "disabled" },
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = $"Translate SpaceSim user-interface and simulation text into {targetLanguage}. " +
                              "Use concise, natural terminology suitable for an astronomy/physics simulator. " +
                              "Preserve every printf/.NET placeholder, ## identifier, newline, unit symbol, file extension, and code fragment exactly. " +
                              "The user supplies a JSON object whose keys are numeric IDs. " +
                              "Return only a JSON object with exactly the same keys, mapping each key to its translated string. Do not merge or omit keys. " +
                              $"Glossary: {glossaryText}"
                },
                new { role = "user", content = JsonSerializer.Serialize(inputMap) }
            }
        };
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(_endpoint, content, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var text = document.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()
            ?? throw new InvalidDataException("Translation provider returned no content.");
        var result = ParseNumberedResult(StripCodeFence(text), sources.Count);
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = RestoreTokens(result[i], protectedItems[i].Tokens);
            TranslationValidator.ThrowIfInvalid([new TranslationEntry($"ai:{i}", sources[i], result[i])]);
        }
        return result;
    }

    public async Task<IReadOnlyList<string>> PolishDraftsAsync(
        IReadOnlyList<(string Source, string Current)> entries,
        string targetLanguage,
        IReadOnlyDictionary<string, string>? glossary = null,
        CancellationToken cancellationToken = default)
    {
        if (entries.Count == 0) return [];
        var protectedSources = entries.Select(entry => ProtectTokens(entry.Source)).ToArray();
        var protectedCurrents = entries.Select(entry => ProtectTokens(entry.Current)).ToArray();
        var input = entries.Select((_, index) => new
            {
                id = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                source = protectedSources[index].Text,
                current = protectedCurrents[index].Text
            }).ToArray();
        var glossaryText = glossary is null ? "{}" : JsonSerializer.Serialize(glossary);
        var body = new
        {
            model = _model,
            temperature = 0.15,
            thinking = new { type = "disabled" },
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content =
                        $"You are the Chinese localization editor for the astronomy simulator SpaceSim. " +
                        $"Polish the existing {targetLanguage} translations so they read like concise, professional game UI written by a human. " +
                        "Remove literal machine-translation phrasing, unnecessary subjects, bureaucratic wording and repeated explanations. " +
                        "Do not add information, change scientific meaning, translate identifiers, or invent terminology. " +
                        "Preserve protected tokens, units, line breaks and punctuation required by the UI. " +
                        "If the current translation is already natural, return it unchanged. " +
                        "Input is an array of objects with id/source/current. Return only a JSON object mapping every id to the polished string. " +
                        $"Required glossary: {glossaryText}"
                },
                new { role = "user", content = JsonSerializer.Serialize(input) }
            }
        };
        using var content = new StringContent(
            JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(_endpoint, content, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        var text = document.RootElement.GetProperty("choices")[0]
            .GetProperty("message").GetProperty("content").GetString()
            ?? throw new InvalidDataException("Translation provider returned no content.");
        var result = ParseNumberedResult(StripCodeFence(text), entries.Count);
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = RestoreTokens(result[index], protectedCurrents[index].Tokens);
            TranslationValidator.ThrowIfInvalid(
                [new TranslationEntry($"polish:{index}", entries[index].Source, result[index])]);
        }
        return result;
    }

    public async Task<IReadOnlyList<string>> ReviewPolishDraftsAsync(
        IReadOnlyList<(string Source, string Current, string Proposal)> entries,
        string targetLanguage,
        IReadOnlyDictionary<string, string>? glossary = null,
        CancellationToken cancellationToken = default)
    {
        if (entries.Count == 0) return [];
        var protectedSources = entries.Select(entry => ProtectTokens(entry.Source)).ToArray();
        var protectedCurrents = entries.Select(entry => ProtectTokens(entry.Current)).ToArray();
        var protectedProposals = entries.Select(entry => ProtectTokens(entry.Proposal)).ToArray();
        var input = entries.Select((_, index) => new
        {
            id = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            source = protectedSources[index].Text,
            current = protectedCurrents[index].Text,
            proposal = protectedProposals[index].Text
        }).ToArray();
        var glossaryText = glossary is null ? "{}" : JsonSerializer.Serialize(glossary);
        var body = new
        {
            model = _model,
            temperature = 0.0,
            thinking = new { type = "disabled" },
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content =
                        $"Act as the final {targetLanguage} localization reviewer for SpaceSim. " +
                        "For each item compare the English source, current translation, and proposed polish. " +
                        "Return the most accurate, concise and natural game text. Keep the current translation when the proposal is not a clear improvement. " +
                        "Reject added spaces, lost scientific details, invented facts, inconsistent terminology, and unnecessary rewriting. " +
                        "You may repair a proposal when the correction is unambiguous. Preserve every protected token, unit, newline and UI identifier exactly. " +
                        "Return only a JSON object mapping every id to the final reviewed translation. " +
                        $"Required glossary: {glossaryText}"
                },
                new { role = "user", content = JsonSerializer.Serialize(input) }
            }
        };
        using var content = new StringContent(
            JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(_endpoint, content, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        var text = document.RootElement.GetProperty("choices")[0]
            .GetProperty("message").GetProperty("content").GetString()
            ?? throw new InvalidDataException("Translation reviewer returned no content.");
        var result = ParseNumberedResult(StripCodeFence(text), entries.Count);
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = RestoreTokens(result[index], protectedCurrents[index].Tokens);
            TranslationValidator.ThrowIfInvalid(
                [new TranslationEntry($"review:{index}", entries[index].Source, result[index])]);
        }
        return result;
    }

    public async Task<string> AnalyzeJsonAsync(
        string instruction,
        string evidenceJson,
        CancellationToken cancellationToken = default)
    {
        var body = new
        {
            model = _model,
            temperature = 0.0,
            thinking = new { type = "disabled" },
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content =
                        "You are a conservative Windows x64 reverse-engineering reviewer. " +
                        "Never invent addresses, instructions, data flow, or safety conclusions. " +
                        "Return a compact valid JSON object only."
                },
                new
                {
                    role = "user",
                    content = instruction + "\n\nEvidence JSON:\n" + evidenceJson
                }
            }
        };
        using var content = new StringContent(
            JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(_endpoint, content, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.GetProperty("choices")[0]
                   .GetProperty("message").GetProperty("content").GetString()
               ?? throw new InvalidDataException("Analysis provider returned no content.");
    }

    private static string[] ParseNumberedResult(string json, int expectedCount)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            var array = root.EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
            if (array.Length != expectedCount)
                throw new InvalidDataException("Translation provider returned a different number of items.");
            return array;
        }
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("translations", out var wrapped)
            && wrapped.ValueKind == JsonValueKind.Object)
            root = wrapped;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Translation provider did not return a JSON object.");

        var result = new string[expectedCount];
        for (var i = 0; i < expectedCount; i++)
        {
            var key = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"Translation provider omitted key {key}.");
            result[i] = value.GetString() ?? "";
        }
        return result;
    }

    private static ProtectedText ProtectTokens(string source)
    {
        var tokens = new List<string>();
        var protectedText = ProtectedTokenRegex.Replace(source, match =>
        {
            var marker = $"<L10N_TOKEN_{tokens.Count}>";
            tokens.Add(match.Value);
            return marker;
        });
        return new ProtectedText(protectedText, tokens);
    }

    private static string RestoreTokens(string translated, IReadOnlyList<string> tokens)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            var marker = $"<L10N_TOKEN_{i}>";
            if (!translated.Contains(marker, StringComparison.Ordinal))
                throw new InvalidDataException($"Translation provider changed protected token {marker}.");
            translated = translated.Replace(marker, tokens[i], StringComparison.Ordinal);
        }
        return translated;
    }

    private static string StripCodeFence(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal)) return trimmed;
        var firstNewline = trimmed.IndexOf('\n');
        var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return firstNewline >= 0 && lastFence > firstNewline
            ? trimmed[(firstNewline + 1)..lastFence].Trim()
            : trimmed;
    }

    private sealed record ProtectedText(string Text, IReadOnlyList<string> Tokens);

    private static readonly Regex ProtectedTokenRegex = new(
        @"##[A-Za-z0-9_.:-]+|\{(?:[^{}]|\{\{|\}\})*\}|%(?:\d+\$)?[-+ #0]*(?:\d+|\*)?(?:\.(?:\d+|\*))?[hlLjzt]*[diuoxXfFeEgGaAcspn%]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
}

public static class WindowsCredentialStore
{
    public static void Save(string target, string secret)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocCoTaskMem(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new NativeCredential
            {
                Type = 1,
                TargetName = target,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = 2,
                UserName = Environment.UserName
            };
            if (!CredWrite(ref credential, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
        }
    }

    public static string? Read(string target)
    {
        if (!CredRead(target, 1, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 1168) return null;
            throw new System.ComponentModel.Win32Exception(error);
        }
        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            return Marshal.PtrToStringUni(credential.CredentialBlob, checked((int)credential.CredentialBlobSize / 2));
        }
        finally
        {
            CredFree(pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite([In] ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr credential);
}
