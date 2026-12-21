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
    // 4. CLOCK (clock.*)
    // =========================================================================

    private static JsonObject ReadOrSeedClockState()
    {
        if (File.Exists(ClockStatePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(ClockStatePath, Encoding.UTF8)) is JsonObject obj)
                    return obj;
            }
            catch { }
        }

        return new JsonObject
        {
            ["worldCities"] = new JsonArray
            {
                new JsonObject { ["id"] = "america-los-angeles", ["cityName"] = "库比蒂诺", ["shortName"] = "库比蒂诺", ["ianaTimeZone"] = "America/Los_Angeles", ["utcOffsetMinutes"] = -480 },
                new JsonObject { ["id"] = "asia-tokyo", ["cityName"] = "东京", ["shortName"] = "东京", ["ianaTimeZone"] = "Asia/Tokyo", ["utcOffsetMinutes"] = 540 },
                new JsonObject { ["id"] = "australia-sydney", ["cityName"] = "悉尼", ["shortName"] = "悉尼", ["ianaTimeZone"] = "Australia/Sydney", ["utcOffsetMinutes"] = 660 },
                new JsonObject { ["id"] = "europe-paris", ["cityName"] = "巴黎", ["shortName"] = "巴黎", ["ianaTimeZone"] = "Europe/Paris", ["utcOffsetMinutes"] = 60 },
            },
            ["alarms"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "alm-default-1",
                    ["hour"] = 7,
                    ["minute"] = 30,
                    ["label"] = "起床",
                    ["repeatDays"] = new JsonArray { 1, 2, 3, 4, 5 },
                    ["enabled"] = false,
                },
            },
        };
    }

    private async Task<JsonNode?> ClockGetStateAsync(CancellationToken ct)
    {
        await _clockLock.WaitAsync(ct).ConfigureAwait(false);
        try { return ReadOrSeedClockState(); }
        finally { _clockLock.Release(); }
    }

    private async Task<JsonNode?> ClockSaveWorldCitiesAsync(JsonObject? @params, CancellationToken ct)
    {
        await _clockLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedClockState();
            if (@params?["worldCities"] is JsonArray cities)
                state["worldCities"] = cities.DeepClone();
            await AtomicWriteTextAsync(ClockStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return state.DeepClone();
        }
        finally { _clockLock.Release(); }
    }

    private async Task<JsonNode?> ClockSaveAlarmsAsync(JsonObject? @params, CancellationToken ct)
    {
        await _clockLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedClockState();
            if (@params?["alarms"] is JsonArray alarms)
                state["alarms"] = alarms.DeepClone();
            await AtomicWriteTextAsync(ClockStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return state.DeepClone();
        }
        finally { _clockLock.Release(); }
    }

    // =========================================================================
    // 5. SCHEDULE / TIMETABLE (schedule.*) — shares timetable.json with desktop widget
    // =========================================================================

    private static JsonObject CreateDefaultTimetableJson()
    {
        return new JsonObject
        {
            ["Version"] = 1,
            ["Name"] = "我的课程表",
            ["StartDate"] = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["TotalWeeks"] = 18,
            ["CurrentWeekOverride"] = 0,
            ["ShowWeekend"] = true,
            ["ShowRoom"] = true,
            ["ShowTeacher"] = false,
            ["Periods"] = new JsonArray
            {
                new JsonObject { ["Label"] = "1", ["Start"] = "08:00", ["End"] = "08:45" },
                new JsonObject { ["Label"] = "2", ["Start"] = "08:55", ["End"] = "09:40" },
                new JsonObject { ["Label"] = "3", ["Start"] = "10:00", ["End"] = "10:45" },
                new JsonObject { ["Label"] = "4", ["Start"] = "10:55", ["End"] = "11:40" },
                new JsonObject { ["Label"] = "5", ["Start"] = "14:00", ["End"] = "14:45" },
                new JsonObject { ["Label"] = "6", ["Start"] = "14:55", ["End"] = "15:40" },
                new JsonObject { ["Label"] = "7", ["Start"] = "16:00", ["End"] = "16:45" },
                new JsonObject { ["Label"] = "8", ["Start"] = "16:55", ["End"] = "17:40" },
                new JsonObject { ["Label"] = "9", ["Start"] = "19:00", ["End"] = "19:45" },
                new JsonObject { ["Label"] = "10", ["Start"] = "19:55", ["End"] = "20:40" },
            },
            ["Courses"] = new JsonArray(),
        };
    }

    private static JsonObject ReadOrSeedTimetable()
    {
        if (File.Exists(TimetablePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(TimetablePath, Encoding.UTF8)) is JsonObject obj)
                    return obj;
            }
            catch { }
        }
        return CreateDefaultTimetableJson();
    }

    private async Task<JsonNode?> ScheduleGetAsync(CancellationToken ct)
    {
        await _scheduleLock.WaitAsync(ct).ConfigureAwait(false);
        try { return ReadOrSeedTimetable(); }
        finally { _scheduleLock.Release(); }
    }

    private async Task<JsonNode?> ScheduleSaveAsync(JsonObject? @params, CancellationToken ct)
    {
        var model = @params?["model"] as JsonObject ?? @params;
        if (model == null) throw new ArgumentException("model is required.");

        await _scheduleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var copy = (JsonObject)model.DeepClone();
            await AtomicWriteTextAsync(TimetablePath, copy.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return copy.DeepClone();
        }
        finally { _scheduleLock.Release(); }
    }

}
