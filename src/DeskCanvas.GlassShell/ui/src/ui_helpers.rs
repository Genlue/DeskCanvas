use leptos::prelude::*;
use glass_design::prelude::*;

/// 设置行：单行简洁标题 + 可选的 GlassDesign 原位扩展信息卡（ExpandCard）。
/// 悬停或点击即可从 `i` 图标原位展开玻璃说明卡，彻底去掉标题下方啰嗦的多行描述。
#[component]
pub fn SettingRow(
    #[prop(into)] label: String,
    #[prop(into, optional)] tip: String,
    #[prop(optional)] wide: bool,
    children: Children,
) -> impl IntoView {
    let control = if wide {
        "c-row__control c-row__control--wide"
    } else {
        "c-row__control"
    };
    let tip_title = label.clone();
    view! {
        <div class="c-row">
            <div class="c-row__label dc-row-label">
                <span>{label}</span>
                {(!tip.is_empty()).then(move || {
                    let h_title = tip_title.clone();
                    let aria_title = tip_title.clone();
                    let body_text = tip.clone();
                    view! {
                        <ExpandCard
                            trigger_mode=ExpandTrigger::Both
                            origin=ExpandOrigin::TopStart
                            surface=ExpandSurface::Sheet
                            open_delay=140
                            close_delay=140
                            width=300
                            max_height=220
                            label=aria_title
                            trigger=Box::new(move || view! {
                                <span class="dc-info-btn" tabindex="0">
                                    <Icon name=IconName::INFO size=13 />
                                </span>
                            }.into_any())
                            header=Box::new(move || view! {
                                <div class="l-row l-row--2" style="align-items:center">
                                    <Icon name=IconName::INFO size=14 />
                                    <strong style="font-size:var(--fs-13)">{h_title}</strong>
                                </div>
                            }.into_any())
                        >
                            <p class="c-subtitle" style="white-space:normal;margin:0;line-height:1.55;">
                                {body_text}
                            </p>
                        </ExpandCard>
                    }
                })}
            </div>
            <div class=control>{children()}</div>
        </div>
    }
}

fn format_slider_value(val: f64, step: f64, decimals: Option<usize>, unit: &str) -> String {
    let num = match decimals {
        Some(0) => format!("{}", val.round() as i64),
        Some(1) => format!("{val:.1}"),
        Some(2) => format!("{val:.2}"),
        Some(n) => format!("{val:.prec$}", prec = n),
        None => {
            if step >= 1.0 && (val - val.round()).abs() < 1e-6 {
                format!("{}", val.round() as i64)
            } else if step >= 0.1 {
                format!("{val:.1}")
            } else {
                format!("{val:.2}")
            }
        }
    };
    if unit.is_empty() {
        num
    } else {
        format!("{num}{unit}")
    }
}

/// 带实时数值读数的滑块：拖动时通过 `on_input` 60fps 刷新右侧数值，松手通过 `on_change` 提交。
/// 使用乐观本地值缓存，避免松手后在异步 IPC 返回前滑块回弹到旧值再滑回新值。
#[component]
pub fn ValueSlider(
    #[prop(into)] value: Signal<f64>,
    min: f64,
    max: f64,
    step: f64,
    #[prop(into, optional)] unit: String,
    #[prop(optional)] decimals: Option<usize>,
    on_change: Callback<f64>,
) -> impl IntoView {
    let local_val = RwSignal::new(Option::<f64>::None);
    let dragging = RwSignal::new(false);

    Effect::new(move |prev: Option<f64>| {
        let current = value.get();
        if let Some(p) = prev {
            if !dragging.get_untracked() && (current - p).abs() > f64::EPSILON {
                local_val.set(None);
            }
        }
        current
    });

    let shown_val = Signal::derive(move || local_val.get().unwrap_or_else(|| value.get()));

    view! {
        <div class="dc-slider-wrap">
            <div class="dc-slider-track">
                <Slider
                    value=shown_val
                    min=min
                    max=max
                    step=step
                    on_input=Callback::new(move |v: f64| {
                        dragging.set(true);
                        local_val.set(Some(v));
                    })
                    on_cancel=Callback::new(move |_| {
                        dragging.set(false);
                        local_val.set(None);
                    })
                    on_change=Callback::new(move |v: f64| {
                        dragging.set(false);
                        local_val.set(Some(v));
                        on_change.run(v);
                    })
                />
            </div>
            <span class="dc-slider-val">
                {move || format_slider_value(shown_val.get(), step, decimals, &unit)}
            </span>
        </div>
    }
}

