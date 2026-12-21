use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};

use crate::ipc::{close_window, ipc_call, minimize_window, toggle_maximize_window};
use crate::set_shell_theme;
use crate::ui_helpers::{copy_to_clipboard, use_glass_context_menu, GlassMenuItem};

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct WeatherCityDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    name: String,
    #[serde(default)]
    region: String,
    #[serde(default)]
    latitude: f64,
    #[serde(default)]
    longitude: f64,
    #[serde(default)]
    is_default: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct WeatherStateDto {
    #[serde(default)]
    use_fahrenheit: bool,
    #[serde(default)]
    cities: Vec<WeatherCityDto>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct GeoCityResult {
    #[serde(default)]
    name: String,
    #[serde(default)]
    region: String,
    #[serde(default)]
    latitude: f64,
    #[serde(default)]
    longitude: f64,
}

#[derive(Clone, Debug, Default, Deserialize)]
struct GeoSearchResponse {
    #[serde(default)]
    results: Vec<GeoCityResult>,
}

#[derive(Clone, Debug, Default)]
struct HourlyPoint {
    label: String,
    temp: i32,
    code: i32,
    precip_prob: i32,
    wind: i32,
}

#[derive(Clone, Debug, Default)]
struct DailyPoint {
    label: String,
    low: i32,
    high: i32,
    code: i32,
    precip_prob: i32,
    precip_sum: f64,
    wind_max: i32,
}

#[derive(Clone, Debug, Default)]
struct WeatherDetail {
    temp: i32,
    feels_like: i32,
    high: i32,
    low: i32,
    code: i32,
    is_day: bool,
    humidity: i32,
    wind_speed: i32,
    wind_dir: i32,
    pressure: Option<i32>,
    visibility_km: Option<f64>,
    uv_max: f64,
    precip_now: f64,
    sunrise: String,
    sunset: String,
    aqi: Option<i32>,
    pm25: Option<f64>,
    hourly: Vec<HourlyPoint>,
    daily: Vec<DailyPoint>,
}

fn weather_code_text(code: i32) -> &'static str {
    match code {
        0 => "晴朗",
        1 => "大部晴朗",
        2 => "局部多云",
        3 => "阴天",
        45 | 48 => "雾",
        51 | 53 | 55 => "毛毛雨",
        56 | 57 => "冻毛毛雨",
        61 | 63 | 65 => "降雨",
        66 | 67 => "冻雨",
        71 | 73 | 75 | 77 => "降雪",
        80 | 81 | 82 => "阵雨",
        85 | 86 => "阵雪",
        95 => "雷暴",
        96 | 99 => "强雷暴",
        _ => "多云",
    }
}

fn wind_direction_label(deg: i32) -> &'static str {
    let dirs = ["北风", "东北风", "东风", "东南风", "南风", "西南风", "西风", "西北风"];
    let idx = (((deg % 360 + 360) % 360 + 22) / 45) % 8;
    dirs[idx as usize]
}

fn aqi_label(aqi: i32) -> (&'static str, BadgeVariant, &'static str) {
    match aqi {
        0..=50 => ("优", BadgeVariant::Accent, "color:#22c55e;"),
        51..=100 => ("良", BadgeVariant::Neutral, "color:#f59e0b;"),
        101..=150 => ("轻度污染", BadgeVariant::Danger, ""),
        _ => ("较差", BadgeVariant::Danger, ""),
    }
}

fn uv_level(uv: f64) -> &'static str {
    if uv < 3.0 {
        "低"
    } else if uv < 6.0 {
        "中等"
    } else if uv < 8.0 {
        "高"
    } else if uv < 11.0 {
        "很高"
    } else {
        "极强"
    }
}

fn weekday_cn_from_iso(date_str: &str, idx: usize) -> String {
    if idx == 0 {
        return "今天".to_string();
    }
    let parts: Vec<i32> = date_str
        .split('-')
        .filter_map(|p| p.parse::<i32>().ok())
        .collect();
    if parts.len() == 3 {
        let d = js_sys::Date::new_with_year_month_day(parts[0] as u32, parts[1] - 1, parts[2]);
        let names = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];
        return names[(d.get_day() as usize) % 7].to_string();
    }
    date_str.to_string()
}

