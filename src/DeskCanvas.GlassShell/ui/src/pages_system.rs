use std::collections::HashSet;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde_json::Value;
use glass_design::prelude::*;

use crate::ipc::{ipc_call, AttachedScreenDto, ScreensListResult, SettingsSnapshot};
use crate::ui_helpers::{SettingRow, ValueSlider};

// ============================================================================
// 1. 常规 (General) — 1:1 with General.axaml
//    语言与界面 · 默认地区 · 系统与启动 · 软件更新
// ============================================================================
#[derive(Clone, Debug, Default, serde::Deserialize)]
struct RegionHitDto {
    #[serde(default)]
    name: String,
    #[serde(default)]
    subtitle: String,
    #[serde(default)]
    latitude: f64,
    #[serde(default)]
    longitude: f64,
}

#[derive(Clone, Debug, Default, serde::Deserialize)]
struct RegionSearchResultDto {
    #[serde(default)]
    results: Vec<RegionHitDto>,
}

#[component]
pub fn GeneralPage(
    settings: RwSignal<SettingsSnapshot>,
    patch: Callback<Value>,
) -> impl IntoView {
    let picker_open = RwSignal::new(false);
    let region_query = RwSignal::new(String::new());
    let region_hits = RwSignal::new(Vec::<RegionHitDto>::new());
    let region_searching = RwSignal::new(false);

    let do_search = Callback::new(move |_: ()| {
        let q = region_query.get_untracked().trim().to_string();
        if q.is_empty() { return; }
        region_searching.set(true);
        spawn_local(async move {
            match ipc_call::<RegionSearchResultDto>("region.search", serde_json::json!({ "query": q })).await {
                Ok(res) => {
                    if res.results.is_empty() {
                        toast_with("未找到匹配城市，请尝试中文或英文地名", Tone::Warning, None);
                    }
                    region_hits.set(res.results);
                }
                Err(e) => { toast_with(format!("地区检索失败：{e}"), Tone::Danger, None); }
            }
            region_searching.set(false);
        });
    });

    view! {
        <Stack>
            <SectionTitle>"语言与界面"</SectionTitle>
            <Card>
                <SettingRow label="显示语言" tip="部分界面文本需重启后完全生效" wide=true>
                    <Select
                        options=vec![
                            SelectOption::new("zh-Hans", "简体中文"),
                            SelectOption::new("en-US", "English"),
                        ]
                        value=Signal::derive(move || {
                            let l = settings.get().region.language;
                            if l.is_empty() { "zh-Hans".to_string() } else { l }
                        })
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "region": { "language": v } }));
                        })
                    />
                </SettingRow>
            </Card>

            <SectionTitle>"默认地区"</SectionTitle>
            <Card>
                <SettingRow
                    label="天气与地图默认地区"
                    tip="未单独指定位置的天气等小组件将默认使用此地区"
                    wide=true
                >
                    <Cluster class="l-row--2">
                        {move || {
                            let r = settings.get().region.default_region_name;
                            let lbl = if r.is_empty() { "未设置".to_string() } else { r };
                            view! { <Badge label=lbl variant=BadgeVariant::Neutral /> }
                        }}
                        {move || {
                            let btn_lbl = if picker_open.get() { "收起检索" } else { "检索与设置默认地区" };
                            view! {
                                <Button
                                    label=btn_lbl
                                    icon=IconName::GLOBE
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| picker_open.update(|v| *v = !*v))
                                />
                            }
                        }}
                        {move || {
                            let has_region = !settings.get().region.default_region_name.is_empty();
                            has_region.then(|| view! {
                                <Button
                                    label="清除"
                                    variant=ButtonVariant::Plain
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        spawn_local(async move {
                                            if let Ok(updated) = ipc_call::<SettingsSnapshot>("region.clearDefault", serde_json::json!({})).await {
                                                settings.set(updated);
                                                toast_with("已清除默认地区", Tone::Info, None);
                                            }
                                        });
                                    })
                                />
                            })
                        }}
                    </Cluster>
                </SettingRow>
                {move || picker_open.get().then(|| view! {
                    <div style="padding:10px 14px 12px;border-top:1px solid rgba(128,128,138,0.14);display:flex;flex-direction:column;gap:10px;">
                        <Cluster class="l-row--2">
                            <SearchField
                                value=Signal::derive(move || region_query.get())
                                placeholder="输入城市名称（如：成都、上海、Tokyo）…"
                                width=300
                                on_input=Callback::new(move |v| region_query.set(v))
                            />
                            {move || {
                                let busy = region_searching.get();
                                let lbl = if busy { "检索中…".to_string() } else { "检索".to_string() };
                                view! {
                                    <Button
                                        label=lbl
                                        icon=IconName::SEARCH
                                        variant=ButtonVariant::Primary
                                        size=Size::Sm
                                        disabled=busy
                                        on_click=Callback::new(move |_| do_search.run(()))
                                    />
                                }
                            }}
                        </Cluster>
                        {move || {
                            let hits = region_hits.get();
                            (!hits.is_empty()).then(|| view! {
                                <div style="display:flex;flex-direction:column;gap:4px;">
                                    {hits.into_iter().map(|hit| {
                                        let n = hit.name.clone();
                                        let lat = hit.latitude;
                                        let lon = hit.longitude;
                                        let sub = hit.subtitle.clone();
                                        view! {
                                            <Button
                                                label=format!("{}  ·  {} ({lat:.2}, {lon:.2})", hit.name, sub)
                                                icon=IconName::GLOBE
                                                variant=ButtonVariant::Plain
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| {
                                                    let name_req = n.clone();
                                                    spawn_local(async move {
                                                        match ipc_call::<SettingsSnapshot>(
                                                            "region.setDefault",
                                                            serde_json::json!({ "name": name_req, "latitude": lat, "longitude": lon }),
                                                        ).await {
                                                            Ok(updated) => {
                                                                settings.set(updated);
                                                                picker_open.set(false);
                                                                region_hits.set(Vec::new());
                                                                toast_with(format!("已将默认地区设为「{name_req}」"), Tone::Success, None);
                                                            }
                                                            Err(e) => { toast_with(format!("保存失败：{e}"), Tone::Danger, None); }
                                                        }
                                                    });
                                                })
                                            />
                                        }
                                    }).collect_view()}
                                </div>
                            })
                        }}
                    </div>
                })}
            </Card>

            <SectionTitle>"系统与启动"</SectionTitle>
            <Card>
                <SettingRow label="开机自动启动" tip="登录 Windows 时自动运行 DeskCanvas（部分环境需管理员权限）">
                    <Switch
                        checked=Signal::derive(move || settings.get().general.run_on_startup)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "general": { "runOnStartup": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="首次运行引导" tip="随时重新打开 DeskCanvas 5.0 新手引导向导，重新配置外观、城市或推荐组件" wide=true>
                    <Button
                        label="重新打开新手引导"
                        icon=IconName::SPARKLES
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            spawn_local(async move {
                                if let Err(e) = ipc_call::<Value>("onboarding.open", serde_json::json!({})).await {
                                    toast_with(format!("打开引导失败：{e}"), Tone::Danger, None);
                                }
                            });
                        })
                    />
                </SettingRow>
            </Card>

            <SectionTitle>"软件更新"</SectionTitle>
            <Card>
                <SettingRow label="自动检查更新" wide=true>
                    <Select
                        options=vec![
                            SelectOption::new("Never", "从不"),
                            SelectOption::new("Daily", "每天"),
                            SelectOption::new("Weekly", "每周"),
                            SelectOption::new("Monthly", "每月"),
                        ]
                        value=Signal::derive(move || {
                            let v = settings.get().advanced.update_interval;
                            if v.is_empty() { "Daily".to_string() } else { v }
                        })
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "advanced": { "updateInterval": v } }));
                        })
                    />
                </SettingRow>
            </Card>
        </Stack>
    }
}

// ============================================================================
// 2. 外观 (Appearance) — 1:1 with Appearance.axaml (macOS model, no Acrylic)
// ============================================================================
#[derive(Clone, Debug, Default, serde::Deserialize)]
struct RunningProcessDto {
    #[serde(default)]
    name: String,
    #[serde(default)]
    title: String,
}

#[derive(Clone, Debug, Default, serde::Deserialize)]
struct SystemFontsResultDto {
    #[serde(default)]
    fonts: Vec<String>,
}

