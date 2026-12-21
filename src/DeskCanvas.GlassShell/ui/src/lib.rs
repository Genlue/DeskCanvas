mod ipc;
mod pages_calendar;
mod pages_clipboard;
mod pages_clock;
mod pages_control_center_editor;
mod pages_gallery;
mod pages_maps;
mod pages_notes;
mod pages_onboarding;
mod pages_reminders;
mod pages_schedule;
mod pages_system;
mod pages_weather;
mod ui_helpers;

use leptos::prelude::*;
use leptos::task::spawn_local;
use serde_json::Value;
use wasm_bindgen::prelude::*;

use glass_design::prelude::*;

use ipc::{
    close_window, get_launch_context, hold_menu_focus, ipc_call, minimize_window, resize_window,
    show_window, toggle_maximize_window, GalleryCatalogResult, LaunchContext, MenuActionsResult,
    ResizeWidgetResult, ScreensListResult, SettingsSnapshot, WidgetSchemaField, WidgetSchemaResult,
};
use pages_calendar::CalendarPage;
use pages_clipboard::ClipboardPage;
use pages_clock::ClockPage;
use pages_control_center_editor::ControlCenterCanvasEditor;
use pages_gallery::GalleryPage;
use pages_maps::MapsPage;
use pages_notes::NotesPage;
use pages_onboarding::OnboardingShell;
use pages_reminders::RemindersPage;
use pages_schedule::SchedulePage;
use pages_weather::WeatherPage;
use pages_system::{
    AboutPage, AdvancedPage, AppearancePage, GeneralPage, MultiScreenPage, ProfilesPage,
    SpotlightPage,
};
use ui_helpers::{GlassContextMenuHost, GlassContextMenuState, SettingRow, ValueSlider};

#[wasm_bindgen(inline_js = "export function set_shell_mode(m) { document.documentElement.setAttribute('data-shell-mode', m); } export function get_shell_theme() { try { return localStorage.getItem('dc_shell_theme') || 'system'; } catch (_) { return 'system'; } } export function set_shell_theme(m) { try { localStorage.setItem('dc_shell_theme', m); } catch (_) {} } export function dc_prefers_dark() { try { return !!(window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches); } catch (_) { return false; } } export function dc_set_root_var(k, v) { document.documentElement.style.setProperty(k, v); }")]
extern "C" {
    fn set_shell_mode(mode: &str);
    fn get_shell_theme() -> String;
    pub(crate) fn set_shell_theme(mode: &str);
    pub(crate) fn dc_prefers_dark() -> bool;
    fn dc_set_root_var(key: &str, val: &str);
}

#[derive(Clone, Copy)]
struct HostAccent(RwSignal<Option<String>>);

fn parse_hex_rgb(hex: &str) -> Option<(u8, u8, u8)> {
    let h = hex.trim().trim_start_matches('#');
    if h.len() == 6 {
        let r = u8::from_str_radix(&h[0..2], 16).ok()?;
        let g = u8::from_str_radix(&h[2..4], 16).ok()?;
        let b = u8::from_str_radix(&h[4..6], 16).ok()?;
        Some((r, g, b))
    } else if h.len() == 3 {
        let r = u8::from_str_radix(&h[0..1], 16).ok()? * 17;
        let g = u8::from_str_radix(&h[1..2], 16).ok()? * 17;
        let b = u8::from_str_radix(&h[2..3], 16).ok()? * 17;
        Some((r, g, b))
    } else {
        None
    }
}

fn mix_channel(a: u8, b: u8, t: f64) -> u8 {
    ((a as f64) * (1.0 - t) + (b as f64) * t).round().clamp(0.0, 255.0) as u8
}

fn apply_accent_css(hex: &str, is_dark: bool) {
    let Some((r, g, b)) = parse_hex_rgb(hex) else {
        return;
    };
    let (hr, hg, hb) = if is_dark {
        (mix_channel(r, 255, 0.14), mix_channel(g, 255, 0.14), mix_channel(b, 255, 0.14))
    } else {
        (mix_channel(r, 0, 0.12), mix_channel(g, 0, 0.12), mix_channel(b, 0, 0.12))
    };
    let lum = (0.299 * r as f64 + 0.587 * g as f64 + 0.114 * b as f64) / 255.0;
    let text_on = if lum > 0.62 { "#141518" } else { "#ffffff" };
    let soft_a = if is_dark { 0.22 } else { 0.14 };
    let ring_a = if is_dark { 0.42 } else { 0.30 };

    dc_set_root_var("--accent", &format!("rgb({r}, {g}, {b})"));
    dc_set_root_var("--accent-hover", &format!("rgb({hr}, {hg}, {hb})"));
    dc_set_root_var("--accent-soft", &format!("rgba({r}, {g}, {b}, {soft_a})"));
    dc_set_root_var("--accent-ring", &format!("rgba({r}, {g}, {b}, {ring_a})"));
    dc_set_root_var("--accent-rgb", &format!("{r} {g} {b}"));
    dc_set_root_var("--text-on-accent", text_on);
}

#[wasm_bindgen(start)]
pub fn start() {
    glass_design::bootstrap(App);
}

/// 仅同步宿主界面强调色（零内存泄漏，不调用 `Box::leak`）；深浅模式独立于桌面小组件。
fn apply_host_theme(host_accent: Option<HostAccent>, s: &SettingsSnapshot) {
    if let Some(ha) = host_accent {
        let next = s
            .theme
            .host_accent_color
            .as_deref()
            .map(str::trim)
            .filter(|v| !v.is_empty())
            .map(|v| v.to_string());
        if ha.0.get_untracked() != next {
            ha.0.set(next);
        }
    }
}

#[component]
fn App() -> impl IntoView {
    let ctx_menu = GlassContextMenuState::new();
    provide_context(ctx_menu);

    let host_accent = HostAccent(RwSignal::new(None));
    provide_context(host_accent);

    if let Some(t) = use_context::<Theme>() {
        let saved = match get_shell_theme().as_str() {
            "dark" => ThemeMode::Dark,
            "light" => ThemeMode::Light,
            _ => ThemeMode::System,
        };
        t.set_mode(saved);

        Effect::new(move |_| {
            let mode = t.mode.get();
            if let Some(hex) = host_accent.0.get() {
                let is_dark = match mode {
                    ThemeMode::Dark => true,
                    ThemeMode::Light => false,
                    ThemeMode::System => dc_prefers_dark(),
                };
                apply_accent_css(&hex, is_dark);
            }
        });
    }

    let ctx = RwSignal::new(None::<LaunchContext>);

    spawn_local(async move {
        let launch = get_launch_context().await;
        set_shell_mode(launch.mode.as_str());
        ctx.set(Some(launch));
    });

    let on_accent = Callback::new(move |hex: Option<String>| {
        let cleaned = hex.as_deref().map(str::trim).filter(|v| !v.is_empty()).map(|v| v.to_string());
        if host_accent.0.get_untracked() != cleaned {
            host_accent.0.set(cleaned);
        }
    });

    view! {
        {move || match ctx.get() {
            None => view! { <div style="width:100vw;height:100vh;" /> }.into_any(),
            Some(launch) => match launch.mode.as_str() {
                "context-menu" => view! { <ContextMenuShell launch=launch /> }.into_any(),
                "widget-settings" => view! { <WidgetSettingsShell launch=launch /> }.into_any(),
                "native-app" => view! { <NativeAppShell launch=launch /> }.into_any(),
                "onboarding" => view! { <OnboardingShell on_accent=on_accent /> }.into_any(),
                _ => view! { <SettingsShell launch=launch /> }.into_any(),
            },
        }}
        <GlassContextMenuHost />
    }
}