fn extract_hhmm(iso: &str) -> String {
    iso.split('T')
        .nth(1)
        .map(|t| t.chars().take(5).collect())
        .unwrap_or_else(|| "--:--".to_string())
}

fn parse_weather_response(val: &Value) -> WeatherDetail {
    let mut out = WeatherDetail::default();
    let f = val.get("forecast").unwrap_or(val);
    let mut current_time_hour_prefix = Option::<String>::None;
    if let Some(cur) = f.get("current") {
        out.temp = cur.get("temperature_2m").and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32;
        out.feels_like = cur.get("apparent_temperature").and_then(|v| v.as_f64()).unwrap_or(out.temp as f64).round() as i32;
        out.code = cur.get("weather_code").and_then(|v| v.as_i64()).unwrap_or(0) as i32;
        out.is_day = cur.get("is_day").and_then(|v| v.as_i64()).unwrap_or(1) != 0;
        out.humidity = cur.get("relative_humidity_2m").and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32;
        out.wind_speed = cur.get("wind_speed_10m").and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32;
        out.wind_dir = cur.get("wind_direction_10m").and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32;
        out.pressure = cur.get("surface_pressure").and_then(|v| v.as_f64()).map(|v| v.round() as i32);
        out.precip_now = cur.get("precipitation").and_then(|v| v.as_f64()).unwrap_or(0.0);
        if let Some(ct) = cur.get("time").and_then(|v| v.as_str()) {
            if ct.len() >= 13 {
                current_time_hour_prefix = Some(ct[..13].to_string());
            }
        }
    }

    if let Some(daily) = f.get("daily") {
        let times = daily.get("time").and_then(|v| v.as_array());
        let codes = daily.get("weather_code").and_then(|v| v.as_array());
        let highs = daily.get("temperature_2m_max").and_then(|v| v.as_array());
        let lows = daily.get("temperature_2m_min").and_then(|v| v.as_array());
        let p_prob = daily.get("precipitation_probability_max").and_then(|v| v.as_array());
        let p_sum = daily.get("precipitation_sum").and_then(|v| v.as_array());
        let w_max = daily.get("wind_speed_10m_max").and_then(|v| v.as_array());
        let sunrises = daily.get("sunrise").and_then(|v| v.as_array());
        let sunsets = daily.get("sunset").and_then(|v| v.as_array());
        let uvs = daily.get("uv_index_max").and_then(|v| v.as_array());

        if let Some(sr) = sunrises.and_then(|a| a.first()).and_then(|v| v.as_str()) {
            out.sunrise = extract_hhmm(sr);
        }
        if let Some(ss) = sunsets.and_then(|a| a.first()).and_then(|v| v.as_str()) {
            out.sunset = extract_hhmm(ss);
        }
        if let Some(uv) = uvs.and_then(|a| a.first()).and_then(|v| v.as_f64()) {
            out.uv_max = uv;
        }

        if let Some(ts) = times {
            for (i, t) in ts.iter().take(10).enumerate() {
                let ds = t.as_str().unwrap_or("");
                let hi = highs.and_then(|a| a.get(i)).and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32;
                let lo = lows.and_then(|a| a.get(i)).and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32;
                let code = codes.and_then(|a| a.get(i)).and_then(|v| v.as_i64()).unwrap_or(0) as i32;
                let pp = p_prob.and_then(|a| a.get(i)).and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32;
                let ps = p_sum.and_then(|a| a.get(i)).and_then(|v| v.as_f64()).unwrap_or(0.0);
                let wm = w_max.and_then(|a| a.get(i)).and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32;
                if i == 0 {
                    out.high = hi;
                    out.low = lo;
                }
                out.daily.push(DailyPoint {
                    label: weekday_cn_from_iso(ds, i),
                    low: lo,
                    high: hi,
                    code,
                    precip_prob: pp,
                    precip_sum: ps,
                    wind_max: wm,
                });
            }
        }
    }

    if let Some(hourly) = f.get("hourly") {
        let times = hourly.get("time").and_then(|v| v.as_array());
        let temps = hourly.get("temperature_2m").and_then(|v| v.as_array());
        let codes = hourly.get("weather_code").and_then(|v| v.as_array());
        let probs = hourly.get("precipitation_probability").and_then(|v| v.as_array());
        let winds = hourly.get("wind_speed_10m").and_then(|v| v.as_array());
        let vis = hourly.get("visibility").and_then(|v| v.as_array());

        let matched_idx = times.and_then(|ts| {
            let prefix = current_time_hour_prefix.as_deref()?;
            ts.iter().position(|t| t.as_str().map(|s| s.starts_with(prefix)).unwrap_or(false))
        });
        let now_idx = matched_idx.unwrap_or(0);
        out.visibility_km = vis
            .and_then(|a| a.get(now_idx))
            .and_then(|v| v.as_f64())
            .map(|v_m| (v_m / 1000.0).max(0.1));

        if let Some(ts) = times {
            let start_idx = now_idx.min(ts.len().saturating_sub(1));
            for offset in 0..24 {
                let i = start_idx + offset;
                if i >= ts.len() {
                    break;
                }
                let raw = ts[i].as_str().unwrap_or("");
                let lbl = if offset == 0 {
                    "现在".to_string()
                } else {
                    format!("{}时", extract_hhmm(raw).split(':').next().unwrap_or("00"))
                };
                out.hourly.push(HourlyPoint {
                    label: lbl,
                    temp: temps.and_then(|a| a.get(i)).and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32,
                    code: codes.and_then(|a| a.get(i)).and_then(|v| v.as_i64()).unwrap_or(0) as i32,
                    precip_prob: probs.and_then(|a| a.get(i)).and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32,
                    wind: winds.and_then(|a| a.get(i)).and_then(|v| v.as_f64()).unwrap_or(0.0).round() as i32,
                });
            }
        }
    }

    if let Some(aqi) = val.get("airQuality").and_then(|a| a.get("current")) {
        out.aqi = aqi.get("us_aqi").and_then(|v| v.as_f64()).map(|v| v.round() as i32);
        out.pm25 = aqi.get("pm2_5").and_then(|v| v.as_f64());
    }

    out
}