#[component]
pub fn AppearancePage(
    settings: RwSignal<SettingsSnapshot>,
    patch: Callback<Value>,
) -> impl IntoView {
    let optics_open = RwSignal::new(false);
    let font_open = RwSignal::new(false);
    let font_input = RwSignal::new(String::new());
    let installed_fonts = RwSignal::new(Vec::<String>::new());
    let fonts_loaded = RwSignal::new(false);
    let fonts_loading = RwSignal::new(false);
    let fonts_error = RwSignal::new(Option::<String>::None);
    let font_search = RwSignal::new(String::new());
    let wl_picker_open = RwSignal::new(false);
    let wl_manual_input = RwSignal::new(String::new());
    let wl_filter = RwSignal::new(String::new());
    let running_procs = RwSignal::new(Vec::<RunningProcessDto>::new());
    let loading_procs = RwSignal::new(false);

    let load_fonts = Callback::new(move |force: bool| {
        if !force && (fonts_loaded.get_untracked() || fonts_loading.get_untracked()) {
            return;
        }
        fonts_loading.set(true);
        fonts_error.set(None);
        spawn_local(async move {
            match ipc_call::<SystemFontsResultDto>("system.fonts", serde_json::json!({})).await {
                Ok(res) => {
                    let mut list: Vec<String> = res
                        .fonts
                        .into_iter()
                        .map(|s| s.trim().to_string())
                        .filter(|s| !s.is_empty())
                        .collect();
                    list.sort_by(|a, b| a.to_lowercase().cmp(&b.to_lowercase()));
                    list.dedup_by(|a, b| a.eq_ignore_ascii_case(b));
                    installed_fonts.set(list);
                    fonts_error.set(None);
                }
                Err(e) => {
                    installed_fonts.set(Vec::new());
                    fonts_error.set(Some(e));
                }
            }
            fonts_loaded.set(true);
            fonts_loading.set(false);
        });
    });

    let apply_font = Callback::new(move |raw: String| {
        let f = raw.trim().to_string();
        if f.is_empty() {
            return;
        }
        spawn_local(async move {
            match ipc_call::<SettingsSnapshot>(
                "settings.patch",
                serde_json::json!({ "theme": { "fontFamily": f } }),
            ).await {
                Ok(updated) => {
                    settings.set(updated);
                    font_input.set(f.clone());
                    toast_with(format!("已应用字体：{f}"), Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("应用字体失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let refresh_procs = Callback::new(move |_| {
        loading_procs.set(true);
        spawn_local(async move {
            if let Ok(list) = ipc_call::<Vec<RunningProcessDto>>("system.runningProcesses", serde_json::json!({})).await {
                running_procs.set(list);
            }
            loading_procs.set(false);
        });
    });

    let add_whitelist_proc = Callback::new(move |(raw, clear_manual): (String, bool)| {
        let cleaned = raw.trim().trim_end_matches(".exe").trim_end_matches(".EXE").trim().to_string();
        if cleaned.is_empty() {
            return;
        }
        let mut list = settings.get_untracked().theme.focus_link.whitelist;
        if list.iter().any(|x| x.eq_ignore_ascii_case(&cleaned)) {
            toast_with(format!("「{cleaned}」已在白名单中"), Tone::Info, None);
            return;
        }
        list.push(cleaned.clone());
        spawn_local(async move {
            match ipc_call::<SettingsSnapshot>(
                "settings.patch",
                serde_json::json!({ "theme": { "focusLink": { "whitelist": list } } }),
            ).await {
                Ok(updated) => {
                    settings.set(updated);
                    if clear_manual {
                        wl_manual_input.set(String::new());
                    }
                    toast_with(format!("已将「{cleaned}」加入变暗白名单"), Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("添加白名单失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let remove_whitelist_proc = Callback::new(move |name: String| {
        let mut list = settings.get_untracked().theme.focus_link.whitelist;
        list.retain(|x| !x.eq_ignore_ascii_case(&name));
        patch.run(serde_json::json!({ "theme": { "focusLink": { "whitelist": list } } }));
    });

    Effect::new(move |_| {
        let ff = settings.get().theme.font_family;
        if font_input.get_untracked() != ff {
            font_input.set(ff);
        }
    });

    view! {
        <Stack>
            // 1. 组件外观与桌面变暗（统一对齐 macOS，取代冲突的旧版失焦自动切换）
            <SectionTitle>"组件外观"</SectionTitle>
            <Card>
                <SettingRow label="小组件样式" tip="全彩保留彩色内容；清透为单色液态玻璃；色调为统一着色模式" wide=true>
                    <Segmented
                        options=vec![
                            SegmentedOption::new("FullColor", "全彩"),
                            SegmentedOption::new("Clear", "清透"),
                            SegmentedOption::new("Tinted", "色调"),
                        ]
                        value=Signal::derive(move || {
                            let ws = settings.get().theme.widget_style;
                            if ws.is_empty() { "FullColor".to_string() } else { ws }
                        })
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "theme": { "widgetStyle": v } }));
                        })
                    />
                </SettingRow>
                {let is_full_color = Memo::new(move |_| {
                    let ws = settings.get().theme.widget_style;
                    ws.is_empty() || ws == "FullColor"
                });
                move || is_full_color.get().then(|| view! {
                    <SettingRow label="全彩边缘高光强度" tip="独立调节全彩卡片上下边缘的柔光高光强度，不影响液态玻璃参数（0% 关闭，100% 标准，200% 增强）" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().theme.full_color_highlight)
                            min=0.0 max=200.0 step=1.0 unit="%"
                            on_change=Callback::new(move |v: f64| {
                                patch.run(serde_json::json!({
                                    "theme": {
                                        "fullColorHighlight": v
                                    }
                                }));
                            })
                        />
                    </SettingRow>
                })}
                {let is_tinted = Memo::new(move |_| settings.get().theme.widget_style == "Tinted");
                move || is_tinted.get().then(|| {
                    const TINT_SWATCHES: &[(&str, &str)] = &[
                        ("#0A84FF", "蓝"),
                        ("#BF5AF2", "紫"),
                        ("#FF375F", "粉"),
                        ("#FF453A", "红"),
                        ("#FF9F0A", "橙"),
                        ("#FFD60A", "黄"),
                        ("#30D158", "绿"),
                        ("#40C8E0", "青"),
                    ];
                    view! {
                        <SettingRow label="色调颜色" tip="跟随壁纸自动提取主色，或选择预设与自定义着色；文字对比度自动按 WCAG 保护" wide=true>
                            <div class="dc-tint-swatches">
                                <button
                                    class=move || {
                                        let is_auto = settings.get().theme.tint.color_hex.as_deref().map(|s| s.trim().is_empty()).unwrap_or(true);
                                        if is_auto { "dc-tint-swatch dc-tint-swatch--auto is-active" } else { "dc-tint-swatch dc-tint-swatch--auto" }
                                    }
                                    title="跟随壁纸主色"
                                    on:click=move |_| {
                                        patch.run(serde_json::json!({ "theme": { "tint": { "enabled": true, "colorHex": "", "clearColor": true } } }));
                                    }
                                >
                                    <span class="dc-tint-dot dc-tint-dot--auto"></span>
                                    <span>"壁纸"</span>
                                </button>
                                {TINT_SWATCHES.iter().map(|&(hex, name)| {
                                    let hex_cmp = hex.to_string();
                                    let hex_set = hex.to_string();
                                    view! {
                                        <button
                                            class=move || {
                                                let cur = settings.get().theme.tint.color_hex.unwrap_or_default();
                                                if cur.eq_ignore_ascii_case(&hex_cmp) { "dc-tint-swatch is-active" } else { "dc-tint-swatch" }
                                            }
                                            title=name
                                            on:click=move |_| {
                                                patch.run(serde_json::json!({ "theme": { "tint": { "enabled": true, "colorHex": hex_set.clone(), "clearColor": false } } }));
                                            }
                                        >
                                            <span class="dc-tint-dot" style=format!("background:{hex};")></span>
                                        </button>
                                    }
                                }).collect_view()}
                                <ColorWell
                                    value=Signal::derive(move || {
                                        settings.get().theme.tint.color_hex.unwrap_or_else(|| "#0A84FF".to_string())
                                    })
                                    show_hex=true
                                    on_change=Callback::new(move |hex| {
                                        patch.run(serde_json::json!({ "theme": { "tint": { "enabled": true, "colorHex": hex, "clearColor": false } } }));
                                    })
                                />
                            </div>
                        </SettingRow>
                        <SettingRow label="色调强度" tip="调节彩色玻璃着色深度与边缘色散高光强度，同时保留底层折射与可读性" wide=true>
                            <ValueSlider
                                value=Signal::derive(move || settings.get().theme.tint.strength * 100.0)
                                min=0.0 max=100.0 step=1.0 unit="%"
                                on_change=Callback::new(move |v| {
                                    patch.run(serde_json::json!({ "theme": { "tint": { "enabled": true, "strength": v / 100.0 } } }));
                                })
                            />
                        </SettingRow>
                    }
                })}
                <SettingRow label="在桌面上使小组件变暗" tip="自动：有应用窗口时降低亮度/退居背景，聚焦桌面时恢复清晰高亮；始终：始终保持低对比度退隐态；永不：始终保持高亮清晰态（全彩模式下变暗会同时去饱和为单色玻璃）" wide=true>
                    <Segmented
                        options=vec![
                            SegmentedOption::new("Automatically", "自动"),
                            SegmentedOption::new("Always", "始终"),
                            SegmentedOption::new("Never", "永不"),
                        ]
                        value=Signal::derive(move || {
                            let d = settings.get().theme.dim_widgets;
                            if d.is_empty() { "Automatically".to_string() } else { d }
                        })
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "theme": { "dimWidgets": v } }));
                        })
                    />
                </SettingRow>
                {move || {
                    let d = settings.get().theme.dim_widgets;
                    (d.is_empty() || d == "Automatically").then(|| view! {
                        <SettingRow label="切换防抖延迟" tip="防止 Alt+Tab 或短暂弹窗导致桌面态与窗口态来回闪烁" wide=true>
                            <ValueSlider
                                value=Signal::derive(move || settings.get().theme.focus_link.switch_delay_ms as f64)
                                min=0.0 max=1000.0 step=50.0 unit=" ms"
                                on_change=Callback::new(move |v: f64| {
                                    patch.run(serde_json::json!({ "theme": { "focusLink": { "switchDelayMs": v.round() as i32 } } }));
                                })
                            />
                        </SettingRow>
                        <SettingRow label="变暗白名单" tip="名单内的进程（如录屏工具、悬浮窗）打开时不会触发桌面小组件变暗" wide=true>
                            <Cluster class="l-row--1">
                                {move || {
                                    let btn_label = if wl_picker_open.get() { "收起进程列表" } else { "从运行中进程添加" };
                                    view! {
                                        <Button
                                            label=btn_label
                                            icon=IconName::PLUS
                                            variant=ButtonVariant::Secondary
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                let next = !wl_picker_open.get_untracked();
                                                wl_picker_open.set(next);
                                                if next {
                                                    refresh_procs.run(());
                                                }
                                            })
                                        />
                                    }
                                }}
                            </Cluster>
                        </SettingRow>
                        <div style="padding:0 16px 12px;display:flex;flex-direction:column;gap:10px;">
                            {move || {
                                let list = settings.get().theme.focus_link.whitelist;
                                if list.is_empty() {
                                    view! {
                                        <div style="font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.8));">
                                            "暂无白名单进程。可点击上方按钮从当前运行的进程中添加（如 obs64、Bandicam、SnippingTool）。"
                                        </div>
                                    }.into_any()
                                } else {
                                    view! {
                                        <div style="display:flex;flex-wrap:wrap;gap:6px;">
                                            {list.into_iter().map(|proc_name| {
                                                let rm = proc_name.clone();
                                                view! {
                                                    <span style="display:inline-flex;align-items:center;gap:6px;padding:3px 9px;border-radius:999px;background:var(--surface-control,rgba(128,128,138,0.14));font-size:12px;font-weight:500;">
                                                        <span>{proc_name}</span>
                                                        <button
                                                            type="button"
                                                            title="移出白名单"
                                                            style="border:none;background:none;color:inherit;opacity:0.65;cursor:pointer;padding:0;font-size:13px;line-height:1;"
                                                            on:click=move |_| remove_whitelist_proc.run(rm.clone())
                                                        >"×"</button>
                                                    </span>
                                                }
                                            }).collect_view()}
                                        </div>
                                    }.into_any()
                                }
                            }}
                            {move || wl_picker_open.get().then(|| view! {
                                <div style="display:flex;flex-direction:column;gap:8px;padding:10px 12px;border-radius:12px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid var(--line-soft,rgba(128,128,138,0.14));">
                                    <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                                        <div style="flex:1;min-width:150px;">
                                            <Field
                                                value=Signal::derive(move || wl_filter.get())
                                                placeholder="筛选运行中的进程或窗口标题…"
                                                on_input=Callback::new(move |v| wl_filter.set(v))
                                            />
                                        </div>
                                        <Button
                                            label="刷新列表"
                                            icon=IconName::REFRESH_CW
                                            variant=ButtonVariant::Secondary
                                            size=Size::Sm
                                            on_click=refresh_procs
                                        />
                                    </div>
                                    <div style="display:flex;align-items:center;gap:8px;">
                                        <div style="flex:1;min-width:150px;">
                                            <Field
                                                value=Signal::derive(move || wl_manual_input.get())
                                                placeholder="或手动输入进程名（如 obs64）"
                                                on_input=Callback::new(move |v| wl_manual_input.set(v))
                                            />
                                        </div>
                                        <Button
                                            label="手动添加"
                                            variant=ButtonVariant::Primary
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                let v = wl_manual_input.get_untracked();
                                                add_whitelist_proc.run((v, true));
                                            })
                                        />
                                    </div>
                                    <div style="max-height:200px;overflow-y:auto;display:flex;flex-direction:column;gap:4px;">
                                        {move || {
                                            if loading_procs.get() {
                                                return view! {
                                                    <div style="padding:10px;text-align:center;font-size:12px;color:var(--text-tertiary);">"正在扫描运行中的进程…"</div>
                                                }.into_any();
                                            }
                                            let q = wl_filter.get().trim().to_lowercase();
                                            let wl = settings.get().theme.focus_link.whitelist;
                                            let filtered: Vec<RunningProcessDto> = running_procs
                                                .get()
                                                .into_iter()
                                                .filter(|p| {
                                                    q.is_empty()
                                                        || p.name.to_lowercase().contains(&q)
                                                        || p.title.to_lowercase().contains(&q)
                                                })
                                                .collect();
                                            if filtered.is_empty() {
                                                return view! {
                                                    <div style="padding:10px;text-align:center;font-size:12px;color:var(--text-tertiary);">"没有匹配的运行中窗口进程"</div>
                                                }.into_any();
                                            }
                                            view! {
                                                {filtered.into_iter().map(|p| {
                                                    let already = wl.iter().any(|x| x.eq_ignore_ascii_case(&p.name));
                                                    let p_name = p.name.clone();
                                                    let p_add = p.name.clone();
                                                    let p_title = p.title.clone();
                                                    view! {
                                                        <div style="display:flex;align-items:center;justify-content:space-between;gap:10px;padding:6px 8px;border-radius:8px;background:var(--surface-card,rgba(255,255,255,0.06));">
                                                            <div style="min-width:0;flex:1;">
                                                                <div style="font-size:12.5px;font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{p_name}</div>
                                                                {(!p_title.is_empty()).then(|| view! {
                                                                    <div style="font-size:11px;color:var(--text-tertiary);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{p_title}</div>
                                                                })}
                                                            </div>
                                                            {if already {
                                                                view! { <Badge label="已添加" variant=BadgeVariant::Accent /> }.into_any()
                                                            } else {
                                                                view! {
                                                                    <Button
                                                                        label="添加"
                                                                        variant=ButtonVariant::Secondary
                                                                        size=Size::Sm
                                                                        on_click=Callback::new(move |_| add_whitelist_proc.run((p_add.clone(), false)))
                                                                    />
                                                                }.into_any()
                                                            }}
                                                        </div>
                                                    }
                                                }).collect_view()}
                                            }.into_any()
                                        }}
                                    </div>
                                </div>
                            })}
                        </div>
                    })
                }}
                <SettingRow label="壁纸与采样操作" wide=true>
                    <Cluster class="l-row--1">
                        <Button
                            label="壁纸对齐"
                            icon=IconName::MOVE
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("appearance.openWallpaperAlign", serde_json::json!({})).await;
                                });
                            })
                        />
                        <Button
                            label="重置面层"
                            icon=IconName::UNDO
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    if let Ok(s) = ipc_call::<SettingsSnapshot>("appearance.resetGlassFace", serde_json::json!({})).await {
                                        settings.set(s);
                                        toast_with("已重置液态玻璃面层参数", Tone::Success, None);
                                    }
                                });
                            })
                        />
                        <Button
                            label="重置光学"
                            icon=IconName::ROTATE_CCW
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    if let Ok(s) = ipc_call::<SettingsSnapshot>("appearance.resetLiquidGlass", serde_json::json!({})).await {
                                        settings.set(s);
                                        toast_with("已恢复液态玻璃默认光学参数", Tone::Success, None);
                                    }
                                });
                            })
                        />
                        <Button
                            label="刷新壁纸采样"
                            icon=IconName::REFRESH_CW
                            variant=ButtonVariant::Tonal
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    match ipc_call::<Value>("appearance.refreshGlassWallpaper", serde_json::json!({})).await {
                                        Ok(_) => { toast_with("已刷新桌面壁纸折射采样", Tone::Info, None); }
                                        Err(e) => { toast_with(format!("刷新壁纸采样失败：{e}"), Tone::Danger, None); }
                                    }
                                });
                            })
                        />
                    </Cluster>
                </SettingRow>
            </Card>

            // 3. 液态玻璃光学高级设置（精简正交参数，采样优先）
            <Disclosure
                title="液态玻璃光学高级设置"
                open=Signal::derive(move || optics_open.get())
                on_toggle=Callback::new(move |v| optics_open.set(v))
            >
                <Card>
                    <SettingRow label="实时桌面采样" tip="持续采集组件背后画面，适合动态壁纸或窗口遮挡折射">
                        <Switch
                            checked=Signal::derive(move || settings.get().theme.liquid_glass.live_sampling)
                            on_change=Callback::new(move |v| {
                                patch.run(serde_json::json!({ "theme": { "liquidGlass": { "liveSampling": v } } }));
                            })
                        />
                    </SettingRow>
                    {move || settings.get().theme.liquid_glass.live_sampling.then(|| view! {
                        <SettingRow label="采样间隔" tip="越小越流畅，越大越省电" wide=true>
                            <ValueSlider
                                value=Signal::derive(move || settings.get().theme.liquid_glass.live_sampling_interval as f64)
                                min=10.0 max=1000.0 step=10.0 unit=" ms"
                                on_change=Callback::new(move |v: f64| {
                                    patch.run(serde_json::json!({ "theme": { "liquidGlass": { "liveSamplingInterval": v.round() as i32 } } }));
                                })
                            />
                        </SettingRow>
                    })}
                    <SettingRow label="背景采样精度" tip="壁纸折射采样的分辨率百分比，调高更清晰，调低更省显存" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().theme.liquid_glass.backdrop_clarity)
                            min=5.0 max=100.0 step=1.0 unit="%"
                            on_change=Callback::new(move |v| {
                                patch.run(serde_json::json!({ "theme": { "liquidGlass": { "backdropClarity": v } } }));
                            })
                        />
                    </SettingRow>
                    <SettingRow label="折射透镜" tip="联动控制透镜折射位移强度与边缘弯曲宽度（0% 纯平，100% 基准，200% 强透镜）" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().theme.liquid_glass.refraction_strength)
                            min=0.0 max=200.0 step=1.0 unit="%"
                            on_change=Callback::new(move |v: f64| {
                                let lens_h = (60.0 + v * 0.4).clamp(40.0, 200.0);
                                patch.run(serde_json::json!({
                                    "theme": {
                                        "liquidGlass": {
                                            "refractionStrength": v,
                                            "lensHeight": lens_h
                                        }
                                    }
                                }));
                            })
                        />
                    </SettingRow>
                    <SettingRow label="棱镜色散" tip="在边缘折射光线中分离 RGB 色道，营造液态玻璃的彩虹色散质感（0% 关闭）" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().theme.liquid_glass.chromatic_dispersion)
                            min=0.0 max=200.0 step=1.0 unit="%"
                            on_change=Callback::new(move |v| {
                                patch.run(serde_json::json!({ "theme": { "liquidGlass": { "chromaticDispersion": v } } }));
                            })
                        />
                    </SettingRow>
                    <SettingRow label="磨砂柔化" tip="按默认比例联动控制折射边缘模糊度与通透磨砂感，调低锐利通透，调高柔和雾面" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().theme.liquid_glass.edge_blur_scale)
                            min=0.0 max=200.0 step=1.0 unit="%"
                            on_change=Callback::new(move |v: f64| {
                                let clarity = (v * 0.72).clamp(0.0, 100.0);
                                patch.run(serde_json::json!({
                                    "theme": {
                                        "liquidGlass": {
                                            "edgeBlurScale": v,
                                            "clarity": clarity
                                        }
                                    }
                                }));
                            })
                        />
                    </SettingRow>
                    <SettingRow label="高光与镜面亮边" tip="按默认光学比例联动调节镜面亮边、高光反射、环形弥散与暗弧轮廓强度" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().theme.liquid_glass.rim_scale)
                            min=0.0 max=200.0 step=1.0 unit="%"
                            on_change=Callback::new(move |v: f64| {
                                let ratio = v / 120.0;
                                patch.run(serde_json::json!({
                                    "theme": {
                                        "liquidGlass": {
                                            "rimScale": v,
                                            "highlightScale": (30.0 * ratio).clamp(0.0, 200.0),
                                            "ringScale": (46.0 * ratio).clamp(0.0, 200.0),
                                            "edgeBias": (25.0 * ratio).clamp(0.0, 200.0),
                                            "arcSpread": (50.0 * ratio).clamp(0.0, 200.0)
                                        }
                                    }
                                }));
                            })
                        />
                    </SettingRow>
                    <SettingRow label="面层不透明度" tip="统一调节卡片面层光学覆盖浓度与基础不透明度" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().theme.liquid_glass.face_opacity)
                            min=0.0 max=100.0 step=1.0 unit="%"
                            on_change=Callback::new(move |v: f64| {
                                let card_op = (0.25 + v * 0.0075).clamp(0.0, 1.0);
                                let gain = (80.0 + v * 0.2).clamp(0.0, 200.0);
                                patch.run(serde_json::json!({
                                    "theme": {
                                        "opacityLevel": card_op,
                                        "liquidGlass": {
                                            "faceOpacity": v,
                                            "faceGain": gain,
                                            "faceFill": gain
                                        }
                                    }
                                }));
                            })
                        />
                    </SettingRow>
                </Card>
            </Disclosure>

            // 5. 色彩与个性化
            <SectionTitle>"色彩与个性化"</SectionTitle>
            <Card>
                <SettingRow label="明暗模式" tip="仅控制桌面小组件的浅色或深色外观；软件设置窗口由右上角按钮独立切换" wide=true>
                    <Segmented
                        options=vec![
                            SegmentedOption::new("system", "跟随系统"),
                            SegmentedOption::new("auto", "跟随壁纸"),
                            SegmentedOption::new("light", "浅色"),
                            SegmentedOption::new("dark", "深色"),
                        ]
                        value=Signal::derive(move || {
                            let t = settings.get().theme;
                            if t.auto_theme {
                                "auto".to_string()
                            } else {
                                match t.dark_mode {
                                    None => "system".to_string(),
                                    Some(false) => "light".to_string(),
                                    Some(true) => "dark".to_string(),
                                }
                            }
                        })
                        on_change=Callback::new(move |v: String| {
                            patch.run(serde_json::json!({ "theme": { "themeMode": v } }));
                        })
                    />
                </SettingRow>

                <SettingRow label="文字阴影">
                    <Switch
                        checked=Signal::derive(move || settings.get().theme.text_shadow_enabled)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "theme": { "textShadowEnabled": v } }));
                        })
                    />
                </SettingRow>
                {move || settings.get().theme.text_shadow_enabled.then(|| view! {
                    <SettingRow label="文字阴影强度" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().theme.text_shadow_strength)
                            min=0.0 max=100.0 step=5.0 unit="%"
                            on_change=Callback::new(move |v| {
                                patch.run(serde_json::json!({ "theme": { "textShadowStrength": v } }));
                            })
                        />
                    </SettingRow>
                })}
                <SettingRow label="宿主界面强调色" tip="仅作用于设置窗口与菜单等宿主 UI，不改变桌面小组件配色" wide=true>
                    <ColorWell
                        value=Signal::derive(move || {
                            settings.get().theme.host_accent_color.unwrap_or_else(|| "#007AFF".to_string())
                        })
                        show_hex=true
                        on_change=Callback::new(move |hex| {
                            patch.run(serde_json::json!({ "theme": { "hostAccentColor": hex } }));
                        })
                    />
                </SettingRow>
            </Card>

            // 6. 字体与尺寸默认（折叠面板）
            <Disclosure
                title="字体与尺寸默认"
                open=Signal::derive(move || font_open.get())
                on_toggle=Callback::new(move |v| {
                    font_open.set(v);
                    if v {
                        load_fonts.run(false);
                    }
                })
            >
                <Card>
                    <SettingRow label="全局字体" tip="从系统已安装字体中搜索选择，点击即可立即应用；也可手动输入自定义字体名称" wide=true>
                        <Cluster class="l-row--1">
                            {move || {
                                let cur = settings.get().theme.font_family;
                                let display = if cur.trim().is_empty() {
                                    "Microsoft YaHei UI".to_string()
                                } else {
                                    cur.clone()
                                };
                                let css_ff = display.replace('\\', "\\\\").replace('\'', "\\'");
                                let title_attr = display.clone();
                                view! {
                                    <span
                                        style=format!(
                                            "display:inline-flex;align-items:center;padding:3px 10px;border-radius:999px;background:var(--surface-control,rgba(128,128,138,0.14));font-size:12.5px;font-weight:500;font-family:'{css_ff}',sans-serif;max-width:220px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;"
                                        )
                                        title=title_attr
                                    >
                                        {display}
                                    </span>
                                }
                            }}
                            <Button
                                label="恢复默认"
                                icon=IconName::ROTATE_CCW
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    apply_font.run("Microsoft YaHei UI".to_string());
                                })
                            />
                            <Button
                                label="刷新列表"
                                icon=IconName::REFRESH_CW
                                variant=ButtonVariant::Plain
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    load_fonts.run(true);
                                })
                            />
                        </Cluster>
                    </SettingRow>
                    <div style="padding:0 16px 12px;display:flex;flex-direction:column;gap:8px;">
                        <div style="display:flex;flex-direction:column;gap:8px;padding:10px 12px;border-radius:12px;background:var(--surface-well,rgba(128,128,138,0.08));border:1px solid var(--line-soft,rgba(128,128,138,0.14));">
                            <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                                <div style="flex:1;min-width:180px;">
                                    <SearchField
                                        value=Signal::derive(move || font_search.get())
                                        placeholder="搜索已安装的系统字体…"
                                        on_input=Callback::new(move |v| font_search.set(v))
                                    />
                                </div>
                                {move || {
                                    let all = installed_fonts.get();
                                    let q = font_search.get().trim().to_lowercase();
                                    let matched = if q.is_empty() {
                                        all.len()
                                    } else {
                                        all.iter().filter(|f| f.to_lowercase().contains(&q)).count()
                                    };
                                    (fonts_loaded.get() && fonts_error.get().is_none()).then(|| view! {
                                        <span style="font-size:11.5px;color:var(--text-tertiary,rgba(128,128,138,0.85));white-space:nowrap;">
                                            {if q.is_empty() {
                                                format!("共 {} 种字体", all.len())
                                            } else {
                                                format!("匹配 {matched} / {}", all.len())
                                            }}
                                        </span>
                                    })
                                }}
                            </div>
                            <div style="max-height:220px;overflow-y:auto;display:flex;flex-direction:column;gap:4px;">
                                {move || {
                                    if fonts_loading.get() {
                                        return view! {
                                            <div style="padding:12px;text-align:center;font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.85));">"正在扫描系统已安装字体…"</div>
                                        }.into_any();
                                    }
                                    if let Some(err) = fonts_error.get() {
                                        return view! {
                                            <div style="padding:10px;text-align:center;font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                                {format!("未能获取系统字体列表（{err}），仍可在下方手动输入字体名称应用。")}
                                            </div>
                                        }.into_any();
                                    }
                                    let all = installed_fonts.get();
                                    if all.is_empty() {
                                        return view! {
                                            <div style="padding:10px;text-align:center;font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                                "暂未获取到已安装字体，可在下方手动输入字体名称应用。"
                                            </div>
                                        }.into_any();
                                    }
                                    let q = font_search.get().trim().to_lowercase();
                                    let current = settings.get().theme.font_family;
                                    let matched: Vec<String> = all
                                        .into_iter()
                                        .filter(|f| q.is_empty() || f.to_lowercase().contains(&q))
                                        .collect();
                                    if matched.is_empty() {
                                        return view! {
                                            <div style="padding:10px;text-align:center;font-size:12px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                                "没有匹配的系统字体，可在下方直接应用自定义字体名称。"
                                            </div>
                                        }.into_any();
                                    }
                                    let total_matched = matched.len();
                                    let cap = 120usize;
                                    let shown: Vec<String> = matched.into_iter().take(cap).collect();
                                    view! {
                                        {shown.into_iter().map(|font_name| {
                                            let is_cur = current.eq_ignore_ascii_case(&font_name);
                                            let css_ff = font_name.replace('\\', "\\\\").replace('\'', "\\'");
                                            let click_name = font_name.clone();
                                            let label_name = font_name.clone();
                                            let btn_style = if is_cur {
                                                format!(
                                                    "width:100%;display:flex;align-items:center;justify-content:space-between;gap:10px;padding:6px 10px;border-radius:8px;border:1px solid var(--accent,#007AFF);background:color-mix(in srgb, var(--accent,#007AFF) 12%, transparent);color:inherit;cursor:pointer;text-align:left;font-size:13px;font-family:'{css_ff}',sans-serif;"
                                                )
                                            } else {
                                                format!(
                                                    "width:100%;display:flex;align-items:center;justify-content:space-between;gap:10px;padding:6px 10px;border-radius:8px;border:1px solid transparent;background:var(--surface-card,rgba(255,255,255,0.06));color:inherit;cursor:pointer;text-align:left;font-size:13px;font-family:'{css_ff}',sans-serif;"
                                                )
                                            };
                                            view! {
                                                <button
                                                    type="button"
                                                    style=btn_style
                                                    on:click=move |_| apply_font.run(click_name.clone())
                                                >
                                                    <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{label_name}</span>
                                                    {is_cur.then(|| view! { <Badge label="当前" variant=BadgeVariant::Accent /> })}
                                                </button>
                                            }
                                        }).collect_view()}
                                        {(total_matched > cap).then(|| view! {
                                            <div style="padding:6px 8px;text-align:center;font-size:11px;color:var(--text-tertiary,rgba(128,128,138,0.85));">
                                                {format!("已显示前 {cap} 种字体，输入关键词可筛选全部 {total_matched} 种字体")}
                                            </div>
                                        })}
                                    }.into_any()
                                }}
                            </div>
                            <div style="display:flex;align-items:center;gap:8px;padding-top:6px;border-top:1px solid var(--line-soft,rgba(128,128,138,0.14));">
                                <div style="flex:1;min-width:150px;">
                                    <Field
                                        value=Signal::derive(move || font_input.get())
                                        placeholder="或手动输入字体名称（如 Microsoft YaHei UI）"
                                        on_input=Callback::new(move |v| font_input.set(v))
                                    />
                                </div>
                                <Button
                                    label="应用自定义"
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        let f = font_input.get_untracked();
                                        apply_font.run(f);
                                    })
                                />
                            </div>
                        </div>
                    </div>
                    <SettingRow label="默认卡片圆角" tip="未被单屏独立覆盖时使用的全局卡片圆角半径" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().dimensions.radius as f64)
                            min=0.0 max=64.0 step=1.0 unit=" px"
                            on_change=Callback::new(move |v: f64| {
                                patch.run(serde_json::json!({ "dimensions": { "radius": v.round() as i32 } }));
                            })
                        />
                    </SettingRow>
                    <SettingRow label="默认组件边距" tip="未被单屏独立覆盖时使用的全局外边距" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().dimensions.margin as f64)
                            min=0.0 max=48.0 step=1.0 unit=" px"
                            on_change=Callback::new(move |v: f64| {
                                patch.run(serde_json::json!({ "dimensions": { "margin": v.round() as i32 } }));
                            })
                        />
                    </SettingRow>
                </Card>
            </Disclosure>
        </Stack>
    }
}

