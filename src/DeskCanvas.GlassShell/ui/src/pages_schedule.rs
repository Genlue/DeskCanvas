use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::{Deserialize, Serialize};
use serde_json::json;

use crate::ipc::{close_window, ipc_call, minimize_window, toggle_maximize_window};
use crate::set_shell_theme;
use crate::ui_helpers::{copy_to_clipboard, use_glass_context_menu, GlassMenuItem};

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct PeriodDto {
    #[serde(default)]
    label: String,
    #[serde(default)]
    start: String,
    #[serde(default)]
    end: String,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct CourseEntryDto {
    #[serde(default)]
    day: i32,
    #[serde(default)]
    periods: Vec<i32>,
    #[serde(default)]
    weeks: String,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct CourseDto {
    #[serde(default)]
    name: String,
    #[serde(default)]
    teacher: String,
    #[serde(default)]
    room: String,
    #[serde(default)]
    color: String,
    #[serde(default)]
    note: String,
    #[serde(default)]
    entries: Vec<CourseEntryDto>,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct TimetableModelDto {
    #[serde(default = "default_version")]
    version: i32,
    #[serde(default)]
    name: String,
    #[serde(default)]
    start_date: String,
    #[serde(default = "default_total_weeks")]
    total_weeks: i32,
    #[serde(default)]
    current_week_override: i32,
    #[serde(default)]
    periods: Vec<PeriodDto>,
    #[serde(default)]
    courses: Vec<CourseDto>,
    #[serde(default = "default_true")]
    show_weekend: bool,
    #[serde(default = "default_true")]
    show_room: bool,
    #[serde(default)]
    show_teacher: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ImportIssueDto {
    #[serde(default)]
    severity: String,
    #[serde(default)]
    message: String,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ImportValidationDto {
    #[serde(default)]
    cancelled: bool,
    #[serde(default)]
    file_name: String,
    #[serde(default)]
    ok: bool,
    #[serde(default)]
    course_count: i32,
    #[serde(default)]
    entry_count: i32,
    #[serde(default)]
    period_count: i32,
    #[serde(default)]
    issues: Vec<ImportIssueDto>,
    #[serde(default)]
    normalized_model: Option<TimetableModelDto>,
}

#[derive(Clone, Debug, Default, Deserialize)]
struct PromptGuideDto {
    #[serde(default)]
    prompt: String,
}

#[derive(Clone, Debug, Default, Deserialize)]
struct CopyOkDto {
    #[serde(default)]
    ok: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ExportFileDto {
    #[serde(default)]
    cancelled: bool,
    #[serde(default)]
    file_name: String,
}

fn default_version() -> i32 {
    1
}
fn default_total_weeks() -> i32 {
    18
}
fn default_true() -> bool {
    true
}

const COURSE_COLORS: &[(&str, &str)] = &[
    ("#007AFF", "晴空蓝"),
    ("#34C759", "翡翠绿"),
    ("#FF9500", "琥珀橙"),
    ("#AF52DE", "紫罗兰"),
    ("#FF3B30", "珊瑚红"),
    ("#5AC8FA", "冰川青"),
    ("#FF2D55", "莓果粉"),
    ("#5856D6", "靛青蓝"),
];

const WEEKDAYS: &[(&str, i32)] = &[
    ("周一", 1),
    ("周二", 2),
    ("周三", 3),
    ("周四", 4),
    ("周五", 5),
    ("周六", 6),
    ("周日", 7),
];

fn js_today_weekday_1_to_7() -> i32 {
    let d = js_sys::Date::new_0();
    let dow = d.get_day() as i32;
    if dow == 0 { 7 } else { dow }
}

fn js_this_monday_iso() -> String {
    let now = js_sys::Date::new_0();
    let dow = now.get_day() as i32;
    let offset = if dow == 0 { 6 } else { dow - 1 };
    let mon = js_sys::Date::new_with_year_month_day(
        now.get_full_year(),
        now.get_month() as i32,
        now.get_date() as i32 - offset,
    );
    format!("{:04}-{:02}-{:02}", mon.get_full_year(), mon.get_month() + 1, mon.get_date())
}

fn add_minutes_hhmm(hhmm: &str, add_mins: i32) -> String {
    let mut it = hhmm.split(':');
    let h = it.next().and_then(|s| s.parse::<i32>().ok()).unwrap_or(8);
    let m = it.next().and_then(|s| s.parse::<i32>().ok()).unwrap_or(0);
    let total = (h * 60 + m + add_mins).clamp(0, 23 * 60 + 59);
    format!("{:02}:{:02}", total / 60, total % 60)
}

fn preset_periods_10() -> Vec<PeriodDto> {
    [
        ("1", "08:00", "08:45"),
        ("2", "08:55", "09:40"),
        ("3", "10:00", "10:45"),
        ("4", "10:55", "11:40"),
        ("5", "14:00", "14:45"),
        ("6", "14:55", "15:40"),
        ("7", "16:00", "16:45"),
        ("8", "16:55", "17:40"),
        ("9", "19:00", "19:45"),
        ("10", "19:55", "20:40"),
    ]
    .into_iter()
    .map(|(l, s, e)| PeriodDto { label: l.to_string(), start: s.to_string(), end: e.to_string() })
    .collect()
}

fn preset_periods_12() -> Vec<PeriodDto> {
    [
        ("1", "08:00", "08:45"),
        ("2", "08:55", "09:40"),
        ("3", "10:00", "10:45"),
        ("4", "10:55", "11:40"),
        ("5", "14:00", "14:45"),
        ("6", "14:55", "15:40"),
        ("7", "16:00", "16:45"),
        ("8", "16:55", "17:40"),
        ("9", "18:30", "19:15"),
        ("10", "19:25", "20:10"),
        ("11", "20:20", "21:05"),
        ("12", "21:15", "22:00"),
    ]
    .into_iter()
    .map(|(l, s, e)| PeriodDto { label: l.to_string(), start: s.to_string(), end: e.to_string() })
    .collect()
}

fn calc_current_week(start_date: &str, total_weeks: i32, override_week: i32) -> i32 {
    let max_w = total_weeks.max(1);
    if override_week > 0 {
        return override_week.clamp(1, max_w);
    }
    let parts: Vec<i32> = start_date
        .split('-')
        .filter_map(|p| p.parse::<i32>().ok())
        .collect();
    if parts.len() == 3 {
        let start = js_sys::Date::new_with_year_month_day(
            parts[0] as u32,
            parts[1] - 1,
            parts[2],
        );
        let now = js_sys::Date::new_0();
        let diff_days = ((now.get_time() - start.get_time()) / 86_400_000.0).floor() as i32;
        if diff_days >= 0 {
            return ((diff_days / 7) + 1).clamp(1, max_w);
        }
    }
    1
}

fn week_matches(rule: &str, week: i32) -> bool {
    let trimmed = rule.trim();
    if trimmed.is_empty() || trimmed == "*" || trimmed == "全周" || trimmed.eq_ignore_ascii_case("all") {
        return true;
    }
    for token in trimmed.split(|c| c == ',' || c == '，' || c == ';' || c == '；') {
        let t = token.trim();
        if t.is_empty() {
            continue;
        }
        let odd_only = t.contains('单') || t.ends_with('o') || t.ends_with('O');
        let even_only = t.contains('双') || t.ends_with('e') || t.ends_with('E');
        let cleaned: String = t
            .chars()
            .filter(|c| c.is_ascii_digit() || *c == '-')
            .collect();
        if let Some((a, b)) = cleaned.split_once('-') {
            if let (Ok(lo), Ok(hi)) = (a.parse::<i32>(), b.parse::<i32>()) {
                if week >= lo && week <= hi {
                    if odd_only && week % 2 == 0 {
                        continue;
                    }
                    if even_only && week % 2 != 0 {
                        continue;
                    }
                    return true;
                }
            }
        } else if let Ok(single) = cleaned.parse::<i32>() {
            if single == week {
                return true;
            }
        }
    }
    false
}

fn format_period_range(periods: &[i32], defs: &[PeriodDto]) -> String {
    if periods.is_empty() {
        return String::new();
    }
    let min_p = *periods.iter().min().unwrap_or(&1);
    let max_p = *periods.iter().max().unwrap_or(&min_p);
    let start_t = defs
        .get((min_p - 1).max(0) as usize)
        .map(|p| p.start.as_str())
        .unwrap_or("");
    let end_t = defs
        .get((max_p - 1).max(0) as usize)
        .map(|p| p.end.as_str())
        .unwrap_or("");
    let span = if min_p == max_p {
        format!("第{min_p}节")
    } else {
        format!("第{min_p}-{max_p}节")
    };
    if !start_t.is_empty() && !end_t.is_empty() {
        format!("{span} · {start_t}–{end_t}")
    } else {
        span
    }
}

#[component]
pub fn SchedulePage() -> impl IntoView {
    let ctx_menu = use_glass_context_menu();
    let nav_hidden = RwSignal::new(false);
    let model = RwSignal::new(TimetableModelDto::default());
    let loaded = RwSignal::new(false);
    let active_tab = RwSignal::new("week".to_string());
    let view_week = RwSignal::new(1i32);

    let show_editor = RwSignal::new(false);
    let editing_idx = RwSignal::new(None::<usize>);
    let editing_entry_idx = RwSignal::new(0usize);
    let f_name = RwSignal::new(String::new());
    let f_room = RwSignal::new(String::new());
    let f_teacher = RwSignal::new(String::new());
    let f_color = RwSignal::new("#007AFF".to_string());
    let f_day = RwSignal::new(1i32);
    let f_start_p = RwSignal::new(1i32);
    let f_end_p = RwSignal::new(2i32);
    let f_weeks = RwSignal::new("1-16".to_string());
    let f_note = RwSignal::new(String::new());

    // JSON import / AI prompt state
    let import_raw = RwSignal::new(String::new());
    let import_review = RwSignal::new(None::<ImportValidationDto>);
    let prompt_text = RwSignal::new(String::new());
    let show_prompt_preview = RwSignal::new(false);

    spawn_local(async move {
        if let Ok(g) = ipc_call::<PromptGuideDto>("schedule.getguide", json!({})).await {
            prompt_text.set(g.prompt);
        }
    });

    let copy_ai_prompt = Callback::new(move |_| {
        spawn_local(async move {
            match ipc_call::<CopyOkDto>("schedule.copyprompt", json!({})).await {
                Ok(r) if r.ok => { toast_with("已复制 AI 课表提示词到剪贴板，连同课表截图发给 AI 即可", Tone::Success, None); }
                Ok(_) => { toast_with("剪贴板写入失败，请展开下方提示词手动复制", Tone::Warning, None); }
                Err(e) => { toast_with(format!("复制失败：{e}"), Tone::Danger, None); }
            }
        });
    });

    let validate_pasted_json = Callback::new(move |_| {
        let raw = import_raw.get_untracked();
        spawn_local(async move {
            match ipc_call::<ImportValidationDto>("schedule.validatejson", json!({ "rawText": raw })).await {
                Ok(res) => {
                    if res.ok {
                        toast_with(format!("校验通过：共 {} 门课程、{} 个时段，请在下方确认导入", res.course_count, res.entry_count), Tone::Success, None);
                    } else {
                        toast_with("JSON 校验未通过，请查看下方错误说明", Tone::Danger, None);
                    }
                    import_review.set(Some(res));
                }
                Err(e) => { toast_with(format!("校验失败：{e}"), Tone::Danger, None); }
            }
        });
    });

    let pick_json_file = Callback::new(move |_| {
        spawn_local(async move {
            match ipc_call::<ImportValidationDto>("schedule.pickjsonfile", json!({})).await {
                Ok(res) if res.cancelled => {}
                Ok(res) => {
                    if res.ok {
                        toast_with(format!("已读取「{}」：{} 门课程，请核对后确认导入", res.file_name, res.course_count), Tone::Success, None);
                    } else {
                        toast_with("所选 JSON 文件校验未通过，请查看下方错误详情", Tone::Danger, None);
                    }
                    import_review.set(Some(res));
                }
                Err(e) => { toast_with(format!("打开文件失败：{e}"), Tone::Danger, None); }
            }
        });
    });

    let export_json_file = Callback::new(move |_| {
        spawn_local(async move {
            match ipc_call::<ExportFileDto>("schedule.exportjsonfile", json!({})).await {
                Ok(r) if r.cancelled => {}
                Ok(r) => { toast_with(format!("已导出课表到「{}」", r.file_name), Tone::Success, None); }
                Err(e) => { toast_with(format!("导出失败：{e}"), Tone::Danger, None); }
            }
        });
    });

    let copy_current_json = Callback::new(move |_| {
        spawn_local(async move {
            match ipc_call::<CopyOkDto>("schedule.copyjson", json!({})).await {
                Ok(r) if r.ok => { toast_with("已复制当前课表 JSON 到剪贴板", Tone::Success, None); }
                _ => { toast_with("复制当前 JSON 失败", Tone::Danger, None); }
            }
        });
    });

    let reload = Callback::new(move |_| {
        spawn_local(async move {
            if let Ok(m) = ipc_call::<TimetableModelDto>("schedule.get", json!({})).await {
                let w = calc_current_week(&m.start_date, m.total_weeks, m.current_week_override);
                view_week.set(w);
                model.set(m);
            }
            loaded.set(true);
        });
    });
    reload.run(());

    let save_model = Callback::new(move |next: TimetableModelDto| {
        model.set(next.clone());
        spawn_local(async move {
            match ipc_call::<TimetableModelDto>("schedule.save", json!({ "model": next })).await {
                Ok(saved) => model.set(saved),
                Err(e) => { toast_with(format!("保存课程表失败：{e}"), Tone::Danger, None); }
            }
        });
    });

    let open_new_course = Callback::new(move |_| {
        editing_idx.set(None);
        editing_entry_idx.set(0);
        f_name.set(String::new());
        f_room.set(String::new());
        f_teacher.set(String::new());
        f_color.set("#007AFF".to_string());
        f_day.set(js_today_weekday_1_to_7());
        f_start_p.set(1);
        f_end_p.set(2);
        f_weeks.set(format!("1-{}", model.get_untracked().total_weeks.max(16)));
        f_note.set(String::new());
        show_editor.set(true);
    });

    let load_entry_into_form = Callback::new(move |(idx, ent_idx): (usize, usize)| {
        let m = model.get_untracked();
        if let Some(c) = m.courses.get(idx) {
            editing_entry_idx.set(ent_idx);
            if let Some(ent) = c.entries.get(ent_idx) {
                f_day.set(ent.day.clamp(1, 7));
                let lo = *ent.periods.iter().min().unwrap_or(&1);
                let hi = *ent.periods.iter().max().unwrap_or(&lo);
                f_start_p.set(lo.clamp(1, 30));
                f_end_p.set(hi.clamp(1, 30));
                f_weeks.set(if ent.weeks.is_empty() {
                    "1-16".to_string()
                } else {
                    ent.weeks.clone()
                });
            }
        }
    });

    let open_edit_course = Callback::new(move |idx: usize| {
        let m = model.get_untracked();
        if let Some(c) = m.courses.get(idx) {
            editing_idx.set(Some(idx));
            editing_entry_idx.set(0);
            f_name.set(c.name.clone());
            f_room.set(c.room.clone());
            f_teacher.set(c.teacher.clone());
            f_color.set(if c.color.is_empty() {
                "#007AFF".to_string()
            } else {
                c.color.clone()
            });
            f_note.set(c.note.clone());
            if let Some(ent) = c.entries.first() {
                f_day.set(ent.day.clamp(1, 7));
                let lo = *ent.periods.iter().min().unwrap_or(&1);
                let hi = *ent.periods.iter().max().unwrap_or(&lo);
                f_start_p.set(lo.clamp(1, 30));
                f_end_p.set(hi.clamp(1, 30));
                f_weeks.set(if ent.weeks.is_empty() {
                    "1-16".to_string()
                } else {
                    ent.weeks.clone()
                });
            } else {
                f_day.set(1);
                f_start_p.set(1);
                f_end_p.set(2);
                f_weeks.set("1-16".to_string());
            }
            show_editor.set(true);
        }
    });

    let commit_course = Callback::new(move |_| {
        let name = f_name.get_untracked().trim().to_string();
        if name.is_empty() {
            toast_with("请输入课程名称".to_string(), Tone::Danger, None);
            return;
        }
        let sp = f_start_p.get_untracked().clamp(1, 30);
        let ep = f_end_p.get_untracked().clamp(sp, 30);
        let periods: Vec<i32> = (sp..=ep).collect();
        let entry = CourseEntryDto {
            day: f_day.get_untracked().clamp(1, 7),
            periods,
            weeks: f_weeks.get_untracked().trim().to_string(),
        };
        let mut next = model.get_untracked();
        if let Some(idx) = editing_idx.get_untracked() {
            if let Some(existing) = next.courses.get(idx) {
                let mut entries = existing.entries.clone();
                let ent_idx = editing_entry_idx.get_untracked();
                if ent_idx < entries.len() {
                    entries[ent_idx] = entry;
                } else {
                    entries.push(entry);
                }
                next.courses[idx] = CourseDto {
                    name,
                    teacher: f_teacher.get_untracked().trim().to_string(),
                    room: f_room.get_untracked().trim().to_string(),
                    color: f_color.get_untracked(),
                    note: f_note.get_untracked().trim().to_string(),
                    entries,
                };
            }
        } else {
            next.courses.push(CourseDto {
                name,
                teacher: f_teacher.get_untracked().trim().to_string(),
                room: f_room.get_untracked().trim().to_string(),
                color: f_color.get_untracked(),
                note: f_note.get_untracked().trim().to_string(),
                entries: vec![entry],
            });
        }
        spawn_local(async move {
            match ipc_call::<TimetableModelDto>("schedule.save", json!({ "model": next })).await {
                Ok(saved) => {
                    model.set(saved);
                    show_editor.set(false);
                    editing_idx.set(None);
                    editing_entry_idx.set(0);
                    toast_with("课程已保存并同步到桌面小组件".to_string(), Tone::Success, None);
                }
                Err(e) => {
                    toast_with(format!("保存课程失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let delete_course = Callback::new(move |idx: usize| {
        let mut next = model.get_untracked();
        if idx < next.courses.len() {
            next.courses.remove(idx);
            spawn_local(async move {
                match ipc_call::<TimetableModelDto>("schedule.save", json!({ "model": next })).await {
                    Ok(saved) => {
                        model.set(saved);
                        show_editor.set(false);
                        editing_idx.set(None);
                        editing_entry_idx.set(0);
                        toast_with("已移除课程".to_string(), Tone::Info, None);
                    }
                    Err(e) => {
                        toast_with(format!("移除课程失败：{e}"), Tone::Danger, None);
                    }
                }
            });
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
                        let m = model.get();
                        let title = if m.name.trim().is_empty() {
                            "课程表".to_string()
                        } else {
                            m.name.clone()
                        };
                        let w = view_week.get();
                        let total = m.total_weeks.max(1);
                        let sub = format!("第 {w} / {total} 周 · 与桌面课程表小组件实时同步");
                        view! { <ToolbarTitle title=title subtitle=sub /> }
                    }}
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        <Segmented
                            options=vec![
                                SegmentedOption::new("week", "周视图"),
                                SegmentedOption::new("today", "今日课程"),
                                SegmentedOption::new("manage", "课程"),
                                SegmentedOption::new("import", "导入"),
                                SegmentedOption::new("settings", "设置"),
                            ]
                            value=Signal::derive(move || active_tab.get())
                            on_change=Callback::new(move |v: String| active_tab.set(v))
                        />
                        <Button
                            label="添加课程"
                            icon=IconName::PLUS
                            variant=ButtonVariant::Primary
                            size=Size::Sm
                            on_click=open_new_course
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
                    <NavSection label="周次切换" />
                    <Card>
                        <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:8px;">
                            <div style="display:flex;align-items:center;justify-content:space-between;gap:6px;">
                                <Button
                                    label="‹"
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        view_week.update(|w| *w = (*w - 1).max(1));
                                    })
                                />
                                <span style="font-size:14px;font-weight:600;">
                                    {move || format!("第 {} 周", view_week.get())}
                                </span>
                                <Button
                                    label="›"
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        let max_w = model.get_untracked().total_weeks.max(1);
                                        view_week.update(|w| *w = (*w + 1).min(max_w));
                                    })
                                />
                            </div>
                            <Button
                                label="回到本周"
                                variant=ButtonVariant::Secondary
                                size=Size::Sm
                                on_click=Callback::new(move |_| {
                                    let m = model.get_untracked();
                                    view_week.set(calc_current_week(&m.start_date, m.total_weeks, m.current_week_override));
                                })
                            />
                        </div>
                    </Card>
                </NavGroup>

                <NavGroup>
                    <NavSection label="全部课程" />
                    {move || {
                        let courses = model.get().courses;
                        if courses.is_empty() {
                            view! {
                                <div style="padding:8px 10px;font-size:12px;color:var(--ink-3);">
                                    "暂无课程，点击右上角添加"
                                </div>
                            }.into_any()
                        } else {
                            view! {
                                <div style="display:flex;flex-direction:column;gap:3px;">
                                    {courses.into_iter().enumerate().map(|(idx, c)| {
                                        let color = if c.color.is_empty() { "#007AFF".to_string() } else { c.color.clone() };
                                        let name = c.name.clone();
                                        let room = c.room.clone();
                                        view! {
                                            <div
                                                class="dc-sched-nav-item"
                                                on:click=move |_| open_edit_course.run(idx)
                                            >
                                                <span class="dc-sched-dot" style=format!("background:{color};") />
                                                <div style="min-width:0;flex:1;">
                                                    <div style="font-size:13px;font-weight:500;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">
                                                        {name}
                                                    </div>
                                                    {(!room.is_empty()).then(|| view! {
                                                        <div style="font-size:11px;color:var(--ink-3);">{room}</div>
                                                    })}
                                                </div>
                                            </div>
                                        }
                                    }).collect_view()}
                                </div>
                            }.into_any()
                        }
                    }}
                </NavGroup>
            </NavColumn>

            <Main>
                <div class="c-topveil"></div>
                <ScrollArea>
                    <Stack>
                        {move || {
                            if !show_editor.get() {
                                return view! { <span /> }.into_any();
                            }
                            let is_edit = editing_idx.get().is_some();
                            let heading = if is_edit { "编辑课程" } else { "添加新课程" };
                            view! {
                                <Card>
                                    <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:12px;">
                                        <div style="display:flex;align-items:center;justify-content:space-between;">
                                            <SectionTitle>{heading}</SectionTitle>
                                            <Button
                                                label="关闭"
                                                variant=ButtonVariant::Secondary
                                                size=Size::Sm
                                                on_click=Callback::new(move |_| show_editor.set(false))
                                            />
                                        </div>
                                        <div style="display:grid;grid-template-columns:1fr 1fr 1fr;gap:12px;">
                                            <div>
                                                <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"课程名称"</div>
                                                <Field
                                                    value=Signal::derive(move || f_name.get())
                                                    placeholder="例如：电磁场与电磁波"
                                                    on_input=Callback::new(move |v| f_name.set(v))
                                                />
                                            </div>
                                            <div>
                                                <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"教室 / 地点"</div>
                                                <Field
                                                    value=Signal::derive(move || f_room.get())
                                                    placeholder="例如：教三 204"
                                                    on_input=Callback::new(move |v| f_room.set(v))
                                                />
                                            </div>
                                            <div>
                                                <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"任课教师"</div>
                                                <Field
                                                    value=Signal::derive(move || f_teacher.get())
                                                    placeholder="可选"
                                                    on_input=Callback::new(move |v| f_teacher.set(v))
                                                />
                                            </div>
                                        </div>
                                        {move || {
                                            if let Some(idx) = editing_idx.get() {
                                                let ents = model
                                                    .get()
                                                    .courses
                                                    .get(idx)
                                                    .map(|c| c.entries.clone())
                                                    .unwrap_or_default();
                                                if ents.len() > 1 {
                                                    return view! {
                                                        <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;padding:6px 10px;border-radius:10px;background:color-mix(in srgb, var(--accent) 10%, transparent);font-size:12px;">
                                                            <span style="opacity:0.8;">{format!("该课程包含 {} 个每周时段，当前编辑第 {} 个（其余时段将保留）：", ents.len(), editing_entry_idx.get() + 1)}</span>
                                                            {ents.into_iter().enumerate().map(|(e_idx, e)| {
                                                                let dl = WEEKDAYS.iter().find(|(_, d)| *d == e.day).map(|(l, _)| *l).unwrap_or("周?");
                                                                let lo = *e.periods.iter().min().unwrap_or(&1);
                                                                let hi = *e.periods.iter().max().unwrap_or(&lo);
                                                                let lbl = format!("{dl} {lo}-{hi}节");
                                                                view! {
                                                                    <Chip
                                                                        label=lbl
                                                                        size=Size::Sm
                                                                        selected=Signal::derive(move || editing_entry_idx.get() == e_idx)
                                                                        on_click=Callback::new(move |_| load_entry_into_form.run((idx, e_idx)))
                                                                    />
                                                                }
                                                            }).collect_view()}
                                                        </div>
                                                    }.into_any();
                                                }
                                            }
                                            view! { <span /> }.into_any()
                                        }}
                                        <div style="display:grid;grid-template-columns:1fr 1fr 1fr 1fr;gap:12px;">
                                            <div>
                                                <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"星期"</div>
                                                <select
                                                    class="dc-glass-input"
                                                    prop:value=move || f_day.get().to_string()
                                                    on:change=move |ev| {
                                                        if let Ok(v) = event_target_value(&ev).parse::<i32>() {
                                                            f_day.set(v);
                                                        }
                                                    }
                                                >
                                                    {WEEKDAYS.iter().map(|(lbl, d)| {
                                                        let ds = d.to_string();
                                                        view! { <option value=ds>{*lbl}</option> }
                                                    }).collect_view()}
                                                </select>
                                            </div>
                                            <div>
                                                <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"开始节次"</div>
                                                <input
                                                    type="number"
                                                    min="1"
                                                    max="30"
                                                    class="dc-glass-input"
                                                    prop:value=move || f_start_p.get().to_string()
                                                    on:input=move |ev| {
                                                        if let Ok(v) = event_target_value(&ev).parse::<i32>() {
                                                            f_start_p.set(v.clamp(1, 30));
                                                        }
                                                    }
                                                />
                                            </div>
                                            <div>
                                                <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"结束节次"</div>
                                                <input
                                                    type="number"
                                                    min="1"
                                                    max="30"
                                                    class="dc-glass-input"
                                                    prop:value=move || f_end_p.get().to_string()
                                                    on:input=move |ev| {
                                                        if let Ok(v) = event_target_value(&ev).parse::<i32>() {
                                                            f_end_p.set(v.clamp(1, 30));
                                                        }
                                                    }
                                                />
                                            </div>
                                            <div>
                                                <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"周次规则"</div>
                                                <Field
                                                    value=Signal::derive(move || f_weeks.get())
                                                    placeholder="如 1-16 或 1-16单"
                                                    on_input=Callback::new(move |v| f_weeks.set(v))
                                                />
                                            </div>
                                        </div>
                                        <div>
                                            <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"备注（可选）"</div>
                                            <Field
                                                value=Signal::derive(move || f_note.get())
                                                placeholder="例如：考试方式、实验楼入口、参考教材…"
                                                on_input=Callback::new(move |v| f_note.set(v))
                                            />
                                        </div>
                                        <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:10px;">
                                            <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                                                <span style="font-size:12px;color:var(--ink-2);">"颜色标签："</span>
                                                {COURSE_COLORS.iter().map(|(hex, label)| {
                                                    let h = hex.to_string();
                                                    let h2 = h.clone();
                                                    let title = label.to_string();
                                                    view! {
                                                        <button
                                                            type="button"
                                                            title=title
                                                            class="dc-color-swatch"
                                                            class:is-active=move || f_color.get() == h
                                                            style=format!("background:{hex};")
                                                            on:click=move |_| f_color.set(h2.clone())
                                                        />
                                                    }
                                                }).collect_view()}
                                                <ColorWell
                                                    value=Signal::derive(move || f_color.get())
                                                    show_hex=true
                                                    on_change=Callback::new(move |hex: String| f_color.set(hex))
                                                />
                                            </div>
                                            <Cluster class="l-row--1">
                                                {editing_idx.get().map(|idx| view! {
                                                    <Button
                                                        label="删除课程"
                                                        icon=IconName::TRASH
                                                        variant=ButtonVariant::Danger
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| delete_course.run(idx))
                                                    />
                                                })}
                                                <Button
                                                    label="取消"
                                                    variant=ButtonVariant::Secondary
                                                    size=Size::Sm
                                                    on_click=Callback::new(move |_| show_editor.set(false))
                                                />
                                                <Button
                                                    label="保存课程"
                                                    variant=ButtonVariant::Primary
                                                    size=Size::Sm
                                                    on_click=commit_course
                                                />
                                            </Cluster>
                                        </div>
                                    </div>
                                </Card>
                            }.into_any()
                        }}

                        {move || {
                            if !loaded.get() {
                                return view! {
                                    <Card><div style="padding:28px;text-align:center;color:var(--ink-3);">"正在加载课程表…"</div></Card>
                                }.into_any();
                            }

                            let tab = active_tab.get();

                            match tab.as_str() {
                                "today" => {
                                    let m = model.get();
                                    let week = view_week.get();
                                    let today = js_today_weekday_1_to_7();
                                    let day_label = WEEKDAYS.iter().find(|(_, d)| *d == today).map(|(l, _)| *l).unwrap_or("今天");
                                    let mut items: Vec<(i32, usize, CourseDto, CourseEntryDto)> = Vec::new();
                                    for (idx, c) in m.courses.iter().enumerate() {
                                        for ent in &c.entries {
                                            if ent.day == today && week_matches(&ent.weeks, week) {
                                                let first_p = *ent.periods.iter().min().unwrap_or(&99);
                                                items.push((first_p, idx, c.clone(), ent.clone()));
                                            }
                                        }
                                    }
                                    items.sort_by_key(|x| x.0);

                                    view! {
                                        <SectionTitle>{format!("今日课程 · 第 {week} 周 {day_label}（{} 节）", items.len())}</SectionTitle>
                                        {if items.is_empty() {
                                            view! {
                                                <Card>
                                                    <Empty
                                                        icon=IconName::CLOCK
                                                        title="今天没有安排课程"
                                                        desc="好好休息，或点击右上角“添加课程”补充新安排。"
                                                    />
                                                </Card>
                                            }.into_any()
                                        } else {
                                            view! {
                                                <div style="display:flex;flex-direction:column;gap:10px;">
                                                    {items.into_iter().map(|(_, idx, c, ent)| {
                                                        let color = if c.color.is_empty() { "#007AFF".to_string() } else { c.color.clone() };
                                                        let time_str = format_period_range(&ent.periods, &m.periods);
                                                        let meta = [c.room.as_str(), c.teacher.as_str()]
                                                            .into_iter()
                                                            .filter(|s| !s.is_empty())
                                                            .collect::<Vec<_>>()
                                                            .join(" · ");
                                                        view! {
                                                            <Card>
                                                                <div
                                                                    class="dc-native-card-pad"
                                                                    style="display:flex;align-items:center;gap:12px;cursor:pointer;"
                                                                    on:click=move |_| open_edit_course.run(idx)
                                                                >
                                                                    <div style=format!("width:4px;height:40px;border-radius:3px;background:{color};flex-shrink:0;") />
                                                                    <div style="flex:1;min-width:0;">
                                                                        <div style="font-size:15px;font-weight:600;">{c.name}</div>
                                                                        <div style="font-size:12px;color:var(--ink-2);margin-top:2px;">{time_str}</div>
                                                                    </div>
                                                                    {(!meta.is_empty()).then(|| view! {
                                                                        <Badge label=meta variant=BadgeVariant::Neutral />
                                                                    })}
                                                                </div>
                                                            </Card>
                                                        }
                                                    }).collect_view()}
                                                </div>
                                            }.into_any()
                                        }}
                                    }.into_any()
                                }
                                "settings" => {
                                    view! {
                                        <SectionTitle>"学期与当前周次"</SectionTitle>
                                        <Card>
                                            <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:14px;">
                                                <div style="display:grid;grid-template-columns:1fr 1.2fr 120px;gap:12px;align-items:end;">
                                                    <div>
                                                        <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"课表名称"</div>
                                                        <input
                                                            class="dc-glass-input"
                                                            placeholder="例如：2026 秋季学期"
                                                            prop:value=move || model.get().name
                                                            on:change=move |ev| {
                                                                let mut next = model.get_untracked();
                                                                next.name = event_target_value(&ev);
                                                                save_model.run(next);
                                                            }
                                                        />
                                                    </div>
                                                    <div>
                                                        <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;display:flex;justify-content:space-between;align-items:center;">
                                                            <span>"第一周周一日期"</span>
                                                            <button
                                                                type="button"
                                                                style="border:none;background:none;color:var(--accent,#007AFF);font-size:11px;cursor:pointer;padding:0;"
                                                                on:click=move |_| {
                                                                    let mut next = model.get_untracked();
                                                                    next.start_date = js_this_monday_iso();
                                                                    let w = calc_current_week(&next.start_date, next.total_weeks, next.current_week_override);
                                                                    view_week.set(w);
                                                                    save_model.run(next);
                                                                    toast_with("已将开学日期设为本周周一".to_string(), Tone::Success, None);
                                                                }
                                                            >"设为本周一"</button>
                                                        </div>
                                                        <DatePicker
                                                            value=Signal::derive(move || model.get().start_date)
                                                            placeholder="选择第一周周一"
                                                            clearable=false
                                                            on_change=Callback::new(move |val: String| {
                                                                if val.trim().is_empty() {
                                                                    return;
                                                                }
                                                                let mut next = model.get_untracked();
                                                                next.start_date = val;
                                                                let w = calc_current_week(&next.start_date, next.total_weeks, next.current_week_override);
                                                                view_week.set(w);
                                                                save_model.run(next);
                                                            })
                                                        />
                                                    </div>
                                                    <div>
                                                        <div style="font-size:12px;color:var(--ink-2);margin-bottom:4px;">"学期总周数"</div>
                                                        <input
                                                            type="number"
                                                            min="1"
                                                            max="60"
                                                            class="dc-glass-input"
                                                            prop:value=move || model.get().total_weeks.max(1).to_string()
                                                            on:change=move |ev| {
                                                                if let Ok(v) = event_target_value(&ev).parse::<i32>() {
                                                                    let mut next = model.get_untracked();
                                                                    next.total_weeks = v.clamp(1, 60);
                                                                    if next.current_week_override > next.total_weeks {
                                                                        next.current_week_override = next.total_weeks;
                                                                    }
                                                                    let w = calc_current_week(&next.start_date, next.total_weeks, next.current_week_override);
                                                                    view_week.set(w);
                                                                    save_model.run(next);
                                                                }
                                                            }
                                                        />
                                                    </div>
                                                </div>

                                                <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;padding-top:10px;border-top:1px solid rgba(128,128,138,0.14);">
                                                    <div>
                                                        <div style="font-size:13px;font-weight:600;">"当前周数"</div>
                                                        <div style="font-size:11.5px;color:var(--ink-3);margin-top:2px;">
                                                            {move || {
                                                                let m = model.get();
                                                                let auto_w = calc_current_week(&m.start_date, m.total_weeks.max(1), 0);
                                                                if m.current_week_override > 0 {
                                                                    format!("已手动锁定为第 {} 周（按开学日期推算为第 {} 周）", m.current_week_override, auto_w)
                                                                } else {
                                                                    format!("自动按第一周周一推算：当前第 {} 周", auto_w)
                                                                }
                                                            }}
                                                        </div>
                                                    </div>
                                                    <Cluster class="l-row--1">
                                                        <Segmented
                                                            options=vec![
                                                                SegmentedOption::new("auto", "自动推算"),
                                                                SegmentedOption::new("manual", "手动指定"),
                                                            ]
                                                            value=Signal::derive(move || if model.get().current_week_override > 0 { "manual".to_string() } else { "auto".to_string() })
                                                            on_change=Callback::new(move |mode: String| {
                                                                let mut next = model.get_untracked();
                                                                if mode == "manual" {
                                                                    let cur = calc_current_week(&next.start_date, next.total_weeks, next.current_week_override);
                                                                    next.current_week_override = cur.clamp(1, next.total_weeks.max(1));
                                                                    view_week.set(next.current_week_override);
                                                                } else {
                                                                    next.current_week_override = 0;
                                                                    let cur = calc_current_week(&next.start_date, next.total_weeks, 0);
                                                                    view_week.set(cur);
                                                                }
                                                                save_model.run(next);
                                                            })
                                                        />
                                                        {move || {
                                                            let m = model.get();
                                                            (m.current_week_override > 0).then(|| view! {
                                                                <input
                                                                    type="number"
                                                                    min="1"
                                                                    max=m.total_weeks.max(1).to_string()
                                                                    class="dc-glass-input"
                                                                    style="width:86px;"
                                                                    prop:value=m.current_week_override.to_string()
                                                                    on:change=move |ev| {
                                                                        if let Ok(v) = event_target_value(&ev).parse::<i32>() {
                                                                            let mut next = model.get_untracked();
                                                                            let clamped = v.clamp(1, next.total_weeks.max(1));
                                                                            next.current_week_override = clamped;
                                                                            view_week.set(clamped);
                                                                            save_model.run(next);
                                                                        }
                                                                    }
                                                                />
                                                            })
                                                        }}
                                                    </Cluster>
                                                </div>

                                                <div style="display:flex;gap:24px;flex-wrap:wrap;padding-top:10px;border-top:1px solid rgba(128,128,138,0.14);">
                                                    <label style="display:flex;align-items:center;gap:8px;font-size:13px;">
                                                        <Switch
                                                            checked=Signal::derive(move || model.get().show_weekend)
                                                            on_change=Callback::new(move |v| {
                                                                let mut next = model.get_untracked();
                                                                next.show_weekend = v;
                                                                save_model.run(next);
                                                            })
                                                        />
                                                        <span>"显示周六与周日"</span>
                                                    </label>
                                                    <label style="display:flex;align-items:center;gap:8px;font-size:13px;">
                                                        <Switch
                                                            checked=Signal::derive(move || model.get().show_room)
                                                            on_change=Callback::new(move |v| {
                                                                let mut next = model.get_untracked();
                                                                next.show_room = v;
                                                                save_model.run(next);
                                                            })
                                                        />
                                                        <span>"小组件显示教室"</span>
                                                    </label>
                                                    <label style="display:flex;align-items:center;gap:8px;font-size:13px;">
                                                        <Switch
                                                            checked=Signal::derive(move || model.get().show_teacher)
                                                            on_change=Callback::new(move |v| {
                                                                let mut next = model.get_untracked();
                                                                next.show_teacher = v;
                                                                save_model.run(next);
                                                            })
                                                        />
                                                        <span>"小组件显示教师"</span>
                                                    </label>
                                                </div>
                                            </div>
                                        </Card>

                                        <SectionTitle>{move || format!("作息时间表（共 {} 节）", model.with(|m| m.periods.len()))}</SectionTitle>
                                        <Card>
                                            <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:10px;">
                                                <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;">
                                                    <span style="font-size:12px;color:var(--ink-2);">"自定义每节课的上课与下课时间，保存后即时同步至周视图与桌面小组件。"</span>
                                                    <Cluster class="l-row--1">
                                                        <Button
                                                            label="+ 添加节次"
                                                            variant=ButtonVariant::Primary
                                                            size=Size::Sm
                                                            on_click=Callback::new(move |_| {
                                                                let mut next = model.get_untracked();
                                                                if next.periods.len() >= 30 {
                                                                    toast_with("最多支持 30 个节次".to_string(), Tone::Warning, None);
                                                                    return;
                                                                }
                                                                let idx = next.periods.len() + 1;
                                                                let (s, e) = if let Some(last) = next.periods.last() {
                                                                    let st = add_minutes_hhmm(&last.end, 10);
                                                                    let en = add_minutes_hhmm(&st, 45);
                                                                    (st, en)
                                                                } else {
                                                                    ("08:00".to_string(), "08:45".to_string())
                                                                };
                                                                next.periods.push(PeriodDto { label: idx.to_string(), start: s, end: e });
                                                                save_model.run(next);
                                                            })
                                                        />
                                                        <Button
                                                            label="10 节模板"
                                                            variant=ButtonVariant::Secondary
                                                            size=Size::Sm
                                                            on_click=Callback::new(move |_| {
                                                                let mut next = model.get_untracked();
                                                                next.periods = preset_periods_10();
                                                                save_model.run(next);
                                                                toast_with("已应用标准 10 节作息模板".to_string(), Tone::Info, None);
                                                            })
                                                        />
                                                        <Button
                                                            label="12 节模板"
                                                            variant=ButtonVariant::Secondary
                                                            size=Size::Sm
                                                            on_click=Callback::new(move |_| {
                                                                let mut next = model.get_untracked();
                                                                next.periods = preset_periods_12();
                                                                save_model.run(next);
                                                                toast_with("已应用标准 12 节大学作息模板".to_string(), Tone::Info, None);
                                                            })
                                                        />
                                                    </Cluster>
                                                </div>

                                                <div style="display:grid;grid-template-columns:80px 1fr 1fr 44px;gap:8px;align-items:center;font-size:11.5px;color:var(--ink-3);padding:4px 2px 0;">
                                                    <span>"节次"</span>
                                                    <span>"上课时间"</span>
                                                    <span>"下课时间"</span>
                                                    <span>""</span>
                                                </div>

                                                <div style="display:flex;flex-direction:column;gap:6px;">
                                                    {
                                                        let period_count = Memo::new(move |_| model.with(|m| m.periods.len()));
                                                        view! {
                                                            <For
                                                                each=move || 0..period_count.get()
                                                                key=|p_idx| *p_idx
                                                                children=move |p_idx| {
                                                                    view! {
                                                                        <div style="display:grid;grid-template-columns:80px 1fr 1fr 44px;gap:8px;align-items:center;">
                                                                            <input
                                                                                class="dc-glass-input"
                                                                                prop:value=move || model.with(|m| m.periods.get(p_idx).map(|x| x.label.clone()).unwrap_or_default())
                                                                                on:change=move |ev| {
                                                                                    let mut next = model.get_untracked();
                                                                                    if let Some(item) = next.periods.get_mut(p_idx) {
                                                                                        item.label = event_target_value(&ev).trim().to_string();
                                                                                        save_model.run(next);
                                                                                    }
                                                                                }
                                                                            />
                                                                            <TimePicker
                                                                                value=Signal::derive(move || model.with(|m| m.periods.get(p_idx).map(|x| x.start.clone()).unwrap_or_default()))
                                                                                on_change=Callback::new(move |val: String| {
                                                                                    let mut next = model.get_untracked();
                                                                                    if let Some(item) = next.periods.get_mut(p_idx) {
                                                                                        item.start = val;
                                                                                        save_model.run(next);
                                                                                    }
                                                                                })
                                                                            />
                                                                            <TimePicker
                                                                                value=Signal::derive(move || model.with(|m| m.periods.get(p_idx).map(|x| x.end.clone()).unwrap_or_default()))
                                                                                on_change=Callback::new(move |val: String| {
                                                                                    let mut next = model.get_untracked();
                                                                                    if let Some(item) = next.periods.get_mut(p_idx) {
                                                                                        item.end = val;
                                                                                        save_model.run(next);
                                                                                    }
                                                                                })
                                                                            />
                                                                            <IconButton
                                                                                icon=IconName::TRASH
                                                                                label="删除该节"
                                                                                on_click=Callback::new(move |_| {
                                                                                    let mut next = model.get_untracked();
                                                                                    if next.periods.len() <= 1 {
                                                                                        toast_with("至少保留 1 个节次".to_string(), Tone::Warning, None);
                                                                                        return;
                                                                                    }
                                                                                    if p_idx < next.periods.len() {
                                                                                        next.periods.remove(p_idx);
                                                                                        save_model.run(next);
                                                                                    }
                                                                                })
                                                                            />
                                                                        </div>
                                                                    }
                                                                }
                                                            />
                                                        }
                                                    }
                                                </div>
                                            </div>
                                        </Card>
                                    }.into_any()
                                }
                                "manage" => {
                                    let m = model.get();
                                    view! {
                                        <SectionTitle>{format!("课程列表（{} 门）", m.courses.len())}</SectionTitle>
                                        {if m.courses.is_empty() {
                                            view! {
                                                <Card>
                                                    <Empty
                                                        icon=IconName::LAYERS
                                                        title="暂无课程"
                                                        desc="点击右上角“添加课程”建立你的学期课表。"
                                                    />
                                                </Card>
                                            }.into_any()
                                        } else {
                                            view! {
                                                <Card>
                                                    <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:8px;">
                                                        {m.courses.iter().enumerate().map(|(idx, c)| {
                                                            let color = if c.color.is_empty() { "#007AFF".to_string() } else { c.color.clone() };
                                                            let summary = c.entries.iter().map(|e| {
                                                                let dl = WEEKDAYS.iter().find(|(_, d)| *d == e.day).map(|(l, _)| *l).unwrap_or("");
                                                                let lo = *e.periods.iter().min().unwrap_or(&1);
                                                                let hi = *e.periods.iter().max().unwrap_or(&lo);
                                                                format!("{dl} 第{lo}-{hi}节 ({})", if e.weeks.is_empty() { "全周" } else { &e.weeks })
                                                            }).collect::<Vec<_>>().join("；");
                                                            view! {
                                                                <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;padding:6px 4px;border-bottom:1px solid rgba(128,128,138,0.14);">
                                                                    <div style="display:flex;align-items:center;gap:10px;min-width:0;">
                                                                        <span class="dc-sched-dot" style=format!("background:{color};") />
                                                                        <div style="min-width:0;">
                                                                            <div style="font-size:13.5px;font-weight:600;">{c.name.clone()}</div>
                                                                            <div style="font-size:12px;color:var(--ink-3);">{format!("{} · {}", summary, if c.room.is_empty() { "未填教室" } else { &c.room })}</div>
                                                                        </div>
                                                                    </div>
                                                                    <Cluster class="l-row--1">
                                                                        <Button
                                                                            label="编辑"
                                                                            variant=ButtonVariant::Secondary
                                                                            size=Size::Sm
                                                                            on_click=Callback::new(move |_| open_edit_course.run(idx))
                                                                        />
                                                                        <Button
                                                                            label="删除"
                                                                            icon=IconName::TRASH
                                                                            variant=ButtonVariant::Danger
                                                                            size=Size::Sm
                                                                            on_click=Callback::new(move |_| delete_course.run(idx))
                                                                        />
                                                                    </Cluster>
                                                                </div>
                                                            }
                                                        }).collect_view()}
                                                    </div>
                                                </Card>
                                            }.into_any()
                                        }}
                                    }.into_any()
                                }
                                "import" => {
                                    view! {
                                        <SectionTitle>"1 · 复制 AI 提示词（拍照转课表）"</SectionTitle>
                                        <Card>
                                            <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:10px;">
                                                <div style="font-size:13px;color:var(--ink-2);line-height:1.55;">
                                                    "完全兼容旧版课程表 JSON 规范：点击下方按钮复制提示词，连同课表截图发给任意 AI，再把回复粘贴到下方或保存为 .json 导入即可实时同步到桌面课程表小组件。"
                                                </div>
                                                <Cluster class="l-row--1">
                                                    <Button
                                                        label="复制 AI 提示词"
                                                        variant=ButtonVariant::Primary
                                                        size=Size::Sm
                                                        on_click=copy_ai_prompt
                                                    />
                                                    <Button
                                                        label="展开 / 收起提示词"
                                                        variant=ButtonVariant::Secondary
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| show_prompt_preview.update(|v| *v = !*v))
                                                    />
                                                    <Button
                                                        label="导出当前 JSON"
                                                        variant=ButtonVariant::Secondary
                                                        size=Size::Sm
                                                        on_click=export_json_file
                                                    />
                                                    <Button
                                                        label="复制当前 JSON"
                                                        variant=ButtonVariant::Secondary
                                                        size=Size::Sm
                                                        on_click=copy_current_json
                                                    />
                                                </Cluster>
                                                {move || show_prompt_preview.get().then(|| view! {
                                                    <textarea
                                                        class="dc-sched-json-area"
                                                        readonly=true
                                                        prop:value=move || prompt_text.get()
                                                    />
                                                })}
                                            </div>
                                        </Card>

                                        <SectionTitle>"2 · 粘贴 AI 回复或选择 .json 文件"</SectionTitle>
                                        <Card>
                                            <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:10px;">
                                                <textarea
                                                    class="dc-sched-json-area"
                                                    placeholder="直接粘贴 AI 回复的整段内容（会自动提取 ```json ... ``` 代码块并忽略自查报告），或粘贴标准课表 JSON…"
                                                    prop:value=move || import_raw.get()
                                                    on:input=move |ev| import_raw.set(event_target_value(&ev))
                                                />
                                                <Cluster class="l-row--1">
                                                    <Button
                                                        label="校验并预览"
                                                        variant=ButtonVariant::Primary
                                                        size=Size::Sm
                                                        on_click=validate_pasted_json
                                                    />
                                                    <Button
                                                        label="选择 .json 文件导入…"
                                                        variant=ButtonVariant::Secondary
                                                        size=Size::Sm
                                                        on_click=pick_json_file
                                                    />
                                                    <Button
                                                        label="清空"
                                                        variant=ButtonVariant::Secondary
                                                        size=Size::Sm
                                                        on_click=Callback::new(move |_| {
                                                            import_raw.set(String::new());
                                                            import_review.set(None);
                                                        })
                                                    />
                                                </Cluster>
                                            </div>
                                        </Card>

                                        {move || import_review.get().map(|rev| {
                                            let ok = rev.ok;
                                            let norm = rev.normalized_model.clone();
                                            let summary = if ok {
                                                format!("解析成功：共 {} 门课程 · {} 个上课时段 · {} 个节次", rev.course_count, rev.entry_count, rev.period_count)
                                            } else {
                                                "解析未通过，请根据下方提示修正后再试".to_string()
                                            };
                                            view! {
                                                <SectionTitle>"3 · 自动二次审核清单"</SectionTitle>
                                                <Card>
                                                    <div class="dc-native-card-pad" style="display:flex;flex-direction:column;gap:10px;">
                                                        <div style="display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;">
                                                            <span style="font-size:13.5px;font-weight:600;">{summary}</span>
                                                            {if ok {
                                                                view! { <Badge label="可导入" variant=BadgeVariant::Accent /> }.into_any()
                                                            } else {
                                                                view! { <Badge label="存在错误" variant=BadgeVariant::Neutral /> }.into_any()
                                                            }}
                                                        </div>
                                                        {(!rev.issues.is_empty()).then(|| view! {
                                                            <div style="display:flex;flex-direction:column;gap:6px;max-height:200px;overflow-y:auto;">
                                                                {rev.issues.into_iter().map(|iss| {
                                                                    let cls = match iss.severity.as_str() {
                                                                        "error" => "dc-sched-issue dc-sched-issue--error",
                                                                        "warning" => "dc-sched-issue dc-sched-issue--warning",
                                                                        _ => "dc-sched-issue dc-sched-issue--info",
                                                                    };
                                                                    view! { <div class=cls>{iss.message}</div> }
                                                                }).collect_view()}
                                                            </div>
                                                        })}
                                                        {norm.map(|nm| {
                                                            let nm_apply = nm.clone();
                                                            view! {
                                                                <Cluster class="l-row--1">
                                                                    <Button
                                                                        label="确认导入并同步到桌面小组件"
                                                                        variant=ButtonVariant::Primary
                                                                        size=Size::Sm
                                                                        on_click=Callback::new(move |_| {
                                                                            let w = calc_current_week(&nm_apply.start_date, nm_apply.total_weeks, nm_apply.current_week_override);
                                                                            view_week.set(w);
                                                                            save_model.run(nm_apply.clone());
                                                                            import_review.set(None);
                                                                            active_tab.set("week".to_string());
                                                                            toast_with("课表已导入并实时同步到桌面小组件", Tone::Success, None);
                                                                        })
                                                                    />
                                                                </Cluster>
                                                            }
                                                        })}
                                                    </div>
                                                </Card>
                                            }
                                        })}
                                    }.into_any()
                                }
                                _ => {
                                    let m = model.get();
                                    let week = view_week.get();
                                    let day_count = if m.show_weekend { 7usize } else { 5usize };
                                    let days = &WEEKDAYS[..day_count];
                                    let period_count = m.periods.len().max(1).min(30);
                                    let today = js_today_weekday_1_to_7();

                                    view! {
                                        <Card>
                                            <div class="dc-native-card-pad">
                                                <div class="dc-sched-grid" style=format!("grid-template-columns: 58px repeat({day_count}, minmax(0, 1fr));")>
                                                    <div class="dc-sched-head">"节次"</div>
                                                    {days.iter().map(|(lbl, d)| {
                                                        let is_today = *d == today;
                                                        view! {
                                                            <div class="dc-sched-head" class:is-today=is_today>
                                                                {*lbl}
                                                            </div>
                                                        }
                                                    }).collect_view()}

                                                    {(1..=period_count).map(|p_idx| {
                                                        let p_def = m.periods.get(p_idx - 1);
                                                        let p_label = p_def.map(|p| p.label.clone()).filter(|s| !s.is_empty()).unwrap_or_else(|| p_idx.to_string());
                                                        let p_start = p_def.map(|p| p.start.clone()).unwrap_or_default();
                                                        let row_cells = days.iter().map(|(_, d)| {
                                                            let day_num = *d;
                                                            let matched = m.courses.iter().enumerate().find_map(|(c_idx, c)| {
                                                                c.entries.iter().find(|ent| {
                                                                    ent.day == day_num
                                                                        && week_matches(&ent.weeks, week)
                                                                        && ent.periods.contains(&(p_idx as i32))
                                                                }).map(|ent| (c_idx, c.clone(), ent.clone()))
                                                            });
                                                            if let Some((c_idx, c, ent)) = matched {
                                                                let min_p = *ent.periods.iter().min().unwrap_or(&(p_idx as i32));
                                                                let color = if c.color.is_empty() { "#007AFF".to_string() } else { c.color.clone() };
                                                                let copy_course = format!(
                                                                    "{}{}{}",
                                                                    c.name,
                                                                    if c.room.is_empty() { String::new() } else { format!(" · {}", c.room) },
                                                                    if c.teacher.is_empty() { String::new() } else { format!(" ({})", c.teacher) }
                                                                );
                                                                let copy_course_cont = copy_course.clone();
                                                                if min_p == p_idx as i32 {
                                                                    view! {
                                                                        <div
                                                                            class="dc-sched-cell dc-sched-cell--hit"
                                                                            style=format!("border-left:3px solid {color};background:color-mix(in srgb, {color} 15%, transparent);")
                                                                            on:click=move |_| open_edit_course.run(c_idx)
                                                                            on:contextmenu=move |ev| {
                                                                                let cp = copy_course.clone();
                                                                                ctx_menu.show(
                                                                                    ev,
                                                                                    vec![
                                                                                        GlassMenuItem::action(
                                                                                            "编辑此课程",
                                                                                            IconName::SLIDERS,
                                                                                            Callback::new(move |_| open_edit_course.run(c_idx)),
                                                                                        ),
                                                                                        GlassMenuItem::action(
                                                                                            "复制课程信息",
                                                                                            IconName::INFO,
                                                                                            Callback::new(move |_| {
                                                                                                copy_to_clipboard(&cp);
                                                                                                toast_with("已复制课程信息", Tone::Success, None);
                                                                                            }),
                                                                                        ),
                                                                                        GlassMenuItem::Separator,
                                                                                        GlassMenuItem::danger(
                                                                                            "删除课程",
                                                                                            IconName::TRASH,
                                                                                            Callback::new(move |_| delete_course.run(c_idx)),
                                                                                        ),
                                                                                    ],
                                                                                );
                                                                            }
                                                                        >
                                                                            <div class="dc-sched-cell-name">{c.name}</div>
                                                                            {(!c.room.is_empty()).then(|| view! {
                                                                                <div class="dc-sched-cell-meta">{c.room}</div>
                                                                            })}
                                                                        </div>
                                                                    }.into_any()
                                                                } else {
                                                                    view! {
                                                                        <div
                                                                            class="dc-sched-cell dc-sched-cell--cont"
                                                                            style=format!("border-left:3px solid {color};background:color-mix(in srgb, {color} 11%, transparent);")
                                                                            on:click=move |_| open_edit_course.run(c_idx)
                                                                            on:contextmenu=move |ev| {
                                                                                let cp = copy_course_cont.clone();
                                                                                ctx_menu.show(
                                                                                    ev,
                                                                                    vec![
                                                                                        GlassMenuItem::action(
                                                                                            "编辑此课程",
                                                                                            IconName::SLIDERS,
                                                                                            Callback::new(move |_| open_edit_course.run(c_idx)),
                                                                                        ),
                                                                                        GlassMenuItem::action(
                                                                                            "复制课程信息",
                                                                                            IconName::INFO,
                                                                                            Callback::new(move |_| {
                                                                                                copy_to_clipboard(&cp);
                                                                                                toast_with("已复制课程信息", Tone::Success, None);
                                                                                            }),
                                                                                        ),
                                                                                        GlassMenuItem::Separator,
                                                                                        GlassMenuItem::danger(
                                                                                            "删除课程",
                                                                                            IconName::TRASH,
                                                                                            Callback::new(move |_| delete_course.run(c_idx)),
                                                                                        ),
                                                                                    ],
                                                                                );
                                                                            }
                                                                        />
                                                                    }.into_any()
                                                                }
                                                            } else {
                                                                let slot_p = p_idx as i32;
                                                                view! {
                                                                    <div
                                                                        class="dc-sched-cell"
                                                                        on:contextmenu=move |ev| {
                                                                            ctx_menu.show(
                                                                                ev,
                                                                                vec![
                                                                                    GlassMenuItem::action(
                                                                                        "在此节次添加课程",
                                                                                        IconName::PLUS,
                                                                                        Callback::new(move |_| {
                                                                                            editing_idx.set(None);
                                                                                            f_name.set(String::new());
                                                                                            f_room.set(String::new());
                                                                                            f_teacher.set(String::new());
                                                                                            f_color.set("#007AFF".to_string());
                                                                                            f_day.set(day_num);
                                                                                            f_start_p.set(slot_p);
                                                                                            f_end_p.set((slot_p + 1).min(14));
                                                                                            f_weeks.set(format!("1-{}", model.get_untracked().total_weeks.max(16)));
                                                                                            f_note.set(String::new());
                                                                                            show_editor.set(true);
                                                                                        }),
                                                                                    ),
                                                                                ],
                                                                            );
                                                                        }
                                                                    />
                                                                }.into_any()
                                                            }
                                                        }).collect_view();

                                                        view! {
                                                            <div class="dc-sched-time">
                                                                <div style="font-weight:600;font-size:12px;">{p_label}</div>
                                                                {(!p_start.is_empty()).then(|| view! {
                                                                    <div style="font-size:10px;color:var(--ink-3);">{p_start}</div>
                                                                })}
                                                            </div>
                                                            {row_cells}
                                                        }
                                                    }).collect_view()}
                                                </div>
                                            </div>
                                        </Card>
                                    }.into_any()
                                }
                            }
                        }}
                    </Stack>
                </ScrollArea>
            </Main>
        </AppShell>
    }
}