fn category_icon(key: &str) -> IconName {
    match key {
        "WidgetCategory_ClockCalendar" => IconName::CLOCK,
        "WidgetCategory_Weather" => IconName::CLOUD,
        "WidgetCategory_SystemStatus" => IconName::SLIDERS,
        "WidgetCategory_Productivity" => IconName::SQUARE_CHECK,
        "WidgetCategory_Launcher" => IconName::FOLDER_OPEN,
        "WidgetCategory_Lifestyle" => IconName::SPARKLES,
        "WidgetCategory_Utilities" => IconName::PUZZLE,
        "WidgetCategory_Container" => IconName::LAYERS,
        _ => IconName::LAYOUT_GRID,
    }
}

#[component]
fn SettingsShell(launch: LaunchContext) -> impl IntoView {
    let host_accent = use_context::<HostAccent>();
    let initial_page = match launch.page.as_deref() {
        Some("general") => "general",
        Some("appearance") => "appearance",
        Some("spotlight") => "spotlight",
        Some("multiscreen") => "multiscreen",
        Some("advanced") => "advanced",
        Some("profiles") => "profiles",
        Some("about") => "about",
        Some("gallery") => "gallery",
        _ => "appearance",
    };

    let active_page = RwSignal::new(initial_page.to_string());
    let active_gallery_cat = RwSignal::new("all".to_string());
    let nav_hidden = RwSignal::new(false);

    let settings = RwSignal::new(SettingsSnapshot::default());
    let catalog = RwSignal::new(GalleryCatalogResult::default());
    let screens = RwSignal::new(ScreensListResult::default());
    let connected = RwSignal::new(false);
    let conn_error = RwSignal::new(Option::<String>::None);
    let shown = RwSignal::new(false);
    let today_day = js_sys::Date::new_0().get_date().to_string();

    let reload_all = Callback::new(move |_| {
        spawn_local(async move {
            match ipc_call::<SettingsSnapshot>("settings.get", serde_json::json!({})).await {
                Ok(s) => {
                    apply_host_theme(host_accent, &s);
                    settings.set(s);
                    connected.set(true);
                    conn_error.set(None);
                }
                Err(e) => {
                    connected.set(false);
                    conn_error.set(Some(e));
                }
            }
            if !shown.get_untracked() {
                shown.set(true);
                show_window().await;
            }
            if let Ok(cat) = ipc_call::<GalleryCatalogResult>("gallery.list", serde_json::json!({})).await {
                catalog.set(cat);
            }
            if let Ok(sc) = ipc_call::<ScreensListResult>("screens.list", serde_json::json!({})).await {
                screens.set(sc);
            }
        });
    });

    let refresh_screens = Callback::new(move |_| {
        spawn_local(async move {
            if let Ok(sc) = ipc_call::<ScreensListResult>("screens.refresh", serde_json::json!({})).await {
                screens.set(sc);
            }
        });
    });

    reload_all.run(());

    Effect::new(move |_| {
        let s = settings.get();
        apply_host_theme(host_accent, &s);
    });

    let patch_settings = Callback::new(move |patch: Value| {
        spawn_local(async move {
            match ipc_call::<SettingsSnapshot>("settings.patch", patch).await {
                Ok(updated) => settings.set(updated),
                Err(e) => {
                    toast_with(format!("保存失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let on_close = Callback::new(|_| spawn_local(close_window()));
    let on_min = Callback::new(|_| spawn_local(minimize_window()));
    let on_zoom = Callback::new(|_| spawn_local(toggle_maximize_window()));

    view! {
        <AppShell nav_hidden=Signal::derive(move || nav_hidden.get())>
            <Toolbar>
                <ToolbarChrome>
                    <TrafficLights on_close=on_close on_minimize=on_min on_zoom=on_zoom />
                    <Capsule size=CapsuleSize::Round class="l-chrome__toggle">
                        <IconButton
                            icon=IconName::PANEL_LEFT
                            label="展开或收起侧边栏"
                            on_click=Callback::new(move |_| nav_hidden.update(|v| *v = !*v))
                        />
                    </Capsule>
                </ToolbarChrome>
                <ToolbarLead>
                    <ToolbarTitle title="DeskCanvas" subtitle="桌面小组件与设置中心" />
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        <Capsule size=CapsuleSize::Round>
                            <ThemeToggle
                                on_change=Callback::new(move |mode: ThemeMode| {
                                    let m = match mode {
                                        ThemeMode::Light => "light",
                                        ThemeMode::Dark => "dark",
                                        ThemeMode::System => "system",
                                    };
                                    set_shell_theme(m);
                                })
                            />
                        </Capsule>
                        <Capsule size=CapsuleSize::Round>
                            <IconButton
                                icon=IconName::REFRESH_CW
                                label="刷新桌面组件"
                                on_click=Callback::new(move |_| {
                                    refresh_screens.run(());
                                    spawn_local(async move {
                                        match ipc_call::<Value>(
                                            "menu.execute",
                                            serde_json::json!({ "action": "refresh_widgets" }),
                                        )
                                        .await
                                        {
                                            Ok(_) => { toast_with("已刷新桌面组件", Tone::Success, None); }
                                            Err(e) => { toast_with(format!("刷新失败：{e}"), Tone::Danger, None); }
                                        }
                                    });
                                })
                            />
                        </Capsule>
                        <Capsule size=CapsuleSize::Round>
                            <button
                                type="button"
                                title="退出 DeskCanvas"
                                aria-label="退出 DeskCanvas"
                                style="width:32px;height:32px;display:inline-flex;align-items:center;justify-content:center;border:none;background:transparent;color:inherit;cursor:pointer;padding:0;border-radius:999px;"
                                on:click=move |_| {
                                    spawn_local(async move {
                                        let _ = ipc_call::<Value>(
                                            "menu.execute",
                                            serde_json::json!({ "action": "exit" }),
                                        )
                                        .await;
                                        close_window().await;
                                    });
                                }
                            >
                                <svg
                                    width="15"
                                    height="15"
                                    viewBox="0 0 24 24"
                                    fill="none"
                                    stroke="currentColor"
                                    stroke-width="1.9"
                                    stroke-linecap="round"
                                    stroke-linejoin="round"
                                    aria-hidden="true"
                                >
                                    <path d="M12 2v10" />
                                    <path d="M18.4 6.6a9 9 0 1 1-12.77.04" />
                                </svg>
                            </button>
                        </Capsule>
                    </Cluster>
                </ToolbarPills>
            </Toolbar>

            <NavColumn>
                {move || {
                    let sub = if connected.get() {
                        format!("方案：{}", settings.get().general.active_profile)
                    } else if conn_error.get().is_some() {
                        "未连接到宿主进程".to_string()
                    } else {
                        "正在连接宿主…".to_string()
                    };
                    view! {
                        <NavInfo
                            app_icon=true
                            avatar="/app-icon.ico"
                            title="DeskCanvas"
                            subtitle=sub
                        />
                    }
                }}

                // ── Section 1: 系统设置（严格按原软件 7 页顺序） ──
                <NavGroup>
                    <NavSection label="系统设置" />
                    <NavItem
                        label="常规"
                        icon=IconName::SETTINGS
                        selected=Signal::derive(move || active_page.get() == "general")
                        on_click=Callback::new(move |_| active_page.set("general".to_string()))
                    />
                    <NavItem
                        label="外观"
                        icon=IconName::PALETTE
                        selected=Signal::derive(move || active_page.get() == "appearance")
                        on_click=Callback::new(move |_| active_page.set("appearance".to_string()))
                    />
                    <NavItem
                        label="焦点搜索"
                        icon=IconName::SEARCH
                        selected=Signal::derive(move || active_page.get() == "spotlight")
                        on_click=Callback::new(move |_| active_page.set("spotlight".to_string()))
                    />
                    <NavItem
                        label="多屏管理"
                        icon=IconName::MONITOR
                        selected=Signal::derive(move || active_page.get() == "multiscreen")
                        on_click=Callback::new(move |_| {
                            active_page.set("multiscreen".to_string());
                            refresh_screens.run(());
                        })
                    />
                    <NavItem
                        label="高级"
                        icon=IconName::SLIDERS
                        selected=Signal::derive(move || active_page.get() == "advanced")
                        on_click=Callback::new(move |_| active_page.set("advanced".to_string()))
                    />
                    <NavItem
                        label="配置方案"
                        icon=IconName::LAYERS
                        selected=Signal::derive(move || active_page.get() == "profiles")
                        on_click=Callback::new(move |_| active_page.set("profiles".to_string()))
                    />
                    <NavItem
                        label="关于"
                        icon=IconName::INFO
                        selected=Signal::derive(move || active_page.get() == "about")
                        on_click=Callback::new(move |_| active_page.set("about".to_string()))
                    />
                </NavGroup>

                // ── 独立原生应用入口（点击在独立窗口打开，不嵌入设置页） ──
                <NavGroup>
                    <NavSection label="原生应用" />
                    <div class="dc-mac-dock">
                        <button
                            class="dc-mac-app-btn"
                            title="备忘录（独立窗口）"
                            on:click=move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openNativeApp", serde_json::json!({ "app": "notes" })).await;
                                });
                            }
                        >
                            <span class="dc-mac-squircle dc-mac-ico-notes">
                                <svg viewBox="0 0 36 36" width="34" height="34">
                                    <rect width="36" height="36" rx="9" fill="#FFFDF6"/>
                                    <path d="M0 9C0 4.03 4.03 0 9 0H27C31.97 0 36 4.03 36 9V11H0V9Z" fill="#FFCC00"/>
                                    <line x1="6" y1="17" x2="30" y2="17" stroke="#D6D1C4" stroke-width="1.2"/>
                                    <line x1="6" y1="23" x2="30" y2="23" stroke="#D6D1C4" stroke-width="1.2"/>
                                    <line x1="6" y1="29" x2="22" y2="29" stroke="#D6D1C4" stroke-width="1.2"/>
                                </svg>
                            </span>
                            <span class="dc-mac-app-lbl">"备忘录"</span>
                        </button>
                        <button
                            class="dc-mac-app-btn"
                            title="提醒事项（独立窗口）"
                            on:click=move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openNativeApp", serde_json::json!({ "app": "reminders" })).await;
                                });
                            }
                        >
                            <span class="dc-mac-squircle dc-mac-ico-reminders">
                                <svg viewBox="0 0 36 36" width="34" height="34">
                                    <rect width="36" height="36" rx="9" fill="#FFFFFF"/>
                                    <circle cx="9.5" cy="11" r="2.4" fill="#007AFF"/>
                                    <rect x="14.5" y="9.8" width="14.5" height="2.4" rx="1.2" fill="#C7C7CC"/>
                                    <circle cx="9.5" cy="18" r="2.4" fill="#FF3B30"/>
                                    <rect x="14.5" y="16.8" width="14.5" height="2.4" rx="1.2" fill="#C7C7CC"/>
                                    <circle cx="9.5" cy="25" r="2.4" fill="#FF9500"/>
                                    <rect x="14.5" y="23.8" width="14.5" height="2.4" rx="1.2" fill="#C7C7CC"/>
                                </svg>
                            </span>
                            <span class="dc-mac-app-lbl">"提醒事项"</span>
                        </button>
                        <button
                            class="dc-mac-app-btn"
                            title="日历（独立窗口）"
                            on:click=move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openNativeApp", serde_json::json!({ "app": "calendar" })).await;
                                });
                            }
                        >
                            <span class="dc-mac-squircle dc-mac-ico-calendar">
                                <svg viewBox="0 0 36 36" width="34" height="34">
                                    <rect width="36" height="36" rx="9" fill="#FFFFFF"/>
                                    <path d="M0 9C0 4.03 4.03 0 9 0H27C31.97 0 36 4.03 36 9V11.5H0V9Z" fill="#FF3B30"/>
                                    <text x="18" y="27.5" text-anchor="middle" font-size="15" font-weight="700" fill="#1C1C1E" font-family="-apple-system,Segoe UI,sans-serif">{today_day.clone()}</text>
                                </svg>
                            </span>
                            <span class="dc-mac-app-lbl">"日历"</span>
                        </button>
                        <button
                            class="dc-mac-app-btn"
                            title="时钟（独立窗口）"
                            on:click=move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openNativeApp", serde_json::json!({ "app": "clock" })).await;
                                });
                            }
                        >
                            <span class="dc-mac-squircle dc-mac-ico-clock">
                                <svg viewBox="0 0 36 36" width="34" height="34">
                                    <rect width="36" height="36" rx="9" fill="#1C1C1E"/>
                                    <circle cx="18" cy="18" r="13" fill="#FFFFFF"/>
                                    <line x1="18" y1="18" x2="18" y2="10.5" stroke="#1C1C1E" stroke-width="2.1" stroke-linecap="round"/>
                                    <line x1="18" y1="18" x2="23.5" y2="20.5" stroke="#1C1C1E" stroke-width="1.7" stroke-linecap="round"/>
                                    <line x1="18" y1="20.5" x2="13.5" y2="13.5" stroke="#FF9500" stroke-width="1.2" stroke-linecap="round"/>
                                    <circle cx="18" cy="18" r="1.6" fill="#FF9500"/>
                                </svg>
                            </span>
                            <span class="dc-mac-app-lbl">"时钟"</span>
                        </button>
                        <button
                            class="dc-mac-app-btn"
                            title="课程表（独立窗口）"
                            on:click=move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openNativeApp", serde_json::json!({ "app": "schedule" })).await;
                                });
                            }
                        >
                            <span class="dc-mac-squircle dc-mac-ico-schedule">
                                <svg viewBox="0 0 36 36" width="34" height="34">
                                    <rect width="36" height="36" rx="9" fill="#FFFFFF"/>
                                    <path d="M0 9C0 4.03 4.03 0 9 0H27C31.97 0 36 4.03 36 9V11H0V9Z" fill="#007AFF"/>
                                    <rect x="6" y="15" width="7" height="5" rx="1.5" fill="#34C759"/>
                                    <rect x="14.5" y="15" width="7" height="5" rx="1.5" fill="#FF9500"/>
                                    <rect x="23" y="15" width="7" height="5" rx="1.5" fill="#AF52DE"/>
                                    <rect x="6" y="22.5" width="7" height="7" rx="1.5" fill="#007AFF"/>
                                    <rect x="14.5" y="22.5" width="15.5" height="7" rx="1.5" fill="#5AC8FA"/>
                                </svg>
                            </span>
                            <span class="dc-mac-app-lbl">"课程表"</span>
                        </button>
                        <button
                            class="dc-mac-app-btn"
                            title="天气（独立窗口）"
                            on:click=move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openNativeApp", serde_json::json!({ "app": "weather" })).await;
                                });
                            }
                        >
                            <span class="dc-mac-squircle dc-mac-ico-weather">
                                <svg viewBox="0 0 36 36" width="34" height="34">
                                    <defs>
                                        <linearGradient id="dc-w-sky" x1="0" y1="0" x2="0" y2="1">
                                            <stop offset="0%" stop-color="#1D8BF8"/>
                                            <stop offset="100%" stop-color="#64C4FF"/>
                                        </linearGradient>
                                    </defs>
                                    <rect width="36" height="36" rx="9" fill="url(#dc-w-sky)"/>
                                    <circle cx="22.5" cy="13.5" r="5.5" fill="#FFD60A"/>
                                    <path d="M10.5 26H24.5C27 26 29 24.1 29 21.8C29 19.6 27.3 17.8 25.1 17.6C24.3 14.9 21.8 13 18.8 13C15.4 13 12.6 15.6 12.3 18.9C10.1 19.3 8.5 21.1 8.5 23.3C8.5 24.8 9.4 26 10.5 26Z" fill="#FFFFFF" fill-opacity="0.94"/>
                                </svg>
                            </span>
                            <span class="dc-mac-app-lbl">"天气"</span>
                        </button>
                        <button
                            class="dc-mac-app-btn"
                            title="地图（独立窗口）"
                            on:click=move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openNativeApp", serde_json::json!({ "app": "maps" })).await;
                                });
                            }
                        >
                            <span class="dc-mac-squircle dc-mac-ico-maps">
                                <svg viewBox="0 0 36 36" width="34" height="34">
                                    <rect width="36" height="36" rx="9" fill="#EBF2E4"/>
                                    <path d="M0 24L36 10V17L0 31Z" fill="#FFD60A"/>
                                    <path d="M16 0H22V36H16Z" fill="#FFFFFF"/>
                                    <path d="M23 0H36V13H23Z" fill="#8AD2FF" fill-opacity="0.75"/>
                                    <path d="M0 0H14V14H0Z" fill="#6BD46B" fill-opacity="0.85"/>
                                    <circle cx="19" cy="18" r="6.2" fill="#007AFF" stroke="#FFFFFF" stroke-width="1.8"/>
                                    <path d="M19 14.6L21.8 20.6L19 19.2L16.2 20.6Z" fill="#FFFFFF"/>
                                </svg>
                            </span>
                            <span class="dc-mac-app-lbl">"地图"</span>
                        </button>
                        <button
                            class="dc-mac-app-btn"
                            title="剪贴板（独立窗口）"
                            on:click=move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openNativeApp", serde_json::json!({ "app": "clipboard" })).await;
                                });
                            }
                        >
                            <span class="dc-mac-squircle dc-mac-ico-clipboard">
                                <svg viewBox="0 0 36 36" width="34" height="34">
                                    <defs>
                                        <linearGradient id="dc-cb-bg" x1="0" y1="0" x2="1" y2="1">
                                            <stop offset="0%" stop-color="#5E5CE6"/>
                                            <stop offset="100%" stop-color="#0A84FF"/>
                                        </linearGradient>
                                    </defs>
                                    <rect width="36" height="36" rx="9" fill="url(#dc-cb-bg)"/>
                                    <rect x="9" y="9" width="18" height="21" rx="3.5" fill="#FFFFFF" fill-opacity="0.95"/>
                                    <rect x="13.5" y="6.5" width="9" height="4.5" rx="2" fill="#D1D1D6"/>
                                    <rect x="12.5" y="15" width="11" height="2" rx="1" fill="#007AFF" fill-opacity="0.65"/>
                                    <rect x="12.5" y="19.5" width="11" height="2" rx="1" fill="#8E8E93" fill-opacity="0.55"/>
                                    <rect x="12.5" y="24" width="7.5" height="2" rx="1" fill="#8E8E93" fill-opacity="0.55"/>
                                </svg>
                            </span>
                            <span class="dc-mac-app-lbl">"剪贴板"</span>
                        </button>
                    </div>
                </NavGroup>

                // ── Section 3: 小组件库（严格按原软件 全部组件 + 8 大分类） ──
                <NavGroup>
                    <NavSection label="小组件库" />
                    <NavItem
                        label="全部组件"
                        icon=IconName::LAYOUT_GRID
                        selected=Signal::derive(move || active_page.get() == "gallery" && active_gallery_cat.get() == "all")
                        on_click=Callback::new(move |_| {
                            active_gallery_cat.set("all".to_string());
                            active_page.set("gallery".to_string());
                        })
                    />
                    {move || {
                        catalog.get().categories.into_iter().map(|cat| {
                            let k_act = cat.key.clone();
                            let k_set = cat.key.clone();
                            let icon = category_icon(&cat.key);
                            view! {
                                <NavItem
                                    label=cat.label
                                    icon=icon
                                    selected=Signal::derive(move || {
                                        active_page.get() == "gallery" && active_gallery_cat.get() == k_act
                                    })
                                    on_click=Callback::new(move |_| {
                                        active_gallery_cat.set(k_set.clone());
                                        active_page.set("gallery".to_string());
                                    })
                                />
                            }
                        }).collect_view()
                    }}
                </NavGroup>
            </NavColumn>

            <Main>
                <ScrollArea>
                    <Stack>
                        {move || conn_error.get().map(|err| view! {
                            <Card>
                                <div style="padding:14px 16px;display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;">
                                    <InlineMessage
                                        tone=Tone::Danger
                                        title="无法连接到 DeskCanvas 宿主进程"
                                        description=err
                                    />
                                    <Button
                                        label="重新连接"
                                        icon=IconName::REFRESH_CW
                                        variant=ButtonVariant::Primary
                                        size=Size::Sm
                                        on_click=Callback::new(move |_| reload_all.run(()))
                                    />
                                </div>
                            </Card>
                        })}
                        {move || match active_page.get().as_str() {
                            "general" => view! { <GeneralPage settings=settings patch=patch_settings /> }.into_any(),
                            "appearance" => view! { <AppearancePage settings=settings patch=patch_settings /> }.into_any(),
                            "spotlight" => view! { <SpotlightPage settings=settings patch=patch_settings /> }.into_any(),
                            "multiscreen" => view! { <MultiScreenPage screens=screens on_refresh=refresh_screens /> }.into_any(),
                            "advanced" => view! {
                                <AdvancedPage
                                    settings=settings
                                    patch=patch_settings
                                    on_go_multiscreen=Callback::new(move |_| {
                                        active_page.set("multiscreen".to_string());
                                        refresh_screens.run(());
                                    })
                                />
                            }.into_any(),
                            "profiles" => view! { <ProfilesPage settings=settings on_reload=reload_all /> }.into_any(),
                            "about" => view! { <AboutPage settings=settings /> }.into_any(),
                            "gallery" => view! {
                                <GalleryPage
                                    catalog=catalog
                                    screens=screens
                                    active_category=active_gallery_cat
                                    on_placed=refresh_screens
                                />
                            }.into_any(),
                            _ => view! { <AppearancePage settings=settings patch=patch_settings /> }.into_any(),
                        }}
                    </Stack>
                </ScrollArea>
                <div class="c-topveil"></div>
            </Main>
        </AppShell>
    }
}