#[component]
pub fn WeatherPage() -> impl IntoView {
    let ctx_menu = use_glass_context_menu();
    let nav_hidden = RwSignal::new(false);
    let state = RwSignal::new(WeatherStateDto::default());
    let selected_id = RwSignal::new(String::new());
    let detail = RwSignal::new(None::<WeatherDetail>);
    let loading = RwSignal::new(true);
    let view_mode = RwSignal::new("conditions".to_string());

    let search_q = RwSignal::new(String::new());
    let search_results = RwSignal::new(Vec::<GeoCityResult>::new());

    let fetch_for_city = Callback::new(move |(city, use_f): (WeatherCityDto, bool)| {
        loading.set(true);
        spawn_local(async move {
            match ipc_call::<Value>(
                "weather.fetch",
                json!({
                    "latitude": city.latitude,
                    "longitude": city.longitude,
                    "useFahrenheit": use_f,
                }),
            )
            .await
            {
                Ok(v) => detail.set(Some(parse_weather_response(&v))),
                Err(e) => { toast_with(format!("获取天气失败：{e}"), Tone::Danger, None); }
            }
            loading.set(false);
        });
    });

    spawn_local(async move {
        match ipc_call::<WeatherStateDto>("weather.getstate", json!({})).await {
            Ok(st) => {
                let first = st.cities.first().cloned();
                let use_f = st.use_fahrenheit;
                if let Some(c) = first {
                    selected_id.set(c.id.clone());
                    fetch_for_city.run((c, use_f));
                } else {
                    loading.set(false);
                }
                state.set(st);
            }
            Err(e) => {
                loading.set(false);
                toast_with(format!("加载天气城市列表失败：{e}"), Tone::Danger, None);
            }
        }
    });

    let run_search = Callback::new(move |q: String| {
        search_q.set(q.clone());
        let trimmed = q.trim().to_string();
        if trimmed.is_empty() {
            search_results.set(Vec::new());
            return;
        }
        spawn_local(async move {
            match ipc_call::<GeoSearchResponse>(
                "weather.searchcity",
                json!({ "query": trimmed }),
            )
            .await
            {
                Ok(resp) => {
                    if search_q.get_untracked().trim() == trimmed {
                        search_results.set(resp.results);
                    }
                }
                Err(e) => {
                    toast_with(format!("搜索城市失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let add_city = Callback::new(move |geo: GeoCityResult| {
        spawn_local(async move {
            if let Ok(st) = ipc_call::<WeatherStateDto>(
                "weather.addcity",
                json!({
                    "name": geo.name,
                    "region": geo.region,
                    "latitude": geo.latitude,
                    "longitude": geo.longitude,
                }),
            )
            .await
            {
                let use_f = st.use_fahrenheit;
                if let Some(added) = st.cities.last().cloned() {
                    selected_id.set(added.id.clone());
                    fetch_for_city.run((added, use_f));
                }
                state.set(st);
                search_q.set(String::new());
                search_results.set(Vec::new());
                toast_with("已添加城市".to_string(), Tone::Success, None);
            }
        });
    });

    let remove_city = Callback::new(move |id: String| {
        spawn_local(async move {
            if let Ok(st) = ipc_call::<WeatherStateDto>("weather.removecity", json!({ "id": id })).await {
                if selected_id.get_untracked() == id {
                    if let Some(first) = st.cities.first().cloned() {
                        selected_id.set(first.id.clone());
                        fetch_for_city.run((first, st.use_fahrenheit));
                    }
                }
                state.set(st);
            }
        });
    });

    let set_unit = Callback::new(move |unit: String| {
        let use_f = unit == "F";
        spawn_local(async move {
            if let Ok(st) = ipc_call::<WeatherStateDto>("weather.setunit", json!({ "useFahrenheit": use_f })).await {
                let cur_id = selected_id.get_untracked();
                if let Some(c) = st.cities.iter().find(|c| c.id == cur_id).cloned().or_else(|| st.cities.first().cloned()) {
                    fetch_for_city.run((c, st.use_fahrenheit));
                }
                state.set(st);
            }
        });
    });

    let on_close = Callback::new(|_| spawn_local(close_window()));
    let on_min = Callback::new(|_| spawn_local(minimize_window()));
    let on_zoom = Callback::new(|_| spawn_local(toggle_maximize_window()));

    let sky_class = move || {
        let theme = match detail.get() {
            Some(d) => match d.code {
                95 | 96 | 99 => "dc-weather-sky--storm",
                71 | 73 | 75 | 77 | 85 | 86 => "dc-weather-sky--snow",
                51..=67 | 80..=82 => "dc-weather-sky--rain",
                45 | 48 => "dc-weather-sky--fog",
                3 => "dc-weather-sky--overcast",
                1 | 2 => if d.is_day { "dc-weather-sky--cloudy-day" } else { "dc-weather-sky--clear-night" },
                _ => if d.is_day { "dc-weather-sky--clear-day" } else { "dc-weather-sky--clear-night" },
            },
            None => "dc-weather-sky--clear-day",
        };
        format!("dc-weather-app {theme}")
    };

    view! {
        <div class=sky_class>
        <AppShell nav_hidden=Signal::derive(move || nav_hidden.get())>
            <Toolbar>
                <ToolbarChrome>
                    <TrafficLights on_close=on_close on_minimize=on_min on_zoom=on_zoom />
                    <Capsule size=CapsuleSize::Round class="l-chrome__toggle">
                        <IconButton
                            icon=IconName::PANEL_LEFT
                            label="展开或收起城市侧边栏"
                            on_click=Callback::new(move |_| nav_hidden.update(|v| *v = !*v))
                        />
                    </Capsule>
                </ToolbarChrome>
                <ToolbarLead>
                    {move || {
                        let st = state.get();
                        let cur_id = selected_id.get();
                        let city_name = st.cities.iter().find(|c| c.id == cur_id).map(|c| c.name.clone()).unwrap_or_else(|| "天气".to_string());
                        view! { <ToolbarTitle title=city_name subtitle="实时气象与 10 日预报" /> }
                    }}
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        <Segmented
                            options=vec![
                                SegmentedOption::new("conditions", "当前天气"),
                                SegmentedOption::new("precipitation", "降水"),
                                SegmentedOption::new("wind", "风速"),
                            ]
                            value=Signal::derive(move || view_mode.get())
                            on_change=Callback::new(move |v: String| view_mode.set(v))
                        />
                        <Segmented
                            options=vec![
                                SegmentedOption::new("C", "°C"),
                                SegmentedOption::new("F", "°F"),
                            ]
                            value=Signal::derive(move || if state.get().use_fahrenheit { "F".to_string() } else { "C".to_string() })
                            on_change=set_unit
                        />
                        <Capsule size=CapsuleSize::Round>
                            <IconButton
                                icon=IconName::REFRESH_CW
                                label="刷新当前天气"
                                on_click=Callback::new(move |_| {
                                    let st = state.get_untracked();
                                    let cur_id = selected_id.get_untracked();
                                    if let Some(c) = st.cities.iter().find(|c| c.id == cur_id).cloned() {
                                        fetch_for_city.run((c, st.use_fahrenheit));
                                    }
                                })
                            />
                        </Capsule>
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
                    <div class="dc-weather-sidebar-search">
                        <SearchField
                            placeholder="搜索城市添加…"
                            value=Signal::derive(move || search_q.get())
                            on_input=run_search
                        />
                    </div>
                </NavGroup>

                {move || {
                    let results = search_results.get();
                    if results.is_empty() {
                        return view! { <span /> }.into_any();
                    }
                    view! {
                        <NavGroup>
                            <NavSection label="搜索结果" />
                            <div style="display:flex;flex-direction:column;gap:4px;">
                                {results.into_iter().map(|r| {
                                    let r_click = r.clone();
                                    view! {
                                        <div
                                            class="dc-weather-city-card"
                                            on:click=move |_| add_city.run(r_click.clone())
                                        >
                                            <div style="min-width:0;flex:1;">
                                                <div style="font-size:13px;font-weight:600;">{r.name}</div>
                                                <div style="font-size:11px;color:var(--ink-3);">{r.region}</div>
                                            </div>
                                            <Badge label="+ 添加" variant=BadgeVariant::Accent />
                                        </div>
                                    }
                                }).collect_view()}
                            </div>
                        </NavGroup>
                    }.into_any()
                }}

                <NavGroup>
                    <NavSection label="已固定城市" />
                    <div style="display:flex;flex-direction:column;gap:4px;">
                        {move || {
                            let st = state.get();
                            let use_f = st.use_fahrenheit;
                            let cur_id = selected_id.get();
                            st.cities.into_iter().map(|city| {
                                let is_active = city.id == cur_id;
                                let c_sel = city.clone();
                                let c_ctx = city.clone();
                                let id_del = city.id.clone();
                                let id_del_ctx = city.id.clone();
                                let can_del = !city.is_default;
                                view! {
                                    <div
                                        class="dc-weather-city-card"
                                        class:is-active=is_active
                                        on:click=move |_| {
                                            selected_id.set(c_sel.id.clone());
                                            fetch_for_city.run((c_sel.clone(), use_f));
                                        }
                                        on:contextmenu=move |ev| {
                                            let c_sw = c_ctx.clone();
                                            let c_rf = c_ctx.clone();
                                            let mut items = vec![
                                                GlassMenuItem::action(
                                                    "切换到此城市",
                                                    IconName::CLOUD,
                                                    Callback::new(move |_| {
                                                        selected_id.set(c_sw.id.clone());
                                                        fetch_for_city.run((c_sw.clone(), use_f));
                                                    }),
                                                ),
                                                GlassMenuItem::action(
                                                    "刷新天气数据",
                                                    IconName::REFRESH_CW,
                                                    Callback::new(move |_| {
                                                        selected_id.set(c_rf.id.clone());
                                                        fetch_for_city.run((c_rf.clone(), use_f));
                                                    }),
                                                ),
                                            ];
                                            if can_del {
                                                let rid = id_del_ctx.clone();
                                                items.push(GlassMenuItem::Separator);
                                                items.push(GlassMenuItem::danger(
                                                    "移除城市",
                                                    IconName::TRASH,
                                                    Callback::new(move |_| remove_city.run(rid.clone())),
                                                ));
                                            }
                                            ctx_menu.show(ev, items);
                                        }
                                    >
                                        <div style="min-width:0;flex:1;">
                                            <div style="font-size:13.5px;font-weight:600;">{city.name}</div>
                                            <div style="font-size:11px;color:var(--ink-3);">{city.region}</div>
                                        </div>
                                        {can_del.then(|| view! {
                                            <IconButton
                                                icon=IconName::TRASH
                                                label="移除城市"
                                                on_click=Callback::new(move |_| remove_city.run(id_del.clone()))
                                            />
                                        })}
                                    </div>
                                }
                            }).collect_view()
                        }}
                    </div>
                </NavGroup>
            </NavColumn>

            <Main>
                <div class="c-topveil"></div>
                <ScrollArea>
                    <Stack>
                        {move || {
                            if loading.get() && detail.get().is_none() {
                                return view! {
                                    <Card><div style="padding:40px;text-align:center;color:var(--ink-3);">"正在获取实时气象数据…"</div></Card>
                                }.into_any();
                            }
                            let Some(d) = detail.get() else {
                                return view! {
                                    <Card><Empty icon=IconName::CLOUD title="暂无天气数据" desc="请检查网络连接或点击右上角刷新。" /></Card>
                                }.into_any();
                            };

                            let st = state.get();
                            let cur_id = selected_id.get();
                            let city_name = st.cities.iter().find(|c| c.id == cur_id).map(|c| c.name.clone()).unwrap_or_else(|| "当前位置".to_string());
                            let unit_sym = if st.use_fahrenheit { "°F" } else { "°C" };
                            let mode: &'static str = match view_mode.get().as_str() {
                                "precipitation" => "precipitation",
                                "wind" => "wind",
                                _ => "conditions",
                            };

                            let min_all = d.daily.iter().map(|x| x.low).min().unwrap_or(0);
                            let max_all = d.daily.iter().map(|x| x.high).max().unwrap_or(30).max(min_all + 1);
                            let span_all = (max_all - min_all) as f64;

                            let summary_copy = format!("{} {} {}°（最高 {}° / 最低 {}° · 湿度 {}%）", city_name, weather_code_text(d.code), d.temp, d.high, d.low, d.humidity);
                            let cur_use_f = st.use_fahrenheit;
                            view! {
                                <div
                                    class="dc-weather-hero"
                                    on:contextmenu=move |ev| {
                                        let cp = summary_copy.clone();
                                        ctx_menu.show(
                                            ev,
                                            vec![
                                                GlassMenuItem::action(
                                                    "刷新当前天气",
                                                    IconName::REFRESH_CW,
                                                    Callback::new(move |_| {
                                                        let st_now = state.get_untracked();
                                                        let cid = selected_id.get_untracked();
                                                        if let Some(c) = st_now.cities.iter().find(|c| c.id == cid).cloned() {
                                                            fetch_for_city.run((c, st_now.use_fahrenheit));
                                                        }
                                                    }),
                                                ),
                                                GlassMenuItem::action(
                                                    if cur_use_f { "切换为摄氏度 (°C)" } else { "切换为华氏度 (°F)" },
                                                    IconName::SLIDERS,
                                                    Callback::new(move |_| set_unit.run(if cur_use_f { "C".to_string() } else { "F".to_string() })),
                                                ),
                                                GlassMenuItem::Separator,
                                                GlassMenuItem::action(
                                                    "复制今日天气摘要",
                                                    IconName::INFO,
                                                    Callback::new(move |_| {
                                                        copy_to_clipboard(&cp);
                                                        toast_with("已复制天气摘要", Tone::Success, None);
                                                    }),
                                                ),
                                            ],
                                        );
                                    }
                                >
                                    <div style="font-size:20px;font-weight:600;letter-spacing:-0.01em;">{city_name}</div>
                                    <div class="dc-weather-hero-temp">{format!("{}°", d.temp)}</div>
                                    <div style="font-size:16px;font-weight:500;color:rgba(255,255,255,0.88);">
                                        {weather_code_text(d.code)}
                                    </div>
                                    <div style="font-size:13.5px;font-weight:500;color:rgba(255,255,255,0.78);margin-top:2px;">
                                        {format!("最高 {}°  最低 {}°  ·  体感 {}{}", d.high, d.low, d.feels_like, unit_sym)}
                                    </div>
                                </div>

                                <div class="dc-weather-bento">
                                    <div class="dc-weather-tiles">
                                        <Card>
                                            <div class="dc-native-card-pad">
                                                <div class="dc-w-tile-k">"体感温度"</div>
                                                <div class="dc-w-tile-v">{format!("{}°", d.feels_like)}</div>
                                                <div class="dc-w-tile-s">{if d.feels_like > d.temp { "湿度使体感偏暖" } else if d.feels_like < d.temp { "风寒使体感偏凉" } else { "与实际温度接近" }}</div>
                                            </div>
                                        </Card>
                                        <Card>
                                            <div class="dc-native-card-pad">
                                                <div class="dc-w-tile-k">"紫外线指数"</div>
                                                <div class="dc-w-tile-v">{format!("{:.0}", d.uv_max)}</div>
                                                <div class="dc-w-tile-s">{format!("{}强度", uv_level(d.uv_max))}</div>
                                            </div>
                                        </Card>
                                        <Card>
                                            <div class="dc-native-card-pad">
                                                <div class="dc-w-tile-k">"风速"</div>
                                                <div class="dc-w-tile-v">{format!("{} km/h", d.wind_speed)}</div>
                                                <div class="dc-w-tile-s">{wind_direction_label(d.wind_dir)}</div>
                                            </div>
                                        </Card>
                                        <Card>
                                            <div class="dc-native-card-pad">
                                                <div class="dc-w-tile-k">"湿度"</div>
                                                <div class="dc-w-tile-v">{format!("{}%", d.humidity)}</div>
                                                <div class="dc-w-tile-s">{format!("当前降水 {:.1} mm", d.precip_now)}</div>
                                            </div>
                                        </Card>
                                        <Card>
                                            <div class="dc-native-card-pad">
                                                <div class="dc-w-tile-k">"日出与日落"</div>
                                                <div class="dc-w-tile-v" style="font-size:18px;">{d.sunrise.clone()}</div>
                                                <div class="dc-w-tile-s">{format!("日落 {}", d.sunset)}</div>
                                            </div>
                                        </Card>
                                        <Card>
                                            <div class="dc-native-card-pad">
                                                <div class="dc-w-tile-k">"气压"</div>
                                                <div class="dc-w-tile-v" style="font-size:18px;">
                                                    {d.pressure.map(|p| format!("{p} hPa")).unwrap_or_else(|| "--".to_string())}
                                                </div>
                                                <div class="dc-w-tile-s">
                                                    {d.visibility_km.map(|v| format!("能见度 {v:.0} km")).unwrap_or_else(|| "能见度 --".to_string())}
                                                </div>
                                            </div>
                                        </Card>
                                        {d.aqi.map(|aqi| {
                                            let (lbl, variant, tint) = aqi_label(aqi);
                                            let pm = d.pm25.map(|v| format!("PM2.5: {v:.1} µg/m³")).unwrap_or_default();
                                            view! {
                                                <div style="grid-column: span 2;">
                                                    <Card>
                                                        <div class="dc-native-card-pad">
                                                            <div style="display:flex;align-items:center;justify-content:space-between;">
                                                                <div class="dc-w-tile-k">"空气质量 (AQI)"</div>
                                                                <span style=tint><Badge label=lbl variant=variant /></span>
                                                            </div>
                                                            <div class="dc-w-tile-v">{aqi.to_string()}</div>
                                                            <div class="dc-w-tile-s">{pm}</div>
                                                        </div>
                                                    </Card>
                                                </div>
                                            }
                                        })}
                                    </div>

                                    <div style="display:flex;flex-direction:column;gap:12px;">
                                        <Card>
                                            <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:8px;">
                                                <div class="dc-w-tile-k">
                                                    {match mode {
                                                        "precipitation" => "逐小时降水概率",
                                                        "wind" => "逐小时风速 (km/h)",
                                                        _ => "逐小时预报",
                                                    }}
                                                </div>
                                                <div class="dc-weather-hourly">
                                                    {d.hourly.iter().map(|h| {
                                                        let val_str = match mode {
                                                            "precipitation" => format!("{}%", h.precip_prob),
                                                            "wind" => format!("{}", h.wind),
                                                            _ => format!("{}°", h.temp),
                                                        };
                                                        let sub_str = match mode {
                                                            "precipitation" => if h.precip_prob > 0 { "降水" } else { "晴" },
                                                            "wind" => "km/h",
                                                            _ => weather_code_text(h.code),
                                                        };
                                                        view! {
                                                            <div class="dc-weather-hour-item">
                                                                <span style="font-size:11.5px;color:var(--ink-2);">{h.label.clone()}</span>
                                                                <span style="font-size:11px;color:var(--ink-3);">{sub_str}</span>
                                                                <span style="font-size:15px;font-weight:600;">{val_str}</span>
                                                            </div>
                                                        }
                                                    }).collect_view()}
                                                </div>
                                            </div>
                                        </Card>

                                        <Card>
                                            <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:6px;">
                                                <div class="dc-w-tile-k">
                                                    {match mode {
                                                        "precipitation" => "10 日降水预报",
                                                        "wind" => "10 日风速预报",
                                                        _ => "10 日预报",
                                                    }}
                                                </div>
                                                {d.daily.iter().map(|day| {
                                                    let left_pct = (((day.low - min_all) as f64) / span_all * 100.0).clamp(0.0, 95.0);
                                                    let width_pct = (((day.high - day.low) as f64) / span_all * 100.0).clamp(8.0, 100.0 - left_pct);
                                                    let right_metric = match mode {
                                                        "precipitation" => format!("{}% · {:.1}mm", day.precip_prob, day.precip_sum),
                                                        "wind" => format!("最大 {} km/h", day.wind_max),
                                                        _ => String::new(),
                                                    };
                                                    view! {
                                                        <div class="dc-weather-day-row">
                                                            <span style="width:44px;font-size:13px;font-weight:600;">{day.label.clone()}</span>
                                                            <span style="width:68px;font-size:12px;color:var(--ink-2);">{weather_code_text(day.code)}</span>
                                                            {if mode == "conditions" {
                                                                view! {
                                                                    <span style="width:34px;text-align:right;font-size:12.5px;color:var(--ink-3);">{format!("{}°", day.low)}</span>
                                                                    <div class="dc-weather-bar-track">
                                                                        <div
                                                                            class="dc-weather-bar-fill"
                                                                            style=format!("left:{left_pct:.1}%;width:{width_pct:.1}%;")
                                                                        />
                                                                    </div>
                                                                    <span style="width:34px;font-size:12.5px;font-weight:600;">{format!("{}°", day.high)}</span>
                                                                }.into_any()
                                                            } else {
                                                                view! {
                                                                    <div style="flex:1;text-align:right;font-size:13px;font-weight:500;">{right_metric}</div>
                                                                }.into_any()
                                                            }}
                                                        </div>
                                                    }
                                                }).collect_view()}
                                            </div>
                                        </Card>
                                    </div>
                                </div>
                            }.into_any()
                        }}
                    </Stack>
                </ScrollArea>
            </Main>
        </AppShell>
        </div>
    }
}
