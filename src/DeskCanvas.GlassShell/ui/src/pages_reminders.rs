use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::Deserialize;
use serde_json::json;

use crate::ipc::{close_window, ipc_call, minimize_window, toggle_maximize_window};
use crate::set_shell_theme;
use crate::ui_helpers::{copy_to_clipboard, use_glass_context_menu, GlassMenuItem};

#[derive(Clone, Debug, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ReminderListDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    name: String,
    #[serde(default)]
    color: String,
}

#[derive(Clone, Debug, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ReminderItemDto {
    #[serde(default)]
    id: String,
    #[serde(default)]
    list_id: String,
    #[serde(default)]
    title: String,
    #[serde(default)]
    notes: String,
    #[serde(default)]
    is_completed: bool,
    #[serde(default)]
    flagged: bool,
    #[serde(default)]
    priority: i32,
    #[serde(default)]
    due_date: Option<String>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct RemindersSnapshotDto {
    #[serde(default)]
    lists: Vec<ReminderListDto>,
    #[serde(default)]
    items: Vec<ReminderItemDto>,
}

fn today_iso() -> String {
    let d = js_sys::Date::new_0();
    format!(
        "{:04}-{:02}-{:02}",
        d.get_full_year(),
        d.get_month() + 1,
        d.get_date()
    )
}