// ============================================================================
// Standalone Native App Window (Notes / Reminders / Calendar / Clock)
// Each native app renders its own genuine GlassDesign <AppShell> + <Toolbar>
// so window dragging, glass chrome, sidebar collapse, and topveil work natively.
// ============================================================================

#[component]
fn NativeAppShell(launch: LaunchContext) -> impl IntoView {
    let host_accent = use_context::<HostAccent>();
    let app_id = launch.page.clone().unwrap_or_else(|| "notes".to_string());

    spawn_local(async move {
        if let Ok(s) = ipc_call::<SettingsSnapshot>("settings.get", serde_json::json!({})).await {
            apply_host_theme(host_accent, &s);
        }
        show_window().await;
    });

    match app_id.as_str() {
        "reminders" => view! { <RemindersPage /> }.into_any(),
        "calendar" => view! { <CalendarPage /> }.into_any(),
        "clock" => view! { <ClockPage /> }.into_any(),
        "schedule" => view! { <SchedulePage /> }.into_any(),
        "weather" => view! { <WeatherPage /> }.into_any(),
        "maps" => view! { <MapsPage /> }.into_any(),
        "clipboard" => view! { <ClipboardPage /> }.into_any(),
        _ => view! { <NotesPage /> }.into_any(),
    }
}

