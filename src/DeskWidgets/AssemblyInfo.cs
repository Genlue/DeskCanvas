using System.Reflection;
using DeskCanvas.Core.Models.Attributes;
using DeskWidgets.Locales;
using DeskWidgets.Models;
using DeskWidgets.Views;

[assembly: AssemblyCompany("DeskCanvas")]
[assembly: AssemblyVersion("1.0.0")]

// 天气 (Weather)
[assembly: WidgetInfo(typeof(WeatherForecastView), typeof(WeatherModel), null, "Widget_WeatherForecast_Title", "Widget_WeatherForecast_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2,4x2,4x4,4x8", category: "WidgetCategory_Weather", LegacySubTypes = "MacOSWeatherForecastView,MacOSWeatherView")]
[assembly: WidgetInfo(typeof(DailyWeatherView), typeof(WeatherModel), null, "Widget_DailyWeather_Title", "Widget_DailyWeather_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_Weather", LegacySubTypes = "MacOSDailyWeatherView")]
[assembly: WidgetInfo(typeof(WeatherDetailsView), typeof(WeatherModel), null, "Widget_WeatherDetails_Title", "Widget_WeatherDetails_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_Weather", LegacySubTypes = "MacOSWeatherDetailsView")]
[assembly: WidgetInfo(typeof(SunriseSunsetView), typeof(WeatherModel), null, "Widget_SunriseSunset_Title", "Widget_SunriseSunset_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_Weather", LegacySubTypes = "MacOSSunriseSunsetView")]
[assembly: WidgetInfo(typeof(MoonPhaseView), typeof(WeatherModel), null, "Widget_MoonPhase_Title", "Widget_MoonPhase_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2,4x2,4x4,8x4,4x8", category: "WidgetCategory_Weather", LegacySubTypes = "MacOSMoonPhaseView")]

