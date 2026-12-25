use std::collections::{HashMap, HashSet};
use leptos::prelude::*;
use leptos::task::spawn_local;
use glass_design::prelude::*;

use crate::ipc::{
    ipc_call, GalleryCatalogResult, GalleryItemDto, GallerySpanDto, PlaceWidgetResult,
    ScreensListResult,
};

#[component]
pub fn GalleryPage(
    catalog: RwSignal<GalleryCatalogResult>,
    screens: RwSignal<ScreensListResult>,
    active_category: RwSignal<String>,
    on_placed: Callback<()>,
) -> impl IntoView {
    let search_query = RwSignal::new(String::new());
    let selected_screen = RwSignal::new(String::new());
    let span_indices = RwSignal::new(HashMap::<String, usize>::new());
    let expanded_cats = RwSignal::new(HashSet::<String>::new());

    // The screens signal is shared with the shell and may predate a display hot-plug
    // (e.g. a remote-control virtual screen disappearing). Re-read it whenever the
    // gallery mounts so placement never targets a screen that is no longer attached.
    {
        let screens = screens;
        spawn_local(async move {
            if let Ok(sc) = ipc_call::<ScreensListResult>("screens.refresh", serde_json::json!({})).await {
                screens.set(sc);
            }
        });
    }

    // Reconcile the selection with the current attached list: a display can vanish
    // while the page is open (virtual screen / unplugged monitor), leaving a stale
    // device name selected that the dropdown no longer offers and placement cannot
    // resolve. Fall back to the primary (or first) attached screen.
    Effect::new(move |_| {
        let sc = screens.get();
        if sc.attached.is_empty() {
            return;
        }
        let current = selected_screen.get_untracked();
        let still_attached = !current.is_empty()
            && sc.attached.iter().any(|s| s.device_name == current);
        if still_attached {
            return;
        }
        let preferred = sc
            .attached
            .iter()
            .find(|s| s.is_primary)
            .or_else(|| sc.attached.first())
            .map(|s| s.device_name.clone())
            .unwrap_or_default();
        if !preferred.is_empty() {
            selected_screen.set(preferred);
        }
    });

    let filtered_items = Signal::derive(move || {
        let cat = active_category.get();
        let q = search_query.get().trim().to_lowercase();
        catalog
            .get()
            .items
            .into_iter()
            .filter(|item| {
                let cat_ok = cat == "all" || item.category == cat;
                let q_ok = q.is_empty()
                    || item.title.to_lowercase().contains(&q)
                    || item.category_label.to_lowercase().contains(&q)
                    || item.sub_type.to_lowercase().contains(&q);
                cat_ok && q_ok
            })
            .collect::<Vec<_>>()
    });

    view! {
        <Stack>
            <StickyBar sticky=true>
                <Cluster class="l-row--2">
                    <SearchField
                        value=Signal::derive(move || search_query.get())
                        placeholder="搜索小组件名称或分类…"
                        width=220
                        on_input=Callback::new(move |v| search_query.set(v))
                    />
                    {move || {
                        let att = screens.get().attached;
                        if att.is_empty() {
                            view! { <Badge label="未检测到显示器" variant=BadgeVariant::Neutral /> }.into_any()
                        } else {
                            let opts: Vec<SelectOption> = att
                                .iter()
                                .map(|s| {
                                    let suffix = if s.is_primary { "（主屏）" } else { "" };
                                    SelectOption::new(
                                        s.device_name.clone(),
                                        format!("{} {}×{}{}", s.display_name, s.width, s.height, suffix),
                                    )
                                })
                                .collect();
                            view! {
                                <Select
                                    options=opts
                                    width=220
                                    value=Signal::derive(move || selected_screen.get())
                                    on_change=Callback::new(move |v| selected_screen.set(v))
                                />
                            }.into_any()
                        }
                    }}
                    <Button
                        label="刷新"
                        icon=IconName::REFRESH_CW
                        variant=ButtonVariant::Plain
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            spawn_local(async move {
                                let cat_res = ipc_call::<GalleryCatalogResult>("gallery.list", serde_json::json!({})).await;
                                let sc_res = ipc_call::<ScreensListResult>("screens.refresh", serde_json::json!({})).await;
                                let mut errs = Vec::new();
                                match cat_res {
                                    Ok(cat) => catalog.set(cat),
                                    Err(e) => errs.push(format!("组件库：{e}")),
                                }
                                match sc_res {
                                    Ok(sc) => screens.set(sc),
                                    Err(e) => errs.push(format!("显示器：{e}")),
                                }
                                if errs.is_empty() {
                                    toast_with("组件库与显示器状态已刷新", Tone::Info, None);
                                } else {
                                    toast_with(format!("刷新失败（{}）", errs.join("；")), Tone::Danger, None);
                                }
                            });
                        })
                    />
                </Cluster>
            </StickyBar>

            <Cluster class="l-row--2" >
                <Chip
                    label="全部组件"
                    selected=Signal::derive(move || active_category.get() == "all")
                    on_click=Callback::new(move |_| active_category.set("all".to_string()))
                />
                {move || {
                    catalog
                        .get()
                        .categories
                        .into_iter()
                        .map(|cat| {
                            let key = cat.key.clone();
                            let key_sel = cat.key.clone();
                            view! {
                                <Chip
                                    label=cat.label
                                    selected=Signal::derive(move || active_category.get() == key_sel)
                                    on_click=Callback::new(move |_| active_category.set(key.clone()))
                                />
                            }
                        })
                        .collect_view()
                }}
            </Cluster>

            {move || {
                let items = filtered_items.get();
                let is_all = active_category.get() == "all";
                let has_query = !search_query.get().trim().is_empty();

                if items.is_empty() {
                    view! {
                        <Empty
                            icon=IconName::LAYOUT_GRID
                            title="未找到匹配的小组件"
                            desc="尝试更换搜索词或切换左侧分类；也可点击上方刷新重新扫描 Widgets 目录。"
                        />
                    }.into_any()
                } else if is_all && !has_query {
                    // 按组件分类折叠展示，避免大量同类组件平铺成过长列表
                    let cats = catalog.get().categories;
                    let mut grouped: Vec<(String, String, Vec<GalleryItemDto>)> = Vec::new();
                    for cat in &cats {
                        let cat_items: Vec<GalleryItemDto> = items
                            .iter()
                            .filter(|it| it.category == cat.key)
                            .cloned()
                            .collect();
                        if !cat_items.is_empty() {
                            grouped.push((cat.key.clone(), cat.label.clone(), cat_items));
                        }
                    }
                    // 兜底：若存在未出现在 categories 列表中的分类
                    let known: HashSet<String> = cats.iter().map(|c| c.key.clone()).collect();
                    let leftovers: Vec<GalleryItemDto> = items
                        .iter()
                        .filter(|it| !known.contains(&it.category))
                        .cloned()
                        .collect();
                    if !leftovers.is_empty() {
                        grouped.push(("other".to_string(), "其他组件".to_string(), leftovers));
                    }

                    view! {
                        <Stack>
                            {grouped.into_iter().map(|(cat_key, cat_label, cat_items)| {
                                let key_open = cat_key.clone();
                                let key_toggle = cat_key.clone();
                                let count_hint = format!("{} 个组件", cat_items.len());
                                view! {
                                    <Disclosure
                                        title=cat_label
                                        hint=count_hint
                                        open=Signal::derive(move || expanded_cats.get().contains(&key_open))
                                        on_toggle=Callback::new(move |is_open| {
                                            expanded_cats.update(|set| {
                                                if is_open {
                                                    set.insert(key_toggle.clone());
                                                } else {
                                                    set.remove(&key_toggle);
                                                }
                                            });
                                        })
                                    >
                                        <div style="width:100%;box-sizing:border-box;display:grid;grid-template-columns:repeat(auto-fill,minmax(248px,1fr));gap:14px;align-items:stretch;">
                                            {cat_items.into_iter().map(|item| {
                                                view! {
                                                    <GalleryWidgetCard
                                                        item=item
                                                        span_indices=span_indices
                                                        selected_screen=selected_screen
                                                        screens=screens
                                                        on_placed=on_placed
                                                    />
                                                }
                                            }).collect_view()}
                                        </div>
                                    </Disclosure>
                                }
                            }).collect_view()}
                        </Stack>
                    }.into_any()
                } else {
                    view! {
                        <div style="width:100%;box-sizing:border-box;display:grid;grid-template-columns:repeat(auto-fill,minmax(248px,1fr));gap:14px;align-items:stretch;">
                            {items.into_iter().map(|item| {
                                view! {
                                    <GalleryWidgetCard
                                        item=item
                                        span_indices=span_indices
                                        selected_screen=selected_screen
                                        screens=screens
                                        on_placed=on_placed
                                    />
                                }
                            }).collect_view()}
                        </div>
                    }.into_any()
                }
            }}
        </Stack>
    }
}

