using System.Text.Json;
using System.Text.Json.Nodes;
using DeskCanvas.Core.Models;

namespace DeskCanvas.Services;

internal static partial class WidgetSettingsSchemaRegistry
{
    // ==================== Launcher ====================

    private static JsonArray CloneRawArray(SchemaContext c, string key)
    {
        if (c.Raw is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(key, out var prop)
            && prop.ValueKind == JsonValueKind.Array)
        {
            return JsonNode.Parse(prop.GetRawText())?.AsArray() ?? new JsonArray();
        }
        return new JsonArray();
    }

    private static JsonObject CloneRawObject(SchemaContext c, string key)
    {
        if (c.Raw is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(key, out var prop)
            && prop.ValueKind == JsonValueKind.Object)
        {
            return JsonNode.Parse(prop.GetRawText())?.AsObject() ?? new JsonObject();
        }
        return new JsonObject();
    }

    private static JsonObject BuildFolderItemsPayload(SchemaContext c)
    {
        return new JsonObject
        {
            ["items"] = CloneRawArray(c, "Items"),
            ["customNames"] = CloneRawObject(c, "CustomNames"),
        };
    }

    private static void BuildFolder(SchemaContext c, WidgetLayout widget, (int Columns, int Rows)? currentSpan)
    {
        c.Category = "快捷启动";
        c.Title = "文件展示框";

        var (curCols, curRows) = ResolveGridSpan(widget, currentSpan);
        var sizeSec = c.Section("自定义尺寸 (m × n)");
        sizeSec.Fields.Add(Field("__widgetWidth", "宽度列数 (m)", "slider",
            JsonValue.Create(curCols),
            min: 1, max: 12, step: 1, wireInt: true));
        sizeSec.Fields.Add(Field("__widgetHeight", "高度行数 (n)", "slider",
            JsonValue.Create(curRows),
            min: 1, max: 12, step: 1, wireInt: true));

        var listSec = c.Section("项目列表");
        listSec.Fields.Add(Field("__folderItems", "固定项目", "folder-items",
            BuildFolderItemsPayload(c),
            hint: "添加文件、文件夹或网页链接，可自定义显示名称、上下排序或移除；把文件拖到卡片上也会加入"));

        var disp = c.Section("外观与布局");
        disp.Fields.Add(Field("Title", "标题文字", "text", JsonValue.Create(c.GetString("Title", ""))));
        disp.Fields.Add(Field("ShowTitle", "显示顶部标题", "switch", JsonValue.Create(c.GetBool("ShowTitle", false))));
        disp.Fields.Add(Field("LayoutMode", "排列方式", "select",
            JsonValue.Create(c.GetString("LayoutMode", "Grid")),
            options: [("Grid", "图标网格"), ("List", "紧凑列表")]));
        disp.Fields.Add(Field("Columns", "每行列数（0 为自动适应）", "slider",
            JsonValue.Create(c.GetDouble("Columns", 0)), min: 0, max: 12, step: 1, wireInt: true));
        disp.Fields.Add(Field("RowLayout", "行高布局", "select",
            JsonValue.Create(c.GetString("RowLayout", "Auto")),
            options: [("Auto", "自动拉伸填满"), ("Fixed", "固定行高")]));
        disp.Fields.Add(Field("RowSpacing", "行间距 (px)", "slider",
            JsonValue.Create(c.GetDouble("RowSpacing", 4)), min: 0, max: 24, step: 1, wireInt: true));
        disp.Fields.Add(Field("IconSize", "图标大小 (px)", "slider",
            JsonValue.Create(c.GetDouble("IconSize", 42)), min: 24, max: 72, step: 2, wireInt: true));
        disp.Fields.Add(Field("FontSize", "名称字号 (px)", "slider",
            JsonValue.Create(c.GetDouble("FontSize", 12)), min: 9, max: 20, step: 0.5));
        disp.Fields.Add(Field("MaxNameLines", "名称最多行数", "slider",
            JsonValue.Create(c.GetDouble("MaxNameLines", 2)), min: 1, max: 4, step: 1, wireInt: true));
        disp.Fields.Add(Field("MaxNameChars", "每行最多字符数（0 为不限制）", "slider",
            JsonValue.Create(c.GetDouble("MaxNameChars", 0)), min: 0, max: 40, step: 1, wireInt: true));
        disp.Fields.Add(Field("CamelCaseWrap", "驼峰处换行", "switch", JsonValue.Create(c.GetBool("CamelCaseWrap", false)),
            hint: "开启后在大小写交界处断行，适合英文长文件名"));
        disp.Fields.Add(Field("BoldNames", "名称加粗", "switch", JsonValue.Create(c.GetBool("BoldNames", false))));
        disp.Fields.Add(Field("BoldTitle", "标题加粗", "switch", JsonValue.Create(c.GetBool("BoldTitle", true))));
        disp.Fields.Add(Field("TitleOffsetX", "标题水平偏移 (%)", "slider",
            JsonValue.Create(c.GetDouble("TitleOffsetX", 0)), min: 0, max: 100, step: 5, wireInt: true));
        disp.Fields.Add(Field("ShowScrollbar", "显示滚动条", "switch", JsonValue.Create(c.GetBool("ShowScrollbar", true))));
        disp.Fields.Add(Field("ShowNames", "显示文件名", "switch", JsonValue.Create(c.GetBool("ShowNames", true))));
        disp.Fields.Add(Field("HideExtensions", "隐藏文件扩展名", "switch", JsonValue.Create(c.GetBool("HideExtensions", false))));
        disp.Fields.Add(Field("Padding", "内边距 (px)", "slider",
            JsonValue.Create(c.GetDouble("Padding", 12)), min: 4, max: 24, step: 1, wireInt: true));
        disp.Fields.Add(Field("HoverZoom", "悬停放大 (%)", "slider",
            JsonValue.Create(c.GetDouble("HoverZoom", 100)), min: 100, max: 150, step: 5, unit: "%", wireInt: true));

        var watch = c.Section("本地目录实时监听");
        watch.Fields.Add(Field("WatchFolder", "监听目录", "folder",
            JsonValue.Create(c.GetString("WatchFolder", "")),
            hint: "留空则显示拖入固定的文件；选择目录后实时同步内容"));
        watch.Fields.Add(Field("WatchSortBy", "排序方式", "select",
            JsonValue.Create(c.GetString("WatchSortBy", "Name")),
            options: [("Name", "名称"), ("Modified", "修改时间"), ("Created", "创建时间")]));
        watch.Fields.Add(Field("DirectoriesFirst", "文件夹排在前面", "switch", JsonValue.Create(c.GetBool("DirectoriesFirst", true))));
        watch.Fields.Add(Field("SortDescending", "倒序排列", "switch", JsonValue.Create(c.GetBool("SortDescending", false))));
        watch.Fields.Add(Field("ShowHiddenFiles", "显示隐藏文件", "switch", JsonValue.Create(c.GetBool("ShowHiddenFiles", false))));
        watch.Fields.Add(Field("HideSubfolders", "仅显示文件（隐藏子目录）", "switch", JsonValue.Create(c.GetBool("HideSubfolders", false))));
    }

