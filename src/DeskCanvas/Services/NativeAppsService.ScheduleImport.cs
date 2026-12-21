using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DeskCanvas.Services;

public sealed partial class NativeAppsService
{
    private const int TimetableMaxImportBytes = 2 * 1024 * 1024;
    private const int TimetableMaxCourses = 500;
    private const int TimetableMaxEntries = 2000;
    private const int TimetableMaxPeriods = 30;

    private static readonly string[] TimetablePalette =
        ["#007AFF", "#34C759", "#FF9500", "#AF52DE", "#FF3B30", "#5AC8FA", "#FF2D55", "#5856D6"];

    private static readonly JsonDocumentOptions LooseJsonDocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private const string TimetableAiPrompt = """
## 任务
把我提供的课程表图片，逐格转写为符合本规范的 JSON 数据。

## 输出规则（严格遵守）
1. 只输出 **1 个** JSON 代码块：以 ```json 开头、以 ``` 结尾；代码块内不得有任何注释。
2. 代码块之后输出一段「自查报告」（格式见文末）；除此之外不输出任何内容。
3. JSON 必须能被标准解析器直接解析：双引号、无尾逗号、括号闭合；中文直接书写，不要 \uXXXX 转义。
4. 图片中没有的信息一律省略对应字段，**不要填写 null、空串、「无」「未知」等占位内容，更不要编造**。

## JSON 结构
```json
{
  "version": 1,
  "name": "课表名称，无法判断时写「我的课程表」",
  "startDate": "2026-09-07",
  "totalWeeks": 20,
  "periods": [
    { "label": "第1节", "start": "08:00", "end": "08:45" }
  ],
  "courses": [
    {
      "name": "高等数学",
      "teacher": "张三",
      "room": "A101",
      "note": "备注（没有则省略这个字段）",
      "entries": [
        { "day": 1, "periods": [1, 2], "weeks": "1-16" }
      ]
    }
  ]
}
```
说明：上面是结构模板，实际输出时用图片中的真实数据替换（模板中出现的示例值一律不要保留）。

## 字段规则
| 字段 | 类型 | 必填 | 规则 |
| --- | --- | --- | --- |
| `name` | 字符串 | **必填** | 课程名称。照抄图上文字：图上写「高数」就写「高数」，不要改写、简写或补全 |
| `teacher` | 字符串 | 选填 | 教师姓名；看不清就省略此字段 |
| `room` | 字符串 | 选填 | 教室 / 地点；看不清就省略此字段 |
| `color` | 字符串 | 选填 | `#RRGGBB`。**一般省略**（组件会自动分配配色）；仅当用户明确要求指定颜色时才填 |
| `note` | 字符串 | 选填 | 备注：该课程色块中除课名 / 教师 / 教室之外的补充文字（如「实验」「网课」「第 3 周起」），压缩为一句话（≤30 字）；没有就省略 |
| `entries` | 数组 | **必填** | 这门课的全部上课时段，至少 1 个 |
| `entries[].day` | 整数 | **必填** | 1=周一、2=周二、3=周三、4=周四、5=周五、6=周六、7=周日 |
| `entries[].periods` | 整数数组 | **必填** | 节次编号，从 1 开始；**连续节次必须合并进同一个数组** |
| `entries[].weeks` | 字符串 | 选填 | 周次规则，省略 = 每周都上 |
| `startDate` | 字符串 | 选填 | 学期第 1 周的周一（格式 yyyy-MM-dd）；图上只有「第 1 周 9 月 7 日」这类信息时才写 |
| `totalWeeks` | 整数 | 选填 | 学期总周数；图上明确标注时才写 |
| `periods` | 数组 | 选填 | 上课时间表：图上若列出每节的上下课时间就逐节转录（顺序与节次一致）；没有就省略整个字段 |

### weeks（周次规则）支持的写法
| 写法 | 含义 |
| --- | --- |
| （省略）或 `"all"` | 每周都上 |
| `"1-16"` | 第 1 到 16 周 |
| `"1-15单"`（或 `"1-15单周"`） | 第 1~15 周中的**单周** |
| `"2-16双"`（或 `"2-16双周"`） | 第 2~16 周中的**双周** |
| `"1,3,5,7"` | 只在这些指定周上 |
| `"1-8,10-16"` | 组合写法，取并集 |

## 转写流程（按顺序执行）
1. **读表格结构**：先看表头——每一列是一个星期几；再看行——每一行是一个节次。记下总节次数。
2. **逐列扫描**：按天（列）从上到下扫描每个课程色块，不要跳格。
3. **色块 → entries**：
   - 一个色块 = 这天的一个上课时段；
   - 色块纵向跨 n 节（连堂课）→ `periods` 写连续编号数组，如 `[1,2,3]`；
   - 同一门课在其它天 / 其它节次再次出现 → 把新 entry 追加到**同一门课**的 `entries` 里，不要新建重复课程。
4. **读色块文字**：第一行通常是课名，其余行通常是教师 / 教室，按位置对应仔细抄录。
5. **读周次标注**：色块带「单」「双」「单周」「双周」或具体周次信息 → 写入 `weeks`。
6. **处理特殊文字**：不属于课名 / 教师 / 教室的文字（如「实验」「合班」「线上」）→ 写入该课程的 `note`。
7. **最后逐门课复核**（见下方自查清单）。

## 边界情况（必须遵守）
| 情况 | 正确做法 |
| --- | --- |
| 同一门课的两个色块上下紧挨、中间有横线分开 | 视为两个独立 entry，分别写各自的 `periods`；只有**同一个完整色块**跨节才是合并 |
| 同一格里按单双周轮换两门课 | 拆成两门课程，各自填写对应 `weeks`（如 `"1-15单"`、`"2-16双"`） |
| 色块里有额外文字（「实验」「网课」「机房 404」等） | 写进该课程的 `note`；不要丢弃、不要编造 |
| 文字模糊或残缺 | 该处写「?」（如「计算机原?」），并在自查报告里列出；**不要猜测** |
| 表格只列到周五 | 照实转写存在的列即可 |
| 周六 / 周日的课 | 照常转写（day=6 / 7） |
| 图片中有时间表（08:00-08:45 等） | 按节次顺序转录进顶层 `periods`；没有就省略 |
| 图片里没有的信息 | 省略对应字段，不要写「无」或空字符串 |

## 数值与格式硬要求
- `day`：1–7 的**数字**（不要写成 `"1"`）；`periods`：≥1 的**数字**数组（不要有 `0` 或重复编号）。
- `weeks`：字符串（带引号），只允许使用上表列出的写法。
- 课程名称照抄图片：中文、英文、符号原样保留。

## 输出前自查（逐条核对后再输出）
1. **计数**：图片中的课程色块总数 = JSON 中所有 entries 的总数？逐天核对，不多不少。
2. **连堂**：跨多节的色块是否合并为一个 entry（`periods` 连续编号）？有没有把独立色块误合并？
3. **单双周**：图中所有「单 / 双」标注是否都已写入对应课程的 `weeks`？
4. **对应关系**：教师、教室有没有串行或错配到其它课程？
5. **备注**：图中不属于课名 / 教师 / 教室的补充信息，是否都已放进 `note`？
6. **格式**：把整个 JSON 通读一遍（心算解析）：括号、逗号、引号是否全部正确？

## 自查报告（JSON 代码块之后输出，≤6 行）
- 共 N 门课程、N 个课程时段（entries）
- 填了「?」的位置清单（若有）
- 需要我注意的疑点（若有）
""";

