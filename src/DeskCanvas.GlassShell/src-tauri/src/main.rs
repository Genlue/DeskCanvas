#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::fs::OpenOptions;
use std::io::{BufRead, BufReader, Write};
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};
use tauri::{LogicalPosition, LogicalSize, Manager, State, WindowEvent};

const PIPE_PATH: &str = r"\\.\pipe\DeskCanvas.GlassUi.v1";
static NEXT_IPC_ID: AtomicU64 = AtomicU64::new(1);

#[cfg(windows)]
#[link(name = "shell32")]
extern "system" {
    fn SetCurrentProcessExplicitAppUserModelID(app_id: *const u16) -> i32;
    fn ExtractIconExW(
        lpsz_file: *const u16,
        n_icon_index: i32,
        phicon_large: *mut isize,
        phicon_small: *mut isize,
        n_icons: u32,
    ) -> u32;
}

#[cfg(windows)]
#[link(name = "user32")]
extern "system" {
    fn SendMessageW(hwnd: isize, msg: u32, wparam: usize, lparam: isize) -> isize;
    #[cfg(target_pointer_width = "64")]
    fn SetClassLongPtrW(hwnd: isize, index: i32, new_long: isize) -> isize;
    #[cfg(target_pointer_width = "32")]
    fn SetClassLongW(hwnd: isize, index: i32, new_long: isize) -> isize;
}

#[cfg(windows)]
fn apply_exe_window_icon(win: &tauri::WebviewWindow) {
    const WM_SETICON: u32 = 0x0080;
    const ICON_SMALL: usize = 0;
    const ICON_BIG: usize = 1;
    const GCLP_HICON: i32 = -14;
    const GCLP_HICONSM: i32 = -34;

    let Ok(hwnd) = win.hwnd() else { return };
    let Ok(exe) = std::env::current_exe() else { return };
    let wide: Vec<u16> = exe
        .as_os_str()
        .to_string_lossy()
        .encode_utf16()
        .chain(std::iter::once(0))
        .collect();

    let mut large: isize = 0;
    let mut small: isize = 0;
    unsafe {
        let extracted = ExtractIconExW(wide.as_ptr(), 0, &mut large, &mut small, 1);
        if extracted > 0 {
            let raw_hwnd = hwnd.0 as isize;
            if large != 0 {
                #[cfg(target_pointer_width = "64")]
                let _ = SetClassLongPtrW(raw_hwnd, GCLP_HICON, large);
                #[cfg(target_pointer_width = "32")]
                let _ = SetClassLongW(raw_hwnd, GCLP_HICON, large);
                SendMessageW(raw_hwnd, WM_SETICON, ICON_BIG, large);
            }
            if small != 0 {
                #[cfg(target_pointer_width = "64")]
                let _ = SetClassLongPtrW(raw_hwnd, GCLP_HICONSM, small);
                #[cfg(target_pointer_width = "32")]
                let _ = SetClassLongW(raw_hwnd, GCLP_HICONSM, small);
                SendMessageW(raw_hwnd, WM_SETICON, ICON_SMALL, small);
            }
        }
    }
}

#[cfg(not(windows))]
fn apply_exe_window_icon(_win: &tauri::WebviewWindow) {}

#[cfg(windows)]
fn apply_process_app_user_model_id(launch: &LaunchContext) {
    let app_id = match launch.mode.as_str() {
        "native-app" => match launch.page.as_deref() {
            Some("notes") => "DeskCanvas.App.Notes",
            Some("reminders") => "DeskCanvas.App.Reminders",
            Some("calendar") => "DeskCanvas.App.Calendar",
            Some("clock") => "DeskCanvas.App.Clock",
            Some("schedule") => "DeskCanvas.App.Schedule",
            Some("weather") => "DeskCanvas.App.Weather",
            Some("maps") => "DeskCanvas.App.Maps",
            Some("clipboard") => "DeskCanvas.App.Clipboard",
            _ => "DeskCanvas.App.Generic",
        },
        "widget-settings" => "DeskCanvas.WidgetSettings",
        "context-menu" => "DeskCanvas.ContextMenu",
        "onboarding" => "DeskCanvas.Onboarding",
        "update" => "DeskCanvas.Update",
        _ => "DeskCanvas.Settings",
    };
    let wide: Vec<u16> = app_id.encode_utf16().chain(std::iter::once(0)).collect();
    unsafe {
        let _ = SetCurrentProcessExplicitAppUserModelID(wide.as_ptr());
    }
}