    private static void BuildBigFolder(SchemaContext c, WidgetLayout widget, (int Columns, int Rows)? currentSpan)
    {
        c.Category = "快捷启动";
        c.Title = "大文件夹";

        var (curCols, curRows) = ResolveGridSpan(widget, currentSpan);
        var sizeSec = c.Section("自定义尺寸 (m × n)");
        sizeSec.Fields.Add(Field("__widgetWidth", "宽度列数 (m)", "slider",
            JsonValue.Create(curCols),
            min: 1, max: 12, step: 1, wireInt: true));
        sizeSec.Fields.Add(Field("__widgetHeight", "高度行数 (n)", "slider",
            JsonValue.Create(curRows),
            min: 1, max: 12, step: 1, wireInt: true));

        var listSec = c.Section("项目列表");
        listSec.Fields.Add(Field("__folderItems", "固定项目", "folder-items",
            BuildFolderItemsPayload(c),
            hint: "添加文件、文件夹或网页链接，可自定义名称、上下排序或移除"));

        var grid = c.Section("收起态图标网格");
        grid.Fields.Add(Field("FolderName", "文件夹名称", "text", JsonValue.Create(c.GetString("FolderName", "大文件夹"))));
        grid.Fields.Add(Field("Density", "图标密度", "select",
            JsonValue.Create(c.GetString("Density", "Sparse")),
            options: [("Sparse", "宽松"), ("Dense", "紧凑"), ("Custom", "自定义行列")]));
        grid.Fields.Add(Field("CustomColumns", "自定义图标列数", "slider",
            JsonValue.Create(c.GetDouble("CustomColumns", 3)), min: 1, max: 10, step: 1, wireInt: true));
        grid.Fields.Add(Field("CustomRows", "自定义图标行数", "slider",
            JsonValue.Create(c.GetDouble("CustomRows", 3)), min: 1, max: 10, step: 1, wireInt: true));
        grid.Fields.Add(Field("Padding", "内边距 (px)", "slider",
            JsonValue.Create(c.GetDouble("Padding", 12)), min: 6, max: 28, step: 1, wireInt: true));
        grid.Fields.Add(Field("Spacing", "图标间距 (px)", "slider",
            JsonValue.Create(c.GetDouble("Spacing", 10)), min: 4, max: 24, step: 1, wireInt: true));
        grid.Fields.Add(Field("HoverZoom", "悬停放大 (%)", "slider",
            JsonValue.Create(c.GetDouble("HoverZoom", 100)), min: 100, max: 150, step: 5, unit: "%", wireInt: true));

        var exp = c.Section("原位展开视图");
        exp.Fields.Add(Field("ExpandedIconSize", "展开态图标大小 (px)", "slider",
            JsonValue.Create(c.GetDouble("ExpandedIconSize", 46)), min: 32, max: 68, step: 2, wireInt: true));
        exp.Fields.Add(Field("ExpandedShowNames", "展开态显示名称", "switch",
            JsonValue.Create(c.GetBool("ExpandedShowNames", true))));
        exp.Fields.Add(Field("ExpandedHideExtensions", "隐藏文件扩展名", "switch",
            JsonValue.Create(c.GetBool("ExpandedHideExtensions", true))));
        exp.Fields.Add(Field("PopupColumns", "展开列数（0 为自动）", "slider",
            JsonValue.Create(c.GetDouble("PopupColumns", 0)), min: 0, max: 10, step: 1, wireInt: true));
        exp.Fields.Add(Field("PopupSpacing", "展开图标间距 (px)", "slider",
            JsonValue.Create(c.GetDouble("PopupSpacing", 8)), min: 0, max: 24, step: 1, wireInt: true));
        exp.Fields.Add(Field("PopupPadding", "展开内边距 (px)", "slider",
            JsonValue.Create(c.GetDouble("PopupPadding", 14)), min: 4, max: 32, step: 1, wireInt: true));
    }