// ============================================================================
// 3. 焦点搜索 (Spotlight) — 1:1 with Spotlight.axaml
// ============================================================================
#[component]
pub fn SpotlightPage(
    settings: RwSignal<SettingsSnapshot>,
    patch: Callback<Value>,
) -> impl IntoView {
    let hotkey_in = RwSignal::new(String::new());
    let search_hk_in = RwSignal::new(String::new());
    let placeholder_in = RwSignal::new(String::new());
    let custom_url_in = RwSignal::new(String::new());
    let scope_open = RwSignal::new(false);
    let behavior_open = RwSignal::new(false);
    let web_open = RwSignal::new(false);
    let clip_open = RwSignal::new(false);
    let adv_open = RwSignal::new(false);

    Effect::new(move |_| {
        let ln = settings.get().launcher;
        if hotkey_in.get_untracked() != ln.hotkey { hotkey_in.set(ln.hotkey); }
        if search_hk_in.get_untracked() != ln.search_hotkey { search_hk_in.set(ln.search_hotkey); }
        if placeholder_in.get_untracked() != ln.search_placeholder { placeholder_in.set(ln.search_placeholder); }
        if custom_url_in.get_untracked() != ln.search_engine_url { custom_url_in.set(ln.search_engine_url); }
    });

    view! {
        <Stack>
            // 1. 启用与入口
            <SectionTitle>"启用与入口"</SectionTitle>
            <Card>
                <SettingRow label="启用焦点搜索">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.enabled)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "enabled": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="启动台快捷键" wide=true>
                    <Cluster class="l-row--1">
                        <Field
                            value=Signal::derive(move || hotkey_in.get())
                            placeholder="Alt+Space"
                            on_input=Callback::new(move |v| hotkey_in.set(v))
                        />
                        <Button
                            label="应用"
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                patch.run(serde_json::json!({ "launcher": { "hotkey": hotkey_in.get_untracked() } }));
                            })
                        />
                    </Cluster>
                </SettingRow>
                <SettingRow label="搜索栏快捷键" tip="直接以搜索模式唤出，默认 Alt+Shift+Space" wide=true>
                    <Cluster class="l-row--1">
                        <Field
                            value=Signal::derive(move || search_hk_in.get())
                            placeholder="Alt+Shift+Space"
                            on_input=Callback::new(move |v| search_hk_in.set(v))
                        />
                        <Button
                            label="应用"
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                patch.run(serde_json::json!({ "launcher": { "searchHotkey": search_hk_in.get_untracked() } }));
                            })
                        />
                    </Cluster>
                </SettingRow>
                <SettingRow label="接管系统快捷键" tip="当快捷键被系统或其他软件占用时使用底层钩子接管">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.take_over_system_hotkeys)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "takeOverSystemHotkeys": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="搜索框占位文案" wide=true>
                    <Cluster class="l-row--1">
                        <Field
                            value=Signal::derive(move || placeholder_in.get())
                            placeholder="搜索应用、文件或网页…"
                            on_input=Callback::new(move |v| placeholder_in.set(v))
                        />
                        <Button
                            label="保存"
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                patch.run(serde_json::json!({ "launcher": { "searchPlaceholder": placeholder_in.get_untracked() } }));
                            })
                        />
                    </Cluster>
                </SettingRow>
            </Card>

            // 2. 外观
            <SectionTitle>"外观"</SectionTitle>
            <Card>
                <SettingRow label="跟随全局外观主题">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.use_global_theme)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "useGlobalTheme": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="跟随小组件圆角">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.use_widget_corner_radius)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "useWidgetCornerRadius": v } }));
                        })
                    />
                </SettingRow>
                {move || (!settings.get().launcher.use_widget_corner_radius).then(|| view! {
                    <SettingRow label="面板圆角" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().launcher.corner_radius as f64)
                            min=0.0 max=100.0 step=1.0 unit=" px"
                            on_change=Callback::new(move |v: f64| {
                                patch.run(serde_json::json!({ "launcher": { "cornerRadius": v.round() as i32 } }));
                            })
                        />
                    </SettingRow>
                })}
                <SettingRow label="实时采样屏幕背景" tip="液态玻璃面板实时折射下方窗口画面">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.glass_sample_screen)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "glassSampleScreen": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="打开动效">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.animate_summon)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "animateSummon": v } }));
                        })
                    />
                </SettingRow>
            </Card>

            // 3. 内容 · 搜索范围（折叠面板）
            <Disclosure
                title="内容 · 搜索范围"
                open=Signal::derive(move || scope_open.get())
                on_toggle=Callback::new(move |v| scope_open.set(v))
            >
            <Card>
                {move || view! {
                    <Row label="快捷方式目录" hint=settings.get().launcher.folder wide=true>
                        <Button
                            label="打开目录"
                            icon=IconName::FOLDER_OPEN
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openFolder", serde_json::json!({ "kind": "spotlight" })).await;
                                });
                            })
                        />
                    </Row>
                }}
                <SettingRow label="网格列数" wide=true>
                    <ValueSlider
                        value=Signal::derive(move || settings.get().launcher.columns as f64)
                        min=3.0 max=12.0 step=1.0 unit=" 列"
                        on_change=Callback::new(move |v: f64| {
                            patch.run(serde_json::json!({ "launcher": { "columns": v.round() as i32 } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="应用排序方式" tip="固定项始终置顶，此项决定其余图标排序" wide=true>
                    <Select
                        options=vec![
                            SelectOption::new("Name", "按名称"),
                            SelectOption::new("LastUsed", "按最近使用"),
                            SelectOption::new("MostUsed", "按使用频率"),
                        ]
                        value=Signal::derive(move || {
                            let m = settings.get().launcher.sort_mode;
                            if m.is_empty() { "Name".to_string() } else { m }
                        })
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "sortMode": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="面板高度" wide=true>
                    <ValueSlider
                        value=Signal::derive(move || settings.get().launcher.height as f64)
                        min=320.0 max=1200.0 step=10.0 unit=" px"
                        on_change=Callback::new(move |v: f64| {
                            patch.run(serde_json::json!({ "launcher": { "height": v.round() as i32 } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="水平间距" wide=true>
                    <ValueSlider
                        value=Signal::derive(move || settings.get().launcher.gap_percent as f64)
                        min=0.0 max=45.0 step=1.0 unit="%"
                        on_change=Callback::new(move |v: f64| {
                            patch.run(serde_json::json!({ "launcher": { "gapPercent": v.round() as i32 } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="行间距" wide=true>
                    <ValueSlider
                        value=Signal::derive(move || settings.get().launcher.row_gap_percent as f64)
                        min=0.0 max=60.0 step=1.0 unit="%"
                        on_change=Callback::new(move |v: f64| {
                            patch.run(serde_json::json!({ "launcher": { "rowGapPercent": v.round() as i32 } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="显示应用名称">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.show_names)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "showNames": v } }));
                        })
                    />
                </SettingRow>
                {move || settings.get().launcher.show_names.then(|| view! {
                    <SettingRow label="名称最大行数" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().launcher.name_lines as f64)
                            min=1.0 max=3.0 step=1.0 unit=" 行"
                            on_change=Callback::new(move |v: f64| {
                                patch.run(serde_json::json!({ "launcher": { "nameLines": v.round() as i32 } }));
                            })
                        />
                    </SettingRow>
                })}
            </Card>
            </Disclosure>

            // 4. 内容 · 结果行为（折叠面板）
            <Disclosure
                title="内容 · 结果行为"
                open=Signal::derive(move || behavior_open.get())
                on_toggle=Callback::new(move |v| behavior_open.set(v))
            >
            <Card>
                <SettingRow label="文件搜索" tip="联动 Everything 或内置文件夹索引即时检索本地文件">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.file_search)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "fileSearch": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="自动静默启动 Everything" tip="需要文件索引且 Everything 未运行时后台唤起">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.auto_start_everything)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "autoStartEverything": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="显示最近使用应用">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.recent_apps)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "recentApps": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="空搜索按空格展示最近启动">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.space_shows_recent_launches)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "spaceShowsRecentLaunches": v } }));
                        })
                    />
                </SettingRow>
                {move || settings.get().launcher.space_shows_recent_launches.then(|| view! {
                    <SettingRow label="最近启动条数" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || settings.get().launcher.space_recent_launches_count as f64)
                            min=3.0 max=20.0 step=1.0 unit=" 条"
                            on_change=Callback::new(move |v: f64| {
                                patch.run(serde_json::json!({ "launcher": { "spaceRecentLaunchesCount": v.round() as i32 } }));
                            })
                        />
                    </SettingRow>
                })}
                <SettingRow label="显示右侧预览栏">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.preview_bar)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "previewBar": v } }));
                        })
                    />
                </SettingRow>
            </Card>
            </Disclosure>

            // 5. 内容 · 网页搜索（折叠面板）
            <Disclosure
                title="内容 · 网页搜索"
                open=Signal::derive(move || web_open.get())
                on_toggle=Callback::new(move |v| web_open.set(v))
            >
            <Card>
                <SettingRow label="启用网页搜索">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.web_search)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "webSearch": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="搜索引擎" wide=true>
                    <Select
                        options=vec![
                            SelectOption::new("google", "Google"),
                            SelectOption::new("bing", "Bing"),
                            SelectOption::new("baidu", "百度"),
                            SelectOption::new("duckduckgo", "DuckDuckGo"),
                            SelectOption::new("custom", "自定义…"),
                        ]
                        value=Signal::derive(move || {
                            let e = settings.get().launcher.search_engine;
                            if e.is_empty() { "google".to_string() } else { e }
                        })
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "searchEngine": v } }));
                        })
                    />
                </SettingRow>
                {move || (settings.get().launcher.search_engine == "custom").then(|| view! {
                    <SettingRow label="自定义搜索地址" tip="使用 {query} 作为关键词占位符" wide=true>
                        <Cluster class="l-row--1">
                            <Field
                                value=Signal::derive(move || custom_url_in.get())
                                placeholder="输入包含 {query} 的搜索地址模板"
                                on_input=Callback::new(move |v| custom_url_in.set(v))
                            />
                            <Button
                                label="保存"
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    patch.run(serde_json::json!({ "launcher": { "searchEngineUrl": custom_url_in.get_untracked() } }));
                                })
                            />
                        </Cluster>
                    </SettingRow>
                })}
                <SettingRow label="内联网页结果数" tip="0 表示不发起在线预查询" wide=true>
                    <ValueSlider
                        value=Signal::derive(move || settings.get().launcher.web_result_count as f64)
                        min=0.0 max=10.0 step=1.0 unit=" 条"
                        on_change=Callback::new(move |v: f64| {
                            patch.run(serde_json::json!({ "launcher": { "webResultCount": v.round() as i32 } }));
                        })
                    />
                </SettingRow>
            </Card>
            </Disclosure>

            // 6. 内容 · 剪贴板（折叠面板）
            <Disclosure
                title="内容 · 剪贴板"
                open=Signal::derive(move || clip_open.get())
                on_toggle=Callback::new(move |v| clip_open.set(v))
            >
            <Card>
                <SettingRow label="本地剪贴板历史" tip="仅保存在本机，不上传云端、不写入日志">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.clipboard_history)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "clipboardHistory": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="历史保留天数" wide=true>
                    <ValueSlider
                        value=Signal::derive(move || settings.get().launcher.clipboard_retention_days as f64)
                        min=1.0 max=30.0 step=1.0 unit=" 天"
                        on_change=Callback::new(move |v: f64| {
                            patch.run(serde_json::json!({ "launcher": { "clipboardRetentionDays": v.round() as i32 } }));
                        })
                    />
                </SettingRow>
            </Card>
            </Disclosure>

            // 7. 高级（折叠面板）
            <Disclosure
                title="高级"
                open=Signal::derive(move || adv_open.get())
                on_toggle=Callback::new(move |v| adv_open.set(v))
            >
            <Card>
                <SettingRow label="全屏应用时禁用唤出">
                    <Switch
                        checked=Signal::derive(move || settings.get().launcher.block_fullscreen)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "launcher": { "blockFullscreen": v } }));
                        })
                    />
                </SettingRow>
            </Card>
            </Disclosure>
        </Stack>
    }
}

