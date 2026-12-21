use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::Deserialize;
use serde_json::{json, Value};

use crate::ipc::{close_window, ipc_call, minimize_window, toggle_maximize_window};
use crate::set_shell_theme;
use crate::ui_helpers::{use_glass_context_menu, GlassMenuItem};

#[derive(Clone, Debug, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ClipboardEntryDto {
    #[serde(default)]
    id: String,
    #[serde(rename = "type", default)]
    kind: String, // "text" | "image" | "files"
    #[serde(default)]
    title: String,
    #[serde(default)]
    text: String,
    #[serde(default)]
    file_paths: Vec<String>,
    #[serde(default)]
    image_path: String,
    #[serde(default)]
    image_data_url: String,
    #[serde(default)]
    image_width: i32,
    #[serde(default)]
    image_height: i32,
    #[serde(default)]
    timestamp: String,
    #[serde(default)]
    is_pinned: bool,
    #[serde(default)]
    is_link: bool,
    #[serde(default)]
    is_code: bool,
    #[serde(default)]
    is_color: bool,
    #[serde(default)]
    char_count: usize,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ClipboardListDto {
    #[serde(default)]
    items: Vec<ClipboardEntryDto>,
    #[serde(default)]
    total_count: usize,
    #[serde(default)]
    pinned_count: usize,
    #[serde(default)]
    text_count: usize,
    #[serde(default)]
    link_count: usize,
    #[serde(default)]
    code_count: usize,
    #[serde(default)]
    image_count: usize,
    #[serde(default)]
    files_count: usize,
}

#[derive(Clone, Debug, Default, Deserialize)]
struct ClipboardCopyRes {
    #[serde(default)]
    copied: bool,
}

fn kind_badge_label(item: &ClipboardEntryDto) -> &'static str {
    if item.kind == "image" {
        "图片"
    } else if item.kind == "files" {
        "文件"
    } else if item.is_color {
        "色值"
    } else if item.is_link {
        "链接"
    } else if item.is_code {
        "代码"
    } else {
        "文本"
    }
}

fn kind_css_class(item: &ClipboardEntryDto) -> &'static str {
    if item.kind == "image" {
        "k-image"
    } else if item.kind == "files" {
        "k-files"
    } else if item.is_color {
        "k-color"
    } else if item.is_link {
        "k-link"
    } else if item.is_code {
        "k-code"
    } else {
        "k-text"
    }
}

fn kind_icon(item: &ClipboardEntryDto) -> IconName {
    if item.kind == "image" {
        IconName::EYE
    } else if item.kind == "files" {
        IconName::FOLDER_OPEN
    } else if item.is_color {
        IconName::PALETTE
    } else if item.is_link {
        IconName::EXTERNAL_LINK
    } else if item.is_code {
        IconName::SLIDERS
    } else {
        IconName::INFO
    }
}

fn split_file_path(path: &str) -> (String, String) {
    let trimmed = path.trim_end_matches(|c| c == '\\' || c == '/');
    if let Some(pos) = trimmed.rfind(|c| c == '\\' || c == '/') {
        let dir = trimmed[..pos].to_string();
        let name = trimmed[pos + 1..].to_string();
        (name, dir)
    } else {
        (trimmed.to_string(), String::new())
    }
}

