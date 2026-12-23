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
mod pages_update;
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
use pages_update::UpdateShell;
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
                "update" => view! { <UpdateShell on_accent=on_accent /> }.into_any(),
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

// ============================================================================
// Widget Settings · Rich Field Editors (data helpers)
// ============================================================================

#[derive(Clone, Debug, Default, serde::Deserialize)]
struct WidgetPickFolderResp {
    #[serde(default)]
    picked: bool,
    #[serde(default)]
    path: String,
}

#[derive(Clone, Debug, Default, serde::Deserialize)]
struct WidgetPickFilesResp {
    #[serde(default)]
    picked: bool,
    #[serde(default)]
    paths: Vec<String>,
}

#[derive(Clone, Debug, Default, serde::Deserialize)]
struct WidgetListImagesResp {
    #[serde(default)]
    paths: Vec<String>,
}

#[derive(Clone, Debug, Default, serde::Deserialize)]
struct WidgetRunningProc {
    #[serde(default)]
    name: String,
    #[serde(default)]
    title: String,
}

fn json_str_any(v: &Value, keys: &[&str]) -> Option<String> {
    keys.iter()
        .find_map(|k| v.get(*k).and_then(|x| x.as_str()).map(|s| s.to_string()))
}

fn json_f64_any(v: &Value, keys: &[&str], default: f64) -> f64 {
    keys.iter()
        .find_map(|k| {
            v.get(*k).and_then(|x| {
                x.as_f64()
                    .or_else(|| x.as_str().and_then(|s| s.trim().parse::<f64>().ok()))
            })
        })
        .filter(|f| f.is_finite())
        .unwrap_or(default)
}

fn json_i64_any(v: &Value, keys: &[&str], default: i64) -> i64 {
    keys.iter()
        .find_map(|k| {
            v.get(*k).and_then(|x| {
                x.as_i64()
                    .or_else(|| x.as_f64().map(|f| f.round() as i64))
                    .or_else(|| x.as_str().and_then(|s| s.trim().parse::<i64>().ok()))
            })
        })
        .unwrap_or(default)
}

/// 文件夹项目“显示名称”留空时的占位文本：文件名 / 目录名 / 链接末段。
fn folder_default_name(path: &str) -> String {
    let trimmed = path.trim();
    let lower = trimmed.to_ascii_lowercase();
    if lower.starts_with("http://") || lower.starts_with("https://") {
        if let Some((_, rest)) = trimmed.split_once("://") {
            let no_query = rest.split(['?', '#']).next().unwrap_or(rest);
            let clean = no_query.trim_end_matches('/');
            let seg = clean.rsplit('/').next().unwrap_or(clean);
            if !seg.is_empty() {
                return seg.to_string();
            }
        }
        return trimmed.to_string();
    }
    let clean = trimmed.trim_end_matches(['\\', '/']);
    clean
        .rsplit(['\\', '/'])
        .find(|s| !s.is_empty())
        .unwrap_or(clean)
        .to_string()
}

/// 图片默认显示名：文件名去掉扩展名。
fn photo_default_name(path: &str) -> String {
    let trimmed = path.trim().trim_end_matches(['\\', '/']);
    let file = trimmed.rsplit(['\\', '/']).next().unwrap_or(trimmed);
    match file.rfind('.') {
        Some(idx) if idx > 0 => file[..idx].to_string(),
        _ => file.to_string(),
    }
}

fn normalize_rotate_deg(angle: f64) -> i64 {
    let a = if angle.is_finite() { angle.rem_euclid(360.0) } else { 0.0 };
    ((a / 90.0).round() as i64 * 90).rem_euclid(360)
}

#[derive(Clone, Debug)]
struct FolderItemRow {
    id: u64,
    path: String,
    custom_name: String,
}

fn parse_folder_item_rows(value: &Value) -> Vec<FolderItemRow> {
    let names = value
        .get("customNames")
        .or_else(|| value.get("CustomNames"))
        .and_then(|v| v.as_object());
    let mut rows = Vec::new();
    let mut next_id = 1u64;
    if let Some(items) = value
        .get("items")
        .or_else(|| value.get("Items"))
        .and_then(|v| v.as_array())
    {
        for item in items {
            let Some(path) = item.as_str().map(str::trim).filter(|s| !s.is_empty()) else {
                continue;
            };
            if rows.iter().any(|r: &FolderItemRow| r.path.as_str() == path) {
                continue;
            }
            let custom_name = names
                .and_then(|m| m.get(path))
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .to_string();
            rows.push(FolderItemRow {
                id: next_id,
                path: path.to_string(),
                custom_name,
            });
            next_id += 1;
        }
    }
    rows
}

#[derive(Clone, Debug)]
struct PlayerRuleRow {
    id: u64,
    name: String,
    pattern: String,
    enabled: bool,
    exe_path: String,
}

fn parse_player_rule_rows(value: &Value, key: &str) -> Vec<PlayerRuleRow> {
    let mut rows = Vec::new();
    let mut next_id = 1u64;
    if let Some(arr) = value.get(key).and_then(|v| v.as_array()) {
        for item in arr {
            if !item.is_object() {
                continue;
            }
            rows.push(PlayerRuleRow {
                id: next_id,
                name: json_str_any(item, &["Name", "name"]).unwrap_or_default(),
                pattern: json_str_any(item, &["MatchPattern", "matchPattern"]).unwrap_or_default(),
                enabled: item
                    .get("IsEnabled")
                    .or_else(|| item.get("isEnabled"))
                    .and_then(|v| v.as_bool())
                    .unwrap_or(true),
                exe_path: json_str_any(item, &["ExePath", "exePath"]).unwrap_or_default(),
            });
            next_id += 1;
        }
    }
    rows
}

#[derive(Clone, Debug)]
struct PhotoItemRow {
    id: u64,
    path: String,
    name: String,
    crop_x: f64,
    crop_y: f64,
    zoom: f64,
    rotate: i64,
}