// ============================================================================
// 4. 多屏管理 (MultiScreen) — 1:1 with MultiScreen.axaml
// ============================================================================
#[component]
pub fn MultiScreenPage(
    screens: RwSignal<ScreensListResult>,
    on_refresh: Callback<()>,
) -> impl IntoView {
    let expanded = RwSignal::new(HashSet::<String>::new());

    Effect::new(move |_| {
        let sc = screens.get();
        if expanded.get_untracked().is_empty() && !sc.attached.is_empty() {
            if let Some(first) = sc.attached.iter().find(|s| s.is_primary).or_else(|| sc.attached.first()) {
                expanded.update(|set| { set.insert(first.device_name.clone()); });
            }
        }
    });

    view! {
        <Stack>
            <StickyBar sticky=true>
                <Cluster between=true>
                    {move || {
                        let sc = screens.get();
                        view! {
                            <Badge
                                label=format!("已连接 {} 台显示器 · 离线保存 {} 份", sc.attached.len(), sc.detached.len())
                                variant=BadgeVariant::Accent
                            />
                        }
                    }}
                    <Cluster class="l-row--1">
                        {move || {
                            let lbl = if screens.get().widgets_hidden {
                                "显示桌面组件".to_string()
                            } else {
                                "隐藏桌面组件".to_string()
                            };
                            view! {
                                <Button
                                    label=lbl
                                    icon=IconName::EYE
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        spawn_local(async move {
                                            let _ = ipc_call::<Value>("widgets.toggleHidden", serde_json::json!({})).await;
                                            on_refresh.run(());
                                        });
                                    })
                                />
                            }
                        }}
                        <Button
                            label="刷新显示器"
                            icon=IconName::REFRESH_CW
                            variant=ButtonVariant::Tonal
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    match ipc_call::<ScreensListResult>("screens.refresh", serde_json::json!({})).await {
                                        Ok(sc) => {
                                            screens.set(sc);
                                            toast_with("已重新检测显示器拓扑与组件分布", Tone::Info, None);
                                        }
                                        Err(e) => {
                                            toast_with(format!("刷新显示器失败：{e}"), Tone::Danger, None);
                                        }
                                    }
                                });
                            })
                        />
                    </Cluster>
                </Cluster>
            </StickyBar>

            <SectionTitle>"已连接显示器"</SectionTitle>
            {move || {
                let list = screens.get().attached;
                if list.is_empty() {
                    view! {
                        <Empty
                            icon=IconName::MONITOR
                            title="未检测到显示器"
                            desc="点击上方「刷新显示器」重新扫描当前连接的显示设备。"
                        />
                    }.into_any()
                } else {
                    let all_attached = list.clone();
                    view! {
                        <Stack class="l-stack--2">
                            {list.into_iter().map(|scr| {
                                view! {
                                    <AttachedScreenCard
                                        screen=scr
                                        all_attached=all_attached.clone()
                                        expanded=expanded
                                        screens=screens
                                        on_refresh=on_refresh
                                    />
                                }
                            }).collect_view()}
                        </Stack>
                    }.into_any()
                }
            }}

            {move || {
                let detached = screens.get().detached;
                (!detached.is_empty()).then(|| view! {
                    <SectionTitle>"已保存的离线显示器"</SectionTitle>
                    <Card>
                        {detached.into_iter().map(|d| {
                            let cid = d.config_id.clone();
                            let dname = d.display_name.clone();
                            view! {
                                <Row
                                    label=d.display_name
                                    hint=format!("{} 个已保存小组件", d.widget_count)
                                    wide=true
                                >
                                    <Button
                                        label="删除配置"
                                        icon=IconName::TRASH
                                        variant=ButtonVariant::Danger
                                        size=Size::Sm
                                        on_click=Callback::new(move |_| {
                                            let id = cid.clone();
                                            let nm = dname.clone();
                                            spawn_local(async move {
                                                if let Ok(next) = ipc_call::<ScreensListResult>("screens.deleteDetached", serde_json::json!({ "configId": id })).await {
                                                    screens.set(next);
                                                    toast_with(format!("已删除离线显示器配置「{nm}」"), Tone::Info, None);
                                                }
                                            });
                                        })
                                    />
                                </Row>
                            }
                        }).collect_view()}
                    </Card>
                })
            }}
        </Stack>
    }
}