    // ==================== Lifestyle ====================

    private static JsonArray BuildDefaultPlayerRulesJson()
    {
        (string Name, string Pattern, int Priority)[] defaults =
        [
            ("网易云音乐", "cloudmusic", 0),
            ("QQ音乐", "qqmusic", 1),
            ("Spotify", "spotify", 2),
            ("Apple Music", "applemusic", 3),
            ("汽水音乐", "qishui", 4),
            ("酷狗音乐", "kugou", 5),
            ("酷我音乐", "kwmusic", 6),
            ("Foobar2000", "foobar2000", 7),
            ("YesPlayMusic", "yesplaymusic", 8),
            ("Windows 媒体播放器", "mediaplayer", 9),
            ("浏览器 (Edge/Chrome/Firefox)", "chrome|msedge|firefox|brave|43f3c7f1c0e34091", 10),
        ];
        var arr = new JsonArray();
        foreach (var (name, pattern, priority) in defaults)
        {
            arr.Add(new JsonObject
            {
                ["Name"] = name,
                ["MatchPattern"] = pattern,
                ["IsEnabled"] = true,
                ["Priority"] = priority,
                ["ExePath"] = null,
            });
        }
        return arr;
    }

    private static void BuildMusic(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "媒体播放器";

        var sec = c.Section("外观与交互");
        sec.Fields.Add(Field("ThemeStyle", "背景主题风格", "select",
            JsonValue.Create(c.GetString("ThemeStyle", "Dynamic")),
            options:
            [
                ("Dynamic", "专辑封面动态取色"),
                ("AppleRed", "经典红"),
                ("Minimal", "极简深浅卡片"),
            ]));
        sec.Fields.Add(Field("FullBleedSmallArt", "小组件 (2×2) 全出血专辑封面", "switch",
            JsonValue.Create(c.GetBool("FullBleedSmallArt", true))));
        sec.Fields.Add(Field("ShowProgressBar", "显示可拖动播放进度条", "switch",
            JsonValue.Create(c.GetBool("ShowProgressBar", true))));
        sec.Fields.Add(Field("ShowPlayerBadge", "显示播放来源标签", "switch",
            JsonValue.Create(c.GetBool("ShowPlayerBadge", false))));
        sec.Fields.Add(Field("AmbientGlow", "环境光晕", "switch",
            JsonValue.Create(c.GetBool("AmbientGlow", true)),
            hint: "播放时在卡片内绘制随专辑封面取色的柔和环境光"));

        var idle = c.Section("默认封面与文案");
        idle.Fields.Add(Field("DefaultCoverPath", "默认封面图片", "image",
            JsonValue.Create(c.GetString("DefaultCoverPath", "")),
            hint: "未播放或当前曲目无封面时显示；留空则使用默认音符封面"));
        idle.Fields.Add(Field("DefaultTitle", "默认第一行文字", "text",
            JsonValue.Create(c.GetString("DefaultTitle", "Apple Music")),
            hint: "未播放时显示的主标题"));
        idle.Fields.Add(Field("DefaultSubtitle", "默认第二行文字", "text",
            JsonValue.Create(c.GetString("DefaultSubtitle", "轻点播放音乐")),
            hint: "未播放时显示的副标题"));

        var rules = c.Section("播放器匹配规则");
        rules.Fields.Add(Field("AutoDetect", "智能识别播放器", "switch",
            JsonValue.Create(c.GetBool("AutoDetect", true)),
            hint: "关闭后不按规则过滤媒体会话，直接显示最活跃的播放来源"));
        var defaults = BuildDefaultPlayerRulesJson();
        var currentRules = CloneRawArray(c, "PlayerRules");
        if (currentRules.Count == 0)
            currentRules = JsonNode.Parse(defaults.ToJsonString())!.AsArray();
        rules.Fields.Add(Field("__playerRules", "匹配规则列表", "player-rules",
            new JsonObject
            {
                ["rules"] = currentRules,
                ["defaults"] = defaults,
            },
            hint: "规则按优先级从上到下匹配媒体来源；可添加、启用/停用、上下排序、删除或恢复默认"));
    }