fn parse_photo_item_rows(value: &Value) -> Vec<PhotoItemRow> {
    let mut rows = Vec::new();
    let mut next_id = 1u64;
    if let Some(items) = value
        .get("items")
        .or_else(|| value.get("Items"))
        .and_then(|v| v.as_array())
    {
        for item in items {
            let path = if let Some(s) = item.as_str() {
                s.trim().to_string()
            } else {
                json_str_any(item, &["Path", "path"])
                    .unwrap_or_default()
                    .trim()
                    .to_string()
            };
            if path.is_empty()
                || rows
                    .iter()
                    .any(|r: &PhotoItemRow| r.path.eq_ignore_ascii_case(&path))
            {
                continue;
            }
            let raw_name = json_str_any(item, &["Name", "name"]).unwrap_or_default();
            let name = if raw_name.trim().is_empty() {
                photo_default_name(&path)
            } else {
                raw_name.trim().to_string()
            };
            let crop_x = json_f64_any(item, &["CropX", "cropX"], 0.5).clamp(0.0, 1.0);
            let crop_y = json_f64_any(item, &["CropY", "cropY"], 0.5).clamp(0.0, 1.0);
            let zoom = json_f64_any(item, &["Zoom", "zoom"], 1.0).clamp(1.0, 3.0);
            let rotate = normalize_rotate_deg(json_f64_any(
                item,
                &["RotateAngle", "rotateAngle"],
                0.0,
            ));
            rows.push(PhotoItemRow {
                id: next_id,
                path,
                name,
                crop_x,
                crop_y,
                zoom,
                rotate,
            });
            next_id += 1;
        }
    }
    rows
}

#[derive(Clone, Debug)]
struct DeviceOverrideRow {
    id: u64,
    name: String,
    kind: String,
}

/// 复杂编辑器字段：整行纵向排布（标题 + 可选说明 + 占满卡片宽度的编辑区）。
fn widget_stack_row(label: String, hint: String, inner: AnyView) -> AnyView {
    view! {
        <div class="c-row c-row--stack" style="align-items:stretch;gap:6px;padding:10px 14px;min-width:0;">
            <div class="c-row__label dc-row-label" style="flex:0 0 auto;">
                <span>{label}</span>
            </div>
            {(!hint.is_empty()).then(|| view! {
                <div style="font-size:11.5px;line-height:1.45;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                    {hint}
                </div>
            })}
            <div style="width:100%;min-width:0;display:flex;flex-direction:column;gap:8px;">
                {inner}
            </div>
        </div>
    }
    .into_any()
}

