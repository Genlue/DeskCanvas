use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::Deserialize;
use serde_json::{json, Value};

use crate::ipc::{close_window, ipc_call, minimize_window, toggle_maximize_window};
use crate::set_shell_theme;
use crate::ui_helpers::{
    copy_to_clipboard, exec_edit_command, textarea_apply_format, textarea_insert_line,
    use_glass_context_menu, GlassMenuItem,
};

#[derive(Clone, Debug, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
struct NoteSummaryDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    title: String,
    #[serde(default)]
    preview: String,
    #[serde(default)]
    folder: String,
    #[serde(default)]
    group: String,
    #[serde(default)]
    pinned: bool,
    #[serde(default)]
    updated_at: String,
}

#[derive(Clone, Debug, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
struct NoteGroupDto {
    #[serde(default)]
    name: String,
    #[serde(default)]
    count: usize,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct NotesListDto {
    #[allow(dead_code)]
    #[serde(default)]
    folder_path: String,
    #[serde(default)]
    notes: Vec<NoteSummaryDto>,
    #[serde(default)]
    groups: Vec<NoteGroupDto>,
    #[serde(default)]
    all_count: usize,
    #[serde(default)]
    notes_count: usize,
    #[serde(default)]
    trash_count: usize,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct NoteDetailDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    title: String,
    #[serde(default)]
    content: String,
    #[serde(default)]
    folder: String,
    #[allow(dead_code)]
    #[serde(default)]
    group: String,
    #[serde(default)]
    pinned: bool,
    #[serde(default)]
    updated_at: String,
}

fn current_timestamp_str() -> String {
    let d = js_sys::Date::new_0();
    format!(
        "{:04}/{:02}/{:02} {:02}:{:02}",
        d.get_full_year(),
        d.get_month() + 1,
        d.get_date(),
        d.get_hours(),
        d.get_minutes()
    )
}

#[derive(Clone)]
enum InlineSeg {
    Text(String),
    Bold(String),
    Italic(String),
    Strike(String),
    Code(String),
}

fn parse_inline(text: &str) -> Vec<InlineSeg> {
    let mut out = Vec::new();
    let mut rest = text;
    while !rest.is_empty() {
        let mut best: Option<(usize, &'static str)> = None;
        for marker in ["**", "~~", "`", "*"] {
            if let Some(pos) = rest.find(marker) {
                if best.map(|(p, _)| pos < p).unwrap_or(true) {
                    best = Some((pos, marker));
                }
            }
        }
        let Some((pos, marker)) = best else {
            out.push(InlineSeg::Text(rest.to_string()));
            break;
        };
        if pos > 0 {
            out.push(InlineSeg::Text(rest[..pos].to_string()));
        }
        let after = &rest[pos + marker.len()..];
        if let Some(end) = after.find(marker) {
            let inner = after[..end].to_string();
            match marker {
                "**" => out.push(InlineSeg::Bold(inner)),
                "~~" => out.push(InlineSeg::Strike(inner)),
                "`" => out.push(InlineSeg::Code(inner)),
                "*" => out.push(InlineSeg::Italic(inner)),
                _ => out.push(InlineSeg::Text(inner)),
            }
            rest = &after[end + marker.len()..];
        } else {
            out.push(InlineSeg::Text(marker.to_string()));
            rest = after;
        }
    }
    out
}

fn render_inline(text: &str) -> impl IntoView {
    parse_inline(text)
        .into_iter()
        .map(|seg| match seg {
            InlineSeg::Text(s) => view! { <span>{s}</span> }.into_any(),
            InlineSeg::Bold(s) => view! { <strong>{s}</strong> }.into_any(),
            InlineSeg::Italic(s) => view! { <em>{s}</em> }.into_any(),
            InlineSeg::Strike(s) => view! { <del>{s}</del> }.into_any(),
            InlineSeg::Code(s) => view! { <code class="dc-md-inline-code">{s}</code> }.into_any(),
        })
        .collect_view()
}

fn toggle_markdown_checkbox(content: &str, line_idx: usize) -> String {
    let mut lines: Vec<String> = content.split('\n').map(|s| s.to_string()).collect();
    if let Some(line) = lines.get_mut(line_idx) {
        if let Some(pos) = line.find("- [ ] ") {
            line.replace_range(pos..pos + 6, "- [x] ");
        } else if let Some(pos) = line.find("- [x] ") {
            line.replace_range(pos..pos + 6, "- [ ] ");
        } else if let Some(pos) = line.find("- [X] ") {
            line.replace_range(pos..pos + 6, "- [ ] ");
        }
    }
    lines.join("\n")
}

fn render_markdown_preview(
    content: String,
    in_trash: bool,
    on_toggle_check: Callback<usize>,
) -> impl IntoView {
    let lines: Vec<String> = content.split('\n').map(|s| s.to_string()).collect();
    let mut blocks: Vec<AnyView> = Vec::new();
    let mut i = 0usize;

    while i < lines.len() {
        let raw = &lines[i];
        let trimmed = raw.trim();

        if trimmed.starts_with("```") {
            i += 1;
            let mut code_lines = Vec::new();
            while i < lines.len() && !lines[i].trim().starts_with("```") {
                code_lines.push(lines[i].clone());
                i += 1;
            }
            if i < lines.len() {
                i += 1;
            }
            let code_body = code_lines.join("\n");
            blocks.push(
                view! { <pre class="dc-md-code"><code>{code_body}</code></pre> }.into_any(),
            );
            continue;
        }

        if trimmed.is_empty() {
            blocks.push(view! { <div style="height: 8px;" /> }.into_any());
            i += 1;
            continue;
        }

        if trimmed == "---" || trimmed == "***" || trimmed == "___" {
            blocks.push(view! { <div class="dc-md-hr" /> }.into_any());
            i += 1;
            continue;
        }

        if let Some(h1) = trimmed.strip_prefix("# ") {
            let txt = h1.to_string();
            blocks.push(view! { <div class="dc-md-h1">{render_inline(&txt)}</div> }.into_any());
            i += 1;
            continue;
        }
        if let Some(h2) = trimmed.strip_prefix("## ") {
            let txt = h2.to_string();
            blocks.push(view! { <div class="dc-md-h2">{render_inline(&txt)}</div> }.into_any());
            i += 1;
            continue;
        }
        if let Some(h3) = trimmed.strip_prefix("### ") {
            let txt = h3.to_string();
            blocks.push(view! { <div class="dc-md-h3">{render_inline(&txt)}</div> }.into_any());
            i += 1;
            continue;
        }

        if let Some(q) = trimmed.strip_prefix("> ") {
            let txt = q.to_string();
            blocks.push(
                view! { <div class="dc-md-quote">{render_inline(&txt)}</div> }.into_any(),
            );
            i += 1;
            continue;
        }

        if let Some(todo) = trimmed
            .strip_prefix("- [ ] ")
            .or_else(|| trimmed.strip_prefix("- [x] "))
            .or_else(|| trimmed.strip_prefix("- [X] "))
        {
            let checked = trimmed.starts_with("- [x] ") || trimmed.starts_with("- [X] ");
            let line_no = i;
            let txt = todo.to_string();
            blocks.push(
                view! {
                    <div class=if checked { "dc-md-todo is-done" } else { "dc-md-todo" }>
                        <button
                            type="button"
                            class=if checked { "dc-md-check is-done" } else { "dc-md-check" }
                            disabled=in_trash
                            on:click=move |_| on_toggle_check.run(line_no)
                        >
                            {checked.then(|| view! {
                                <svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"><polyline points="20 6 9 17 4 12"/></svg>
                            })}
                        </button>
                        <span>{render_inline(&txt)}</span>
                    </div>
                }
                .into_any(),
            );
            i += 1;
            continue;
        }

        if let Some(li) = trimmed
            .strip_prefix("- ")
            .or_else(|| trimmed.strip_prefix("* "))
        {
            let txt = li.to_string();
            blocks.push(
                view! {
                    <div class="dc-md-li">
                        <span class="dc-md-bullet">"•"</span>
                        <span>{render_inline(&txt)}</span>
                    </div>
                }
                .into_any(),
            );
            i += 1;
            continue;
        }

        let txt = raw.clone();
        blocks.push(view! { <div class="dc-md-p">{render_inline(&txt)}</div> }.into_any());
        i += 1;
    }

    blocks.into_iter().collect_view()
}

#[component]
pub fn NotesPage() -> impl IntoView {
    let ctx_menu = use_glass_context_menu();
    let nav_hidden = RwSignal::new(false);
    let data = RwSignal::new(NotesListDto::default());
    let active_folder = RwSignal::new("all".to_string()); // "all" | "notes" | "trash" | "group:<name>"
    let adding_group = RwSignal::new(false);
    let new_group_name = RwSignal::new(String::new());
    let sort_by = RwSignal::new("updated".to_string()); // "updated" | "title"
    let view_mode = RwSignal::new("edit".to_string()); // "edit" | "split" | "preview"
    let search_q = RwSignal::new(String::new());
    let selected_id = RwSignal::new(Option::<String>::None);
    let selected_folder = RwSignal::new("notes".to_string());
    let selected_pinned = RwSignal::new(false);
    let selected_updated = RwSignal::new(String::new());
    let edit_title = RwSignal::new(String::new());
    let edit_content = RwSignal::new(String::new());
    let dirty = RwSignal::new(false);
    let edit_rev = RwSignal::new(0u64);
    let saving = RwSignal::new(false);

    let open_note = Callback::new(move |(id, folder): (String, String)| {
        selected_id.set(Some(id.clone()));
        selected_folder.set(folder.clone());
        dirty.set(false);
        edit_rev.update(|r| *r = r.wrapping_add(1));
        spawn_local(async move {
            match ipc_call::<NoteDetailDto>("notes.read", json!({ "id": id, "folder": folder }))
                .await
            {
                Ok(detail) => {
                    selected_id.set(Some(detail.id));
                    selected_folder.set(detail.folder);
                    selected_pinned.set(detail.pinned);
                    selected_updated.set(detail.updated_at);
                    edit_title.set(detail.title);
                    edit_content.set(detail.content);
                    dirty.set(false);
                    edit_rev.update(|r| *r = r.wrapping_add(1));
                }
                Err(e) => {
                    toast_with(format!("读取备忘录失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let reload_list = Callback::new(move |auto_select_first: bool| {
        spawn_local(async move {
            match ipc_call::<NotesListDto>("notes.list", json!({})).await {
                Ok(res) => {
                    let first = res.notes.iter().find(|n| n.folder == "notes").cloned();
                    data.set(res);
                    if auto_select_first && selected_id.get_untracked().is_none() {
                        if let Some(n) = first {
                            open_note.run((n.id, n.folder));
                        }
                    }
                }
                Err(e) => {
                    toast_with(format!("加载备忘录失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    reload_list.run(true);

    let save_current = Callback::new(move |_: ()| {
        let Some(id) = selected_id.get_untracked() else {
            return;
        };
        if selected_folder.get_untracked() == "trash" {
            return;
        }
        let title = edit_title.get_untracked();
        let content = edit_content.get_untracked();
        let snap_rev = edit_rev.get_untracked();
        saving.set(true);
        spawn_local(async move {
            match ipc_call::<NoteDetailDto>(
                "notes.save",
                json!({ "id": id, "title": title, "content": content }),
            )
            .await
            {
                Ok(detail) => {
                    if selected_id.get_untracked().as_deref() == Some(id.as_str()) {
                        selected_updated.set(detail.updated_at);
                        if edit_rev.get_untracked() == snap_rev {
                            dirty.set(false);
                        }
                    }
                    reload_list.run(false);
                }
                Err(e) => {
                    toast_with(format!("保存失败：{e}"), Tone::Danger, None);
                }
            }
            saving.set(false);
        });
    });

    let create_note = Callback::new(move |_: ()| {
        let cur_folder = active_folder.get_untracked();
        let target_group = cur_folder.strip_prefix("group:").map(|s| s.to_string());
        spawn_local(async move {
            match ipc_call::<NoteDetailDto>(
                "notes.create",
                json!({
                    "title": "新备忘录",
                    "content": "",
                    "group": target_group.clone().unwrap_or_default()
                }),
            )
            .await
            {
                Ok(detail) => {
                    if target_group.is_none() && cur_folder == "trash" {
                        active_folder.set("all".to_string());
                    }
                    selected_id.set(Some(detail.id));
                    selected_folder.set(detail.folder);
                    selected_pinned.set(false);
                    selected_updated.set(detail.updated_at);
                    edit_title.set(detail.title);
                    edit_content.set(detail.content);
                    dirty.set(false);
                    reload_list.run(false);
                }
                Err(e) => {
                    toast_with(format!("新建失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let create_group = Callback::new(move |_: ()| {
        let name = new_group_name.get_untracked().trim().to_string();
        if name.is_empty() {
            toast_with("请输入分组名称", Tone::Warning, None);
            return;
        }
        spawn_local(async move {
            match ipc_call::<Value>("notes.createGroup", json!({ "name": name })).await {
                Ok(_) => {
                    new_group_name.set(String::new());
                    adding_group.set(false);
                    active_folder.set(format!("group:{name}"));
                    reload_list.run(false);
                    toast_with(format!("已创建分组「{name}」"), Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("创建分组失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let delete_group = Callback::new(move |name: String| {
        spawn_local(async move {
            match ipc_call::<Value>("notes.deleteGroup", json!({ "name": name })).await {
                Ok(_) => {
                    if active_folder.get_untracked() == format!("group:{name}") {
                        active_folder.set("all".to_string());
                    }
                    reload_list.run(false);
                    toast_with(format!("已删除分组「{name}」，原备忘录已移至未分组"), Tone::Info, None);
                }
                Err(e) => {
                    toast_with(format!("删除分组失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let move_note_to_group = Callback::new(move |(id, group): (String, String)| {
        spawn_local(async move {
            match ipc_call::<Value>("notes.moveToGroup", json!({ "id": id, "group": group })).await {
                Ok(_) => {
                    reload_list.run(false);
                    let msg = if group.is_empty() {
                        "已移至未分组".to_string()
                    } else {
                        format!("已移入分组「{group}」")
                    };
                    toast_with(msg, Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("移动分组失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let duplicate_note_by_id = Callback::new(move |id: String| {
        spawn_local(async move {
            match ipc_call::<NoteDetailDto>("notes.duplicate", json!({ "id": id })).await {
                Ok(detail) => {
                    active_folder.set("notes".to_string());
                    selected_id.set(Some(detail.id));
                    selected_folder.set(detail.folder);
                    selected_pinned.set(detail.pinned);
                    selected_updated.set(detail.updated_at);
                    edit_title.set(detail.title);
                    edit_content.set(detail.content);
                    dirty.set(false);
                    reload_list.run(false);
                    toast_with("已创建备忘录副本", Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("创建副本失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let toggle_pin_by_id = Callback::new(move |id: String| {
        let cur = selected_id.get_untracked();
        spawn_local(async move {
            if ipc_call::<Value>("notes.togglePin", json!({ "id": id }))
                .await
                .is_ok()
            {
                if cur.as_deref() == Some(id.as_str()) {
                    selected_pinned.update(|p| *p = !*p);
                }
                reload_list.run(false);
            }
        });
    });

    let delete_by_id = Callback::new(move |(id, permanent): (String, bool)| {
        let cur = selected_id.get_untracked();
        spawn_local(async move {
            match ipc_call::<Value>(
                "notes.delete",
                json!({ "id": id, "permanent": permanent }),
            )
            .await
            {
                Ok(_) => {
                    if cur.as_deref() == Some(id.as_str()) {
                        selected_id.set(None);
                        edit_title.set(String::new());
                        edit_content.set(String::new());
                        dirty.set(false);
                    }
                    reload_list.run(true);
                }
                Err(e) => {
                    toast_with(format!("删除失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let restore_by_id = Callback::new(move |id: String| {
        let cur = selected_id.get_untracked();
        spawn_local(async move {
            if ipc_call::<Value>("notes.restore", json!({ "id": id }))
                .await
                .is_ok()
            {
                if cur.as_deref() == Some(id.as_str()) {
                    selected_folder.set("notes".to_string());
                }
                active_folder.set("notes".to_string());
                reload_list.run(false);
                toast_with("已恢复到备忘录", Tone::Success, None);
            }
        });
    });

    let empty_trash = Callback::new(move |_: ()| {
        spawn_local(async move {
            match ipc_call::<Value>("notes.emptyTrash", json!({})).await {
                Ok(_) => {
                    if selected_folder.get_untracked() == "trash" {
                        selected_id.set(None);
                        edit_title.set(String::new());
                        edit_content.set(String::new());
                        dirty.set(false);
                    }
                    reload_list.run(false);
                    toast_with("已清空最近删除", Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("清空失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let open_folder = Callback::new(move |_: ()| {
        spawn_local(async move {
            let _ = ipc_call::<Value>("notes.openFolder", json!({})).await;
        });
    });

    let apply_wrap = Callback::new(move |(pre, suf, ph): (&'static str, &'static str, &'static str)| {
        if let Some(next) = textarea_apply_format("dc-notes-textarea", pre, suf, ph) {
            edit_content.set(next);
            edit_rev.update(|r| *r = r.wrapping_add(1));
            dirty.set(true);
        }
    });

    let apply_line_prefix = Callback::new(move |pre: &'static str| {
        if let Some(next) = textarea_insert_line("dc-notes-textarea", pre) {
            edit_content.set(next);
            edit_rev.update(|r| *r = r.wrapping_add(1));
            dirty.set(true);
        }
    });

    let filtered_notes = Memo::new(move |_| {
        let d = data.get();
        let f = active_folder.get();
        let q = search_q.get().trim().to_lowercase();
        let sort_mode = sort_by.get();
        let mut list: Vec<NoteSummaryDto> = d
            .notes
            .into_iter()
            .filter(|n| match f.as_str() {
                "trash" => n.folder == "trash",
                "notes" => n.folder == "notes" && n.group.is_empty(),
                s if s.starts_with("group:") => {
                    let grp = &s["group:".len()..];
                    n.folder == "notes" && n.group == grp
                }
                _ => n.folder == "notes",
            })
            .filter(|n| {
                if q.is_empty() {
                    true
                } else {
                    n.title.to_lowercase().contains(&q) || n.preview.to_lowercase().contains(&q)
                }
            })
            .collect();
        if sort_mode == "title" {
            list.sort_by(|a, b| {
                b.pinned
                    .cmp(&a.pinned)
                    .then_with(|| a.title.to_lowercase().cmp(&b.title.to_lowercase()))
            });
        } else {
            list.sort_by(|a, b| {
                b.pinned
                    .cmp(&a.pinned)
                    .then_with(|| b.updated_at.cmp(&a.updated_at))
            });
        }
        list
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
                    <ToolbarTitle title="备忘录" subtitle="" />
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        <Segmented
                            options=vec![
                                SegmentedOption::new("edit", "编辑"),
                                SegmentedOption::new("split", "分栏"),
                                SegmentedOption::new("preview", "预览"),
                            ]
                            value=Signal::derive(move || view_mode.get())
                            on_change=Callback::new(move |v: String| view_mode.set(v))
                        />
                        <Button
                            label="新建备忘录"
                            icon=IconName::PLUS
                            variant=ButtonVariant::Primary
                            size=Size::Sm
                            on_click=Callback::new(move |_| create_note.run(()))
                        />
                        <Button
                            label="本地目录"
                            icon=IconName::FOLDER_OPEN
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| open_folder.run(()))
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
                    <NavSection label="文件夹" />
                    {move || {
                        let d = data.get();
                        view! {
                            <NavItem
                                label=format!("全部备忘录（{}）", d.all_count)
                                icon=IconName::FOLDER_OPEN
                                selected=Signal::derive(move || active_folder.get() == "all")
                                on_click=Callback::new(move |_| active_folder.set("all".to_string()))
                            />
                            <NavItem
                                label=format!("未分组（{}）", d.notes_count)
                                icon=IconName::LAYERS
                                selected=Signal::derive(move || active_folder.get() == "notes")
                                on_click=Callback::new(move |_| active_folder.set("notes".to_string()))
                            />
                            <NavItem
                                label=format!("最近删除（{}）", d.trash_count)
                                icon=IconName::TRASH
                                selected=Signal::derive(move || active_folder.get() == "trash")
                                on_click=Callback::new(move |_| active_folder.set("trash".to_string()))
                            />
                        }
                    }}
                </NavGroup>
                <NavGroup>
                    <NavSection label="自定义分组" />
                    {move || {
                        let groups = data.get().groups;
                        groups
                            .into_iter()
                            .map(|g| {
                                let gname = g.name.clone();
                                let gkey_sel = format!("group:{gname}");
                                let gkey_click = gkey_sel.clone();
                                let gname_new = gname.clone();
                                let gname_del = gname.clone();
                                view! {
                                    <div
                                        on:contextmenu=move |ev| {
                                            let gn_new = gname_new.clone();
                                            let gn_del = gname_del.clone();
                                            ctx_menu.show(
                                                ev,
                                                vec![
                                                    GlassMenuItem::action(
                                                        "在此分组新建备忘录",
                                                        IconName::PLUS,
                                                        Callback::new(move |_| {
                                                            active_folder.set(format!("group:{gn_new}"));
                                                            create_note.run(());
                                                        }),
                                                    ),
                                                    GlassMenuItem::Separator,
                                                    GlassMenuItem::danger(
                                                        "删除分组",
                                                        IconName::TRASH,
                                                        Callback::new(move |_| delete_group.run(gn_del.clone())),
                                                    ),
                                                ],
                                            );
                                        }
                                    >
                                        <NavItem
                                            label=format!("{}（{}）", g.name, g.count)
                                            icon=IconName::FOLDER_OPEN
                                            selected=Signal::derive(move || active_folder.get() == gkey_sel)
                                            on_click=Callback::new(move |_| active_folder.set(gkey_click.clone()))
                                        />
                                    </div>
                                }
                            })
                            .collect_view()
                    }}
                    <div style="padding: 6px 8px 0;">
                        {move || {
                            if adding_group.get() {
                                view! {
                                    <div style="display:flex;flex-direction:column;gap:6px;">
                                        <Field
                                            value=Signal::derive(move || new_group_name.get())
                                            placeholder="输入分组名…"
                                            on_input=Callback::new(move |v| new_group_name.set(v))
                                        />
                                        <Cluster class="l-row--1">
                                            <Button
                                                label="创建"
                                                variant=ButtonVariant::Primary
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| create_group.run(()))
                                            />
                                            <Button
                                                label="取消"
                                                variant=ButtonVariant::Plain
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| {
                                                    new_group_name.set(String::new());
                                                    adding_group.set(false);
                                                })
                                            />
                                        </Cluster>
                                    </div>
                                }
                                .into_any()
                            } else {
                                view! {
                                    <Button
                                        label="新建分组"
                                        icon=IconName::PLUS
                                        variant=ButtonVariant::Secondary
                                        size=Size::Sm
                                        on_click=Callback::new(move |_| adding_group.set(true))
                                    />
                                }
                                .into_any()
                            }
                        }}
                    </div>
                </NavGroup>
            </NavColumn>

            <Main>
                <ScrollArea>
                    <Stack>
                        <div class="dc-notes-split">
                            // Left notes list card
                            <div
                                class="dc-notes-list-pane"
                                on:contextmenu=move |ev| {
                                    ctx_menu.show(
                                        ev,
                                        vec![
                                            GlassMenuItem::action(
                                                "新建备忘录",
                                                IconName::PLUS,
                                                Callback::new(move |_| create_note.run(())),
                                            ),
                                            GlassMenuItem::action(
                                                "刷新列表",
                                                IconName::REFRESH_CW,
                                                Callback::new(move |_| reload_list.run(false)),
                                            ),
                                            GlassMenuItem::Separator,
                                            GlassMenuItem::action(
                                                "在资源管理器中打开目录",
                                                IconName::FOLDER_OPEN,
                                                Callback::new(move |_| open_folder.run(())),
                                            ),
                                        ],
                                    );
                                }
                            >
                                <Card>
                                    <div class="dc-native-card-pad">
                                        <div style="display:flex;gap:6px;align-items:center;">
                                            <div style="flex:1;min-width:0;">
                                                <SearchField
                                                    value=Signal::derive(move || search_q.get())
                                                    placeholder="搜索备忘录…"
                                                    on_input=Callback::new(move |v| search_q.set(v))
                                                />
                                            </div>
                                            {move || {
                                                let by_title = sort_by.get() == "title";
                                                view! {
                                                    <Button
                                                        label=if by_title { "标题" } else { "时间" }
                                                        variant=ButtonVariant::Plain
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| {
                                                            sort_by.set(if by_title { "updated".to_string() } else { "title".to_string() });
                                                        })
                                                    />
                                                }
                                            }}
                                        </div>

                                        {move || {
                                            let is_trash = active_folder.get() == "trash";
                                            let trash_n = data.get().trash_count;
                                            (is_trash && trash_n > 0).then(|| view! {
                                                <div style="display:flex;justify-content:space-between;align-items:center;margin-top:8px;padding:6px 8px;border-radius:8px;background:rgba(255,59,48,0.10);">
                                                    <span style="font-size:11.5px;color:var(--ink-2);">{format!("废纸篓中共 {trash_n} 篇")}</span>
                                                    <Button
                                                        label="清空"
                                                        icon=IconName::TRASH
                                                        variant=ButtonVariant::Danger
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| empty_trash.run(()))
                                                    />
                                                </div>
                                            })
                                        }}

                                        <div class="dc-notes-list-items">
                                            {move || {
                                                let items = filtered_notes.get();
                                                if items.is_empty() {
                                                    return view! {
                                                        <Empty
                                                            icon=IconName::LAYERS
                                                            title="暂无备忘录"
                                                            desc="点击右上角「新建备忘录」创建第一篇笔记。"
                                                        />
                                                    }
                                                    .into_any();
                                                }
                                                let cur_id = selected_id.get();
                                                let mut pinned_shown = false;
                                                let mut normal_shown = false;
                                                let has_pinned = items.iter().any(|n| n.pinned);

                                                let cur_groups = data.get().groups;
                                                let show_group_badge = !active_folder.get().starts_with("group:");
                                                items
                                                    .into_iter()
                                                    .map(|note| {
                                                        let id = note.id.clone();
                                                        let id_ctx = note.id.clone();
                                                        let folder = note.folder.clone();
                                                        let folder_ctx = note.folder.clone();
                                                        let note_group = note.group.clone();
                                                        let note_group_badge = note.group.clone();
                                                        let groups_ctx = cur_groups.clone();
                                                        let pinned = note.pinned;
                                                        let title_copy = note.title.clone();
                                                        let preview_copy = note.preview.clone();
                                                        let is_sel = cur_id.as_deref() == Some(id.as_str());

                                                        let section_hdr = if has_pinned && pinned && !pinned_shown {
                                                            pinned_shown = true;
                                                            Some("已置顶")
                                                        } else if has_pinned && !pinned && !normal_shown {
                                                            normal_shown = true;
                                                            Some("备忘录")
                                                        } else {
                                                            None
                                                        };

                                                        view! {
                                                            {section_hdr.map(|h| view! {
                                                                <div class="dc-notes-group-lbl">{h}</div>
                                                            })}
                                                            <button
                                                                class=if is_sel { "dc-note-card is-selected" } else { "dc-note-card" }
                                                                on:click=move |_| open_note.run((id.clone(), folder.clone()))
                                                                on:contextmenu=move |ev| {
                                                                    let nid = id_ctx.clone();
                                                                    let is_tr = folder_ctx == "trash";
                                                                    let t_cp = title_copy.clone();
                                                                    let p_cp = preview_copy.clone();
                                                                    let items = if is_tr {
                                                                        let nid_r = nid.clone();
                                                                        let nid_d = nid.clone();
                                                                        vec![
                                                                            GlassMenuItem::action(
                                                                                "恢复备忘录",
                                                                                IconName::UNDO,
                                                                                Callback::new(move |_| restore_by_id.run(nid_r.clone())),
                                                                            ),
                                                                            GlassMenuItem::Separator,
                                                                            GlassMenuItem::danger(
                                                                                "彻底删除",
                                                                                IconName::TRASH,
                                                                                Callback::new(move |_| delete_by_id.run((nid_d.clone(), true))),
                                                                            ),
                                                                        ]
                                                                    } else {
                                                                        let nid_p = nid.clone();
                                                                        let nid_dup = nid.clone();
                                                                        let nid_del = nid.clone();
                                                                        let mut menu = vec![
                                                                            GlassMenuItem::action(
                                                                                if pinned { "取消置顶" } else { "置顶备忘录" },
                                                                                IconName::SPARKLES,
                                                                                Callback::new(move |_| toggle_pin_by_id.run(nid_p.clone())),
                                                                            ),
                                                                            GlassMenuItem::action(
                                                                                "创建副本",
                                                                                IconName::LAYERS,
                                                                                Callback::new(move |_| duplicate_note_by_id.run(nid_dup.clone())),
                                                                            ),
                                                                            GlassMenuItem::action(
                                                                                "复制标题与摘要",
                                                                                IconName::INFO,
                                                                                Callback::new(move |_| {
                                                                                    let text = if p_cp.is_empty() { t_cp.clone() } else { format!("{t_cp}\n{p_cp}") };
                                                                                    copy_to_clipboard(&text);
                                                                                    toast_with("已复制到剪贴板", Tone::Success, None);
                                                                                }),
                                                                            ),
                                                                        ];
                                                                        if !groups_ctx.is_empty() || !note_group.is_empty() {
                                                                            menu.push(GlassMenuItem::Separator);
                                                                            for g in &groups_ctx {
                                                                                if g.name != note_group {
                                                                                    let nid_g = nid.clone();
                                                                                    let gname = g.name.clone();
                                                                                    menu.push(GlassMenuItem::action(
                                                                                        format!("移入分组：{gname}"),
                                                                                        IconName::FOLDER_OPEN,
                                                                                        Callback::new(move |_| move_note_to_group.run((nid_g.clone(), gname.clone()))),
                                                                                    ));
                                                                                }
                                                                            }
                                                                            if !note_group.is_empty() {
                                                                                let nid_u = nid.clone();
                                                                                menu.push(GlassMenuItem::action(
                                                                                    "移出分组（未分组）",
                                                                                    IconName::LAYERS,
                                                                                    Callback::new(move |_| move_note_to_group.run((nid_u.clone(), String::new()))),
                                                                                ));
                                                                            }
                                                                        }
                                                                        menu.push(GlassMenuItem::Separator);
                                                                        menu.push(GlassMenuItem::danger(
                                                                            "移到最近删除",
                                                                            IconName::TRASH,
                                                                            Callback::new(move |_| delete_by_id.run((nid_del.clone(), false))),
                                                                        ));
                                                                        menu
                                                                    };
                                                                    ctx_menu.show(ev, items);
                                                                }
                                                            >
                                                                <div class="dc-note-card-top">
                                                                    <span class="dc-note-card-title">{note.title}</span>
                                                                    {(show_group_badge && !note_group_badge.is_empty()).then(|| view! {
                                                                        <Badge label=note_group_badge.clone() variant=BadgeVariant::Neutral />
                                                                    })}
                                                                    {note.pinned.then(|| view! {
                                                                        <Badge label="置顶" variant=BadgeVariant::Accent />
                                                                    })}
                                                                </div>
                                                                <div class="dc-note-card-meta">
                                                                    <span class="dc-note-card-time">{note.updated_at}</span>
                                                                    <span class="dc-note-card-preview">{note.preview}</span>
                                                                </div>
                                                            </button>
                                                        }
                                                    })
                                                    .collect_view()
                                                    .into_any()
                                            }}
                                        </div>
                                    </div>
                                </Card>
                            </div>

                            // Right editor card
                            <div class="dc-notes-editor-pane">
                                <Card>
                                    {move || {
                                        let Some(cur_id_val) = selected_id.get() else {
                                            return view! {
                                                <Empty
                                                    icon=IconName::LAYERS
                                                    title="选择或新建备忘录"
                                                    desc="从左侧列表中点击任意笔记开始阅读或编辑。"
                                                />
                                            }
                                            .into_any();
                                        };
                                        let in_trash = selected_folder.get() == "trash";
                                        let id_pin = cur_id_val.clone();
                                        let id_dup = cur_id_val.clone();
                                        let id_del = cur_id_val.clone();
                                        let id_res = cur_id_val.clone();
                                        let id_perm = cur_id_val.clone();
                                        view! {
                                            <div
                                                class="dc-native-card-pad dc-notes-editor-inner"
                                                on:keydown=move |ev| {
                                                    if (ev.ctrl_key() || ev.meta_key()) && ev.key().eq_ignore_ascii_case("s") {
                                                        ev.prevent_default();
                                                        save_current.run(());
                                                    }
                                                }
                                                on:contextmenu=move |ev| {
                                                    if in_trash {
                                                        return;
                                                    }
                                                    let cur_mode = view_mode.get_untracked();
                                                    let next_mode = match cur_mode.as_str() {
                                                        "edit" => ("切换到分栏预览", "split"),
                                                        "split" => ("切换到纯预览", "preview"),
                                                        _ => ("切换到编辑模式", "edit"),
                                                    };
                                                    ctx_menu.show(
                                                        ev,
                                                        vec![
                                                            GlassMenuItem::action_shortcut(
                                                                "撤销",
                                                                IconName::UNDO,
                                                                "Ctrl+Z",
                                                                Callback::new(move |_| exec_edit_command("undo")),
                                                            ),
                                                            GlassMenuItem::action(
                                                                "复制全文",
                                                                IconName::INFO,
                                                                Callback::new(move |_| {
                                                                    let full = format!("{}\n\n{}", edit_title.get_untracked(), edit_content.get_untracked());
                                                                    copy_to_clipboard(&full);
                                                                    toast_with("已复制全文到剪贴板", Tone::Success, None);
                                                                }),
                                                            ),
                                                            GlassMenuItem::Separator,
                                                            GlassMenuItem::action(
                                                                "插入待办清单",
                                                                IconName::SQUARE_CHECK,
                                                                Callback::new(move |_| apply_line_prefix.run("- [ ] ")),
                                                            ),
                                                            GlassMenuItem::action(
                                                                "插入当前时间",
                                                                IconName::CLOCK,
                                                                Callback::new(move |_| {
                                                                    let ts = current_timestamp_str();
                                                                    if let Some(next) = textarea_apply_format("dc-notes-textarea", &ts, "", "") {
                                                                        edit_content.set(next);
                                                                        edit_rev.update(|r| *r = r.wrapping_add(1));
                                                                        dirty.set(true);
                                                                    }
                                                                }),
                                                            ),
                                                            GlassMenuItem::action(
                                                                next_mode.0,
                                                                IconName::EYE,
                                                                Callback::new(move |_| view_mode.set(next_mode.1.to_string())),
                                                            ),
                                                            GlassMenuItem::Separator,
                                                            GlassMenuItem::action_shortcut(
                                                                "立即保存",
                                                                IconName::SPARKLES,
                                                                "Ctrl+S",
                                                                Callback::new(move |_| save_current.run(())),
                                                            ),
                                                        ],
                                                    );
                                                }
                                            >
                                                <div class="dc-notes-editor-bar">
                                                    <span class="dc-notes-timestamp">
                                                        {move || {
                                                            let ts = selected_updated.get();
                                                            if saving.get() {
                                                                "正在保存…".to_string()
                                                            } else if dirty.get() {
                                                                format!("{ts} · 未保存")
                                                            } else {
                                                                format!("{ts} · 已同步")
                                                            }
                                                        }}
                                                    </span>
                                                    <Cluster class="l-row--1">
                                                        {(!in_trash).then(|| view! {
                                                            {move || {
                                                                let pinned = selected_pinned.get();
                                                                let id_p = id_pin.clone();
                                                                view! {
                                                                    <Button
                                                                        label=if pinned { "取消置顶" } else { "置顶" }
                                                                        variant=if pinned { ButtonVariant::Primary } else { ButtonVariant::Secondary }
                                                                        size=Size::Sm
                                                                        on_click=Callback::new(move |_| toggle_pin_by_id.run(id_p.clone()))
                                                                    />
                                                                }
                                                            }}
                                                            <Button
                                                                label="副本"
                                                                variant=ButtonVariant::Secondary
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| duplicate_note_by_id.run(id_dup.clone()))
                                                            />
                                                            <Button
                                                                label="保存"
                                                                variant=ButtonVariant::Primary
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| save_current.run(()))
                                                            />
                                                            <Button
                                                                label="删除"
                                                                icon=IconName::TRASH
                                                                variant=ButtonVariant::Danger
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| delete_by_id.run((id_del.clone(), false)))
                                                            />
                                                        })}
                                                        {in_trash.then(|| view! {
                                                            <Button
                                                                label="恢复"
                                                                icon=IconName::UNDO
                                                                variant=ButtonVariant::Secondary
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| restore_by_id.run(id_res.clone()))
                                                            />
                                                            <Button
                                                                label="彻底删除"
                                                                icon=IconName::TRASH
                                                                variant=ButtonVariant::Danger
                                                                size=Size::Sm
                                                                on_click=Callback::new(move |_| delete_by_id.run((id_perm.clone(), true)))
                                                            />
                                                        })}
                                                    </Cluster>
                                                </div>

                                                <input
                                                    class="dc-notes-title-input"
                                                    type="text"
                                                    placeholder="输入标题…"
                                                    prop:disabled=in_trash
                                                    prop:value=move || edit_title.get()
                                                    on:input=move |ev| {
                                                        edit_title.set(event_target_value(&ev));
                                                        edit_rev.update(|r| *r = r.wrapping_add(1));
                                                        dirty.set(true);
                                                    }
                                                    on:blur=move |_| {
                                                        if dirty.get_untracked() {
                                                            save_current.run(());
                                                        }
                                                    }
                                                />

                                                {(!in_trash).then(|| view! {
                                                    <div class="dc-notes-fmt-bar">
                                                        <button type="button" class="dc-notes-fmt-btn" title="一级标题" on:click=move |_| apply_line_prefix.run("# ")>"H1"</button>
                                                        <button type="button" class="dc-notes-fmt-btn" title="二级标题" on:click=move |_| apply_line_prefix.run("## ")>"H2"</button>
                                                        <span class="dc-notes-fmt-sep" />
                                                        <button type="button" class="dc-notes-fmt-btn" title="粗体" on:click=move |_| apply_wrap.run(("**", "**", "粗体文本"))><strong>"B"</strong></button>
                                                        <button type="button" class="dc-notes-fmt-btn" title="斜体" on:click=move |_| apply_wrap.run(("*", "*", "斜体文本"))><em>"I"</em></button>
                                                        <button type="button" class="dc-notes-fmt-btn" title="删除线" on:click=move |_| apply_wrap.run(("~~", "~~", "删除文本"))><del>"S"</del></button>
                                                        <span class="dc-notes-fmt-sep" />
                                                        <button type="button" class="dc-notes-fmt-btn" title="待办清单" on:click=move |_| apply_line_prefix.run("- [ ] ")>"清单"</button>
                                                        <button type="button" class="dc-notes-fmt-btn" title="无序列表" on:click=move |_| apply_line_prefix.run("- ")>"列表"</button>
                                                        <button type="button" class="dc-notes-fmt-btn" title="引用" on:click=move |_| apply_line_prefix.run("> ")>"引用"</button>
                                                        <button type="button" class="dc-notes-fmt-btn" title="行内代码" on:click=move |_| apply_wrap.run(("`", "`", "code"))>"代码"</button>
                                                        <button type="button" class="dc-notes-fmt-btn" title="分割线" on:click=move |_| apply_wrap.run(("\n---\n", "", ""))>"分割线"</button>
                                                    </div>
                                                })}

                                                {move || {
                                                    let mode = view_mode.get();
                                                    let show_editor = mode == "edit" || mode == "split";
                                                    let show_preview = mode == "preview" || mode == "split";
                                                    let ws_cls = if mode == "split" {
                                                        "dc-notes-workspace is-split"
                                                    } else {
                                                        "dc-notes-workspace"
                                                    };
                                                    view! {
                                                        <div class=ws_cls>
                                                            {show_editor.then(|| view! {
                                                                <textarea
                                                                    id="dc-notes-textarea"
                                                                    class="dc-textarea dc-notes-body-input"
                                                                    placeholder="开始记录想法，支持 Markdown 标题、清单与代码块…（Ctrl+S 保存）"
                                                                    prop:disabled=in_trash
                                                                    prop:value=move || edit_content.get()
                                                                    on:input=move |ev| {
                                                                        edit_content.set(event_target_value(&ev));
                                                                        edit_rev.update(|r| *r = r.wrapping_add(1));
                                                                        dirty.set(true);
                                                                    }
                                                                    on:blur=move |_| {
                                                                        if dirty.get_untracked() {
                                                                            save_current.run(());
                                                                        }
                                                                    }
                                                                />
                                                            })}
                                                            {show_preview.then(|| view! {
                                                                <div class="dc-notes-preview">
                                                                    {move || {
                                                                        let content = edit_content.get();
                                                                        if content.trim().is_empty() {
                                                                            return view! {
                                                                                <div class="dc-app-empty-sm">"暂无正文内容"</div>
                                                                            }.into_any();
                                                                        }
                                                                        render_markdown_preview(
                                                                            content,
                                                                            in_trash,
                                                                            Callback::new(move |line_idx| {
                                                                                let cur = edit_content.get_untracked();
                                                                                let next = toggle_markdown_checkbox(&cur, line_idx);
                                                                                edit_content.set(next);
                                                                                edit_rev.update(|r| *r = r.wrapping_add(1));
                                                                                dirty.set(true);
                                                                                save_current.run(());
                                                                            }),
                                                                        )
                                                                        .into_any()
                                                                    }}
                                                                </div>
                                                            })}
                                                        </div>
                                                    }
                                                }}

                                                <div class="dc-notes-status-bar">
                                                    {move || {
                                                        let text = edit_content.get();
                                                        let chars = text.chars().filter(|c| !c.is_whitespace()).count();
                                                        let lines = if text.is_empty() { 0 } else { text.lines().count() };
                                                        let mins = if chars == 0 {
                                                            0
                                                        } else {
                                                            ((chars as f64) / 300.0).ceil().max(1.0) as usize
                                                        };
                                                        view! {
                                                            <span>{format!("{chars} 字 · {lines} 行 · 预计阅读 {mins} 分钟")}</span>
                                                            <span>"Ctrl+S 保存 · 右键菜单可用"</span>
                                                        }
                                                    }}
                                                </div>
                                            </div>
                                        }
                                        .into_any()
                                    }}
                                </Card>
                            </div>
                        </div>
                    </Stack>
                </ScrollArea>
                <div class="c-topveil"></div>
            </Main>
        </AppShell>
    }
}