    private static void BuildPhoto(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "画框相册";

        var src = c.Section("图片来源");
        src.Fields.Add(Field("FolderPath", "相册文件夹", "folder",
            JsonValue.Create(c.GetString("FolderPath", "")),
            hint: "选择目录后轮播目录内全部图片；下方多图列表非空时优先使用列表"));
        src.Fields.Add(Field("ImagePath", "单张图片路径", "image",
            JsonValue.Create(c.GetString("ImagePath", ""))));
        src.Fields.Add(Field("__photoLibrary", "图片列表（多图轮播与裁剪）", "photo-library",
            new JsonObject
            {
                ["items"] = CloneRawArray(c, "Items"),
                ["currentIndex"] = c.GetInt("CurrentIndex", 0),
            },
            hint: "添加多张图片或整个文件夹；可逐张设置裁剪位置、缩放与旋转角度、调整顺序或设为当前图"));

        var disp = c.Section("轮播与显示");
        disp.Fields.Add(Field("FitMode", "缩放模式", "select",
            JsonValue.Create(c.GetString("FitMode", "Fill")),
            options:
            [
                ("Fill", "铺满裁剪 (Fill)"),
                ("Fit", "完整适应 (Fit)"),
                ("CustomCrop", "自定义裁剪 (CustomCrop)"),
            ]));
        disp.Fields.Add(Field("PlayOrder", "轮播顺序", "select",
            JsonValue.Create(c.GetString("PlayOrder", "Sequential")),
            options:
            [
                ("Sequential", "顺序播放"),
                ("Random", "随机播放"),
                ("Fixed", "固定当前图片（不自动切换）"),
            ]));
        var intervalOptions = new List<(string Value, string Label)>
        {
            ("0", "手动切换"),
            ("5", "5 秒"),
            ("10", "10 秒"),
            ("30", "30 秒"),
            ("60", "1 分钟"),
            ("300", "5 分钟"),
            ("900", "15 分钟"),
            ("1800", "30 分钟"),
            ("3600", "1 小时"),
            ("86400", "1 天"),
        };
        var currentInterval = Math.Max(0, c.GetInt("IntervalSeconds", 10));
        var currentIntervalText = currentInterval.ToString();
        if (!intervalOptions.Any(o => o.Value == currentIntervalText))
            intervalOptions.Add((currentIntervalText, $"{currentInterval} 秒"));
        disp.Fields.Add(Field("IntervalSeconds", "轮播间隔", "select",
            JsonValue.Create(currentIntervalText),
            wireInt: true,
            options: [.. intervalOptions]));
        disp.Fields.Add(Field("ShowCaption", "显示底部标题与序号", "switch",
            JsonValue.Create(c.GetBool("ShowCaption", false))));
        disp.Fields.Add(Field("CornerRadius", "圆角半径 (px，0 跟随主题)", "slider",
            JsonValue.Create(c.GetDouble("CornerRadius", 0)), min: 0, max: 48, step: 2, wireInt: true));
        disp.Fields.Add(Field("IsFrameless", "无边框（直接浮于桌面）", "switch",
            JsonValue.Create(c.GetBool("IsFrameless", false))));

        var inter = c.Section("交互");
        inter.Fields.Add(Field("ClickToNext", "单击切换下一张", "switch",
            JsonValue.Create(c.GetBool("ClickToNext", true))));
        inter.Fields.Add(Field("DoubleClickToOpen", "双击查看原图", "switch",
            JsonValue.Create(c.GetBool("DoubleClickToOpen", true))));
    }

