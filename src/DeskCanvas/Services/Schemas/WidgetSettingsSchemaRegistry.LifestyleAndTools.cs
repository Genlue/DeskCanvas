using System.Text.Json.Nodes;
using DeskCanvas.Core.Models;

namespace DeskCanvas.Services;

internal static partial class WidgetSettingsSchemaRegistry
{
    // ==================== Launcher ====================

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

        var disp = c.Section("外观与布局");
        disp.Fields.Add(Field("Title", "标题文字", "text", JsonValue.Create(c.GetString("Title", ""))));
        disp.Fields.Add(Field("ShowTitle", "显示顶部标题", "switch", JsonValue.Create(c.GetBool("ShowTitle", false))));
        disp.Fields.Add(Field("LayoutMode", "排列方式", "select",
            JsonValue.Create(c.GetString("LayoutMode", "Grid")),
            options: [("Grid", "图标网格"), ("List", "紧凑列表")]));
        disp.Fields.Add(Field("Columns", "每行列数（0 为自动适应）", "slider",
            JsonValue.Create(c.GetDouble("Columns", 0)), min: 0, max: 12, step: 1, wireInt: true));
        disp.Fields.Add(Field("IconSize", "图标大小 (px)", "slider",
            JsonValue.Create(c.GetDouble("IconSize", 42)), min: 24, max: 72, step: 2, wireInt: true));
        disp.Fields.Add(Field("ShowNames", "显示文件名", "switch", JsonValue.Create(c.GetBool("ShowNames", true))));
        disp.Fields.Add(Field("HideExtensions", "隐藏文件扩展名", "switch", JsonValue.Create(c.GetBool("HideExtensions", false))));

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

        var exp = c.Section("原位展开视图");
        exp.Fields.Add(Field("ExpandedIconSize", "展开态图标大小 (px)", "slider",
            JsonValue.Create(c.GetDouble("ExpandedIconSize", 46)), min: 32, max: 68, step: 2, wireInt: true));
        exp.Fields.Add(Field("ExpandedShowNames", "展开态显示名称", "switch",
            JsonValue.Create(c.GetBool("ExpandedShowNames", true))));
        exp.Fields.Add(Field("ExpandedHideExtensions", "隐藏文件扩展名", "switch",
            JsonValue.Create(c.GetBool("ExpandedHideExtensions", true))));
    }

    // ==================== Lifestyle ====================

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
    }

    private static void BuildPhoto(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "画框相册";

        var src = c.Section("图片来源");
        src.Fields.Add(Field("FolderPath", "相册文件夹", "folder",
            JsonValue.Create(c.GetString("FolderPath", ""))));
        src.Fields.Add(Field("ImagePath", "单张图片路径", "image",
            JsonValue.Create(c.GetString("ImagePath", ""))));

        var disp = c.Section("轮播与显示");
        disp.Fields.Add(Field("FitMode", "缩放模式", "select",
            JsonValue.Create(c.GetString("FitMode", "Fill")),
            options: [("Fill", "铺满裁剪 (Fill)"), ("Fit", "完整适应 (Fit)")]));
        disp.Fields.Add(Field("PlayOrder", "轮播顺序", "select",
            JsonValue.Create(c.GetString("PlayOrder", "Sequential")),
            options: [("Sequential", "顺序播放"), ("Random", "随机播放")]));
        disp.Fields.Add(Field("IntervalSeconds", "轮播间隔 (秒, 0 为手动)", "slider",
            JsonValue.Create(c.GetDouble("IntervalSeconds", 10)),
            min: 0, max: 120, step: 5, wireInt: true));
        disp.Fields.Add(Field("ShowCaption", "显示底部标题与序号", "switch",
            JsonValue.Create(c.GetBool("ShowCaption", false))));

        var inter = c.Section("交互");
        inter.Fields.Add(Field("ClickToNext", "单击切换下一张", "switch",
            JsonValue.Create(c.GetBool("ClickToNext", true))));
        inter.Fields.Add(Field("DoubleClickToOpen", "双击查看原图", "switch",
            JsonValue.Create(c.GetBool("DoubleClickToOpen", true))));
    }

    private static void BuildMap(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "地图";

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
                ("OpenStreetMap", "OpenStreetMap")
            ]));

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
        src.Fields.Add(Field("Category", "语句分类", "select",
            JsonValue.Create(c.GetString("Category", "all")),
            options: [
                ("all", "全部随机"),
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
                ("l", "抖机灵")
            ]));
        src.Fields.Add(Field("RefreshMinutes", "自动刷新间隔 (分钟, 0 为关闭)", "slider",
            JsonValue.Create(c.GetDouble("RefreshMinutes", 30)),
            min: 0, max: 240, step: 5, wireInt: true));

        var ui = c.Section("显示与交互");
        ui.Fields.Add(Field("ShowCategoryBadge", "显示分类标签", "switch",
            JsonValue.Create(c.GetBool("ShowCategoryBadge", true))));
        ui.Fields.Add(Field("ShowSource", "显示出处与作者", "switch",
            JsonValue.Create(c.GetBool("ShowSource", true))));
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
