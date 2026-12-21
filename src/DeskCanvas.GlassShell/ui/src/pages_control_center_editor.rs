use leptos::prelude::*;
use serde::{Deserialize, Serialize};
use serde_json::Value;

use glass_design::prelude::*;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct TilePlacement {
    #[serde(alias = "type")]
    r#type: i32,
    #[serde(alias = "column")]
    column: i32,
    #[serde(alias = "row")]
    row: i32,
    #[serde(alias = "columnSpan")]
    column_span: i32,
    #[serde(alias = "rowSpan")]
    row_span: i32,
    #[serde(alias = "shape", default)]
    shape: i32,
}

const ALL_CONTROLS: &[(i32, &str, &str)] = &[
    (0, "亮度", "显示亮度"),
    (1, "音量", "系统音量"),
    (2, "音频", "音频输出"),
    (3, "麦克风", "麦克风"),
    (4, "Wi-Fi", "无线网络"),
    (5, "蓝牙", "蓝牙"),
    (6, "深色", "深色模式"),
    (7, "图标", "桌面图标"),
];

fn control_short_name(t: i32) -> &'static str {
    ALL_CONTROLS
        .iter()
        .find(|(id, _, _)| *id == t)
        .map(|(_, s, _)| *s)
        .unwrap_or("模块")
}

fn control_full_name(t: i32) -> &'static str {
    ALL_CONTROLS
        .iter()
        .find(|(id, _, _)| *id == t)
        .map(|(_, _, f)| *f)
        .unwrap_or("模块")
}