    private static readonly (string Value, string Label)[] PlacePresetOptions =
    [
        ("", "选择常用地点…"),
        ("beijing", "北京 · 故宫博物院"),
        ("shanghai", "上海 · 外滩观景台"),
        ("guangzhou", "广州 · 广州塔"),
        ("shenzhen", "深圳 · 市民中心"),
        ("hangzhou", "杭州 · 西湖断桥残雪"),
        ("chengdu", "成都 · 春熙路太古里"),
        ("hongkong", "香港 · 维多利亚港"),
        ("tokyo", "东京 · 东京铁塔"),
        ("london", "伦敦 · 大本钟"),
        ("newyork", "纽约 · 时代广场"),
        ("paris", "巴黎 · 埃菲尔铁塔"),
    ];

    private static void BuildMap(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "地图";

        var quick = c.Section("快捷地点与定位");
        quick.Fields.Add(Field("_preset", "常用地点预设", "select",
            JsonValue.Create(""),
            hint: "选择后立即填入该地点的经纬度、名称与缩放层级",
            options: PlacePresetOptions));
        quick.Fields.Add(Field("AutoLocate", "自动定位当前位置", "switch",
            JsonValue.Create(c.GetBool("AutoLocate", false)),
            hint: "加载时通过 IP 粗略定位并将地图中心移动到当前位置（不修改保存的默认地点）"));
        quick.Fields.Add(Field("locateNow", "立即定位", "action",
            JsonValue.Create(""),
            hint: "通过网络 IP 粗略定位当前位置并更新地图中心"));

        var loc = c.Section("位置与底图");
        loc.Fields.Add(Field("_placeSearch", "搜索地点", "place-search",
            JsonValue.Create(c.GetString("LocationName", "")),
            hint: "搜索真实地点并自动填充名称、副标题与经纬度",
            placeholder: "输入地名、地址或地标…"));
        loc.Fields.Add(Field("LocationName", "地点名称", "text",
            JsonValue.Create(c.GetString("LocationName", "北京 · 故宫博物院"))));
        loc.Fields.Add(Field("LocationSubtitle", "副标题", "text",
            JsonValue.Create(c.GetString("LocationSubtitle", "北京市东城区"))));
        loc.Fields.Add(Field("Latitude", "纬度", "number",
            JsonValue.Create(c.GetDouble("Latitude", 39.9042)),
            min: -85, max: 85, step: 0.0001));
        loc.Fields.Add(Field("Longitude", "经度", "number",
            JsonValue.Create(c.GetDouble("Longitude", 116.4074)),
            min: -180, max: 180, step: 0.0001));
        loc.Fields.Add(Field("Zoom", "默认缩放层级", "slider",
            JsonValue.Create(c.GetDouble("Zoom", 14)),
            min: 3, max: 18, step: 1, wireInt: true));
        loc.Fields.Add(Field("Provider", "地图底图源", "select",
            JsonValue.Create(c.GetString("Provider", "Amap")),
            options: [
                ("Amap", "高德标准"),
                ("AppleLight", "浅色极简"),
                ("AppleDark", "深色极简"),
                ("AmapSatellite", "高德卫星"),
                ("Google", "Google 街道"),
                ("GoogleSatellite", "Google 卫星"),
                ("GoogleHybrid", "Google 混合"),
                ("Baidu", "百度地图"),
                ("OpenStreetMap", "OpenStreetMap"),
            ]));
        loc.Fields.Add(Field("BaiduApiKey", "百度地图 AK", "text",
            JsonValue.Create(c.GetString("BaiduApiKey", "")),
            placeholder: "使用百度底图时填写浏览器端 AK",
            hint: "仅在选择「百度地图」时需要；留空时回退为高德底图"));

        var ui = c.Section("界面元素");
        ui.Fields.Add(Field("ShowPin", "显示中心定位点", "switch",
            JsonValue.Create(c.GetBool("ShowPin", true))));
        ui.Fields.Add(Field("ShowInfoPill", "显示地点胶囊", "switch",
            JsonValue.Create(c.GetBool("ShowInfoPill", true))));
        ui.Fields.Add(Field("ShowControls", "显示缩放按钮", "switch",
            JsonValue.Create(c.GetBool("ShowControls", true))));
        ui.Fields.Add(Field("ShowScaleBar", "显示比例尺", "switch",
            JsonValue.Create(c.GetBool("ShowScaleBar", true))));
        ui.Fields.Add(Field("AllowMapDrag", "允许拖拽平移与滚轮缩放", "switch",
            JsonValue.Create(c.GetBool("AllowMapDrag", true))));
    }