    private static Task<JsonNode?> ScheduleCopyPromptAsync(CancellationToken ct)
    {
        var ok = TrySetWindowsClipboardText(TimetableAiPrompt);
        return Task.FromResult<JsonNode?>(new JsonObject
        {
            ["ok"] = ok,
            ["length"] = TimetableAiPrompt.Length,
        });
    }

    private async Task<JsonNode?> ScheduleCopyJsonAsync(CancellationToken ct)
    {
        await _scheduleLock.WaitAsync(ct).ConfigureAwait(false);
        string json;
        try { json = ReadOrSeedTimetable().ToJsonString(WriteJsonOptions); }
        finally { _scheduleLock.Release(); }

        var ok = TrySetWindowsClipboardText(json);
        return new JsonObject { ["ok"] = ok, ["length"] = json.Length };
    }

    private async Task<JsonNode?> ScheduleValidateJsonAsync(JsonObject? @params, CancellationToken ct)
    {
        var rawText = Str(@params, "rawText") ?? string.Empty;
        await _scheduleLock.WaitAsync(ct).ConfigureAwait(false);
        JsonObject existing;
        try { existing = ReadOrSeedTimetable(); }
        finally { _scheduleLock.Release(); }

        return ValidateTimetableJson(rawText, existing);
    }

