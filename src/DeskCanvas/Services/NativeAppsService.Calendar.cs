using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DeskCanvas.Core;

namespace DeskCanvas.Services;

public sealed partial class NativeAppsService
{
    // =========================================================================
    // 3. CALENDAR + LIGHTWEIGHT CALDAV (calendar.*)
    // =========================================================================

    private static List<JsonObject> ReadCalendarEvents()
    {
        var list = new List<JsonObject>();
        if (!File.Exists(CalendarEventsPath)) return list;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(CalendarEventsPath, Encoding.UTF8));
            var arr = root as JsonArray ?? (root as JsonObject)?["events"] as JsonArray;
            if (arr == null) return list;
            foreach (var item in arr.OfType<JsonObject>())
                list.Add((JsonObject)item.DeepClone());
        }
        catch { }
        return list;
    }

    private static Task WriteCalendarEventsAsync(List<JsonObject> events, CancellationToken ct)
    {
        var arr = new JsonArray();
        foreach (var e in events) arr.Add(e.DeepClone());
        var root = new JsonObject { ["events"] = arr };
        return AtomicWriteTextAsync(CalendarEventsPath, root.ToJsonString(WriteJsonOptions), ct);
    }

    private static List<JsonObject> ReadCalDavAccountsRaw()
    {
        var list = new List<JsonObject>();
        if (!File.Exists(CalDavAccountsPath)) return list;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(CalDavAccountsPath, Encoding.UTF8)) as JsonObject;
            if (root?["accounts"] is JsonArray arr)
            {
                foreach (var a in arr.OfType<JsonObject>())
                    list.Add((JsonObject)a.DeepClone());
            }
        }
        catch { }
        return list;
    }

    private static Task WriteCalDavAccountsRawAsync(List<JsonObject> accounts, CancellationToken ct)
    {
        var arr = new JsonArray();
        foreach (var a in accounts) arr.Add(a.DeepClone());
        var root = new JsonObject { ["accounts"] = arr };
        return AtomicWriteTextAsync(CalDavAccountsPath, root.ToJsonString(WriteJsonOptions), ct);
    }

    private static JsonObject ToPublicAccountDto(JsonObject raw)
    {
        var copy = (JsonObject)raw.DeepClone();
        copy.Remove("encryptedPassword");
        return copy;
    }

    private static JsonObject BuildLocalAccountDto() => new()
    {
        ["id"] = LocalCalendarId,
        ["provider"] = "local",
        ["displayName"] = "本地日历",
        ["serverUrl"] = string.Empty,
        ["username"] = string.Empty,
        ["lastSyncUtc"] = null,
        ["lastError"] = null,
        ["calendars"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = LocalCalendarId,
                ["accountId"] = LocalCalendarId,
                ["name"] = "本地日历",
                ["color"] = "#007AFF",
                ["href"] = string.Empty,
                ["readOnly"] = false,
                ["enabled"] = true,
            },
        },
    };

    private async Task<JsonNode?> CalendarListAccountsAsync(CancellationToken ct)
    {
        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var arr = new JsonArray { BuildLocalAccountDto() };
            foreach (var raw in ReadCalDavAccountsRaw())
                arr.Add(ToPublicAccountDto(raw));
            return new JsonObject { ["accounts"] = arr };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarGetEventsAsync(JsonObject? @params, CancellationToken ct)
    {
        var startStr = Str(@params, "start");
        var endStr = Str(@params, "end");
        var startDate = DateTime.TryParse(startStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var s)
            ? s.Date : DateTime.Today.AddDays(-35);
        var endDate = DateTime.TryParse(endStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var e)
            ? e.Date.AddDays(1).AddSeconds(-1) : DateTime.Today.AddDays(45);

        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Reflect live write permission from the account registry so events synced by older
            // builds (cached as readOnly=true) become editable as soon as the calendar is writable.
            var calReadOnly = new Dictionary<string, bool>(StringComparer.Ordinal);
            calReadOnly[LocalCalendarId] = false;
            foreach (var acct in ReadCalDavAccountsRaw())
            {
                var acctProvider = (Str(acct, "provider") ?? string.Empty).Trim();
                if (acct["calendars"] is not JsonArray acctCals) continue;
                foreach (var cal in acctCals.OfType<JsonObject>())
                {
                    var cid = Str(cal, "id");
                    if (string.IsNullOrEmpty(cid)) continue;
                    var isIcs = acctProvider.Equals("ICS", StringComparison.OrdinalIgnoreCase);
                    calReadOnly[cid] = isIcs || Bool(cal, "readOnly");
                }
            }

            var all = ReadCalendarEvents();
            var arr = new JsonArray();
            foreach (var ev in all)
            {
                if (!DateTime.TryParse(Str(ev, "start"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var evStart))
                    continue;
                var evEnd = DateTime.TryParse(Str(ev, "end"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedEnd)
                    ? parsedEnd : evStart.AddHours(1);
                if (evEnd < startDate || evStart > endDate) continue;
                var copy = (JsonObject)ev.DeepClone();
                var calId = Str(copy, "calendarId") ?? string.Empty;
                if (calReadOnly.TryGetValue(calId, out var readOnly))
                    copy["readOnly"] = readOnly;
                arr.Add(copy);
            }
            return new JsonObject { ["events"] = arr };
        }
        finally { _calendarLock.Release(); }
    }

    private static (JsonObject? Account, JsonObject? Calendar) FindRemoteCalendar(
        List<JsonObject> accounts, string? calendarId)
    {
        if (string.IsNullOrWhiteSpace(calendarId)) return (null, null);
        foreach (var acct in accounts)
        {
            if (acct["calendars"] is not JsonArray cals) continue;
            foreach (var cal in cals.OfType<JsonObject>())
            {
                if (string.Equals(Str(cal, "id"), calendarId, StringComparison.Ordinal))
                    return (acct, cal);
            }
        }
        return (null, null);
    }

    private static string EscapeIcsText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value
            .Replace("\\", "\\\\")
            .Replace("\r\n", "\\n")
            .Replace("\n", "\\n")
            .Replace("\r", "\\n")
            .Replace(";", "\\;")
            .Replace(",", "\\,");
    }

    private static string FormatIcsUtc(DateTime local)
        => local.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static bool TryParseEventLocalTime(string? raw, bool allDay, out DateTime value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = raw.Trim();
        if (allDay)
        {
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d))
            {
                value = d.Date;
                return true;
            }
            return false;
        }
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
        {
            value = dt;
            return true;
        }
        return false;
    }

    private static string BuildIcsEvent(
        string uid, string title, DateTime start, DateTime end, bool allDay, string? location, string? notes)
    {
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//DeskCanvas//Calendar//ZH\r\n");
        sb.Append("CALSCALE:GREGORIAN\r\n");
        sb.Append("BEGIN:VEVENT\r\n");
        sb.Append("UID:").Append(EscapeIcsText(uid)).Append("\r\n");
        sb.Append("DTSTAMP:").Append(FormatIcsUtc(DateTime.Now)).Append("\r\n");
        if (allDay)
        {
            var endExclusive = end.Date <= start.Date ? start.Date.AddDays(1) : end.Date;
            sb.Append("DTSTART;VALUE=DATE:").Append(start.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("DTEND;VALUE=DATE:").Append(endExclusive.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append("\r\n");
        }
        else
        {
            sb.Append("DTSTART:").Append(FormatIcsUtc(start)).Append("\r\n");
            sb.Append("DTEND:").Append(FormatIcsUtc(end)).Append("\r\n");
        }
        sb.Append("SUMMARY:").Append(EscapeIcsText(string.IsNullOrWhiteSpace(title) ? "新日程" : title.Trim())).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(location))
            sb.Append("LOCATION:").Append(EscapeIcsText(location.Trim())).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(notes))
            sb.Append("DESCRIPTION:").Append(EscapeIcsText(notes.Trim())).Append("\r\n");
        sb.Append("END:VEVENT\r\n");
        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }

    private static async Task<(string? ETag, string Href)> CalDavPutEventAsync(
        JsonObject account, string href, string icsBody, CancellationToken ct)
    {
        var username = Str(account, "username") ?? string.Empty;
        var password = DecryptSecret(Str(account, "encryptedPassword") ?? string.Empty);
        var authHeader = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        using var handler = DeskCanvas.Core.Services.ProxySettings.CreateHandler();
        handler.AllowAutoRedirect = false;
        handler.AutomaticDecompression = System.Net.DecompressionMethods.All;
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        var uri = new Uri(href);
        using var req = new HttpRequestMessage(HttpMethod.Put, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", authHeader);
        req.Headers.TryAddWithoutValidation("Accept", "application/xml, text/xml;q=0.9, */*;q=0.5");
        req.Headers.UserAgent.ParseAdd($"DeskCanvas/{typeof(App).Assembly.GetName().Version?.ToString(3) ?? "5.0.0"}");
        req.Content = new StringContent(icsBody, Encoding.UTF8, "text/calendar");
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        ThrowIfWebDavError(resp);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"云端保存日程失败 (HTTP {(int)resp.StatusCode})。");
        var etag = resp.Headers.ETag?.Tag?.Trim('"');
        return (etag, uri.ToString());
    }

    private static async Task CalDavDeleteEventAsync(JsonObject account, string href, CancellationToken ct)
    {
        var username = Str(account, "username") ?? string.Empty;
        var password = DecryptSecret(Str(account, "encryptedPassword") ?? string.Empty);
        var authHeader = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        using var handler = DeskCanvas.Core.Services.ProxySettings.CreateHandler();
        handler.AllowAutoRedirect = false;
        handler.AutomaticDecompression = System.Net.DecompressionMethods.All;
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using var req = new HttpRequestMessage(HttpMethod.Delete, new Uri(href));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", authHeader);
        req.Headers.UserAgent.ParseAdd($"DeskCanvas/{typeof(App).Assembly.GetName().Version?.ToString(3) ?? "5.0.0"}");
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode == 404) return; // already gone on the server
        ThrowIfWebDavError(resp);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"云端删除日程失败 (HTTP {(int)resp.StatusCode})。");
    }

    private async Task<JsonNode?> CalendarUpsertEventAsync(JsonObject? @params, CancellationToken ct)
    {
        var ev = @params?["event"] as JsonObject ?? @params;
        if (ev == null) throw new ArgumentException("event is required.");

        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var events = ReadCalendarEvents();
            var id = Str(ev, "id");
            if (string.IsNullOrWhiteSpace(id)) id = $"evt-{Guid.NewGuid():N}"[..16];

            var calendarId = (Str(ev, "calendarId") ?? LocalCalendarId).Trim();
            if (string.IsNullOrEmpty(calendarId)) calendarId = LocalCalendarId;
            var allDay = Bool(ev, "isAllDay");
            var accentHex = Str(ev, "accentHex") ?? "#007AFF";

            // ── Remote CalDAV / iCloud calendar write ─────────────────────────
            if (!string.Equals(calendarId, LocalCalendarId, StringComparison.OrdinalIgnoreCase))
            {
                var accounts = ReadCalDavAccountsRaw();
                var (acct, cal) = FindRemoteCalendar(accounts, calendarId);
                if (acct == null || cal == null)
                    throw new InvalidOperationException("目标日历或账户不存在，请刷新账户列表后重试。");

                var provider = (Str(acct, "provider") ?? string.Empty).Trim();
                if (provider.Equals("ICS", StringComparison.OrdinalIgnoreCase) || Bool(cal, "readOnly"))
                    throw new InvalidOperationException("该日历为只读（ICS 订阅/共享只读日历），无法写入日程。请选择可写的 CalDAV / iCloud 日历或本地日历。");

                var calHref = Str(cal, "href") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(calHref))
                    throw new InvalidOperationException("该日历缺少 CalDAV 地址，无法写入日程。请重新同步账户。");

                var existing = events.FirstOrDefault(x =>
                    string.Equals(Str(x, "id"), id, StringComparison.Ordinal)
                    || (string.Equals(Str(x, "calendarId"), calendarId, StringComparison.Ordinal)
                        && !string.IsNullOrEmpty(Str(x, "uid"))
                        && string.Equals(Str(x, "uid"), Str(ev, "uid"), StringComparison.Ordinal)));

                var uid = Str(ev, "uid");
                if (string.IsNullOrWhiteSpace(uid)) uid = existing != null ? Str(existing, "uid") : null;
                if (string.IsNullOrWhiteSpace(uid)) uid = Guid.NewGuid().ToString("N")[..12];

                var href = existing != null ? Str(existing, "href") : null;
                if (string.IsNullOrWhiteSpace(href)) href = Str(ev, "href");
                if (string.IsNullOrWhiteSpace(href))
                {
                    var baseHref = calHref.TrimEnd('/');
                    href = $"{baseHref}/{Uri.EscapeDataString(uid)}.ics";
                }

                var title = (Str(ev, "title") ?? "新日程").Trim();
                if (string.IsNullOrWhiteSpace(title)) title = "新日程";
                var startRaw = Str(ev, "start");
                var endRaw = Str(ev, "end");
                if (!TryParseEventLocalTime(startRaw, allDay, out var startDt))
                    throw new InvalidOperationException("日程开始时间格式无效。");
                if (!TryParseEventLocalTime(endRaw, allDay, out var endDt))
                    endDt = allDay ? startDt.AddDays(1) : startDt.AddHours(1);
                if (endDt <= startDt)
                    endDt = allDay ? startDt.AddDays(1) : startDt.AddHours(1);

                var icsBody = BuildIcsEvent(uid, title, startDt, endDt, allDay, Str(ev, "location"), Str(ev, "notes"));
                var (etag, savedHref) = await CalDavPutEventAsync(acct, href, icsBody, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(etag) && existing != null) etag = Str(existing, "etag");
                if (string.IsNullOrWhiteSpace(etag)) etag = Str(ev, "etag");

                var calName = Str(cal, "name") ?? "CalDAV";
                var calColor = Str(cal, "color") ?? "#007AFF";
                var remoteId = existing != null && !string.IsNullOrWhiteSpace(Str(existing, "id"))
                    ? Str(existing, "id")!
                    : $"{calendarId}:{uid}";

                var normalizedRemote = new JsonObject
                {
                    ["id"] = remoteId,
                    ["calendarId"] = calendarId,
                    ["accountId"] = Str(acct, "id") ?? string.Empty,
                    ["uid"] = uid,
                    ["href"] = savedHref,
                    ["etag"] = etag,
                    ["title"] = title,
                    ["start"] = allDay ? startDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : startDt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                    ["end"] = allDay ? (endDt.Date <= startDt.Date ? startDt.Date.AddDays(1) : endDt.Date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : endDt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                    ["isAllDay"] = allDay,
                    ["accentHex"] = calColor,
                    ["calendarName"] = calName,
                    ["location"] = Str(ev, "location"),
                    ["notes"] = Str(ev, "notes"),
                    ["isHoliday"] = false,
                    ["readOnly"] = false,
                };

                var ridx = events.FindIndex(x => string.Equals(Str(x, "id"), remoteId, StringComparison.Ordinal));
                if (ridx >= 0) events[ridx] = normalizedRemote;
                else events.Add(normalizedRemote);
                await WriteCalendarEventsAsync(events, ct).ConfigureAwait(false);
                return normalizedRemote.DeepClone();
            }

            // ── Local calendar write ──────────────────────────────────────────
            var normalized = new JsonObject
            {
                ["id"] = id,
                ["calendarId"] = LocalCalendarId,
                ["accountId"] = LocalCalendarId,
                ["uid"] = Str(ev, "uid") ?? id,
                ["title"] = (Str(ev, "title") ?? "新日程").Trim(),
                ["start"] = Str(ev, "start") ?? DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                ["end"] = Str(ev, "end") ?? DateTime.Now.AddHours(1).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                ["isAllDay"] = allDay,
                ["accentHex"] = accentHex,
                ["calendarName"] = Str(ev, "calendarName") ?? "本地日历",
                ["location"] = Str(ev, "location"),
                ["notes"] = Str(ev, "notes"),
                ["isHoliday"] = false,
                ["readOnly"] = false,
            };

            var idx = events.FindIndex(x => string.Equals(Str(x, "id"), id, StringComparison.Ordinal));
            if (idx >= 0) events[idx] = normalized;
            else events.Add(normalized);

            await WriteCalendarEventsAsync(events, ct).ConfigureAwait(false);
            return normalized.DeepClone();
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarDeleteEventAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = Str(@params, "id");
        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var events = ReadCalendarEvents();
            var existing = events.FirstOrDefault(x => string.Equals(Str(x, "id"), id, StringComparison.Ordinal));

            // Remote event: delete on the CalDAV server first; only drop the local cache on success.
            if (existing != null)
            {
                var calId = Str(existing, "calendarId") ?? string.Empty;
                var href = Str(existing, "href");
                if (!string.Equals(calId, LocalCalendarId, StringComparison.OrdinalIgnoreCase))
                {
                    var accounts = ReadCalDavAccountsRaw();
                    var found = FindRemoteCalendar(accounts, calId);
                    var acct = accounts.FirstOrDefault(a => string.Equals(Str(a, "id"), Str(existing, "accountId"), StringComparison.Ordinal)) ?? found.Account;
                    var cal = found.Calendar;
                    var provider = (Str(acct ?? new JsonObject(), "provider") ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(href) && cal != null)
                    {
                        // Older cache entries may lack the item href: derive it from the calendar href + UID.
                        var calHref = Str(cal, "href");
                        var uid = Str(existing, "uid");
                        if (!string.IsNullOrWhiteSpace(calHref) && !string.IsNullOrWhiteSpace(uid))
                            href = $"{calHref.TrimEnd('/')}/{Uri.EscapeDataString(uid)}.ics";
                    }
                    if (acct != null && !string.IsNullOrWhiteSpace(href)
                        && !provider.Equals("ICS", StringComparison.OrdinalIgnoreCase) && !Bool(cal ?? new JsonObject(), "readOnly"))
                    {
                        await CalDavDeleteEventAsync(acct, href, ct).ConfigureAwait(false);
                    }
                }
            }

            events.RemoveAll(x => string.Equals(Str(x, "id"), id, StringComparison.Ordinal));
            await WriteCalendarEventsAsync(events, ct).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarSaveCalDavAccountAsync(JsonObject? @params, CancellationToken ct)
    {
        var editId = (Str(@params, "id") ?? string.Empty).Trim();
        var provider = (Str(@params, "provider") ?? "Custom").Trim();
        var displayName = (Str(@params, "displayName") ?? provider).Trim();
        var serverUrl = (Str(@params, "serverUrl") ?? string.Empty).Trim();
        var username = (Str(@params, "username") ?? string.Empty).Trim();
        var password = Str(@params, "password") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(serverUrl))
            throw new ArgumentException("服务器 URL 不能为空。");

        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var accounts = ReadCalDavAccountsRaw();
            JsonObject? existing = !string.IsNullOrEmpty(editId)
                ? accounts.FirstOrDefault(a => string.Equals(Str(a, "id"), editId, StringComparison.Ordinal))
                : null;

            JsonObject rawAccount;
            if (existing != null)
            {
                existing["provider"] = provider;
                existing["displayName"] = string.IsNullOrEmpty(displayName) ? provider : displayName;
                existing["serverUrl"] = serverUrl;
                existing["username"] = username;
                if (!string.IsNullOrEmpty(password))
                {
                    existing["encryptedPassword"] = EncryptSecret(password);
                }
                existing["lastError"] = null;
                rawAccount = existing;
            }
            else
            {
                var acctId = $"caldav-{Guid.NewGuid():N}"[..14];
                rawAccount = new JsonObject
                {
                    ["id"] = acctId,
                    ["provider"] = provider,
                    ["displayName"] = string.IsNullOrEmpty(displayName) ? provider : displayName,
                    ["serverUrl"] = serverUrl,
                    ["username"] = username,
                    ["encryptedPassword"] = EncryptSecret(password),
                    ["lastSyncUtc"] = null,
                    ["lastError"] = null,
                    ["calendars"] = new JsonArray(),
                };
                accounts.Add(rawAccount);
            }

            await SyncSingleAccountInternalAsync(rawAccount, ct).ConfigureAwait(false);
            await WriteCalDavAccountsRawAsync(accounts, ct).ConfigureAwait(false);
            return ToPublicAccountDto(rawAccount);
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarDeleteAccountAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = Str(@params, "id");
        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var accounts = ReadCalDavAccountsRaw();
            var removed = accounts.FirstOrDefault(a => string.Equals(Str(a, "id"), id, StringComparison.Ordinal));
            var calIds = new HashSet<string>(StringComparer.Ordinal);
            if (removed?["calendars"] is JsonArray cals)
            {
                foreach (var c in cals.OfType<JsonObject>())
                {
                    var cid = Str(c, "id");
                    if (!string.IsNullOrEmpty(cid)) calIds.Add(cid);
                }
            }
            accounts.RemoveAll(a => string.Equals(Str(a, "id"), id, StringComparison.Ordinal));
            await WriteCalDavAccountsRawAsync(accounts, ct).ConfigureAwait(false);

            if (calIds.Count > 0)
            {
                var events = ReadCalendarEvents();
                events.RemoveAll(e => calIds.Contains(Str(e, "calendarId") ?? string.Empty));
                await WriteCalendarEventsAsync(events, ct).ConfigureAwait(false);
            }
            return new JsonObject { ["ok"] = true };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarSyncNowAsync(CancellationToken ct)
    {
        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var accounts = ReadCalDavAccountsRaw();
            if (accounts.Count == 0)
            {
                return new JsonObject
                {
                    ["ok"] = true,
                    ["syncedAccounts"] = 0,
                    ["updatedEvents"] = 0,
                    ["message"] = "尚未配置 CalDAV 账户，当前仅显示本地日历。",
                };
            }

            int synced = 0, updated = 0;
            var errors = new List<string>();
            foreach (var acct in accounts)
            {
                var (ok, count, err) = await SyncSingleAccountInternalAsync(acct, ct).ConfigureAwait(false);
                if (ok) { synced++; updated += count; }
                else if (!string.IsNullOrEmpty(err)) errors.Add(err);
            }
            await WriteCalDavAccountsRawAsync(accounts, ct).ConfigureAwait(false);

            var msg = errors.Count == 0
                ? $"已同步 {synced} 个账户，更新 {updated} 条日程"
                : $"同步完成（{synced}/{accounts.Count} 成功）：{errors[0]}";
            return new JsonObject
            {
                ["ok"] = errors.Count == 0,
                ["syncedAccounts"] = synced,
                ["updatedEvents"] = updated,
                ["message"] = msg,
            };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<(bool Ok, int EventCount, string? Error)> SyncSingleAccountInternalAsync(JsonObject acct, CancellationToken ct)
    {
        var acctId = Str(acct, "id") ?? "caldav";
        var provider = (Str(acct, "provider") ?? "CalDAV").Trim();
        var displayName = (Str(acct, "displayName") ?? provider).Trim();
        var baseUrl = (Str(acct, "serverUrl") ?? string.Empty).Trim();
        if (baseUrl.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
            baseUrl = "https://" + baseUrl["webcal://".Length..];
        var username = Str(acct, "username") ?? string.Empty;
        var password = DecryptSecret(Str(acct, "encryptedPassword") ?? string.Empty);

        try
        {
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
                throw new InvalidOperationException("服务器地址格式无效，请以 https:// 开头。");

            // Use DeskCanvas proxy settings (Auto/System/Custom/Direct — critical for iCloud, Google, Fastmail, etc.)
            using var handler = DeskCanvas.Core.Services.ProxySettings.CreateHandler();
            handler.AllowAutoRedirect = false;
            handler.AutomaticDecompression = System.Net.DecompressionMethods.All;
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            var authHeader = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));

            // Direct ICS / webcal subscription mode
            var isIcs = provider.Equals("ICS", StringComparison.OrdinalIgnoreCase)
                || baseUrl.EndsWith(".ics", StringComparison.OrdinalIgnoreCase)
                || baseUrl.Contains(".ics?", StringComparison.OrdinalIgnoreCase);
            if (isIcs)
            {
                using var icsHandler = DeskCanvas.Core.Services.ProxySettings.CreateHandler();
                icsHandler.AllowAutoRedirect = true;
                icsHandler.AutomaticDecompression = System.Net.DecompressionMethods.All;
                using var icsHttp = new HttpClient(icsHandler) { Timeout = TimeSpan.FromSeconds(30) };
                using var req = new HttpRequestMessage(HttpMethod.Get, baseUri);
                req.Headers.UserAgent.ParseAdd($"DeskCanvas/{typeof(App).Assembly.GetName().Version?.ToString(3) ?? "5.0.0"}");
                if (!string.IsNullOrEmpty(username))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Basic", authHeader);
                using var resp = await icsHttp.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException($"订阅日历拉取失败 (HTTP {(int)resp.StatusCode})。");
                var icsText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var calId = $"{acctId}-ics";
                var calName = string.IsNullOrWhiteSpace(displayName) ? "订阅日历" : displayName;
                var calColor = "#34C759";
                acct["calendars"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = calId,
                        ["accountId"] = acctId,
                        ["name"] = calName,
                        ["color"] = calColor,
                        ["href"] = baseUrl,
                        ["readOnly"] = true,
                        ["enabled"] = true,
                    },
                };
                var syncedIcs = new List<JsonObject>();
                ParseIcsEvents(icsText, calId, calName, calColor, syncedIcs);
                var existingIcs = ReadCalendarEvents();
                existingIcs.RemoveAll(e => string.Equals(Str(e, "calendarId"), calId, StringComparison.Ordinal));
                existingIcs.AddRange(syncedIcs);
                await WriteCalendarEventsAsync(existingIcs, ct).ConfigureAwait(false);
                acct["lastSyncUtc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                acct["lastError"] = null;
                return (true, syncedIcs.Count, null);
            }

            // 1. Discover principal -> calendar-home-set -> calendars
            //    Support RFC 6764 /.well-known/caldav fallback AND direct calendar URLs.
            Uri? principalUri = null;
            var discoveryCandidates = new List<Uri> { baseUri };
            var wellKnownUri = new Uri(baseUri.GetLeftPart(UriPartial.Authority) + "/.well-known/caldav");
            if (!Uri.Equals(baseUri, wellKnownUri))
                discoveryCandidates.Add(wellKnownUri);

            foreach (var cand in discoveryCandidates)
            {
                try
                {
                    principalUri = await DiscoverHrefAsync(http, cand, authHeader,
                        "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:current-user-principal/></d:prop></d:propfind>",
                        "current-user-principal", ct).ConfigureAwait(false);
                    if (principalUri != null) break;
                }
                catch (HttpRequestException) { throw; }
                catch (InvalidOperationException ex) when (ex.Message.Contains("401")) { throw; }
                catch { /* try next candidate or treat baseUri as direct home/calendar URL */ }
            }
            principalUri ??= baseUri;

            Uri homeUri = principalUri;
            try
            {
                homeUri = await DiscoverHrefAsync(http, principalUri, authHeader,
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><c:calendar-home-set/></d:prop></d:propfind>",
                    "calendar-home-set", ct).ConfigureAwait(false) ?? principalUri;
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("401")) { throw; }
            catch { homeUri = baseUri; }

            var calendars = await DiscoverCalendarsAsync(http, homeUri, authHeader, acctId, ct).ConfigureAwait(false);
            if (calendars.Count == 0 && !Uri.Equals(homeUri, baseUri))
            {
                try { calendars = await DiscoverCalendarsAsync(http, baseUri, authHeader, acctId, ct).ConfigureAwait(false); }
                catch { }
            }
            var calArray = new JsonArray();
            foreach (var c in calendars) calArray.Add(c.DeepClone());
            acct["calendars"] = calArray;

            if (calendars.Count == 0)
                throw new InvalidOperationException("已连接服务器，但未发现日历列表，请确认 CalDAV 地址与权限是否正确。");

            // 2. REPORT calendar-query for each discovered calendar (with fallback if time-range is rejected
            //    or if server omits calendar-data and requires calendar-multiget).
            var syncedEvents = new List<JsonObject>();
            var startUtc = DateTime.UtcNow.AddDays(-60).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var endUtc = DateTime.UtcNow.AddDays(180).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var reportXmlWithRange =
                $"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                $"<c:calendar-query xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">" +
                $"<d:prop><d:getetag/><c:calendar-data/></d:prop>" +
                $"<c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VEVENT\">" +
                $"<c:time-range start=\"{startUtc}\" end=\"{endUtc}\"/>" +
                $"</c:comp-filter></c:comp-filter></c:filter></c:calendar-query>";
            const string reportXmlAllEvents =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<c:calendar-query xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">" +
                "<d:prop><d:getetag/><c:calendar-data/></d:prop>" +
                "<c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VEVENT\"/></c:comp-filter></c:filter></c:calendar-query>";

            var ownedCalIds = new HashSet<string>(StringComparer.Ordinal);
            var reportFailures = new List<string>();
            var acctIdForEvents = Str(acct, "id") ?? acctId;
            foreach (var cal in calendars)
            {
                var calId = Str(cal, "id") ?? acctId;
                var calName = Str(cal, "name") ?? "CalDAV";
                var calColor = Str(cal, "color") ?? "#007AFF";
                var href = Str(cal, "href") ?? string.Empty;
                ownedCalIds.Add(calId);
                if (string.IsNullOrWhiteSpace(href)) continue;

                var calUri = new Uri(href);
                var resp = await SendWebDavAsync(http, ReportMethod, calUri, authHeader, "1", reportXmlWithRange, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    resp.Dispose();
                    resp = await SendWebDavAsync(http, ReportMethod, calUri, authHeader, "1", reportXmlAllEvents, ct).ConfigureAwait(false);
                }

                using (resp)
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        reportFailures.Add($"{calName}(HTTP {(int)resp.StatusCode})");
                        continue;
                    }
                    var xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var before = syncedEvents.Count;
                    ParseCalDavReportEvents(xml, calId, calName, calColor, acctIdForEvents, calUri, syncedEvents);

                    // If server returned hrefs without inline calendar-data, fetch via calendar-multiget
                    if (syncedEvents.Count == before)
                    {
                        var itemHrefs = ExtractEventHrefsFromMultiStatus(xml, calUri);
                        if (itemHrefs.Count > 0)
                        {
                            var mgBody = BuildMultiGetXml(itemHrefs);
                            using var mgResp = await SendWebDavAsync(http, ReportMethod, calUri, authHeader, "1", mgBody, ct).ConfigureAwait(false);
                            if (mgResp.IsSuccessStatusCode)
                            {
                                var mgXml = await mgResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                                ParseCalDavReportEvents(mgXml, calId, calName, calColor, acctIdForEvents, calUri, syncedEvents);
                            }
                        }
                    }
                }
            }

            if (syncedEvents.Count == 0 && reportFailures.Count == calendars.Count && reportFailures.Count > 0)
                throw new InvalidOperationException($"读取日历日程失败：{string.Join("、", reportFailures)}");

            // 3. Merge into calendar_events.json preserving local events and other accounts
            var existing = ReadCalendarEvents();
            existing.RemoveAll(e => ownedCalIds.Contains(Str(e, "calendarId") ?? string.Empty));
            existing.AddRange(syncedEvents);
            await WriteCalendarEventsAsync(existing, ct).ConfigureAwait(false);

            acct["lastSyncUtc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            acct["lastError"] = null;
            return (true, syncedEvents.Count, null);
        }
        catch (Exception ex)
        {
            acct["lastError"] = ex.Message;
            return (false, 0, ex.Message);
        }
    }

    private static async Task<HttpResponseMessage> SendWebDavAsync(
        HttpClient http, HttpMethod method, Uri uri, string basicAuth, string depth, string xmlBody, CancellationToken ct)
    {
        var current = uri;
        for (int hop = 0; hop < 6; hop++)
        {
            using var req = new HttpRequestMessage(method, current);
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);
            req.Headers.TryAddWithoutValidation("Depth", depth);
            req.Headers.TryAddWithoutValidation("Accept", "application/xml, text/xml;q=0.9, */*;q=0.5");
            req.Headers.UserAgent.ParseAdd($"DeskCanvas/{typeof(App).Assembly.GetName().Version?.ToString(3) ?? "5.0.0"}");
            req.Content = new StringContent(xmlBody, Encoding.UTF8, "application/xml");

            var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            var code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location != null)
            {
                var next = resp.Headers.Location.IsAbsoluteUri
                    ? resp.Headers.Location
                    : new Uri(current, resp.Headers.Location);
                resp.Dispose();
                if (current.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidOperationException("Refused insecure HTTPS-to-HTTP redirect.");
                current = next;
                continue;
            }
            return resp;
        }
        throw new InvalidOperationException("Too many CalDAV redirects.");
    }

    private static void ThrowIfWebDavError(HttpResponseMessage resp)
    {
        var code = (int)resp.StatusCode;
        if (code == 401)
            throw new InvalidOperationException("认证失败 (401)：请检查用户名与应用专用密码（iCloud 需使用 Apple 账户生成的应用专用密码）。");
        if (code == 403)
            throw new InvalidOperationException("无权访问该日历服务器 (403)。");
        if (code == 404)
            throw new InvalidOperationException("服务器路径不存在 (404)，请核对 CalDAV 地址。");
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"CalDAV 服务器返回错误 (HTTP {code})。");
    }

    private static async Task<Uri?> DiscoverHrefAsync(
        HttpClient http, Uri uri, string auth, string body, string propLocalName, CancellationToken ct)
    {
        using var resp = await SendWebDavAsync(http, PropfindMethod, uri, auth, "0", body, ct).ConfigureAwait(false);
        ThrowIfWebDavError(resp);
        var resolvedBase = resp.RequestMessage?.RequestUri ?? uri;
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text)) return null;
        var doc = XDocument.Parse(text);
        // Find the first matching prop element that actually contains a non-empty <href>
        // (ignores 404 propstats containing an empty self-closing element).
        foreach (var prop in doc.Descendants().Where(e => e.Name.LocalName.Equals(propLocalName, StringComparison.OrdinalIgnoreCase)))
        {
            var href = prop.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            if (!string.IsNullOrEmpty(href))
                return new Uri(resolvedBase, href);
        }
        return null;
    }

    private static async Task<List<JsonObject>> DiscoverCalendarsAsync(
        HttpClient http, Uri homeUri, string auth, string acctId, CancellationToken ct)
    {
        const string body =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:a=\"http://apple.com/ns/ical/\">" +
            "<d:prop><d:resourcetype/><d:displayname/><a:calendar-color/><c:supported-calendar-component-set/><d:current-user-privilege-set/></d:prop></d:propfind>";

        var result = new List<JsonObject>();
        using var resp = await SendWebDavAsync(http, PropfindMethod, homeUri, auth, "1", body, ct).ConfigureAwait(false);
        ThrowIfWebDavError(resp);
        var resolvedBase = resp.RequestMessage?.RequestUri ?? homeUri;
        var doc = XDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        int idx = 0;

        foreach (var r in doc.Descendants().Where(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
        {
            var isCal = r.Descendants().Any(e => e.Name.LocalName.Equals("calendar", StringComparison.OrdinalIgnoreCase));
            if (!isCal) continue;

            // Skip VTODO-only (Reminders) collections if supported-calendar-component-set is explicitly present
            var compSet = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("supported-calendar-component-set", StringComparison.OrdinalIgnoreCase));
            if (compSet != null)
            {
                var comps = compSet.Descendants()
                    .Where(e => e.Name.LocalName.Equals("comp", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Attribute("name")?.Value)
                    .Where(v => !string.IsNullOrEmpty(v))
                    .ToList();
                if (comps.Count > 0 && !comps.Any(c => string.Equals(c, "VEVENT", StringComparison.OrdinalIgnoreCase)))
                    continue;
            }

            var hrefVal = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            if (string.IsNullOrEmpty(hrefVal)) continue;

            var name = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("displayname", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            var color = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("calendar-color", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            if (string.IsNullOrEmpty(color) || !color.StartsWith('#')) color = "#007AFF";
            else if (color.Length == 9) color = color[..7];

            var absHref = new Uri(resolvedBase, hrefVal).ToString();

            // Write permission: honor current-user-privilege-set when the server reports it;
            // otherwise assume a normal CalDAV calendar is writable (ICS subscriptions stay read-only).
            var readOnly = false;
            var privilegeSet = r.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("current-user-privilege-set", StringComparison.OrdinalIgnoreCase));
            if (privilegeSet != null)
            {
                var canWrite = privilegeSet.Descendants().Any(e =>
                    e.Name.LocalName.Equals("write", StringComparison.OrdinalIgnoreCase)
                    || e.Name.LocalName.Equals("write-content", StringComparison.OrdinalIgnoreCase)
                    || e.Name.LocalName.Equals("bind", StringComparison.OrdinalIgnoreCase));
                readOnly = !canWrite;
            }

            result.Add(new JsonObject
            {
                ["id"] = $"{acctId}-c{idx++}",
                ["accountId"] = acctId,
                ["name"] = string.IsNullOrWhiteSpace(name) ? "日历" : name,
                ["color"] = color,
                ["href"] = absHref,
                ["readOnly"] = readOnly,
                ["enabled"] = true,
            });
        }
        return result;
    }

    private static List<string> ExtractEventHrefsFromMultiStatus(string xml, Uri calUri)
    {
        var hrefs = new List<string>();
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var r in doc.Descendants().Where(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
            {
                var h = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
                if (string.IsNullOrEmpty(h)) continue;
                var abs = new Uri(calUri, h);
                if (!Uri.Equals(abs, calUri))
                    hrefs.Add(abs.AbsolutePath);
            }
        }
        catch { }
        return hrefs;
    }

    private static string BuildMultiGetXml(List<string> hrefs)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.Append("<c:calendar-multiget xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">");
        sb.Append("<d:prop><d:getetag/><c:calendar-data/></d:prop>");
        foreach (var h in hrefs.Take(300))
            sb.Append("<d:href>").Append(System.Security.SecurityElement.Escape(h)).Append("</d:href>");
        sb.Append("</c:calendar-multiget>");
        return sb.ToString();
    }

    private static void ParseCalDavReportEvents(
        string xml, string calId, string calName, string calColor, string accountId, Uri calUri, List<JsonObject> target)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var response in doc.Descendants().Where(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
            {
                var hrefVal = response.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
                string? absHref = null;
                if (!string.IsNullOrWhiteSpace(hrefVal))
                {
                    try { absHref = new Uri(calUri, hrefVal).ToString(); } catch { absHref = hrefVal; }
                }
                var etagVal = response.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName.Equals("getetag", StringComparison.OrdinalIgnoreCase))?.Value.Trim()?.Trim('"');

                foreach (var calData in response.Descendants().Where(e => e.Name.LocalName.Equals("calendar-data", StringComparison.OrdinalIgnoreCase)))
                {
                    var ics = calData.Value;
                    if (string.IsNullOrWhiteSpace(ics)) continue;
                    ParseIcsEvents(ics, calId, calName, calColor, target,
                        readOnly: false, accountId: accountId, href: absHref, etag: etagVal);
                }
            }
        }
        catch { }
    }

    private static void ParseIcsEvents(
        string ics, string calId, string calName, string calColor, List<JsonObject> target,
        bool readOnly = true, string? accountId = null, string? href = null, string? etag = null)
    {
        // RFC 5545 line unfolding
        var unfolded = ics.Replace("\r\n ", "").Replace("\r\n\t", "").Replace("\n ", "").Replace("\n\t", "");
        var lines = unfolded.Replace("\r\n", "\n").Split('\n');

        bool inEvent = false;
        bool inAlarm = false;
        string? uid = null, summary = null, location = null, desc = null, dtStart = null, dtEnd = null;
        bool allDay = false;

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Equals("BEGIN:VALARM", StringComparison.OrdinalIgnoreCase))
            {
                inAlarm = true;
                continue;
            }
            if (line.Equals("END:VALARM", StringComparison.OrdinalIgnoreCase))
            {
                inAlarm = false;
                continue;
            }
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                inEvent = true; inAlarm = false; uid = summary = location = desc = dtStart = dtEnd = null; allDay = false;
                continue;
            }
            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (inEvent && !string.IsNullOrWhiteSpace(summary) && TryParseIcsDate(dtStart, out var startDt, out var parsedAllDay))
                {
                    allDay = allDay || parsedAllDay;
                    if (!TryParseIcsDate(dtEnd, out var endDt, out _))
                        endDt = allDay ? startDt.AddDays(1) : startDt.AddHours(1);
                    if (allDay && endDt > startDt) endDt = endDt.AddDays(-1);

                    var evUid = string.IsNullOrWhiteSpace(uid) ? Guid.NewGuid().ToString("N")[..12] : uid;
                    var evNode = new JsonObject
                    {
                        ["id"] = $"{calId}:{evUid}",
                        ["calendarId"] = calId,
                        ["accountId"] = accountId ?? string.Empty,
                        ["uid"] = evUid,
                        ["title"] = UnescapeIcs(summary),
                        ["start"] = allDay
                            ? startDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                            : startDt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        ["end"] = allDay
                            ? endDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                            : endDt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        ["isAllDay"] = allDay,
                        ["accentHex"] = calColor,
                        ["calendarName"] = calName,
                        ["location"] = location != null ? UnescapeIcs(location) : null,
                        ["notes"] = desc != null ? UnescapeIcs(desc) : null,
                        ["isHoliday"] = false,
                        ["readOnly"] = readOnly,
                    };
                    if (!string.IsNullOrWhiteSpace(href)) evNode["href"] = href;
                    if (!string.IsNullOrWhiteSpace(etag)) evNode["etag"] = etag;
                    target.Add(evNode);
                }
                inEvent = false;
                inAlarm = false;
                continue;
            }
            if (!inEvent || inAlarm) continue;

            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var keyPart = line[..colon];
            var valPart = line[(colon + 1)..];
            var propName = keyPart.Split(';')[0].ToUpperInvariant();

            switch (propName)
            {
                case "UID": uid = valPart; break;
                case "SUMMARY": summary = valPart; break;
                case "LOCATION": location = valPart; break;
                case "DESCRIPTION": desc = valPart; break;
                case "DTSTART":
                    dtStart = valPart;
                    if (keyPart.Contains("VALUE=DATE", StringComparison.OrdinalIgnoreCase) && !keyPart.Contains("DATE-TIME", StringComparison.OrdinalIgnoreCase)) allDay = true;
                    break;
                case "DTEND": dtEnd = valPart; break;
            }
        }
    }

    private static bool TryParseIcsDate(string? raw, out DateTime localDt, out bool isAllDay)
    {
        localDt = default; isAllDay = false;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = raw.Trim();
        if (raw.Length == 8 && DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            localDt = d; isAllDay = true; return true;
        }
        if (raw.EndsWith('Z') && DateTime.TryParseExact(raw, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
        {
            localDt = utc.ToLocalTime(); return true;
        }
        if (DateTime.TryParseExact(raw, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var loc))
        {
            localDt = loc; return true;
        }
        return false;
    }

    private static string UnescapeIcs(string s) =>
        s.Replace("\\n", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

}