    private static void BuildHitokoto(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "一言";

        var src = c.Section("内容与刷新");
        var selectedCategories = CloneRawArray(c, "Categories");
        src.Fields.Add(Field("Categories", "语句分类（可多选）", "multi-select",
            selectedCategories,
            hint: "可同时勾选多个分类；全部不选表示随机全部分类",
            options: [
                ("a", "动画"),
                ("b", "漫画"),
                ("c", "游戏"),
                ("d", "文学"),
                ("e", "原创"),
                ("f", "网络"),
                ("h", "影视"),
                ("i", "诗词"),
                ("j", "网易云"),
                ("k", "哲学"),
                ("l", "抖机灵"),
            ]));
        src.Fields.Add(Field("RefreshMinutes", "自动刷新间隔 (分钟, 0 为关闭)", "slider",
            JsonValue.Create(c.GetDouble("RefreshMinutes", 30)),
            min: 0, max: 240, step: 5, wireInt: true));
        src.Fields.Add(Field("MinLength", "最短字数（0 为不限）", "number",
            JsonValue.Create(c.GetDouble("MinLength", 0)), min: 0, max: 80, step: 1, wireInt: true));
        src.Fields.Add(Field("MaxLength", "最长字数", "number",
            JsonValue.Create(c.GetDouble("MaxLength", 45)), min: 10, max: 120, step: 1, wireInt: true));
        src.Fields.Add(Field("CustomApiUrl", "自定义接口地址", "text",
            JsonValue.Create(c.GetString("CustomApiUrl", "")),
            placeholder: "https://v1.hitokoto.cn/",
            hint: "留空使用官方接口；填写后优先请求该地址（兼容一言 v1 JSON 格式）"));

        var style = c.Section("外观与排版");
        style.Fields.Add(Field("StyleMode", "排版风格", "select",
            JsonValue.Create(c.GetString("StyleMode", "ModernQuote")),
            options:
            [
                ("ModernQuote", "现代引语（左对齐 + 装饰引号）"),
                ("PoeticCenter", "古典诗词（居中衬线 + 留白）"),
                ("MinimalCard", "极简纯粹（无装饰）"),
            ]));
        style.Fields.Add(Field("IsFrameless", "无边框（直接浮于桌面）", "switch",
            JsonValue.Create(c.GetBool("IsFrameless", false))));
        style.Fields.Add(Field("AutoHideActions", "自动隐藏操作栏", "switch",
            JsonValue.Create(c.GetBool("AutoHideActions", true)),
            hint: "仅在鼠标悬停卡片时显示顶部标签与操作按钮"));
        style.Fields.Add(Field("ShowCategoryBadge", "显示分类标签", "switch",
            JsonValue.Create(c.GetBool("ShowCategoryBadge", true))));
        style.Fields.Add(Field("ShowSource", "显示出处与作者", "switch",
            JsonValue.Create(c.GetBool("ShowSource", true))));
        style.Fields.Add(Field("ShowLikeCount", "显示点赞数与点赞按钮", "switch",
            JsonValue.Create(c.GetBool("ShowLikeCount", true))));

        var fontOptions = new List<(string Value, string Label)> { ("", "跟随系统默认字体") };
        try
        {
            foreach (var font in SystemFonts.GetFonts())
            {
                if (!string.IsNullOrWhiteSpace(font))
                    fontOptions.Add((font, font));
            }
        }
        catch
        {
            // Keep only the default option when font enumeration fails.
        }
        var currentFont = c.GetString("FontFamily", "");
        if (!string.IsNullOrEmpty(currentFont) && !fontOptions.Any(o => o.Value == currentFont))
            fontOptions.Add((currentFont, currentFont));
        style.Fields.Add(Field("FontFamily", "正文字体", "select",
            JsonValue.Create(currentFont),
            options: [.. fontOptions]));
        style.Fields.Add(Field("FontSize", "正文字号 (px，0 为自动)", "slider",
            JsonValue.Create(c.GetDouble("FontSize", 0)), min: 0, max: 32, step: 1, wireInt: true));

        var ui = c.Section("交互");
        ui.Fields.Add(Field("ClickToRefresh", "单击切换下一句", "switch",
            JsonValue.Create(c.GetBool("ClickToRefresh", true))));
    }