#[component]
fn AttachedScreenCard(
    screen: AttachedScreenDto,
    all_attached: Vec<AttachedScreenDto>,
    expanded: RwSignal<HashSet<String>>,
    screens: RwSignal<ScreensListResult>,
    on_refresh: Callback<()>,
) -> impl IntoView {
    let dev_key = screen.device_name.clone();
    let alias_val = RwSignal::new(screen.alias.clone());
    let cols_val = RwSignal::new(screen.grid.columns as f64);
    let rows_val = RwSignal::new(screen.grid.rows as f64);
    let cell_val = RwSignal::new(screen.grid.cell_percent);
    let margin_val = RwSignal::new(screen.margin);
    let radius_val = RwSignal::new(screen.radius);
    let scale_val = RwSignal::new(screen.content_scale);

    let cfg_id = screen.config_id.clone();
    let dev_name = screen.device_name.clone();

    let send_update_toast = move |mut body: serde_json::Map<String, Value>, ok_msg: Option<(&'static str, Tone)>| {
        if let Some(ref cid) = cfg_id {
            body.insert("configId".to_string(), Value::String(cid.clone()));
        }
        body.insert("deviceName".to_string(), Value::String(dev_name.clone()));
        spawn_local(async move {
            match ipc_call::<ScreensListResult>("screens.update", Value::Object(body)).await {
                Ok(next) => {
                    screens.set(next);
                    if let Some((msg, tone)) = ok_msg {
                        toast_with(msg, tone, None);
                    }
                }
                Err(e) => {
                    toast_with(format!("保存屏幕设置失败：{e}"), Tone::Danger, None);
                }
            }
        });
    };

    let send_alias = send_update_toast.clone();
    let send_grid = send_update_toast.clone();
    let send_reset_grid = send_update_toast.clone();
    let send_margin = send_update_toast.clone();
    let send_reset_margin = send_update_toast.clone();
    let send_radius = send_update_toast.clone();
    let send_reset_radius = send_update_toast.clone();
    let send_scale = send_update_toast.clone();

    let open_grid_cfg = screen.config_id.clone();
    let open_grid_dev = screen.device_name.clone();

    let badge_text = format!(
        "{}{} · {}×{} · {}% · {} 个组件",
        if screen.is_primary { "主屏 · " } else { "" },
        screen.friendly_name,
        screen.width,
        screen.height,
        screen.scaling_percent,
        screen.widget_count
    );

    let k_open = dev_key.clone();
    let k_toggle = dev_key.clone();

    view! {
        <Disclosure
            title=screen.display_name.clone()
            hint=badge_text
            open=Signal::derive(move || expanded.get().contains(&k_open))
            on_toggle=Callback::new(move |is_open| {
                expanded.update(|set| {
                    if is_open { set.insert(k_toggle.clone()); } else { set.remove(&k_toggle); }
                });
            })
        >
            <Stack class="l-stack--2">
                <Card>
                    <SettingRow label="显示器别名" wide=true>
                        <Cluster class="l-row--1">
                            <Field
                                value=Signal::derive(move || alias_val.get())
                                placeholder="例如：主显示器 / 竖屏副屏"
                                on_input=Callback::new(move |v| alias_val.set(v))
                            />
                            <Button
                                label="保存"
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    let mut m = serde_json::Map::new();
                                    m.insert("alias".to_string(), Value::String(alias_val.get_untracked()));
                                    send_alias(m, Some(("已保存显示器别名", Tone::Success)));
                                })
                            />
                        </Cluster>
                    </SettingRow>

                    <SettingRow
                        label="独立网格（列 / 行 / 占比%）"
                        tip=if screen.has_custom_grid { "当前使用该屏独立网格" } else { "当前跟随全局默认网格，修改后点击应用生效" }
                        wide=true
                    >
                        <Cluster class="l-row--1">
                            <NumberField
                                label="列数"
                                value=Signal::derive(move || cols_val.get())
                                min=1.0 max=60.0 step=1.0
                                on_change=Callback::new(move |v| cols_val.set(v))
                            />
                            <NumberField
                                label="行数"
                                value=Signal::derive(move || rows_val.get())
                                min=1.0 max=40.0 step=1.0
                                on_change=Callback::new(move |v| rows_val.set(v))
                            />
                            <NumberField
                                label="单格占比%"
                                value=Signal::derive(move || cell_val.get())
                                min=0.5 max=50.0 step=0.5
                                on_change=Callback::new(move |v| cell_val.set(v))
                            />
                            <Button
                                label="应用"
                                variant=ButtonVariant::Primary
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    let mut m = serde_json::Map::new();
                                    m.insert("grid".to_string(), serde_json::json!({
                                        "columns": cols_val.get_untracked().round() as i32,
                                        "rows": rows_val.get_untracked().round() as i32,
                                        "cellPercent": cell_val.get_untracked(),
                                    }));
                                    send_grid(m, Some(("已更新该屏独立网格", Tone::Success)));
                                })
                            />
                        </Cluster>
                    </SettingRow>

                    <SettingRow label="可视化网格编辑" wide=true>
                        <Cluster class="l-row--1">
                            <Button
                                label="打开全屏网格编辑器"
                                icon=IconName::LAYOUT_GRID
                                variant=ButtonVariant::Tonal
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    let c = open_grid_cfg.clone();
                                    let d = open_grid_dev.clone();
                                    spawn_local(async move {
                                        let _ = ipc_call::<Value>("screens.openGridEditor", serde_json::json!({
                                            "configId": c,
                                            "deviceName": d,
                                        })).await;
                                    });
                                })
                            />
                            <Button
                                label="重置为全局网格"
                                icon=IconName::UNDO
                                variant=ButtonVariant::Plain
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    let mut m = serde_json::Map::new();
                                    m.insert("resetGrid".to_string(), Value::Bool(true));
                                    send_reset_grid(m, Some(("已恢复为全局默认网格", Tone::Info)));
                                })
                            />
                        </Cluster>
                    </SettingRow>

                    <SettingRow label="独立外边距" wide=true>
                        <Cluster class="l-row--1">
                            <div style="flex:1;min-width:190px;">
                                <ValueSlider
                                    value=Signal::derive(move || margin_val.get())
                                    min=0.0 max=48.0 step=1.0 unit=" px"
                                    on_change=Callback::new(move |v| {
                                        margin_val.set(v);
                                        let mut m = serde_json::Map::new();
                                        m.insert("margin".to_string(), serde_json::json!(v));
                                        send_margin(m, None);
                                    })
                                />
                            </div>
                            <Button
                                label="重置"
                                variant=ButtonVariant::Plain
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    let mut m = serde_json::Map::new();
                                    m.insert("resetMargin".to_string(), Value::Bool(true));
                                    send_reset_margin(m, None);
                                })
                            />
                        </Cluster>
                    </SettingRow>

                    <SettingRow label="独立圆角" wide=true>
                        <Cluster class="l-row--1">
                            <div style="flex:1;min-width:190px;">
                                <ValueSlider
                                    value=Signal::derive(move || radius_val.get())
                                    min=0.0 max=64.0 step=1.0 unit=" px"
                                    on_change=Callback::new(move |v| {
                                        radius_val.set(v);
                                        let mut m = serde_json::Map::new();
                                        m.insert("radius".to_string(), serde_json::json!(v));
                                        send_radius(m, None);
                                    })
                                />
                            </div>
                            <Button
                                label="重置"
                                variant=ButtonVariant::Plain
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    let mut m = serde_json::Map::new();
                                    m.insert("resetRadius".to_string(), Value::Bool(true));
                                    send_reset_radius(m, None);
                                })
                            />
                        </Cluster>
                    </SettingRow>

                    <SettingRow label="内容缩放倍率" wide=true>
                        <ValueSlider
                            value=Signal::derive(move || scale_val.get())
                            min=0.5 max=2.5 step=0.05 decimals=2usize unit="×"
                            on_change=Callback::new(move |v| {
                                scale_val.set(v);
                                let mut m = serde_json::Map::new();
                                m.insert("contentScale".to_string(), serde_json::json!(v));
                                send_scale(m, None);
                            })
                        />
                    </SettingRow>
                </Card>

                <div style="margin-top: 16px;">
                    <SectionTitle>{format!("该屏幕上的小组件（{}）", screen.widgets.len())}</SectionTitle>
                </div>

                <Card>
                    {if screen.widgets.is_empty() {
                        view! {
                            <Row label="此屏幕暂无已放置小组件" hint="前往左侧「小组件库」选择该屏幕一键添加">
                                <span />
                            </Row>
                        }.into_any()
                    } else {
                        let other_screens: Vec<AttachedScreenDto> = all_attached
                            .into_iter()
                            .filter(|s| s.device_name != screen.device_name)
                            .collect();
                        view! {
                            <Stack class="l-stack--1">
                                {screen.widgets.into_iter().map(|w| {
                                    let id_edit = w.instance_id.clone();
                                    let id_rm = w.instance_id.clone();
                                    let id_mv = w.instance_id.clone();
                                    let others = other_screens.clone();
                                    let widget_label = if !w.title.is_empty() && !w.category_label.is_empty() {
                                        format!("{} · {}", w.title, w.category_label)
                                    } else if !w.title.is_empty() {
                                        w.title.clone()
                                    } else {
                                        format!("{} ({})", w.r#type, w.assembly)
                                    };
                                    view! {
                                        <Row
                                            label=widget_label
                                            hint=format!("尺寸 {}×{} · 坐标 ({}, {})", w.width, w.height, w.x, w.y)
                                            wide=true
                                        >
                                            <Cluster class="l-row--1">
                                                {(!others.is_empty()).then(|| {
                                                    if others.len() == 1 {
                                                        let target = others[0].clone();
                                                        let target_dev = target.device_name.clone();
                                                        let target_cfg = target.config_id.clone();
                                                        let target_name = target.display_name.clone();
                                                        view! {
                                                            <Button
                                                                label=format!("移至 {}", target_name)
                                                                icon=IconName::ARROW_RIGHT
                                                                variant=ButtonVariant::Plain
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| {
                                                                    let id = id_mv.clone();
                                                                    let td = target_dev.clone();
                                                                    let tc = target_cfg.clone();
                                                                    let tn = target_name.clone();
                                                                    spawn_local(async move {
                                                                        match ipc_call::<Value>("widgets.moveToScreen", serde_json::json!({
                                                                            "instanceId": id,
                                                                            "targetDeviceName": td,
                                                                            "targetConfigId": tc,
                                                                        })).await {
                                                                            Ok(_) => {
                                                                                on_refresh.run(());
                                                                                toast_with(format!("已迁移小组件到「{tn}」"), Tone::Success, None);
                                                                            }
                                                                            Err(e) => {
                                                                                toast_with(format!("迁移失败：{e}"), Tone::Danger, None);
                                                                            }
                                                                        }
                                                                    });
                                                                })
                                                            />
                                                        }.into_any()
                                                    } else {
                                                        let chosen_dev = RwSignal::new(others[0].device_name.clone());
                                                        let opts: Vec<SelectOption> = others
                                                            .iter()
                                                            .map(|s| SelectOption::new(s.device_name.clone(), s.display_name.clone()))
                                                            .collect();
                                                        let others_mv = others.clone();
                                                        view! {
                                                            <Select
                                                                options=opts
                                                                width=150
                                                                value=Signal::derive(move || chosen_dev.get())
                                                                on_change=Callback::new(move |v| chosen_dev.set(v))
                                                            />
                                                            <Button
                                                                label="移至"
                                                                icon=IconName::ARROW_RIGHT
                                                                variant=ButtonVariant::Plain
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| {
                                                                    let id = id_mv.clone();
                                                                    let td = chosen_dev.get_untracked();
                                                                    let hit = others_mv.iter().find(|s| s.device_name == td).cloned();
                                                                    let tc = hit.as_ref().and_then(|s| s.config_id.clone());
                                                                    let tn = hit.map(|s| s.display_name).unwrap_or_else(|| "目标屏幕".to_string());
                                                                    spawn_local(async move {
                                                                        match ipc_call::<Value>("widgets.moveToScreen", serde_json::json!({
                                                                            "instanceId": id,
                                                                            "targetDeviceName": td,
                                                                            "targetConfigId": tc,
                                                                        })).await {
                                                                            Ok(_) => {
                                                                                on_refresh.run(());
                                                                                toast_with(format!("已迁移小组件到「{tn}」"), Tone::Success, None);
                                                                            }
                                                                            Err(e) => {
                                                                                toast_with(format!("迁移失败：{e}"), Tone::Danger, None);
                                                                            }
                                                                        }
                                                                    });
                                                                })
                                                            />
                                                        }.into_any()
                                                    }
                                                })}
                                                <Button
                                                    label="设置"
                                                    icon=IconName::SLIDERS
                                                    variant=ButtonVariant::Secondary
                                                    size=Size::Sm
                                                    on_click=Callback::new(move |_| {
                                                        let id = id_edit.clone();
                                                        spawn_local(async move {
                                                            let _ = ipc_call::<Value>("widgets.openEditor", serde_json::json!({ "instanceId": id })).await;
                                                        });
                                                    })
                                                />
                                                <Button
                                                    label="移除"
                                                    icon=IconName::TRASH
                                                    variant=ButtonVariant::Danger
                                                    size=Size::Sm
                                                    on_click=Callback::new(move |_| {
                                                        let id = id_rm.clone();
                                                        spawn_local(async move {
                                                            match ipc_call::<Value>("widgets.remove", serde_json::json!({ "instanceId": id })).await {
                                                                Ok(_) => {
                                                                    on_refresh.run(());
                                                                    toast_with("已移除小组件", Tone::Info, None);
                                                                }
                                                                Err(e) => {
                                                                    toast_with(format!("移除失败：{e}"), Tone::Danger, None);
                                                                }
                                                            }
                                                        });
                                                    })
                                                />
                                            </Cluster>
                                        </Row>
                                    }
                                }).collect_view()}
                            </Stack>
                        }.into_any()
                    }}
                </Card>
            </Stack>
        </Disclosure>
    }
}

