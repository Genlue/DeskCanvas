use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::f64::consts::PI;

use crate::ipc::{close_window, ipc_call, minimize_window, toggle_maximize_window, SettingsSnapshot};
use crate::set_shell_theme;
use crate::ui_helpers::copy_to_clipboard;

#[derive(Clone, Debug, Default, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "camelCase")]
struct MapPlaceDto {
    #[serde(default)]
    id: String,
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

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MapGuideDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    name: String,
    #[serde(default)]
    color: String,
    #[serde(default)]
    places: Vec<MapPlaceDto>,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MapLastViewDto {
    #[serde(default = "default_lat")]
    lat: f64,
    #[serde(default = "default_lon")]
    lon: f64,
    #[serde(default = "default_zoom")]
    zoom: i32,
    #[serde(default = "default_mode")]
    mode: String,
    #[serde(default)]
    region_title: String,
}

fn default_lat() -> f64 {
    39.9042
}
fn default_lon() -> f64 {
    116.4074
}
fn default_zoom() -> i32 {
    12
}
fn default_mode() -> String {
    "explore".to_string()
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MapsStateDto {
    #[serde(default)]
    last_view: MapLastViewDto,
    #[serde(default)]
    favorites: Vec<MapPlaceDto>,
    #[serde(default)]
    guides: Vec<MapGuideDto>,
    #[serde(default)]
    recents: Vec<MapPlaceDto>,
    #[serde(default)]
    pins: Vec<MapPlaceDto>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MapsSearchResponse {
    #[serde(default)]
    results: Vec<MapPlaceDto>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MapsReverseResponse {
    #[serde(default)]
    name: String,
    #[serde(default)]
    subtitle: String,
    #[serde(default)]
    region_title: String,
}

#[derive(Clone, Debug, PartialEq)]
struct MapTileItem {
    key: String,
    url: String,
    tx: i64,
    ty: i64,
    is_overlay: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MapRouteStepDto {
    #[serde(default)]
    instruction: String,
    #[serde(default)]
    distance_meters: f64,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MapsRouteResponse {
    #[serde(default)]
    ok: bool,
    #[serde(default)]
    distance_meters: f64,
    #[serde(default)]
    duration_seconds: f64,
    #[serde(default)]
    points: Vec<[f64; 2]>,
    #[serde(default)]
    steps: Vec<MapRouteStepDto>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MapsWeatherResponse {
    #[serde(default)]
    ok: bool,
    #[serde(default)]
    temp: f64,
    #[serde(default)]
    code: i32,
}

// ── WGS-84 ↔ GCJ-02 Coordinate Conversion (for AutoNavi China tiles) ──────────

fn is_gcj02_mode(mode: &str) -> bool {
    !matches!(mode, "minimal")
}

fn out_of_china(lat: f64, lon: f64) -> bool {
    !(72.004..=137.8347).contains(&lon) || !(0.8293..=55.8271).contains(&lat)
}

fn transform_lat(x: f64, y: f64) -> f64 {
    let mut ret = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * x.abs().sqrt();
    ret += (20.0 * (6.0 * x * PI).sin() + 20.0 * (2.0 * x * PI).sin()) * 2.0 / 3.0;
    ret += (20.0 * (y * PI).sin() + 40.0 * (y / 3.0 * PI).sin()) * 2.0 / 3.0;
    ret += (160.0 * (y / 12.0 * PI).sin() + 320.0 * (y * PI / 30.0).sin()) * 2.0 / 3.0;
    ret
}

fn transform_lon(x: f64, y: f64) -> f64 {
    let mut ret = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * x.abs().sqrt();
    ret += (20.0 * (6.0 * x * PI).sin() + 20.0 * (2.0 * x * PI).sin()) * 2.0 / 3.0;
    ret += (20.0 * (x * PI).sin() + 40.0 * (x / 3.0 * PI).sin()) * 2.0 / 3.0;
    ret += (150.0 * (x / 12.0 * PI).sin() + 300.0 * (x / 30.0 * PI).sin()) * 2.0 / 3.0;
    ret
}

fn gcj_delta(lat: f64, lon: f64) -> (f64, f64) {
    const A: f64 = 6378245.0;
    const EE: f64 = 0.00669342162296594323;
    let dlat = transform_lat(lon - 105.0, lat - 35.0);
    let dlon = transform_lon(lon - 105.0, lat - 35.0);
    let rad_lat = lat / 180.0 * PI;
    let mut magic = rad_lat.sin();
    magic = 1.0 - EE * magic * magic;
    let sqrt_magic = magic.sqrt();
    let dlat = (dlat * 180.0) / ((A * (1.0 - EE)) / (magic * sqrt_magic) * PI);
    let dlon = (dlon * 180.0) / (A / sqrt_magic * rad_lat.cos() * PI);
    (dlat, dlon)
}

fn wgs84_to_gcj02(lat: f64, lon: f64) -> (f64, f64) {
    if out_of_china(lat, lon) {
        return (lat, lon);
    }
    let (dlat, dlon) = gcj_delta(lat, lon);
    (lat + dlat, lon + dlon)
}

fn gcj02_to_wgs84(lat: f64, lon: f64) -> (f64, f64) {
    if out_of_china(lat, lon) {
        return (lat, lon);
    }
    let (dlat, dlon) = gcj_delta(lat, lon);
    (lat - dlat, lon - dlon)
}

fn wgs_to_mode_lat_lon(lat: f64, lon: f64, mode: &str) -> (f64, f64) {
    if is_gcj02_mode(mode) {
        wgs84_to_gcj02(lat, lon)
    } else {
        (lat, lon)
    }
}

fn mode_to_wgs_lat_lon(lat: f64, lon: f64, mode: &str) -> (f64, f64) {
    if is_gcj02_mode(mode) {
        gcj02_to_wgs84(lat, lon)
    } else {
        (lat, lon)
    }
}

fn lat_lon_to_world_px(lat: f64, lon: f64, zoom: i32) -> (f64, f64) {
    let clamped_lat = lat.clamp(-85.05112878, 85.05112878);
    let n = 2.0_f64.powi(zoom) * 256.0;
    let x = (lon + 180.0) / 360.0 * n;
    let lat_rad = clamped_lat * PI / 180.0;
    let y = (1.0 - (lat_rad.tan() + 1.0 / lat_rad.cos()).ln() / PI) / 2.0 * n;
    (x, y)
}

fn world_px_to_lat_lon(wx: f64, wy: f64, zoom: i32) -> (f64, f64) {
    let n = 2.0_f64.powi(zoom) * 256.0;
    let mut lon = wx / n * 360.0 - 180.0;
    while lon > 180.0 {
        lon -= 360.0;
    }
    while lon < -180.0 {
        lon += 360.0;
    }
    let merc_y = PI * (1.0 - 2.0 * wy / n);
    let lat = merc_y.sinh().atan() * 180.0 / PI;
    (lat.clamp(-85.05112878, 85.05112878), lon)
}

fn tile_url(mode: &str, dark: bool, z: i32, x: i64, y: i64) -> (String, Option<String>) {
    let sub = ((x.abs() + y.abs()) % 4) + 1;
    match mode {
        "satellite" => {
            let base = format!(
                "https://webst0{sub}.is.autonavi.com/appmaptile?style=6&x={x}&y={y}&z={z}"
            );
            let labels = format!(
                "https://webst0{sub}.is.autonavi.com/appmaptile?style=8&x={x}&y={y}&z={z}"
            );
            (base, Some(labels))
        }
        "driving" => {
            // AutoNavi road tiles: the OSM tile server is unreachable on many networks in
            // mainland China, which left the driving mode with a blank map. Driving shares
            // the GCJ-02 projection with explore/satellite (see is_gcj02_mode).
            let base = format!(
                "https://webrd0{sub}.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}"
            );
            (base, None)
        }
        "minimal" => {
            let base = if dark {
                format!("https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Base/MapServer/tile/{z}/{y}/{x}")
            } else {
                format!("https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Light_Gray_Base/MapServer/tile/{z}/{y}/{x}")
            };
            (base, None)
        }
        _ => {
            let base = format!(
                "https://webrd0{sub}.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}"
            );
            (base, None)
        }
    }
}

fn compute_scale_bar(lat: f64, zoom: i32) -> (String, f64) {
    let meters_per_px = 156543.03392 * (lat * PI / 180.0).cos().abs().max(0.05) / 2.0_f64.powi(zoom);
    let target_m = meters_per_px * 96.0;
    let steps = [
        20.0, 50.0, 100.0, 200.0, 500.0, 1000.0, 2000.0, 5000.0, 10000.0, 20000.0, 50000.0,
        100000.0, 200000.0, 500000.0, 1000000.0,
    ];
    let mut chosen = steps[steps.len() - 1];
    for s in steps {
        if s >= target_m * 0.65 {
            chosen = s;
            break;
        }
    }
    let width_px = (chosen / meters_per_px).clamp(48.0, 148.0);
    let label = if chosen >= 1000.0 {
        format!("{} 公里", (chosen / 1000.0).round() as i64)
    } else {
        format!("{} 米", chosen.round() as i64)
    };
    (label, width_px)
}

fn format_distance(meters: f64) -> String {
    if meters >= 1000.0 {
        format!("{:.1} 公里", meters / 1000.0)
    } else {
        format!("{} 米", meters.round() as i64)
    }
}

fn format_duration(seconds: f64) -> String {
    let mins = (seconds / 60.0).round().max(1.0) as i64;
    if mins >= 60 {
        let h = mins / 60;
        let m = mins % 60;
        if m == 0 {
            format!("{h} 小时")
        } else {
            format!("{h} 小时 {m} 分钟")
        }
    } else {
        format!("{mins} 分钟")
    }
}

fn weather_glyph(code: i32) -> &'static str {
    match code {
        0 => "☀️",
        1 | 2 => "⛅",
        3 => "☁️",
        45 | 48 => "🌫️",
        51..=67 | 80..=82 => "🌧️",
        71..=77 | 85 | 86 => "❄️",
        95..=99 => "⛈️",
        _ => "🌤️",
    }
}

fn category_color(cat: &str) -> &'static str {
    match cat {
        "food" => "#FF9500",
        "coffee" => "#A2845E",
        "park" => "#34C759",
        "transit" => "#007AFF",
        "landmark" => "#AF52DE",
        "shop" => "#FF2D55",
        _ => "#FF3B30",
    }
}

fn category_glyph(cat: &str) -> &'static str {
    match cat {
        "food" => "餐",
        "coffee" => "咖",
        "park" => "园",
        "transit" => "交",
        "landmark" => "景",
        "shop" => "购",
        _ => "标",
    }
}

fn read_viewport_size() -> (f64, f64) {
    if let Some(win) = web_sys::window() {
        let w = win
            .inner_width()
            .ok()
            .and_then(|v| v.as_f64())
            .unwrap_or(1120.0);
        let h = win
            .inner_height()
            .ok()
            .and_then(|v| v.as_f64())
            .unwrap_or(740.0);
        (w.max(600.0), h.max(460.0))
    } else {
        (1120.0, 740.0)
    }
}

#[component]
pub fn MapsPage() -> impl IntoView {
    let theme = use_context::<Theme>();

    let center_lat = RwSignal::new(39.9042_f64);
    let center_lon = RwSignal::new(116.4074_f64);
    let zoom = RwSignal::new(12_i32);
    let map_mode = RwSignal::new("explore".to_string());
    let region_title = RwSignal::new("北京市 — 东城区".to_string());
    let default_region_info = RwSignal::new(Option::<(String, f64, f64)>::None);
    let viewport = RwSignal::new(read_viewport_size());

    let sidebar_open = RwSignal::new(true);
    let mode_popover_open = RwSignal::new(false);
    let directions_open = RwSignal::new(false);

    let favorites = RwSignal::new(Vec::<MapPlaceDto>::new());
    let guides = RwSignal::new(Vec::<MapGuideDto>::new());
    let recents = RwSignal::new(Vec::<MapPlaceDto>::new());
    let pins = RwSignal::new(Vec::<MapPlaceDto>::new());

    let search_query = RwSignal::new(String::new());
    let search_results = RwSignal::new(Vec::<MapPlaceDto>::new());
    let searching = RwSignal::new(false);
    let search_attempted = RwSignal::new(false);
    let selected_place = RwSignal::new(None::<MapPlaceDto>);

    let route_mode = RwSignal::new("driving".to_string());
    let origin_text = RwSignal::new("当前位置（地图中心）".to_string());
    let dest_text = RwSignal::new(String::new());
    let origin_coord = RwSignal::new(None::<(f64, f64)>);
    let dest_coord = RwSignal::new(None::<(f64, f64)>);
    let active_route = RwSignal::new(None::<MapsRouteResponse>);
    let routing = RwSignal::new(false);

    let weather_temp = RwSignal::new(None::<i32>);
    let weather_code = RwSignal::new(0_i32);

    let dragging = RwSignal::new(false);
    let drag_moved = RwSignal::new(false);
    let drag_start = RwSignal::new((0.0_f64, 0.0_f64));
    let drag_origin_world = RwSignal::new((0.0_f64, 0.0_f64));
    let drag_offset = RwSignal::new((0.0_f64, 0.0_f64));
    let last_wheel_ms = RwSignal::new(0.0_f64);

    let persist_state = Callback::new(move |_: ()| {
        let state = MapsStateDto {
            last_view: MapLastViewDto {
                lat: center_lat.get_untracked(),
                lon: center_lon.get_untracked(),
                zoom: zoom.get_untracked(),
                mode: map_mode.get_untracked(),
                region_title: region_title.get_untracked(),
            },
            favorites: favorites.get_untracked(),
            guides: guides.get_untracked(),
            recents: recents.get_untracked(),
            pins: pins.get_untracked(),
        };
        spawn_local(async move {
            let _ = ipc_call::<Value>("maps.savestate", json!({ "state": state })).await;
        });
    });

    let refresh_weather = Callback::new(move |(lat, lon): (f64, f64)| {
        spawn_local(async move {
            if let Ok(res) = ipc_call::<MapsWeatherResponse>(
                "maps.weather",
                json!({ "lat": lat, "lon": lon }),
            )
            .await
            {
                if res.ok {
                    weather_temp.set(Some(res.temp.round() as i32));
                    weather_code.set(res.code);
                }
            }
        });
    });

    let refresh_region_title = Callback::new(move |(lat, lon): (f64, f64)| {
        spawn_local(async move {
            if let Ok(res) = ipc_call::<MapsReverseResponse>(
                "maps.reverse",
                json!({ "lat": lat, "lon": lon }),
            )
            .await
            {
                if !res.region_title.is_empty() {
                    region_title.set(res.region_title);
                }
            }
        });
    });

    spawn_local(async move {
        if let Ok(s) = ipc_call::<SettingsSnapshot>("settings.get", json!({})).await {
            let def_name = s.region.default_region_name.trim().to_string();
            if !def_name.is_empty() {
                if let Ok(sr) = ipc_call::<MapsSearchResponse>("maps.search", json!({ "query": def_name })).await {
                    if let Some(hit) = sr.results.into_iter().next() {
                        default_region_info.set(Some((def_name, hit.lat, hit.lon)));
                    }
                }
            }
        }
        if let Ok(st) = ipc_call::<MapsStateDto>("maps.getstate", json!({})).await {
            center_lat.set(st.last_view.lat);
            center_lon.set(st.last_view.lon);
            zoom.set(st.last_view.zoom.clamp(3, 18));
            if !st.last_view.mode.is_empty() {
                map_mode.set(st.last_view.mode);
            }
            if !st.last_view.region_title.is_empty() {
                region_title.set(st.last_view.region_title);
            }
            favorites.set(st.favorites);
            guides.set(st.guides);
            recents.set(st.recents);
            pins.set(st.pins);
            refresh_weather.run((st.last_view.lat, st.last_view.lon));
        }
    });

    {
        use wasm_bindgen::closure::Closure;
        use wasm_bindgen::JsCast;
        if let Some(win) = web_sys::window() {
            let cb = Closure::<dyn FnMut()>::new(move || {
                viewport.set(read_viewport_size());
            });
            let _ = win.add_event_listener_with_callback("resize", cb.as_ref().unchecked_ref());
            cb.forget();
        }
    }

    let focus_place = Callback::new(move |place: MapPlaceDto| {
        center_lat.set(place.lat);
        center_lon.set(place.lon);
        if zoom.get_untracked() < 14 {
            zoom.set(14);
        }
        selected_place.set(Some(place.clone()));
        recents.update(|list| {
            list.retain(|p| p.name != place.name);
            list.insert(0, place.clone());
            if list.len() > 10 {
                list.truncate(10);
            }
        });
        refresh_region_title.run((place.lat, place.lon));
        refresh_weather.run((place.lat, place.lon));
        persist_state.run(());
    });

    let do_search = Callback::new(move |_: ()| {
        let q = search_query.get_untracked().trim().to_string();
        if q.is_empty() {
            search_results.set(Vec::new());
            search_attempted.set(false);
            return;
        }
        searching.set(true);
        search_attempted.set(true);
        spawn_local(async move {
            let res = ipc_call::<MapsSearchResponse>("maps.search", json!({ "query": q })).await;
            searching.set(false);
            match res {
                Ok(data) => {
                    if let Some(first) = data.results.first().cloned() {
                        center_lat.set(first.lat);
                        center_lon.set(first.lon);
                        if zoom.get_untracked() < 13 {
                            zoom.set(13);
                        }
                        refresh_region_title.run((first.lat, first.lon));
                        refresh_weather.run((first.lat, first.lon));
                    }
                    search_results.set(data.results);
                }
                Err(_) => {
                    toast_with("搜索失败，请检查网络连接", Tone::Danger, None);
                }
            }
        });
    });

    let compute_route = Callback::new(move |_: ()| {
        let mode = route_mode.get_untracked();
        let o_coord_opt = origin_coord.get_untracked();
        let o_query = origin_text.get_untracked().trim().to_string();
        let center_fallback = (center_lat.get_untracked(), center_lon.get_untracked());
        let d_coord = dest_coord.get_untracked();
        let d_query = dest_text.get_untracked().trim().to_string();

        routing.set(true);
        spawn_local(async move {
            let origin = if let Some(oc) = o_coord_opt {
                Some(oc)
            } else if o_query.is_empty() || o_query == "当前位置（地图中心）" {
                Some(center_fallback)
            } else {
                ipc_call::<MapsSearchResponse>("maps.search", json!({ "query": o_query }))
                    .await
                    .ok()
                    .and_then(|r| r.results.into_iter().next())
                    .map(|p| (p.lat, p.lon))
            };

            let Some(o_coord) = origin else {
                routing.set(false);
                toast_with("请输入有效的起点位置", Tone::Danger, None);
                return;
            };
            origin_coord.set(Some(o_coord));

            let target = if let Some(dc) = d_coord {
                Some(dc)
            } else if !d_query.is_empty() {
                ipc_call::<MapsSearchResponse>("maps.search", json!({ "query": d_query }))
                    .await
                    .ok()
                    .and_then(|r| r.results.into_iter().next())
                    .map(|p| (p.lat, p.lon))
            } else {
                None
            };

            let Some((t_lat, t_lon)) = target else {
                routing.set(false);
                toast_with("请输入有效的目的地", Tone::Danger, None);
                return;
            };

            dest_coord.set(Some((t_lat, t_lon)));
            let res = ipc_call::<MapsRouteResponse>(
                "maps.route",
                json!({
                    "fromLat": o_coord.0,
                    "fromLon": o_coord.1,
                    "toLat": t_lat,
                    "toLon": t_lon,
                    "mode": mode,
                }),
            )
            .await;
            routing.set(false);

            match res {
                Ok(r) if r.ok || !r.points.is_empty() => {
                    let mid_lat = (o_coord.0 + t_lat) / 2.0;
                    let mid_lon = (o_coord.1 + t_lon) / 2.0;
                    center_lat.set(mid_lat);
                    center_lon.set(mid_lon);
                    let dist = r.distance_meters;
                    let fit_zoom = if dist > 500_000.0 {
                        5
                    } else if dist > 150_000.0 {
                        7
                    } else if dist > 40_000.0 {
                        9
                    } else if dist > 12_000.0 {
                        11
                    } else if dist > 3_500.0 {
                        13
                    } else {
                        14
                    };
                    zoom.set(fit_zoom);
                    active_route.set(Some(r));
                }
                _ => {
                    toast_with("路线规划失败，请稍后重试", Tone::Danger, None);
                }
            }
        });
    });

    let drop_pin_at = Callback::new(move |(lat, lon): (f64, f64)| {
        let id = format!("pin-{}", js_sys::Date::now() as u64);
        let placeholder = MapPlaceDto {
            id: id.clone(),
            name: "已放置大头针".to_string(),
            subtitle: format!("{lat:.5}, {lon:.5}"),
            category: "pin".to_string(),
            lat,
            lon,
        };
        selected_place.set(Some(placeholder.clone()));
        pins.update(|list| {
            list.push(placeholder);
            if list.len() > 20 {
                list.remove(0);
            }
        });
        persist_state.run(());

        spawn_local(async move {
            if let Ok(rev) = ipc_call::<MapsReverseResponse>(
                "maps.reverse",
                json!({ "lat": lat, "lon": lon }),
            )
            .await
            {
                let updated = MapPlaceDto {
                    id: id.clone(),
                    name: if rev.name.is_empty() {
                        "已放置大头针".to_string()
                    } else {
                        rev.name
                    },
                    subtitle: rev.subtitle,
                    category: "pin".to_string(),
                    lat,
                    lon,
                };
                if !rev.region_title.is_empty() {
                    region_title.set(rev.region_title);
                }
                pins.update(|list| {
                    if let Some(p) = list.iter_mut().find(|x| x.id == id) {
                        *p = updated.clone();
                    }
                });
                selected_place.set(Some(updated));
                persist_state.run(());
            }
        });
    });

    let toggle_favorite = Callback::new(move |place: MapPlaceDto| {
        let mut added = false;
        favorites.update(|list| {
            if let Some(idx) = list
                .iter()
                .position(|p| (p.lat - place.lat).abs() < 1e-4 && (p.lon - place.lon).abs() < 1e-4)
            {
                list.remove(idx);
            } else {
                list.push(place.clone());
                added = true;
            }
        });
        persist_state.run(());
        toast_with(
            if added { "已添加到个人收藏" } else { "已从个人收藏移除" },
            Tone::Success,
            None,
        );
    });

    let on_close = Callback::new(|_| spawn_local(close_window()));
    let on_min = Callback::new(|_| spawn_local(minimize_window()));
    let on_zoom_win = Callback::new(|_| spawn_local(toggle_maximize_window()));

    let is_dark = Signal::derive(move || {
        theme
            .map(|t| match t.mode.get() {
                ThemeMode::Dark => true,
                ThemeMode::Light => false,
                ThemeMode::System => crate::dc_prefers_dark(),
            })
            .unwrap_or_else(crate::dc_prefers_dark)
    });

    let commit_drag_offset = Callback::new(move |_: ()| {
        let (dx, dy) = drag_offset.get_untracked();
        if dx.abs() < 0.1 && dy.abs() < 0.1 {
            return;
        }
        let (owx, owy) = drag_origin_world.get_untracked();
        let z = zoom.get_untracked();
        let mode = map_mode.get_untracked();
        let (dlat, dlon) = world_px_to_lat_lon(owx - dx, owy - dy, z);
        let (nlat, nlon) = mode_to_wgs_lat_lon(dlat, dlon, &mode);
        drag_offset.set((0.0, 0.0));
        center_lat.set(nlat);
        center_lon.set(nlon);
    });

    let tile_items = Memo::new(move |_| {
        let lat = center_lat.get();
        let lon = center_lon.get();
        let z = zoom.get();
        let mode = map_mode.get();
        let dark = is_dark.get();
        let (vw, vh) = viewport.get();
        let (mlat, mlon) = wgs_to_mode_lat_lon(lat, lon, &mode);
        let (cwx, cwy) = lat_lon_to_world_px(mlat, mlon, z);
        let max_tile = 1_i64 << z;

        let left_wx = cwx - vw / 2.0;
        let top_wy = cwy - vh / 2.0;
        let min_tx = (left_wx / 256.0).floor() as i64 - 1;
        let max_tx = ((cwx + vw / 2.0) / 256.0).floor() as i64 + 1;
        let min_ty = ((top_wy / 256.0).floor() as i64 - 1).max(0);
        let max_ty = (((cwy + vh / 2.0) / 256.0).floor() as i64 + 1).min(max_tile - 1);

        let mut list = Vec::with_capacity(((max_tx - min_tx + 1) * (max_ty - min_ty + 1)) as usize * 2);
        for ty in min_ty..=max_ty {
            for tx in min_tx..=max_tx {
                let wrapped_tx = ((tx % max_tile) + max_tile) % max_tile;
                let (base_url, overlay_url) = tile_url(&mode, dark, z, wrapped_tx, ty);
                list.push(MapTileItem {
                    key: format!("b:{mode}:{dark}:{z}:{tx}:{ty}"),
                    url: base_url,
                    tx,
                    ty,
                    is_overlay: false,
                });
                if let Some(ov) = overlay_url {
                    list.push(MapTileItem {
                        key: format!("o:{mode}:{dark}:{z}:{tx}:{ty}"),
                        url: ov,
                        tx,
                        ty,
                        is_overlay: true,
                    });
                }
            }
        }
        list
    });

    view! {
        <div class=move || {
            let mode = map_mode.get();
            let dark_cls = if is_dark.get() || mode == "satellite" { " is-dark-map" } else { "" };
            format!("dc-maps-root mode-{mode}{dark_cls}")
        }>
            <div
                class=move || if dragging.get() { "dc-maps-canvas is-dragging" } else { "dc-maps-canvas" }
                on:mousedown=move |ev: web_sys::MouseEvent| {
                    if ev.button() != 0 {
                        return;
                    }
                    mode_popover_open.set(false);
                    let z = zoom.get_untracked();
                    let mode = map_mode.get_untracked();
                    let (mlat, mlon) = wgs_to_mode_lat_lon(center_lat.get_untracked(), center_lon.get_untracked(), &mode);
                    let w = lat_lon_to_world_px(mlat, mlon, z);
                    drag_origin_world.set(w);
                    drag_start.set((ev.client_x() as f64, ev.client_y() as f64));
                    drag_offset.set((0.0, 0.0));
                    drag_moved.set(false);
                    dragging.set(true);
                }
                on:mousemove=move |ev: web_sys::MouseEvent| {
                    if !dragging.get_untracked() {
                        return;
                    }
                    let (sx, sy) = drag_start.get_untracked();
                    let dx = ev.client_x() as f64 - sx;
                    let dy = ev.client_y() as f64 - sy;
                    if dx.abs() > 3.0 || dy.abs() > 3.0 {
                        drag_moved.set(true);
                    }
                    // 仅更新单个 GPU 合成层偏移，零 DOM 重建；长距离拖动每 180px 无缝提交一次以流式加载边缘瓦片
                    if dx.abs() >= 180.0 || dy.abs() >= 180.0 {
                        let (owx, owy) = drag_origin_world.get_untracked();
                        let z = zoom.get_untracked();
                        let mode = map_mode.get_untracked();
                        let new_wx = owx - dx;
                        let new_wy = owy - dy;
                        let (dlat, dlon) = world_px_to_lat_lon(new_wx, new_wy, z);
                        let (nlat, nlon) = mode_to_wgs_lat_lon(dlat, dlon, &mode);
                        drag_origin_world.set((new_wx, new_wy));
                        drag_start.set((ev.client_x() as f64, ev.client_y() as f64));
                        drag_offset.set((0.0, 0.0));
                        center_lat.set(nlat);
                        center_lon.set(nlon);
                    } else {
                        drag_offset.set((dx, dy));
                    }
                }
                on:mouseup=move |ev: web_sys::MouseEvent| {
                    if !dragging.get_untracked() {
                        return;
                    }
                    dragging.set(false);
                    commit_drag_offset.run(());
                    if drag_moved.get_untracked() {
                        let lat = center_lat.get_untracked();
                        let lon = center_lon.get_untracked();
                        refresh_region_title.run((lat, lon));
                        refresh_weather.run((lat, lon));
                        persist_state.run(());
                    } else {
                        let (vw, vh) = viewport.get_untracked();
                        let z = zoom.get_untracked();
                        let mode = map_mode.get_untracked();
                        let (mlat, mlon) = wgs_to_mode_lat_lon(center_lat.get_untracked(), center_lon.get_untracked(), &mode);
                        let (cwx, cwy) = lat_lon_to_world_px(mlat, mlon, z);
                        let dx = ev.client_x() as f64 - vw / 2.0;
                        let dy = ev.client_y() as f64 - vh / 2.0;
                        let (dlat, dlon) = world_px_to_lat_lon(cwx + dx, cwy + dy, z);
                        let (plat, plon) = mode_to_wgs_lat_lon(dlat, dlon, &mode);
                        drop_pin_at.run((plat, plon));
                    }
                }
                on:mouseleave=move |_| {
                    if dragging.get_untracked() {
                        dragging.set(false);
                        commit_drag_offset.run(());
                        persist_state.run(());
                    }
                }
                on:wheel=move |ev: web_sys::WheelEvent| {
                    ev.prevent_default();
                    let dy = ev.delta_y();
                    if dy.abs() < 4.0 {
                        return;
                    }
                    // 110ms 滚轮节流 + 光标锚定缩放，避免触控板/滚轮风暴导致频繁重建瓦片
                    let now = js_sys::Date::now();
                    if now - last_wheel_ms.get_untracked() < 110.0 {
                        return;
                    }
                    last_wheel_ms.set(now);

                    let old_z = zoom.get_untracked();
                    let new_z = if dy < 0.0 { (old_z + 1).min(18) } else { (old_z - 1).max(3) };
                    if new_z == old_z {
                        return;
                    }

                    let (vw, vh) = viewport.get_untracked();
                    let mode = map_mode.get_untracked();
                    let (mlat, mlon) = wgs_to_mode_lat_lon(center_lat.get_untracked(), center_lon.get_untracked(), &mode);
                    let (cwx, cwy) = lat_lon_to_world_px(mlat, mlon, old_z);
                    let mx = ev.client_x() as f64 - vw / 2.0;
                    let my = ev.client_y() as f64 - vh / 2.0;
                    let (anchor_lat, anchor_lon) = world_px_to_lat_lon(cwx + mx, cwy + my, old_z);
                    let (n_ax, n_ay) = lat_lon_to_world_px(anchor_lat, anchor_lon, new_z);
                    let (dlat, dlon) = world_px_to_lat_lon(n_ax - mx, n_ay - my, new_z);
                    let (nlat, nlon) = mode_to_wgs_lat_lon(dlat, dlon, &mode);

                    zoom.set(new_z);
                    center_lat.set(nlat);
                    center_lon.set(nlon);
                }
            >
                <div
                    class="dc-maps-stage"
                    style=move || {
                        let (dx, dy) = drag_offset.get();
                        format!("transform:translate3d({dx:.1}px,{dy:.1}px,0);")
                    }
                >
                <div class="dc-maps-tiles">
                    <For
                        each=move || tile_items.get()
                        key=|tile| tile.key.clone()
                        children=move |tile| {
                            let tx = tile.tx;
                            let ty = tile.ty;
                            let cls = if tile.is_overlay { "dc-maps-tile dc-maps-tile-overlay" } else { "dc-maps-tile" };
                            view! {
                                <img
                                    class=cls
                                    src=tile.url
                                    decoding="async"
                                    style=move || {
                                        let lat = center_lat.get();
                                        let lon = center_lon.get();
                                        let z = zoom.get();
                                        let mode = map_mode.get();
                                        let (vw, vh) = viewport.get();
                                        let (mlat, mlon) = wgs_to_mode_lat_lon(lat, lon, &mode);
                                        let (cwx, cwy) = lat_lon_to_world_px(mlat, mlon, z);
                                        let px = (tx as f64) * 256.0 - (cwx - vw / 2.0);
                                        let py = (ty as f64) * 256.0 - (cwy - vh / 2.0);
                                        format!("transform:translate3d({px:.1}px,{py:.1}px,0);")
                                    }
                                    draggable="false"
                                    alt=""
                                />
                            }
                        }
                    />
                </div>

                {move || {
                    let Some(route) = active_route.get() else {
                        return view! { <span /> }.into_any();
                    };
                    if route.points.len() < 2 {
                        return view! { <span /> }.into_any();
                    }
                    let lat = center_lat.get();
                    let lon = center_lon.get();
                    let z = zoom.get();
                    let mode = map_mode.get();
                    let (vw, vh) = viewport.get();
                    let (mlat, mlon) = wgs_to_mode_lat_lon(lat, lon, &mode);
                    let (cwx, cwy) = lat_lon_to_world_px(mlat, mlon, z);
                    let left_wx = cwx - vw / 2.0;
                    let top_wy = cwy - vh / 2.0;

                    let mut pts = String::new();
                    for pair in &route.points {
                        let (plat, plon) = wgs_to_mode_lat_lon(pair[0], pair[1], &mode);
                        let (wx, wy) = lat_lon_to_world_px(plat, plon, z);
                        let sx = wx - left_wx;
                        let sy = wy - top_wy;
                        if !pts.is_empty() {
                            pts.push(' ');
                        }
                        pts.push_str(&format!("{sx:.1},{sy:.1}"));
                    }

                    let start_pt = route.points.first().copied().unwrap_or([lat, lon]);
                    let end_pt = route.points.last().copied().unwrap_or([lat, lon]);
                    let (slat, slon) = wgs_to_mode_lat_lon(start_pt[0], start_pt[1], &mode);
                    let (elat, elon) = wgs_to_mode_lat_lon(end_pt[0], end_pt[1], &mode);
                    let (swx, swy) = lat_lon_to_world_px(slat, slon, z);
                    let (ewx, ewy) = lat_lon_to_world_px(elat, elon, z);

                    view! {
                        <svg class="dc-maps-svg" viewBox=format!("0 0 {vw:.0} {vh:.0}")>
                            <polyline
                                points=pts.clone()
                                fill="none"
                                stroke="#004BB5"
                                stroke-width="9"
                                stroke-linecap="round"
                                stroke-linejoin="round"
                                stroke-opacity="0.88"
                            />
                            <polyline
                                points=pts
                                fill="none"
                                stroke="#0A84FF"
                                stroke-width="5.5"
                                stroke-linecap="round"
                                stroke-linejoin="round"
                            />
                            <circle cx=format!("{:.1}", swx - left_wx) cy=format!("{:.1}", swy - top_wy) r="7" fill="#34C759" stroke="#FFFFFF" stroke-width="2.5" />
                            <circle cx=format!("{:.1}", ewx - left_wx) cy=format!("{:.1}", ewy - top_wy) r="7" fill="#FF3B30" stroke="#FFFFFF" stroke-width="2.5" />
                        </svg>
                    }.into_any()
                }}

                <div class="dc-maps-markers">
                    {move || {
                        let lat = center_lat.get();
                        let lon = center_lon.get();
                        let z = zoom.get();
                        let mode = map_mode.get();
                        let (vw, vh) = viewport.get();
                        let (mlat, mlon) = wgs_to_mode_lat_lon(lat, lon, &mode);
                        let (cwx, cwy) = lat_lon_to_world_px(mlat, mlon, z);
                        let left_wx = cwx - vw / 2.0;
                        let top_wy = cwy - vh / 2.0;

                        let mut all = Vec::<MapPlaceDto>::new();
                        for f in favorites.get() {
                            all.push(f);
                        }
                        for p in pins.get() {
                            if !all.iter().any(|x| x.id == p.id) {
                                all.push(p);
                            }
                        }
                        if let Some(sel) = selected_place.get() {
                            if !all.iter().any(|x| (x.lat - sel.lat).abs() < 1e-5 && (x.lon - sel.lon).abs() < 1e-5) {
                                all.push(sel);
                            }
                        }

                        let sel_id = selected_place.get().map(|s| s.id);
                        all.into_iter().filter_map(|place| {
                            let (plat, plon) = wgs_to_mode_lat_lon(place.lat, place.lon, &mode);
                            let (wx, wy) = lat_lon_to_world_px(plat, plon, z);
                            let sx = wx - left_wx;
                            let sy = wy - top_wy;
                            if sx < -80.0 || sx > vw + 80.0 || sy < -80.0 || sy > vh + 80.0 {
                                return None;
                            }
                            let is_sel = sel_id.as_deref() == Some(place.id.as_str());
                            let color = category_color(&place.category);
                            let glyph = category_glyph(&place.category);
                            let p_click = place.clone();
                            let cls = if is_sel { "dc-maps-pin is-selected" } else { "dc-maps-pin" };
                            Some(view! {
                                <button
                                    type="button"
                                    class=cls
                                    style=format!("left:{sx:.1}px;top:{sy:.1}px;")
                                    on:mousedown=move |ev: web_sys::MouseEvent| ev.stop_propagation()
                                    on:click=move |ev: web_sys::MouseEvent| {
                                        ev.stop_propagation();
                                        selected_place.set(Some(p_click.clone()));
                                    }
                                >
                                    <span class="dc-maps-pin-dot" style=format!("background:{color};")>{glyph}</span>
                                    <span class="dc-maps-pin-label">{place.name}</span>
                                </button>
                            })
                        }).collect_view()
                    }}
                </div>
                </div>
            </div>

            <header class="dc-maps-toolbar" data-tauri-drag-region="">
                <div class="dc-maps-tb-left">
                    <div class="dc-maps-pill dc-maps-lights">
                        <TrafficLights on_close=on_close on_minimize=on_min on_zoom=on_zoom_win />
                    </div>
                    <button
                        type="button"
                        class=move || if sidebar_open.get() { "dc-maps-pill dc-maps-icon-btn is-active" } else { "dc-maps-pill dc-maps-icon-btn" }
                        title="显示或隐藏边栏"
                        on:click=move |_| sidebar_open.update(|v| *v = !*v)
                    >
                        <Icon name=IconName::PANEL_LEFT size=15 />
                    </button>
                </div>

                <div class="dc-maps-tb-center" data-tauri-drag-region="">
                    <button
                        type="button"
                        class="dc-maps-pill dc-maps-region-pill"
                        title="点击刷新当前区域地名"
                        on:click=move |_| refresh_region_title.run((center_lat.get_untracked(), center_lon.get_untracked()))
                    >
                        <span class="dc-maps-region-text">{move || region_title.get()}</span>
                    </button>
                </div>

                <div class="dc-maps-tb-right">
                    <div class="dc-maps-pill dc-maps-btn-group">
                        <button
                            type="button"
                            class="dc-maps-seg-btn"
                            title=move || match default_region_info.get() {
                                Some((name, _, _)) => format!("返回默认位置（{name}）"),
                                None => "返回默认位置（北京，未配置默认地区）".to_string(),
                            }
                            on:click=move |_| {
                                let (tlat, tlon, tname) = default_region_info
                                    .get_untracked()
                                    .map(|(n, la, lo)| (la, lo, n))
                                    .unwrap_or_else(|| (39.9042, 116.4074, "北京市 — 东城区".to_string()));
                                center_lat.set(tlat);
                                center_lon.set(tlon);
                                zoom.set(12);
                                region_title.set(tname);
                                refresh_weather.run((tlat, tlon));
                                persist_state.run(());
                            }
                        >
                            <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                                <polygon points="3 11 22 2 13 21 11 13 3 11"/>
                            </svg>
                        </button>
                        <span class="dc-maps-seg-div" />
                        <button
                            type="button"
                            class=move || if mode_popover_open.get() { "dc-maps-seg-btn is-active" } else { "dc-maps-seg-btn" }
                            title="切换地图模式"
                            on:click=move |_| mode_popover_open.update(|v| *v = !*v)
                        >
                            <Icon name=IconName::LAYERS size=14 />
                            <span class="dc-maps-seg-lbl">
                                {move || match map_mode.get().as_str() {
                                    "driving" => "驾车",
                                    "minimal" => "极简",
                                    "satellite" => "卫星",
                                    _ => "探索",
                                }}
                            </span>
                        </button>
                        <span class="dc-maps-seg-div" />
                        <button
                            type="button"
                            class=move || if directions_open.get() { "dc-maps-seg-btn is-active" } else { "dc-maps-seg-btn" }
                            title="路线规划"
                            on:click=move |_| {
                                sidebar_open.set(true);
                                directions_open.update(|v| *v = !*v);
                            }
                        >
                            <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                                <path d="M9 18l6-6-6-6"/>
                                <path d="M3 12h12"/>
                            </svg>
                            <span class="dc-maps-seg-lbl">"路线"</span>
                        </button>
                        <span class="dc-maps-seg-div" />
                        <button
                            type="button"
                            class="dc-maps-seg-btn"
                            title="在地图中心放置大头针"
                            on:click=move |_| drop_pin_at.run((center_lat.get_untracked(), center_lon.get_untracked()))
                        >
                            <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                                <path d="M21 10c0 7-9 13-9 13s-9-6-9-13a9 9 0 0 1 18 0z"/>
                                <circle cx="12" cy="10" r="3"/>
                            </svg>
                        </button>
                    </div>

                    <div class="dc-maps-pill dc-maps-theme-pill">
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
                    </div>
                </div>
            </header>

            {move || mode_popover_open.get().then(|| {
                let modes = [
                    ("explore", "探索", "标准道路与中文地标", "linear-gradient(135deg,#EAE7DC 0%,#CFE8B8 55%,#A5D6F7 100%)"),
                    ("driving", "驾车", "清晰路网与详细标注", "linear-gradient(135deg,#F2EFE9 0%,#FFD180 50%,#90CAF9 100%)"),
                    ("minimal", "极简", "低饱和素雅底图风格", "linear-gradient(135deg,#E6E8EC 0%,#CFD4DC 55%,#BAC2CE 100%)"),
                    ("satellite", "卫星", "高清航拍影像与路标", "linear-gradient(135deg,#1C3B2B 0%,#224959 55%,#142333 100%)"),
                ];
                view! {
                    <div class="dc-maps-mode-popover">
                        <div class="dc-maps-pop-title">"选择地图模式"</div>
                        <div class="dc-maps-mode-grid">
                            {modes.into_iter().map(|(id, title, desc, bg)| {
                                let id_s = id.to_string();
                                let id_cmp = id_s.clone();
                                view! {
                                    <button
                                        type="button"
                                        class=move || if map_mode.get() == id_cmp { "dc-maps-mode-card is-active" } else { "dc-maps-mode-card" }
                                        on:click=move |_| {
                                            map_mode.set(id_s.clone());
                                            mode_popover_open.set(false);
                                            persist_state.run(());
                                        }
                                    >
                                        <span class="dc-maps-mode-swatch" style=format!("background:{bg};") />
                                        <span class="dc-maps-mode-name">{title}</span>
                                        <span class="dc-maps-mode-desc">{desc}</span>
                                    </button>
                                }
                            }).collect_view()}
                        </div>
                    </div>
                }
            })}

            {move || {
                let (label, width_px) = compute_scale_bar(center_lat.get(), zoom.get());
                let left_px = if sidebar_open.get() { 314 } else { 18 };
                view! {
                    <div class="dc-maps-scale" style=format!("left:{left_px}px;")>
                        <div class="dc-maps-scale-text">{label}</div>
                        <div class="dc-maps-scale-bar" style=format!("width:{width_px:.0}px;") />
                    </div>
                }
            }}

            {move || sidebar_open.get().then(|| view! {
                <aside class="dc-maps-sidebar">
                    {move || if directions_open.get() {
                        view! {
                            <div class="dc-maps-dir-pane">
                                <div class="dc-maps-sec-head">
                                    <span class="dc-maps-sec-title">"路线规划"</span>
                                    <button
                                        type="button"
                                        class="dc-maps-link-btn"
                                        on:click=move |_| {
                                            directions_open.set(false);
                                            active_route.set(None);
                                        }
                                    >"完成"</button>
                                </div>

                                <div class="dc-maps-transport-seg">
                                    {[("driving", "驾车"), ("walking", "步行"), ("cycling", "骑行")].into_iter().map(|(m, lbl)| {
                                        let ms = m.to_string();
                                        let mcmp = ms.clone();
                                        view! {
                                            <button
                                                type="button"
                                                class=move || if route_mode.get() == mcmp { "dc-maps-tseg-btn is-active" } else { "dc-maps-tseg-btn" }
                                                on:click=move |_| {
                                                    route_mode.set(ms.clone());
                                                    if dest_coord.get_untracked().is_some() || !dest_text.get_untracked().trim().is_empty() {
                                                        compute_route.run(());
                                                    }
                                                }
                                            >{lbl}</button>
                                        }
                                    }).collect_view()}
                                </div>

                                <div class="dc-maps-dir-inputs">
                                    <div class="dc-maps-dir-row">
                                        <span class="dc-maps-dot dc-maps-dot-start" />
                                        <input
                                            class="dc-maps-input"
                                            type="text"
                                            placeholder="起点（默认当前中心）"
                                            prop:value=move || origin_text.get()
                                            on:input=move |ev| {
                                                origin_text.set(event_target_value(&ev));
                                                origin_coord.set(None);
                                            }
                                        />
                                    </div>
                                    <div class="dc-maps-dir-row">
                                        <span class="dc-maps-dot dc-maps-dot-end" />
                                        <input
                                            class="dc-maps-input"
                                            type="text"
                                            placeholder="输入目的地，例如：故宫博物院"
                                            prop:value=move || dest_text.get()
                                            on:input=move |ev| {
                                                dest_text.set(event_target_value(&ev));
                                                dest_coord.set(None);
                                            }
                                            on:keydown=move |ev: web_sys::KeyboardEvent| {
                                                if ev.key() == "Enter" {
                                                    compute_route.run(());
                                                }
                                            }
                                        />
                                    </div>
                                </div>

                                <div class="dc-maps-dir-actions">
                                    <button
                                        type="button"
                                        class="dc-maps-primary-btn"
                                        on:click=move |_| compute_route.run(())
                                    >
                                        {move || if routing.get() { "正在规划…" } else { "开始规划路线" }}
                                    </button>
                                    {move || active_route.get().is_some().then(|| view! {
                                        <button
                                            type="button"
                                            class="dc-maps-ghost-btn"
                                            on:click=move |_| active_route.set(None)
                                        >"清除"</button>
                                    })}
                                </div>

                                <div class="dc-maps-scroll">
                                    {move || match active_route.get() {
                                        Some(r) => view! {
                                            <div class="dc-maps-route-summary">
                                                <div class="dc-maps-route-eta">{format_duration(r.duration_seconds)}</div>
                                                <div class="dc-maps-route-dist">{format_distance(r.distance_meters)}</div>
                                            </div>
                                            <div class="dc-maps-step-list">
                                                {r.steps.into_iter().enumerate().map(|(idx, st)| view! {
                                                    <div class="dc-maps-step-row">
                                                        <span class="dc-maps-step-num">{idx + 1}</span>
                                                        <div class="dc-maps-step-body">
                                                            <div class="dc-maps-step-txt">{st.instruction}</div>
                                                            <div class="dc-maps-step-sub">{format_distance(st.distance_meters)}</div>
                                                        </div>
                                                    </div>
                                                }).collect_view()}
                                            </div>
                                        }.into_any(),
                                        None => view! {
                                            <div class="dc-maps-hint">
                                                "输入目的地按回车，或在地图上点击任意地点卡片中的“路线”即可规划导航。"
                                            </div>
                                        }.into_any(),
                                    }}
                                </div>
                            </div>
                        }.into_any()
                    } else {
                        view! {
                            <div class="dc-maps-explore-pane">
                                <div class="dc-maps-search-box">
                                    <Icon name=IconName::SEARCH size=14 />
                                    <input
                                        class="dc-maps-search-input"
                                        type="text"
                                        placeholder="搜索地图"
                                        prop:value=move || search_query.get()
                                        on:input=move |ev| {
                                            let v = event_target_value(&ev);
                                            if v.trim().is_empty() {
                                                search_results.set(Vec::new());
                                                search_attempted.set(false);
                                            }
                                            search_query.set(v);
                                        }
                                        on:keydown=move |ev: web_sys::KeyboardEvent| {
                                            if ev.key() == "Enter" {
                                                do_search.run(());
                                            }
                                        }
                                    />
                                    {move || if !search_query.get().is_empty() {
                                        view! {
                                            <button
                                                type="button"
                                                class="dc-maps-clear-btn"
                                                on:click=move |_| {
                                                    search_query.set(String::new());
                                                    search_results.set(Vec::new());
                                                    search_attempted.set(false);
                                                }
                                            >"×"</button>
                                        }.into_any()
                                    } else {
                                        view! { <span /> }.into_any()
                                    }}
                                </div>

                                <div class="dc-maps-scroll">
                                    {move || {
                                        if searching.get() {
                                            return view! { <div class="dc-maps-hint">"正在搜索地点…"</div> }.into_any();
                                        }
                                        let results = search_results.get();
                                        if !results.is_empty() {
                                            return view! {
                                                <div class="dc-maps-sec-head">
                                                    <span class="dc-maps-sec-title">"搜索结果"</span>
                                                    <span class="dc-maps-sec-count">{results.len()}</span>
                                                </div>
                                                <div class="dc-maps-list">
                                                    {results.into_iter().map(|p| {
                                                        let color = category_color(&p.category);
                                                        let glyph = category_glyph(&p.category);
                                                        let p_go = p.clone();
                                                        view! {
                                                            <button
                                                                type="button"
                                                                class="dc-maps-row"
                                                                on:click=move |_| focus_place.run(p_go.clone())
                                                            >
                                                                <span class="dc-maps-row-ico" style=format!("background:{color};")>{glyph}</span>
                                                                <span class="dc-maps-row-text">
                                                                    <span class="dc-maps-row-name">{p.name}</span>
                                                                    <span class="dc-maps-row-sub">{p.subtitle}</span>
                                                                </span>
                                                            </button>
                                                        }
                                                    }).collect_view()}
                                                </div>
                                            }.into_any();
                                        }
                                        if search_attempted.get() && !search_query.get().trim().is_empty() {
                                            return view! {
                                                <div class="dc-maps-hint">
                                                    "未找到相关地点，换个关键词试试（例如：春熙路、故宫博物院）"
                                                </div>
                                            }.into_any();
                                        }

                                        view! {
                                            <div class="dc-maps-sec-head">
                                                <span class="dc-maps-sec-title">"个人收藏"</span>
                                            </div>
                                            <div class="dc-maps-fav-grid">
                                                {move || favorites.get().into_iter().map(|fav| {
                                                    let color = category_color(&fav.category);
                                                    let glyph = category_glyph(&fav.category);
                                                    let f_go = fav.clone();
                                                    view! {
                                                        <button
                                                            type="button"
                                                            class="dc-maps-fav-item"
                                                            on:click=move |_| focus_place.run(f_go.clone())
                                                        >
                                                            <span class="dc-maps-fav-circle" style=format!("background:{color};")>{glyph}</span>
                                                            <span class="dc-maps-fav-name">{fav.name}</span>
                                                        </button>
                                                    }
                                                }).collect_view()}
                                            </div>

                                            <div class="dc-maps-sec-head" style="margin-top:14px;">
                                                <span class="dc-maps-sec-title">"我的指南"</span>
                                            </div>
                                            <div class="dc-maps-list">
                                                {move || guides.get().into_iter().map(|g| {
                                                    let cnt = g.places.len();
                                                    let c = if g.color.is_empty() { "#007AFF".to_string() } else { g.color };
                                                    view! {
                                                        <div class="dc-maps-guide-card">
                                                            <div class="dc-maps-guide-head">
                                                                <span class="dc-maps-guide-dot" style=format!("background:{c};") />
                                                                <span class="dc-maps-guide-name">{g.name}</span>
                                                                <span class="dc-maps-sec-count">{format!("{cnt} 个地点")}</span>
                                                            </div>
                                                            <div class="dc-maps-guide-places">
                                                                {g.places.into_iter().map(|p| {
                                                                    let p_go = p.clone();
                                                                    view! {
                                                                        <button
                                                                            type="button"
                                                                            class="dc-maps-mini-row"
                                                                            on:click=move |_| focus_place.run(p_go.clone())
                                                                        >
                                                                            <span class="dc-maps-mini-name">{p.name}</span>
                                                                            <span class="dc-maps-mini-sub">{p.subtitle}</span>
                                                                        </button>
                                                                    }
                                                                }).collect_view()}
                                                            </div>
                                                        </div>
                                                    }
                                                }).collect_view()}
                                            </div>

                                            {move || {
                                                let r = recents.get();
                                                (!r.is_empty()).then(|| view! {
                                                    <div class="dc-maps-sec-head" style="margin-top:14px;">
                                                        <span class="dc-maps-sec-title">"最近"</span>
                                                        <button
                                                            type="button"
                                                            class="dc-maps-link-btn"
                                                            on:click=move |_| {
                                                                recents.set(Vec::new());
                                                                persist_state.run(());
                                                            }
                                                        >"清除"</button>
                                                    </div>
                                                    <div class="dc-maps-list">
                                                        {r.into_iter().map(|p| {
                                                            let p_go = p.clone();
                                                            view! {
                                                                <button
                                                                    type="button"
                                                                    class="dc-maps-row"
                                                                    on:click=move |_| focus_place.run(p_go.clone())
                                                                >
                                                                    <span class="dc-maps-row-ico dc-maps-row-ico-muted">"近"</span>
                                                                    <span class="dc-maps-row-text">
                                                                        <span class="dc-maps-row-name">{p.name}</span>
                                                                        <span class="dc-maps-row-sub">{p.subtitle}</span>
                                                                    </span>
                                                                </button>
                                                            }
                                                        }).collect_view()}
                                                    </div>
                                                })
                                            }}
                                        }.into_any()
                                    }}
                                </div>
                            </div>
                        }.into_any()
                    }}
                </aside>
            })}

            {move || selected_place.get().map(|place| {
                let p_dir = place.clone();
                let p_fav = place.clone();
                let coord_str = format!("{:.5}, {:.5}", place.lat, place.lon);
                let coord_copy = coord_str.clone();
                let is_fav = favorites.get().iter().any(|f| {
                    (f.lat - place.lat).abs() < 1e-4 && (f.lon - place.lon).abs() < 1e-4
                });
                let color = category_color(&place.category);
                let glyph = category_glyph(&place.category);

                view! {
                    <div class="dc-maps-place-card">
                        <div class="dc-maps-place-head">
                            <span class="dc-maps-place-badge" style=format!("background:{color};")>{glyph}</span>
                            <div class="dc-maps-place-titles">
                                <div class="dc-maps-place-name">{place.name}</div>
                                <div class="dc-maps-place-sub">{place.subtitle}</div>
                            </div>
                            <button
                                type="button"
                                class="dc-maps-close-x"
                                on:click=move |_| selected_place.set(None)
                            >"×"</button>
                        </div>
                        <div class="dc-maps-place-coords">{coord_str}</div>
                        <div class="dc-maps-place-actions">
                            <button
                                type="button"
                                class="dc-maps-primary-btn"
                                on:click=move |_| {
                                    dest_text.set(p_dir.name.clone());
                                    dest_coord.set(Some((p_dir.lat, p_dir.lon)));
                                    sidebar_open.set(true);
                                    directions_open.set(true);
                                    compute_route.run(());
                                }
                            >"路线"</button>
                            <button
                                type="button"
                                class="dc-maps-ghost-btn"
                                on:click=move |_| toggle_favorite.run(p_fav.clone())
                            >{if is_fav { "已收藏" } else { "收藏" }}</button>
                            <button
                                type="button"
                                class="dc-maps-ghost-btn"
                                on:click=move |_| {
                                    copy_to_clipboard(&coord_copy);
                                    toast_with("已复制经纬度坐标", Tone::Success, None);
                                }
                            >"复制坐标"</button>
                        </div>
                    </div>
                }
            })}

            {move || {
                let left_px = if sidebar_open.get() { 314 } else { 18 };
                let temp_str = weather_temp
                    .get()
                    .map(|t| format!("{t}°"))
                    .unwrap_or_else(|| "--°".to_string());
                let glyph = weather_glyph(weather_code.get());
                view! {
                    <button
                        type="button"
                        class="dc-maps-pill dc-maps-weather-pill"
                        style=format!("left:{left_px}px;")
                        title="点击刷新当前区域天气"
                        on:click=move |_| refresh_weather.run((center_lat.get_untracked(), center_lon.get_untracked()))
                    >
                        <span>{glyph}</span>
                        <span class="dc-maps-weather-temp">{temp_str}</span>
                    </button>
                }
            }}

            <div class="dc-maps-br-controls">
                <button
                    type="button"
                    class="dc-maps-pill dc-maps-compass"
                    title="固定正北朝向"
                    aria-label="固定正北朝向"
                >
                    <span class="dc-maps-compass-n">"N"</span>
                </button>

                <div class="dc-maps-pill dc-maps-zoom-stack">
                    <button
                        type="button"
                        class="dc-maps-zoom-btn"
                        title="放大"
                        on:click=move |_| {
                            zoom.update(|z| *z = (*z + 1).min(18));
                            persist_state.run(());
                        }
                    >"+"</button>
                    <span class="dc-maps-zoom-div" />
                    <button
                        type="button"
                        class="dc-maps-zoom-btn"
                        title="缩小"
                        on:click=move |_| {
                            zoom.update(|z| *z = (*z - 1).max(3));
                            persist_state.run(());
                        }
                    >"−"</button>
                </div>

                <button
                    type="button"
                    class="dc-maps-pill dc-maps-quick-mode"
                    title="快速切换卫星/探索视图"
                    on:click=move |_| {
                        map_mode.update(|m| {
                            *m = if m == "satellite" {
                                "explore".to_string()
                            } else {
                                "satellite".to_string()
                            };
                        });
                        persist_state.run(());
                    }
                >
                    {move || if map_mode.get() == "satellite" { "探索" } else { "卫星" }}
                </button>
            </div>
        </div>
    }
}