#[component]
pub fn ClipboardPage() -> impl IntoView {
    let ctx_menu = use_glass_context_menu();
    let nav_hidden = RwSignal::new(false);
    let data = RwSignal::new(ClipboardListDto::default());
    let active_filter = RwSignal::new("all".to_string());
    let search_q = RwSignal::new(String::new());
    let selected_id = RwSignal::new(Option::<String>::None);
    let new_snippet = RwSignal::new(String::new());
    let show_add_drawer = RwSignal::new(false);

    let reload_list = Callback::new(move |auto_select: bool| {
        spawn_local(async move {
            match ipc_call::<ClipboardListDto>("clipboard.list", json!({})).await {
                Ok(res) => {
                    let first_id = res.items.first().map(|x| x.id.clone());
                    let cur = selected_id.get_untracked();
                    let still_exists = cur
                        .as_ref()
                        .map(|cid| res.items.iter().any(|x| &x.id == cid))
                        .unwrap_or(false);
                    data.set(res);
                    if !still_exists {
                        if auto_select {
                            selected_id.set(first_id);
                        } else {
                            selected_id.set(None);
                        }
                    } else if auto_select && cur.is_none() {
                        selected_id.set(first_id);
                    }
                }
                Err(e) => {
                    toast_with(format!("加载剪贴板失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    reload_list.run(true);

    let copy_item = Callback::new(move |id: String| {
        spawn_local(async move {
            match ipc_call::<ClipboardCopyRes>("clipboard.copy", json!({ "id": id })).await {
                Ok(r) if r.copied => {
                    toast_with("已复制到系统剪贴板", Tone::Success, None);
                }
                Ok(_) => {
                    toast_with("复制失败，条目可能已失效", Tone::Warning, None);
                }
                Err(e) => {
                    toast_with(format!("复制失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let toggle_pin = Callback::new(move |id: String| {
        spawn_local(async move {
            match ipc_call::<Value>("clipboard.togglePin", json!({ "id": id })).await {
                Ok(_) => {
                    reload_list.run(false);
                }
                Err(e) => {
                    toast_with(format!("置顶操作失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let delete_item = Callback::new(move |id: String| {
        spawn_local(async move {
            match ipc_call::<Value>("clipboard.delete", json!({ "id": id })).await {
                Ok(_) => {
                    reload_list.run(true);
                    toast_with("已删除剪贴板条目", Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("删除失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let clear_unpinned = Callback::new(move |_: ()| {
        spawn_local(async move {
            match ipc_call::<Value>("clipboard.clearUnpinned", json!({})).await {
                Ok(_) => {
                    reload_list.run(true);
                    toast_with("已清空未置顶记录", Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("清空失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let add_snippet = Callback::new(move |_: ()| {
        let text = new_snippet.get_untracked();
        if text.trim().is_empty() {
            return;
        }
        spawn_local(async move {
            match ipc_call::<Value>("clipboard.addText", json!({ "text": text })).await {
                Ok(_) => {
                    new_snippet.set(String::new());
                    show_add_drawer.set(false);
                    reload_list.run(true);
                    toast_with("已添加到剪贴板历史", Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("添加失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let filtered_items = Memo::new(move |_| {
        let d = data.get();
        let f = active_filter.get();
        let q = search_q.get().trim().to_lowercase();
        d.items
            .into_iter()
            .filter(|it| match f.as_str() {
                "pinned" => it.is_pinned,
                "text" => it.kind == "text",
                "link" => it.kind == "text" && it.is_link,
                "code" => it.kind == "text" && it.is_code,
                "image" => it.kind == "image",
                "files" => it.kind == "files",
                _ => true,
            })
            .filter(|it| {
                if q.is_empty() {
                    true
                } else {
                    it.title.to_lowercase().contains(&q)
                        || it.text.to_lowercase().contains(&q)
                        || it.file_paths.iter().any(|p| p.to_lowercase().contains(&q))
                }
            })
            .collect::<Vec<_>>()
    });

    let selected_item = Memo::new(move |_| {
        let sid = selected_id.get()?;
        data.get().items.into_iter().find(|it| it.id == sid)
    });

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
                    <ToolbarTitle title="剪贴板" subtitle="" />
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        <Button
                            label="新建片段"
                            icon=IconName::PLUS
                            variant=ButtonVariant::Primary
                            size=Size::Sm
                            on_click=Callback::new(move |_| show_add_drawer.update(|v| *v = !*v))
                        />
                        <Button
                            label="刷新"
                            icon=IconName::REFRESH_CW
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| reload_list.run(false))
                        />
                        <Button
                            label="清空未置顶"
                            icon=IconName::TRASH
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| clear_unpinned.run(()))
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
                    <NavSection label="分类" />
                    {move || {
                        let d = data.get();
                        view! {
                            <NavItem
                                label=format!("全部记录（{}）", d.total_count)
                                icon=IconName::LAYERS
                                selected=Signal::derive(move || active_filter.get() == "all")
                                on_click=Callback::new(move |_| active_filter.set("all".to_string()))
                            />
                            <NavItem
                                label=format!("已置顶（{}）", d.pinned_count)
                                icon=IconName::SPARKLES
                                selected=Signal::derive(move || active_filter.get() == "pinned")
                                on_click=Callback::new(move |_| active_filter.set("pinned".to_string()))
                            />
                            <NavItem
                                label=format!("文本（{}）", d.text_count)
                                icon=IconName::INFO
                                selected=Signal::derive(move || active_filter.get() == "text")
                                on_click=Callback::new(move |_| active_filter.set("text".to_string()))
                            />
                            <NavItem
                                label=format!("链接（{}）", d.link_count)
                                icon=IconName::EXTERNAL_LINK
                                selected=Signal::derive(move || active_filter.get() == "link")
                                on_click=Callback::new(move |_| active_filter.set("link".to_string()))
                            />
                            <NavItem
                                label=format!("代码片段（{}）", d.code_count)
                                icon=IconName::SLIDERS
                                selected=Signal::derive(move || active_filter.get() == "code")
                                on_click=Callback::new(move |_| active_filter.set("code".to_string()))
                            />
                            <NavItem
                                label=format!("图片（{}）", d.image_count)
                                icon=IconName::EYE
                                selected=Signal::derive(move || active_filter.get() == "image")
                                on_click=Callback::new(move |_| active_filter.set("image".to_string()))
                            />
                            <NavItem
                                label=format!("文件（{}）", d.files_count)
                                icon=IconName::FOLDER_OPEN
                                selected=Signal::derive(move || active_filter.get() == "files")
                                on_click=Callback::new(move |_| active_filter.set("files".to_string()))
                            />
                        }
                    }}
                </NavGroup>
            </NavColumn>

            <Main>
                <ScrollArea>
                    <div class="dc-clip-shell">
                        {move || {
                            if !show_add_drawer.get() {
                                return view! { <span /> }.into_any();
                            }
                            view! {
                                <Card>
                                    <div class="dc-clip-pane-pad">
                                        <div style="font-size:13.5px;font-weight:650;">"新建常用片段"</div>
                                        <textarea
                                            class="dc-textarea"
                                            style="min-height:80px;max-height:160px;"
                                            placeholder="输入常用文本、命令、代码或链接..."
                                            prop:value=move || new_snippet.get()
                                            on:input=move |ev| new_snippet.set(event_target_value(&ev))
                                        />
                                        <div style="display:flex;justify-content:flex-end;gap:8px;">
                                            <Button
                                                label="取消"
                                                variant=ButtonVariant::Secondary
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| show_add_drawer.set(false))
                                            />
                                            <Button
                                                label="保存到历史"
                                                variant=ButtonVariant::Primary
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| add_snippet.run(()))
                                            />
                                        </div>
                                    </div>
                                </Card>
                            }.into_any()
                        }}

                        <div class="dc-clip-split">
                            <Card>
                                <div
                                    class="dc-clip-pane-pad"
                                    on:contextmenu=move |ev| {
                                        ctx_menu.show(
                                            ev,
                                            vec![
                                                GlassMenuItem::action("刷新历史", IconName::REFRESH_CW, Callback::new(move |_| reload_list.run(false))),
                                                GlassMenuItem::action("新建文本片段", IconName::PLUS, Callback::new(move |_| show_add_drawer.set(true))),
                                                GlassMenuItem::Separator,
                                                GlassMenuItem::danger("清空未置顶记录", IconName::TRASH, Callback::new(move |_| clear_unpinned.run(()))),
                                            ],
                                        );
                                    }
                                >
                                    <div class="dc-clip-list-head">
                                        <span class="dc-clip-list-title">
                                            {move || format!("历史记录 · {}", filtered_items.get().len())}
                                        </span>
                                        <span class="dc-clip-list-hint">"双击快速复制"</span>
                                    </div>

                                    <SearchField
                                        value=Signal::derive(move || search_q.get())
                                        placeholder="搜索文本、代码、链接或文件名..."
                                        on_input=Callback::new(move |v: String| search_q.set(v))
                                    />

                                    <div class="dc-clip-list">
                                        {move || {
                                            let list = filtered_items.get();
                                            if list.is_empty() {
                                                return view! {
                                                    <Empty
                                                        icon=IconName::LAYERS
                                                        title="暂无匹配记录"
                                                        desc="复制文字、图片或文件后将自动出现在这里。"
                                                    />
                                                }.into_any();
                                            }
                                            list.into_iter().map(|it| {
                                                let id_click = it.id.clone();
                                                let id_dbl = it.id.clone();
                                                let id_sel = it.id.clone();
                                                let id_quick = it.id.clone();
                                                let id_copy = it.id.clone();
                                                let id_pin = it.id.clone();
                                                let id_del = it.id.clone();
                                                let is_pinned = it.is_pinned;
                                                let badge = kind_badge_label(&it);
                                                let kcls = kind_css_class(&it);
                                                let kicon = kind_icon(&it);
                                                let swatch_hex = if it.is_color { Some(it.text.trim().to_string()) } else { None };
                                                let thumb_url = if it.kind == "image" && !it.image_data_url.is_empty() {
                                                    Some(it.image_data_url.clone())
                                                } else {
                                                    None
                                                };

                                                view! {
                                                    <div
                                                        class=move || {
                                                            if selected_id.get().as_deref() == Some(id_sel.as_str()) {
                                                                format!("dc-clip-card {kcls} is-selected")
                                                            } else {
                                                                format!("dc-clip-card {kcls}")
                                                            }
                                                        }
                                                        on:click=move |_| selected_id.set(Some(id_click.clone()))
                                                        on:dblclick=move |_| copy_item.run(id_dbl.clone())
                                                        on:contextmenu=move |ev| {
                                                            ev.stop_propagation();
                                                            selected_id.set(Some(id_copy.clone()));
                                                            let c_id = id_copy.clone();
                                                            let p_id = id_pin.clone();
                                                            let d_id = id_del.clone();
                                                            ctx_menu.show(
                                                                ev,
                                                                vec![
                                                                    GlassMenuItem::action("复制到剪贴板", IconName::LAYERS, Callback::new(move |_| copy_item.run(c_id.clone()))),
                                                                    GlassMenuItem::action(
                                                                        if is_pinned { "取消置顶" } else { "置顶条目" },
                                                                        IconName::SPARKLES,
                                                                        Callback::new(move |_| toggle_pin.run(p_id.clone())),
                                                                    ),
                                                                    GlassMenuItem::Separator,
                                                                    GlassMenuItem::danger("删除条目", IconName::TRASH, Callback::new(move |_| delete_item.run(d_id.clone()))),
                                                                ],
                                                            );
                                                        }
                                                    >
                                                        {if let Some(url) = thumb_url {
                                                            view! {
                                                                <div class=format!("dc-clip-leading {kcls}")>
                                                                    <img class="dc-clip-thumb" src=url />
                                                                </div>
                                                            }.into_any()
                                                        } else if let Some(hex) = swatch_hex {
                                                            view! {
                                                                <div
                                                                    class="dc-clip-leading"
                                                                    style=format!("background:{hex};border:1px solid rgba(255,255,255,0.28);")
                                                                />
                                                            }.into_any()
                                                        } else {
                                                            view! {
                                                                <div class=format!("dc-clip-leading {kcls}")>
                                                                    <Icon name=kicon size=16 />
                                                                </div>
                                                            }.into_any()
                                                        }}

                                                        <div class="dc-clip-body">
                                                            <div class="dc-clip-title">{it.title.clone()}</div>
                                                            <div class="dc-clip-meta-row">
                                                                <div class="dc-clip-pills">
                                                                    <span class=format!("dc-clip-pill {kcls}")>{badge}</span>
                                                                    {if is_pinned {
                                                                        view! { <span class="dc-clip-pill k-pin">"置顶"</span> }.into_any()
                                                                    } else {
                                                                        view! { <span /> }.into_any()
                                                                    }}
                                                                </div>
                                                                <span class="dc-clip-time">{it.timestamp.clone()}</span>
                                                            </div>
                                                        </div>

                                                        <button
                                                            type="button"
                                                            class="dc-clip-quick-copy"
                                                            on:click=move |ev| {
                                                                ev.stop_propagation();
                                                                copy_item.run(id_quick.clone());
                                                            }
                                                        >
                                                            "复制"
                                                        </button>
                                                    </div>
                                                }
                                            }).collect_view().into_any()
                                        }}
                                    </div>
                                </div>
                            </Card>

                            <Card>
                                <div class="dc-clip-pane-pad dc-clip-detail-inner">
                                    {move || {
                                        let Some(item) = selected_item.get() else {
                                            return view! {
                                                <div style="flex:1;display:flex;align-items:center;justify-content:center;">
                                                    <Empty
                                                        icon=IconName::LAYERS
                                                        title="选择一条剪贴板记录"
                                                        desc="单击预览完整内容，双击列表卡片或点击悬浮按钮可立即复制。"
                                                    />
                                                </div>
                                            }.into_any();
                                        };

                                        let id_copy = item.id.clone();
                                        let id_pin = item.id.clone();
                                        let id_del = item.id.clone();
                                        let is_pinned = item.is_pinned;
                                        let badge = kind_badge_label(&item);
                                        let kcls = kind_css_class(&item);
                                        let kicon = kind_icon(&item);
                                        let size_stat = if item.kind == "image" {
                                            format!("{} × {} px", item.image_width, item.image_height)
                                        } else if item.kind == "files" {
                                            format!("{} 个项目", item.file_paths.len())
                                        } else {
                                            format!("{} 字符", item.char_count)
                                        };

                                        view! {
                                            <div class="dc-clip-detail-head">
                                                <div class="dc-clip-detail-id">
                                                    <div class=format!("dc-clip-leading {kcls}")>
                                                        <Icon name=kicon size=17 />
                                                    </div>
                                                    <div style="min-width:0;flex:1;">
                                                        <div style="font-size:14.5px;font-weight:650;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                                                            {item.title.clone()}
                                                        </div>
                                                        <div class="dc-clip-chips">
                                                            <span class=format!("dc-clip-pill {kcls}")>{badge}</span>
                                                            {if is_pinned {
                                                                view! { <span class="dc-clip-pill k-pin">"已置顶"</span> }.into_any()
                                                            } else {
                                                                view! { <span /> }.into_any()
                                                            }}
                                                            <span class="dc-clip-stat-chip">{size_stat}</span>
                                                            <span class="dc-clip-stat-chip">{item.timestamp.clone()}</span>
                                                        </div>
                                                    </div>
                                                </div>

                                                <Cluster class="l-row--1">
                                                    <Button
                                                        label="复制"
                                                        icon=IconName::LAYERS
                                                        variant=ButtonVariant::Primary
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| copy_item.run(id_copy.clone()))
                                                    />
                                                    <Button
                                                        label=if is_pinned { "取消置顶" } else { "置顶" }
                                                        icon=IconName::SPARKLES
                                                        variant=ButtonVariant::Secondary
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| toggle_pin.run(id_pin.clone()))
                                                    />
                                                    <Button
                                                        label="删除"
                                                        icon=IconName::TRASH
                                                        variant=ButtonVariant::Secondary
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| delete_item.run(id_del.clone()))
                                                    />
                                                </Cluster>
                                            </div>

                                            <div class="dc-clip-stage">
                                                {if item.kind == "image" {
                                                    let url = item.image_data_url.clone();
                                                    let full_path = item.image_path.clone();
                                                    let (fname, _) = split_file_path(&full_path);
                                                    view! {
                                                        <div class="dc-clip-img-stage">
                                                            {if !url.is_empty() {
                                                                view! {
                                                                    <img class="dc-clip-img-preview" src=url />
                                                                }.into_any()
                                                            } else {
                                                                view! {
                                                                    <Empty
                                                                        icon=IconName::EYE
                                                                        title="图片缓存不可用"
                                                                        desc="原始图片缓存文件已被清理。"
                                                                    />
                                                                }.into_any()
                                                            }}
                                                            {if !fname.is_empty() {
                                                                view! {
                                                                    <span class="dc-clip-stat-chip" title=full_path>{fname}</span>
                                                                }.into_any()
                                                            } else {
                                                                view! { <span /> }.into_any()
                                                            }}
                                                        </div>
                                                    }.into_any()
                                                } else if item.kind == "files" {
                                                    let paths = item.file_paths.clone();
                                                    view! {
                                                        <div style="display:flex;flex-direction:column;gap:8px;">
                                                            {paths.into_iter().map(|p| {
                                                                let (name, dir) = split_file_path(&p);
                                                                view! {
                                                                    <div class="dc-clip-file-row" title=p>
                                                                        <div class="dc-clip-leading k-files">
                                                                            <Icon name=IconName::FOLDER_OPEN size=16 />
                                                                        </div>
                                                                        <div style="min-width:0;flex:1;">
                                                                            <div class="dc-clip-file-name">{name}</div>
                                                                            {if !dir.is_empty() {
                                                                                view! { <div class="dc-clip-file-dir">{dir}</div> }.into_any()
                                                                            } else {
                                                                                view! { <span /> }.into_any()
                                                                            }}
                                                                        </div>
                                                                    </div>
                                                                }
                                                            }).collect_view()}
                                                        </div>
                                                    }.into_any()
                                                } else if item.is_color {
                                                    let hex = item.text.trim().to_string();
                                                    view! {
                                                        <div class="dc-clip-color-stage">
                                                            <div style=format!("width:140px;height:140px;border-radius:26px;background:{hex};border:1px solid rgba(255,255,255,0.28);box-shadow:0 16px 38px rgba(0,0,0,0.32);") />
                                                            <div style="font-size:22px;font-weight:700;font-family:ui-monospace,Consolas,monospace;letter-spacing:0.04em;user-select:text;">{hex}</div>
                                                        </div>
                                                    }.into_any()
                                                } else if item.is_code {
                                                    let body = item.text.clone();
                                                    let lines = body.lines().count().max(1);
                                                    view! {
                                                        <div class="dc-clip-code-wrap">
                                                            <div class="dc-clip-code-bar">
                                                                <span>"代码片段"</span>
                                                                <span>{format!("{lines} 行 · {} 字符", item.char_count)}</span>
                                                            </div>
                                                            <pre class="dc-clip-code-body">{body}</pre>
                                                        </div>
                                                    }.into_any()
                                                } else if item.is_link {
                                                    let url_text = item.text.trim().to_string();
                                                    view! {
                                                        <div class="dc-clip-link-box">
                                                            <div style="font-size:11.5px;opacity:0.65;font-weight:600;">"网页链接"</div>
                                                            <div class="dc-clip-link-url">{url_text}</div>
                                                        </div>
                                                    }.into_any()
                                                } else {
                                                    let body = item.text.clone();
                                                    view! {
                                                        <div class="dc-clip-text-box">{body}</div>
                                                    }.into_any()
                                                }}
                                            </div>
                                        }.into_any()
                                    }}
                                </div>
                            </Card>
                        </div>
                    </div>
                </ScrollArea>
            </Main>
        </AppShell>
    }
}