// ============================================================================
// 5. 高级 (Advanced) — 1:1 with Advanced.axaml
// ============================================================================
#[component]
pub fn AdvancedPage(
    settings: RwSignal<SettingsSnapshot>,
    patch: Callback<Value>,
    on_go_multiscreen: Callback<()>,
) -> impl IntoView {
    let custom_proxy = RwSignal::new(String::new());
    let update_url = RwSignal::new(String::new());
    let net_open = RwSignal::new(false);
    let data_open = RwSignal::new(false);
    let backup_open = RwSignal::new(false);

    Effect::new(move |_| {
        let adv = settings.get().advanced;
        let is_custom = !matches!(adv.http_proxy.as_str(), "auto" | "system" | "direct" | "");
        if is_custom && custom_proxy.get_untracked() != adv.http_proxy {
            custom_proxy.set(adv.http_proxy);
        }
        if update_url.get_untracked() != adv.update_url {
            update_url.set(adv.update_url);
        }
    });

    view! {
        <Stack>
            // 1. 桌面与交互
            <SectionTitle>"桌面与交互"</SectionTitle>
            <Card>
                <SettingRow label="锁定组件位置">
                    <Switch
                        checked=Signal::derive(move || settings.get().layout.lock_position)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "layout": { "lockPosition": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="禁止组件重叠">
                    <Switch
                        checked=Signal::derive(move || settings.get().layout.prohibit_overlap)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "layout": { "prohibitOverlap": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="全屏应用时行为" tip="全屏应用覆盖屏幕时桌面小组件的行为" wide=true>
                    <Select
                        options=vec![
                            SelectOption::new("Hide", "隐藏小组件"),
                            SelectOption::new("Pause", "暂停刷新"),
                            SelectOption::new("Keep", "保持运行"),
                        ]
                        value=Signal::derive(move || {
                            let v = settings.get().general.fullscreen_behavior;
                            if v.is_empty() { "Hide".to_string() } else { v }
                        })
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "general": { "fullscreenBehavior": v } }));
                        })
                    />
                </SettingRow>
                <SettingRow label="多显示器网格与布局" wide=true>
                    <Button
                        label="前往多屏管理"
                        icon=IconName::MONITOR
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=on_go_multiscreen
                    />
                </SettingRow>
            </Card>

            // 2. 网络与连接（折叠面板）
            <Disclosure
                title="网络与连接"
                open=Signal::derive(move || net_open.get())
                on_toggle=Callback::new(move |v| net_open.set(v))
            >
            <Card>
                <SettingRow label="HTTP 代理模式" tip="用于天气、新闻与更新检查的网络连接" wide=true>
                    <Select
                        options=vec![
                            SelectOption::new("auto", "自动检测（失败回退直连）"),
                            SelectOption::new("system", "跟随系统代理"),
                            SelectOption::new("direct", "直连（不使用代理）"),
                            SelectOption::new("custom", "自定义代理地址"),
                        ]
                        value=Signal::derive(move || {
                            match settings.get().advanced.http_proxy.as_str() {
                                "auto" | "" => "auto".to_string(),
                                "system" => "system".to_string(),
                                "direct" => "direct".to_string(),
                                _ => "custom".to_string(),
                            }
                        })
                        on_change=Callback::new(move |v: String| {
                            if v != "custom" {
                                patch.run(serde_json::json!({ "advanced": { "httpProxy": v } }));
                            } else {
                                let cur = custom_proxy.get_untracked();
                                let val = if cur.is_empty() { "127.0.0.1:7890".to_string() } else { cur };
                                custom_proxy.set(val.clone());
                                patch.run(serde_json::json!({ "advanced": { "httpProxy": val } }));
                            }
                        })
                    />
                </SettingRow>
                {move || {
                    let hp = settings.get().advanced.http_proxy;
                    let is_custom = !matches!(hp.as_str(), "auto" | "system" | "direct" | "");
                    is_custom.then(|| view! {
                        <SettingRow label="自定义代理地址" wide=true>
                            <Cluster class="l-row--1">
                                <Field
                                    value=Signal::derive(move || custom_proxy.get())
                                    placeholder="127.0.0.1:7890"
                                    on_input=Callback::new(move |v| custom_proxy.set(v))
                                />
                                <Button
                                    label="保存"
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        patch.run(serde_json::json!({ "advanced": { "httpProxy": custom_proxy.get_untracked() } }));
                                    })
                                />
                            </Cluster>
                        </SettingRow>
                    })
                }}
                <SettingRow label="自定义更新源" tip="留空则使用默认 GitHub Releases 地址" wide=true>
                    <Cluster class="l-row--1">
                        <Field
                            value=Signal::derive(move || update_url.get())
                            placeholder="留空使用默认更新源"
                            on_input=Callback::new(move |v| update_url.set(v))
                        />
                        <Button
                            label="保存"
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                patch.run(serde_json::json!({ "advanced": { "updateUrl": update_url.get_untracked() } }));
                            })
                        />
                    </Cluster>
                </SettingRow>
            </Card>
            </Disclosure>

            // 3. 数据与缓存（折叠面板）
            <Disclosure
                title="数据与缓存"
                open=Signal::derive(move || data_open.get())
                on_toggle=Callback::new(move |v| data_open.set(v))
            >
            <Card>
                {move || view! {
                    <Row label="数据目录" hint=settings.get().advanced.data_folder wide=true>
                        <Cluster class="l-row--1">
                            <Button
                                label="打开"
                                icon=IconName::FOLDER_OPEN
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    spawn_local(async move {
                                        let _ = ipc_call::<Value>("system.openFolder", serde_json::json!({ "kind": "data" })).await;
                                    });
                                })
                            />
                        </Cluster>
                    </Row>
                }}
                {move || view! {
                    <Row label="缓存目录" hint=settings.get().advanced.cache_folder wide=true>
                        <Button
                            label="打开"
                            icon=IconName::FOLDER_OPEN
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openFolder", serde_json::json!({ "kind": "cache" })).await;
                                });
                            })
                        />
                    </Row>
                }}
            </Card>
            </Disclosure>

            // 4. 备份与恢复（折叠面板）
            <Disclosure
                title="备份与恢复"
                open=Signal::derive(move || backup_open.get())
                on_toggle=Callback::new(move |v| backup_open.set(v))
            >
            <Card>
                <SettingRow label="配置方案与数据目录" tip="所有配置方案与小组件数据均保存在本地目录，可直接复制备份" wide=true>
                    <Button
                        label="打开配置方案目录"
                        icon=IconName::FOLDER_OPEN
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            spawn_local(async move {
                                let _ = ipc_call::<Value>("system.openFolder", serde_json::json!({ "kind": "profiles" })).await;
                            });
                        })
                    />
                </SettingRow>
            </Card>
            </Disclosure>

            // 5. 托盘图标
            <SectionTitle>"托盘图标"</SectionTitle>
            <Card>
                <SettingRow label="显示系统托盘图标" tip="隐藏后仍可通过桌面小组件右键菜单随时恢复">
                    <Switch
                        checked=Signal::derive(move || settings.get().general.show_tray_icon)
                        on_change=Callback::new(move |v| {
                            patch.run(serde_json::json!({ "general": { "showTrayIcon": v } }));
                        })
                    />
                </SettingRow>
            </Card>
        </Stack>
    }
}

