using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DeskCanvas.Core;

namespace DeskCanvas.Services;

/// <summary>
/// Lightweight .NET 10 backend for DeskCanvas's 8 built-in macOS native apps:
/// Notes (备忘录), Reminders (提醒事项), Calendar + CalDAV (日历), Clock (时钟),
/// Weather (天气), Maps (地图), Schedule (课程表), and Clipboard (剪贴板).
/// Shares exact storage files watched by the desktop macOS widgets.
/// </summary>
public sealed partial class NativeAppsService : IDisposable
{
    private const string LocalCalendarId = "local";
    private const string EncryptedPrefix = "aes:";
    private const string DpapiPrefix = "dpapi:";

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HttpMethod PropfindMethod = new("PROPFIND");
    private static readonly HttpMethod ReportMethod = new("REPORT");

    private static readonly byte[] AesKey = SHA256.HashData(
        Encoding.UTF8.GetBytes($"{Environment.MachineName}|{Environment.UserName}|DeskCanvas.CalDAV"));

    private readonly SemaphoreSlim _notesLock = new(1, 1);
    private readonly SemaphoreSlim _remindersLock = new(1, 1);
    private readonly SemaphoreSlim _calendarLock = new(1, 1);
    private readonly SemaphoreSlim _clockLock = new(1, 1);
    private readonly SemaphoreSlim _scheduleLock = new(1, 1);
    private readonly SemaphoreSlim _weatherLock = new(1, 1);
    private static readonly HttpClient WeatherHttp = new(DeskCanvas.Core.Services.ProxySettings.CreateHandler())
    {
        Timeout = TimeSpan.FromSeconds(10),
    };
    private bool _disposed;

    private static string NotesDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DeskCanvasNotes");
    private static string NotesTrashDir => Path.Combine(NotesDir, ".trash");
    private static string NotesMetaPath => Path.Combine(NotesDir, ".deskcanvas-notes-meta.json");
    private static string RemindersPath => Const.RemindersFile;
    private static string CalendarEventsPath => Path.Combine(Const.ActiveProfileFolder, "calendar_events.json");
    private static string CalDavAccountsPath => Path.Combine(Const.ActiveProfileFolder, "caldav_accounts.json");
    private static string ClockStatePath => Path.Combine(Const.ActiveProfileFolder, "clock_state.json");
    private static string TimetablePath
    {
        get
        {
            var inCurrent = Path.Combine(Const.CurrentFolder, "timetable.json");
            return File.Exists(inCurrent) ? inCurrent : Const.TimetableFile;
        }
    }
    private static string WeatherStatePath => Path.Combine(Const.ActiveProfileFolder, "weather_state.json");