fn infer_native_app_from_exe() -> Option<String> {
    let exe = std::env::current_exe().ok()?;
    let stem = exe.file_stem()?.to_string_lossy().to_ascii_lowercase();
    let app = match stem.as_str() {
        "deskcanvas.notes" | "notes" => "notes",
        "deskcanvas.reminders" | "reminders" => "reminders",
        "deskcanvas.calendar" | "calendar" => "calendar",
        "deskcanvas.clock" | "clock" => "clock",
        "deskcanvas.weather" | "weather" => "weather",
        "deskcanvas.maps" | "maps" => "maps",
        "deskcanvas.schedule" | "schedule" => "schedule",
        "deskcanvas.clipboard" | "clipboard" => "clipboard",
        _ => return None,
    };
    Some(app.to_string())
}

#[cfg(not(windows))]
fn apply_process_app_user_model_id(_launch: &LaunchContext) {}

fn now_ms() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as u64)
        .unwrap_or(0)
}

pub struct FocusHoldState {
    ignore_blur_until_ms: AtomicU64,
}

impl FocusHoldState {
    fn new() -> Self {
        Self {
            ignore_blur_until_ms: AtomicU64::new(0),
        }
    }

    fn hold_for(&self, ms: u64) {
        let until = now_ms().saturating_add(ms);
        self.ignore_blur_until_ms.store(until, Ordering::SeqCst);
    }

