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
    #[allow(dead_code)]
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
        active_panel.set(Some("event".to_string()));
    });

    let open_edit_event = Callback::new(move |ev: CalendarEventDto| {
        if ev.read_only {
            toast_with("订阅/云端只读日程无法直接修改", Tone::Info, None);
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
        let all_day = ev_all_day.get_untracked();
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
        let accent = ev_color.get_untracked();
        let editing_id = ev_editing_id.get_untracked();
        let y = cur_year.get_untracked();
        let m = cur_month.get_untracked();

        spawn_local(async move {
            let mut ev_obj = json!({
                "calendarId": "local",
                "title": title,
                "start": start,
                "end": end,
                "isAllDay": all_day,
                "accentHex": accent,
                "calendarName": "本地日历",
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
                    active_panel.set(None);
                    load_events.run((y, m));
                    toast_with("日程已保存", Tone::Success, None);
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
            if ipc_call::<Value>("calendar.deleteEvent", json!({ "id": id }))
                .await
                .is_ok()
            {
                load_events.run((y, m));
                toast_with("已删除日程", Tone::Info, None);
            }
        });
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
                    active_panel.set(None);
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
            if ipc_call::<Value>("calendar.deleteAccount", json!({ "id": id }))
                .await
                .is_ok()
            {
                load_accounts.run(());
                load_events.run((y, m));
                toast_with("已移除日历账户", Tone::Info, None);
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
                    {move || view! { <NavSection label=format!("{} 日程", selected_day.get()) /> }}
                    <div class="dc-cal-day-agenda">
                        {move || {
                            let day = selected_day.get();
                            let day_evs: Vec<_> = visible_events
                                .get()
                                .into_iter()
                                .filter(|e| event_date_prefix(&e.start) == day)
                                .collect();
                            if day_evs.is_empty() {
                                return view! { <div class="dc-app-empty-sm">"当日无日程"</div> }.into_any();
                            }
                            day_evs
                                .into_iter()
                                .map(|ev| {
                                    let id = ev.id.clone();
                                    let id_ctx = ev.id.clone();
                                    let ev_click = ev.clone();
                                    let ev_ctx = ev.clone();
                                    let bar = format!(
                                        "background:{};",
                                        if ev.accent_hex.is_empty() { "#007AFF" } else { &ev.accent_hex }
                                    );
                                    let time_lbl = event_time_label(&ev);
                                    let copy_summary = format!("{} ({} {})", ev.title, day, time_lbl);
                                    let is_ro = ev.read_only;
                                    view! {
                                        <div
                                            class="dc-cal-agenda-item"
                                            style="cursor:pointer;"
                                            on:click=move |_| open_edit_event.run(ev_click.clone())
                                            on:contextmenu=move |mev| {
                                                let mut items = Vec::new();
                                                if !is_ro {
                                                    let ec = ev_ctx.clone();
                                                    items.push(GlassMenuItem::action(
                                                        "编辑日程",
                                                        IconName::SLIDERS,
                                                        Callback::new(move |_| open_edit_event.run(ec.clone())),
                                                    ));
                                                }
                                                let cs = copy_summary.clone();
                                                items.push(GlassMenuItem::action(
                                                    "复制日程摘要",
                                                    IconName::INFO,
                                                    Callback::new(move |_| {
                                                        copy_to_clipboard(&cs);
                                                        toast_with("已复制日程摘要", Tone::Success, None);
                                                    }),
                                                ));
                                                if !is_ro {
                                                    let did = id_ctx.clone();
                                                    items.push(GlassMenuItem::Separator);
                                                    items.push(GlassMenuItem::danger(
                                                        "删除日程",
                                                        IconName::TRASH,
                                                        Callback::new(move |_| delete_event.run(did.clone())),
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
                                                <IconButton
                                                    icon=IconName::TRASH
                                                    label="删除日程"
                                                    on_click=Callback::new(move |_| delete_event.run(id.clone()))
                                                />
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

                        {move || match active_panel.get().as_deref() {
                            Some("event") => {
                                let is_edit = ev_editing_id.get().is_some();
                                view! {
                                    <Card>
                                        <div class="dc-native-card-pad">
                                            <SectionTitle>{if is_edit { "编辑本地日程" } else { "新建本地日程" }}</SectionTitle>
                                            <div class="dc-cal-form-grid">
                                                <Field
                                                    value=Signal::derive(move || ev_title.get())
                                                    placeholder="日程标题"
                                                    on_input=Callback::new(move |v| ev_title.set(v))
                                                />
                                                <input
                                                    class="dc-native-date"
                                                    type="date"
                                                    prop:value=move || ev_date.get()
                                                    on:input=move |ev| ev_date.set(event_target_value(&ev))
                                                />
                                                <input
                                                    class="dc-native-date"
                                                    type="time"
                                                    prop:disabled=move || ev_all_day.get()
                                                    prop:value=move || ev_start_time.get()
                                                    on:input=move |ev| ev_start_time.set(event_target_value(&ev))
                                                />
                                                <input
                                                    class="dc-native-date"
                                                    type="time"
                                                    prop:disabled=move || ev_all_day.get()
                                                    prop:value=move || ev_end_time.get()
                                                    on:input=move |ev| ev_end_time.set(event_target_value(&ev))
                                                />
                                                <Field
                                                    value=Signal::derive(move || ev_location.get())
                                                    placeholder="地点（可选）"
                                                    on_input=Callback::new(move |v| ev_location.set(v))
                                                />
                                                <Field
                                                    value=Signal::derive(move || ev_notes.get())
                                                    placeholder="备注（可选）"
                                                    on_input=Callback::new(move |v| ev_notes.set(v))
                                                />
                                                <Cluster class="l-row--2">
                                                    <span style="font-size:13px;">"全天日程"</span>
                                                    <Switch
                                                        checked=Signal::derive(move || ev_all_day.get())
                                                        on_change=Callback::new(move |v| ev_all_day.set(v))
                                                    />
                                                </Cluster>
                                                <div class="dc-color-swatches" style="align-items: center; flex-wrap: wrap;">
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
                                            </div>
                                            <div style="margin-top: 10px;">
                                                <Cluster class="l-row--1">
                                                    <Button
                                                        label="保存日程"
                                                        variant=ButtonVariant::Primary
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| save_event.run(()))
                                                    />
                                                    <Button
                                                        label="取消"
                                                        variant=ButtonVariant::Plain
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| {
                                                            ev_editing_id.set(None);
                                                            active_panel.set(None);
                                                        })
                                                    />
                                                </Cluster>
                                            </div>
                                        </div>
                                    </Card>
                                }.into_any()
                            }
                            Some("caldav") => {
                                let is_edit = cd_edit_id.get().is_some();
                                view! {
                                    <Card>
                                        <div class="dc-native-card-pad">
                                            <SectionTitle>{if is_edit { "编辑日历账户" } else { "连接 iCloud / CalDAV / ICS 订阅日历" }}</SectionTitle>
                                            <Cluster class="l-row--1">
                                                <Button
                                                    label="iCloud 预设"
                                                    variant=ButtonVariant::Secondary
                                                    size=Size::Sm
                                                    on_click=Callback::new(move |_| {
                                                        cd_provider.set("iCloud".to_string());
                                                        if cd_edit_id.get_untracked().is_none() {
                                                            cd_name.set("iCloud 日历".to_string());
                                                            cd_url.set("https://caldav.icloud.com".to_string());
                                                        }
                                                    })
                                                />
                                                <Button
                                                    label="Nextcloud / 通用 CalDAV"
                                                    variant=ButtonVariant::Secondary
                                                    size=Size::Sm
                                                    on_click=Callback::new(move |_| {
                                                        cd_provider.set("CalDAV".to_string());
                                                        if cd_edit_id.get_untracked().is_none() {
                                                            cd_name.set("CalDAV 日历".to_string());
                                                            cd_url.set("https://".to_string());
                                                        }
                                                    })
                                                />
                                                <Button
                                                    label="ICS 订阅链接"
                                                    variant=ButtonVariant::Secondary
                                                    size=Size::Sm
                                                    on_click=Callback::new(move |_| {
                                                        cd_provider.set("ICS".to_string());
                                                        if cd_edit_id.get_untracked().is_none() {
                                                            cd_name.set("订阅日历".to_string());
                                                            cd_url.set("https://".to_string());
                                                            cd_user.set(String::new());
                                                            cd_pass.set(String::new());
                                                        }
                                                    })
                                                />
                                            </Cluster>
                                            {move || {
                                                let p = cd_provider.get();
                                                let tip = if p == "iCloud" {
                                                    "提示：iCloud 必须使用在 appleid.apple.com 生成的「App 专用密码」（非 Apple ID 登录密码）。"
                                                } else if p == "ICS" {
                                                    "提示：支持 https:// 或 webcal:// 结尾的 .ics 公开订阅链接（无需填写账号密码）。"
                                                } else {
                                                    "提示：填写支持标准 CalDAV 协议的服务器地址与凭据（如 Nextcloud、Fastmail、Radical）。"
                                                };
                                                view! {
                                                    <div style="margin-top:8px;font-size:11.5px;color:var(--ink-3);">{tip}</div>
                                                }
                                            }}
                                            <div class="dc-cal-form-grid" style="margin-top: 10px;">
                                                <Field
                                                    value=Signal::derive(move || cd_name.get())
                                                    placeholder="账户显示名称"
                                                    on_input=Callback::new(move |v| cd_name.set(v))
                                                />
                                                <Field
                                                    value=Signal::derive(move || cd_url.get())
                                                    placeholder="服务器地址或 .ics 订阅链接"
                                                    on_input=Callback::new(move |v| cd_url.set(v))
                                                />
                                                {move || (cd_provider.get() != "ICS").then(|| view! {
                                                    <Field
                                                        value=Signal::derive(move || cd_user.get())
                                                        placeholder="Apple ID / 用户名"
                                                        on_input=Callback::new(move |v| cd_user.set(v))
                                                    />
                                                    <input
                                                        class="dc-native-date"
                                                        type="password"
                                                        placeholder=if cd_edit_id.get().is_some() {
                                                            "留空则保留原密码，如需修改请重新输入"
                                                        } else {
                                                            "应用专用密码（App-Specific Password）"
                                                        }
                                                        prop:value=move || cd_pass.get()
                                                        on:input=move |ev| cd_pass.set(event_target_value(&ev))
                                                    />
                                                })}
                                            </div>
                                            <div style="margin-top: 10px;">
                                                <Cluster class="l-row--1">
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
                                                                on_click=Callback::new(move |_| save_caldav.run(()))
                                                            />
                                                        }
                                                    }}
                                                    <Button
                                                        label="取消"
                                                        variant=ButtonVariant::Plain
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| {
                                                            cd_edit_id.set(None);
                                                            active_panel.set(None);
                                                        })
                                                    />
                                                </Cluster>
                                            </div>
                                        </div>
                                    </Card>
                                }.into_any()
                            }
                            _ => view! { <div /> }.into_any(),
                        }}

                        {move || {
                            if view_mode.get() == "agenda" {
                                let evs = visible_events.get();
                                if evs.is_empty() {
                                    return view! {
                                        <Card>
                                            <Empty
                                                icon=IconName::CLOCK
                                                title="当前月份暂无日程"
                                                desc="点击右上角「新建日程」添加本地日程，或连接 iCloud / CalDAV / ICS 订阅。"
                                            />
                                        </Card>
                                    }.into_any();
                                }
                                return view! {
                                    <Card>
                                        <div class="dc-native-card-pad dc-cal-agenda-list">
                                            {evs.into_iter().map(|ev| {
                                                let id = ev.id.clone();
                                                let id_ctx = ev.id.clone();
                                                let ev_click = ev.clone();
                                                let ev_ctx = ev.clone();
                                                let is_ro = ev.read_only;
                                                let bar = format!("background:{};", if ev.accent_hex.is_empty() { "#007AFF" } else { &ev.accent_hex });
                                                let date_lbl = event_date_prefix(&ev.start).to_string();
                                                let time_lbl = event_time_label(&ev);
                                                let copy_str = format!("{} ({} {})", ev.title, date_lbl, time_lbl);
                                                let loc_suffix = ev.location.as_deref().filter(|s| !s.is_empty()).map(|s| format!(" · {s}")).unwrap_or_default();
                                                view! {
                                                    <div
                                                        class="dc-cal-agenda-row"
                                                        style="cursor:pointer;"
                                                        on:click=move |_| open_edit_event.run(ev_click.clone())
                                                        on:contextmenu=move |mev| {
                                                            let mut items = Vec::new();
                                                            if !is_ro {
                                                                let ec = ev_ctx.clone();
                                                                items.push(GlassMenuItem::action(
                                                                    "编辑日程",
                                                                    IconName::SLIDERS,
                                                                    Callback::new(move |_| open_edit_event.run(ec.clone())),
                                                                ));
                                                            }
                                                            let cs = copy_str.clone();
                                                            items.push(GlassMenuItem::action(
                                                                "复制日程摘要",
                                                                IconName::INFO,
                                                                Callback::new(move |_| {
                                                                    copy_to_clipboard(&cs);
                                                                    toast_with("已复制日程摘要", Tone::Success, None);
                                                                }),
                                                            ));
                                                            if !is_ro {
                                                                let did = id_ctx.clone();
                                                                items.push(GlassMenuItem::Separator);
                                                                items.push(GlassMenuItem::danger(
                                                                    "删除日程",
                                                                    IconName::TRASH,
                                                                    Callback::new(move |_| delete_event.run(did.clone())),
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
                                                            <Button
                                                                label="删除"
                                                                icon=IconName::TRASH
                                                                variant=ButtonVariant::Danger
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| delete_event.run(id.clone()))
                                                            />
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
                            let sel = selected_day.get();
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
                                let day_evs: Vec<CalendarEventDto> = all_evs
                                    .iter()
                                    .filter(|e| event_date_prefix(&e.start) == ymd)
                                    .take(3)
                                    .cloned()
                                    .collect();
                                cells.push((ymd, cd, in_cur, day_evs));
                            }

                            view! {
                                <Card>
                                    <div class="dc-native-card-pad">
                                        <div class="dc-cal-weekdays">
                                            <span>"日"</span><span>"一"</span><span>"二"</span><span>"三"</span><span>"四"</span><span>"五"</span><span>"六"</span>
                                        </div>
                                        <div class="dc-cal-grid">
                                            {cells.into_iter().map(|(ymd, day_num, in_cur, day_evs)| {
                                                let is_today = ymd == today_cmp;
                                                let is_sel = ymd == sel;
                                                let ymd_click = ymd.clone();
                                                let ymd_ctx = ymd.clone();
                                                let cls = match (in_cur, is_sel) {
                                                    (false, true) => "dc-cal-cell is-dim is-selected",
                                                    (false, false) => "dc-cal-cell is-dim",
                                                    (true, true) => "dc-cal-cell is-selected",
                                                    (true, false) => "dc-cal-cell",
                                                };
                                                view! {
                                                    <button
                                                        class=cls
                                                        on:click=move |_| selected_day.set(ymd_click.clone())
                                                        on:contextmenu=move |mev| {
                                                            let d = ymd_ctx.clone();
                                                            selected_day.set(d.clone());
                                                            ctx_menu.show(
                                                                mev,
                                                                vec![
                                                                    GlassMenuItem::Header(d.clone()),
                                                                    GlassMenuItem::action(
                                                                        "在此日期新建日程",
                                                                        IconName::PLUS,
                                                                        Callback::new(move |_| open_new_event.run(d.clone())),
                                                                    ),
                                                                    GlassMenuItem::action(
                                                                        "回到今天",
                                                                        IconName::CLOCK,
                                                                        Callback::new(move |_| go_today.run(())),
                                                                    ),
                                                                    GlassMenuItem::Separator,
                                                                    GlassMenuItem::action(
                                                                        "立即同步日历",
                                                                        IconName::REFRESH_CW,
                                                                        Callback::new(move |_| sync_now.run(())),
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
                                                                view! {
                                                                    <div class="dc-cal-ev-pill" style=style>{ev.title}</div>
                                                                }
                                                            }).collect_view()}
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
            </Main>
        </AppShell>
    }
}
