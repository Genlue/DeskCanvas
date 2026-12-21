use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::Deserialize;
use serde_json::{json, Value};

use crate::ipc::{close_window, ipc_call, minimize_window, toggle_maximize_window};
use crate::set_shell_theme;
use crate::ui_helpers::{copy_to_clipboard, use_glass_context_menu, GlassMenuItem};

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct CalendarSubDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    name: String,
    #[serde(default)]
    color: String,
    #[serde(default)]
    read_only: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct CalendarAccountDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    provider: String,
    #[serde(default)]
    display_name: String,
    #[serde(default)]
    server_url: String,
    #[serde(default)]
    username: String,
    #[serde(default)]
    last_error: Option<String>,
    #[serde(default)]
    calendars: Vec<CalendarSubDto>,
}

/// One selectable target calendar in the event editor (local + writable CalDAV/iCloud calendars).
#[derive(Clone, Debug, Default)]
struct EventCalendarOption {
    id: String,
    label: String,
    name: String,
    color: String,
    #[allow(dead_code)]
    read_only: bool,
}

fn build_event_calendar_options(accounts: &[CalendarAccountDto]) -> Vec<EventCalendarOption> {
    let mut out = Vec::new();
    let mut local_pushed = false;
    for acct in accounts {
        let is_ics = acct.provider.eq_ignore_ascii_case("ICS");
        for cal in &acct.calendars {
            if cal.id == "local" {
                if local_pushed {
                    continue;
                }
                local_pushed = true;
                out.push(EventCalendarOption {
                    id: "local".to_string(),
                    label: "本地日历".to_string(),
                    name: if cal.name.is_empty() { "本地日历".to_string() } else { cal.name.clone() },
                    color: if cal.color.is_empty() { "#007AFF".to_string() } else { cal.color.clone() },
                    read_only: false,
                });
                continue;
            }
            // ICS 订阅始终只读；CalDAV/iCloud 只列出有写权限的日历
            if is_ics || cal.read_only || cal.id.is_empty() {
                continue;
            }
            let acct_name = if acct.display_name.is_empty() { "日历账户".to_string() } else { acct.display_name.clone() };
            out.push(EventCalendarOption {
                id: cal.id.clone(),
                label: format!("{} · {}", acct_name, if cal.name.is_empty() { "日历" } else { &cal.name }),
                name: if cal.name.is_empty() { "日历".to_string() } else { cal.name.clone() },
                color: if cal.color.is_empty() { "#007AFF".to_string() } else { cal.color.clone() },
                read_only: false,
            });
        }
    }
    if !local_pushed {
        out.insert(0, EventCalendarOption {
            id: "local".to_string(),
            label: "本地日历".to_string(),
            name: "本地日历".to_string(),
            color: "#007AFF".to_string(),
            read_only: false,
        });
    }
    out
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct AccountsResultDto {
    #[serde(default)]
    accounts: Vec<CalendarAccountDto>,
}

#[derive(Clone, Debug, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
struct CalendarEventDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    calendar_id: String,
    #[serde(default)]
    title: String,
    #[serde(default)]
    start: String,
    #[serde(default)]
    end: String,
    #[serde(default)]
    is_all_day: bool,
    #[serde(default)]
    accent_hex: String,
    #[serde(default)]
    calendar_name: String,
    #[serde(default)]
    location: Option<String>,
    #[serde(default)]
    notes: Option<String>,
    #[serde(default)]
    read_only: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct EventsResultDto {
    #[serde(default)]
    events: Vec<CalendarEventDto>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct SyncResultDto {
    #[serde(default)]
    ok: bool,
    #[serde(default)]
    message: String,
}

fn today_ymd() -> (i32, u32, u32) {
    let d = js_sys::Date::new_0();
    (d.get_full_year() as i32, d.get_month() + 1, d.get_date())
}

fn days_in_month(year: i32, month: u32) -> u32 {
    let d = js_sys::Date::new_with_year_month_day(year as u32, month as i32, 0);
    d.get_date()
}

fn first_weekday_sun0(year: i32, month: u32) -> u32 {
    let d = js_sys::Date::new_with_year_month_day(year as u32, (month - 1) as i32, 1);
    d.get_day()
}

fn format_ymd(y: i32, m: u32, d: u32) -> String {
    format!("{y:04}-{m:02}-{d:02}")
}

fn event_date_prefix(s: &str) -> &str {
    if s.len() >= 10 { &s[..10] } else { s }
}

fn event_hhmm(s: &str, fallback: &str) -> String {
    if s.len() >= 16 {
        s[11..16].to_string()
    } else {
        fallback.to_string()
    }
}

fn event_time_label(ev: &CalendarEventDto) -> String {
    if ev.is_all_day {
        "全天".to_string()
    } else if ev.start.len() >= 16 {
        if ev.end.len() >= 16 && &ev.end[11..16] != &ev.start[11..16] {
            format!("{} - {}", &ev.start[11..16], &ev.end[11..16])
        } else {
            ev.start[11..16].to_string()
        }
    } else {
        String::new()
    }
}

fn parse_ymd(s: &str) -> Option<(i32, u32, u32)> {
    let mut it = s.trim().split('-');
    let y = it.next()?.parse().ok()?;
    let m = it.next()?.parse().ok()?;
    let d = it.next()?.parse().ok()?;
    Some((y, m, d))
}

/// Friendly date label: `2026-12-21` -> `12月21日 · 周日`.
fn friendly_date(ymd: &str) -> String {
    let Some((y, m, d)) = parse_ymd(ymd) else {
        return ymd.to_string();
    };
    let js = js_sys::Date::new_with_year_month_day(y as u32, (m - 1) as i32, d as i32);
    let names = ["日", "一", "二", "三", "四", "五", "六"];
    let wd = names[(js.get_day() as usize) % 7];
    format!("{m}月{d}日 · 周{wd}")
}

/// Returns `HH:mm` one hour after `hhmm` (wraps within the same day).
fn add_hour(hhmm: &str) -> String {
    let mut it = hhmm.split(':');
    let h: u32 = it.next().and_then(|v| v.parse().ok()).unwrap_or(9);
    let m: u32 = it.next().and_then(|v| v.parse().ok()).unwrap_or(0);
    let total = (h * 60 + m + 60) % (24 * 60);
    format!("{:02}:{:02}", total / 60, total % 60)
}

/// All-day events first, then by start time, then by title.
fn sort_events(evs: &mut [CalendarEventDto]) {
    evs.sort_by(|a, b| {
        b.is_all_day
            .cmp(&a.is_all_day)
            .then_with(|| a.start.cmp(&b.start))
            .then_with(|| a.title.cmp(&b.title))
    });
}

const EVENT_COLORS: &[&str] = &["#007AFF", "#34C759", "#FF9500", "#FF3B30", "#AF52DE", "#5856D6"];

#[component]
pub fn CalendarPage() -> impl IntoView {
    let ctx_menu = use_glass_context_menu();
    let nav_hidden = RwSignal::new(false);
    let (ty, tm, td) = today_ymd();
    let cur_year = RwSignal::new(ty);
    let cur_month = RwSignal::new(tm);
    let selected_day = RwSignal::new(format_ymd(ty, tm, td));
    let view_mode = RwSignal::new("month".to_string()); // "month" | "agenda"

    let accounts = RwSignal::new(Vec::<CalendarAccountDto>::new());
    let events = RwSignal::new(Vec::<CalendarEventDto>::new());
    let hidden_cals = RwSignal::new(Vec::<String>::new());
    let syncing = RwSignal::new(false);

    // Inline panels: None | "event" | "caldav"
    let active_panel = RwSignal::new(Option::<String>::None);

    // New / Edit event form
    let ev_editing_id = RwSignal::new(Option::<String>::None);
    let ev_title = RwSignal::new(String::new());
    let ev_date = RwSignal::new(format_ymd(ty, tm, td));
    let ev_start_time = RwSignal::new("09:00".to_string());
    let ev_end_time = RwSignal::new("10:00".to_string());
    let ev_all_day = RwSignal::new(false);
    let ev_location = RwSignal::new(String::new());
    let ev_notes = RwSignal::new(String::new());
    let ev_color = RwSignal::new("#007AFF".to_string());
    // 所属日历 / 账户（"local" 或远端 CalDAV 子日历 id）
    let ev_calendar_id = RwSignal::new("local".to_string());
    let ev_calendar_name = RwSignal::new("本地日历".to_string());
    // 从事件表单点「添加账户…」进入账户面板，保存账户后回到事件表单
    let ev_return_after_account = RwSignal::new(false);

    // CalDAV / ICS account form
    let cd_provider = RwSignal::new("iCloud".to_string());
    let cd_edit_id = RwSignal::new(Option::<String>::None);
    let cd_name = RwSignal::new("iCloud 日历".to_string());
    let cd_url = RwSignal::new("https://caldav.icloud.com".to_string());
    let cd_user = RwSignal::new(String::new());
    let cd_pass = RwSignal::new(String::new());
    let cd_saving = RwSignal::new(false);

    let open_new_caldav = Callback::new(move |_: ()| {
        cd_edit_id.set(None);
        cd_provider.set("iCloud".to_string());
        cd_name.set("iCloud 日历".to_string());
        cd_url.set("https://caldav.icloud.com".to_string());
        cd_user.set(String::new());
        cd_pass.set(String::new());
        ev_return_after_account.set(false);
        active_panel.set(Some("caldav".to_string()));
    });

    let open_edit_caldav = Callback::new(move |acct: CalendarAccountDto| {
        cd_edit_id.set(Some(acct.id.clone()));
        cd_provider.set(if acct.provider.is_empty() {
            "CalDAV".to_string()
        } else {
            acct.provider.clone()
        });
        cd_name.set(acct.display_name.clone());
        cd_url.set(acct.server_url.clone());
        cd_user.set(acct.username.clone());
        cd_pass.set(String::new());
        active_panel.set(Some("caldav".to_string()));
    });

    let load_accounts = Callback::new(move |_: ()| {
        spawn_local(async move {
            if let Ok(res) = ipc_call::<AccountsResultDto>("calendar.listAccounts", json!({})).await {
                accounts.set(res.accounts);
            }
        });
    });

    let load_events = Callback::new(move |(y, m): (i32, u32)| {
        let prev_y = if m == 1 { y - 1 } else { y };
        let prev_m = if m == 1 { 12 } else { m - 1 };
        let next_y = if m == 12 { y + 1 } else { y };
        let next_m = if m == 12 { 1 } else { m + 1 };
        let start = format_ymd(prev_y, prev_m, 1);
        let end = format_ymd(next_y, next_m, days_in_month(next_y, next_m));
        spawn_local(async move {
            match ipc_call::<EventsResultDto>(
                "calendar.getEvents",
                json!({ "start": start, "end": end }),
            )
            .await
            {
                Ok(res) => events.set(res.events),
                Err(e) => {
                    toast_with(format!("加载日程失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    load_accounts.run(());
    load_events.run((ty, tm));

    let open_new_event = Callback::new(move |day: String| {
        ev_editing_id.set(None);
        ev_title.set(String::new());
        ev_date.set(day);
        ev_start_time.set("09:00".to_string());
        ev_end_time.set("10:00".to_string());
        ev_all_day.set(false);
        ev_location.set(String::new());
        ev_notes.set(String::new());
        ev_color.set("#007AFF".to_string());
        // 默认本地日历；用户可在表单里切换到已连接的可写账户日历
        ev_calendar_id.set("local".to_string());
        ev_calendar_name.set("本地日历".to_string());
        ev_return_after_account.set(false);
        active_panel.set(Some("event".to_string()));
    });

    let open_edit_event = Callback::new(move |ev: CalendarEventDto| {
        if ev.read_only {
            toast_with("该日程来自只读日历/订阅，无法直接修改", Tone::Info, None);
            return;
        }
        ev_editing_id.set(Some(ev.id.clone()));
        ev_title.set(ev.title.clone());
        ev_date.set(event_date_prefix(&ev.start).to_string());
        ev_start_time.set(event_hhmm(&ev.start, "09:00"));
        ev_end_time.set(event_hhmm(&ev.end, "10:00"));
        ev_all_day.set(ev.is_all_day);
        ev_location.set(ev.location.unwrap_or_default());
        ev_notes.set(ev.notes.unwrap_or_default());
        ev_color.set(if ev.accent_hex.is_empty() {
            "#007AFF".to_string()
        } else {
            ev.accent_hex
        });
        let cal_id = if ev.calendar_id.is_empty() { "local".to_string() } else { ev.calendar_id.clone() };
        let cal_name = if ev.calendar_name.is_empty() {
            if cal_id == "local" { "本地日历".to_string() } else { cal_id.clone() }
        } else {
            ev.calendar_name.clone()
        };
        ev_calendar_id.set(cal_id);
        ev_calendar_name.set(cal_name);
        ev_return_after_account.set(false);
        active_panel.set(Some("event".to_string()));
    });

    let shift_month = Callback::new(move |delta: i32| {
        let mut y = cur_year.get_untracked();
        let mut m = cur_month.get_untracked() as i32 + delta;
        if m < 1 {
            y -= 1;
            m = 12;
        } else if m > 12 {
            y += 1;
            m = 1;
        }
        cur_year.set(y);
        cur_month.set(m as u32);
        let old_day = selected_day
            .get_untracked()
            .get(8..10)
            .and_then(|d| d.parse::<u32>().ok())
            .unwrap_or(1);
        let new_day = old_day.clamp(1, days_in_month(y, m as u32));
        selected_day.set(format_ymd(y, m as u32, new_day));
        load_events.run((y, m as u32));
    });

    let go_today = Callback::new(move |_: ()| {
        let (y, m, d) = today_ymd();
        cur_year.set(y);
        cur_month.set(m);
        selected_day.set(format_ymd(y, m, d));
        load_events.run((y, m));
    });

    let sync_now = Callback::new(move |_: ()| {
        if syncing.get_untracked() {
            return;
        }
        syncing.set(true);
        let y = cur_year.get_untracked();
        let m = cur_month.get_untracked();
        spawn_local(async move {
            match ipc_call::<SyncResultDto>("calendar.syncNow", json!({})).await {
                Ok(res) => {
                    toast_with(
                        res.message,
                        if res.ok { Tone::Success } else { Tone::Warning },
                        None,
                    );
                    load_accounts.run(());
                    load_events.run((y, m));
                }
                Err(e) => {
                    toast_with(format!("同步失败：{e}"), Tone::Danger, None);
                }
            }
            syncing.set(false);
        });
    });

    let save_event = Callback::new(move |_: ()| {
        let title = ev_title.get_untracked().trim().to_string();
        if title.is_empty() {
            toast_with("请输入日程标题", Tone::Warning, None);
            return;
        }
        let date = ev_date.get_untracked();
        if date.trim().is_empty() {
            toast_with("请选择日程日期", Tone::Warning, None);
            return;
        }
        let all_day = ev_all_day.get_untracked();
        if !all_day && ev_end_time.get_untracked() <= ev_start_time.get_untracked() {
            toast_with("结束时间必须晚于开始时间", Tone::Warning, None);
            return;
        }
        let start = if all_day {
            date.clone()
        } else {
            format!("{date}T{}:00", ev_start_time.get_untracked())
        };
        let end = if all_day {
            date.clone()
        } else {
            format!("{date}T{}:00", ev_end_time.get_untracked())
        };
        let loc = ev_location.get_untracked().trim().to_string();
        let notes = ev_notes.get_untracked().trim().to_string();
        let editing_id = ev_editing_id.get_untracked();
        let y = cur_year.get_untracked();
        let m = cur_month.get_untracked();
        let saved_day = event_date_prefix(&start).to_string();
        let (saved_y, saved_m) = parse_ymd(&saved_day)
            .map(|(sy, sm, _)| (sy, sm))
            .unwrap_or((y, m));

        // Resolve the selected calendar (local or a writable remote account calendar).
        let chosen_id = ev_calendar_id.get_untracked();
        let chosen_fallback_name = ev_calendar_name.get_untracked();
        let cal_opts = build_event_calendar_options(&accounts.get_untracked());
        let selected = cal_opts
            .iter()
            .find(|o| o.id == chosen_id)
            .cloned()
            .unwrap_or_else(|| EventCalendarOption {
                id: chosen_id.clone(),
                label: chosen_fallback_name.clone(),
                name: chosen_fallback_name.clone(),
                color: ev_color.get_untracked(),
                read_only: false,
            });
        let calendar_id = selected.id.clone();
        let calendar_name = if selected.name.is_empty() { selected.label.clone() } else { selected.name.clone() };
        let accent = if calendar_id == "local" {
            ev_color.get_untracked()
        } else if selected.color.is_empty() {
            ev_color.get_untracked()
        } else {
            selected.color.clone()
        };
        let is_remote = calendar_id != "local";

        spawn_local(async move {
            let mut ev_obj = json!({
                "calendarId": calendar_id,
                "title": title,
                "start": start,
                "end": end,
                "isAllDay": all_day,
                "accentHex": accent,
                "calendarName": calendar_name,
                "location": if loc.is_empty() { Value::Null } else { Value::String(loc) },
                "notes": if notes.is_empty() { Value::Null } else { Value::String(notes) }
            });
            if let Some(eid) = editing_id {
                if let Some(map) = ev_obj.as_object_mut() {
                    map.insert("id".to_string(), Value::String(eid));
                }
            }
            match ipc_call::<Value>("calendar.upsertEvent", json!({ "event": ev_obj })).await {
                Ok(_) => {
                    ev_editing_id.set(None);
                    ev_title.set(String::new());
                    ev_location.set(String::new());
                    ev_notes.set(String::new());
                    ev_return_after_account.set(false);
                    active_panel.set(None);
                    load_accounts.run(());
                    if saved_y != y || saved_m != m {
                        cur_year.set(saved_y);
                        cur_month.set(saved_m);
                    }
                    selected_day.set(saved_day.clone());
                    load_events.run((saved_y, saved_m));
                    toast_with(
                        if is_remote { format!("日程已保存到「{calendar_name}」") } else { "日程已保存".to_string() },
                        Tone::Success,
                        None,
                    );
                }
                Err(e) => {
                    toast_with(format!("保存日程失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let delete_event = Callback::new(move |id: String| {
        let y = cur_year.get_untracked();
        let m = cur_month.get_untracked();
        spawn_local(async move {
            match ipc_call::<Value>("calendar.deleteEvent", json!({ "id": id })).await {
                Ok(_) => {
                    load_events.run((y, m));
                    toast_with("已删除日程", Tone::Info, None);
                }
                Err(e) => {
                    toast_with(format!("删除日程失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    // Component-level context-menu callbacks. Creating a Callback inside an on:contextmenu
    // handler ties it to the DOM cell's reactive owner; when selecting a day re-rendered
    // the grid that owner was disposed and clicking the menu item panicked silently
    // (the "在此日期新建日程 has no response" bug). These live for the whole page.
    let pending_menu_day = RwSignal::new(String::new());
    let menu_event = RwSignal::new(Option::<CalendarEventDto>::None);
    let ctx_menu_new_on_day = Callback::new(move |_: ()| {
        let raw = pending_menu_day.get_untracked();
        let day = if raw.trim().is_empty() { selected_day.get_untracked() } else { raw };
        selected_day.set(day.clone());
        open_new_event.run(day);
    });
    let ctx_menu_go_today = Callback::new(move |_: ()| go_today.run(()));
    let ctx_menu_sync_now = Callback::new(move |_: ()| sync_now.run(()));
    let ctx_menu_edit_event = Callback::new(move |_: ()| {
        if let Some(ev) = menu_event.get_untracked() {
            open_edit_event.run(ev);
        }
    });
    let ctx_menu_copy_event = Callback::new(move |_: ()| {
        if let Some(ev) = menu_event.get_untracked() {
            let day = event_date_prefix(&ev.start).to_string();
            let time_lbl = event_time_label(&ev);
            copy_to_clipboard(&format!("{} ({} {})", ev.title, day, time_lbl));
            toast_with("已复制日程摘要", Tone::Success, None);
        }
    });
    let ctx_menu_delete_event = Callback::new(move |_: ()| {
        if let Some(ev) = menu_event.get_untracked() {
            delete_event.run(ev.id.clone());
        }
    });

    let save_caldav = Callback::new(move |_: ()| {
        if cd_saving.get_untracked() {
            return;
        }
        let url = cd_url.get_untracked().trim().to_string();
        if url.is_empty() {
            toast_with("请填写 CalDAV 服务器或 ICS 订阅地址", Tone::Warning, None);
            return;
        }
        let edit_id = cd_edit_id.get_untracked();
        let is_edit = edit_id.is_some();
        let provider = cd_provider.get_untracked();
        let name = cd_name.get_untracked().trim().to_string();
        let user = cd_user.get_untracked().trim().to_string();
        let pass = cd_pass.get_untracked();
        let y = cur_year.get_untracked();
        let m = cur_month.get_untracked();
        cd_saving.set(true);
        spawn_local(async move {
            match ipc_call::<CalendarAccountDto>(
                "calendar.saveCalDavAccount",
                json!({
                    "id": edit_id.unwrap_or_default(),
                    "provider": provider,
                    "displayName": if name.is_empty() { "日历账户".to_string() } else { name },
                    "serverUrl": url,
                    "username": user,
                    "password": pass
                }),
            )
            .await
            {
                Ok(acct) => {
                    if let Some(err) = acct.last_error {
                        toast_with(
                            format!("账户已保存，但同步出错：{err}"),
                            Tone::Warning,
                            None,
                        );
                    } else {
                        let cnt = acct.calendars.len();
                        toast_with(
                            if is_edit {
                                format!("账户已更新并同步 {cnt} 个日历")
                            } else {
                                format!("账户已连接并发现 {cnt} 个日历")
                            },
                            Tone::Success,
                            None,
                        );
                    }
                    cd_edit_id.set(None);
                    cd_pass.set(String::new());
                    if ev_return_after_account.get_untracked() {
                        ev_return_after_account.set(false);
                        // 回到仍在编辑的日程表单，继续选择刚添加账户下的日历
                        active_panel.set(Some("event".to_string()));
                    } else {
                        active_panel.set(None);
                    }
                    load_accounts.run(());
                    load_events.run((y, m));
                }
                Err(e) => {
                    toast_with(format!("连接失败：{e}"), Tone::Danger, None);
                }
            }
            cd_saving.set(false);
        });
    });

    let delete_account = Callback::new(move |id: String| {
        let y = cur_year.get_untracked();
        let m = cur_month.get_untracked();
        spawn_local(async move {
            match ipc_call::<Value>("calendar.deleteAccount", json!({ "id": id })).await {
                Ok(_) => {
                    load_accounts.run(());
                    load_events.run((y, m));
                    toast_with("已移除日历账户", Tone::Info, None);
                }
                Err(e) => {
                    toast_with(format!("移除账户失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let visible_events = Memo::new(move |_| {
        let hidden = hidden_cals.get();
        events
            .get()
            .into_iter()
            .filter(|e| !hidden.contains(&e.calendar_id))
            .collect::<Vec<_>>()
    });

    let today_str = format_ymd(ty, tm, td);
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
                    {move || view! {
                        <ToolbarTitle
                            title=format!("{}年 {}月", cur_year.get(), cur_month.get())
                            subtitle=""
                        />
                    }}
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        <Segmented
                            options=vec![
                                SegmentedOption::new("month", "月"),
                                SegmentedOption::new("agenda", "日程"),
                            ]
                            value=Signal::derive(move || view_mode.get())
                            on_change=Callback::new(move |v: String| view_mode.set(v))
                        />
                        {move || {
                            let is_sync = syncing.get();
                            view! {
                                <Button
                                    label=if is_sync { "同步中…" } else { "同步" }
                                    icon=IconName::REFRESH_CW
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| sync_now.run(()))
                                />
                            }
                        }}
                        <Button
                            label="新建日程"
                            icon=IconName::PLUS
                            variant=ButtonVariant::Primary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                open_new_event.run(selected_day.get_untracked());
                            })
                        />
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
                    </Cluster>
                </ToolbarPills>
            </Toolbar>

            <NavColumn>
                <NavGroup>
                    <NavSection label="日历账户与订阅" />
                    {move || {
                        let hidden = hidden_cals.get();
                        accounts
                            .get()
                            .into_iter()
                            .map(|acct| {
                                let is_remote = acct.provider != "local";
                                let acct_id = acct.id.clone();
                                let acct_id_ctx = acct.id.clone();
                                let acct_for_edit_btn = acct.clone();
                                let acct_for_edit_ctx = acct.clone();
                                let cal_empty = acct.calendars.is_empty();
                                let last_err = acct.last_error.clone();
                                let user_lbl = acct.username.clone();
                                let provider_lbl = acct.provider.clone();
                                view! {
                                    <div
                                        class="dc-cal-acct-group"
                                        on:contextmenu=move |ev| {
                                            let mut items = vec![
                                                GlassMenuItem::action(
                                                    "立即同步日历",
                                                    IconName::REFRESH_CW,
                                                    Callback::new(move |_| sync_now.run(())),
                                                ),
                                                GlassMenuItem::action(
                                                    "添加日历账户 / 订阅",
                                                    IconName::CLOUD,
                                                    Callback::new(move |_| open_new_caldav.run(())),
                                                ),
                                            ];
                                            if is_remote {
                                                let aid = acct_id_ctx.clone();
                                                let a_edit = acct_for_edit_ctx.clone();
                                                items.push(GlassMenuItem::action(
                                                    "编辑此账户",
                                                    IconName::SLIDERS,
                                                    Callback::new(move |_| open_edit_caldav.run(a_edit.clone())),
                                                ));
                                                items.push(GlassMenuItem::Separator);
                                                items.push(GlassMenuItem::danger(
                                                    "移除此账户",
                                                    IconName::TRASH,
                                                    Callback::new(move |_| delete_account.run(aid.clone())),
                                                ));
                                            }
                                            ctx_menu.show(ev, items);
                                        }
                                    >
                                        <div class="dc-cal-acct-head">
                                            <div style="min-width:0;flex:1;">
                                                <div style="font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                                                    {acct.display_name}
                                                </div>
                                                {(!user_lbl.is_empty() || is_remote).then(|| view! {
                                                    <div style="font-size:10.5px;color:var(--ink-3);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                                                        {if user_lbl.is_empty() { provider_lbl } else { format!("{provider_lbl} · {user_lbl}") }}
                                                    </div>
                                                })}
                                            </div>
                                            {is_remote.then(|| view! {
                                                <Cluster class="l-row--1">
                                                    <IconButton
                                                        icon=IconName::SLIDERS
                                                        label="编辑账户"
                                                        on_click=Callback::new(move |_| open_edit_caldav.run(acct_for_edit_btn.clone()))
                                                    />
                                                    <IconButton
                                                        icon=IconName::REFRESH_CW
                                                        label="同步账户"
                                                        on_click=Callback::new(move |_| sync_now.run(()))
                                                    />
                                                    <IconButton
                                                        icon=IconName::TRASH
                                                        label="移除账户"
                                                        on_click=Callback::new(move |_| delete_account.run(acct_id.clone()))
                                                    />
                                                </Cluster>
                                            })}
                                        </div>

                                        {last_err.map(|err| view! {
                                            <div style="margin:4px 6px 6px;padding:6px 8px;border-radius:8px;background:rgba(255,59,48,0.12);color:#ff6961;font-size:11px;line-height:1.45;word-break:break-word;">
                                                {format!("同步异常：{err}")}
                                            </div>
                                        })}

                                        {(cal_empty && acct.last_error.is_none()).then(|| view! {
                                            <div style="padding:2px 8px 6px;font-size:11px;color:var(--ink-3);">
                                                "暂未同步到子日历，点击刷新重试"
                                            </div>
                                        })}

                                        {acct.calendars.into_iter().map(|cal| {
                                            let cid = cal.id.clone();
                                            let checked = !hidden.contains(&cid);
                                            let dot = format!("background:{};opacity:{};", cal.color, if checked { "1" } else { "0.28" });
                                            view! {
                                                <button
                                                    class="dc-folder-row"
                                                    on:click=move |_| {
                                                        hidden_cals.update(|h| {
                                                            if let Some(pos) = h.iter().position(|x| x == &cid) {
                                                                h.remove(pos);
                                                            } else {
                                                                h.push(cid.clone());
                                                            }
                                                        });
                                                    }
                                                >
                                                    <span class="dc-color-dot" style=dot />
                                                    <span class="dc-folder-name">{cal.name}</span>
                                                </button>
                                            }
                                        }).collect_view()}
                                    </div>
                                }
                            })
                            .collect_view()
                    }}
                    <div style="padding: 6px 8px 0;">
                        <Button
                            label="添加 CalDAV / 订阅日历"
                            icon=IconName::CLOUD
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| open_new_caldav.run(()))
                        />
                    </div>
                </NavGroup>

                <NavGroup>
                    <div class="dc-cal-side-head">
                        {move || view! { <NavSection label=format!("{} 日程", selected_day.get()) /> }}
                        <IconButton
                            icon=IconName::PLUS
                            label="在所选日期新建日程"
                            on_click=Callback::new(move |_| {
                                open_new_event.run(selected_day.get_untracked());
                            })
                        />
                    </div>
                    <div class="dc-cal-day-agenda">
                        {move || {
                            let day = selected_day.get();
                            let mut day_evs: Vec<_> = visible_events
                                .get()
                                .into_iter()
                                .filter(|e| event_date_prefix(&e.start) == day)
                                .collect();
                            sort_events(&mut day_evs);
                            if day_evs.is_empty() {
                                return view! {
                                    <div class="dc-cal-day-empty">
                                        <div class="dc-app-empty-sm">"当日无日程"</div>
                                        <Button
                                            label="新建当日日程"
                                            icon=IconName::PLUS
                                            variant=ButtonVariant::Plain
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                open_new_event.run(selected_day.get_untracked());
                                            })
                                        />
                                    </div>
                                }.into_any();
                            }
                            day_evs
                                .into_iter()
                                .map(|ev| {
                                    let id = ev.id.clone();
                                    let ev_click = ev.clone();
                                    let ev_ctx = ev.clone();
                                    let bar = format!(
                                        "background:{};",
                                        if ev.accent_hex.is_empty() { "#007AFF" } else { &ev.accent_hex }
                                    );
                                    let time_lbl = event_time_label(&ev);
                                    let is_ro = ev.read_only;
                                    view! {
                                        <div
                                            class="dc-cal-agenda-item"
                                            style="cursor:pointer;"
                                            on:click=move |_| open_edit_event.run(ev_click.clone())
                                            on:contextmenu=move |mev| {
                                                menu_event.set(Some(ev_ctx.clone()));
                                                let mut items = Vec::new();
                                                if !is_ro {
                                                    items.push(GlassMenuItem::action(
                                                        "编辑日程",
                                                        IconName::SLIDERS,
                                                        ctx_menu_edit_event,
                                                    ));
                                                }
                                                items.push(GlassMenuItem::action(
                                                    "复制日程摘要",
                                                    IconName::INFO,
                                                    ctx_menu_copy_event,
                                                ));
                                                if !is_ro {
                                                    items.push(GlassMenuItem::Separator);
                                                    items.push(GlassMenuItem::danger(
                                                        "删除日程",
                                                        IconName::TRASH,
                                                        ctx_menu_delete_event,
                                                    ));
                                                }
                                                ctx_menu.show(mev, items);
                                            }
                                        >
                                            <span class="dc-cal-agenda-bar" style=bar />
                                            <div class="dc-cal-agenda-body">
                                                <div class="dc-cal-agenda-title">{ev.title}</div>
                                                <div class="dc-cal-agenda-meta">{time_lbl}</div>
                                            </div>
                                            {(!is_ro).then(|| view! {
                                                <span on:click=move |cev| cev.stop_propagation()>
                                                    <IconButton
                                                        icon=IconName::TRASH
                                                        label="删除日程"
                                                        on_click=Callback::new(move |_| delete_event.run(id.clone()))
                                                    />
                                                </span>
                                            })}
                                        </div>
                                    }
                                })
                                .collect_view()
                                .into_any()
                        }}
                    </div>
                </NavGroup>
            </NavColumn>

            <Main>
                <ScrollArea>
                    <Stack>
                        <Cluster class="l-row--1">
                            <Button
                                label="上月"
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| shift_month.run(-1))
                            />
                            <Button
                                label="今天"
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| go_today.run(()))
                            />
                            <Button
                                label="下月"
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| shift_month.run(1))
                            />
                        </Cluster>

                        {move || {
                            if view_mode.get() == "agenda" {
                                let mut evs = visible_events.get();
                                sort_events(&mut evs);
                                if evs.is_empty() {
                                    return view! {
                                        <Card>
                                            <Empty
                                                icon=IconName::CLOCK
                                                title="当前月份暂无日程"
                                                desc="点击右上角「新建日程」添加日程，或连接 iCloud / CalDAV / ICS 订阅。"
                                            />
                                        </Card>
                                    }.into_any();
                                }
                                return view! {
                                    <Card>
                                        <div class="dc-native-card-pad dc-cal-agenda-list">
                                            {evs.into_iter().map(|ev| {
                                                let id = ev.id.clone();
                                                let ev_click = ev.clone();
                                                let ev_ctx = ev.clone();
                                                let is_ro = ev.read_only;
                                                let bar = format!("background:{};", if ev.accent_hex.is_empty() { "#007AFF" } else { &ev.accent_hex });
                                                let date_lbl = event_date_prefix(&ev.start).to_string();
                                                let time_lbl = event_time_label(&ev);
                                                let loc_suffix = ev.location.as_deref().filter(|s| !s.is_empty()).map(|s| format!(" · {s}")).unwrap_or_default();
                                                view! {
                                                    <div
                                                        class="dc-cal-agenda-row"
                                                        style="cursor:pointer;"
                                                        on:click=move |_| open_edit_event.run(ev_click.clone())
                                                        on:contextmenu=move |mev| {
                                                            menu_event.set(Some(ev_ctx.clone()));
                                                            let mut items = Vec::new();
                                                            if !is_ro {
                                                                items.push(GlassMenuItem::action(
                                                                    "编辑日程",
                                                                    IconName::SLIDERS,
                                                                    ctx_menu_edit_event,
                                                                ));
                                                            }
                                                            items.push(GlassMenuItem::action(
                                                                "复制日程摘要",
                                                                IconName::INFO,
                                                                ctx_menu_copy_event,
                                                            ));
                                                            if !is_ro {
                                                                items.push(GlassMenuItem::Separator);
                                                                items.push(GlassMenuItem::danger(
                                                                    "删除日程",
                                                                    IconName::TRASH,
                                                                    ctx_menu_delete_event,
                                                                ));
                                                            }
                                                            ctx_menu.show(mev, items);
                                                        }
                                                    >
                                                        <span class="dc-cal-agenda-bar" style=bar />
                                                        <span class="dc-cal-agenda-date dc-tabular">{date_lbl}</span>
                                                        <div class="dc-cal-agenda-body">
                                                            <div class="dc-cal-agenda-title">{ev.title}</div>
                                                            <div class="dc-cal-agenda-meta">{format!("{time_lbl} · {}{loc_suffix}", ev.calendar_name)}</div>
                                                        </div>
                                                        {(!is_ro).then(|| view! {
                                                            <span on:click=move |cev| cev.stop_propagation()>
                                                                <Button
                                                                    label="删除"
                                                                    icon=IconName::TRASH
                                                                    variant=ButtonVariant::Danger
                                                                    size=Size::Sm
                                                                    on_click=Callback::new(move |_| delete_event.run(id.clone()))
                                                                />
                                                            </span>
                                                        })}
                                                    </div>
                                                }
                                            }).collect_view()}
                                        </div>
                                    </Card>
                                }.into_any();
                            }

                            let y = cur_year.get();
                            let m = cur_month.get();
                            let dim = days_in_month(y, m);
                            let lead = first_weekday_sun0(y, m);
                            let prev_y = if m == 1 { y - 1 } else { y };
                            let prev_m = if m == 1 { 12 } else { m - 1 };
                            let prev_dim = days_in_month(prev_y, prev_m);
                            let next_y = if m == 12 { y + 1 } else { y };
                            let next_m = if m == 12 { 1 } else { m + 1 };

                            let all_evs = visible_events.get();
                            let today_cmp = today_str.clone();

                            let mut cells = Vec::with_capacity(42);
                            for idx in 0..42u32 {
                                let (cy, cm, cd, in_cur) = if idx < lead {
                                    (prev_y, prev_m, prev_dim - (lead - 1 - idx), false)
                                } else if idx < lead + dim {
                                    (y, m, idx - lead + 1, true)
                                } else {
                                    (next_y, next_m, idx - lead - dim + 1, false)
                                };
                                let ymd = format_ymd(cy, cm, cd);
                                let mut day_all: Vec<CalendarEventDto> = all_evs
                                    .iter()
                                    .filter(|e| event_date_prefix(&e.start) == ymd)
                                    .cloned()
                                    .collect();
                                sort_events(&mut day_all);
                                let extra = day_all.len().saturating_sub(3);
                                let day_evs: Vec<CalendarEventDto> = day_all.into_iter().take(3).collect();
                                cells.push((ymd, cd, in_cur, day_evs, extra));
                            }

                            view! {
                                <Card>
                                    <div class="dc-native-card-pad">
                                        <div class="dc-cal-weekdays">
                                            <span>"日"</span><span>"一"</span><span>"二"</span><span>"三"</span><span>"四"</span><span>"五"</span><span>"六"</span>
                                        </div>
                                        <div class="dc-cal-grid">
                                            {cells.into_iter().map(|(ymd, day_num, in_cur, day_evs, extra)| {
                                                let is_today = ymd == today_cmp;
                                                let ymd_click = ymd.clone();
                                                let ymd_ctx = ymd.clone();
                                                let ymd_dbl = ymd.clone();
                                                let ymd_class = ymd.clone();
                                                view! {
                                                    <button
                                                        class=move || {
                                                            let is_sel = selected_day.get() == ymd_class;
                                                            match (in_cur, is_sel) {
                                                                (false, true) => "dc-cal-cell is-dim is-selected",
                                                                (false, false) => "dc-cal-cell is-dim",
                                                                (true, true) => "dc-cal-cell is-selected",
                                                                (true, false) => "dc-cal-cell",
                                                            }
                                                        }
                                                        title="单击选中，双击新建日程"
                                                        on:click=move |_| selected_day.set(ymd_click.clone())
                                                        on:dblclick=move |_| {
                                                            selected_day.set(ymd_dbl.clone());
                                                            open_new_event.run(ymd_dbl.clone());
                                                        }
                                                        on:contextmenu=move |mev| {
                                                            pending_menu_day.set(ymd_ctx.clone());
                                                            ctx_menu.show(
                                                                mev,
                                                                vec![
                                                                    GlassMenuItem::Header(ymd_ctx.clone()),
                                                                    GlassMenuItem::action(
                                                                        "在此日期新建日程",
                                                                        IconName::PLUS,
                                                                        ctx_menu_new_on_day,
                                                                    ),
                                                                    GlassMenuItem::action(
                                                                        "回到今天",
                                                                        IconName::CLOCK,
                                                                        ctx_menu_go_today,
                                                                    ),
                                                                    GlassMenuItem::Separator,
                                                                    GlassMenuItem::action(
                                                                        "立即同步日历",
                                                                        IconName::REFRESH_CW,
                                                                        ctx_menu_sync_now,
                                                                    ),
                                                                ],
                                                            );
                                                        }
                                                    >
                                                        <span class=if is_today { "dc-cal-daynum is-today" } else { "dc-cal-daynum" }>
                                                            {day_num}
                                                        </span>
                                                        <div class="dc-cal-cell-evs">
                                                            {day_evs.into_iter().map(|ev| {
                                                                let bg = if ev.accent_hex.is_empty() { "#007AFF" } else { &ev.accent_hex };
                                                                let style = format!("border-left: 3px solid {bg};");
                                                                let ev_click = ev.clone();
                                                                let ev_title = ev.title.clone();
                                                                view! {
                                                                    <div
                                                                        class="dc-cal-ev-pill"
                                                                        style=style
                                                                        title=ev_title
                                                                        on:click=move |cev| {
                                                                            cev.stop_propagation();
                                                                            open_edit_event.run(ev_click.clone());
                                                                        }
                                                                        on:dblclick=move |cev| cev.stop_propagation()
                                                                    >{ev.title}</div>
                                                                }
                                                            }).collect_view()}
                                                            {(extra > 0).then(|| view! {
                                                                <div class="dc-cal-ev-more">{format!("+{extra}")}</div>
                                                            })}
                                                        </div>
                                                    </button>
                                                }
                                            }).collect_view()}
                                        </div>
                                    </div>
                                </Card>
                            }.into_any()
                        }}
                    </Stack>
                </ScrollArea>
                <div class="c-topveil"></div>

                <Dialog
                    open=Signal::derive(move || active_panel.get().as_deref() == Some("event"))
                    width=480
                    on_close=Callback::new(move |_| {
                        ev_editing_id.set(None);
                        ev_return_after_account.set(false);
                        active_panel.set(None);
                    })
                >
                    <div class="dc-cal-dlg">
                        <div class="dc-cal-dlg-head">
                            <div>
                                <div class="dc-cal-dlg-title">
                                    {move || if ev_editing_id.get().is_some() { "编辑日程" } else { "新建日程" }}
                                </div>
                                <div class="dc-cal-dlg-sub">{move || friendly_date(&ev_date.get())}</div>
                            </div>
                        </div>

                        <FormField label="标题" required=true>
                            <Field
                                placeholder="日程标题"
                                value=Signal::derive(move || ev_title.get())
                                on_input=Callback::new(move |v| ev_title.set(v))
                                on_enter=Callback::new(move |_| save_event.run(()))
                            />
                        </FormField>

                        <div class="dc-cal-dlg-row">
                            <div class="dc-cal-dlg-grow">
                                <FormField label="日期">
                                    <DatePicker
                                        value=Signal::derive(move || ev_date.get())
                                        clearable=false
                                        on_change=Callback::new(move |val: String| {
                                            if !val.trim().is_empty() {
                                                ev_date.set(val);
                                            }
                                        })
                                    />
                                </FormField>
                            </div>
                            <FormField label="全天">
                                <div class="dc-cal-allday-switch">
                                    <Switch
                                        checked=Signal::derive(move || ev_all_day.get())
                                        on_change=Callback::new(move |v| ev_all_day.set(v))
                                    />
                                </div>
                            </FormField>
                        </div>

                        {move || (!ev_all_day.get()).then(|| view! {
                            <FormField label="时间">
                                <div class="dc-cal-time-row">
                                    <TimePicker
                                        value=Signal::derive(move || ev_start_time.get())
                                        on_change=Callback::new(move |val: String| {
                                            ev_start_time.set(val.clone());
                                            if ev_end_time.get_untracked() <= val {
                                                let next = add_hour(&val);
                                                ev_end_time.set(next);
                                            }
                                        })
                                    />
                                    <span class="dc-cal-time-sep">"至"</span>
                                    <TimePicker
                                        value=Signal::derive(move || ev_end_time.get())
                                        on_change=Callback::new(move |val: String| ev_end_time.set(val))
                                    />
                                </div>
                            </FormField>
                        })}

                        <FormField label="所属日历">
                            {move || {
                                if ev_editing_id.get().is_some() {
                                    let name = ev_calendar_name.get();
                                    let c = ev_color.get();
                                    let color = if c.is_empty() { "#007AFF".to_string() } else { c };
                                    view! {
                                        <div class="dc-cal-cal-static">
                                            <span class="dc-color-dot" style=format!("background:{color};") />
                                            <span>{name}</span>
                                        </div>
                                    }.into_any()
                                } else {
                                    let mut opts = build_event_calendar_options(&accounts.get());
                                    let cur = ev_calendar_id.get();
                                    if !opts.iter().any(|o| o.id == cur) {
                                        let name = ev_calendar_name.get();
                                        let color = ev_color.get();
                                        opts.push(EventCalendarOption {
                                            id: cur.clone(),
                                            label: name.clone(),
                                            name,
                                            color,
                                            read_only: false,
                                        });
                                    }
                                    let select_opts: Vec<SelectOption> = opts
                                        .iter()
                                        .map(|o| SelectOption::new(o.id.clone(), o.label.clone()))
                                        .collect();
                                    view! {
                                        <div class="dc-cal-cal-row">
                                            <Select
                                                options=select_opts
                                                value=Signal::derive(move || ev_calendar_id.get())
                                                width=300
                                                on_change=Callback::new(move |id: String| {
                                                    ev_calendar_id.set(id.clone());
                                                    let opts = build_event_calendar_options(&accounts.get_untracked());
                                                    if let Some(o) = opts.into_iter().find(|o| o.id == id) {
                                                        ev_calendar_name.set(o.name.clone());
                                                        if !o.color.is_empty() {
                                                            ev_color.set(o.color.clone());
                                                        }
                                                    }
                                                })
                                            />
                                            <Button
                                                label="添加账户…"
                                                icon=IconName::CLOUD
                                                variant=ButtonVariant::Secondary
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| {
                                                    open_new_caldav.run(());
                                                    ev_return_after_account.set(true);
                                                })
                                            />
                                        </div>
                                    }.into_any()
                                }
                            }}
                        </FormField>

                        <FormField label="地点">
                            <Field
                                placeholder="地点（可选）"
                                value=Signal::derive(move || ev_location.get())
                                on_input=Callback::new(move |v| ev_location.set(v))
                            />
                        </FormField>

                        <FormField label="备注">
                            <TextArea
                                rows=3
                                placeholder="备注（可选）"
                                value=Signal::derive(move || ev_notes.get())
                                on_input=Callback::new(move |v| ev_notes.set(v))
                            />
                        </FormField>

                        {move || (ev_calendar_id.get() == "local").then(|| view! {
                            <FormField label="颜色">
                                <div class="dc-cal-color-row">
                                    {EVENT_COLORS.iter().map(|&hex| {
                                        let active = move || ev_color.get() == hex;
                                        let style = format!("background:{hex};");
                                        view! {
                                            <button
                                                type="button"
                                                class=move || if active() { "dc-swatch is-active" } else { "dc-swatch" }
                                                style=style
                                                on:click=move |_| ev_color.set(hex.to_string())
                                            />
                                        }
                                    }).collect_view()}
                                    <ColorWell
                                        value=Signal::derive(move || ev_color.get())
                                        show_hex=true
                                        on_change=Callback::new(move |hex: String| ev_color.set(hex))
                                    />
                                </div>
                            </FormField>
                        })}

                        {move || (ev_calendar_id.get() != "local").then(|| view! {
                            <div class="dc-cal-hint">"颜色跟随所属日历，保存后会写入该日历账户。"</div>
                        })}

                        <div class="dc-cal-dlg-actions">
                            <Button
                                label="取消"
                                variant=ButtonVariant::Plain
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    ev_editing_id.set(None);
                                    ev_return_after_account.set(false);
                                    active_panel.set(None);
                                })
                            />
                            <Button
                                label="保存"
                                variant=ButtonVariant::Primary
                                size=Size::Sm
                                on_click=Callback::new(move |_| save_event.run(()))
                            />
                        </div>
                    </div>
                </Dialog>

                <Dialog
                    open=Signal::derive(move || active_panel.get().as_deref() == Some("caldav"))
                    width=480
                    on_close=Callback::new(move |_| {
                        cd_edit_id.set(None);
                        ev_return_after_account.set(false);
                        active_panel.set(None);
                    })
                >
                    <div class="dc-cal-dlg">
                        <div class="dc-cal-dlg-head">
                            <div>
                                <div class="dc-cal-dlg-title">
                                    {move || if cd_edit_id.get().is_some() { "编辑日历账户" } else { "连接日历账户" }}
                                </div>
                                <div class="dc-cal-dlg-sub">"iCloud · CalDAV · ICS 订阅"</div>
                            </div>
                        </div>

                        <Segmented
                            options=vec![
                                SegmentedOption::new("iCloud", "iCloud"),
                                SegmentedOption::new("CalDAV", "CalDAV"),
                                SegmentedOption::new("ICS", "ICS 订阅"),
                            ]
                            value=Signal::derive(move || cd_provider.get())
                            on_change=Callback::new(move |p: String| {
                                cd_provider.set(p.clone());
                                if cd_edit_id.get_untracked().is_none() {
                                    match p.as_str() {
                                        "iCloud" => {
                                            cd_name.set("iCloud 日历".to_string());
                                            cd_url.set("https://caldav.icloud.com".to_string());
                                        }
                                        "CalDAV" => {
                                            cd_name.set("CalDAV 日历".to_string());
                                            cd_url.set("https://".to_string());
                                        }
                                        _ => {
                                            cd_name.set("订阅日历".to_string());
                                            cd_url.set("https://".to_string());
                                            cd_user.set(String::new());
                                            cd_pass.set(String::new());
                                        }
                                    }
                                }
                            })
                        />

                        {move || {
                            let p = cd_provider.get();
                            let tip = if p == "iCloud" {
                                "iCloud 需使用在 appleid.apple.com 生成的「App 专用密码」（非 Apple ID 登录密码）。"
                            } else if p == "ICS" {
                                "支持 https:// 或 webcal:// 结尾的 .ics 公开订阅链接（无需账号密码，只读）。"
                            } else {
                                "填写支持标准 CalDAV 协议的服务器地址与凭据（如 Nextcloud、Fastmail、Radical）。"
                            };
                            view! { <div class="dc-cal-hint">{tip}</div> }
                        }}

                        <FormField label="显示名称">
                            <Field
                                placeholder="账户显示名称"
                                value=Signal::derive(move || cd_name.get())
                                on_input=Callback::new(move |v| cd_name.set(v))
                            />
                        </FormField>

                        <FormField label="服务器地址">
                            <Field
                                placeholder="CalDAV 地址或 .ics 订阅链接"
                                value=Signal::derive(move || cd_url.get())
                                on_input=Callback::new(move |v| cd_url.set(v))
                            />
                        </FormField>

                        {move || (cd_provider.get() != "ICS").then(|| view! {
                            <FormField label="用户名">
                                <Field
                                    placeholder="Apple ID / 用户名"
                                    value=Signal::derive(move || cd_user.get())
                                    on_input=Callback::new(move |v| cd_user.set(v))
                                />
                            </FormField>
                        })}

                        {move || (cd_provider.get() != "ICS").then(|| view! {
                            <FormField label="密码">
                                <Field
                                    input_type="password"
                                    placeholder="应用专用密码（编辑时留空表示不改）"
                                    value=Signal::derive(move || cd_pass.get())
                                    on_input=Callback::new(move |v| cd_pass.set(v))
                                />
                            </FormField>
                        })}

                        <div class="dc-cal-dlg-actions">
                            <Button
                                label="取消"
                                variant=ButtonVariant::Plain
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    cd_edit_id.set(None);
                                    cd_pass.set(String::new());
                                    if ev_return_after_account.get_untracked() {
                                        ev_return_after_account.set(false);
                                        active_panel.set(Some("event".to_string()));
                                    } else {
                                        active_panel.set(None);
                                    }
                                })
                            />
                            {move || {
                                let saving = cd_saving.get();
                                let editing = cd_edit_id.get().is_some();
                                view! {
                                    <Button
                                        label=if saving {
                                            "正在同步…"
                                        } else if editing {
                                            "保存并同步"
                                        } else {
                                            "连接并同步"
                                        }
                                        variant=ButtonVariant::Primary
                                        size=Size::Sm
                                        disabled=Signal::derive(move || cd_saving.get())
                                        on_click=Callback::new(move |_| save_caldav.run(()))
                                    />
                                }
                            }}
                        </div>
                    </div>
                </Dialog>
            </Main>
        </AppShell>
    }
}