    private async Task<JsonNode?> SchedulePickJsonFileAsync(CancellationToken ct)
    {
        var picked = await Task.Run(() => ShowWindowsOpenFileDialog(
            "选择课程表 JSON 文件",
            "JSON 课程表文件 (*.json)\0*.json\0所有文件 (*.*)\0*.*\0\0"), ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(picked))
            return new JsonObject { ["cancelled"] = true };

        var info = new FileInfo(picked);
        if (!info.Exists)
            return BuildValidationError($"找不到文件：{picked}");
        if (info.Length > TimetableMaxImportBytes)
            return BuildValidationError($"文件大小 {info.Length / 1024.0 / 1024.0:F1} MB，超过 2 MB 上限；请确认这是课表 JSON 文件");

        var text = await File.ReadAllTextAsync(picked, Encoding.UTF8, ct).ConfigureAwait(false);
        await _scheduleLock.WaitAsync(ct).ConfigureAwait(false);
        JsonObject existing;
        try { existing = ReadOrSeedTimetable(); }
        finally { _scheduleLock.Release(); }

        var result = ValidateTimetableJson(text, existing);
        result["cancelled"] = false;
        result["fileName"] = info.Name;
        return result;
    }

    private async Task<JsonNode?> ScheduleExportJsonFileAsync(CancellationToken ct)
    {
        await _scheduleLock.WaitAsync(ct).ConfigureAwait(false);
        JsonObject model;
        try { model = ReadOrSeedTimetable(); }
        finally { _scheduleLock.Release(); }

        var name = model["Name"]?.GetValue<string>() ?? "我的课程表";
        foreach (var ch in Path.GetInvalidFileNameChars())
            name = name.Replace(ch, '_');
        var defaultFile = $"{(string.IsNullOrWhiteSpace(name) ? "timetable" : name)}.json";

        var savePath = await Task.Run(() => ShowWindowsSaveFileDialog(
            "导出课程表 JSON",
            defaultFile,
            "JSON 文件 (*.json)\0*.json\0\0"), ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(savePath))
            return new JsonObject { ["cancelled"] = true };

        await AtomicWriteTextAsync(savePath, model.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
        return new JsonObject
        {
            ["cancelled"] = false,
            ["filePath"] = savePath,
            ["fileName"] = Path.GetFileName(savePath),
        };
    }

    private static JsonObject BuildValidationError(string message) => new()
    {
        ["ok"] = false,
        ["courseCount"] = 0,
        ["entryCount"] = 0,
        ["periodCount"] = 0,
        ["issues"] = new JsonArray
        {
            new JsonObject { ["severity"] = "error", ["message"] = message }
        },
        ["normalizedModel"] = null,
    };

    private static string ExtractJsonPayload(string raw)
    {
        var text = raw.Trim();
        var fenceIdx = text.IndexOf("```", StringComparison.Ordinal);
        if (fenceIdx >= 0)
        {
            var lineEnd = text.IndexOf('\n', fenceIdx);
            if (lineEnd > fenceIdx)
            {
                var closeIdx = text.IndexOf("```", lineEnd + 1, StringComparison.Ordinal);
                if (closeIdx > lineEnd)
                    text = text[(lineEnd + 1)..closeIdx].Trim();
            }
        }
        if (!text.StartsWith('{') && !text.StartsWith('['))
        {
            var firstObj = text.IndexOf('{');
            var firstArr = text.IndexOf('[');
            var start = (firstObj >= 0 && (firstArr < 0 || firstObj < firstArr)) ? firstObj : firstArr;
            if (start >= 0)
            {
                var endChar = text[start] == '{' ? '}' : ']';
                var end = text.LastIndexOf(endChar);
                if (end > start) text = text[start..(end + 1)].Trim();
            }
        }
        return text;
    }

    private static bool TryGetPropCI(JsonElement el, string name, out JsonElement value)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in el.EnumerateObject())
            {
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = p.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static int TryReadIntLoose(JsonElement el, int fallback)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n)) return n;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString()?.Trim(), out var s)) return s;
        return fallback;
    }

    private static JsonObject ValidateTimetableJson(string rawText, JsonObject existing)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return BuildValidationError("输入内容为空，请粘贴 AI 生成的 JSON 或选择 .json 文件。");

        if (Encoding.UTF8.GetByteCount(rawText) > TimetableMaxImportBytes)
            return BuildValidationError("内容超过 2 MB 上限。");

        var extracted = ExtractJsonPayload(rawText);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(extracted, LooseJsonDocOptions);
        }
        catch (JsonException ex)
        {
            return BuildValidationError($"JSON 解析失败：{ex.Message}");
        }

        using (doc)
        {
            var issues = new JsonArray();
            void AddIssue(string severity, string msg)
            {
                if (issues.Count < 120)
                    issues.Add(new JsonObject { ["severity"] = severity, ["message"] = msg });
            }

            JsonElement root = doc.RootElement;
            JsonElement coursesEl;
            bool isBareArray = root.ValueKind == JsonValueKind.Array;
            if (isBareArray)
            {
                coursesEl = root;
                AddIssue("info", "检测到纯课程数组格式，已自动包装为标准课表结构。");
            }
            else if (root.ValueKind == JsonValueKind.Object && TryGetPropCI(root, "courses", out var cProp) && cProp.ValueKind == JsonValueKind.Array)
            {
                coursesEl = cProp;
            }
            else
            {
                return BuildValidationError("未找到 courses 课程数组，请检查 JSON 结构。");
            }

            var name = !isBareArray && TryGetPropCI(root, "name", out var nProp) && nProp.ValueKind == JsonValueKind.String
                ? (nProp.GetString()?.Trim() ?? "")
                : (existing["Name"]?.GetValue<string>() ?? "我的课程表");
            if (string.IsNullOrWhiteSpace(name)) name = "我的课程表";

            var startDate = !isBareArray && TryGetPropCI(root, "startDate", out var sdProp) && sdProp.ValueKind == JsonValueKind.String
                ? (sdProp.GetString()?.Trim() ?? "")
                : (existing["StartDate"]?.GetValue<string>() ?? "");

            var totalWeeks = !isBareArray && TryGetPropCI(root, "totalWeeks", out var twProp)
                ? TryReadIntLoose(twProp, 0)
                : 0;
            if (totalWeeks <= 0)
                totalWeeks = existing["TotalWeeks"]?.GetValue<int>() ?? 18;
            if (totalWeeks > 40)
            {
                AddIssue("warning", $"totalWeeks={totalWeeks} 超出常规范围，已自动钳制为 40 周。");
                totalWeeks = 40;
            }

            var periodsArr = new JsonArray();
            if (!isBareArray && TryGetPropCI(root, "periods", out var pProp) && pProp.ValueKind == JsonValueKind.Array && pProp.GetArrayLength() > 0)
            {
                int pIdx = 0;
                foreach (var p in pProp.EnumerateArray())
                {
                    if (pIdx >= TimetableMaxPeriods)
                    {
                        AddIssue("warning", $"节次超过上限 {TimetableMaxPeriods} 节，多余节次已忽略。");
                        break;
                    }
                    pIdx++;
                    var lbl = TryGetPropCI(p, "label", out var lp) && lp.ValueKind == JsonValueKind.String ? lp.GetString()?.Trim() : null;
                    var st = TryGetPropCI(p, "start", out var sp) && sp.ValueKind == JsonValueKind.String ? sp.GetString()?.Trim() : "";
                    var et = TryGetPropCI(p, "end", out var ep) && ep.ValueKind == JsonValueKind.String ? ep.GetString()?.Trim() : "";
                    periodsArr.Add(new JsonObject
                    {
                        ["Label"] = string.IsNullOrWhiteSpace(lbl) ? pIdx.ToString(CultureInfo.InvariantCulture) : lbl,
                        ["Start"] = st ?? "",
                        ["End"] = et ?? "",
                    });
                }
            }
            else if (existing["Periods"] is JsonArray existingPeriods && existingPeriods.Count > 0)
            {
                foreach (var item in existingPeriods)
                    periodsArr.Add(item?.DeepClone());
                AddIssue("info", "JSON 未包含节次时间表，已自动保留你当前配置的上下课时间。");
            }
            else
            {
                periodsArr = (JsonArray)CreateDefaultTimetableJson()["Periods"]!.DeepClone();
            }

            var normalizedCourses = new JsonArray();
            int totalEntries = 0;
            int courseIdx = 0;
            int maxPeriodSeen = 0;
            var occupiedSlots = new Dictionary<(int Day, int Period), string>();
            bool hasWeekendCourse = false;

            foreach (var c in coursesEl.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object) continue;
                if (normalizedCourses.Count >= TimetableMaxCourses)
                {
                    AddIssue("warning", $"课程数超过上限 {TimetableMaxCourses} 门，后续课程已忽略。");
                    break;
                }

                var cName = TryGetPropCI(c, "name", out var cn) && cn.ValueKind == JsonValueKind.String ? (cn.GetString()?.Trim() ?? "") : "";
                if (string.IsNullOrWhiteSpace(cName))
                {
                    AddIssue("warning", $"第 {courseIdx + 1} 门课程缺少 name，已跳过。");
                    courseIdx++;
                    continue;
                }
                var teacher = TryGetPropCI(c, "teacher", out var ctProp) && ctProp.ValueKind == JsonValueKind.String ? (ctProp.GetString()?.Trim() ?? "") : "";
                var room = TryGetPropCI(c, "room", out var crProp) && crProp.ValueKind == JsonValueKind.String ? (crProp.GetString()?.Trim() ?? "") : "";
                var note = TryGetPropCI(c, "note", out var cnoteProp) && cnoteProp.ValueKind == JsonValueKind.String ? (cnoteProp.GetString()?.Trim() ?? "") : "";
                var color = TryGetPropCI(c, "color", out var ccProp) && ccProp.ValueKind == JsonValueKind.String ? (ccProp.GetString()?.Trim() ?? "") : "";
                if (string.IsNullOrWhiteSpace(color) || !color.StartsWith('#') || (color.Length != 7 && color.Length != 9))
                    color = TimetablePalette[normalizedCourses.Count % TimetablePalette.Length];

                if (cName.Contains('?') || cName.Contains('？') || teacher.Contains('?') || room.Contains('?'))
                    AddIssue("warning", $"课程「{cName}」包含模糊标记「?」，导入后请对照原课表核对。");

                var entriesOut = new JsonArray();
                if (TryGetPropCI(c, "entries", out var entArr) && entArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var ent in entArr.EnumerateArray())
                    {
                        if (totalEntries >= TimetableMaxEntries)
                        {
                            AddIssue("warning", $"上课时段总数超过上限 {TimetableMaxEntries}，多余时段已忽略。");
                            break;
                        }
                        var day = TryGetPropCI(ent, "day", out var dProp) ? TryReadIntLoose(dProp, 0) : 0;
                        if (day < 1 || day > 7)
                        {
                            AddIssue("warning", $"课程「{cName}」存在无效星期 day={day}，已跳过该时段。");
                            continue;
                        }
                        if (day >= 6) hasWeekendCourse = true;

                        var pList = new SortedSet<int>();
                        if (TryGetPropCI(ent, "periods", out var epProp) && epProp.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var pv in epProp.EnumerateArray())
                            {
                                var num = TryReadIntLoose(pv, 0);
                                if (num >= 1 && num <= TimetableMaxPeriods) pList.Add(num);
                            }
                        }
                        if (pList.Count == 0)
                        {
                            AddIssue("warning", $"课程「{cName}」星期{day} 缺少有效节次 periods，已跳过。");
                            continue;
                        }

                        var weeks = TryGetPropCI(ent, "weeks", out var wProp) && wProp.ValueKind == JsonValueKind.String
                            ? (wProp.GetString()?.Trim() ?? "")
                            : "";
                        if (weeks.Equals("all", StringComparison.OrdinalIgnoreCase) || weeks == "全周")
                            weeks = "";

                        var pJson = new JsonArray();
                        foreach (var pv in pList)
                        {
                            if (pv > maxPeriodSeen) maxPeriodSeen = pv;
                            pJson.Add(pv);
                            if (string.IsNullOrEmpty(weeks))
                            {
                                var key = (day, pv);
                                if (occupiedSlots.TryGetValue(key, out var other) && other != cName)
                                    AddIssue("warning", $"周{day}第{pv}节存在潜在冲突：「{other}」与「{cName}」（若为单双周轮换可忽略）。");
                                else
                                    occupiedSlots[key] = cName;
                            }
                        }

                        entriesOut.Add(new JsonObject
                        {
                            ["Day"] = day,
                            ["Periods"] = pJson,
                            ["Weeks"] = weeks,
                        });
                        totalEntries++;
                    }
                }

                if (entriesOut.Count == 0)
                {
                    AddIssue("warning", $"课程「{cName}」没有有效上课时段，已跳过。");
                    courseIdx++;
                    continue;
                }

                normalizedCourses.Add(new JsonObject
                {
                    ["Name"] = cName,
                    ["Teacher"] = teacher,
                    ["Room"] = room,
                    ["Color"] = color,
                    ["Note"] = note,
                    ["Entries"] = entriesOut,
                });
                courseIdx++;
            }

            if (normalizedCourses.Count == 0)
                return BuildValidationError("未解析出任何有效课程，请确认 JSON 中 courses 与 entries 格式正确。");

            while (periodsArr.Count < maxPeriodSeen && periodsArr.Count < TimetableMaxPeriods)
            {
                var nextNum = periodsArr.Count + 1;
                periodsArr.Add(new JsonObject
                {
                    ["Label"] = nextNum.ToString(CultureInfo.InvariantCulture),
                    ["Start"] = "",
                    ["End"] = "",
                });
            }

            var normalizedModel = new JsonObject
            {
                ["Version"] = 1,
                ["Name"] = name,
                ["StartDate"] = startDate,
                ["TotalWeeks"] = totalWeeks,
                ["CurrentWeekOverride"] = existing["CurrentWeekOverride"]?.GetValue<int>() ?? 0,
                ["ShowWeekend"] = hasWeekendCourse || (existing["ShowWeekend"]?.GetValue<bool>() ?? true),
                ["ShowRoom"] = existing["ShowRoom"]?.GetValue<bool>() ?? true,
                ["ShowTeacher"] = existing["ShowTeacher"]?.GetValue<bool>() ?? false,
                ["Periods"] = periodsArr,
                ["Courses"] = normalizedCourses,
            };

            return new JsonObject
            {
                ["ok"] = true,
                ["courseCount"] = normalizedCourses.Count,
                ["entryCount"] = totalEntries,
                ["periodCount"] = periodsArr.Count,
                ["issues"] = issues,
                ["normalizedModel"] = normalizedModel,
            };
        }
    }

    // =========================================================================
    // Win32 Clipboard & Native File Dialog Helpers (zero WinForms dependency)
    // =========================================================================

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    private static bool TrySetWindowsClipboardText(string text)
    {
        if (!OperatingSystem.IsWindows()) return false;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    EmptyClipboard();
                    var bytes = (text.Length + 1) * 2;
                    var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes);
                    if (hGlobal == IntPtr.Zero) return false;
                    var ptr = GlobalLock(hGlobal);
                    if (ptr == IntPtr.Zero) return false;
                    try
                    {
                        Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                        Marshal.WriteInt16(ptr, text.Length * 2, 0);
                    }
                    finally { GlobalUnlock(hGlobal); }
                    return SetClipboardData(CF_UNICODETEXT, hGlobal) != IntPtr.Zero;
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(20);
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAME
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public string? lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir;
        public string? lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileName(ref OPENFILENAME ofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileName(ref OPENFILENAME ofn);

    private static string? ShowWindowsOpenFileDialog(string title, string filter)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const int maxChars = 4096;
        var buffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                lpstrFilter = filter,
                lpstrFile = buffer,
                nMaxFile = maxChars,
                lpstrTitle = title,
                Flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008,
            };
            return GetOpenFileName(ref ofn) ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string? ShowWindowsSaveFileDialog(string title, string defaultFileName, string filter)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const int maxChars = 4096;
        var buffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            var chars = defaultFileName.ToCharArray();
            var copyLen = Math.Min(chars.Length, maxChars - 1);
            Marshal.Copy(chars, 0, buffer, copyLen);
            Marshal.WriteInt16(buffer, copyLen * 2, 0);
            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                lpstrFilter = filter,
                lpstrFile = buffer,
                nMaxFile = maxChars,
                lpstrTitle = title,
                lpstrDefExt = "json",
                Flags = 0x00080000 | 0x00000800 | 0x00000002 | 0x00000008,
            };
            return GetSaveFileName(ref ofn) ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