// ============================================================================
// 6. 配置方案 (Profiles) — 1:1 with Profiles.axaml
// ============================================================================
#[component]
pub fn ProfilesPage(
    settings: RwSignal<SettingsSnapshot>,
    on_reload: Callback<()>,
) -> impl IntoView {
    let new_name = RwSignal::new(String::new());

    view! {
        <Stack>
            <SectionTitle>"新建与导入方案"</SectionTitle>
            <Card>
                <SettingRow label="新建配置方案" tip="复制当前桌面布局与外观为新方案，便于在多场景间一键切换" wide=true>
                    <Cluster class="l-row--1">
                        <Field
                            value=Signal::derive(move || new_name.get())
                            placeholder="输入方案名称…"
                            on_input=Callback::new(move |v| new_name.set(v))
                        />
                        <Button
                            label="新建"
                            icon=IconName::PLUS
                            variant=ButtonVariant::Primary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                let n = new_name.get_untracked().trim().to_string();
                                if n.is_empty() { return; }
                                spawn_local(async move {
                                    match ipc_call::<Value>("profiles.create", serde_json::json!({ "name": n, "copyCurrent": true })).await {
                                        Ok(_) => {
                                            new_name.set(String::new());
                                            on_reload.run(());
                                            toast_with(format!("已创建方案「{n}」"), Tone::Success, None);
                                        }
                                        Err(e) => {
                                            toast_with(format!("创建方案失败：{e}"), Tone::Danger, None);
                                        }
                                    }
                                });
                            })
                        />
                        <Button
                            label="打开方案目录"
                            icon=IconName::FOLDER_OPEN
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openFolder", serde_json::json!({ "kind": "profiles" })).await;
                                });
                            })
                        />
                    </Cluster>
                </SettingRow>
            </Card>

            <SectionTitle>"已保存的配置方案"</SectionTitle>
            <Card>
                {move || {
                    let active = settings.get().general.active_profile;
                    let list = settings.get().general.profiles;
                    list.into_iter().map(|name| {
                        let is_active = name == active;
                        let n_sw = name.clone();
                        let n_dup = name.clone();
                        let n_del = name.clone();
                        view! {
                            <Row
                                label=name.clone()
                                hint=if is_active { "当前激活的配置方案" } else { "点击切换以应用此方案" }
                                wide=true
                            >
                                <Cluster class="l-row--1">
                                    {is_active.then(|| view! {
                                        <Badge label="当前" variant=BadgeVariant::Accent />
                                    })}
                                    {(!is_active).then(|| view! {
                                        <Button
                                            label="切换"
                                            variant=ButtonVariant::Primary
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                let target = n_sw.clone();
                                                spawn_local(async move {
                                                    match ipc_call::<Value>("profiles.switch", serde_json::json!({ "name": target })).await {
                                                        Ok(_) => {
                                                            on_reload.run(());
                                                            toast_with(format!("已切换至方案「{target}」"), Tone::Success, None);
                                                        }
                                                        Err(e) => {
                                                            toast_with(format!("切换方案失败：{e}"), Tone::Danger, None);
                                                        }
                                                    }
                                                });
                                            })
                                        />
                                    })}
                                    <Button
                                        label="复制"
                                        icon=IconName::LAYERS
                                        variant=ButtonVariant::Secondary
                                        size=Size::Sm
                                        on_click=Callback::new(move |_| {
                                            let src = n_dup.clone();
                                            let copy_name = format!("{src} 副本");
                                            spawn_local(async move {
                                                match ipc_call::<Value>("profiles.duplicate", serde_json::json!({
                                                    "sourceName": src,
                                                    "newName": copy_name,
                                                })).await {
                                                    Ok(_) => {
                                                        on_reload.run(());
                                                        toast_with(format!("已复制为「{copy_name}」"), Tone::Success, None);
                                                    }
                                                    Err(e) => {
                                                        toast_with(format!("复制方案失败：{e}"), Tone::Danger, None);
                                                    }
                                                }
                                            });
                                        })
                                    />
                                    {(!is_active).then(|| view! {
                                        <Button
                                            label="删除"
                                            icon=IconName::TRASH
                                            variant=ButtonVariant::Danger
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                let target = n_del.clone();
                                                spawn_local(async move {
                                                    match ipc_call::<Value>("profiles.delete", serde_json::json!({ "name": target })).await {
                                                        Ok(_) => {
                                                            on_reload.run(());
                                                            toast_with(format!("已删除方案「{target}」"), Tone::Info, None);
                                                        }
                                                        Err(e) => {
                                                            toast_with(format!("删除方案失败：{e}"), Tone::Danger, None);
                                                        }
                                                    }
                                                });
                                            })
                                        />
                                    })}
                                </Cluster>
                            </Row>
                        }
                    }).collect_view()
                }}
            </Card>
        </Stack>
    }
}