fn default_layout_2x2() -> Vec<TilePlacement> {
    vec![
        TilePlacement { r#type: 4, column: 0, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 5, column: 1, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 6, column: 0, row: 1, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 1, column: 1, row: 1, column_span: 1, row_span: 1, shape: 0 },
    ]
}

fn slider_layout_2x2() -> Vec<TilePlacement> {
    vec![
        TilePlacement { r#type: 4, column: 0, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 5, column: 1, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 1, column: 0, row: 1, column_span: 2, row_span: 1, shape: 0 },
    ]
}

fn default_layout_4x2() -> Vec<TilePlacement> {
    vec![
        TilePlacement { r#type: 4, column: 0, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 5, column: 1, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 6, column: 0, row: 1, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 7, column: 1, row: 1, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 0, column: 2, row: 0, column_span: 2, row_span: 1, shape: 0 },
        TilePlacement { r#type: 1, column: 2, row: 1, column_span: 2, row_span: 1, shape: 0 },
    ]
}

fn vertical_layout_4x2() -> Vec<TilePlacement> {
    vec![
        TilePlacement { r#type: 4, column: 0, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 5, column: 1, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 6, column: 0, row: 1, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 7, column: 1, row: 1, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 0, column: 2, row: 0, column_span: 1, row_span: 2, shape: 0 },
        TilePlacement { r#type: 1, column: 3, row: 0, column_span: 1, row_span: 2, shape: 0 },
    ]
}

fn default_layout_4x4() -> Vec<TilePlacement> {
    vec![
        TilePlacement { r#type: 4, column: 0, row: 0, column_span: 2, row_span: 1, shape: 0 },
        TilePlacement { r#type: 5, column: 0, row: 1, column_span: 2, row_span: 1, shape: 0 },
        TilePlacement { r#type: 6, column: 2, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 7, column: 3, row: 0, column_span: 1, row_span: 1, shape: 0 },
        TilePlacement { r#type: 3, column: 2, row: 1, column_span: 2, row_span: 1, shape: 0 },
        TilePlacement { r#type: 0, column: 0, row: 2, column_span: 4, row_span: 1, shape: 0 },
        TilePlacement { r#type: 1, column: 0, row: 3, column_span: 2, row_span: 1, shape: 0 },
        TilePlacement { r#type: 2, column: 2, row: 3, column_span: 2, row_span: 1, shape: 0 },
    ]
}

fn parse_layout(val: &Value, key: &str, fallback: fn() -> Vec<TilePlacement>) -> Vec<TilePlacement> {
    val.get(key)
        .and_then(|v| serde_json::from_value::<Vec<TilePlacement>>(v.clone()).ok())
        .filter(|v| !v.is_empty())
        .unwrap_or_else(fallback)
}

fn grid_dims(grid: &str) -> (i32, i32) {
    match grid {
        "2x2" => (2, 2),
        "4x2" => (4, 2),
        _ => (4, 4),
    }
}

fn layout_field_key(grid: &str) -> &'static str {
    match grid {
        "2x2" => "Layout2x2",
        "4x2" => "Layout4x2",
        _ => "Layout4x4",
    }
}

fn can_place(
    tiles: &[TilePlacement],
    ignore_type: Option<i32>,
    cols: i32,
    rows: i32,
    col: i32,
    row: i32,
    cs: i32,
    rs: i32,
) -> bool {
    if col < 0 || row < 0 || cs < 1 || rs < 1 || col + cs > cols || row + rs > rows {
        return false;
    }
    for t in tiles {
        if Some(t.r#type) == ignore_type {
            continue;
        }
        let overlap_x = col < t.column + t.column_span && col + cs > t.column;
        let overlap_y = row < t.row + t.row_span && row + rs > t.row;
        if overlap_x && overlap_y {
            return false;
        }
    }
    true
}

fn find_first_free(tiles: &[TilePlacement], cols: i32, rows: i32, cs: i32, rs: i32) -> Option<(i32, i32)> {
    for r in 0..=rows - rs {
        for c in 0..=cols - cs {
            if can_place(tiles, None, cols, rows, c, r, cs, rs) {
                return Some((c, r));
            }
        }
    }
    None
}

#[component]
pub fn ControlCenterCanvasEditor(
    initial_value: Value,
    save_field: Callback<(String, Value)>,
) -> impl IntoView {
    let init_grid = initial_value
        .get("activeGrid")
        .and_then(|v| v.as_str())
        .unwrap_or("4x2")
        .to_string();

    let active_grid = RwSignal::new(init_grid);
    let layout_2x2 = RwSignal::new(parse_layout(&initial_value, "layout2x2", default_layout_2x2));
    let layout_4x2 = RwSignal::new(parse_layout(&initial_value, "layout4x2", default_layout_4x2));
    let layout_4x4 = RwSignal::new(parse_layout(&initial_value, "layout4x4", default_layout_4x4));
    let selected_type = RwSignal::new(Option::<i32>::None);

    let current_tiles = move || -> Vec<TilePlacement> {
        match active_grid.get().as_str() {
            "2x2" => layout_2x2.get(),
            "4x2" => layout_4x2.get(),
            _ => layout_4x4.get(),
        }
    };

    let commit_tiles = move |grid: &str, next: Vec<TilePlacement>| {
        match grid {
            "2x2" => layout_2x2.set(next.clone()),
            "4x2" => layout_4x2.set(next.clone()),
            _ => layout_4x4.set(next.clone()),
        }
        if let Ok(json_val) = serde_json::to_value(&next) {
            save_field.run((layout_field_key(grid).to_string(), json_val));
        }
    };

    view! {
        <div style="padding:12px 14px 14px;display:flex;flex-direction:column;gap:12px;">
            // Top bar: Grid size selector + presets
            <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;">
                <Segmented
                    options=vec![
                        SegmentedOption::new("2x2", "2×2 小"),
                        SegmentedOption::new("4x2", "4×2 中"),
                        SegmentedOption::new("4x4", "4×4 大"),
                    ]
                    value=Signal::derive(move || active_grid.get())
                    on_change=Callback::new(move |g: String| {
                        selected_type.set(None);
                        active_grid.set(g);
                    })
                />
                <Cluster class="l-row--1">
                    {move || {
                        let g = active_grid.get();
                        match g.as_str() {
                            "2x2" => view! {
                                <Button
                                    label="含滑块预设"
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        selected_type.set(None);
                                        commit_tiles("2x2", slider_layout_2x2());
                                    })
                                />
                            }.into_any(),
                            "4x2" => view! {
                                <Button
                                    label="竖向滑块预设"
                                    variant=ButtonVariant::Secondary
                                    size=Size::Sm
                                    on_click=Callback::new(move |_| {
                                        selected_type.set(None);
                                        commit_tiles("4x2", vertical_layout_4x2());
                                    })
                                />
                            }.into_any(),
                            _ => view! { <span /> }.into_any(),
                        }
                    }}
                    <Button
                        label="全圆形"
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            let g = active_grid.get_untracked();
                            let mut next = current_tiles();
                            for t in &mut next { t.shape = 0; }
                            commit_tiles(&g, next);
                        })
                    />
                    <Button
                        label="全圆角矩形"
                        variant=ButtonVariant::Secondary
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            let g = active_grid.get_untracked();
                            let mut next = current_tiles();
                            for t in &mut next { t.shape = 1; }
                            commit_tiles(&g, next);
                        })
                    />
                    <Button
                        label="恢复默认"
                        variant=ButtonVariant::Plain
                        size=Size::Sm
                        on_click=Callback::new(move |_| {
                            let g = active_grid.get_untracked();
                            selected_type.set(None);
                            let def = match g.as_str() {
                                "2x2" => default_layout_2x2(),
                                "4x2" => default_layout_4x2(),
                                _ => default_layout_4x4(),
                            };
                            commit_tiles(&g, def);
                        })
                    />
                </Cluster>
            </div>

            // Interactive visual grid canvas with true aspect ratio per widget size
            {move || {
                let g = active_grid.get();
                let (cols, rows) = grid_dims(&g);
                let tiles = current_tiles();
                let sel = selected_type.get();
                let canvas_w = match g.as_str() {
                    "2x2" => 224,
                    "4x2" => 396,
                    _ => 336,
                };
                let grid_style = format!(
                    "width:{canvas_w}px;max-width:100%;aspect-ratio:{cols} / {rows};display:grid;grid-template-columns:repeat({cols},1fr);grid-template-rows:repeat({rows},1fr);gap:8px;padding:12px;box-sizing:border-box;border-radius:26px;background:rgba(128,128,138,0.10);border:1px solid rgba(255,255,255,0.14);"
                );

                // Compute empty cells for click-to-move
                let mut empty_cells = Vec::new();
                for r in 0..rows {
                    for c in 0..cols {
                        let occupied = tiles.iter().any(|t| {
                            c >= t.column && c < t.column + t.column_span && r >= t.row && r < t.row + t.row_span
                        });
                        if !occupied {
                            empty_cells.push((c, r));
                        }
                    }
                }

                view! {
                    <div style="display:flex;justify-content:center;width:100%;">
                    <div style=grid_style>
                        {empty_cells.into_iter().map(|(c, r)| {
                            let g_mv = g.clone();
                            let has_sel = sel.is_some();
                            let cell_style = format!(
                                "grid-column:{};grid-row:{};border-radius:14px;border:1px dashed {};background:{};color:inherit;opacity:{};cursor:{};display:flex;align-items:center;justify-content:center;font-size:12px;transition:all 120ms ease;",
                                c + 1,
                                r + 1,
                                if has_sel { "var(--accent, #0A84FF)" } else { "rgba(128,128,138,0.32)" },
                                if has_sel { "rgba(10,132,255,0.08)" } else { "transparent" },
                                if has_sel { "0.95" } else { "0.45" },
                                if has_sel { "pointer" } else { "default" },
                            );
                            view! {
                                <button
                                    style=cell_style
                                    title=if has_sel { "点击将选中模块移动到此处" } else { "空闲格位" }
                                    on:click=move |_| {
                                        let Some(sel_id) = selected_type.get_untracked() else { return; };
                                        let mut next = current_tiles();
                                        let Some(idx) = next.iter().position(|t| t.r#type == sel_id) else { return; };
                                        let (orig_cs, orig_rs) = (next[idx].column_span, next[idx].row_span);
                                        let (cols, rows) = grid_dims(&g_mv);
                                        let target_span = if can_place(&next, Some(sel_id), cols, rows, c, r, orig_cs, orig_rs) {
                                            Some((orig_cs, orig_rs))
                                        } else if can_place(&next, Some(sel_id), cols, rows, c, r, 1, 1) {
                                            Some((1, 1))
                                        } else {
                                            None
                                        };
                                        if let Some((cs, rs)) = target_span {
                                            next[idx].column = c;
                                            next[idx].row = r;
                                            next[idx].column_span = cs;
                                            next[idx].row_span = rs;
                                            commit_tiles(&g_mv, next);
                                        }
                                    }
                                >
                                    {if has_sel { "移至此" } else { "+" }}
                                </button>
                            }
                        }).collect_view()}

                        {tiles.into_iter().map(|t| {
                            let is_sel = sel == Some(t.r#type);
                            let tid = t.r#type;
                            let radius_css = if t.shape == 1 {
                                "15px"
                            } else if t.column_span >= 2 && t.row_span >= 2 {
                                "26px"
                            } else {
                                "999px"
                            };
                            let tile_style = format!(
                                "grid-column:{} / span {};grid-row:{} / span {};border-radius:{};padding:4px 8px;border:{};background:{};color:inherit;cursor:pointer;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:2px;transition:all 120ms ease;",
                                t.column + 1,
                                t.column_span,
                                t.row + 1,
                                t.row_span,
                                radius_css,
                                if is_sel {
                                    "2px solid var(--accent, #0A84FF)"
                                } else {
                                    "1px solid rgba(255,255,255,0.18)"
                                },
                                if is_sel {
                                    "rgba(10,132,255,0.22)"
                                } else {
                                    "rgba(255,255,255,0.10)"
                                }
                            );
                            let span_badge = format!("{}×{}", t.column_span, t.row_span);
                            view! {
                                <button
                                    style=tile_style
                                    on:click=move |_| {
                                        if selected_type.get_untracked() == Some(tid) {
                                            selected_type.set(None);
                                        } else {
                                            selected_type.set(Some(tid));
                                        }
                                    }
                                >
                                    <span style="font-size:12.5px;font-weight:600;line-height:1.15;">{control_short_name(tid)}</span>
                                    <span style="font-size:10.5px;opacity:0.62;line-height:1.1;">{span_badge}</span>
                                </button>
                            }
                        }).collect_view()}
                    </div>
                    </div>
                }
            }}

            // Selected tile inspector bar
            {move || {
                let g = active_grid.get();
                let (cols, rows) = grid_dims(&g);
                let tiles = current_tiles();
                let Some(sel_id) = selected_type.get() else {
                    return view! {
                        <div style="font-size:12px;opacity:0.65;padding:2px 2px;">
                            "点击画布上的模块可选中并调整尺寸或位置；点击空格可直接移动选中模块。"
                        </div>
                    }.into_any();
                };
                let Some(cur) = tiles.iter().find(|t| t.r#type == sel_id).cloned() else {
                    return view! { <div /> }.into_any();
                };

                let mut span_choices: Vec<(i32, i32)> = vec![(1, 1), (2, 1), (1, 2), (2, 2)];
                if cols >= 4 {
                    span_choices.push((4, 1));
                }

                let g_rm = g.clone();
                view! {
                    <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;padding:8px 10px;border-radius:12px;background:rgba(128,128,138,0.10);border:1px solid rgba(255,255,255,0.10);">
                        <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                            <Badge label=control_full_name(sel_id).to_string() variant=BadgeVariant::Accent />
                            {span_choices.into_iter().filter(|&(cs, rs)| cs <= cols && rs <= rows).map(|(cs, rs)| {
                                let g_sp = g.clone();
                                let active = cur.column_span == cs && cur.row_span == rs;
                                let fits = can_place(&tiles, Some(sel_id), cols, rows, cur.column.min(cols - cs), cur.row.min(rows - rs), cs, rs);
                                let lbl = format!("{cs}×{rs}");
                                view! {
                                    <Button
                                        label=lbl
                                        variant=if active { ButtonVariant::Primary } else { ButtonVariant::Secondary }
                                        size=Size::Sm
                                        disabled=!fits
                                        on_click=Callback::new(move |_| {
                                            let mut next = current_tiles();
                                            if let Some(idx) = next.iter().position(|t| t.r#type == sel_id) {
                                                let nc = next[idx].column.min(cols - cs);
                                                let nr = next[idx].row.min(rows - rs);
                                                if can_place(&next, Some(sel_id), cols, rows, nc, nr, cs, rs) {
                                                    next[idx].column = nc;
                                                    next[idx].row = nr;
                                                    next[idx].column_span = cs;
                                                    next[idx].row_span = rs;
                                                    commit_tiles(&g_sp, next);
                                                }
                                            }
                                        })
                                    />
                                }
                            }).collect_view()}
                            {({
                                let g_sh0 = g.clone();
                                let g_sh1 = g.clone();
                                let is_capsule = cur.shape == 0;
                                view! {
                                    <div style="display:inline-flex;gap:4px;margin-left:4px;padding-left:6px;border-left:1px solid rgba(255,255,255,0.12);">
                                        <Button
                                            label="圆形/胶囊"
                                            variant=if is_capsule { ButtonVariant::Primary } else { ButtonVariant::Secondary }
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                let mut next = current_tiles();
                                                if let Some(idx) = next.iter().position(|t| t.r#type == sel_id) {
                                                    next[idx].shape = 0;
                                                    commit_tiles(&g_sh0, next);
                                                }
                                            })
                                        />
                                        <Button
                                            label="圆角矩形"
                                            variant=if !is_capsule { ButtonVariant::Primary } else { ButtonVariant::Secondary }
                                            size=Size::Sm
                                            on_click=Callback::new(move |_| {
                                                let mut next = current_tiles();
                                                if let Some(idx) = next.iter().position(|t| t.r#type == sel_id) {
                                                    next[idx].shape = 1;
                                                    commit_tiles(&g_sh1, next);
                                                }
                                            })
                                        />
                                    </div>
                                }
                            })}
                        </div>
                        <Button
                            label="移除"
                            icon=IconName::TRASH
                            variant=ButtonVariant::Plain
                            size=Size::Sm
                            on_click=Callback::new(move |_| {
                                let mut next = current_tiles();
                                next.retain(|t| t.r#type != sel_id);
                                selected_type.set(None);
                                commit_tiles(&g_rm, next);
                            })
                        />
                    </div>
                }.into_any()
            }}

            // Available (unplaced) controls tray
            {move || {
                let g = active_grid.get();
                let (cols, rows) = grid_dims(&g);
                let tiles = current_tiles();
                let unused: Vec<(i32, &str, &str)> = ALL_CONTROLS
                    .iter()
                    .copied()
                    .filter(|(id, _, _)| !tiles.iter().any(|t| t.r#type == *id))
                    .collect();

                if unused.is_empty() {
                    return view! { <div /> }.into_any();
                }

                view! {
                    <div style="display:flex;flex-direction:column;gap:6px;">
                        <span style="font-size:12px;opacity:0.68;">"点击添加未放置的控制模块："</span>
                        <Cluster class="l-row--1">
                            {unused.into_iter().map(|(id, _, full_name)| {
                                let g_add = g.clone();
                                let can_add = find_first_free(&tiles, cols, rows, 1, 1).is_some();
                                view! {
                                    <Button
                                        label=full_name.to_string()
                                        icon=IconName::PLUS
                                        variant=ButtonVariant::Secondary
                                        size=Size::Sm
                                        disabled=!can_add
                                        on_click=Callback::new(move |_| {
                                            let mut next = current_tiles();
                                            let (cols, rows) = grid_dims(&g_add);
                                            let pref = if (id == 0 || id == 1) && cols >= 4 {
                                                find_first_free(&next, cols, rows, 2, 1)
                                                    .map(|(c, r)| (c, r, 2, 1))
                                                    .or_else(|| find_first_free(&next, cols, rows, 1, 1).map(|(c, r)| (c, r, 1, 1)))
                                            } else {
                                                find_first_free(&next, cols, rows, 1, 1).map(|(c, r)| (c, r, 1, 1))
                                            };
                                            if let Some((c, r, cs, rs)) = pref {
                                                next.push(TilePlacement {
                                                    r#type: id,
                                                    column: c,
                                                    row: r,
                                                    column_span: cs,
                                                    row_span: rs,
                                                    shape: 0,
                                                });
                                                selected_type.set(Some(id));
                                                commit_tiles(&g_add, next);
                                            }
                                        })
                                    />
                                }
                            }).collect_view()}
                        </Cluster>
                    </div>
                }.into_any()
            }}
        </div>
    }
}