// ============================================================================
// Widget Settings Window (37 Widgets · Full Chinese Sectioned Schema)
// ============================================================================

fn value_as_option_string(v: &Value) -> String {
    match v {
        Value::String(s) => s.clone(),
        Value::Number(n) => n.to_string(),
        Value::Bool(b) => b.to_string(),
        _ => String::new(),
    }
}

fn encode_option_value(raw: String, wire_int: bool) -> Value {
    if wire_int {
        if let Ok(n) = raw.parse::<i64>() {
            return serde_json::json!(n);
        }
    }
    Value::String(raw)
}

fn render_widget_field(
    f: WidgetSchemaField,
    save_field: Callback<(String, Value)>,
    save_fields: Callback<serde_json::Map<String, Value>>,
) -> AnyView {
    let key = f.key.clone();
    let label = f.label.clone();
    let hint = f.hint.unwrap_or_default();
    let placeholder = f.placeholder.unwrap_or_default();
    let wire_int = f.wire_int;

    let wrap_row = |wide: bool, inner: AnyView| -> AnyView {
        view! {
            <SettingRow label=label tip=hint wide=wide>{inner}</SettingRow>
        }
        .into_any()
    };

    match f.kind.as_str() {
        "switch" | "bool" => {
            let cur = f.value.as_bool().unwrap_or(false);
            let live_val = RwSignal::new(cur);
            let ctrl = view! {
                <Switch
                    checked=Signal::derive(move || live_val.get())
                    on_change=Callback::new(move |v| {
                        live_val.set(v);
                        save_field.run((key.clone(), Value::Bool(v)));
                    })
                />
            }
            .into_any();
            wrap_row(false, ctrl)
        }
        "segmented" => {
            let cur = value_as_option_string(&f.value);
            let live_val = RwSignal::new(cur);
            let opts: Vec<SegmentedOption> = f
                .options
                .into_iter()
                .map(|o| SegmentedOption::new(o.value, o.label))
                .collect();
            let ctrl = view! {
                <Segmented
                    options=opts
                    value=Signal::derive(move || live_val.get())
                    on_change=Callback::new(move |v: String| {
                        live_val.set(v.clone());
                        save_field.run((key.clone(), encode_option_value(v, wire_int)));
                    })
                />
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "select" => {
            let cur = value_as_option_string(&f.value);
            let live_val = RwSignal::new(cur);
            let opts: Vec<SelectOption> = f
                .options
                .into_iter()
                .map(|o| SelectOption::new(o.value, o.label))
                .collect();
            let ctrl = view! {
                <Select
                    options=opts
                    value=Signal::derive(move || live_val.get())
                    on_change=Callback::new(move |v: String| {
                        live_val.set(v.clone());
                        save_field.run((key.clone(), encode_option_value(v, wire_int)));
                    })
                />
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "slider" => {
            let min = f.min.unwrap_or(0.0);
            let max = f.max.unwrap_or(100.0);
            let step = f.step.unwrap_or(1.0);
            let unit = f.unit.unwrap_or_default();
            let cur = f.value.as_f64().unwrap_or(min);
            let live_val = RwSignal::new(cur);
            let ctrl = view! {
                <ValueSlider
                    value=Signal::derive(move || live_val.get())
                    min=min
                    max=max
                    step=step
                    unit=unit
                    on_change=Callback::new(move |v: f64| {
                        live_val.set(v);
                        let payload = if wire_int {
                            serde_json::json!(v.round() as i64)
                        } else {
                            serde_json::json!(v)
                        };
                        save_field.run((key.clone(), payload));
                    })
                />
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "number" => {
            let min = f.min.unwrap_or(-10000.0);
            let max = f.max.unwrap_or(10000.0);
            let step = f.step.unwrap_or(1.0);
            let cur = f.value.as_f64().unwrap_or(0.0);
            let live_val = RwSignal::new(cur);
            let ctrl = view! {
                <NumberField
                    value=Signal::derive(move || live_val.get())
                    min=min
                    max=max
                    step=step
                    on_change=Callback::new(move |v: f64| {
                        live_val.set(v);
                        let payload = if wire_int {
                            serde_json::json!(v.round() as i64)
                        } else {
                            serde_json::json!(v)
                        };
                        save_field.run((key.clone(), payload));
                    })
                />
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "color" => {
            let cur = f.value.as_str().unwrap_or("#007AFF").to_string();
            let live_val = RwSignal::new(cur);
            let ctrl = view! {
                <ColorWell
                    value=Signal::derive(move || live_val.get())
                    show_hex=true
                    on_change=Callback::new(move |v: String| {
                        live_val.set(v.clone());
                        save_field.run((key.clone(), Value::String(v)));
                    })
                />
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "control-center-canvas" => {
            view! {
                <ControlCenterCanvasEditor
                    initial_value=f.value.clone()
                    save_field=save_field
                />
            }
            .into_any()
        }
        "multiline" => {
            let val_sig = RwSignal::new(f.value.as_str().unwrap_or_default().to_string());
            let ctrl = view! {
                <div class="dc-textarea-wrap">
                    <textarea
                        class="dc-textarea"
                        placeholder=placeholder
                        prop:value=move || val_sig.get()
                        on:input=move |ev| val_sig.set(event_target_value(&ev))
                    />
                    <div style="display:flex;justify-content:flex-end;">
                        <Button
                            label="应用"
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                save_field.run((key.clone(), Value::String(val_sig.get_untracked())));
                            })
                        />
                    </div>
                </div>
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "folder" => {
            #[derive(serde::Deserialize, Default)]
            struct PickFolderResp {
                #[serde(default)]
                picked: bool,
                #[serde(default)]
                path: String,
            }
            let val_sig = RwSignal::new(f.value.as_str().unwrap_or_default().to_string());
            let key_pick = key.clone();
            let key_clear = key.clone();
            let key_apply = key.clone();
            let ctrl = view! {
                <div class="dc-field-row" style="gap:6px;">
                    <div class="dc-field-grow">
                        <Field
                            value=Signal::derive(move || val_sig.get())
                            placeholder="未选择目录（留空则使用拖入固定模式）"
                            on_input=Callback::new(move |v| val_sig.set(v))
                        />
                    </div>
                    <Button
                        label="选择目录"
                        icon=IconName::FOLDER_OPEN
                        variant=ButtonVariant::Primary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            let k = key_pick.clone();
                            spawn_local(async move {
                                if let Ok(res) = ipc_call::<PickFolderResp>(
                                    "system.pickFolder",
                                    serde_json::json!({ "title": "选择要监听的本地目录" }),
                                ).await {
                                    if res.picked && !res.path.is_empty() {
                                        val_sig.set(res.path.clone());
                                        save_field.run((k, Value::String(res.path)));
                                    }
                                }
                            });
                        })
                    />
                    {move || {
                        if val_sig.get().trim().is_empty() {
                            view! { <span /> }.into_any()
                        } else {
                            let kc = key_clear.clone();
                            view! {
                                <Button
                                    label="清除"
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        val_sig.set(String::new());
                                        save_field.run((kc.clone(), Value::String(String::new())));
                                    })
                                />
                            }.into_any()
                        }
                    }}
                    <Button
                        label="应用"
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            save_field.run((key_apply.clone(), Value::String(val_sig.get_untracked())));
                        })
                    />
                </div>
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "image" => {
            #[derive(serde::Deserialize, Default)]
            struct PickImageResp {
                #[serde(default)]
                picked: bool,
                #[serde(default)]
                path: String,
            }
            let val_sig = RwSignal::new(f.value.as_str().unwrap_or_default().to_string());
            let key_pick = key.clone();
            let key_clear = key.clone();
            let key_apply = key.clone();
            let ctrl = view! {
                <div class="dc-field-row" style="gap:6px;">
                    <div class="dc-field-grow">
                        <Field
                            value=Signal::derive(move || val_sig.get())
                            placeholder="未选择图片（留空使用默认封面）"
                            on_input=Callback::new(move |v| val_sig.set(v))
                        />
                    </div>
                    <Button
                        label="选择图片"
                        icon=IconName::FOLDER_OPEN
                        variant=ButtonVariant::Primary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            let k = key_pick.clone();
                            spawn_local(async move {
                                if let Ok(res) = ipc_call::<PickImageResp>(
                                    "system.pickImage",
                                    serde_json::json!({ "title": "选择默认封面图片" }),
                                ).await {
                                    if res.picked && !res.path.is_empty() {
                                        val_sig.set(res.path.clone());
                                        save_field.run((k, Value::String(res.path)));
                                    }
                                }
                            });
                        })
                    />
                    {move || {
                        if val_sig.get().trim().is_empty() {
                            view! { <span /> }.into_any()
                        } else {
                            let kc = key_clear.clone();
                            view! {
                                <Button
                                    label="清除"
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        val_sig.set(String::new());
                                        save_field.run((kc.clone(), Value::String(String::new())));
                                    })
                                />
                            }.into_any()
                        }
                    }}
                    <Button
                        label="应用"
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            save_field.run((key_apply.clone(), Value::String(val_sig.get_untracked())));
                        })
                    />
                </div>
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "city-search" => {
            #[derive(Clone, Debug, Default, serde::Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct CitySearchHit {
                #[serde(default)]
                name: String,
                #[serde(default)]
                region: String,
                #[serde(default)]
                latitude: f64,
                #[serde(default)]
                longitude: f64,
            }
            #[derive(Clone, Debug, Default, serde::Deserialize)]
            struct CitySearchResp {
                #[serde(default)]
                results: Vec<CitySearchHit>,
            }
            let current_city = RwSignal::new(f.value.as_str().unwrap_or_default().to_string());
            let search_q = RwSignal::new(String::new());
            let search_hits = RwSignal::new(Vec::<CitySearchHit>::new());
            let searching = RwSignal::new(false);
            let search_err = RwSignal::new(Option::<String>::None);
            let key_clear = key.clone();
            let key_pick = key.clone();

            let run_search = Callback::new(move |q: String| {
                search_q.set(q.clone());
                let trimmed = q.trim().to_string();
                if trimmed.is_empty() {
                    search_hits.set(Vec::new());
                    search_err.set(None);
                    searching.set(false);
                    return;
                }
                searching.set(true);
                search_err.set(None);
                spawn_local(async move {
                    match ipc_call::<CitySearchResp>(
                        "weather.searchcity",
                        serde_json::json!({ "query": trimmed }),
                    )
                    .await
                    {
                        Ok(resp) => {
                            if search_q.get_untracked().trim() == trimmed {
                                search_hits.set(resp.results);
                                searching.set(false);
                            }
                        }
                        Err(e) => {
                            if search_q.get_untracked().trim() == trimmed {
                                search_hits.set(Vec::new());
                                search_err.set(Some(e));
                                searching.set(false);
                            }
                        }
                    }
                });
            });

            let ctrl = view! {
                <div style="display:flex;flex-direction:column;gap:8px;width:100%;">
                    <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;">
                        {move || {
                            let cur = current_city.get();
                            if cur.trim().is_empty() {
                                view! { <Badge label="跟随默认地区" variant=BadgeVariant::Neutral /> }.into_any()
                            } else {
                                view! { <Badge label=format!("当前：{cur}") variant=BadgeVariant::Accent /> }.into_any()
                            }
                        }}
                        {move || {
                            let has_city = !current_city.get().trim().is_empty();
                            let kc = key_clear.clone();
                            has_city.then(|| view! {
                                <Button
                                    label="清除（跟随默认地区）"
                                    variant=ButtonVariant::Plain
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        current_city.set(String::new());
                                        search_q.set(String::new());
                                        search_hits.set(Vec::new());
                                        search_err.set(None);
                                        let mut map = serde_json::Map::new();
                                        map.insert(kc.clone(), Value::String(String::new()));
                                        map.insert("Latitude".to_string(), serde_json::json!(0.0));
                                        map.insert("Longitude".to_string(), serde_json::json!(0.0));
                                        save_fields.run(map);
                                    })
                                />
                            })
                        }}
                    </div>
                    <SearchField
                        value=Signal::derive(move || search_q.get())
                        placeholder="搜索城市（支持全球中英文）…"
                        on_input=run_search
                    />
                    {move || {
                        if searching.get() {
                            return view! {
                                <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"正在搜索城市…"</div>
                            }.into_any();
                        }
                        if let Some(err) = search_err.get() {
                            return view! {
                                <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                    {format!("搜索城市失败：{err}")}
                                </div>
                            }.into_any();
                        }
                        let q = search_q.get().trim().to_string();
                        let hits = search_hits.get();
                        if q.is_empty() {
                            return view! { <span /> }.into_any();
                        }
                        if hits.is_empty() {
                            return view! {
                                <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"未找到匹配城市"</div>
                            }.into_any();
                        }
                        let kp = key_pick.clone();
                        view! {
                            <div style="max-height:180px;overflow-y:auto;display:flex;flex-direction:column;gap:4px;padding:6px;border-radius:10px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid var(--line-soft,rgba(128,128,138,0.14));">
                                {hits.into_iter().map(|hit| {
                                    let k = kp.clone();
                                    let name_set = hit.name.clone();
                                    let lat = hit.latitude;
                                    let lon = hit.longitude;
                                    let label = if hit.region.trim().is_empty() {
                                        format!("{} ({lat:.2}, {lon:.2})", hit.name)
                                    } else {
                                        format!("{} · {} ({lat:.2}, {lon:.2})", hit.name, hit.region)
                                    };
                                    view! {
                                        <Button
                                            label=label
                                            icon=IconName::GLOBE
                                            variant=ButtonVariant::Plain
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                current_city.set(name_set.clone());
                                                search_q.set(String::new());
                                                search_hits.set(Vec::new());
                                                search_err.set(None);
                                                let mut map = serde_json::Map::new();
                                                map.insert(k.clone(), Value::String(name_set.clone()));
                                                map.insert("Latitude".to_string(), serde_json::json!(lat));
                                                map.insert("Longitude".to_string(), serde_json::json!(lon));
                                                save_fields.run(map);
                                            })
                                        />
                                    }
                                }).collect_view()}
                            </div>
                        }.into_any()
                    }}
                </div>
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "place-search" => {
            #[derive(Clone, Debug, Default, serde::Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct PlaceSearchHit {
                #[serde(default)]
                name: String,
                #[serde(default)]
                subtitle: String,
                #[serde(default)]
                category: String,
                #[serde(default)]
                lat: f64,
                #[serde(default)]
                lon: f64,
            }
            #[derive(Clone, Debug, Default, serde::Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct PlaceSearchResp {
                #[serde(default)]
                results: Vec<PlaceSearchHit>,
            }
            let current_place = RwSignal::new(f.value.as_str().unwrap_or_default().to_string());
            let search_q = RwSignal::new(String::new());
            let search_hits = RwSignal::new(Vec::<PlaceSearchHit>::new());
            let searching = RwSignal::new(false);
            let search_err = RwSignal::new(Option::<String>::None);

            let run_search = Callback::new(move |q: String| {
                search_q.set(q.clone());
                let trimmed = q.trim().to_string();
                if trimmed.is_empty() {
                    search_hits.set(Vec::new());
                    search_err.set(None);
                    searching.set(false);
                    return;
                }
                searching.set(true);
                search_err.set(None);
                spawn_local(async move {
                    match ipc_call::<PlaceSearchResp>(
                        "maps.search",
                        serde_json::json!({ "query": trimmed }),
                    )
                    .await
                    {
                        Ok(resp) => {
                            if search_q.get_untracked().trim() == trimmed {
                                search_hits.set(resp.results);
                                searching.set(false);
                            }
                        }
                        Err(e) => {
                            if search_q.get_untracked().trim() == trimmed {
                                search_hits.set(Vec::new());
                                search_err.set(Some(e));
                                searching.set(false);
                            }
                        }
                    }
                });
            });

            let ctrl = view! {
                <div style="display:flex;flex-direction:column;gap:8px;width:100%;">
                    {move || {
                        let cur = current_place.get();
                        (!cur.trim().is_empty()).then(|| view! {
                            <div>
                                <Badge label=format!("当前：{cur}") variant=BadgeVariant::Accent />
                            </div>
                        })
                    }}
                    <SearchField
                        value=Signal::derive(move || search_q.get())
                        placeholder="搜索地点或地址…"
                        on_input=run_search
                    />
                    {move || {
                        if searching.get() {
                            return view! {
                                <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"正在搜索地点…"</div>
                            }.into_any();
                        }
                        if let Some(err) = search_err.get() {
                            return view! {
                                <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                    {format!("搜索地点失败：{err}")}
                                </div>
                            }.into_any();
                        }
                        let q = search_q.get().trim().to_string();
                        let hits = search_hits.get();
                        if q.is_empty() {
                            return view! { <span /> }.into_any();
                        }
                        if hits.is_empty() {
                            return view! {
                                <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"未找到匹配地点"</div>
                            }.into_any();
                        }
                        view! {
                            <div style="max-height:180px;overflow-y:auto;display:flex;flex-direction:column;gap:4px;padding:6px;border-radius:10px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid var(--line-soft,rgba(128,128,138,0.14));">
                                {hits.into_iter().map(|hit| {
                                    let name_set = hit.name.clone();
                                    let sub_set = hit.subtitle.clone();
                                    let lat = hit.lat;
                                    let lon = hit.lon;
                                    let meta = if !hit.subtitle.trim().is_empty() {
                                        hit.subtitle.clone()
                                    } else {
                                        hit.category.clone()
                                    };
                                    let label = if meta.trim().is_empty() {
                                        format!("{} ({lat:.4}, {lon:.4})", hit.name)
                                    } else {
                                        format!("{} · {meta}", hit.name)
                                    };
                                    view! {
                                        <Button
                                            label=label
                                            icon=IconName::GLOBE
                                            variant=ButtonVariant::Plain
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                current_place.set(name_set.clone());
                                                search_q.set(String::new());
                                                search_hits.set(Vec::new());
                                                search_err.set(None);
                                                let mut map = serde_json::Map::new();
                                                map.insert("LocationName".to_string(), Value::String(name_set.clone()));
                                                map.insert("LocationSubtitle".to_string(), Value::String(sub_set.clone()));
                                                map.insert("Latitude".to_string(), serde_json::json!(lat));
                                                map.insert("Longitude".to_string(), serde_json::json!(lon));
                                                save_fields.run(map);
                                            })
                                        />
                                    }
                                }).collect_view()}
                            </div>
                        }.into_any()
                    }}
                </div>
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        _ => {
            let val_sig = RwSignal::new(f.value.as_str().unwrap_or_default().to_string());
            let ctrl = view! {
                <div class="dc-field-row">
                    <div class="dc-field-grow">
                        <Field
                            value=Signal::derive(move || val_sig.get())
                            placeholder=placeholder
                            on_input=Callback::new(move |v| val_sig.set(v))
                        />
                    </div>
                    <Button
                        label="应用"
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            save_field.run((key.clone(), Value::String(val_sig.get_untracked())));
                        })
                    />
                </div>
            }
            .into_any();
            wrap_row(true, ctrl)
        }
    }
}