    fn is_held(&self) -> bool {
        now_ms() < self.ignore_blur_until_ms.load(Ordering::SeqCst)
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct LaunchContext {
    pub mode: String,
    pub page: Option<String>,
    pub target: Option<String>,
    pub instance_id: Option<String>,
    pub x: Option<i32>,
    pub y: Option<i32>,
}

impl LaunchContext {
    fn from_args() -> Self {
        let mut args = std::env::args().skip(1);
        let mut mode: Option<String> = None;
        let mut page = None;
        let mut target = None;
        let mut instance_id = None;
        let mut x = None;
        let mut y = None;

        while let Some(arg) = args.next() {
            match arg.as_str() {
                "--mode" => {
                    if let Some(v) = args.next() {
                        mode = Some(v);
                    }
                }
                "--page" => page = args.next(),
                "--target" => target = args.next(),
                "--instance" => instance_id = args.next(),
                "--x" => x = args.next().and_then(|v| v.parse().ok()),
                "--y" => y = args.next().and_then(|v| v.parse().ok()),
                _ => {}
            }
        }

        if mode.is_none() {
            if let Some(inferred_app) = infer_native_app_from_exe() {
                mode = Some(String::from("native-app"));
                if page.is_none() {
                    page = Some(inferred_app);
                }
            }
        }

        Self {
            mode: mode.unwrap_or_else(|| String::from("settings")),
            page,
            target,
            instance_id,
            x,
            y,
        }
    }
}

#[tauri::command]
fn get_launch_context(state: State<'_, LaunchContext>) -> LaunchContext {
    state.inner().clone()
}

#[tauri::command]
async fn ipc_call(method: String, params: Option<Value>) -> Result<Value, String> {
    let req_id = NEXT_IPC_ID.fetch_add(1, Ordering::Relaxed);
    tauri::async_runtime::spawn_blocking(move || {
        const ERROR_PIPE_BUSY: i32 = 231;
        let mut pipe = None;
        let mut last_err = None;
        for attempt in 0..60u32 {
            match OpenOptions::new().read(true).write(true).open(PIPE_PATH) {
                Ok(f) => {
                    pipe = Some(f);
                    break;
                }
                Err(e) if e.raw_os_error() == Some(ERROR_PIPE_BUSY) && attempt < 59 => {
                    last_err = Some(e);
                    let wait_ms = (10 + (attempt as u64) * 2).min(50);
                    std::thread::sleep(std::time::Duration::from_millis(wait_ms));
                }
                Err(e) => {
                    last_err = Some(e);
                    break;
                }
            }
        }
        let mut pipe = pipe.ok_or_else(|| {
            let e = last_err
                .map(|er| er.to_string())
                .unwrap_or_else(|| "unknown pipe error".to_string());
            format!("无法连接到 DeskCanvas 宿主进程 ({PIPE_PATH}): {e}")
        })?;

        let req = json!({
            "id": req_id.to_string(),
            "method": method,
            "params": params.unwrap_or_else(|| json!({})),
        });

        let payload = format!("{}\n", req);
        pipe.write_all(payload.as_bytes())
            .and_then(|_| pipe.flush())
            .map_err(|e| format!("IPC 发送失败: {e}"))?;

        let mut reader = BufReader::new(pipe);
        let mut line = String::new();
        reader
            .read_line(&mut line)
            .map_err(|e| format!("IPC 读取失败: {e}"))?;

        let resp: Value =
            serde_json::from_str(line.trim()).map_err(|e| format!("IPC JSON 解析失败: {e}"))?;

        if resp.get("ok").and_then(|v| v.as_bool()) == Some(true) {
            Ok(resp.get("result").cloned().unwrap_or(Value::Null))
        } else {
            Err(resp
                .get("error")
                .and_then(|v| v.as_str())
                .unwrap_or("未知宿主错误")
                .to_string())
        }
    })
    .await
    .map_err(|e| format!("IPC 后台任务异常: {e}"))?
}

#[tauri::command]
fn window_show(
    app: tauri::AppHandle,
    launch: State<'_, LaunchContext>,
    hold: State<'_, FocusHoldState>,
) {
    hold.hold_for(350);
    if let Some(win) = app.get_webview_window("main") {
        if launch.mode == "native-app" {
            apply_exe_window_icon(&win);
        }
        let _ = win.show();
        let _ = win.set_focus();
    }
}

#[tauri::command]
fn window_resize(
    app: tauri::AppHandle,
    launch: State<'_, LaunchContext>,
    width: f64,
    height: f64,
) {
    if let Some(win) = app.get_webview_window("main") {
        let (w, mut h) = if launch.mode == "context-menu" {
            (width.clamp(220.0, 420.0), height.clamp(120.0, 820.0))
        } else {
            (width.max(320.0), height.max(240.0))
        };

        if launch.mode == "context-menu" {
            if let Ok(Some(mon)) = win.current_monitor() {
                let scale = mon.scale_factor().max(1.0);
                let mon_x = mon.position().x as f64 / scale;
                let mon_y = mon.position().y as f64 / scale;
                let mon_w = mon.size().width as f64 / scale;
                let mon_h = mon.size().height as f64 / scale;
                let max_h = (mon_h - 24.0).max(200.0);
                if h > max_h {
                    h = max_h;
                }
                let raw_x = launch.x.unwrap_or(100) as f64;
                let raw_y = launch.y.unwrap_or(100) as f64;
                let clamped_x = if raw_x + w > mon_x + mon_w - 8.0 {
                    (mon_x + mon_w - w - 8.0).max(mon_x + 8.0)
                } else {
                    raw_x.max(mon_x + 8.0)
                };
                let clamped_y = if raw_y + h > mon_y + mon_h - 12.0 {
                    (mon_y + mon_h - h - 12.0).max(mon_y + 8.0)
                } else {
                    raw_y.max(mon_y + 8.0)
                };
                let _ = win.set_position(LogicalPosition::new(clamped_x, clamped_y));
            }
        }
        let _ = win.set_size(LogicalSize::new(w, h));
    }
}

#[tauri::command]
fn menu_hold_focus(app: tauri::AppHandle, hold: State<'_, FocusHoldState>, ms: u64) {
    hold.hold_for(ms.min(2000));
    if let Some(win) = app.get_webview_window("main") {
        let _ = win.set_focus();
    }
}

#[tauri::command]
fn window_close(app: tauri::AppHandle) {
    if let Some(win) = app.get_webview_window("main") {
        let _ = win.close();
    }
}

#[tauri::command]
fn window_minimize(app: tauri::AppHandle) {
    if let Some(win) = app.get_webview_window("main") {
        let _ = win.minimize();
    }
}

#[tauri::command]
fn window_toggle_maximize(app: tauri::AppHandle) {
    if let Some(win) = app.get_webview_window("main") {
        if win.is_maximized().unwrap_or(false) {
            let _ = win.unmaximize();
        } else {
            let _ = win.maximize();
        }
    }
}

fn main() {
    let launch = LaunchContext::from_args();
    apply_process_app_user_model_id(&launch);
    let launch_for_setup = launch.clone();
    let is_context_menu = launch.mode == "context-menu";
    let hold_state = FocusHoldState::new();

    tauri::Builder::default()
        .manage(launch)
        .manage(hold_state)
        .invoke_handler(tauri::generate_handler![
            glass_design_host::capture_backdrop,
            get_launch_context,
            ipc_call,
            window_show,
            window_resize,
            menu_hold_focus,
            window_close,
            window_minimize,
            window_toggle_maximize
        ])
        .setup(move |app| {
            glass_design_host::install(app.handle())?;

            if let Some(win) = app.get_webview_window("main") {
                match launch_for_setup.mode.as_str() {
                    "context-menu" => {
                        let _ = win.set_size(LogicalSize::new(272.0, 440.0));
                        let _ = win.set_min_size(Some(LogicalSize::new(220.0, 120.0)));
                        let _ = win.set_resizable(false);
                        let _ = win.set_always_on_top(true);
                        let _ = win.set_skip_taskbar(true);
                        if let (Some(x), Some(y)) = (launch_for_setup.x, launch_for_setup.y) {
                            let _ = win.set_position(LogicalPosition::new(x as f64, y as f64));
                        }
                    }
                    "onboarding" => {
                        let _ = win.set_decorations(false);
                        let _ = win.set_shadow(true);
                        let _ = win.set_resizable(true);
                        let _ = win.set_title("欢迎使用 DeskCanvas 5.0");
                        let _ = win.set_size(LogicalSize::new(860.0, 620.0));
                        let _ = win.set_min_size(Some(LogicalSize::new(740.0, 540.0)));
                        let _ = win.center();
                    }
                    "widget-settings" => {
                        let _ = win.set_shadow(true);
                        let _ = win.set_size(LogicalSize::new(680.0, 720.0));
                        let _ = win.set_min_size(Some(LogicalSize::new(520.0, 480.0)));
                        let _ = win.center();
                    }
                    "update" => {
                        let _ = win.set_decorations(false);
                        let _ = win.set_shadow(true);
                        let _ = win.set_resizable(false);
                        let _ = win.set_title("软件更新");
                        let _ = win.set_size(LogicalSize::new(560.0, 640.0));
                        let _ = win.set_min_size(Some(LogicalSize::new(560.0, 640.0)));
                        let _ = win.center();
                    }
                    "native-app" => {
                        let _ = win.set_shadow(true);
                        apply_exe_window_icon(&win);
                        let (title, w, h) = match launch_for_setup.page.as_deref() {
                            Some("notes") => ("备忘录", 920.0, 660.0),
                            Some("reminders") => ("提醒事项", 880.0, 640.0),
                            Some("calendar") => ("日历", 1020.0, 720.0),
                            Some("clock") => ("时钟", 760.0, 620.0),
                            Some("schedule") => ("课程表", 1040.0, 720.0),
                            Some("weather") => ("天气", 980.0, 700.0),
                            Some("maps") => ("地图", 1120.0, 740.0),
                            Some("clipboard") => ("剪贴板", 860.0, 620.0),
                            _ => ("DeskCanvas", 920.0, 660.0),
                        };
                        let _ = win.set_title(title);
                        let _ = win.set_size(LogicalSize::new(w, h));
                        let _ = win.set_min_size(Some(LogicalSize::new(620.0, 480.0)));
                        let _ = win.center();
                    }
                    _ => {
                        let _ = win.set_shadow(true);
                        let _ = win.set_size(LogicalSize::new(1040.0, 740.0));
                        let _ = win.set_min_size(Some(LogicalSize::new(780.0, 540.0)));
                        let _ = win.center();
                    }
                }
            }

            Ok(())
        })
        .on_window_event(move |window, event| {
            if is_context_menu {
                if let WindowEvent::Focused(false) = event {
                    let hold = window.state::<FocusHoldState>();
                    if hold.is_held() {
                        let _ = window.set_focus();
                    } else {
                        let _ = window.close();
                    }
                }
            }
        })
        .run(tauri::generate_context!())
        .expect("error while running DeskCanvas GlassShell");
}
