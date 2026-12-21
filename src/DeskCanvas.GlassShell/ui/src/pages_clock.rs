use std::time::Duration;

use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::{Deserialize, Serialize};
use serde_json::json;

use crate::ipc::{close_window, ipc_call, minimize_window, toggle_maximize_window};
use crate::set_shell_theme;
use crate::ui_helpers::{copy_to_clipboard, use_glass_context_menu, GlassMenuItem};

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct WorldCityDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    city_name: String,
    #[serde(default)]
    short_name: String,
    #[serde(default)]
    iana_time_zone: String,
    #[serde(default)]
    utc_offset_minutes: i32,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct AlarmDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    hour: i32,
    #[serde(default)]
    minute: i32,
    #[serde(default)]
    label: String,
    #[serde(default)]
    repeat_days: Vec<i32>,
    #[serde(default)]
    enabled: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ClockStateDto {
    #[serde(default)]
    world_cities: Vec<WorldCityDto>,
    #[serde(default)]
    alarms: Vec<AlarmDto>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ClockSearchResultItem {
    #[serde(default)]
    id: String,
    #[serde(default)]
    city_name: String,
    #[serde(default)]
    short_name: String,
    #[serde(default)]
    region: String,
    #[serde(default)]
    iana_time_zone: String,
    #[serde(default)]
    utc_offset_minutes: i32,
}

#[derive(Clone, Debug, Default, Deserialize)]
struct ClockSearchResultDto {
    #[serde(default)]
    results: Vec<ClockSearchResultItem>,
}

const CITY_PRESETS: &[(&str, &str, &str, i32)] = &[
    ("asia-shanghai", "上海", "Asia/Shanghai", 480),
    ("asia-tokyo", "东京", "Asia/Tokyo", 540),
    ("asia-singapore", "新加坡", "Asia/Singapore", 480),
    ("america-los-angeles", "库比蒂诺", "America/Los_Angeles", -480),
    ("america-new-york", "纽约", "America/New_York", -300),
    ("europe-london", "伦敦", "Europe/London", 0),
    ("europe-paris", "巴黎", "Europe/Paris", 60),
    ("australia-sydney", "悉尼", "Australia/Sydney", 660),
];

fn city_hm_s(now_utc_ms: f64, offset_min: i32) -> (i32, i32, i32, i32) {
    let total_sec = ((now_utc_ms / 1000.0).floor() as i64) + (offset_min as i64) * 60;
    let day_sec = total_sec.rem_euclid(86400);
    let h = (day_sec / 3600) as i32;
    let m = ((day_sec % 3600) / 60) as i32;
    let s = (day_sec % 60) as i32;
    let day_index = total_sec.div_euclid(86400) as i32;
    (h, m, s, day_index)
}

fn format_ms_stopwatch(ms: u64) -> String {
    let total_cs = ms / 10;
    let cs = total_cs % 100;
    let total_s = total_cs / 100;
    let s = total_s % 60;
    let m = total_s / 60;
    format!("{m:02}:{s:02}.{cs:02}")
}

fn format_sec_timer(sec: u64) -> String {
    let h = sec / 3600;
    let m = (sec % 3600) / 60;
    let s = sec % 60;
    if h > 0 {
        format!("{h:02}:{m:02}:{s:02}")
    } else {
        format!("{m:02}:{s:02}")
    }
}

#[component]
pub fn ClockPage() -> impl IntoView {
    let ctx_menu = use_glass_context_menu();
    let tab = RwSignal::new("world".to_string()); // "world" | "alarm" | "stopwatch" | "timer"
    let cities = RwSignal::new(Vec::<WorldCityDto>::new());
    let alarms = RwSignal::new(Vec::<AlarmDto>::new());
    let adding_city = RwSignal::new(false);
    let city_query = RwSignal::new(String::new());
    let city_search_results = RwSignal::new(Vec::<ClockSearchResultItem>::new());
    let city_searching = RwSignal::new(false);

    // Alarm composer
    let alm_hour = RwSignal::new("08".to_string());
    let alm_min = RwSignal::new("00".to_string());
    let alm_label = RwSignal::new("闹钟".to_string());

    // Live wall clock tick (ms since epoch)
    let now_ms = RwSignal::new(js_sys::Date::now());
    let local_offset_min = -(js_sys::Date::new_0().get_timezone_offset() as i32);

    // Stopwatch state
    let sw_running = RwSignal::new(false);
    let sw_accum_ms = RwSignal::new(0u64);
    let sw_start_ms = RwSignal::new(0.0f64);
    let sw_laps = RwSignal::new(Vec::<u64>::new());

    // Timer state
    let tm_total_sec = RwSignal::new(300u64);
    let tm_remain_sec = RwSignal::new(300u64);
    let tm_running = RwSignal::new(false);
    let tm_end_ms = RwSignal::new(0.0f64);
    let tm_input_min = RwSignal::new("5".to_string());

    spawn_local(async move {
        match ipc_call::<ClockStateDto>("clock.getState", json!({})).await {
            Ok(st) => {
                cities.set(st.world_cities);
                alarms.set(st.alarms);
            }
            Err(e) => {
                toast_with(format!("加载时钟状态失败：{e}"), Tone::Danger, None);
            }
        }
    });

    let ticker = set_interval_with_handle(
        move || {
            let now = js_sys::Date::now();
            now_ms.set(now);
            if tm_running.get_untracked() {
                let left_ms = (tm_end_ms.get_untracked() - now).max(0.0);
                let left_s = (left_ms / 1000.0).ceil() as u64;
                tm_remain_sec.set(left_s);
                if left_s == 0 {
                    tm_running.set(false);
                    toast_with("计时器已结束", Tone::Info, None);
                }
            }
        },
        Duration::from_millis(100),
    );
    on_cleanup(move || {
        if let Ok(h) = ticker {
            h.clear();
        }
    });

    let persist_cities = Callback::new(move |next: Vec<WorldCityDto>| {
        let prev = cities.get_untracked();
        cities.set(next.clone());
        spawn_local(async move {
            match ipc_call::<ClockStateDto>(
                "clock.saveWorldCities",
                json!({ "worldCities": next }),
            )
            .await
            {
                Ok(st) => cities.set(st.world_cities),
                Err(e) => {
                    cities.set(prev);
                    toast_with(format!("保存世界时钟失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let persist_alarms = Callback::new(move |next: Vec<AlarmDto>| {
        let prev = alarms.get_untracked();
        alarms.set(next.clone());
        spawn_local(async move {
            match ipc_call::<ClockStateDto>("clock.saveAlarms", json!({ "alarms": next })).await {
                Ok(st) => alarms.set(st.alarms),
                Err(e) => {
                    alarms.set(prev);
                    toast_with(format!("保存闹钟失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let on_close = Callback::new(|_| spawn_local(close_window()));
    let on_min = Callback::new(|_| spawn_local(minimize_window()));
    let on_zoom = Callback::new(|_| spawn_local(toggle_maximize_window()));

    view! {
        <AppShell nav_hidden=true>
            <Toolbar>
                <ToolbarChrome>
                    <TrafficLights on_close=on_close on_minimize=on_min on_zoom=on_zoom />
                </ToolbarChrome>
                <ToolbarLead>
                    <ToolbarTitle title="时钟" subtitle="世界时钟 · 闹钟 · 秒表 · 计时器" />
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--2">
                        <Segmented
                            options=vec![
                                SegmentedOption::new("world", "世界时钟"),
                                SegmentedOption::new("alarm", "闹钟"),
                                SegmentedOption::new("stopwatch", "秒表"),
                                SegmentedOption::new("timer", "计时器"),
                            ]
                            value=Signal::derive(move || tab.get())
                            on_change=Callback::new(move |v: String| tab.set(v))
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

            <Main>
                <ScrollArea>
                    <Stack>
                        {move || match tab.get().as_str() {
                            "world" => view! {
                                <Cluster class="l-row--2">
                                    <SectionTitle>"世界时钟"</SectionTitle>
                                    {move || {
                                        let picking = adding_city.get();
                                        view! {
                                            <Button
                                                label=if picking { "完成" } else { "添加城市" }
                                                icon=IconName::PLUS
                                                variant=if picking { ButtonVariant::Primary } else { ButtonVariant::Secondary }
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| adding_city.update(|v| *v = !*v))
                                            />
                                        }
                                    }}
                                </Cluster>

                                {move || adding_city.get().then(|| view! {
                                    <Card>
                                        <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:12px;">
                                            <div style="display:flex;align-items:center;gap:8px;">
                                                <div style="flex:1;min-width:0;">
                                                    <SearchField
                                                        placeholder="搜索全球任意城市（如 迪拜、首尔、孟买、伦敦）…"
                                                        value=Signal::derive(move || city_query.get())
                                                        on_input=Callback::new(move |q: String| {
                                                            city_query.set(q.clone());
                                                            let trimmed = q.trim().to_string();
                                                            if trimmed.is_empty() {
                                                                city_search_results.set(Vec::new());
                                                                city_searching.set(false);
                                                                return;
                                                            }
                                                            city_searching.set(true);
                                                            spawn_local(async move {
                                                                match ipc_call::<ClockSearchResultDto>(
                                                                    "clock.searchcity",
                                                                    json!({ "query": trimmed }),
                                                                ).await {
                                                                    Ok(res) => {
                                                                        if city_query.get_untracked().trim() == trimmed {
                                                                            city_search_results.set(res.results);
                                                                        }
                                                                    }
                                                                    Err(e) => {
                                                                        toast_with(format!("搜索城市失败：{e}"), Tone::Danger, None);
                                                                    }
                                                                }
                                                                if city_query.get_untracked().trim() == trimmed {
                                                                    city_searching.set(false);
                                                                }
                                                            });
                                                        })
                                                    />
                                                </div>
                                            </div>

                                            {move || {
                                                let q = city_query.get();
                                                let searching = city_searching.get();
                                                let hits = city_search_results.get();
                                                if q.trim().is_empty() {
                                                    return view! { <span /> }.into_any();
                                                }
                                                if searching && hits.is_empty() {
                                                    return view! {
                                                        <div style="font-size:12px;opacity:0.68;padding:4px 2px;">"正在搜索全球城市…"</div>
                                                    }.into_any();
                                                }
                                                if hits.is_empty() {
                                                    return view! {
                                                        <div style="font-size:12px;opacity:0.68;padding:4px 2px;">"未找到匹配城市，请尝试中文或英文名称"</div>
                                                    }.into_any();
                                                }
                                                view! {
                                                    <div style="display:flex;flex-direction:column;gap:4px;max-height:220px;overflow-y:auto;">
                                                        {hits.into_iter().map(|hit| {
                                                            let offset_sign = if hit.utc_offset_minutes >= 0 { "+" } else { "-" };
                                                            let abs_m = hit.utc_offset_minutes.abs();
                                                            let oh = abs_m / 60;
                                                            let om = abs_m % 60;
                                                            let utc_label = if om == 0 {
                                                                format!("UTC{offset_sign}{oh}")
                                                            } else {
                                                                format!("UTC{offset_sign}{oh}:{om:02}")
                                                            };
                                                            let sub_text = if hit.region.is_empty() {
                                                                hit.iana_time_zone.clone()
                                                            } else {
                                                                format!("{} · {}", hit.region, hit.iana_time_zone)
                                                            };
                                                            let hit_click = hit.clone();
                                                            view! {
                                                                <button
                                                                    type="button"
                                                                    style="display:flex;align-items:center;justify-content:space-between;gap:10px;padding:8px 10px;border-radius:8px;border:1px solid rgba(128,128,138,0.16);background:rgba(128,128,138,0.06);color:inherit;text-align:left;cursor:pointer;font:inherit;"
                                                                    on:click=move |_| {
                                                                        let mut next = cities.get_untracked();
                                                                        if !next.iter().any(|c| c.id == hit_click.id) {
                                                                            next.push(WorldCityDto {
                                                                                id: hit_click.id.clone(),
                                                                                city_name: hit_click.city_name.clone(),
                                                                                short_name: hit_click.short_name.clone(),
                                                                                iana_time_zone: hit_click.iana_time_zone.clone(),
                                                                                utc_offset_minutes: hit_click.utc_offset_minutes,
                                                                            });
                                                                            persist_cities.run(next);
                                                                            toast_with(format!("已添加「{}」", hit_click.city_name), Tone::Success, None);
                                                                        } else {
                                                                            toast_with(format!("「{}」已在列表中", hit_click.city_name), Tone::Info, None);
                                                                        }
                                                                    }
                                                                >
                                                                    <div style="min-width:0;">
                                                                        <div style="font-size:13px;font-weight:600;">{hit.city_name}</div>
                                                                        <div style="font-size:11.5px;opacity:0.68;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{sub_text}</div>
                                                                    </div>
                                                                    <Badge label=utc_label variant=BadgeVariant::Neutral />
                                                                </button>
                                                            }
                                                        }).collect_view()}
                                                    </div>
                                                }.into_any()
                                            }}

                                            <div style="font-size:11.5px;opacity:0.64;">"热门城市快捷添加"</div>
                                            <Cluster class="l-row--1">
                                                {CITY_PRESETS.iter().map(|&(id, name, iana, offset)| {
                                                    view! {
                                                        <Button
                                                            label=name
                                                            variant=ButtonVariant::Secondary
                                                            size=Size::Sm
                                                            on_click=Callback::new(move |_| {
                                                                let mut next = cities.get_untracked();
                                                                if !next.iter().any(|c| c.id == id) {
                                                                    next.push(WorldCityDto {
                                                                        id: id.to_string(),
                                                                        city_name: name.to_string(),
                                                                        short_name: name.to_string(),
                                                                        iana_time_zone: iana.to_string(),
                                                                        utc_offset_minutes: offset,
                                                                    });
                                                                    persist_cities.run(next);
                                                                }
                                                            })
                                                        />
                                                    }
                                                }).collect_view()}
                                            </Cluster>
                                        </div>
                                    </Card>
                                })}

                                <div class="dc-clk-world-grid">
                                    {move || {
                                        let now = now_ms.get();
                                        let (_, _, _, local_day) = city_hm_s(now, local_offset_min);
                                        cities.get().into_iter().map(|c| {
                                            let (h, m, s, c_day) = city_hm_s(now, c.utc_offset_minutes);
                                            let is_night = h < 6 || h >= 18;
                                            let day_tag = match c_day - local_day {
                                                d if d > 0 => "明天",
                                                d if d < 0 => "昨天",
                                                _ => "今天",
                                            };
                                            let diff_min = c.utc_offset_minutes - local_offset_min;
                                            let diff_str = if diff_min == 0 {
                                                "本地时间".to_string()
                                            } else {
                                                let sign = if diff_min > 0 { "+" } else { "-" };
                                                let abs_m = diff_min.abs();
                                                let dh = abs_m / 60;
                                                let dm = abs_m % 60;
                                                if dm == 0 {
                                                    format!("{day_tag} {sign}{dh}小时")
                                                } else {
                                                    format!("{day_tag} {sign}{dh}:{dm:02}")
                                                }
                                            };

                                            let h_deg = ((h % 12) as f64 + (m as f64) / 60.0) * 30.0;
                                            let m_deg = (m as f64 + (s as f64) / 60.0) * 6.0;
                                            let s_deg = (s as f64) * 6.0;
                                            let cid = c.id.clone();
                                            let cid_ctx = c.id.clone();
                                            let copy_time = format!("{} {:02}:{:02} ({})", c.city_name, h, m, diff_str);

                                            view! {
                                                <Card>
                                                    <div
                                                        class="dc-clk-city-card"
                                                        on:contextmenu=move |ev| {
                                                            let cp = copy_time.clone();
                                                            let rm_id = cid_ctx.clone();
                                                            ctx_menu.show(
                                                                ev,
                                                                vec![
                                                                    GlassMenuItem::action(
                                                                        "复制城市时间",
                                                                        IconName::INFO,
                                                                        Callback::new(move |_| {
                                                                            copy_to_clipboard(&cp);
                                                                            toast_with("已复制城市时间", Tone::Success, None);
                                                                        }),
                                                                    ),
                                                                    GlassMenuItem::action(
                                                                        "添加其他城市",
                                                                        IconName::PLUS,
                                                                        Callback::new(move |_| adding_city.set(true)),
                                                                    ),
                                                                    GlassMenuItem::Separator,
                                                                    GlassMenuItem::danger(
                                                                        "移除城市",
                                                                        IconName::TRASH,
                                                                        Callback::new(move |_| {
                                                                            let next: Vec<_> = cities
                                                                                .get_untracked()
                                                                                .into_iter()
                                                                                .filter(|x| x.id != rm_id)
                                                                                .collect();
                                                                            persist_cities.run(next);
                                                                        }),
                                                                    ),
                                                                ],
                                                            );
                                                        }
                                                    >
                                                        <button
                                                            class="dc-clk-remove"
                                                            title="移除城市"
                                                            on:click=move |_| {
                                                                let next: Vec<_> = cities
                                                                    .get_untracked()
                                                                    .into_iter()
                                                                    .filter(|x| x.id != cid)
                                                                    .collect();
                                                                persist_cities.run(next);
                                                            }
                                                        >"×"</button>
                                                        <svg class=if is_night { "dc-clk-dial is-night" } else { "dc-clk-dial" } viewBox="0 0 100 100">
                                                            <circle cx="50" cy="50" r="46" class="dc-dial-face" />
                                                            <line x1="50" y1="9" x2="50" y2="15" class="dc-dial-tick" />
                                                            <line x1="91" y1="50" x2="85" y2="50" class="dc-dial-tick" />
                                                            <line x1="50" y1="91" x2="50" y2="85" class="dc-dial-tick" />
                                                            <line x1="9" y1="50" x2="15" y2="50" class="dc-dial-tick" />
                                                            <line x1="50" y1="50" x2="50" y2="27" class="dc-hand-h" transform=format!("rotate({h_deg:.1} 50 50)") />
                                                            <line x1="50" y1="50" x2="50" y2="18" class="dc-hand-m" transform=format!("rotate({m_deg:.1} 50 50)") />
                                                            <line x1="50" y1="58" x2="50" y2="16" class="dc-hand-s" transform=format!("rotate({s_deg:.1} 50 50)") />
                                                            <circle cx="50" cy="50" r="2.6" fill="#FF9F0A" />
                                                        </svg>
                                                        <div class="dc-clk-city-name">{c.city_name}</div>
                                                        <div class="dc-clk-city-diff">{diff_str}</div>
                                                        <div class="dc-clk-city-digital dc-tabular">{format!("{h:02}:{m:02}")}</div>
                                                    </div>
                                                </Card>
                                            }
                                        }).collect_view()
                                    }}
                                </div>
                            }.into_any(),

                            "alarm" => view! {
                                <SectionTitle>"新建闹钟"</SectionTitle>
                                <Card>
                                    <div class="dc-native-card-pad">
                                        <Cluster class="l-row--2">
                                            <div style="width: 72px;">
                                                <Field
                                                    value=Signal::derive(move || alm_hour.get())
                                                    placeholder="时"
                                                    on_input=Callback::new(move |v| alm_hour.set(v))
                                                />
                                            </div>
                                            <span style="font-weight: 600;">":"</span>
                                            <div style="width: 72px;">
                                                <Field
                                                    value=Signal::derive(move || alm_min.get())
                                                    placeholder="分"
                                                    on_input=Callback::new(move |v| alm_min.set(v))
                                                />
                                            </div>
                                            <div style="flex: 1; min-width: 160px;">
                                                <Field
                                                    value=Signal::derive(move || alm_label.get())
                                                    placeholder="闹钟标签"
                                                    on_input=Callback::new(move |v| alm_label.set(v))
                                                />
                                            </div>
                                            <Button
                                                label="添加闹钟"
                                                icon=IconName::PLUS
                                                variant=ButtonVariant::Primary
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| {
                                                    let h = alm_hour.get_untracked().trim().parse::<i32>().unwrap_or(8).clamp(0, 23);
                                                    let m = alm_min.get_untracked().trim().parse::<i32>().unwrap_or(0).clamp(0, 59);
                                                    let lbl = alm_label.get_untracked().trim().to_string();
                                                    let mut next = alarms.get_untracked();
                                                    next.push(AlarmDto {
                                                        id: format!("alm-{}", js_sys::Date::now() as u64),
                                                        hour: h,
                                                        minute: m,
                                                        label: if lbl.is_empty() { "闹钟".to_string() } else { lbl },
                                                        repeat_days: Vec::new(),
                                                        enabled: true,
                                                    });
                                                    persist_alarms.run(next);
                                                })
                                            />
                                        </Cluster>
                                    </div>
                                </Card>

                                <SectionTitle>"已设闹钟"</SectionTitle>
                                <Card>
                                    {move || {
                                        let list = alarms.get();
                                        if list.is_empty() {
                                            return view! {
                                                <Empty
                                                    icon=IconName::CLOCK
                                                    title="暂无闹钟"
                                                    desc="在上方输入时间与标签，点击「添加闹钟」即可创建。"
                                                />
                                            }.into_any();
                                        }
                                        list.into_iter().map(|a| {
                                            let id_tog = a.id.clone();
                                            let id_del = a.id.clone();
                                            let id_tog_ctx = a.id.clone();
                                            let id_del_ctx = a.id.clone();
                                            let enabled = a.enabled;
                                            let copy_alarm = format!("{:02}:{:02} {}", a.hour, a.minute, a.label);
                                            view! {
                                                <div
                                                    class=if enabled { "c-row" } else { "c-row dc-clk-alarm-off" }
                                                    on:contextmenu=move |ev| {
                                                        let tid = id_tog_ctx.clone();
                                                        let did = id_del_ctx.clone();
                                                        let cp = copy_alarm.clone();
                                                        ctx_menu.show(
                                                            ev,
                                                            vec![
                                                                GlassMenuItem::action(
                                                                    if enabled { "关闭闹钟" } else { "开启闹钟" },
                                                                    IconName::CLOCK,
                                                                    Callback::new(move |_| {
                                                                        let mut next = alarms.get_untracked();
                                                                        if let Some(x) = next.iter_mut().find(|i| i.id == tid) {
                                                                            x.enabled = !enabled;
                                                                        }
                                                                        persist_alarms.run(next);
                                                                    }),
                                                                ),
                                                                GlassMenuItem::action(
                                                                    "复制闹钟信息",
                                                                    IconName::INFO,
                                                                    Callback::new(move |_| {
                                                                        copy_to_clipboard(&cp);
                                                                        toast_with("已复制闹钟信息", Tone::Success, None);
                                                                    }),
                                                                ),
                                                                GlassMenuItem::Separator,
                                                                GlassMenuItem::danger(
                                                                    "删除闹钟",
                                                                    IconName::TRASH,
                                                                    Callback::new(move |_| {
                                                                        let next: Vec<_> = alarms
                                                                            .get_untracked()
                                                                            .into_iter()
                                                                            .filter(|i| i.id != did)
                                                                            .collect();
                                                                        persist_alarms.run(next);
                                                                    }),
                                                                ),
                                                            ],
                                                        );
                                                    }
                                                >
                                                    <div class="c-row__label">
                                                        <div class="dc-clk-alarm-time dc-tabular">{format!("{:02}:{:02}", a.hour, a.minute)}</div>
                                                        <div class="dc-clk-alarm-label">{a.label}</div>
                                                    </div>
                                                    <div class="c-row__control">
                                                        <Cluster class="l-row--2">
                                                            <Switch
                                                                checked=Signal::derive(move || enabled)
                                                                on_change=Callback::new(move |checked| {
                                                                    let mut next = alarms.get_untracked();
                                                                    if let Some(x) = next.iter_mut().find(|i| i.id == id_tog) {
                                                                        x.enabled = checked;
                                                                    }
                                                                    persist_alarms.run(next);
                                                                })
                                                            />
                                                            <Button
                                                                label="删除"
                                                                icon=IconName::TRASH
                                                                variant=ButtonVariant::Danger
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| {
                                                                    let next: Vec<_> = alarms
                                                                        .get_untracked()
                                                                        .into_iter()
                                                                        .filter(|i| i.id != id_del)
                                                                        .collect();
                                                                    persist_alarms.run(next);
                                                                })
                                                            />
                                                        </Cluster>
                                                    </div>
                                                </div>
                                            }
                                        }).collect_view().into_any()
                                    }}
                                </Card>
                            }.into_any(),

                            "stopwatch" => view! {
                                <Card>
                                    <div class="dc-clk-center-pane">
                                        <div class="dc-clk-hero-num dc-tabular">
                                            {move || {
                                                let extra = if sw_running.get() {
                                                    (now_ms.get() - sw_start_ms.get()).max(0.0) as u64
                                                } else {
                                                    0
                                                };
                                                format_ms_stopwatch(sw_accum_ms.get() + extra)
                                            }}
                                        </div>
                                        <Cluster class="l-row--2">
                                            {move || {
                                                let running = sw_running.get();
                                                view! {
                                                    <Button
                                                        label=if running { "计次" } else { "复位" }
                                                        variant=ButtonVariant::Secondary
                                                        on_click=Callback::new(move |_| {
                                                            if sw_running.get_untracked() {
                                                                let total = sw_accum_ms.get_untracked()
                                                                    + (js_sys::Date::now() - sw_start_ms.get_untracked()).max(0.0) as u64;
                                                                sw_laps.update(|v| v.insert(0, total));
                                                            } else {
                                                                sw_accum_ms.set(0);
                                                                sw_laps.set(Vec::new());
                                                            }
                                                        })
                                                    />
                                                    <Button
                                                        label=if running { "停止" } else { "启动" }
                                                        variant=if running { ButtonVariant::Danger } else { ButtonVariant::Primary }
                                                        on_click=Callback::new(move |_| {
                                                            if sw_running.get_untracked() {
                                                                let delta = (js_sys::Date::now() - sw_start_ms.get_untracked()).max(0.0) as u64;
                                                                sw_accum_ms.update(|a| *a += delta);
                                                                sw_running.set(false);
                                                            } else {
                                                                sw_start_ms.set(js_sys::Date::now());
                                                                sw_running.set(true);
                                                            }
                                                        })
                                                    />
                                                }
                                            }}
                                        </Cluster>
                                        <div class="dc-clk-laps">
                                            {move || {
                                                let laps = sw_laps.get();
                                                let total = laps.len();
                                                laps.into_iter().enumerate().map(|(i, ms)| view! {
                                                    <div class="dc-clk-lap-row dc-tabular">
                                                        <span>{format!("计次 {}", total - i)}</span>
                                                        <span>{format_ms_stopwatch(ms)}</span>
                                                    </div>
                                                }).collect_view()
                                            }}
                                        </div>
                                    </div>
                                </Card>
                            }.into_any(),

                            _ => view! {
                                <Card>
                                    <div class="dc-clk-center-pane">
                                        <div class="dc-clk-ring-wrap">
                                            <svg class="dc-clk-ring" viewBox="0 0 180 180">
                                                <circle cx="90" cy="90" r="80" class="dc-ring-bg" />
                                                <circle
                                                    cx="90" cy="90" r="80"
                                                    class="dc-ring-fg"
                                                    stroke-dasharray="502.65"
                                                    stroke-dashoffset=move || {
                                                        let tot = tm_total_sec.get().max(1) as f64;
                                                        let rem = tm_remain_sec.get() as f64;
                                                        format!("{:.2}", 502.65 * (1.0 - (rem / tot).clamp(0.0, 1.0)))
                                                    }
                                                />
                                            </svg>
                                            <div class="dc-clk-ring-text dc-tabular">
                                                {move || format_sec_timer(tm_remain_sec.get())}
                                            </div>
                                        </div>

                                        <Cluster class="l-row--1">
                                            {[("1 分钟", 60u64), ("5 分钟", 300), ("15 分钟", 900), ("25 分钟", 1500)]
                                                .into_iter()
                                                .map(|(lbl, sec)| view! {
                                                    <Button
                                                        label=lbl
                                                        variant=ButtonVariant::Secondary
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| {
                                                            tm_running.set(false);
                                                            tm_total_sec.set(sec);
                                                            tm_remain_sec.set(sec);
                                                            tm_input_min.set((sec / 60).to_string());
                                                        })
                                                    />
                                                })
                                                .collect_view()}
                                            <div style="width: 84px;">
                                                <Field
                                                    value=Signal::derive(move || tm_input_min.get())
                                                    placeholder="分钟"
                                                    on_input=Callback::new(move |v: String| {
                                                        tm_input_min.set(v.clone());
                                                        if let Ok(mins) = v.trim().parse::<u64>() {
                                                            let sec = mins.clamp(1, 360) * 60;
                                                            tm_running.set(false);
                                                            tm_total_sec.set(sec);
                                                            tm_remain_sec.set(sec);
                                                        }
                                                    })
                                                />
                                            </div>
                                        </Cluster>

                                        <Cluster class="l-row--2">
                                            <Button
                                                label="重置"
                                                icon=IconName::ROTATE_CCW
                                                variant=ButtonVariant::Secondary
                                                on_click=Callback::new(move |_| {
                                                    tm_running.set(false);
                                                    tm_remain_sec.set(tm_total_sec.get_untracked());
                                                })
                                            />
                                            {move || {
                                                let running = tm_running.get();
                                                view! {
                                                    <Button
                                                        label=if running { "暂停" } else { "开始" }
                                                        variant=if running { ButtonVariant::Danger } else { ButtonVariant::Primary }
                                                        on_click=Callback::new(move |_| {
                                                            if tm_running.get_untracked() {
                                                                tm_running.set(false);
                                                            } else {
                                                                let rem = tm_remain_sec.get_untracked();
                                                                let start_sec = if rem == 0 { tm_total_sec.get_untracked() } else { rem };
                                                                tm_remain_sec.set(start_sec);
                                                                tm_end_ms.set(js_sys::Date::now() + (start_sec as f64) * 1000.0);
                                                                tm_running.set(true);
                                                            }
                                                        })
                                                    />
                                                }
                                            }}
                                        </Cluster>
                                    </div>
                                </Card>
                            }.into_any(),
                        }}
                    </Stack>
                </ScrollArea>
                <div class="c-topveil"></div>
            </Main>
        </AppShell>
    }
}