#[component]
fn WidgetSettingsShell(launch: LaunchContext) -> impl IntoView {
    let host_accent = use_context::<HostAccent>();
    let instance_id = launch.instance_id.unwrap_or_default();
    let schema = RwSignal::new(WidgetSchemaResult::default());
    let loaded = RwSignal::new(false);
    let id_for_load = instance_id.clone();

    spawn_local(async move {
        if let Ok(s) = ipc_call::<SettingsSnapshot>("settings.get", serde_json::json!({})).await {
            apply_host_theme(host_accent, &s);
        }
        if let Ok(res) = ipc_call::<WidgetSchemaResult>(
            "widgets.getSchema",
            serde_json::json!({ "instanceId": id_for_load }),
        )
        .await
        {
            schema.set(res);
        }
        loaded.set(true);
        show_window().await;
    });

    let id_for_save = instance_id.clone();
    let save_fields = Callback::new(move |map: serde_json::Map<String, Value>| {
        if map.is_empty() {
            return;
        }
        let id = id_for_save.clone();
        let skip_reload = map.len() == 1
            && map.keys().all(|key| {
                key == "Layout2x2"
                    || key == "Layout4x2"
                    || key == "Layout4x4"
                    || key == "__widgetWidth"
                    || key == "__widgetHeight"
            });
        spawn_local(async move {
            if let Err(e) = ipc_call::<Value>(
                "widgets.updateSettings",
                serde_json::json!({ "instanceId": id, "fields": map }),
            )
            .await
            {
                toast_with(format!("保存失败：{e}"), Tone::Danger, None);
                return;
            }
            if !skip_reload {
                if let Ok(res) = ipc_call::<WidgetSchemaResult>(
                    "widgets.getSchema",
                    serde_json::json!({ "instanceId": id }),
                )
                .await
                {
                    schema.set(res);
                }
            }
        });
    });

    let save_field = Callback::new(move |(key, val): (String, Value)| {
        let mut map = serde_json::Map::new();
        map.insert(key, val);
        save_fields.run(map);
    });

    let id_for_native = instance_id.clone();
    let open_native = Callback::new(move |_| {
        let id = id_for_native.clone();
        spawn_local(async move {
            let _ = ipc_call::<Value>(
                "widgets.openNativeSettings",
                serde_json::json!({ "instanceId": id }),
            )
            .await;
        });
    });

    let on_close = Callback::new(|_| spawn_local(close_window()));

    view! {
        <AppShell nav_hidden=true>
            <Toolbar>
                <ToolbarChrome><TrafficLights on_close=on_close /></ToolbarChrome>
                <ToolbarLead>
                    {move || {
                        let sc = schema.get();
                        let title = sc
                            .title
                            .filter(|t| !t.is_empty())
                            .or(sc.r#type)
                            .unwrap_or_else(|| "组件设置".to_string());
                        let sub = match (sc.category.filter(|c| !c.is_empty()), sc.width, sc.height) {
                            (Some(cat), Some(w), Some(h)) => format!("{cat} · {w}×{h}"),
                            (Some(cat), _, _) => cat,
                            (None, Some(w), Some(h)) => format!("当前尺寸 {w}×{h}"),
                            _ => "组件属性设置".to_string(),
                        };
                        view! { <ToolbarTitle title=title subtitle=sub /> }
                    }}
                </ToolbarLead>
                <ToolbarPills>
                    {move || {
                        let sc = schema.get();
                        let has_adv = sc.has_native_advanced;
                        let adv_label = sc
                            .native_advanced_label
                            .filter(|s| !s.is_empty())
                            .unwrap_or_else(|| "打开原生高级设置".to_string());
                        view! {
                            <Cluster class="l-row--1">
                                {has_adv.then(|| view! {
                                    <Button
                                        label=adv_label
                                        icon=IconName::EXTERNAL_LINK
                                        variant=ButtonVariant::Secondary
                                        size=Size::Sm
                                        on_click=open_native
                                    />
                                })}
                                <Button
                                    label="完成"
                                    variant=ButtonVariant::Primary
                                    size=Size::Sm
                                    on_click=on_close
                                />
                            </Cluster>
                        }
                    }}
                </ToolbarPills>
            </Toolbar>
            <Main>
                <ScrollArea>
                    <Stack>
                        {move || {
                            if !loaded.get() {
                                return view! { <div /> }.into_any();
                            }
                            let sc = schema.get();
                            if !sc.found {
                                return view! {
                                    <Empty
                                        icon=IconName::SLIDERS
                                        title="未找到组件实例"
                                        desc="该桌面小组件可能已被移除或正在重载。"
                                    />
                                }
                                .into_any();
                            }
                            let has_sections = sc.sections.iter().any(|sec| !sec.fields.is_empty());
                            if !has_sections {
                                let title = sc
                                    .title
                                    .filter(|t| !t.is_empty())
                                    .unwrap_or_else(|| "此小组件".to_string());
                                let desc = if sc.has_native_advanced {
                                    "请点击右上角按钮打开原生编辑器进行配置。".to_string()
                                } else {
                                    "此小组件暂无额外可配置项。".to_string()
                                };
                                return view! {
                                    <Empty
                                        icon=IconName::INFO
                                        title=title
                                        desc=desc
                                    />
                                }
                                .into_any();
                            }
                            sc.sections
                                .into_iter()
                                .filter(|sec| !sec.fields.is_empty())
                                .map(|sec| {
                                    view! {
                                        <SectionTitle>{sec.title}</SectionTitle>
                                        <Card>
                                            {sec.fields
                                                .into_iter()
                                                .map(|f| render_widget_field(f, save_field, save_fields))
                                                .collect_view()}
                                        </Card>
                                    }
                                })
                                .collect_view()
                                .into_any()
                        }}
                    </Stack>
                </ScrollArea>
                <div class="c-topveil"></div>
            </Main>
        </AppShell>
    }
}

// ============================================================================
// Floating Liquid Glass Context Menu (Auto-sized · Inline Live Resize)
// ============================================================================

#[component]
fn ContextMenuShell(launch: LaunchContext) -> impl IntoView {
    let host_accent = use_context::<HostAccent>();
    let target = launch.target.unwrap_or_else(|| "widget".to_string());
    let instance_id = launch.instance_id.clone();
    let actions = RwSignal::new(MenuActionsResult::default());
    let cur_w = RwSignal::new(2i32);
    let cur_h = RwSignal::new(2i32);
    let has_size = RwSignal::new(false);

    let t_load = target.clone();
    let i_load = instance_id.clone();
    spawn_local(async move {
        if let Ok(s) = ipc_call::<SettingsSnapshot>("settings.get", serde_json::json!({})).await {
            apply_host_theme(host_accent, &s);
        }
        let mut win_w = 248.0_f64;
        let mut win_h = 220.0_f64;
        if let Ok(res) = ipc_call::<MenuActionsResult>(
            "menu.getActions",
            serde_json::json!({ "target": t_load, "instanceId": i_load }),
        )
        .await
        {
            let is_widget_with_size =
                res.target == "widget" && res.width.is_some() && res.height.is_some();
            let has_discrete_picker = is_widget_with_size && res.allowed_spans.len() > 1;
            if let (Some(w), Some(h)) = (res.width, res.height) {
                cur_w.set(w);
                cur_h.set(h);
                has_size.set(res.target == "widget");
            }
            let item_count = res.items.len() as f64;
            if is_widget_with_size {
                win_w = 276.0;
                // 28px outer+surface pad + 32px header + optional 44px preset bar + seps + 34px/item + 10px breathing room
                let picker_h = if has_discrete_picker { 44.0 + 9.0 } else { 0.0 };
                win_h = 28.0 + 32.0 + 9.0 + picker_h + item_count * 34.0 + 10.0;
            } else {
                win_w = 248.0;
                win_h = 28.0 + item_count * 34.0 + 8.0;
            }
            actions.set(res);
        }
        resize_window(win_w, win_h).await;
        show_window().await;
    });

    let id_for_resize = instance_id.clone();
    let do_resize = Callback::new(move |(next_w, next_h): (i32, i32)| {
        let Some(id) = id_for_resize.clone() else {
            return;
        };
        cur_w.set(next_w);
        cur_h.set(next_h);
        spawn_local(async move {
            hold_menu_focus(900).await;
            if let Ok(res) = ipc_call::<ResizeWidgetResult>(
                "widgets.resize",
                serde_json::json!({
                    "instanceId": id,
                    "width": next_w,
                    "height": next_h,
                }),
            )
            .await
            {
                if res.resized && res.width > 0 && res.height > 0 {
                    cur_w.set(res.width);
                    cur_h.set(res.height);
                }
            }
        });
    });

    view! {
        <div class="dc-ctx-wrap">
            <div class="dc-ctx-surface">
                {move || {
                    if !has_size.get() {
                        return view! { <span /> }.into_any();
                    }
                    let act = actions.get();
                    let title = act
                        .widget_title
                        .filter(|t| !t.is_empty())
                        .unwrap_or_else(|| "小组件".to_string());
                    let w = cur_w.get();
                    let h = cur_h.get();
                    let allowed = act.allowed_spans;
                    let size_badge = match (w, h) {
                        (2, 2) => "小 · 2×2".to_string(),
                        (4, 2) => "中 · 4×2".to_string(),
                        (4, 4) => "大 · 4×4".to_string(),
                        (4, 8) => "超大竖排 · 4×8".to_string(),
                        _ => format!("{w}×{h}"),
                    };
                    let show_picker = allowed.len() > 1;
                    view! {
                        <div class="dc-ctx-header">
                            <span class="dc-ctx-title">{title}</span>
                            <span class="dc-ctx-size-pill">{size_badge}</span>
                        </div>
                        <div class="dc-ctx-sep"></div>
                        {if show_picker {
                            view! {
                                <div class="dc-ctx-resize-box">
                                    <div class="dc-ctx-presets">
                                        {allowed.into_iter().map(|opt| {
                                            let pw = opt.columns;
                                            let ph = opt.rows;
                                            let lbl = opt.label;
                                            let active = w == pw && h == ph;
                                            let cls = if active { "dc-ctx-preset is-active" } else { "dc-ctx-preset" };
                                            view! {
                                                <button
                                                    type="button"
                                                    class=cls
                                                    on:click=move |_| do_resize.run((pw, ph))
                                                >{lbl}</button>
                                            }
                                        }).collect_view()}
                                    </div>
                                </div>
                                <div class="dc-ctx-sep"></div>
                            }
                            .into_any()
                        } else {
                            view! { <span /> }.into_any()
                        }}
                    }
                    .into_any()
                }}

                {move || {
                    actions.get().items.into_iter().map(|item| {
                        let act_id = item.id.clone();
                        let inst = instance_id.clone();
                        let icon = match item.icon.as_str() {
                            "grid" => IconName::LAYOUT_GRID,
                            "sliders" => IconName::SLIDERS,
                            "eye" => IconName::EYE,
                            "refresh" => IconName::REFRESH_CW,
                            "monitor" => IconName::MONITOR,
                            "lock" => IconName::LOCK,
                            "settings" => IconName::SETTINGS,
                            "trash" => IconName::TRASH,
                            _ => IconName::INFO,
                        };
                        let cls = if item.danger {
                            "dc-ctx-item is-danger"
                        } else {
                            "dc-ctx-item"
                        };
                        view! {
                            <button
                                type="button"
                                class=cls
                                on:click=move |_| {
                                    let a = act_id.clone();
                                    let id = inst.clone();
                                    spawn_local(async move {
                                        let _ = ipc_call::<Value>(
                                            "menu.execute",
                                            serde_json::json!({ "action": a, "instanceId": id }),
                                        )
                                        .await;
                                        close_window().await;
                                    });
                                }
                            >
                                <Icon name=icon size=15 />
                                <span>{item.label}</span>
                            </button>
                        }
                    }).collect_view()
                }}
            </div>
        </div>
    }
}