    public bool CanHandle(string method)
    {
        if (string.IsNullOrWhiteSpace(method)) return false;
        return method.StartsWith("notes.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("reminders.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("calendar.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("clock.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("schedule.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("weather.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("clipboard.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("maps.", StringComparison.OrdinalIgnoreCase);
    }

    public Task<JsonNode?> HandleAsync(string method, JsonObject? @params, CancellationToken ct = default)
    {
        return method.Trim().ToLowerInvariant() switch
        {
            "notes.list" => NotesListAsync(ct),
            "notes.read" => NotesReadAsync(@params, ct),
            "notes.create" => NotesCreateAsync(@params, ct),
            "notes.save" => NotesSaveAsync(@params, ct),
            "notes.delete" => NotesDeleteAsync(@params, ct),
            "notes.restore" => NotesRestoreAsync(@params, ct),
            "notes.togglepin" => NotesTogglePinAsync(@params, ct),
            "notes.openfolder" => NotesOpenFolderAsync(ct),
            "notes.duplicate" => NotesDuplicateAsync(@params, ct),
            "notes.emptytrash" => NotesEmptyTrashAsync(ct),
            "notes.creategroup" => NotesCreateGroupAsync(@params, ct),
            "notes.renamegroup" => NotesRenameGroupAsync(@params, ct),
            "notes.deletegroup" => NotesDeleteGroupAsync(@params, ct),
            "notes.movetogroup" => NotesMoveToGroupAsync(@params, ct),

            "reminders.list" => RemindersListAsync(ct),
            "reminders.upsert" => RemindersUpsertAsync(@params, ct),
            "reminders.toggle" => RemindersToggleAsync(@params, ct),
            "reminders.delete" => RemindersDeleteAsync(@params, ct),
            "reminders.addlist" => RemindersAddListAsync(@params, ct),

            "calendar.listaccounts" => CalendarListAccountsAsync(ct),
            "calendar.getevents" => CalendarGetEventsAsync(@params, ct),
            "calendar.upsertevent" => CalendarUpsertEventAsync(@params, ct),
            "calendar.deleteevent" => CalendarDeleteEventAsync(@params, ct),
            "calendar.savecaldavaccount" => CalendarSaveCalDavAccountAsync(@params, ct),
            "calendar.deleteaccount" => CalendarDeleteAccountAsync(@params, ct),
            "calendar.syncnow" => CalendarSyncNowAsync(ct),

            "clock.getstate" => ClockGetStateAsync(ct),
            "clock.searchcity" => ClockSearchCityAsync(@params, ct),
            "clock.saveworldcities" => ClockSaveWorldCitiesAsync(@params, ct),
            "clock.savealarms" => ClockSaveAlarmsAsync(@params, ct),

            "schedule.get" => ScheduleGetAsync(ct),
            "schedule.save" => ScheduleSaveAsync(@params, ct),
            "schedule.getguide" => Task.FromResult<JsonNode?>(new JsonObject { ["prompt"] = TimetableAiPrompt }),

            "maps.getstate" => MapsGetStateAsync(ct),
            "maps.savestate" => MapsSaveStateAsync(@params, ct),
            "maps.search" => MapsSearchAsync(@params, ct),
            "maps.reverse" => MapsReverseAsync(@params, ct),
            "maps.route" => MapsRouteAsync(@params, ct),
            "maps.weather" => MapsWeatherBadgeAsync(@params, ct),
            "schedule.copyprompt" => ScheduleCopyPromptAsync(ct),
            "schedule.copyjson" => ScheduleCopyJsonAsync(ct),
            "schedule.validatejson" => ScheduleValidateJsonAsync(@params, ct),
            "schedule.pickjsonfile" => SchedulePickJsonFileAsync(ct),
            "schedule.exportjsonfile" => ScheduleExportJsonFileAsync(ct),

            "weather.getstate" => WeatherGetStateAsync(ct),
            "weather.fetch" => WeatherFetchAsync(@params, ct),
            "weather.searchcity" => WeatherSearchCityAsync(@params, ct),
            "weather.addcity" => WeatherAddCityAsync(@params, ct),
            "weather.removecity" => WeatherRemoveCityAsync(@params, ct),
            "weather.setunit" => WeatherSetUnitAsync(@params, ct),

            "clipboard.list" => ClipboardListAsync(ct),
            "clipboard.copy" => ClipboardCopyAsync(@params, ct),
            "clipboard.togglepin" => ClipboardTogglePinAsync(@params, ct),
            "clipboard.delete" => ClipboardDeleteAsync(@params, ct),
            "clipboard.clearunpinned" => ClipboardClearUnpinnedAsync(ct),
            "clipboard.addtext" => ClipboardAddTextAsync(@params, ct),

            _ => throw new NotSupportedException($"Unknown NativeAppsService method: {method}"),
        };
    }


    // =========================================================================
    // Shared Utilities
    // =========================================================================

    private static string? Str(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Bool(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static int Int(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    private static string SanitizeStem(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name) sb.Append(invalid.Contains(ch) ? '_' : ch);
        var s = sb.ToString().Trim().Trim('.');
        return string.IsNullOrEmpty(s) ? "新备忘录" : s[..Math.Min(s.Length, 48)];
    }

    private static async Task AtomicWriteTextAsync(string targetPath, string content, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tmp, content, new UTF8Encoding(false), ct).ConfigureAwait(false);
            File.Move(tmp, targetPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private static string EncryptSecret(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;
        if (OperatingSystem.IsWindows() && TryDpapiProtect(Encoding.UTF8.GetBytes(plain), out var protectedBytes))
            return DpapiPrefix + Convert.ToBase64String(protectedBytes);

        return EncryptSecretLegacyAes(plain);
    }

    private static string EncryptSecretLegacyAes(string plain)
    {
        using var aes = Aes.Create();
        aes.Key = AesKey;
        aes.GenerateIV();
        using var enc = aes.CreateEncryptor();
        var plainBytes = Encoding.UTF8.GetBytes(plain);
        var cipher = enc.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
        var combined = new byte[aes.IV.Length + cipher.Length];
        Buffer.BlockCopy(aes.IV, 0, combined, 0, aes.IV.Length);
        Buffer.BlockCopy(cipher, 0, combined, aes.IV.Length, cipher.Length);
        return EncryptedPrefix + Convert.ToBase64String(combined);
    }

    private static string DecryptSecret(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return string.Empty;
        if (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
        {
            if (OperatingSystem.IsWindows()
                && TryDpapiUnprotect(Convert.FromBase64String(stored[DpapiPrefix.Length..]), out var plainBytes))
                return Encoding.UTF8.GetString(plainBytes);
            return string.Empty;
        }
        if (!stored.StartsWith(EncryptedPrefix, StringComparison.Ordinal)) return stored;
        var combined = Convert.FromBase64String(stored[EncryptedPrefix.Length..]);
        using var aes = Aes.Create();
        aes.Key = AesKey;
        var iv = new byte[16];
        Buffer.BlockCopy(combined, 0, iv, 0, 16);
        aes.IV = iv;
        using var dec = aes.CreateDecryptor();
        var plain = dec.TransformFinalBlock(combined, 16, combined.Length - 16);
        return Encoding.UTF8.GetString(plain);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static bool TryDpapiProtect(byte[] plainBytes, out byte[] protectedBytes)
    {
        protectedBytes = [];
        var inHandle = GCHandle.Alloc(plainBytes, GCHandleType.Pinned);
        var outBlob = new DATA_BLOB();
        try
        {
            var inBlob = new DATA_BLOB { cbData = plainBytes.Length, pbData = inHandle.AddrOfPinnedObject() };
            const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
            if (!CryptProtectData(ref inBlob, "DeskCanvas.CalDAV", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                return false;
            protectedBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
            return true;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            inHandle.Free();
        }
    }

    private static bool TryDpapiUnprotect(byte[] protectedBytes, out byte[] plainBytes)
    {
        plainBytes = [];
        var inHandle = GCHandle.Alloc(protectedBytes, GCHandleType.Pinned);
        var outBlob = new DATA_BLOB();
        try
        {
            var inBlob = new DATA_BLOB { cbData = protectedBytes.Length, pbData = inHandle.AddrOfPinnedObject() };
            const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                return false;
            plainBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
            return true;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            inHandle.Free();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notesLock.Dispose();
        _remindersLock.Dispose();
        _calendarLock.Dispose();
        _clockLock.Dispose();
        _scheduleLock.Dispose();
        _weatherLock.Dispose();
        _mapsLock.Dispose();
        _clipboardLock.Dispose();
    }
}