    // ==================== Utilities ====================

    private static void BuildClipboard(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "剪贴板";

        var disp = c.Section("显示筛选");
        disp.Fields.Add(Field("DisplayFilter", "小组件显示内容", "select",
            JsonValue.Create(c.GetString("DisplayFilter", "All")),
            hint: "仅控制此桌面小组件的展示范围；全局剪贴板历史由「剪贴板」原生应用统一管理",
            options:
            [
                ("All", "全部记录"),
                ("Pinned", "仅显示已置顶"),
                ("Text", "仅显示文本与链接"),
                ("Images", "仅显示图片"),
                ("Files", "仅显示文件"),
            ]));
        disp.Fields.Add(Field("ShowTimestamp", "显示相对时间", "switch",
            JsonValue.Create(c.GetBool("ShowTimestamp", true))));

        var capture = c.Section("记录与采集");
        capture.Fields.Add(Field("MaxHistoryCount", "历史保留条数", "slider",
            JsonValue.Create(c.GetDouble("MaxHistoryCount", 20)), min: 5, max: 100, step: 5, wireInt: true));
        capture.Fields.Add(Field("CaptureText", "采集文本与链接", "switch",
            JsonValue.Create(c.GetBool("CaptureText", true))));
        capture.Fields.Add(Field("CaptureImages", "采集图片", "switch",
            JsonValue.Create(c.GetBool("CaptureImages", true))));
        capture.Fields.Add(Field("CaptureFiles", "采集复制的文件", "switch",
            JsonValue.Create(c.GetBool("CaptureFiles", true))));
        capture.Fields.Add(Field("clearHistory", "清空剪贴板历史", "action",
            JsonValue.Create(""),
            hint: "清空全部历史列表与缓存图片（保留置顶条目需在原生应用中操作）"));
        capture.Fields.Add(Field("clearCache", "清理图片缓存", "action",
            JsonValue.Create(""),
            hint: "仅删除图片缓存文件，不删除历史文本记录"));

        var ui = c.Section("交互");
        ui.Fields.Add(Field("ClickItemToCopy", "点击条目直接复制（点击标题栏打开剪贴板应用）", "switch",
            JsonValue.Create(c.GetBool("ClickItemToCopy", true))));
    }