#[component]
fn GalleryWidgetCard(
    item: GalleryItemDto,
    span_indices: RwSignal<HashMap<String, usize>>,
    selected_screen: RwSignal<String>,
    screens: RwSignal<ScreensListResult>,
    on_placed: Callback<()>,
) -> impl IntoView {
    let key = format!("{}::{}", item.assembly, item.sub_type);
    let spans = if item.spans.is_empty() {
        vec![GallerySpanDto {
            columns: item.default_columns.max(1),
            rows: item.default_rows.max(1),
            label: format!("{}×{}", item.default_columns.max(1), item.default_rows.max(1)),
            preview_file: item.preview_file.clone(),
        }]
    } else {
        item.spans.clone()
    };

    let key_for_idx = key.clone();
    let spans_for_preview = spans.clone();
    let active_span = Signal::derive(move || {
        let idx = span_indices.get().get(&key_for_idx).copied().unwrap_or(0);
        spans_for_preview
            .get(idx)
            .cloned()
            .unwrap_or_else(|| spans_for_preview[0].clone())
    });

    let placing = RwSignal::new(false);
    let assembly = item.assembly.clone();
    let sub_type = item.sub_type.clone();
    let title_for_toast = item.title.clone();

    let do_place = Callback::new(move |_| {
        if placing.get_untracked() {
            return;
        }
        placing.set(true);
        let sp = active_span.get_untracked();
        let dev = selected_screen.get_untracked();
        let screen_id = screens
            .get_untracked()
            .attached
            .into_iter()
            .find(|s| s.device_name == dev)
            .and_then(|s| s.config_id);
        let asm = assembly.clone();
        let st = sub_type.clone();
        let tname = title_for_toast.clone();

        spawn_local(async move {
            let res = ipc_call::<PlaceWidgetResult>(
                "gallery.place",
                serde_json::json!({
                    "assembly": asm,
                    "subType": st,
                    "columns": sp.columns,
                    "rows": sp.rows,
                    "deviceName": dev,
                    "screenId": screen_id,
                }),
            )
            .await;
            placing.set(false);
            match res {
                Ok(r) if r.placed => {
                    let sname = r.screen_name.unwrap_or_else(|| "桌面".to_string());
                    toast_with(
                        format!("已将「{tname}」({}×{}) 放置到 {sname}", sp.columns, sp.rows),
                        Tone::Success,
                        None,
                    );
                    on_placed.run(());
                }
                Ok(r) => {
                    toast_with(
                        r.error.unwrap_or_else(|| "无法放置组件".to_string()),
                        Tone::Warning,
                        None,
                    );
                }
                Err(e) => {
                    toast_with(format!("放置失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let spans_for_chips = spans.clone();
    let key_for_chips = key.clone();

    view! {
        <div style="min-width:0;display:flex;height:100%;">
            <Card class="l-fill">
                <div style="display:flex;flex-direction:column;height:100%;gap:10px;padding:12px;min-width:0;box-sizing:border-box;">
                    <div style="height:152px;border-radius:calc(var(--r-md) - 8px);background:color-mix(in srgb,var(--c-fg) 4%,transparent);display:flex;align-items:center;justify-content:center;overflow:hidden;padding:6px;box-sizing:border-box;">
                        <img
                            src=move || format!("previews/{}", active_span.get().preview_file)
                            alt=item.title.clone()
                            loading="lazy"
                            style="max-width:100%;max-height:100%;object-fit:contain;border-radius:10px;filter:drop-shadow(0 6px 14px rgba(0,0,0,0.18));"
                        />
                    </div>

                    <div style="min-width:0;">
                        <div style="font-weight:600;font-size:14px;line-height:1.3;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                            {item.title.clone()}
                        </div>
                        <div style="font-size:11.5px;opacity:0.62;margin-top:2px;">
                            {item.category_label.clone()}
                        </div>
                    </div>

                    <div style="min-height:28px;display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                        {spans_for_chips.into_iter().enumerate().map(|(i, sp)| {
                            let k_sel = key_for_chips.clone();
                            let k_set = key_for_chips.clone();
                            view! {
                                <Chip
                                    label=sp.label
                                    size=Size::Sm
                                    selected=Signal::derive(move || {
                                        span_indices.get().get(&k_sel).copied().unwrap_or(0) == i
                                    })
                                    on_click=Callback::new(move |_| {
                                        span_indices.update(|m| { m.insert(k_set.clone(), i); });
                                    })
                                />
                            }
                        }).collect_view()}
                    </div>

                    <div style="margin-top:auto;padding-top:2px;display:flex;justify-content:stretch;">
                        <div style="width:100%;display:grid;">
                            <Button
                                label="添加到桌面"
                                icon=IconName::PLUS
                                variant=ButtonVariant::Primary
                                size=Size::Sm
                                disabled=Signal::derive(move || placing.get())
                                on_click=do_place
                            />
                        </div>
                    </div>
                </div>
            </Card>
        </div>
    }
}