fn render_widget_field(
    f: WidgetSchemaField,
    save_field: Callback<(String, Value)>,
    save_fields: Callback<serde_json::Map<String, Value>>,
    run_action: Callback<String>,
) -> AnyView {
    let key = f.key.clone();
    let label = f.label.clone();
    let hint = f.hint.unwrap_or_default();
    let placeholder = f.placeholder.unwrap_or_default();
    let wire_int = f.wire_int;

    let wrap_row = |wide: bool, inner: AnyView| -> AnyView {
        view! {
            <SettingRow label=label.clone() tip=hint.clone() wide=wide>{inner}</SettingRow>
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
        "action" => {
            let act_key = key.clone();
            let action_hint = hint.clone();
            let row_style = if action_hint.is_empty() {
                "justify-content:flex-end;"
            } else {
                "justify-content:space-between;gap:10px;flex-wrap:wrap;"
            };
            view! {
                <div class="c-row" style=row_style>
                    {(!action_hint.is_empty()).then(|| view! {
                        <span style="flex:1 1 160px;min-width:0;font-size:11.5px;line-height:1.45;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                            {action_hint.clone()}
                        </span>
                    })}
                    <Button
                        label=label.clone()
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| run_action.run(act_key.clone()))
                    />
                </div>
            }
            .into_any()
        }
        "multi-select" => {
            let initial: Vec<String> = f
                .value
                .as_array()
                .map(|arr| {
                    arr.iter()
                        .filter_map(|v| v.as_str().map(|s| s.to_string()))
                        .collect()
                })
                .unwrap_or_default();
            let selected = RwSignal::new(initial);
            let opts: Vec<(String, String)> = f
                .options
                .into_iter()
                .map(|o| (o.value, o.label))
                .collect();
            let order: Vec<String> = opts.iter().map(|(v, _)| v.clone()).collect();
            let ctrl = view! {
                {move || {
                    let current = selected.get();
                    let selected_now: Vec<String> = order
                        .iter()
                        .filter(|v| current.iter().any(|s| s == *v))
                        .cloned()
                        .collect();
                    opts.iter()
                        .map(|(val, lbl)| {
                            let is_on = current.iter().any(|s| s == val);
                            let variant = if is_on {
                                ButtonVariant::Primary
                            } else {
                                ButtonVariant::Secondary
                            };
                            let v = val.clone();
                            let k = key.clone();
                            let order_before = selected_now.clone();
                            let all_order = order.clone();
                            view! {
                                <Button
                                    label=lbl.clone()
                                    variant=variant
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        let mut set = order_before.clone();
                                        if let Some(pos) = set.iter().position(|s| s == &v) {
                                            set.remove(pos);
                                        } else {
                                            set.push(v.clone());
                                        }
                                        let ordered: Vec<String> = all_order
                                            .iter()
                                            .filter(|o| set.iter().any(|s| s == *o))
                                            .cloned()
                                            .collect();
                                        selected.set(ordered.clone());
                                        save_field.run((
                                            k.clone(),
                                            Value::Array(
                                                ordered.into_iter().map(Value::String).collect(),
                                            ),
                                        ));
                                    })
                                />
                            }
                        })
                        .collect_view()
                }}
            }
            .into_any();
            wrap_row(true, ctrl)
        }
        "folder-items" => {
            let initial = parse_folder_item_rows(&f.value);
            let next_id = RwSignal::new(initial.iter().map(|r| r.id).max().unwrap_or(0) + 1);
            let rows = RwSignal::new(initial);
            let link_open = RwSignal::new(false);
            let link_url = RwSignal::new(String::new());

            let on_pick_files = Callback::new(move |_: ()| {
                spawn_local(async move {
                    match ipc_call::<WidgetPickFilesResp>(
                        "system.pickFiles",
                        serde_json::json!({ "title": "选择文件" }),
                    )
                    .await
                    {
                        Ok(res) => {
                            if res.picked {
                                rows.update(|list| {
                                    for p in res.paths {
                                        let p = p.trim().to_string();
                                        if p.is_empty()
                                            || list.iter().any(|r| r.path.as_str() == p.as_str())
                                        {
                                            continue;
                                        }
                                        let id = next_id.get_untracked();
                                        next_id.set(id + 1);
                                        list.push(FolderItemRow {
                                            id,
                                            path: p,
                                            custom_name: String::new(),
                                        });
                                    }
                                });
                            }
                        }
                        Err(e) => {
                            toast_with(format!("选择文件失败：{e}"), Tone::Danger, None);
                        }
                    }
                });
            });

            let on_pick_folder = Callback::new(move |_: ()| {
                spawn_local(async move {
                    match ipc_call::<WidgetPickFolderResp>(
                        "system.pickFolder",
                        serde_json::json!({ "title": "选择文件夹" }),
                    )
                    .await
                    {
                        Ok(res) => {
                            let p = res.path.trim().to_string();
                            if res.picked && !p.is_empty() {
                                rows.update(|list| {
                                    if list.iter().any(|r| r.path.as_str() == p.as_str()) {
                                        return;
                                    }
                                    let id = next_id.get_untracked();
                                    next_id.set(id + 1);
                                    list.push(FolderItemRow {
                                        id,
                                        path: p,
                                        custom_name: String::new(),
                                    });
                                });
                            }
                        }
                        Err(e) => {
                            toast_with(format!("选择文件夹失败：{e}"), Tone::Danger, None);
                        }
                    }
                });
            });

            let on_confirm_link = Callback::new(move |_: ()| {
                let raw = link_url.get_untracked();
                let url = raw.trim().to_string();
                let lower = url.to_ascii_lowercase();
                let has_host = lower
                    .strip_prefix("http://")
                    .or_else(|| lower.strip_prefix("https://"))
                    .map(|rest| !rest.trim().is_empty())
                    .unwrap_or(false);
                if !has_host {
                    toast_with(
                        "请输入以 http:// 或 https:// 开头的有效链接".to_string(),
                        Tone::Warning,
                        None,
                    );
                    return;
                }
                let mut duplicate = false;
                rows.update(|list| {
                    if list.iter().any(|r| r.path.as_str() == url.as_str()) {
                        duplicate = true;
                        return;
                    }
                    let id = next_id.get_untracked();
                    next_id.set(id + 1);
                    list.push(FolderItemRow {
                        id,
                        path: url.clone(),
                        custom_name: String::new(),
                    });
                });
                if duplicate {
                    toast_with("该链接已在列表中".to_string(), Tone::Warning, None);
                }
                link_url.set(String::new());
                link_open.set(false);
            });

            let on_apply = Callback::new(move |_: ()| {
                let list = rows.get_untracked();
                let mut items: Vec<Value> = Vec::with_capacity(list.len());
                let mut names = serde_json::Map::new();
                for r in list {
                    items.push(Value::String(r.path.clone()));
                    let custom = r.custom_name.trim();
                    if !custom.is_empty() {
                        names.insert(r.path.clone(), Value::String(custom.to_string()));
                    }
                }
                let mut map = serde_json::Map::new();
                map.insert("Items".to_string(), Value::Array(items));
                map.insert("CustomNames".to_string(), Value::Object(names));
                save_fields.run(map);
            });

            let editor = view! {
                <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                    <Button
                        label="添加文件"
                        icon=IconName::FILE_TEXT
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_pick_files
                    />
                    <Button
                        label="添加文件夹"
                        icon=IconName::FOLDER_OPEN
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_pick_folder
                    />
                    <Button
                        label="添加链接"
                        icon=IconName::GLOBE
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| link_open.update(|v| *v = !*v))
                    />
                </div>
                {move || {
                    link_open.get().then(|| view! {
                        <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;min-width:0;">
                            <div style="flex:1 1 200px;min-width:0;">
                                <Field
                                    value=Signal::derive(move || link_url.get())
                                    placeholder="https://example.com/page"
                                    on_input=Callback::new(move |v| link_url.set(v))
                                />
                            </div>
                            <Button
                                label="确认"
                                variant=ButtonVariant::Primary
                                size=Size::Sm
                                on_click=on_confirm_link
                            />
                            <Button
                                label="取消"
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    link_open.set(false);
                                    link_url.set(String::new());
                                })
                            />
                        </div>
                    })
                }}
                <div style="display:flex;flex-direction:column;gap:4px;min-width:0;">
                    <For
                        each=move || rows.get()
                        key=|row| row.id
                        children=move |row| {
                            let id = row.id;
                            let path = row.path.clone();
                            let default_name = folder_default_name(&path);
                            let name_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.custom_name.clone())
                                    .unwrap_or_default()
                            });
                            let index_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .position(|r| r.id == id)
                                    .map(|i| i + 1)
                                    .unwrap_or(0)
                            });
                            let on_rename = Callback::new(move |v: String| {
                                rows.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.custom_name = v;
                                    }
                                });
                            });
                            let on_up = Callback::new(move |_: ()| {
                                rows.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        if pos > 0 {
                                            list.swap(pos - 1, pos);
                                        }
                                    }
                                });
                            });
                            let on_down = Callback::new(move |_: ()| {
                                rows.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        if pos + 1 < list.len() {
                                            list.swap(pos, pos + 1);
                                        }
                                    }
                                });
                            });
                            let on_remove = Callback::new(move |_: ()| {
                                rows.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        list.remove(pos);
                                    }
                                });
                            });
                            view! {
                                <div style="display:flex;align-items:center;gap:6px;min-width:0;padding:5px 8px;border-radius:10px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid var(--line-soft,rgba(128,128,138,0.14));box-sizing:border-box;">
                                    <span style="flex:0 0 auto;min-width:16px;text-align:right;font-size:11px;font-variant-numeric:tabular-nums;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                        {move || index_sig.get().to_string()}
                                    </span>
                                    <span
                                        title=path.clone()
                                        style="flex:1 1 40px;min-width:0;font-size:12px;color:var(--text-secondary,rgba(60,60,67,0.72));white-space:nowrap;overflow:hidden;text-overflow:ellipsis;"
                                    >
                                        {path.clone()}
                                    </span>
                                    <div style="flex:0 0 126px;min-width:0;">
                                        <Field
                                            value=name_sig
                                            placeholder=default_name
                                            on_input=on_rename
                                        />
                                    </div>
                                    <div style="display:flex;align-items:center;gap:2px;flex:0 0 auto;">
                                        <IconButton icon=IconName::CHEVRON_UP label="上移" size=Size::Sm on_click=on_up />
                                        <IconButton icon=IconName::CHEVRON_DOWN label="下移" size=Size::Sm on_click=on_down />
                                        <IconButton icon=IconName::TRASH label="删除" size=Size::Sm on_click=on_remove />
                                    </div>
                                </div>
                            }
                        }
                    />
                </div>
                {move || {
                    rows.get().is_empty().then(|| view! {
                        <div style="font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.85));padding:4px 2px;">
                            "暂无固定项目，点击上方按钮添加文件、文件夹或网页链接"
                        </div>
                    })
                }}
                <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;">
                    <span style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                        {move || format!("共 {} 项", rows.get().len())}
                    </span>
                    <Button
                        label="应用修改"
                        variant=ButtonVariant::Primary
                        size=Size::Sm
                        on_click=on_apply
                    />
                </div>
            }
            .into_any();
            widget_stack_row(label.clone(), hint.clone(), editor)
        }
        "player-rules" => {
            let initial = parse_player_rule_rows(&f.value, "rules");
            let defaults = RwSignal::new(parse_player_rule_rows(&f.value, "defaults"));
            let next_id = RwSignal::new(initial.iter().map(|r| r.id).max().unwrap_or(0) + 1);
            let rows = RwSignal::new(initial);
            let procs_open = RwSignal::new(false);
            let procs_loading = RwSignal::new(false);
            let procs = RwSignal::new(Vec::<WidgetRunningProc>::new());
            let procs_err = RwSignal::new(Option::<String>::None);

            let on_add_rule = Callback::new(move |_: ()| {
                rows.update(|list| {
                    let id = next_id.get_untracked();
                    next_id.set(id + 1);
                    list.push(PlayerRuleRow {
                        id,
                        name: "新规则".to_string(),
                        pattern: String::new(),
                        enabled: true,
                        exe_path: String::new(),
                    });
                });
            });

            let on_restore_defaults = Callback::new(move |_: ()| {
                let defs = defaults.get_untracked();
                let mut list = Vec::with_capacity(defs.len());
                for d in defs {
                    let id = next_id.get_untracked();
                    next_id.set(id + 1);
                    list.push(PlayerRuleRow {
                        id,
                        name: d.name,
                        pattern: d.pattern,
                        enabled: d.enabled,
                        exe_path: d.exe_path,
                    });
                }
                rows.set(list);
            });

            let on_toggle_procs = Callback::new(move |_: ()| {
                if procs_open.get_untracked() {
                    procs_open.set(false);
                    return;
                }
                procs_open.set(true);
                procs_loading.set(true);
                procs_err.set(None);
                spawn_local(async move {
                    match ipc_call::<Vec<WidgetRunningProc>>(
                        "system.runningProcesses",
                        serde_json::json!({}),
                    )
                    .await
                    {
                        Ok(list) => {
                            let mut seen = std::collections::HashSet::<String>::new();
                            let mut out = Vec::new();
                            for p in list {
                                let name = p.name.trim().to_string();
                                if name.is_empty() || !seen.insert(name.to_ascii_lowercase()) {
                                    continue;
                                }
                                out.push(WidgetRunningProc {
                                    name,
                                    title: p.title.trim().to_string(),
                                });
                                if out.len() >= 30 {
                                    break;
                                }
                            }
                            procs.set(out);
                            procs_loading.set(false);
                        }
                        Err(e) => {
                            procs.set(Vec::new());
                            procs_err.set(Some(e));
                            procs_loading.set(false);
                        }
                    }
                });
            });

            let on_apply = Callback::new(move |_: ()| {
                let list = rows.get_untracked();
                let arr: Vec<Value> = list
                    .iter()
                    .enumerate()
                    .map(|(i, r)| {
                        let exe = if r.exe_path.trim().is_empty() {
                            Value::Null
                        } else {
                            Value::String(r.exe_path.trim().to_string())
                        };
                        serde_json::json!({
                            "Name": r.name.trim(),
                            "MatchPattern": r.pattern.trim(),
                            "IsEnabled": r.enabled,
                            "Priority": i as i64,
                            "ExePath": exe,
                        })
                    })
                    .collect();
                save_field.run(("PlayerRules".to_string(), Value::Array(arr)));
            });

            let procs_panel = move || -> Option<AnyView> {
                if !procs_open.get() {
                    return None;
                }
                Some(
                    view! {
                        <div style="display:flex;flex-direction:column;gap:4px;padding:6px;border-radius:10px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid var(--line-soft,rgba(128,128,138,0.14));min-width:0;">
                            {move || {
                                if procs_loading.get() {
                                    return view! {
                                        <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));padding:2px 4px;">
                                            "正在读取运行中的程序…"
                                        </div>
                                    }
                                    .into_any();
                                }
                                if let Some(err) = procs_err.get() {
                                    return view! {
                                        <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));padding:2px 4px;">
                                            {format!("读取运行中程序失败：{err}")}
                                        </div>
                                    }
                                    .into_any();
                                }
                                let list = procs.get();
                                if list.is_empty() {
                                    return view! {
                                        <div style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));padding:2px 4px;">
                                            "未发现可添加的程序"
                                        </div>
                                    }
                                    .into_any();
                                }
                                view! {
                                    <div style="max-height:180px;overflow-y:auto;display:flex;flex-direction:column;gap:2px;">
                                        {list.into_iter().map(|proc| {
                                            let raw_name = proc.name.clone();
                                            let title = proc.title.clone();
                                            let rule_name = if title.trim().is_empty() {
                                                raw_name.trim().to_string()
                                            } else {
                                                title.trim().to_string()
                                            };
                                            let lower = raw_name.trim().to_ascii_lowercase();
                                            let pattern = lower.strip_suffix(".exe").unwrap_or(&lower).to_string();
                                            let label = if title.trim().is_empty() {
                                                raw_name.clone()
                                            } else {
                                                format!("{} · {}", title.trim(), raw_name)
                                            };
                                            view! {
                                                <Button
                                                    label=label
                                                    icon=IconName::APP_WINDOW
                                                    variant=ButtonVariant::Plain
                                                    size=Size::Sm
                                                    on_click=Callback::new(move |_| {
                                                        rows.update(|list| {
                                                            let id = next_id.get_untracked();
                                                            next_id.set(id + 1);
                                                            list.push(PlayerRuleRow {
                                                                id,
                                                                name: rule_name.clone(),
                                                                pattern: pattern.clone(),
                                                                enabled: true,
                                                                exe_path: String::new(),
                                                            });
                                                        });
                                                    })
                                                />
                                            }
                                        }).collect_view()}
                                    </div>
                                }
                                .into_any()
                            }}
                        </div>
                    }
                    .into_any(),
                )
            };

            let editor = view! {
                <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                    <Button
                        label="添加规则"
                        icon=IconName::PLUS
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_add_rule
                    />
                    <Button
                        label="从运行中程序添加"
                        icon=IconName::APP_WINDOW
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_toggle_procs
                    />
                    <Button
                        label="恢复默认"
                        icon=IconName::UNDO
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_restore_defaults
                    />
                </div>
                {procs_panel}
                <div style="display:flex;flex-direction:column;gap:5px;min-width:0;">
                    <For
                        each=move || rows.get()
                        key=|r| r.id
                        children=move |rule| {
                            let id = rule.id;
                            let name_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.name.clone())
                                    .unwrap_or_default()
                            });
                            let pattern_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.pattern.clone())
                                    .unwrap_or_default()
                            });
                            let exe_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.exe_path.clone())
                                    .unwrap_or_default()
                            });
                            let enabled_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.enabled)
                                    .unwrap_or(true)
                            });
                            let index_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .position(|r| r.id == id)
                                    .map(|i| i + 1)
                                    .unwrap_or(0)
                            });
                            let on_name = Callback::new(move |v: String| {
                                rows.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.name = v;
                                    }
                                });
                            });
                            let on_pattern = Callback::new(move |v: String| {
                                rows.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.pattern = v;
                                    }
                                });
                            });
                            let on_exe = Callback::new(move |v: String| {
                                rows.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.exe_path = v;
                                    }
                                });
                            });
                            let on_enabled = Callback::new(move |v: bool| {
                                rows.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.enabled = v;
                                    }
                                });
                            });
                            let on_up = Callback::new(move |_: ()| {
                                rows.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        if pos > 0 {
                                            list.swap(pos - 1, pos);
                                        }
                                    }
                                });
                            });
                            let on_down = Callback::new(move |_: ()| {
                                rows.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        if pos + 1 < list.len() {
                                            list.swap(pos, pos + 1);
                                        }
                                    }
                                });
                            });
                            let on_remove = Callback::new(move |_: ()| {
                                rows.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        list.remove(pos);
                                    }
                                });
                            });
                            view! {
                                <div style="display:flex;flex-direction:column;gap:6px;padding:7px 9px;border-radius:10px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid var(--line-soft,rgba(128,128,138,0.14));box-sizing:border-box;min-width:0;">
                                    <div style="display:flex;align-items:center;gap:6px;min-width:0;">
                                        <Switch
                                            checked=enabled_sig
                                            label="启用规则"
                                            on_change=on_enabled
                                        />
                                        <span style="flex:0 0 auto;min-width:14px;text-align:right;font-size:11px;font-variant-numeric:tabular-nums;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                            {move || index_sig.get().to_string()}
                                        </span>
                                        <div style="flex:1 1 0;min-width:0;">
                                            <Field
                                                value=name_sig
                                                placeholder="规则名称"
                                                on_input=on_name
                                            />
                                        </div>
                                        <div style="display:flex;align-items:center;gap:2px;flex:0 0 auto;">
                                            <IconButton icon=IconName::CHEVRON_UP label="上移" size=Size::Sm on_click=on_up />
                                            <IconButton icon=IconName::CHEVRON_DOWN label="下移" size=Size::Sm on_click=on_down />
                                            <IconButton icon=IconName::TRASH label="删除" size=Size::Sm on_click=on_remove />
                                        </div>
                                    </div>
                                    <div style="display:flex;align-items:center;gap:6px;min-width:0;flex-wrap:wrap;">
                                        <div style="flex:1 1 160px;min-width:0;">
                                            <Field
                                                value=pattern_sig
                                                placeholder="匹配进程名（支持 | 或正则，如 cloudmusic）"
                                                on_input=on_pattern
                                            />
                                        </div>
                                        <div style="flex:1 1 160px;min-width:0;">
                                            <Field
                                                value=exe_sig
                                                placeholder="程序完整路径（可选）"
                                                on_input=on_exe
                                            />
                                        </div>
                                    </div>
                                </div>
                            }
                        }
                    />
                </div>
                {move || {
                    rows.get().is_empty().then(|| view! {
                        <div style="font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.85));padding:4px 2px;">
                            "暂无匹配规则，点击「添加规则」或「恢复默认」"
                        </div>
                    })
                }}
                <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;">
                    <span style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                        {move || format!("共 {} 条规则 · 按顺序从高到低匹配", rows.get().len())}
                    </span>
                    <Button
                        label="应用修改"
                        variant=ButtonVariant::Primary
                        size=Size::Sm
                        on_click=on_apply
                    />
                </div>
            }
            .into_any();
            widget_stack_row(label.clone(), hint.clone(), editor)
        }
        "photo-library" => {
            let initial = parse_photo_item_rows(&f.value);
            let next_id = RwSignal::new(initial.iter().map(|r| r.id).max().unwrap_or(0) + 1);
            let initial_current = if initial.is_empty() {
                None
            } else {
                let idx = json_i64_any(&f.value, &["currentIndex", "CurrentIndex"], 0)
                    .clamp(0, (initial.len() - 1) as i64) as usize;
                Some(initial[idx].id)
            };
            let current_id = RwSignal::new(initial_current);
            let items = RwSignal::new(initial);

            let append_paths = Callback::new(move |paths: Vec<String>| {
                let mut added = false;
                items.update(|list| {
                    for p in paths {
                        let p = p.trim().to_string();
                        if p.is_empty()
                            || list
                                .iter()
                                .any(|r| r.path.eq_ignore_ascii_case(&p))
                        {
                            continue;
                        }
                        let id = next_id.get_untracked();
                        next_id.set(id + 1);
                        let name = photo_default_name(&p);
                        list.push(PhotoItemRow {
                            id,
                            path: p,
                            name,
                            crop_x: 0.5,
                            crop_y: 0.5,
                            zoom: 1.0,
                            rotate: 0,
                        });
                        added = true;
                    }
                });
                if added && current_id.get_untracked().is_none() {
                    let first = items.get_untracked().first().map(|r| r.id);
                    if first.is_some() {
                        current_id.set(first);
                    }
                }
            });

            let on_add_images = Callback::new(move |_: ()| {
                spawn_local(async move {
                    match ipc_call::<WidgetPickFilesResp>(
                        "system.pickImages",
                        serde_json::json!({ "title": "选择图片" }),
                    )
                    .await
                    {
                        Ok(res) => {
                            if res.picked {
                                append_paths.run(res.paths);
                            }
                        }
                        Err(e) => {
                            toast_with(format!("选择图片失败：{e}"), Tone::Danger, None);
                        }
                    }
                });
            });

            let on_add_folder = Callback::new(move |_: ()| {
                spawn_local(async move {
                    match ipc_call::<WidgetPickFolderResp>(
                        "system.pickFolder",
                        serde_json::json!({ "title": "选择图片文件夹" }),
                    )
                    .await
                    {
                        Ok(res) => {
                            let folder = res.path.trim().to_string();
                            if !res.picked || folder.is_empty() {
                                return;
                            }
                            match ipc_call::<WidgetListImagesResp>(
                                "system.listImages",
                                serde_json::json!({ "folder": folder }),
                            )
                            .await
                            {
                                Ok(list) => append_paths.run(list.paths),
                                Err(e) => {
                                    toast_with(
                                        format!("读取文件夹图片失败：{e}"),
                                        Tone::Danger,
                                        None,
                                    );
                                }
                            }
                        }
                        Err(e) => {
                            toast_with(format!("选择文件夹失败：{e}"), Tone::Danger, None);
                        }
                    }
                });
            });

            let on_clear = Callback::new(move |_: ()| {
                items.set(Vec::new());
                current_id.set(None);
            });

            let on_apply = Callback::new(move |_: ()| {
                let list = items.get_untracked();
                let len = list.len();
                let cur_idx: i64 = if len == 0 {
                    0
                } else {
                    current_id
                        .get_untracked()
                        .and_then(|cid| list.iter().position(|r| r.id == cid))
                        .unwrap_or(0)
                        .min(len - 1) as i64
                };
                let arr: Vec<Value> = list
                    .iter()
                    .map(|r| {
                        let name = if r.name.trim().is_empty() {
                            photo_default_name(&r.path)
                        } else {
                            r.name.trim().to_string()
                        };
                        serde_json::json!({
                            "Path": r.path.clone(),
                            "Name": name,
                            "CropX": r.crop_x.clamp(0.0, 1.0),
                            "CropY": r.crop_y.clamp(0.0, 1.0),
                            "Zoom": r.zoom.clamp(1.0, 3.0),
                            "RotateAngle": r.rotate,
                        })
                    })
                    .collect();
                let mut map = serde_json::Map::new();
                map.insert("Items".to_string(), Value::Array(arr));
                map.insert("CurrentIndex".to_string(), serde_json::json!(cur_idx));
                save_fields.run(map);
            });

            let rotate_options = vec![
                SelectOption::new("0", "0°"),
                SelectOption::new("90", "90°"),
                SelectOption::new("180", "180°"),
                SelectOption::new("270", "270°"),
            ];

            let editor = view! {
                <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                    <Button
                        label="添加图片"
                        icon=IconName::IMAGE
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_add_images
                    />
                    <Button
                        label="添加文件夹"
                        icon=IconName::FOLDER_OPEN
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_add_folder
                    />
                    <Button
                        label="清空"
                        icon=IconName::TRASH
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_clear
                    />
                </div>
                <div style="display:flex;flex-direction:column;gap:6px;min-width:0;">
                    <For
                        each=move || items.get()
                        key=|r| r.id
                        children=move |item| {
                            let id = item.id;
                            let path = item.path.clone();
                            let raw_name = item.name.clone();
                            let name_fallback = photo_default_name(&path);
                            let name_text = if raw_name.trim().is_empty() { name_fallback } else { raw_name.trim().to_string() };
                            let is_current = Signal::derive(move || current_id.get() == Some(id));
                            let index_sig = Signal::derive(move || {
                                items.get()
                                    .iter()
                                    .position(|r| r.id == id)
                                    .map(|i| i + 1)
                                    .unwrap_or(0)
                            });
                            let crop_x_sig = Signal::derive(move || {
                                items.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.crop_x)
                                    .unwrap_or(0.5)
                            });
                            let crop_y_sig = Signal::derive(move || {
                                items.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.crop_y)
                                    .unwrap_or(0.5)
                            });
                            let zoom_sig = Signal::derive(move || {
                                items.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.zoom)
                                    .unwrap_or(1.0)
                            });
                            let rotate_sig = Signal::derive(move || {
                                items.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.rotate)
                                    .unwrap_or(0)
                                    .to_string()
                            });
                            let on_set_current = Callback::new(move |_: ()| current_id.set(Some(id)));
                            let on_up = Callback::new(move |_: ()| {
                                items.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        if pos > 0 {
                                            list.swap(pos - 1, pos);
                                        }
                                    }
                                });
                            });
                            let on_down = Callback::new(move |_: ()| {
                                items.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        if pos + 1 < list.len() {
                                            list.swap(pos, pos + 1);
                                        }
                                    }
                                });
                            });
                            let on_remove = Callback::new(move |_: ()| {
                                items.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        list.remove(pos);
                                    }
                                });
                                if current_id.get_untracked() == Some(id) {
                                    let next = items.get_untracked().first().map(|r| r.id);
                                    current_id.set(next);
                                }
                            });
                            let on_crop_x = Callback::new(move |v: f64| {
                                items.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.crop_x = v;
                                    }
                                });
                            });
                            let on_crop_y = Callback::new(move |v: f64| {
                                items.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.crop_y = v;
                                    }
                                });
                            });
                            let on_zoom = Callback::new(move |v: f64| {
                                items.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.zoom = v;
                                    }
                                });
                            });
                            let on_rotate = Callback::new(move |v: String| {
                                let deg = v.trim().parse::<i64>().unwrap_or(0);
                                items.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.rotate = deg;
                                    }
                                });
                            });
                            let opts = rotate_options.clone();
                            view! {
                                <div style=move || format!(
                                    "display:flex;flex-direction:column;gap:7px;min-width:0;padding:8px 10px;border-radius:10px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid {};box-sizing:border-box;",
                                    if is_current.get() { "var(--accent, #007AFF)" } else { "var(--line-soft, rgba(128,128,138,0.14))" }
                                )>
                                    <div style="display:flex;align-items:center;gap:6px;min-width:0;">
                                        <span style="flex:0 0 auto;min-width:16px;text-align:right;font-size:11px;font-variant-numeric:tabular-nums;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                            {move || index_sig.get().to_string()}
                                        </span>
                                        <div style="flex:1 1 0;min-width:0;display:flex;flex-direction:column;gap:1px;">
                                            <span style="font-size:12.5px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                                                {name_text}
                                            </span>
                                            <span
                                                title=path.clone()
                                                style="font-size:11px;color:var(--text-secondary,rgba(60,60,67,0.72));white-space:nowrap;overflow:hidden;text-overflow:ellipsis;"
                                            >
                                                {path.clone()}
                                            </span>
                                        </div>
                                        {move || {
                                            is_current.get().then(|| view! {
                                                <Badge label="当前" variant=BadgeVariant::Accent />
                                            })
                                        }}
                                        <Button
                                            label="设为当前"
                                            variant=ButtonVariant::Secondary
                                            size=Size::Sm
                                            disabled=Signal::derive(move || is_current.get())
                                            on_click=on_set_current
                                        />
                                        <div style="display:flex;align-items:center;gap:2px;flex:0 0 auto;">
                                            <IconButton icon=IconName::CHEVRON_UP label="上移" size=Size::Sm on_click=on_up />
                                            <IconButton icon=IconName::CHEVRON_DOWN label="下移" size=Size::Sm on_click=on_down />
                                            <IconButton icon=IconName::TRASH label="删除" size=Size::Sm on_click=on_remove />
                                        </div>
                                    </div>
                                    <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:6px 12px;min-width:0;">
                                        <div style="display:flex;flex-direction:column;gap:2px;min-width:0;">
                                            <span style="font-size:11px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"裁剪 X"</span>
                                            <ValueSlider
                                                value=crop_x_sig
                                                min=0.0
                                                max=1.0
                                                step=0.01
                                                decimals=2usize
                                                on_change=on_crop_x
                                            />
                                        </div>
                                        <div style="display:flex;flex-direction:column;gap:2px;min-width:0;">
                                            <span style="font-size:11px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"裁剪 Y"</span>
                                            <ValueSlider
                                                value=crop_y_sig
                                                min=0.0
                                                max=1.0
                                                step=0.01
                                                decimals=2usize
                                                on_change=on_crop_y
                                            />
                                        </div>
                                        <div style="display:flex;flex-direction:column;gap:2px;min-width:0;">
                                            <span style="font-size:11px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"缩放"</span>
                                            <ValueSlider
                                                value=zoom_sig
                                                min=1.0
                                                max=3.0
                                                step=0.05
                                                decimals=2usize
                                                on_change=on_zoom
                                            />
                                        </div>
                                        <div style="display:flex;flex-direction:column;gap:2px;min-width:0;">
                                            <span style="font-size:11px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"旋转角度"</span>
                                            <Select
                                                options=opts
                                                value=rotate_sig
                                                width=112
                                                on_change=on_rotate
                                            />
                                        </div>
                                    </div>
                                </div>
                            }
                        }
                    />
                </div>
                {move || {
                    items.get().is_empty().then(|| view! {
                        <div style="font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.85));padding:4px 2px;">
                            "暂无图片，点击「添加图片」或「添加文件夹」"
                        </div>
                    })
                }}
                <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;">
                    <span style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                        {move || {
                            let len = items.get().len();
                            if len == 0 {
                                "共 0 张图片".to_string()
                            } else {
                                let idx = current_id
                                    .get()
                                    .and_then(|cid| {
                                        items
                                            .get_untracked()
                                            .iter()
                                            .position(|r| r.id == cid)
                                    })
                                    .unwrap_or(0)
                                    .min(len - 1);
                                format!("共 {len} 张图片 · 当前第 {} 张", idx + 1)
                            }
                        }}
                    </span>
                    <Button
                        label="应用修改"
                        variant=ButtonVariant::Primary
                        size=Size::Sm
                        on_click=on_apply
                    />
                </div>
            }
            .into_any();
            widget_stack_row(label.clone(), hint.clone(), editor)
        }
        "device-overrides" => {
            let opts = f.options;
            let default_kind = opts
                .iter()
                .map(|o| o.value.clone())
                .find(|v| !v.is_empty())
                .unwrap_or_else(|| "0".to_string());
            let select_opts: Vec<SelectOption> = if opts.is_empty() {
                vec![SelectOption::new("0", "其他")]
            } else {
                opts.iter()
                    .map(|o| SelectOption::new(o.value.clone(), o.label.clone()))
                    .collect()
            };
            let mut initial: Vec<DeviceOverrideRow> = Vec::new();
            let mut next = 1u64;
            if let Some(map) = f.value.as_object() {
                for (name, kind_val) in map {
                    let raw_kind = match kind_val {
                        Value::Number(n) => n
                            .as_i64()
                            .map(|v| v.to_string())
                            .or_else(|| n.as_f64().map(|v| (v.round() as i64).to_string()))
                            .unwrap_or_default(),
                        Value::String(s) => s.trim().to_string(),
                        _ => String::new(),
                    };
                    let kind = if opts.iter().any(|o| o.value == raw_kind) {
                        raw_kind
                    } else {
                        default_kind.clone()
                    };
                    initial.push(DeviceOverrideRow {
                        id: next,
                        name: name.clone(),
                        kind,
                    });
                    next += 1;
                }
            }
            let next_id = RwSignal::new(next);
            let rows = RwSignal::new(initial);

            let on_add = Callback::new(move |_: ()| {
                rows.update(|list| {
                    let id = next_id.get_untracked();
                    next_id.set(id + 1);
                    list.push(DeviceOverrideRow {
                        id,
                        name: String::new(),
                        kind: default_kind.clone(),
                    });
                });
            });

            let on_apply = Callback::new(move |_: ()| {
                let list = rows.get_untracked();
                let mut map = serde_json::Map::new();
                for r in list {
                    let name = r.name.trim().to_string();
                    if name.is_empty() {
                        continue;
                    }
                    let kind_num = r.kind.trim().parse::<i64>().unwrap_or(0);
                    map.insert(name, serde_json::json!(kind_num));
                }
                save_field.run(("DeviceTypeOverrides".to_string(), Value::Object(map)));
            });

            let editor = view! {
                <div style="display:flex;flex-direction:column;gap:5px;min-width:0;">
                    <For
                        each=move || rows.get()
                        key=|r| r.id
                        children=move |row| {
                            let id = row.id;
                            let name_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.name.clone())
                                    .unwrap_or_default()
                            });
                            let kind_sig = Signal::derive(move || {
                                rows.get()
                                    .iter()
                                    .find(|r| r.id == id)
                                    .map(|r| r.kind.clone())
                                    .unwrap_or_default()
                            });
                            let on_name = Callback::new(move |v: String| {
                                rows.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.name = v;
                                    }
                                });
                            });
                            let on_kind = Callback::new(move |v: String| {
                                rows.update(|list| {
                                    if let Some(r) = list.iter_mut().find(|r| r.id == id) {
                                        r.kind = v;
                                    }
                                });
                            });
                            let on_remove = Callback::new(move |_: ()| {
                                rows.update(|list| {
                                    if let Some(pos) = list.iter().position(|r| r.id == id) {
                                        list.remove(pos);
                                    }
                                });
                            });
                            let opts_for_row = select_opts.clone();
                            view! {
                                <div style="display:flex;align-items:center;gap:6px;min-width:0;padding:5px 8px;border-radius:10px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid var(--line-soft,rgba(128,128,138,0.14));box-sizing:border-box;">
                                    <div style="flex:1 1 0;min-width:0;">
                                        <Field
                                            value=name_sig
                                            placeholder="设备名称（例如 MX Master 3）"
                                            on_input=on_name
                                        />
                                    </div>
                                    <Select
                                        options=opts_for_row
                                        value=kind_sig
                                        width=128
                                        on_change=on_kind
                                    />
                                    <IconButton icon=IconName::TRASH label="删除" size=Size::Sm on_click=on_remove />
                                </div>
                            }
                        }
                    />
                </div>
                {move || {
                    rows.get().is_empty().then(|| view! {
                        <div style="font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.85));padding:4px 2px;">
                            "暂无设备覆盖项；同名设备以列表中的类型为准"
                        </div>
                    })
                }}
                <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;">
                    <Button
                        label="添加设备"
                        icon=IconName::PLUS
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_add
                    />
                    <Button
                        label="应用修改"
                        variant=ButtonVariant::Primary
                        size=Size::Sm
                        on_click=on_apply
                    />
                </div>
            }
            .into_any();
            widget_stack_row(label.clone(), hint.clone(), editor)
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

    let id_for_action = instance_id.clone();
    let run_action = Callback::new(move |action: String| {
        let id = id_for_action.clone();
        spawn_local(async move {
            let schema_id = id.clone();
            match ipc_call::<Value>(
                "widgets.action",
                serde_json::json!({ "instanceId": id, "action": action }),
            )
            .await
            {
                Ok(res) => {
                    let ok = res.get("ok").and_then(|v| v.as_bool()).unwrap_or(true);
                    if !ok {
                        let detail = res
                            .get("result")
                            .and_then(|v| v.as_str())
                            .filter(|s| !s.trim().is_empty())
                            .unwrap_or("宿主进程未响应该操作");
                        toast_with(format!("执行失败：{detail}"), Tone::Danger, None);
                    }
                }
                Err(e) => {
                    toast_with(format!("执行失败：{e}"), Tone::Danger, None);
                }
            }
            if let Ok(res) = ipc_call::<WidgetSchemaResult>(
                "widgets.getSchema",
                serde_json::json!({ "instanceId": schema_id }),
            )
            .await
            {
                schema.set(res);
            }
        });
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
                                                .map(|f| render_widget_field(f, save_field, save_fields, run_action))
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