// ============================================================================
// Global GlassDesign Liquid Glass Context Menu + Clipboard / Editor Helpers
// ============================================================================

#[wasm_bindgen::prelude::wasm_bindgen(inline_js = "
export function dc_copy_text(text) {
  try {
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.left = '-9999px';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.select();
    const ok = !!document.execCommand('copy');
    document.body.removeChild(ta);
    if (ok) return true;
  } catch (_) {}
  return false;
}

export async function dc_copy_text_async(text) {
  try {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch (_) {}
  return dc_copy_text(text);
}

export function dc_viewport_size() {
  return [window.innerWidth || 1000, window.innerHeight || 700];
}

export function dc_textarea_apply_format(id, prefix, suffix, placeholder) {
  const el = document.getElementById(id);
  if (!el) return null;
  const start = el.selectionStart ?? el.value.length;
  const end = el.selectionEnd ?? el.value.length;
  const selected = el.value.slice(start, end);
  const inner = selected.length > 0 ? selected : placeholder;
  const next = el.value.slice(0, start) + prefix + inner + suffix + el.value.slice(end);
  el.value = next;
  const selStart = start + prefix.length;
  const selEnd = selStart + inner.length;
  el.focus();
  el.setSelectionRange(selStart, selEnd);
  return next;
}

export function dc_textarea_insert_line(id, prefix) {
  const el = document.getElementById(id);
  if (!el) return null;
  const start = el.selectionStart ?? el.value.length;
  const end = el.selectionEnd ?? el.value.length;
  const val = el.value;
  const lineStart = val.lastIndexOf('\\n', Math.max(0, start - 1)) + 1;
  const before = val.slice(0, lineStart);
  const after = val.slice(lineStart);
  const next = before + prefix + after;
  el.value = next;
  const nextPos = end + prefix.length;
  el.focus();
  el.setSelectionRange(nextPos, nextPos);
  return next;
}

export function dc_exec_edit_cmd(cmd) {
  try {
    document.execCommand(cmd);
  } catch (_) {}
}
")]
extern "C" {
    fn dc_copy_text(text: &str) -> bool;
    async fn dc_copy_text_async(text: &str) -> wasm_bindgen::JsValue;
    fn dc_viewport_size() -> js_sys::Array;
    fn dc_textarea_apply_format(id: &str, prefix: &str, suffix: &str, placeholder: &str) -> Option<String>;
    fn dc_textarea_insert_line(id: &str, prefix: &str) -> Option<String>;
    fn dc_exec_edit_cmd(cmd: &str);
}

pub fn copy_to_clipboard(text: &str) -> bool {
    dc_copy_text(text)
}

#[allow(dead_code)]
pub async fn copy_to_clipboard_async(text: &str) -> bool {
    dc_copy_text_async(text).await.as_bool().unwrap_or(false)
}

pub fn textarea_apply_format(id: &str, prefix: &str, suffix: &str, placeholder: &str) -> Option<String> {
    dc_textarea_apply_format(id, prefix, suffix, placeholder)
}

pub fn textarea_insert_line(id: &str, prefix: &str) -> Option<String> {
    dc_textarea_insert_line(id, prefix)
}

pub fn exec_edit_command(cmd: &str) {
    dc_exec_edit_cmd(cmd);
}

#[derive(Clone)]
pub enum GlassMenuItem {
    Action {
        label: String,
        icon: IconName,
        shortcut: Option<&'static str>,
        danger: bool,
        disabled: bool,
        on_click: Callback<()>,
    },
    Separator,
    Header(String),
}

impl GlassMenuItem {
    pub fn action(
        label: impl Into<String>,
        icon: IconName,
        on_click: Callback<()>,
    ) -> Self {
        Self::Action {
            label: label.into(),
            icon,
            shortcut: None,
            danger: false,
            disabled: false,
            on_click,
        }
    }

    pub fn action_shortcut(
        label: impl Into<String>,
        icon: IconName,
        shortcut: &'static str,
        on_click: Callback<()>,
    ) -> Self {
        Self::Action {
            label: label.into(),
            icon,
            shortcut: Some(shortcut),
            danger: false,
            disabled: false,
            on_click,
        }
    }

    pub fn danger(
        label: impl Into<String>,
        icon: IconName,
        on_click: Callback<()>,
    ) -> Self {
        Self::Action {
            label: label.into(),
            icon,
            shortcut: None,
            danger: true,
            disabled: false,
            on_click,
        }
    }
}

#[derive(Clone, Default)]
struct ActiveMenu {
    x: f64,
    y: f64,
    items: Vec<GlassMenuItem>,
}

#[derive(Clone, Copy)]
pub struct GlassContextMenuState {
    active: RwSignal<Option<ActiveMenu>>,
}

impl GlassContextMenuState {
    pub fn new() -> Self {
        Self {
            active: RwSignal::new(None),
        }
    }

    pub fn show(&self, ev: web_sys::MouseEvent, items: Vec<GlassMenuItem>) {
        ev.prevent_default();
        ev.stop_propagation();
        if items.is_empty() {
            return;
        }
        let vp = dc_viewport_size();
        let vw = vp.get(0).as_f64().unwrap_or(1000.0);
        let vh = vp.get(1).as_f64().unwrap_or(700.0);
        let est_w = 216.0_f64;
        let est_h = items.iter().fold(14.0_f64, |acc, it| {
            acc + match it {
                GlassMenuItem::Action { .. } => 33.0,
                GlassMenuItem::Separator => 9.0,
                GlassMenuItem::Header(_) => 24.0,
            }
        });
        let raw_x = ev.client_x() as f64;
        let raw_y = ev.client_y() as f64;
        let x = raw_x.min((vw - est_w - 10.0).max(8.0)).max(8.0);
        let y = raw_y.min((vh - est_h - 10.0).max(8.0)).max(8.0);
        self.active.set(Some(ActiveMenu { x, y, items }));
    }

    pub fn close(&self) {
        self.active.set(None);
    }
}

pub fn use_glass_context_menu() -> GlassContextMenuState {
    use_context::<GlassContextMenuState>().unwrap_or_else(GlassContextMenuState::new)
}

#[component]
pub fn GlassContextMenuHost() -> impl IntoView {
    let menu = use_glass_context_menu();

    view! {
        {move || {
            let Some(act) = menu.active.get() else {
                return view! { <span style="display:none" /> }.into_any();
            };
            let style = format!("left:{:.0}px;top:{:.0}px;", act.x, act.y);
            view! {
                <div
                    class="dc-gctx-backdrop"
                    on:click=move |_| menu.close()
                    on:contextmenu=move |ev| {
                        ev.prevent_default();
                        menu.close();
                    }
                >
                    <div
                        class="dc-gctx-menu"
                        style=style
                        on:click=move |ev| ev.stop_propagation()
                        on:contextmenu=move |ev| {
                            ev.prevent_default();
                            ev.stop_propagation();
                        }
                    >
                        {act.items.into_iter().map(|item| match item {
                            GlassMenuItem::Separator => view! {
                                <div class="dc-ctx-sep" />
                            }.into_any(),
                            GlassMenuItem::Header(title) => view! {
                                <div class="dc-gctx-header">{title}</div>
                            }.into_any(),
                            GlassMenuItem::Action { label, icon, shortcut, danger, disabled, on_click } => {
                                let cls = if disabled {
                                    "dc-ctx-item is-disabled"
                                } else if danger {
                                    "dc-ctx-item is-danger"
                                } else {
                                    "dc-ctx-item"
                                };
                                view! {
                                    <button
                                        type="button"
                                        class=cls
                                        disabled=disabled
                                        on:click=move |_| {
                                            menu.close();
                                            if !disabled {
                                                on_click.run(());
                                            }
                                        }
                                    >
                                        <Icon name=icon size=14 />
                                        <span class="dc-gctx-lbl">{label}</span>
                                        {shortcut.map(|sc| view! {
                                            <span class="dc-gctx-sc">{sc}</span>
                                        })}
                                    </button>
                                }.into_any()
                            }
                        }).collect_view()}
                    </div>
                </div>
            }.into_any()
        }}
    }
}
