use std::collections::HashSet;
use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::Deserialize;
use serde_json::{json, Value};

use crate::ipc::{
    close_window, ipc_call, minimize_window, show_window, toggle_maximize_window,
    GalleryCatalogResult, GalleryItemDto, PlaceWidgetResult, ScreensListResult, SettingsSnapshot,
};
use crate::set_shell_theme;
use crate::ui_helpers::{copy_to_clipboard, SettingRow};

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct OnboardingStateDto {
    #[serde(default)]
    is_v4_upgrade: bool,
    #[serde(default)]
    migrated_count: usize,
    #[serde(default)]
    skipped_count: usize,
    #[serde(default)]
    backup_path: String,
    #[serde(default)]
    migrated_items: Vec<String>,
    #[serde(default)]
    skipped_items: Vec<String>,
}

#[derive(Clone, Debug, Default, Deserialize)]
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

#[derive(Clone, Debug, Default, Deserialize)]
struct RegionSearchResultDto {
    #[serde(default)]
    results: Vec<RegionHitDto>,
}

const ACCENT_SWATCHES: &[(&str, &str)] = &[
    ("#007AFF", "晴空蓝"),
    ("#5856D6", "靛青蓝"),
    ("#AF52DE", "紫罗兰"),
    ("#FF2D55", "莓果粉"),
    ("#FF3B30", "珊瑚红"),
    ("#FF9500", "琥珀橙"),
    ("#34C759", "翡翠绿"),
    ("#5AC8FA", "冰川青"),
];

const STEP_LABELS: &[&str] = &[
    "欢迎",
    "外观与材质",
    "语言与城市",
    "桌面组件",
    "快捷键与就绪",
];

fn item_key(item: &GalleryItemDto) -> String {
    format!("{}::{}", item.assembly, item.sub_type)
}

fn is_recommended_widget(item: &GalleryItemDto) -> bool {
    let slug = item.slug.to_lowercase();
    let title = item.title.to_lowercase();
    let st = item.sub_type.to_lowercase();
    [
        "weather-forecast",
        "calendar-month",
        "batteries",
        "notes-folder",
        "clock-i",
        "storage",
    ]
    .iter()
    .any(|kw| slug.contains(kw) || st.contains(kw))
        || [
            "天气预报",
            "月历",
            "电池",
            "备忘录文件夹",
            "时钟",
            "存储",
        ]
        .iter()
        .any(|kw| title.contains(kw))
}

fn pick_recommended_items(items: &[GalleryItemDto]) -> Vec<GalleryItemDto> {
    let mut picked: Vec<GalleryItemDto> = Vec::new();
    let preferred_buckets: &[&[&str]] = &[
        &["weather-forecast", "weatherforecast", "天气预报"],
        &["calendar-month", "calendarmonth", "月历", "日历"],
        &["batteries", "battery", "电池"],
        &["notes-folder", "notesfolder", "note-single", "备忘录"],
        &["clock-i", "clock1", "world-clock", "时钟"],
        &["storage", "存储"],
    ];

    for bucket in preferred_buckets {
        if let Some(hit) = items.iter().find(|it| {
            let k = item_key(it);
            if picked.iter().any(|p| item_key(p) == k) {
                return false;
            }
            let hay = format!(
                "{} {} {}",
                it.slug.to_lowercase(),
                it.sub_type.to_lowercase(),
                it.title.to_lowercase()
            );
            bucket.iter().any(|kw| hay.contains(kw))
        }) {
            picked.push(hit.clone());
        }
    }

    if picked.len() < 6 {
        for it in items {
            if picked.len() >= 6 {
                break;
            }
            let k = item_key(it);
            if !picked.iter().any(|p| item_key(p) == k) && is_recommended_widget(it) {
                picked.push(it.clone());
            }
        }
    }

    if picked.is_empty() {
        picked = items.iter().take(6).cloned().collect();
    }

    picked
}