    private static void BuildTranslator(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "翻译";

        var lang = c.Section("语言与引擎");
        lang.Fields.Add(Field("SourceLanguage", "默认源语言", "select",
            JsonValue.Create(c.GetString("SourceLanguage", "auto")),
            options: [
                ("auto", "自动检测"),
                ("zh", "简体中文"), ("zh-TW", "繁体中文"), ("en", "英语"),
                ("ja", "日语"), ("ko", "韩语"), ("fr", "法语"),
                ("de", "德语"), ("es", "西班牙语"), ("pt", "葡萄牙语"),
                ("it", "意大利语"), ("ru", "俄语"), ("ar", "阿拉伯语"),
                ("nl", "荷兰语"), ("pl", "波兰语"), ("vi", "越南语"),
                ("th", "泰语"), ("id", "印尼语"), ("tr", "土耳其语"),
            ]));
        lang.Fields.Add(Field("TargetLanguage", "默认目标语言", "select",
            JsonValue.Create(c.GetString("TargetLanguage", "zh")),
            options: [
                ("zh", "简体中文"), ("zh-TW", "繁体中文"), ("en", "英语"),
                ("ja", "日语"), ("ko", "韩语"), ("fr", "法语"),
                ("de", "德语"), ("es", "西班牙语"), ("pt", "葡萄牙语"),
                ("it", "意大利语"), ("ru", "俄语"), ("ar", "阿拉伯语"),
                ("nl", "荷兰语"), ("pl", "波兰语"), ("vi", "越南语"),
                ("th", "泰语"), ("id", "印尼语"), ("tr", "土耳其语"),
            ]));
        lang.Fields.Add(Field("Engine", "翻译引擎", "select",
            JsonValue.Create(c.GetString("Engine", "Youdao")),
            options: [
                ("Youdao", "有道翻译（免费 · 失败自动回退）"),
                ("MyMemory", "MyMemory（免费 · 失败自动回退）"),
                ("Baidu", "百度翻译（需配置 API）"),
                ("DeepLX", "DeepLX（自建接口）"),
            ]));
        lang.Fields.Add(Field("AutoTranslate", "输入停顿自动翻译", "switch",
            JsonValue.Create(c.GetBool("AutoTranslate", true))));

        var api = c.Section("自定义引擎凭据（可选）");
        api.Fields.Add(Field("BaiduAppId", "百度翻译 App ID", "text",
            JsonValue.Create(c.GetString("BaiduAppId", ""))));
        api.Fields.Add(Field("BaiduSecretKey", "百度翻译密钥", "text",
            JsonValue.Create(c.GetString("BaiduSecretKey", ""))));
        api.Fields.Add(Field("CustomUrl", "DeepLX 接口地址", "text",
            JsonValue.Create(c.GetString("CustomUrl", "http://127.0.0.1:1188/translate"))));
    }

    private static void BuildCalculator(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "计算器";

        var fmt = c.Section("显示与精度");
        fmt.Fields.Add(Field("DecimalPlaces", "保留小数位数", "slider",
            JsonValue.Create(c.GetDouble("DecimalPlaces", 6)),
            min: 0, max: 10, step: 1, wireInt: true));
        fmt.Fields.Add(Field("UseThousandsSeparator", "千位分隔符", "switch",
            JsonValue.Create(c.GetBool("UseThousandsSeparator", true))));
        fmt.Fields.Add(Field("DefaultAngleMode", "默认三角函数单位", "select",
            JsonValue.Create(c.GetString("DefaultAngleMode", "DEG")),
            options: [("DEG", "角度制 (DEG)"), ("RAD", "弧度制 (RAD)")]));

        var hist = c.Section("历史记录");
        hist.Fields.Add(Field("MaxHistoryItems", "历史保留条数", "slider",
            JsonValue.Create(c.GetDouble("MaxHistoryItems", 30)),
            min: 5, max: 100, step: 5, wireInt: true));
        hist.Fields.Add(Field("ClickHistoryToCopy", "点击历史直接复制结果", "switch",
            JsonValue.Create(c.GetBool("ClickHistoryToCopy", false))));
    }
}