// 时钟与日历 (Clock & Calendar)
[assembly: WidgetInfo(typeof(ClockIView), typeof(ClockModel), null, "Widget_ClockI_Title", "Widget_ClockI_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSClockIView,MacOSClockView")]
[assembly: WidgetInfo(typeof(ClockIIView), typeof(ClockModel), null, "Widget_ClockII_Title", "Widget_ClockII_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSClockIIView,MacOSClockDigitalView")]
[assembly: WidgetInfo(typeof(ClockIIIView), typeof(ClockModel), null, "Widget_ClockIII_Title", "Widget_ClockIII_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSClockIIIView,MacOSClockSquareView")]
[assembly: WidgetInfo(typeof(WorldClockView), typeof(WorldClockModel), null, "Widget_WorldClock_Title", "Widget_WorldClock_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSWorldClockView")]
[assembly: WidgetInfo(typeof(CalendarMonthView), typeof(CalendarModel), null, "Widget_Calendar_Title", "Widget_Calendar_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSCalendarMonthView")]
[assembly: WidgetInfo(typeof(CalendarDayView), typeof(CalendarModel), null, "Widget_CalendarDay_Title", "Widget_CalendarDay_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSCalendarDayView")]
[assembly: WidgetInfo(typeof(CalendarScheduleView), typeof(CalendarModel), null, "Widget_CalendarSchedule_Title", "Widget_CalendarSchedule_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4,4x8", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSCalendarScheduleView")]
[assembly: WidgetInfo(typeof(CalendarListView), typeof(CalendarModel), null, "Widget_CalendarList_Title", "Widget_CalendarList_Subtitle", defaultColumns: 4, defaultRows: 4, presetSpans: "4x4,4x8", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSCalendarListView")]
[assembly: WidgetInfo(typeof(TimeProgressView), typeof(TimeProgressModel), null, "Widget_TimeProgress_Title", "Widget_TimeProgress_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_ClockCalendar", LegacySubTypes = "MacOSTimeProgressView")]

// 系统状态 (System Status)
[assembly: WidgetInfo(typeof(ControlCenterView), typeof(ControlCenterModel), null, "Widget_ControlCenter_Title", "Widget_ControlCenter_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_SystemStatus", LegacySubTypes = "MacOSControlCenterView")]
[assembly: WidgetInfo(typeof(MultiDashboardView), typeof(MultiDashboardModel), null, "Widget_MultiDashboard_Title", "Widget_MultiDashboard_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_SystemStatus", LegacySubTypes = "MacOSMultiDashboardView")]
[assembly: WidgetInfo(typeof(StorageView), typeof(StorageModel), null, "Widget_Storage_Title", "Widget_Storage_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_SystemStatus", LegacySubTypes = "MacOSStorageView")]
[assembly: WidgetInfo(typeof(BatteriesView), typeof(BatteriesModel), null, "Widget_Batteries_Title", "Widget_Batteries_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_SystemStatus", LegacySubTypes = "MacOSBatteriesView")]

// 任务效率 (Productivity)
[assembly: WidgetInfo(typeof(RemindersView), typeof(RemindersModel), null, "Widget_Reminders_Title", "Widget_Reminders_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2,4x2,4x4,4x8", category: "WidgetCategory_Productivity", LegacySubTypes = "MacOSRemindersView")]
[assembly: WidgetInfo(typeof(NotesFolderView), typeof(NotesModel), null, "Widget_NotesFolder_Title", "Widget_NotesFolder_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2,4x2,4x4,4x8", category: "WidgetCategory_Productivity", LegacySubTypes = "MacOSNotesFolderView")]
[assembly: WidgetInfo(typeof(NoteSingleView), typeof(NotesModel), null, "Widget_NoteSingle_Title", "Widget_NoteSingle_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2", category: "WidgetCategory_Productivity", LegacySubTypes = "MacOSNoteSingleView")]
[assembly: WidgetInfo(typeof(TimetableView), typeof(TimetableModel), null, "Widget_Timetable_Title", "Widget_Timetable_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4,4x8", category: "WidgetCategory_Productivity", LegacySubTypes = "MacOSTimetableView")]

// 快捷启动 (Launcher)
[assembly: WidgetInfo(typeof(FolderView), typeof(FolderModel), null, "Widget_Folder_Title", "Widget_Folder_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "", category: "WidgetCategory_Launcher", LegacySubTypes = "MacOSFolderView")]
[assembly: WidgetInfo(typeof(BigFolderView), typeof(BigFolderModel), null, "Widget_BigFolder_Title", "Widget_BigFolder_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "", category: "WidgetCategory_Launcher", LegacySubTypes = "MacOSBigFolderView")]

// 媒体与生活 (Lifestyle)
[assembly: WidgetInfo(typeof(MusicView), typeof(MusicModel), null, "Widget_Music_Title", "Widget_Music_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_Lifestyle", LegacySubTypes = "MacOSMusicView")]
[assembly: WidgetInfo(typeof(PhotoView), typeof(PhotoModel), null, "Widget_Photo_Title", "Widget_Photo_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_Lifestyle", LegacySubTypes = "MacOSPhotoView")]
[assembly: WidgetInfo(typeof(MapView), typeof(MapModel), null, "Widget_Map_Title", "Widget_Map_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_Lifestyle", LegacySubTypes = "MacOSMapView")]
[assembly: WidgetInfo(typeof(HitokotoView), typeof(HitokotoModel), null, "Widget_Hitokoto_Title", "Widget_Hitokoto_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x1,2x2,4x2,4x4", category: "WidgetCategory_Lifestyle", LegacySubTypes = "MacOSHitokotoView")]

// 实用工具 (Utilities)
[assembly: WidgetInfo(typeof(ClipboardView), typeof(ClipboardModel), null, "Widget_Clipboard_Title", "Widget_Clipboard_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_Utilities", LegacySubTypes = "MacOSClipboardView")]
[assembly: WidgetInfo(typeof(TranslatorView), typeof(TranslatorModel), null, "Widget_Translator_Title", "Widget_Translator_Subtitle", defaultColumns: 4, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_Utilities", LegacySubTypes = "MacOSTranslatorView")]
[assembly: WidgetInfo(typeof(CalculatorView), typeof(CalculatorModel), null, "Widget_Calculator_Title", "Widget_Calculator_Subtitle", defaultColumns: 2, defaultRows: 2, presetSpans: "2x2,4x2,4x4", category: "WidgetCategory_Utilities", LegacySubTypes = "MacOSCalculatorView")]

[assembly: Locale(typeof(Locale), "DeskCanvas", "M18.71 19.5c-.83 1.24-1.71 2.45-3.05 2.47-1.34.03-1.77-.79-3.29-.79-1.53 0-2 .77-3.27.82-1.31.05-2.3-1.32-3.14-2.53C4.25 17 2.94 12.45 4.7 9.39c.87-1.52 2.43-2.48 4.12-2.51 1.28-.02 2.5.87 3.29.87.78 0 2.26-1.07 3.81-.91.65.03 2.47.26 3.64 1.98-.09.06-2.17 1.28-2.15 3.81.03 3.02 2.65 4.03 2.68 4.04-.03.07-.42 1.44-1.38 2.83M13 3.5c.73-.83 1.94-1.46 2.94-1.5.13 1.17-.34 2.35-1.04 3.19-.69.85-1.83 1.51-2.95 1.42-.15-1.15.41-2.35 1.05-3.11z")]