#[component]
pub fn OnboardingShell(
    on_accent: Callback<Option<String>>,
) -> impl IntoView {
    let step = RwSignal::new(0usize);
    let settings = RwSignal::new(SettingsSnapshot::default());
    let ob_state = RwSignal::new(OnboardingStateDto::default());
    let ob_loaded = RwSignal::new(false);
    let ob_error = RwSignal::new(Option::<String>::None);

    let catalog = RwSignal::new(GalleryCatalogResult::default());
    let screens = RwSignal::new(ScreensListResult::default());
    let gallery_loaded = RwSignal::new(false);
    let gallery_error = RwSignal::new(Option::<String>::None);

    // Step 3: Region search
    let region_query = RwSignal::new(String::new());
    let region_hits = RwSignal::new(Vec::<RegionHitDto>::new());
    let region_searching = RwSignal::new(false);

    // Step 4: Widget placement tracking
    let selected_picks = RwSignal::new(HashSet::<String>::new());
    let placed_keys = RwSignal::new(HashSet::<String>::new());
    let placing_key = RwSignal::new(Option::<String>::None);
    let batch_placing = RwSignal::new(false);
    let batch_summary = RwSignal::new(Option::<(usize, usize)>::None);

    // Step 5: Complete
    let completing = RwSignal::new(false);

    spawn_local(async move {
        if let Ok(s) = ipc_call::<SettingsSnapshot>("settings.get", json!({})).await {
            on_accent.run(s.theme.host_accent_color.clone());
            settings.set(s);
        }

        match ipc_call::<OnboardingStateDto>("onboarding.getState", json!({})).await {
            Ok(st) => {
                ob_state.set(st);
                ob_error.set(None);
            }
            Err(e) => {
                ob_error.set(Some(e));
            }
        }
        ob_loaded.set(true);
        show_window().await;

        if let Ok(sc) = ipc_call::<ScreensListResult>("screens.list", json!({})).await {
            screens.set(sc);
        }

        match ipc_call::<GalleryCatalogResult>("gallery.list", json!({})).await {
            Ok(cat) => {
                let rec = pick_recommended_items(&cat.items);
                let mut defaults = HashSet::new();
                for it in rec {
                    defaults.insert(item_key(&it));
                }
                selected_picks.set(defaults);
                catalog.set(cat);
                gallery_error.set(None);
            }
            Err(e) => {
                gallery_error.set(Some(e));
            }
        }
        gallery_loaded.set(true);
    });

    let patch_settings = Callback::new(move |patch: Value| {
        spawn_local(async move {
            match ipc_call::<SettingsSnapshot>("settings.patch", patch).await {
                Ok(updated) => {
                    on_accent.run(updated.theme.host_accent_color.clone());
                    settings.set(updated);
                }
                Err(e) => {
                    toast_with(format!("保存设置失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let do_region_search = Callback::new(move |_: ()| {
        let q = region_query.get_untracked().trim().to_string();
        if q.is_empty() {
            return;
        }
        region_searching.set(true);
        spawn_local(async move {
            match ipc_call::<RegionSearchResultDto>("region.search", json!({ "query": q })).await {
                Ok(res) => {
                    if res.results.is_empty() {
                        toast_with("未找到匹配城市，请尝试中文或英文地名", Tone::Warning, None);
                    }
                    region_hits.set(res.results);
                }
                Err(e) => {
                    toast_with(format!("地区检索失败：{e}"), Tone::Danger, None);
                }
            }
            region_searching.set(false);
        });
    });

    let place_single = Callback::new(move |item: GalleryItemDto| {
        let key = item_key(&item);
        if placing_key.get_untracked().is_some() || batch_placing.get_untracked() {
            return;
        }
        placing_key.set(Some(key.clone()));
        let sc = screens.get_untracked();
        let target_screen = sc
            .attached
            .iter()
            .find(|s| s.is_primary)
            .or_else(|| sc.attached.first())
            .cloned();
        let dev = target_screen
            .as_ref()
            .map(|s| s.device_name.clone())
            .unwrap_or_default();
        let screen_id = target_screen.and_then(|s| s.config_id);
        let cols = item.default_columns.max(2);
        let rows = item.default_rows.max(2);
        let title = item.title.clone();
        let asm = item.assembly.clone();
        let st = item.sub_type.clone();

        spawn_local(async move {
            let res = ipc_call::<PlaceWidgetResult>(
                "gallery.place",
                json!({
                    "assembly": asm,
                    "subType": st,
                    "columns": cols,
                    "rows": rows,
                    "deviceName": dev,
                    "screenId": screen_id,
                }),
            )
            .await;
            placing_key.set(None);
            match res {
                Ok(r) if r.placed => {
                    placed_keys.update(|set| {
                        set.insert(key);
                    });
                    let sname = r.screen_name.unwrap_or_else(|| "桌面".to_string());
                    toast_with(format!("已将「{title}」添加到 {sname}"), Tone::Success, None);
                }
                Ok(r) => {
                    toast_with(
                        r.error.unwrap_or_else(|| format!("无法放置「{title}」")),
                        Tone::Warning,
                        None,
                    );
                }
                Err(e) => {
                    toast_with(format!("放置「{title}」失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let place_recommended_batch = Callback::new(move |_: ()| {
        if batch_placing.get_untracked() || placing_key.get_untracked().is_some() {
            return;
        }
        let chosen = selected_picks.get_untracked();
        let already = placed_keys.get_untracked();
        let all_items = catalog.get_untracked().items;
        let targets: Vec<GalleryItemDto> = pick_recommended_items(&all_items)
            .into_iter()
            .filter(|it| {
                let k = item_key(it);
                chosen.contains(&k) && !already.contains(&k)
            })
            .collect();

        if targets.is_empty() {
            toast_with("所选组件已全部添加到桌面，或请先勾选至少一个组件", Tone::Info, None);
            return;
        }

        let sc = screens.get_untracked();
        let target_screen = sc
            .attached
            .iter()
            .find(|s| s.is_primary)
            .or_else(|| sc.attached.first())
            .cloned();
        let dev = target_screen
            .as_ref()
            .map(|s| s.device_name.clone())
            .unwrap_or_default();
        let screen_id = target_screen.and_then(|s| s.config_id);

        batch_placing.set(true);
        batch_summary.set(None);
        spawn_local(async move {
            let total = targets.len();
            let mut ok_count = 0usize;
            let mut last_err = Option::<String>::None;
            for item in targets {
                let key = item_key(&item);
                let cols = item.default_columns.max(2);
                let rows = item.default_rows.max(2);
                match ipc_call::<PlaceWidgetResult>(
                    "gallery.place",
                    json!({
                        "assembly": item.assembly,
                        "subType": item.sub_type,
                        "columns": cols,
                        "rows": rows,
                        "deviceName": dev,
                        "screenId": screen_id,
                    }),
                )
                .await
                {
                    Ok(r) if r.placed => {
                        ok_count += 1;
                        placed_keys.update(|set| {
                            set.insert(key);
                        });
                    }
                    Ok(r) => {
                        last_err = r.error.or_else(|| Some(format!("无法放置「{}」", item.title)));
                    }
                    Err(e) => {
                        last_err = Some(e);
                    }
                }
            }
            batch_placing.set(false);
            batch_summary.set(Some((ok_count, total)));
            if ok_count == total {
                toast_with(
                    format!("已成功布置 {ok_count}/{total} 个推荐组件到桌面"),
                    Tone::Success,
                    None,
                );
            } else if ok_count > 0 {
                toast_with(
                    format!(
                        "已布置 {ok_count}/{total} 个组件{}",
                        last_err.map(|e| format!("（部分失败：{e}）")).unwrap_or_default()
                    ),
                    Tone::Warning,
                    None,
                );
            } else {
                toast_with(
                    format!(
                        "布置失败：{}",
                        last_err.unwrap_or_else(|| "未能放置任何组件".to_string())
                    ),
                    Tone::Danger,
                    None,
                );
            }
        });
    });

    let finish_onboarding = Callback::new(move |_: ()| {
        if completing.get_untracked() {
            return;
        }
        completing.set(true);
        spawn_local(async move {
            match ipc_call::<Value>("onboarding.complete", json!({})).await {
                Ok(_) => {
                    close_window().await;
                }
                Err(e) => {
                    completing.set(false);
                    toast_with(format!("完成引导失败：{e}"), Tone::Danger, None);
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
                    <ToolbarTitle title="欢迎使用 DeskCanvas 5.0" subtitle="首次启动与升级向导" />
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        <Badge label=format!("v{}", env!("CARGO_PKG_VERSION")) variant=BadgeVariant::Accent />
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
                <div style="display:flex;flex-direction:column;height:100%;min-height:0;padding-top:var(--toolbar-h, 58px);box-sizing:border-box;">
                    // Step indicator bar
                    <div style="padding:10px 24px 12px;border-bottom:1px solid rgba(128,128,138,0.14);display:flex;align-items:center;gap:8px;flex-wrap:wrap;flex-shrink:0;">
                        {STEP_LABELS.iter().enumerate().map(|(idx, lbl)| {
                            let label = (*lbl).to_string();
                            view! {
                                <button
                                    type="button"
                                    style=move || {
                                        let cur = step.get();
                                        let is_active = cur == idx;
                                        let is_done = idx < cur;
                                        let bg = if is_active {
                                            "color-mix(in srgb, var(--accent) 18%, transparent)"
                                        } else if is_done {
                                            "rgba(128,128,138,0.12)"
                                        } else {
                                            "transparent"
                                        };
                                        let fg = if is_active {
                                            "var(--accent)"
                                        } else if is_done {
                                            "inherit"
                                        } else {
                                            "var(--ink-3, rgba(128,128,138,0.8))"
                                        };
                                        format!(
                                            "display:inline-flex;align-items:center;gap:6px;padding:5px 11px;border-radius:999px;border:1px solid {};background:{bg};color:{fg};font:inherit;font-size:12px;font-weight:{};cursor:pointer;transition:all 140ms ease;",
                                            if is_active { "color-mix(in srgb, var(--accent) 42%, transparent)" } else { "transparent" },
                                            if is_active { "650" } else { "500" }
                                        )
                                    }
                                    on:click=move |_| step.set(idx)
                                >
                                    <span style=move || {
                                        let cur = step.get();
                                        let bg = if idx == cur || idx < cur {
                                            "var(--accent)"
                                        } else {
                                            "rgba(128,128,138,0.28)"
                                        };
                                        let fg = if idx == cur || idx < cur { "#fff" } else { "inherit" };
                                        format!("width:18px;height:18px;border-radius:999px;display:inline-flex;align-items:center;justify-content:center;font-size:10.5px;font-weight:700;background:{bg};color:{fg};")
                                    }>
                                        {move || if idx < step.get() {
                                            view! { <Icon name=IconName::CHECK size=11 /> }.into_any()
                                        } else {
                                            view! { <span>{idx + 1}</span> }.into_any()
                                        }}
                                    </span>
                                    <span>{label}</span>
                                </button>
                                {(idx + 1 < STEP_LABELS.len()).then(|| view! {
                                    <span style="flex:1;min-width:10px;height:1px;background:rgba(128,128,138,0.18);" />
                                })}
                            }
                        }).collect_view()}
                    </div>

                    <div style="flex:1;min-height:0;overflow-y:auto;overscroll-behavior:contain;">
                        <div style="padding:18px 24px 24px;max-width:780px;margin:0 auto;box-sizing:border-box;">
                                <Stack>
                                    {move || match step.get() {
                                        // ── Step 1: Welcome & v4 Upgrade Migration Summary ──
                                        0 => view! {
                                            <Card>
                                                <div style="padding:22px 24px;display:flex;align-items:center;gap:18px;flex-wrap:wrap;">
                                                    <img
                                                        src="/app-icon.ico"
                                                        alt="DeskCanvas"
                                                        style="width:64px;height:64px;border-radius:16px;box-shadow:0 8px 22px rgba(0,0,0,0.20);flex-shrink:0;"
                                                    />
                                                    <div style="flex:1;min-width:220px;">
                                                        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                                                            <h2 style="margin:0;font-size:21px;font-weight:700;letter-spacing:-0.02em;">"欢迎使用 DeskCanvas 5.0"</h2>
                                                            <Badge label="全新架构" variant=BadgeVariant::Accent />
                                                        </div>
                                                        <p style="margin:6px 0 0;font-size:13.5px;opacity:0.78;line-height:1.55;">
                                                            "只需 2 分钟完成外观、地区与首批桌面组件布置，即刻体验全新的桌面液态玻璃工作台。"
                                                        </p>
                                                    </div>
                                                </div>
                                            </Card>

                                            <div style="display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:12px;">
                                                <Card>
                                                    <div style="padding:14px 16px;display:flex;flex-direction:column;gap:6px;">
                                                        <Icon name=IconName::SPARKLES size=20 />
                                                        <div style="font-size:14px;font-weight:650;">"统一液态玻璃引擎"</div>
                                                        <div style="font-size:12px;opacity:0.72;line-height:1.45;">
                                                            "光学折射、棱镜色散与壁纸自适应采样统一调度，清晰通透且低开销。"
                                                        </div>
                                                    </div>
                                                </Card>
                                                <Card>
                                                    <div style="padding:14px 16px;display:flex;flex-direction:column;gap:6px;">
                                                        <Icon name=IconName::APP_WINDOW size=20 />
                                                        <div style="font-size:14px;font-weight:650;">"原生设置与 8 款应用"</div>
                                                        <div style="font-size:12px;opacity:0.72;line-height:1.45;">
                                                            "基于 GlassDesign 打造设置中心与备忘录、提醒、日历、时钟、天气、地图等独立应用。"
                                                        </div>
                                                    </div>
                                                </Card>
                                                <Card>
                                                    <div style="padding:14px 16px;display:flex;flex-direction:column;gap:6px;">
                                                        <Icon name=IconName::LAYOUT_GRID size=20 />
                                                        <div style="font-size:14px;font-weight:650;">"31 款重制桌面组件"</div>
                                                        <div style="font-size:12px;opacity:0.72;line-height:1.45;">
                                                            "覆盖时钟、天气、日历、系统状态、效率工具与容器，支持多尺寸与实时配置。"
                                                        </div>
                                                    </div>
                                                </Card>
                                            </div>

                                            {move || {
                                                if !ob_loaded.get() {
                                                    return view! { <span /> }.into_any();
                                                }
                                                if let Some(err) = ob_error.get() {
                                                    return view! {
                                                        <InlineMessage
                                                            tone=Tone::Warning
                                                            title="暂未读取到迁移状态"
                                                            description=format!("可继续进行首次设置（{err}）")
                                                        />
                                                    }.into_any();
                                                }
                                                let st = ob_state.get();
                                                if !st.is_v4_upgrade {
                                                    return view! { <span /> }.into_any();
                                                }
                                                let migrated_n = st.migrated_count;
                                                let skipped_n = st.skipped_count;
                                                let backup = st.backup_path.clone();
                                                let m_items = st.migrated_items.clone();
                                                let s_items = st.skipped_items.clone();
                                                let m_open = RwSignal::new(false);
                                                let s_open = RwSignal::new(false);
                                                view! {
                                                    <SectionTitle>"从旧版本升级迁移摘要"</SectionTitle>
                                                    <InlineMessage
                                                        tone=Tone::Success
                                                        title=format!("已安全迁移 {migrated_n} 项数据，跳过 {skipped_n} 项")
                                                        description="你的原有配置已先完整备份，随时可以核对或回溯。"
                                                    />
                                                    <Card>
                                                        <SettingRow label="已迁移项目" wide=true>
                                                            <Badge label=format!("{migrated_n} 项") variant=BadgeVariant::Accent />
                                                        </SettingRow>
                                                        <SettingRow label="已跳过项目" wide=true>
                                                            <Badge
                                                                label=format!("{skipped_n} 项")
                                                                variant={if skipped_n > 0 { BadgeVariant::Danger } else { BadgeVariant::Neutral }}
                                                            />
                                                        </SettingRow>
                                                        {(!backup.is_empty()).then(|| {
                                                            let backup_copy = backup.clone();
                                                            view! {
                                                                <SettingRow label="原始数据备份位置" wide=true>
                                                                    <Cluster class="l-row--1">
                                                                        <span style="font-size:11.5px;opacity:0.76;max-width:300px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-family:ui-monospace,Consolas,monospace;" title=backup.clone()>
                                                                            {backup.clone()}
                                                                        </span>
                                                                        <Button
                                                                            label="复制路径"
                                                                            icon=IconName::COPY
                                                                            variant=ButtonVariant::Secondary
                                                                            size=Size::Sm
                                                                            on_click=Callback::new(move |_| {
                                                                                if copy_to_clipboard(&backup_copy) {
                                                                                    toast_with("已复制备份路径", Tone::Success, None);
                                                                                } else {
                                                                                    toast_with("复制失败，请手动选中路径", Tone::Warning, None);
                                                                                }
                                                                            })
                                                                        />
                                                                    </Cluster>
                                                                </SettingRow>
                                                            }
                                                        })}
                                                    </Card>
                                                    {(!m_items.is_empty()).then(|| view! {
                                                        <Disclosure
                                                            title=format!("查看已迁移明细（{}）", m_items.len())
                                                            open=Signal::derive(move || m_open.get())
                                                            on_toggle=Callback::new(move |v| m_open.set(v))
                                                        >
                                                            <Card>
                                                                <div style="padding:10px 14px;display:flex;flex-direction:column;gap:4px;font-size:12px;">
                                                                    {m_items.into_iter().map(|it| view! {
                                                                        <div style="display:flex;align-items:center;gap:6px;">
                                                                            <Icon name=IconName::CIRCLE_CHECK size=13 />
                                                                            <span>{it}</span>
                                                                        </div>
                                                                    }).collect_view()}
                                                                </div>
                                                            </Card>
                                                        </Disclosure>
                                                    })}
                                                    {(!s_items.is_empty()).then(|| view! {
                                                        <Disclosure
                                                            title=format!("查看已跳过明细（{}）", s_items.len())
                                                            open=Signal::derive(move || s_open.get())
                                                            on_toggle=Callback::new(move |v| s_open.set(v))
                                                        >
                                                            <Card>
                                                                <div style="padding:10px 14px;display:flex;flex-direction:column;gap:4px;font-size:12px;">
                                                                    {s_items.into_iter().map(|it| view! {
                                                                        <div style="display:flex;align-items:center;gap:6px;">
                                                                            <Icon name=IconName::TRIANGLE_ALERT size=13 />
                                                                            <span>{it}</span>
                                                                        </div>
                                                                    }).collect_view()}
                                                                </div>
                                                            </Card>
                                                        </Disclosure>
                                                    })}
                                                }.into_any()
                                            }}
                                        }.into_any(),

                                        // ── Step 2: Appearance & Material ──
                                        1 => view! {
                                            <SectionTitle>"外观与材质"</SectionTitle>
                                            <InlineMessage
                                                tone=Tone::Info
                                                title="实时生效预览"
                                                description="下方选项会立即应用到桌面小组件与宿主界面，可随时在「设置 → 外观」中微调。"
                                            />
                                            <Card>
                                                <SettingRow label="桌面组件明暗模式" tip="控制桌面小组件的浅色或深色外观" wide=true>
                                                    <Segmented
                                                        options=vec![
                                                            SegmentedOption::new("system", "跟随系统"),
                                                            SegmentedOption::new("light", "浅色"),
                                                            SegmentedOption::new("dark", "深色"),
                                                            SegmentedOption::new("auto", "自动"),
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
                                                            patch_settings.run(json!({ "theme": { "themeMode": v } }));
                                                        })
                                                    />
                                                </SettingRow>
                                                <SettingRow label="小组件材质样式" tip="清透为单色液态玻璃；着色为统一色调玻璃；全彩保留原始色彩" wide=true>
                                                    <Segmented
                                                        options=vec![
                                                            SegmentedOption::new("Clear", "液态玻璃 Clear"),
                                                            SegmentedOption::new("Tinted", "着色 Tinted"),
                                                            SegmentedOption::new("FullColor", "全彩 FullColor"),
                                                        ]
                                                        value=Signal::derive(move || {
                                                            let ws = settings.get().theme.widget_style;
                                                            if ws.is_empty() { "FullColor".to_string() } else { ws }
                                                        })
                                                        on_change=Callback::new(move |v: String| {
                                                            patch_settings.run(json!({ "theme": { "widgetStyle": v } }));
                                                        })
                                                    />
                                                </SettingRow>
                                                <SettingRow label="强调色" tip="作用于设置窗口、原生应用按钮与选中态" wide=true>
                                                    <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                                                        {ACCENT_SWATCHES.iter().map(|&(hex, name)| {
                                                            let h_cmp = hex.to_string();
                                                            let h_set = hex.to_string();
                                                            view! {
                                                                <button
                                                                    type="button"
                                                                    title=name
                                                                    class="dc-color-swatch"
                                                                    class:is-active=move || {
                                                                        settings.get().theme.host_accent_color
                                                                            .as_deref()
                                                                            .unwrap_or("#007AFF")
                                                                            .eq_ignore_ascii_case(&h_cmp)
                                                                    }
                                                                    style=format!("background:{hex};")
                                                                    on:click=move |_| {
                                                                        patch_settings.run(json!({ "theme": { "hostAccentColor": h_set.clone() } }));
                                                                    }
                                                                />
                                                            }
                                                        }).collect_view()}
                                                        <ColorWell
                                                            value=Signal::derive(move || {
                                                                settings.get().theme.host_accent_color.unwrap_or_else(|| "#007AFF".to_string())
                                                            })
                                                            show_hex=true
                                                            on_change=Callback::new(move |hex: String| {
                                                                patch_settings.run(json!({ "theme": { "hostAccentColor": hex } }));
                                                            })
                                                        />
                                                    </div>
                                                </SettingRow>
                                            </Card>
                                        }.into_any(),

                                        // ── Step 3: Language & Default City ──
                                        2 => view! {
                                            <SectionTitle>"语言与默认城市"</SectionTitle>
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
                                                        on_change=Callback::new(move |v: String| {
                                                            patch_settings.run(json!({ "region": { "language": v } }));
                                                        })
                                                    />
                                                </SettingRow>
                                            </Card>

                                            <SectionTitle>"默认城市（天气、日出日落、地图、日历）"</SectionTitle>
                                            <Card>
                                                <SettingRow label="当前默认地区" wide=true>
                                                    <Cluster class="l-row--2">
                                                        {move || {
                                                            let r = settings.get().region.default_region_name;
                                                            if r.is_empty() {
                                                                view! { <Badge label="未设置（可跳过）" variant=BadgeVariant::Neutral /> }.into_any()
                                                            } else {
                                                                view! { <Badge label=r variant=BadgeVariant::Accent /> }.into_any()
                                                            }
                                                        }}
                                                        {move || (!settings.get().region.default_region_name.is_empty()).then(|| view! {
                                                            <Button
                                                                label="清除"
                                                                variant=ButtonVariant::Plain
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| {
                                                                    spawn_local(async move {
                                                                        match ipc_call::<SettingsSnapshot>("region.clearDefault", json!({})).await {
                                                                            Ok(updated) => {
                                                                                settings.set(updated);
                                                                                toast_with("已清除默认地区", Tone::Info, None);
                                                                            }
                                                                            Err(e) => {
                                                                                toast_with(format!("清除失败：{e}"), Tone::Danger, None);
                                                                            }
                                                                        }
                                                                    });
                                                                })
                                                            />
                                                        })}
                                                    </Cluster>
                                                </SettingRow>
                                                <div style="padding:10px 16px 14px;border-top:1px solid rgba(128,128,138,0.14);display:flex;flex-direction:column;gap:10px;">
                                                    <Cluster class="l-row--2">
                                                        <SearchField
                                                            value=Signal::derive(move || region_query.get())
                                                            placeholder="输入城市名（如：上海、北京、成都、Tokyo）…"
                                                            width=340
                                                            on_input=Callback::new(move |v| region_query.set(v))
                                                        />
                                                        {move || {
                                                            let busy = region_searching.get();
                                                            view! {
                                                                <Button
                                                                    label=if busy { "检索中…" } else { "搜索城市" }
                                                                    icon=IconName::SEARCH
                                                                    variant=ButtonVariant::Primary
                                                                    size=Size::Sm
                                                                    disabled=busy
                                                                    on_click=Callback::new(move |_| do_region_search.run(()))
                                                                />
                                                            }
                                                        }}
                                                    </Cluster>
                                                    {move || {
                                                        let hits = region_hits.get();
                                                        if hits.is_empty() {
                                                            return view! {
                                                                <div style="font-size:12px;opacity:0.62;">
                                                                    "暂未搜索。你也可以点击下方「跳过此步」，稍后在「设置 → 常规」中随时修改。"
                                                                </div>
                                                            }.into_any();
                                                        }
                                                        view! {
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
                                                                                        json!({ "name": name_req, "latitude": lat, "longitude": lon }),
                                                                                    ).await {
                                                                                        Ok(updated) => {
                                                                                            settings.set(updated);
                                                                                            region_hits.set(Vec::new());
                                                                                            toast_with(format!("已将默认城市设为「{name_req}」"), Tone::Success, None);
                                                                                        }
                                                                                        Err(e) => {
                                                                                            toast_with(format!("设置默认城市失败：{e}"), Tone::Danger, None);
                                                                                        }
                                                                                    }
                                                                                });
                                                                            })
                                                                        />
                                                                    }
                                                                }).collect_view()}
                                                            </div>
                                                        }.into_any()
                                                    }}
                                                </div>
                                            </Card>
                                        }.into_any(),

                                        // ── Step 4: Pick Widgets ──
                                        3 => view! {
                                            <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;">
                                                <SectionTitle>"挑选桌面组件上桌"</SectionTitle>
                                                <Cluster class="l-row--1">
                                                    {move || batch_summary.get().map(|(ok, total)| view! {
                                                        <Badge
                                                            label=format!("已布置 {ok}/{total}")
                                                            variant={if ok == total { BadgeVariant::Accent } else { BadgeVariant::Danger }}
                                                        />
                                                    })}
                                                    {move || {
                                                        let is_batch = batch_placing.get();
                                                        let is_dis = is_batch || !gallery_loaded.get();
                                                        view! {
                                                            <Button
                                                                label=if is_batch { "正在布置…" } else { "一键布置推荐组合" }
                                                                icon=IconName::SPARKLES
                                                                variant=ButtonVariant::Primary
                                                                size=Size::Sm
                                                                disabled=is_dis
                                                                on_click=place_recommended_batch
                                                            />
                                                        }
                                                    }}
                                                </Cluster>
                                            </div>
                                            {move || {
                                                if !gallery_loaded.get() {
                                                    return view! {
                                                        <Card><div style="padding:32px;text-align:center;opacity:0.65;">"正在加载组件库预览…"</div></Card>
                                                    }.into_any();
                                                }
                                                if let Some(err) = gallery_error.get() {
                                                    return view! {
                                                        <InlineMessage
                                                            tone=Tone::Danger
                                                            title="无法加载组件库"
                                                            description=err
                                                        />
                                                    }.into_any();
                                                }
                                                let picks = pick_recommended_items(&catalog.get().items);
                                                if picks.is_empty() {
                                                    return view! {
                                                        <Card>
                                                            <Empty
                                                                icon=IconName::LAYOUT_GRID
                                                                title="暂未扫描到可用组件"
                                                                desc="你可以跳过此步，稍后在主界面「小组件库」中添加。"
                                                            />
                                                        </Card>
                                                    }.into_any();
                                                }
                                                view! {
                                                    <div style="display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:12px;">
                                                        {picks.into_iter().map(|item| {
                                                            let k = item_key(&item);
                                                            let k_sel = k.clone();
                                                            let k_tog = k.clone();
                                                            let k_pl = k.clone();
                                                            let k_busy = k.clone();
                                                            let it_place = item.clone();
                                                            let preview = if item.preview_file.is_empty() {
                                                                item.spans.first().map(|s| s.preview_file.clone()).unwrap_or_default()
                                                            } else {
                                                                item.preview_file.clone()
                                                            };
                                                            view! {
                                                                <Card>
                                                                    <div style="padding:11px;display:flex;flex-direction:column;gap:8px;height:100%;box-sizing:border-box;">
                                                                        <div style="height:106px;border-radius:10px;background:color-mix(in srgb, var(--c-fg) 4%, transparent);display:flex;align-items:center;justify-content:center;overflow:hidden;padding:6px;">
                                                                            {(!preview.is_empty()).then(|| view! {
                                                                                <img
                                                                                    src=format!("previews/{preview}")
                                                                                    alt=item.title.clone()
                                                                                    loading="lazy"
                                                                                    style="max-width:100%;max-height:100%;object-fit:contain;border-radius:8px;"
                                                                                />
                                                                            })}
                                                                        </div>
                                                                        <div style="display:flex;align-items:center;justify-content:space-between;gap:6px;">
                                                                            <div style="min-width:0;">
                                                                                <div style="font-size:13px;font-weight:650;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{item.title.clone()}</div>
                                                                                <div style="font-size:11px;opacity:0.62;">{format!("{}×{}", item.default_columns.max(2), item.default_rows.max(2))}</div>
                                                                            </div>
                                                                            {move || {
                                                                                let is_sel = selected_picks.get().contains(&k_sel);
                                                                                let k_t = k_tog.clone();
                                                                                view! {
                                                                                    <Chip
                                                                                        label=if is_sel { "已选" } else { "选择" }
                                                                                        size=Size::Sm
                                                                                        selected=is_sel
                                                                                        on_click=Callback::new(move |_| {
                                                                                            selected_picks.update(|set| {
                                                                                                if !set.insert(k_t.clone()) {
                                                                                                    set.remove(&k_t);
                                                                                                }
                                                                                            });
                                                                                        })
                                                                                    />
                                                                                }
                                                                            }}
                                                                        </div>
                                                                        <div style="margin-top:auto;">
                                                                            {move || {
                                                                                let is_placed = placed_keys.get().contains(&k_pl);
                                                                                let is_busy = placing_key.get().as_deref() == Some(k_busy.as_str());
                                                                                if is_placed {
                                                                                    view! {
                                                                                        <Button
                                                                                            label="已添加到桌面"
                                                                                            icon=IconName::CHECK
                                                                                            variant=ButtonVariant::Secondary
                                                                                            size=Size::Sm
                                                                                            disabled=true
                                                                                        />
                                                                                    }.into_any()
                                                                                } else {
                                                                                    let it = it_place.clone();
                                                                                    view! {
                                                                                        <Button
                                                                                            label=if is_busy { "添加中…" } else { "添加到桌面" }
                                                                                            icon=IconName::PLUS
                                                                                            variant=ButtonVariant::Tonal
                                                                                            size=Size::Sm
                                                                                            disabled=is_busy || batch_placing.get()
                                                                                            on_click=Callback::new(move |_| place_single.run(it.clone()))
                                                                                        />
                                                                                    }.into_any()
                                                                                }
                                                                            }}
                                                                        </div>
                                                                    </div>
                                                                </Card>
                                                            }
                                                        }).collect_view()}
                                                    </div>
                                                }.into_any()
                                            }}
                                        }.into_any(),

                                        // ── Step 5: Shortcuts & Ready ──
                                        _ => view! {
                                            <SectionTitle>"启动与托盘"</SectionTitle>
                                            <Card>
                                                <SettingRow label="开机自动启动" tip="登录 Windows 时自动运行 DeskCanvas">
                                                    <Switch
                                                        checked=Signal::derive(move || settings.get().general.run_on_startup)
                                                        on_change=Callback::new(move |v| {
                                                            patch_settings.run(json!({ "general": { "runOnStartup": v } }));
                                                        })
                                                    />
                                                </SettingRow>
                                                <SettingRow label="显示系统托盘图标" tip="方便快速打开设置、组件库与原生应用">
                                                    <Switch
                                                        checked=Signal::derive(move || settings.get().general.show_tray_icon)
                                                        on_change=Callback::new(move |v| {
                                                            patch_settings.run(json!({ "general": { "showTrayIcon": v } }));
                                                        })
                                                    />
                                                </SettingRow>
                                            </Card>

                                            <SectionTitle>"常用快捷键与手势"</SectionTitle>
                                            <Card>
                                                                                <SettingRow label="聚光灯启动台" tip="快速启动应用或切换桌面功能" wide=true>
                                                    <Badge
                                                        label={let s = settings.get().launcher.hotkey; if s.trim().is_empty() { "Alt+Space".to_string() } else { s }}
                                                        variant=BadgeVariant::Accent
                                                    />
                                                </SettingRow>
                                                <SettingRow label="聚光灯搜索栏" tip="直接以搜索模式唤出" wide=true>
                                                    <Badge
                                                        label={let s = settings.get().launcher.search_hotkey; if s.trim().is_empty() { "Alt+Shift+Space".to_string() } else { s }}
                                                        variant=BadgeVariant::Neutral
                                                    />
                                                </SettingRow>
                                                <SettingRow label="快速移动桌面组件" wide=true>
                                                    <Badge label="Ctrl + 拖动" variant=BadgeVariant::Neutral />
                                                </SettingRow>
                                                <SettingRow label="切换堆叠容器组件" wide=true>
                                                    <Badge label="滚轮切换" variant=BadgeVariant::Neutral />
                                                </SettingRow>
                                            </Card>

                                            <InlineMessage
                                                tone=Tone::Success
                                                title="一切就绪"
                                                description="点击下方「开始使用 DeskCanvas 5.0」完成向导并开始探索。"
                                            />
                                        }.into_any(),
                                    }}
                                </Stack>
                            </div>
                    </div>

                    // Bottom wizard navigation bar
                    <div style="padding:12px 24px;border-top:1px solid rgba(128,128,138,0.14);display:flex;align-items:center;justify-content:space-between;gap:12px;flex-shrink:0;">
                        <div>
                            {move || {
                                let cur = step.get();
                                (cur > 0).then(|| view! {
                                    <Button
                                        label="上一步"
                                        icon=IconName::ARROW_LEFT
                                        variant=ButtonVariant::Secondary
                                        size=Size::Sm
                                        on_click=Callback::new(move |_| step.update(|s| *s = s.saturating_sub(1)))
                                    />
                                })
                            }}
                        </div>
                        <Cluster class="l-row--1">
                            {move || {
                                let cur = step.get();
                                (cur >= 1 && cur <= 3).then(|| view! {
                                    <Button
                                        label="跳过此步"
                                        variant=ButtonVariant::Plain
                                        size=Size::Sm
                                        on_click=Callback::new(move |_| step.update(|s| *s = (*s + 1).min(4)))
                                    />
                                })
                            }}
                            {move || {
                                let cur = step.get();
                                if cur < 4 {
                                    view! {
                                        <Button
                                            label="下一步"
                                            icon=IconName::ARROW_RIGHT
                                            variant=ButtonVariant::Primary
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| step.update(|s| *s = (*s + 1).min(4)))
                                        />
                                    }.into_any()
                                } else {
                                    view! {
                                        <Button
                                            label=if completing.get() { "正在进入…" } else { "开始使用 DeskCanvas 5.0" }
                                            icon=IconName::CHECK
                                            variant=ButtonVariant::Primary
                                            size=Size::Sm
                                            disabled=completing.get()
                                            on_click=finish_onboarding
                                        />
                                    }.into_any()
                                }
                            }}
                        </Cluster>
                    </div>
                </div>
            </Main>
        </AppShell>
    }
}
