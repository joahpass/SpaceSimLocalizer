using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length == 0)
{
    Console.Error.WriteLine(
        "Usage: probe <game-dir> | prepare <source.sim> <output.sim> | submit <metadata.json> <game-dir>");
    return 1;
}

try
{
    return args[0].ToLowerInvariant() switch
    {
        "probe" => Probe(Path.GetFullPath(args[1])),
        "prepare" => Prepare(Path.GetFullPath(args[1]), Path.GetFullPath(args[2])),
        "submit" => Submit(Path.GetFullPath(args[1]), Path.GetFullPath(args[2])),
        _ => throw new ArgumentException($"Unknown command: {args[0]}")
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    return 1;
}

static int Prepare(string source, string output)
{
    var root = JsonNode.Parse(File.ReadAllText(source, Encoding.UTF8))?.AsObject()
               ?? throw new InvalidDataException("Source simulation is not a JSON object.");
    root["bodies"] = new JsonArray();
    root["materials"] = new JsonArray();
    root["user_assets"] = new JsonArray();
    root["camera_path"] = new JsonArray();
    root["total_particle_count"] = 0;
    root["min_particle_count"] = 0;
    if (root["simulation_settings"] is JsonObject settings)
    {
        settings["scripts"] = new JsonArray();
        settings["duration"] = 0;
    }
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    File.WriteAllText(output, root.ToJsonString(new JsonSerializerOptions
    {
        WriteIndented = false
    }), new UTF8Encoding(false));
    Console.WriteLine($"Prepared empty simulation: {output}");
    return 0;
}

static int Probe(string gameDirectory)
{
    using var steam = SteamSession.Open(gameDirectory, 4055380);
    Console.WriteLine("Steam API initialized; ISteamUGC v021 is available.");
    return 0;
}

static int Submit(string metadataPath, string gameDirectory)
{
    var metadataDirectory = Path.GetDirectoryName(metadataPath)!;
    using var document = JsonDocument.Parse(File.ReadAllText(metadataPath, Encoding.UTF8));
    var root = document.RootElement;
    var appId = uint.Parse(root.GetProperty("steam_app_id").GetString()!);
    var title = root.GetProperty("title").GetString()
                ?? throw new InvalidDataException("Workshop title is missing.");
    var primary = Resolve(metadataDirectory,
        root.GetProperty("description_primary").GetString()!);
    var secondary = Resolve(metadataDirectory,
        root.GetProperty("description_secondary").GetString()!);
    var description = File.ReadAllText(primary, Encoding.UTF8).Trim()
                      + Environment.NewLine + Environment.NewLine
                      + File.ReadAllText(secondary, Encoding.UTF8).Trim();
    var preview = Resolve(metadataDirectory, root.GetProperty("preview").GetString()!);
    var content = Path.Combine(metadataDirectory, "content");
    if (!Directory.Exists(content)
        || Directory.GetFiles(content, "*.sim", SearchOption.TopDirectoryOnly).Length != 1)
        throw new InvalidDataException("Workshop content must contain exactly one .sim file.");
    if (!File.Exists(preview))
        throw new FileNotFoundException("Workshop preview image was not found.", preview);
    if (Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories)
        .Any(path => Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)))
        throw new InvalidDataException("Executable files are forbidden in Workshop content.");

    var statePath = Path.Combine(metadataDirectory, "published-item.json");
    using var steam = SteamSession.Open(gameDirectory, appId);
    ulong publishedFileId;
    byte needsLegalAgreement;
    if (File.Exists(statePath))
    {
        using var stateDocument = JsonDocument.Parse(File.ReadAllText(statePath));
        publishedFileId = stateDocument.RootElement
            .GetProperty("published_file_id").GetUInt64();
        needsLegalAgreement = stateDocument.RootElement
            .TryGetProperty("needs_legal_agreement", out var legal)
            && legal.GetBoolean() ? (byte)1 : (byte)0;
        Console.WriteLine($"Resuming workshop item {publishedFileId}.");
    }
    else
    {
        var createCall = Native.SteamAPI_ISteamUGC_CreateItem(steam.Ugc, appId, 0);
        var created = steam.WaitFor<CreateItemResult>(createCall, 3403);
        if (created.Result != 1)
            throw new InvalidOperationException(
                $"CreateItem failed with EResult {created.Result}.");
        publishedFileId = created.PublishedFileId;
        needsLegalAgreement = created.NeedsLegalAgreement;
        File.WriteAllText(statePath, JsonSerializer.Serialize(new
        {
            published_file_id = publishedFileId,
            stage = "created",
            needs_legal_agreement = needsLegalAgreement != 0
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    var update = Native.SteamAPI_ISteamUGC_StartItemUpdate(
        steam.Ugc, appId, publishedFileId);
    Require(Native.SteamAPI_ISteamUGC_SetItemTitle(steam.Ugc, update, title), "title");
    Require(Native.SteamAPI_ISteamUGC_SetItemDescription(
        steam.Ugc, update, description), "description");
    Require(Native.SteamAPI_ISteamUGC_SetItemUpdateLanguage(
        steam.Ugc, update, "english"), "language");
    Require(Native.SteamAPI_ISteamUGC_SetItemVisibility(steam.Ugc, update, 0),
        "visibility");
    Require(Native.SteamAPI_ISteamUGC_SetItemContent(steam.Ugc, update, content),
        "content");
    Require(Native.SteamAPI_ISteamUGC_SetItemPreview(steam.Ugc, update, preview),
        "preview");

    var submitCall = Native.SteamAPI_ISteamUGC_SubmitItemUpdate(
        steam.Ugc, update, "SpaceSim Localizer v1.2.0 / 首次发布");
    var submitted = steam.WaitFor<SubmitItemUpdateResult>(submitCall, 3404);
    if (submitted.Result != 1)
        throw new InvalidOperationException(
            $"SubmitItemUpdate failed with EResult {submitted.Result}.");

    File.WriteAllText(statePath, JsonSerializer.Serialize(new
    {
        published_file_id = submitted.PublishedFileId,
        stage = "submitted",
        needs_legal_agreement = submitted.NeedsLegalAgreement != 0,
        url = $"https://steamcommunity.com/sharedfiles/filedetails/?id={submitted.PublishedFileId}"
    }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(
        $"PublishedFileId={submitted.PublishedFileId}; NeedsLegalAgreement={submitted.NeedsLegalAgreement != 0}");
    return 0;
}

static string Resolve(string baseDirectory, string path) =>
    Path.GetFullPath(Path.Combine(baseDirectory,
        path.Replace('/', Path.DirectorySeparatorChar)));

static void Require(bool success, string field)
{
    if (!success) throw new InvalidOperationException($"Steam rejected item {field}.");
}

sealed class SteamSession : IDisposable
{
    public IntPtr Ugc { get; }
    private readonly int _pipe;

    private SteamSession(IntPtr ugc)
    {
        Ugc = ugc;
        Native.SteamAPI_ManualDispatch_Init();
        _pipe = Native.SteamAPI_GetHSteamPipe();
    }

    public static SteamSession Open(string gameDirectory, uint appId)
    {
        var dll = Path.Combine(gameDirectory, "steam_api64.dll");
        if (!File.Exists(dll)) throw new FileNotFoundException("steam_api64.dll is missing.", dll);
        Environment.SetEnvironmentVariable("SteamAppId", appId.ToString());
        Environment.SetEnvironmentVariable("SteamGameId", appId.ToString());
        Native.Initialize(dll);
        if (!Native.SteamAPI_InitSafe())
            throw new InvalidOperationException(
                "Steam API initialization failed. Ensure Steam is signed in and SpaceSim is owned.");
        var ugc = Native.SteamAPI_SteamUGC_v021();
        if (ugc == IntPtr.Zero)
            throw new InvalidOperationException("ISteamUGC v021 is unavailable.");
        return new SteamSession(ugc);
    }

    public T WaitFor<T>(ulong call, int callbackId) where T : struct
    {
        var size = Marshal.SizeOf<T>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(3);
            while (DateTime.UtcNow < deadline)
            {
                Native.SteamAPI_ManualDispatch_RunFrame(_pipe);
                if (Native.SteamAPI_ManualDispatch_GetAPICallResult(
                        _pipe, call, buffer, size, callbackId, out var failed))
                {
                    if (failed != 0)
                        throw new InvalidOperationException("Steam API call completed as failed.");
                    return Marshal.PtrToStructure<T>(buffer);
                }
                Thread.Sleep(50);
            }
            throw new TimeoutException($"Steam callback {callbackId} timed out.");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose() => Native.SteamAPI_Shutdown();
}

[StructLayout(LayoutKind.Sequential)]
struct CreateItemResult
{
    public int Result;
    public ulong PublishedFileId;
    public byte NeedsLegalAgreement;
}

[StructLayout(LayoutKind.Sequential)]
struct SubmitItemUpdateResult
{
    public int Result;
    public byte NeedsLegalAgreement;
    public ulong PublishedFileId;
}

static class Native
{
    private static string? _dllPath;

    public static void Initialize(string dllPath)
    {
        _dllPath = dllPath;
        NativeLibrary.SetDllImportResolver(typeof(Native).Assembly,
            (_, _, _) => NativeLibrary.Load(_dllPath));
    }

    [DllImport("steam_api64.dll")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool SteamAPI_InitSafe();

    [DllImport("steam_api64.dll")]
    public static extern void SteamAPI_Shutdown();

    [DllImport("steam_api64.dll")]
    public static extern IntPtr SteamAPI_SteamUGC_v021();

    [DllImport("steam_api64.dll")]
    public static extern int SteamAPI_GetHSteamPipe();

    [DllImport("steam_api64.dll")]
    public static extern void SteamAPI_ManualDispatch_Init();

    [DllImport("steam_api64.dll")]
    public static extern void SteamAPI_ManualDispatch_RunFrame(int pipe);

    [DllImport("steam_api64.dll")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool SteamAPI_ManualDispatch_GetAPICallResult(
        int pipe, ulong call, IntPtr callback, int callbackSize,
        int expectedCallback, out byte failed);

    [DllImport("steam_api64.dll")]
    public static extern ulong SteamAPI_ISteamUGC_CreateItem(
        IntPtr self, uint consumerAppId, int fileType);

    [DllImport("steam_api64.dll")]
    public static extern ulong SteamAPI_ISteamUGC_StartItemUpdate(
        IntPtr self, uint consumerAppId, ulong publishedFileId);

    [DllImport("steam_api64.dll")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool SteamAPI_ISteamUGC_SetItemTitle(
        IntPtr self, ulong update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string title);

    [DllImport("steam_api64.dll")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool SteamAPI_ISteamUGC_SetItemDescription(
        IntPtr self, ulong update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string description);

    [DllImport("steam_api64.dll")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool SteamAPI_ISteamUGC_SetItemUpdateLanguage(
        IntPtr self, ulong update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string language);

    [DllImport("steam_api64.dll")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool SteamAPI_ISteamUGC_SetItemVisibility(
        IntPtr self, ulong update, int visibility);

    [DllImport("steam_api64.dll")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool SteamAPI_ISteamUGC_SetItemContent(
        IntPtr self, ulong update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string contentDirectory);

    [DllImport("steam_api64.dll")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool SteamAPI_ISteamUGC_SetItemPreview(
        IntPtr self, ulong update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string previewFile);

    [DllImport("steam_api64.dll")]
    public static extern ulong SteamAPI_ISteamUGC_SubmitItemUpdate(
        IntPtr self, ulong update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string changeNote);
}
