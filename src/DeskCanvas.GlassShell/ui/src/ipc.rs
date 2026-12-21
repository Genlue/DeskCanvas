use serde::{Deserialize, Serialize};
use serde_json::Value;
use wasm_bindgen::prelude::*;

#[wasm_bindgen]
extern "C" {
    #[wasm_bindgen(js_namespace = ["window", "__TAURI__", "core"], catch)]
    async fn invoke(cmd: &str, args: JsValue) -> Result<JsValue, JsValue>;
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct LaunchContext {
    pub mode: String,
    pub page: Option<String>,
    pub target: Option<String>,
    pub instance_id: Option<String>,
    pub x: Option<i32>,
    pub y: Option<i32>,
}

// ── Theme & Appearance DTOs ───────────────────────────────────────────────────

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct FocusLinkDto {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default = "default_150")]
    pub switch_delay_ms: i32,
    #[serde(default = "default_follow")]
    pub focused_surface: String,
    #[serde(default = "default_follow")]
    pub unfocused_surface: String,
    #[serde(default)]
    pub whitelist: Vec<String>,
}

fn default_150() -> i32 { 150 }
fn default_follow() -> String { "Follow".to_string() }

impl Default for FocusLinkDto {
    fn default() -> Self {
        Self {
            enabled: false,
            switch_delay_ms: 150,
            focused_surface: "Follow".to_string(),
            unfocused_surface: "Follow".to_string(),
            whitelist: Vec::new(),
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TintDto {
    #[serde(default)]
    pub enabled: bool,
    pub color_hex: Option<String>,
    #[serde(default = "default_tint_strength")]
    pub strength: f64,
}

fn default_tint_strength() -> f64 { 0.35 }

impl Default for TintDto {
    fn default() -> Self {
        Self {
            enabled: false,
            color_hex: None,
            strength: 0.35,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LiquidGlassDto {
    #[serde(default = "default_clarity")]
    pub clarity: f64,
    #[serde(default = "default_100")]
    pub face_opacity: f64,
    #[serde(default = "default_100")]
    pub face_gain: f64,
    #[serde(default = "default_100")]
    pub face_fill: f64,
    #[serde(default = "default_120")]
    pub rim_scale: f64,
    #[serde(default = "default_30")]
    pub highlight_scale: f64,
    #[serde(default = "default_46")]
    pub ring_scale: f64,
    #[serde(default = "default_25")]
    pub edge_bias: f64,
    #[serde(default = "default_50")]
    pub arc_spread: f64,
    #[serde(default)]
    pub live_sampling: bool,
    #[serde(default = "default_10_i32")]
    pub live_sampling_interval: i32,
    #[serde(default = "default_50")]
    pub backdrop_clarity: f64,
    #[serde(default = "default_100")]
    pub refraction_strength: f64,
    #[serde(default = "default_100")]
    pub lens_height: f64,
    #[serde(default)]
    pub chromatic_dispersion: f64,
    #[serde(default = "default_100")]
    pub edge_blur_scale: f64,
}

fn default_clarity() -> f64 { 72.0 }
fn default_100() -> f64 { 100.0 }
fn default_120() -> f64 { 120.0 }
fn default_30() -> f64 { 30.0 }
fn default_46() -> f64 { 46.0 }
fn default_25() -> f64 { 25.0 }
fn default_50() -> f64 { 50.0 }
fn default_10_i32() -> i32 { 10 }

impl Default for LiquidGlassDto {
    fn default() -> Self {
        Self {
            clarity: 72.0,
            face_opacity: 100.0,
            face_gain: 100.0,
            face_fill: 100.0,
            rim_scale: 120.0,
            highlight_scale: 30.0,
            ring_scale: 46.0,
            edge_bias: 25.0,
            arc_spread: 50.0,
            live_sampling: false,
            live_sampling_interval: 10,
            backdrop_clarity: 50.0,
            refraction_strength: 100.0,
            lens_height: 100.0,
            chromatic_dispersion: 0.0,
            edge_blur_scale: 100.0,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ThemeDto {
    pub dark_mode: Option<bool>,
    #[serde(default)]
    pub auto_theme: bool,
    #[serde(default)]
    pub widget_style: String,
    #[serde(default)]
    pub dim_widgets: String,
    pub host_accent_color: Option<String>,
    #[serde(default)]
    pub font_family: String,
    #[serde(default = "default_one")]
    pub opacity_level: f64,
    #[serde(default)]
    pub text_shadow_enabled: bool,
    #[serde(default = "default_50")]
    pub text_shadow_strength: f64,
    #[serde(default = "default_100")]
    pub full_color_highlight: f64,
    #[serde(default = "default_dark_bg")]
    pub solid_background_dark: String,
    #[serde(default = "default_light_bg")]
    pub solid_background_light: String,
    #[serde(default)]
    pub focus_link: FocusLinkDto,
    #[serde(default)]
    pub tint: TintDto,
    #[serde(default)]
    pub liquid_glass: LiquidGlassDto,
}

fn default_one() -> f64 { 1.0 }
fn default_dark_bg() -> String { "#1C1C1E".to_string() }
fn default_light_bg() -> String { "#FFFFFF".to_string() }

impl Default for ThemeDto {
    fn default() -> Self {
        Self {
            dark_mode: None,
            auto_theme: false,
            widget_style: "FullColor".to_string(),
            dim_widgets: "Automatically".to_string(),
            host_accent_color: None,
            font_family: "Microsoft YaHei UI".to_string(),
            opacity_level: 1.0,
            text_shadow_enabled: false,
            text_shadow_strength: 50.0,
            full_color_highlight: 100.0,
            solid_background_dark: "#1C1C1E".to_string(),
            solid_background_light: "#FFFFFF".to_string(),
            focus_link: FocusLinkDto::default(),
            tint: TintDto::default(),
            liquid_glass: LiquidGlassDto::default(),
        }
    }
}

// ── Layout, Dimensions, Region, Launcher, General, Advanced DTOs ─────────────

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LayoutDto {
    #[serde(default)]
    pub grid_mode: String,
    #[serde(default)]
    pub snap_size: bool,
    #[serde(default)]
    pub lock_size: bool,
    #[serde(default)]
    pub snap_position: bool,
    #[serde(default)]
    pub lock_position: bool,
    #[serde(default)]
    pub prohibit_overlap: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DimensionsDto {
    #[serde(default = "default_size")]
    pub size: i32,
    #[serde(default = "default_margin")]
    pub margin: i32,
    #[serde(default = "default_radius")]
    pub radius: i32,
}

fn default_size() -> i32 { 72 }
fn default_margin() -> i32 { 10 }
fn default_radius() -> i32 { 36 }

impl Default for DimensionsDto {
    fn default() -> Self {
        Self { size: 72, margin: 10, radius: 36 }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RegionDto {
    #[serde(default)]
    pub language: String,
    #[serde(default)]
    pub default_region_name: String,
}

impl Default for RegionDto {
    fn default() -> Self {
        Self {
            language: "zh-Hans".to_string(),
            default_region_name: String::new(),
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LauncherDto {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default)]
    pub hotkey: String,
    #[serde(default)]
    pub search_hotkey: String,
    #[serde(default)]
    pub take_over_system_hotkeys: bool,
    #[serde(default)]
    pub search_placeholder: String,
    #[serde(default = "default_cols")]
    pub columns: i32,
    #[serde(default = "default_height")]
    pub height: i32,
    #[serde(default = "default_gap")]
    pub gap_percent: i32,
    #[serde(default = "default_row_gap")]
    pub row_gap_percent: i32,
    #[serde(default = "default_corner")]
    pub corner_radius: i32,
    #[serde(default)]
    pub use_widget_corner_radius: bool,
    #[serde(default)]
    pub file_search: bool,
    #[serde(default)]
    pub auto_start_everything: bool,
    #[serde(default)]
    pub recent_apps: bool,
    #[serde(default)]
    pub space_shows_recent_launches: bool,
    #[serde(default = "default_recent_count")]
    pub space_recent_launches_count: i32,
    #[serde(default)]
    pub sort_mode: String,
    #[serde(default)]
    pub preview_bar: bool,
    #[serde(default)]
    pub animate_summon: bool,
    #[serde(default)]
    pub clipboard_history: bool,
    #[serde(default = "default_retention")]
    pub clipboard_retention_days: i32,
    #[serde(default)]
    pub show_names: bool,
    #[serde(default = "default_name_lines")]
    pub name_lines: i32,
    #[serde(default)]
    pub use_global_theme: bool,
    #[serde(default)]
    pub glass_sample_screen: bool,
    #[serde(default)]
    pub web_search: bool,
    #[serde(default)]
    pub search_engine: String,
    #[serde(default)]
    pub search_engine_url: String,
    #[serde(default = "default_web_results")]
    pub web_result_count: i32,
    #[serde(default)]
    pub block_fullscreen: bool,
    #[serde(default)]
    pub folder: String,
}

fn default_cols() -> i32 { 6 }
fn default_height() -> i32 { 520 }
fn default_gap() -> i32 { 16 }
fn default_row_gap() -> i32 { 18 }
fn default_corner() -> i32 { 24 }
fn default_recent_count() -> i32 { 8 }
fn default_retention() -> i32 { 7 }
fn default_name_lines() -> i32 { 2 }
fn default_web_results() -> i32 { 5 }

impl Default for LauncherDto {
    fn default() -> Self {
        Self {
            enabled: false,
            hotkey: "Alt+Space".to_string(),
            search_hotkey: "Alt+Shift+Space".to_string(),
            take_over_system_hotkeys: false,
            search_placeholder: String::new(),
            columns: 6,
            height: 520,
            gap_percent: 16,
            row_gap_percent: 18,
            corner_radius: 24,
            use_widget_corner_radius: true,
            file_search: true,
            auto_start_everything: true,
            recent_apps: true,
            space_shows_recent_launches: false,
            space_recent_launches_count: 8,
            sort_mode: "Name".to_string(),
            preview_bar: true,
            animate_summon: true,
            clipboard_history: false,
            clipboard_retention_days: 7,
            show_names: true,
            name_lines: 2,
            use_global_theme: true,
            glass_sample_screen: true,
            web_search: true,
            search_engine: "google".to_string(),
            search_engine_url: String::new(),
            web_result_count: 5,
            block_fullscreen: true,
            folder: String::new(),
        }
    }
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GeneralDto {
    #[serde(default)]
    pub run_on_startup: bool,
    #[serde(default)]
    pub show_tray_icon: bool,
    #[serde(default)]
    pub fullscreen_behavior: String,
    #[serde(default)]
    pub active_profile: String,
    #[serde(default)]
    pub profiles: Vec<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AdvancedDto {
    #[serde(default)]
    pub http_proxy: String,
    #[serde(default)]
    pub update_interval: String,
    #[serde(default)]
    pub update_url: String,
    #[serde(default)]
    pub data_folder: String,
    #[serde(default)]
    pub cache_folder: String,
    #[serde(default)]
    pub profiles_folder: String,
    #[serde(default)]
    pub app_version: String,
    #[serde(default)]
    pub last_update_status: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SettingsSnapshot {
    #[serde(default)]
    pub theme: ThemeDto,
    #[serde(default)]
    pub layout: LayoutDto,
    #[serde(default)]
    pub dimensions: DimensionsDto,
    #[serde(default)]
    pub region: RegionDto,
    #[serde(default)]
    pub launcher: LauncherDto,
    #[serde(default)]
    pub general: GeneralDto,
    #[serde(default)]
    pub advanced: AdvancedDto,
}

// ── Gallery DTOs ──────────────────────────────────────────────────────────────

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GallerySpanDto {
    #[serde(default)]
    pub columns: i32,
    #[serde(default)]
    pub rows: i32,
    #[serde(default)]
    pub label: String,
    #[serde(default)]
    pub preview_file: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GalleryItemDto {
    #[serde(default)]
    pub assembly: String,
    #[serde(default)]
    pub sub_type: String,
    #[serde(default)]
    pub title: String,
    #[serde(default)]
    pub slug: String,
    #[serde(default)]
    pub category: String,
    #[serde(default)]
    pub category_label: String,
    #[serde(default)]
    pub default_columns: i32,
    #[serde(default)]
    pub default_rows: i32,
    #[serde(default)]
    pub preview_file: String,
    #[serde(default)]
    pub spans: Vec<GallerySpanDto>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GalleryCategoryDto {
    #[serde(default)]
    pub key: String,
    #[serde(default)]
    pub label: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GalleryCatalogResult {
    #[serde(default)]
    pub categories: Vec<GalleryCategoryDto>,
    #[serde(default)]
    pub items: Vec<GalleryItemDto>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PlaceWidgetResult {
    #[serde(default)]
    pub placed: bool,
    #[serde(default)]
    pub screen_name: Option<String>,
    #[serde(default)]
    pub error: Option<String>,
}

// ── MultiScreen DTOs ──────────────────────────────────────────────────────────

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScreenGridDto {
    #[serde(default)]
    pub columns: i32,
    #[serde(default)]
    pub rows: i32,
    #[serde(default)]
    pub cell_percent: f64,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScreenWidgetDto {
    #[serde(default)]
    pub instance_id: String,
    #[serde(default)]
    pub assembly: String,
    #[serde(default)]
    pub r#type: String,
    #[serde(default)]
    pub title: String,
    #[serde(default)]
    pub category_label: String,
    #[serde(default)]
    pub width: i32,
    #[serde(default)]
    pub height: i32,
    #[serde(default)]
    pub x: i32,
    #[serde(default)]
    pub y: i32,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AttachedScreenDto {
    pub config_id: Option<String>,
    #[serde(default)]
    pub device_name: String,
    #[serde(default)]
    pub friendly_name: String,
    #[serde(default)]
    pub hardware_id: String,
    #[serde(default)]
    pub is_primary: bool,
    #[serde(default)]
    pub is_internal: bool,
    #[serde(default)]
    pub binding_status: String,
    #[serde(default)]
    pub width: i32,
    #[serde(default)]
    pub height: i32,
    #[serde(default)]
    pub scaling_percent: i32,
    #[serde(default)]
    pub alias: String,
    #[serde(default)]
    pub display_name: String,
    #[serde(default)]
    pub has_custom_grid: bool,
    #[serde(default)]
    pub grid: ScreenGridDto,
    #[serde(default)]
    pub has_custom_margin: bool,
    #[serde(default)]
    pub margin: f64,
    #[serde(default)]
    pub has_custom_radius: bool,
    #[serde(default)]
    pub radius: f64,
    #[serde(default)]
    pub content_scale: f64,
    #[serde(default)]
    pub widget_count: usize,
    #[serde(default)]
    pub widgets: Vec<ScreenWidgetDto>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DetachedScreenDto {
    #[serde(default)]
    pub config_id: String,
    #[serde(default)]
    pub display_name: String,
    #[serde(default)]
    pub alias: String,
    #[serde(default)]
    pub key: String,
    #[serde(default)]
    pub widget_count: usize,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScreensListResult {
    #[serde(default)]
    pub attached: Vec<AttachedScreenDto>,
    #[serde(default)]
    pub detached: Vec<DetachedScreenDto>,
    #[serde(default)]
    pub widgets_hidden: bool,
}

// ── Widget Editor & Context Menu DTOs ─────────────────────────────────────────

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WidgetFieldOptionDto {
    #[serde(default)]
    pub value: String,
    #[serde(default)]
    pub label: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WidgetSchemaField {
    #[serde(default)]
    pub key: String,
    #[serde(default)]
    pub label: String,
    #[serde(default)]
    pub kind: String,
    #[serde(default)]
    pub value: Value,
    #[serde(default)]
    pub hint: Option<String>,
    #[serde(default)]
    pub placeholder: Option<String>,
    #[serde(default)]
    pub min: Option<f64>,
    #[serde(default)]
    pub max: Option<f64>,
    #[serde(default)]
    pub step: Option<f64>,
    #[serde(default)]
    pub unit: Option<String>,
    #[serde(default)]
    pub wire_int: bool,
    #[serde(default)]
    pub options: Vec<WidgetFieldOptionDto>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WidgetSchemaSection {
    #[serde(default)]
    pub title: String,
    #[serde(default)]
    pub fields: Vec<WidgetSchemaField>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WidgetSchemaResult {
    #[serde(default)]
    pub found: bool,
    #[serde(default)]
    pub instance_id: Option<String>,
    #[serde(default)]
    pub r#type: Option<String>,
    #[serde(default)]
    pub assembly: Option<String>,
    #[serde(default)]
    pub title: Option<String>,
    #[serde(default)]
    pub category: Option<String>,
    #[serde(default)]
    pub width: Option<i32>,
    #[serde(default)]
    pub height: Option<i32>,
    #[serde(default)]
    pub has_native_advanced: bool,
    #[serde(default)]
    pub native_advanced_label: Option<String>,
    #[serde(default)]
    pub sections: Vec<WidgetSchemaSection>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MenuActionItem {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub label: String,
    #[serde(default)]
    pub icon: String,
    #[serde(default)]
    pub danger: bool,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MenuSpanOption {
    #[serde(default)]
    pub columns: i32,
    #[serde(default)]
    pub rows: i32,
    #[serde(default)]
    pub label: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MenuActionsResult {
    #[serde(default)]
    pub target: String,
    #[serde(default)]
    pub instance_id: Option<String>,
    #[serde(default)]
    pub widget_title: Option<String>,
    #[serde(default)]
    pub width: Option<i32>,
    #[serde(default)]
    pub height: Option<i32>,
    #[serde(default)]
    pub allowed_spans: Vec<MenuSpanOption>,
    #[serde(default)]
    pub items: Vec<MenuActionItem>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ResizeWidgetResult {
    #[serde(default)]
    pub resized: bool,
    #[serde(default)]
    pub width: i32,
    #[serde(default)]
    pub height: i32,
}

// ── Tauri Bridge Calls ────────────────────────────────────────────────────────

pub async fn get_launch_context() -> LaunchContext {
    let args = JsValue::from(js_sys::Object::new());
    match invoke("get_launch_context", args).await {
        Ok(v) => serde_wasm_bindgen::from_value(v).unwrap_or(LaunchContext {
            mode: "settings".to_string(),
            ..Default::default()
        }),
        Err(_) => LaunchContext {
            mode: "settings".to_string(),
            ..Default::default()
        },
    }
}

pub async fn ipc_call<T: for<'de> Deserialize<'de>>(
    method: &str,
    params: Value,
) -> Result<T, String> {
    let payload = serde_json::json!({
        "method": method,
        "params": params,
    });
    let js_args = serde_wasm_bindgen::to_value(&payload).map_err(|e| e.to_string())?;
    let res = invoke("ipc_call", js_args)
        .await
        .map_err(|e| format!("{e:?}"))?;
    serde_wasm_bindgen::from_value(res).map_err(|e| e.to_string())
}

pub async fn show_window() {
    let args = JsValue::from(js_sys::Object::new());
    let _ = invoke("window_show", args).await;
}

pub async fn resize_window(width: f64, height: f64) {
    if let Ok(args) = serde_wasm_bindgen::to_value(&serde_json::json!({
        "width": width,
        "height": height,
    })) {
        let _ = invoke("window_resize", args).await;
    }
}

pub async fn hold_menu_focus(ms: u64) {
    if let Ok(args) = serde_wasm_bindgen::to_value(&serde_json::json!({ "ms": ms })) {
        let _ = invoke("menu_hold_focus", args).await;
    }
}

pub async fn close_window() {
    let args = JsValue::from(js_sys::Object::new());
    let _ = invoke("window_close", args).await;
}

pub async fn minimize_window() {
    let args = JsValue::from(js_sys::Object::new());
    let _ = invoke("window_minimize", args).await;
}

pub async fn toggle_maximize_window() {
    let args = JsValue::from(js_sys::Object::new());
    let _ = invoke("window_toggle_maximize", args).await;
}