#[component]
pub fn RemindersPage() -> impl IntoView {
    let ctx_menu = use_glass_context_menu();
    let nav_hidden = RwSignal::new(false);
    let snap = RwSignal::new(RemindersSnapshotDto::default());
    // "smart:today" | "smart:scheduled" | "smart:all" | "smart:flagged" | "list:<id>"
    let active_view = RwSignal::new("smart:all".to_string());
    let show_completed = RwSignal::new(false);
    let search_q = RwSignal::new(String::new());

    // Quick add state
    let new_title = RwSignal::new(String::new());
    let new_due = RwSignal::new(String::new());
    let new_priority = RwSignal::new(0i32);

    // Inline edit state
    let editing_item = RwSignal::new(Option::<ReminderItemDto>::None);
    let edit_title = RwSignal::new(String::new());
    let edit_notes = RwSignal::new(String::new());
    let edit_due = RwSignal::new(String::new());
    let edit_priority = RwSignal::new(0i32);

    // Add list inline state
    let adding_list = RwSignal::new(false);
    let new_list_name = RwSignal::new(String::new());
    let new_list_color = RwSignal::new("#007AFF".to_string());

    let load = Callback::new(move |_: ()| {
        spawn_local(async move {
            match ipc_call::<RemindersSnapshotDto>("reminders.list", json!({})).await {
                Ok(res) => snap.set(res),
                Err(e) => {
                    toast_with(format!("加载提醒事项失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    load.run(());

    let begin_edit = Callback::new(move |item: ReminderItemDto| {
        edit_title.set(item.title.clone());
        edit_notes.set(item.notes.clone());
        edit_due.set(item.due_date.clone().unwrap_or_default());
        edit_priority.set(item.priority);
        editing_item.set(Some(item));
    });

    let save_edit = Callback::new(move |_: ()| {
        let Some(orig) = editing_item.get_untracked() else {
            return;
        };
        let title = edit_title.get_untracked().trim().to_string();
        if title.is_empty() {
            toast_with("提醒标题不能为空", Tone::Warning, None);
            return;
        }
        let notes = edit_notes.get_untracked().trim().to_string();
        let due_raw = edit_due.get_untracked().trim().to_string();
        let due_val = if due_raw.is_empty() { None } else { Some(due_raw) };
        let priority = edit_priority.get_untracked();

        spawn_local(async move {
            match ipc_call::<RemindersSnapshotDto>(
                "reminders.upsert",
                json!({
                    "item": {
                        "id": orig.id,
                        "listId": orig.list_id,
                        "title": title,
                        "notes": notes,
                        "isCompleted": orig.is_completed,
                        "flagged": orig.flagged,
                        "priority": priority,
                        "dueDate": due_val
                    }
                }),
            )
            .await
            {
                Ok(res) => {
                    snap.set(res);
                    editing_item.set(None);
                    toast_with("已保存修改", Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("保存失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let add_item = Callback::new(move |_: ()| {
        let title = new_title.get_untracked().trim().to_string();
        if title.is_empty() {
            toast_with("请输入提醒事项内容", Tone::Warning, None);
            return;
        }
        let view = active_view.get_untracked();
        let list_id = if let Some(rest) = view.strip_prefix("list:") {
            rest.to_string()
        } else {
            snap.get_untracked()
                .lists
                .first()
                .map(|l| l.id.clone())
                .unwrap_or_else(|| "default".to_string())
        };
        let due_raw = new_due.get_untracked().trim().to_string();
        let due_val = if !due_raw.is_empty() {
            Some(due_raw)
        } else if view == "smart:today" {
            Some(today_iso())
        } else {
            None
        };
        let flagged = view == "smart:flagged";
        let priority = new_priority.get_untracked();

        spawn_local(async move {
            match ipc_call::<RemindersSnapshotDto>(
                "reminders.upsert",
                json!({
                    "item": {
                        "listId": list_id,
                        "title": title,
                        "notes": "",
                        "isCompleted": false,
                        "flagged": flagged,
                        "priority": priority,
                        "dueDate": due_val
                    }
                }),
            )
            .await
            {
                Ok(res) => {
                    snap.set(res);
                    new_title.set(String::new());
                    new_due.set(String::new());
                    new_priority.set(0);
                }
                Err(e) => {
                    toast_with(format!("添加失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let toggle_field = Callback::new(move |(id, field): (String, &'static str)| {
        spawn_local(async move {
            match ipc_call::<RemindersSnapshotDto>(
                "reminders.toggle",
                json!({ "id": id, "field": field }),
            )
            .await
            {
                Ok(res) => snap.set(res),
                Err(e) => {
                    toast_with(format!("更新失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let delete_item = Callback::new(move |id: String| {
        spawn_local(async move {
            match ipc_call::<RemindersSnapshotDto>("reminders.delete", json!({ "id": id })).await {
                Ok(res) => snap.set(res),
                Err(e) => {
                    toast_with(format!("删除失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let submit_list = Callback::new(move |_: ()| {
        let name = new_list_name.get_untracked().trim().to_string();
        if name.is_empty() {
            toast_with("请输入新列表名称", Tone::Warning, None);
            return;
        }
        let color = new_list_color.get_untracked();
        spawn_local(async move {
            match ipc_call::<RemindersSnapshotDto>(
                "reminders.addList",
                json!({ "name": name, "color": color }),
            )
            .await
            {
                Ok(res) => {
                    snap.set(res);
                    new_list_name.set(String::new());
                    adding_list.set(false);
                }
                Err(e) => {
                    toast_with(format!("创建列表失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let counts = Memo::new(move |_| {
        let s = snap.get();
        let today = today_iso();
        let mut c_today = 0usize;
        let mut c_sched = 0usize;
        let mut c_all = 0usize;
        let mut c_flag = 0usize;
        for it in &s.items {
            if it.is_completed {
                continue;
            }
            c_all += 1;
            if it.flagged {
                c_flag += 1;
            }
            if let Some(d) = &it.due_date {
                if !d.is_empty() {
                    c_sched += 1;
                    if d.as_str() <= today.as_str() {
                        c_today += 1;
                    }
                }
            }
        }
        (c_today, c_sched, c_all, c_flag)
    });

    let visible_items = Memo::new(move |_| {
        let s = snap.get();
        let view = active_view.get();
        let inc_done = show_completed.get();
        let q = search_q.get().trim().to_lowercase();
        let today = today_iso();

        let mut list: Vec<ReminderItemDto> = s
            .items
            .into_iter()
            .filter(|it| inc_done || !it.is_completed)
            .filter(|it| match view.as_str() {
                "smart:today" => it
                    .due_date
                    .as_deref()
                    .map(|d| !d.is_empty() && d <= today.as_str())
                    .unwrap_or(false),
                "smart:scheduled" => it
                    .due_date
                    .as_deref()
                    .map(|d| !d.is_empty())
                    .unwrap_or(false),
                "smart:flagged" => it.flagged,
                "smart:all" => true,
                other => {
                    if let Some(lid) = other.strip_prefix("list:") {
                        it.list_id == lid
                    } else {
                        true
                    }
                }
            })
            .filter(|it| {
                if q.is_empty() {
                    true
                } else {
                    it.title.to_lowercase().contains(&q) || it.notes.to_lowercase().contains(&q)
                }
            })
            .collect();

        list.sort_by(|a, b| {
            a.is_completed
                .cmp(&b.is_completed)
                .then_with(|| b.priority.cmp(&a.priority))
        });
        list
    });

    let header_title = Memo::new(move |_| {
        let view = active_view.get();
        match view.as_str() {
            "smart:today" => "今天".to_string(),
            "smart:scheduled" => "计划".to_string(),
            "smart:all" => "全部".to_string(),
            "smart:flagged" => "旗标".to_string(),
            other => {
                if let Some(lid) = other.strip_prefix("list:") {
                    if let Some(l) = snap.get().lists.into_iter().find(|x| x.id == lid) {
                        return l.name;
                    }
                }
                "提醒事项".to_string()
            }
        }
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
                    {move || {
                        let t = header_title.get();
                        let n = visible_items.get().len();
                        view! { <ToolbarTitle title=t subtitle=format!("{n} 项") /> }
                    }}
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        {move || {
                            let showing = show_completed.get();
                            let lbl = if showing { "隐藏已完成" } else { "显示已完成" };
                            view! {
                                <Button
                                    label=lbl
                                    icon=IconName::EYE
                                    variant=if showing { ButtonVariant::Primary } else { ButtonVariant::Secondary }
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| show_completed.update(|v| *v = !*v))
                                />
                            }
                        }}
                        <Button
                            label="刷新"
                            icon=IconName::REFRESH_CW
                            variant=ButtonVariant::Plain
                            size=Size::Sm
                            on_click=Callback::new(move |_| load.run(()))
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
                    <NavSection label="智能列表" />
                    {move || {
                        let (c_today, c_sched, c_all, c_flag) = counts.get();
                        view! {
                            <NavItem
                                label=format!("今天（{c_today}）")
                                icon=IconName::CLOCK
                                selected=Signal::derive(move || active_view.get() == "smart:today")
                                on_click=Callback::new(move |_| active_view.set("smart:today".to_string()))
                            />
                            <NavItem
                                label=format!("计划（{c_sched}）")
                                icon=IconName::LAYERS
                                selected=Signal::derive(move || active_view.get() == "smart:scheduled")
                                on_click=Callback::new(move |_| active_view.set("smart:scheduled".to_string()))
                            />
                            <NavItem
                                label=format!("全部（{c_all}）")
                                icon=IconName::SQUARE_CHECK
                                selected=Signal::derive(move || active_view.get() == "smart:all")
                                on_click=Callback::new(move |_| active_view.set("smart:all".to_string()))
                            />
                            <NavItem
                                label=format!("旗标（{c_flag}）")
                                icon=IconName::SPARKLES
                                selected=Signal::derive(move || active_view.get() == "smart:flagged")
                                on_click=Callback::new(move |_| active_view.set("smart:flagged".to_string()))
                            />
                        }
                    }}
                </NavGroup>

                <NavGroup>
                    <NavSection label="我的列表" />
                    {move || {
                        let s = snap.get();
                        s.lists.into_iter().map(|l| {
                            let lid = l.id.clone();
                            let key_sel = format!("list:{lid}");
                            let key_click = key_sel.clone();
                            let dot_color = if l.color.trim().is_empty() { "#007AFF".to_string() } else { l.color.clone() };
                            let count = s.items.iter().filter(|i| !i.is_completed && i.list_id == lid).count();
                            view! {
                                <button
                                    type="button"
                                    class="dc-folder-row"
                                    style=move || if active_view.get() == key_sel {
                                        "background:color-mix(in srgb, var(--accent) 16%, transparent);color:var(--accent);font-weight:600;"
                                    } else {
                                        ""
                                    }
                                    on:click=move |_| active_view.set(key_click.clone())
                                >
                                    <span class="dc-color-dot" style=format!("background:{dot_color};") />
                                    <span class="dc-folder-name">{format!("{}（{count}）", l.name)}</span>
                                </button>
                            }
                        }).collect_view()
                    }}
                    <div style="padding: 6px 8px 0;">
                        <Button
                            label="新建列表"
                            icon=IconName::PLUS
                            variant=ButtonVariant::Secondary
                            size=Size::Sm
                            on_click=Callback::new(move |_| adding_list.update(|v| *v = !*v))
                        />
                    </div>
                </NavGroup>
            </NavColumn>

            <Main>
                <ScrollArea>
                    <div
                        style="padding: 4px 20px 20px;"
                        on:contextmenu=move |ev| {
                            let showing = show_completed.get_untracked();
                            ctx_menu.show(
                                ev,
                                vec![
                                    GlassMenuItem::action(
                                        if showing { "隐藏已完成事项" } else { "显示已完成事项" },
                                        IconName::EYE,
                                        Callback::new(move |_| show_completed.update(|v| *v = !*v)),
                                    ),
                                    GlassMenuItem::action(
                                        "新建自定义列表",
                                        IconName::PLUS,
                                        Callback::new(move |_| adding_list.set(true)),
                                    ),
                                    GlassMenuItem::Separator,
                                    GlassMenuItem::action(
                                        "刷新列表",
                                        IconName::REFRESH_CW,
                                        Callback::new(move |_| load.run(())),
                                    ),
                                ],
                            );
                        }
                    >
                    <Stack>
                        {move || adding_list.get().then(|| view! {
                            <Card>
                                <div class="dc-native-card-pad">
                                    <SectionTitle>"新建自定义列表"</SectionTitle>
                                    <Cluster class="l-row--2">
                                        <Field
                                            value=Signal::derive(move || new_list_name.get())
                                            placeholder="输入列表名称，例如：工作、购物清单…"
                                            on_input=Callback::new(move |v| new_list_name.set(v))
                                        />
                                        <Button
                                            label="创建"
                                            icon=IconName::PLUS
                                            variant=ButtonVariant::Primary
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| submit_list.run(()))
                                        />
                                        <Button
                                            label="取消"
                                            variant=ButtonVariant::Plain
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| adding_list.set(false))
                                        />
                                    </Cluster>
                                    <div class="dc-color-swatches" style="margin-top: 8px; align-items: center; flex-wrap: wrap;">
                                        {["#007AFF", "#34C759", "#FF9500", "#FF3B30", "#AF52DE", "#5856D6"]
                                            .into_iter()
                                            .map(|hex| {
                                                let active = new_list_color.get() == hex;
                                                let style = format!("background:{hex};");
                                                view! {
                                                    <button
                                                        class=if active { "dc-swatch is-active" } else { "dc-swatch" }
                                                        style=style
                                                        on:click=move |_| new_list_color.set(hex.to_string())
                                                    />
                                                }
                                            })
                                            .collect_view()}
                                        <ColorWell
                                            value=Signal::derive(move || new_list_color.get())
                                            show_hex=true
                                            on_change=Callback::new(move |hex: String| new_list_color.set(hex))
                                        />
                                    </div>
                                </div>
                            </Card>
                        })}

                        {move || editing_item.get().is_some().then(|| view! {
                            <Card>
                                <div class="dc-native-card-pad">
                                    <SectionTitle>"编辑提醒事项"</SectionTitle>
                                    <div class="dc-cal-form-grid">
                                        <Field
                                            value=Signal::derive(move || edit_title.get())
                                            placeholder="提醒标题"
                                            on_input=Callback::new(move |v| edit_title.set(v))
                                        />
                                        <Field
                                            value=Signal::derive(move || edit_notes.get())
                                            placeholder="备注说明（可选）"
                                            on_input=Callback::new(move |v| edit_notes.set(v))
                                        />
                                        <input
                                            class="dc-native-date"
                                            type="date"
                                            prop:value=move || edit_due.get()
                                            on:input=move |ev| edit_due.set(event_target_value(&ev))
                                        />
                                        <Segmented
                                            options=vec![
                                                SegmentedOption::new("0", "无"),
                                                SegmentedOption::new("1", "!"),
                                                SegmentedOption::new("2", "!!"),
                                                SegmentedOption::new("3", "!!!"),
                                            ]
                                            value=Signal::derive(move || edit_priority.get().to_string())
                                            on_change=Callback::new(move |v: String| {
                                                edit_priority.set(v.parse::<i32>().unwrap_or(0));
                                            })
                                        />
                                    </div>
                                    <div style="margin-top: 10px;">
                                        <Cluster class="l-row--1">
                                            <Button
                                                label="保存修改"
                                                variant=ButtonVariant::Primary
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| save_edit.run(()))
                                            />
                                            <Button
                                                label="取消"
                                                variant=ButtonVariant::Plain
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| editing_item.set(None))
                                            />
                                        </Cluster>
                                    </div>
                                </div>
                            </Card>
                        })}

                        <Card>
                            <div class="dc-native-card-pad">
                                <Cluster class="l-row--2">
                                    <div style="flex: 1; min-width: 220px;">
                                        <Field
                                            value=Signal::derive(move || new_title.get())
                                            placeholder="快速添加一条新提醒…"
                                            on_input=Callback::new(move |v| new_title.set(v))
                                        />
                                    </div>
                                    <input
                                        class="dc-native-date"
                                        type="date"
                                        prop:value=move || new_due.get()
                                        on:input=move |ev| new_due.set(event_target_value(&ev))
                                    />
                                    <Segmented
                                        options=vec![
                                            SegmentedOption::new("0", "无"),
                                            SegmentedOption::new("1", "!"),
                                            SegmentedOption::new("2", "!!"),
                                            SegmentedOption::new("3", "!!!"),
                                        ]
                                        value=Signal::derive(move || new_priority.get().to_string())
                                        on_change=Callback::new(move |v: String| {
                                            new_priority.set(v.parse::<i32>().unwrap_or(0));
                                        })
                                    />
                                    <Button
                                        label="添加"
                                        icon=IconName::PLUS
                                        variant=ButtonVariant::Primary
                                        size=Size::Sm
                                        on_click=Callback::new(move |_| add_item.run(()))
                                    />
                                </Cluster>
                            </div>
                        </Card>

                        <Cluster class="l-row--2">
                            <SearchField
                                value=Signal::derive(move || search_q.get())
                                placeholder="搜索当前列表中的提醒事项…"
                                width=260
                                on_input=Callback::new(move |v| search_q.set(v))
                            />
                            {move || {
                                let n = visible_items.get().len();
                                view! { <Badge label=format!("{n} 条提醒") variant=BadgeVariant::Neutral /> }
                            }}
                        </Cluster>

                        <Card>
                            {move || {
                                let items = visible_items.get();
                                if items.is_empty() {
                                    return view! {
                                        <Empty
                                            icon=IconName::SQUARE_CHECK
                                            title="当前列表暂无提醒事项"
                                            desc="在上方输入标题并点击「添加」，数据会自动与桌面提醒小组件保持同步。"
                                        />
                                    }
                                    .into_any();
                                }
                                let today = today_iso();
                                items
                                    .into_iter()
                                    .map(|item| {
                                        let id_done = item.id.clone();
                                        let id_flag = item.id.clone();
                                        let id_del = item.id.clone();
                                        let item_edit_click = item.clone();
                                        let item_ctx = item.clone();
                                        let prio_str = match item.priority {
                                            1 => "!",
                                            2 => "!!",
                                            3 => "!!!",
                                            _ => "",
                                        };
                                        let overdue = item
                                            .due_date
                                            .as_deref()
                                            .map(|d| !d.is_empty() && d < today.as_str() && !item.is_completed)
                                            .unwrap_or(false);
                                        view! {
                                            <div
                                                class=if item.is_completed { "c-row dc-rem-item is-done" } else { "c-row dc-rem-item" }
                                                on:contextmenu=move |ev| {
                                                    let it = item_ctx.clone();
                                                    let id_d = it.id.clone();
                                                    let id_f = it.id.clone();
                                                    let id_rm = it.id.clone();
                                                    let title_cp = it.title.clone();
                                                    let is_done = it.is_completed;
                                                    let is_flag = it.flagged;
                                                    let it_ed = it.clone();
                                                    ctx_menu.show(
                                                        ev,
                                                        vec![
                                                            GlassMenuItem::action(
                                                                if is_done { "标记为未完成" } else { "标记为已完成" },
                                                                IconName::SQUARE_CHECK,
                                                                Callback::new(move |_| toggle_field.run((id_d.clone(), "completed"))),
                                                            ),
                                                            GlassMenuItem::action(
                                                                "编辑提醒与备注",
                                                                IconName::SLIDERS,
                                                                Callback::new(move |_| begin_edit.run(it_ed.clone())),
                                                            ),
                                                            GlassMenuItem::action(
                                                                if is_flag { "取消旗标" } else { "添加旗标" },
                                                                IconName::SPARKLES,
                                                                Callback::new(move |_| toggle_field.run((id_f.clone(), "flagged"))),
                                                            ),
                                                            GlassMenuItem::action(
                                                                "复制内容",
                                                                IconName::INFO,
                                                                Callback::new(move |_| {
                                                                    copy_to_clipboard(&title_cp);
                                                                    toast_with("已复制到剪贴板", Tone::Success, None);
                                                                }),
                                                            ),
                                                            GlassMenuItem::Separator,
                                                            GlassMenuItem::danger(
                                                                "删除提醒",
                                                                IconName::TRASH,
                                                                Callback::new(move |_| delete_item.run(id_rm.clone())),
                                                            ),
                                                        ],
                                                    );
                                                }
                                            >
                                                <button
                                                    class=if item.is_completed { "dc-rem-check is-checked" } else { "dc-rem-check" }
                                                    on:click=move |_| toggle_field.run((id_done.clone(), "completed"))
                                                    title="切换完成状态"
                                                >
                                                    {item.is_completed.then(|| view! {
                                                        <svg width="11" height="11" viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"><polyline points="20 6 9 17 4 12"/></svg>
                                                    })}
                                                </button>
                                                <div
                                                    class="dc-rem-body"
                                                    style="cursor:pointer;"
                                                    on:click=move |_| begin_edit.run(item_edit_click.clone())
                                                >
                                                    <div class="dc-rem-item-title">
                                                        {(!prio_str.is_empty()).then(|| view! {
                                                            <span class="dc-rem-prio">{prio_str}</span>
                                                        })}
                                                        <span>{item.title}</span>
                                                    </div>
                                                    {(!item.notes.is_empty()).then(|| view! {
                                                        <div class="dc-rem-item-notes">{item.notes}</div>
                                                    })}
                                                    {item.due_date.as_ref().filter(|d| !d.is_empty()).map(|d| view! {
                                                        <div class=if overdue { "dc-rem-due is-overdue" } else { "dc-rem-due" }>
                                                            {d.clone()}
                                                        </div>
                                                    })}
                                                </div>
                                                <Cluster class="l-row--1">
                                                    <Button
                                                        label=if item.flagged { "已加旗标" } else { "旗标" }
                                                        variant=if item.flagged { ButtonVariant::Primary } else { ButtonVariant::Plain }
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| toggle_field.run((id_flag.clone(), "flagged")))
                                                    />
                                                    <Button
                                                        label="删除"
                                                        icon=IconName::TRASH
                                                        variant=ButtonVariant::Danger
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| delete_item.run(id_del.clone()))
                                                    />
                                                </Cluster>
                                            </div>
                                        }
                                    })
                                    .collect_view()
                                    .into_any()
                            }}
                        </Card>
                    </Stack>
                    </div>
                </ScrollArea>
                <div class="c-topveil"></div>
            </Main>
        </AppShell>
    }
}