// ============================================================================
// 7. 关于 (About) — 1:1 with About.axaml
// ============================================================================
#[derive(Clone, Debug, Default, serde::Deserialize)]
#[serde(rename_all = "camelCase")]
struct UpdateCheckResultDto {
    #[serde(default)]
    status: String,
    #[serde(default)]
    latest_version: String,
    #[serde(default)]
    settings: Option<SettingsSnapshot>,
}

#[component]
pub fn AboutPage(settings: RwSignal<SettingsSnapshot>) -> impl IntoView {
    let checking_update = RwSignal::new(false);

    let check_update = Callback::new(move |_: ()| {
        if checking_update.get_untracked() {
            return;
        }
        checking_update.set(true);
        spawn_local(async move {
            match ipc_call::<UpdateCheckResultDto>("update.check", serde_json::json!({})).await {
                Ok(res) => {
                    if let Some(next) = res.settings {
                        settings.set(next);
                    }
                    match res.status.as_str() {
                        "UpdateAvailable" => {
                            let msg = if res.latest_version.is_empty() {
                                "发现新版本".to_string()
                            } else {
                                format!("发现新版本 v{}", res.latest_version)
                            };
                            toast_with(msg, Tone::Success, None);
                        }
                        "UpToDate" => {
                            toast_with("已是最新版本", Tone::Success, None);
                        }
                        _ => {
                            toast_with("检查更新失败，请检查网络或代理设置", Tone::Danger, None);
                        }
                    }
                }
                Err(e) => {
                    toast_with(format!("检查更新失败：{e}"), Tone::Danger, None);
                }
            }
            checking_update.set(false);
        });
    });

    view! {
        <Stack>
            <SectionTitle>"应用概览"</SectionTitle>
            <Card>
                <Row
                    label="DeskCanvas"
                    hint="Windows 桌面液态玻璃小组件 · fork of creewick/uWidgets"
                    wide=true
                >
                    <Cluster class="l-row--1">
                        {move || {
                            let v = settings.get().advanced.app_version;
                            let lbl = if v.is_empty() { format!("v{}", env!("CARGO_PKG_VERSION")) } else { format!("v{v}") };
                            view! { <Badge label=lbl variant=BadgeVariant::Accent /> }
                        }}
                        <Badge label="GlassDesign v0.15" variant=BadgeVariant::Neutral />
                    </Cluster>
                </Row>
                <Row
                    label="版本更新"
                    hint="检查是否有新版本，或前往 GitHub 仓库查看发布"
                    wide=true
                >
                    <Cluster class="l-row--2">
                        {move || {
                            let st = settings.get().advanced.last_update_status;
                            if !st.is_empty() {
                                view! { <Badge label=st variant=BadgeVariant::Neutral /> }.into_any()
                            } else {
                                view! { <span /> }.into_any()
                            }
                        }}
                        <Button
                            label="检查更新"
                            icon=IconName::REFRESH_CW
                            variant=ButtonVariant::Primary
                            size=Size::Sm
                            disabled=Signal::derive(move || checking_update.get())
                            on_click=check_update
                        />
                        <Button
                            label="打开 GitHub"
                            icon=IconName::EXTERNAL_LINK
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                spawn_local(async move {
                                    let _ = ipc_call::<Value>("system.openUrl", serde_json::json!({ "url": "repo" })).await;
                                });
                            })
                        />
                    </Cluster>
                </Row>
                <Row
                    label="新手引导"
                    hint="重新体验 DeskCanvas 5.0 首次启动向导"
                    wide=true
                >
                    <Button
                        label="重新打开新手引导"
                        icon=IconName::SPARKLES
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            spawn_local(async move {
                                if let Err(e) = ipc_call::<Value>("onboarding.open", serde_json::json!({})).await {
                                    toast_with(format!("打开引导失败：{e}"), Tone::Danger, None);
                                }
                            });
                        })
                    />
                </Row>
            </Card>

            <SectionTitle>"快捷操作与技巧"</SectionTitle>
            <Card>
                <Row label="快速移动小组件" hint="按住快捷键拖动桌面上的任意小组件" wide=true>
                    <Badge label="Ctrl + 拖动" variant=BadgeVariant::Neutral />
                </Row>
                <Row label="切换组件堆叠" hint="在堆叠容器组件上滚动鼠标滚轮切换子组件" wide=true>
                    <Badge label="滚轮切换" variant=BadgeVariant::Neutral />
                </Row>
            </Card>

            <SectionTitle>"开源与反馈"</SectionTitle>
            <Card>
                <Row label="DeskCanvas 仓库" hint="Genlue/DeskCanvas" wide=true>
                    <Button
                        label="打开 GitHub"
                        icon=IconName::EXTERNAL_LINK
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            spawn_local(async move {
                                let _ = ipc_call::<Value>("system.openUrl", serde_json::json!({ "url": "repo" })).await;
                            });
                        })
                    />
                </Row>
                <Row label="上游项目 uWidgets" hint="creewick/uWidgets" wide=true>
                    <Button
                        label="访问上游仓库"
                        icon=IconName::EXTERNAL_LINK
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            spawn_local(async move {
                                let _ = ipc_call::<Value>("system.openUrl", serde_json::json!({ "url": "upstream" })).await;
                            });
                        })
                    />
                </Row>
                <Row label="问题反馈" hint="提交 Bug 报告或功能建议" wide=true>
                    <Button
                        label="前往 Issues"
                        icon=IconName::INFO
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            spawn_local(async move {
                                let _ = ipc_call::<Value>("system.openUrl", serde_json::json!({ "url": "issues" })).await;
                            });
                        })
                    />
                </Row>
            </Card>
        </Stack>
    }
}
