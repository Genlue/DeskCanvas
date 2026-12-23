use std::time::Duration;

use glass_design::prelude::*;
use leptos::prelude::*;
use leptos::task::spawn_local;
use serde::Deserialize;
use serde_json::{json, Value};

use crate::ipc::{close_window, ipc_call, show_window, SettingsSnapshot};
use crate::set_shell_theme;

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct UpdateStateDto {
    #[serde(default)]
    has_update: bool,
    #[serde(default)]
    version: String,
    #[serde(default)]
    tag_name: String,
    #[serde(default)]
    changelog: String,
    #[serde(default)]
    has_download: bool,
    #[serde(default)]
    asset_file_name: String,
    #[serde(default)]
    asset_file_size: i64,
    #[serde(default)]
    phase: String,
    #[serde(default)]
    percent: f64,
    #[serde(default)]
    downloaded: i64,
    #[serde(default)]
    total: i64,
    #[serde(default)]
    error: String,
}

fn megabytes(bytes: i64) -> f64 {
    bytes.max(0) as f64 / 1_048_576.0
}

fn strip_inline_markdown(text: &str) -> String {
    let mut out = text.replace("**", "").replace("__", "").replace('`', "");
    // [label](url) -> label
    while let Some(start) = out.find('[') {
        let Some(mid_rel) = out[start..].find("](") else { break };
        let mid = start + mid_rel;
        let Some(end_rel) = out[mid + 2..].find(')') else { break };
        let end = mid + 2 + end_rel;
        let label = out[start + 1..mid].to_string();
        out.replace_range(start..=end, &label);
    }
    out
}

fn render_changelog(text: &str) -> AnyView {
    let mut nodes: Vec<AnyView> = Vec::new();
    for raw in text.lines() {
        let trimmed = raw.trim().trim_end();
        if trimmed.is_empty() {
            continue;
        }
        if let Some(rest) = trimmed.strip_prefix("### ") {
            nodes.push(
                view! {
                    <div style="margin-top:6px;font-size:12.5px;font-weight:650;color:var(--text-secondary, rgba(60,60,67,0.72));">
                        {strip_inline_markdown(rest)}
                    </div>
                }
                .into_any(),
            );
        } else if let Some(rest) = trimmed.strip_prefix("## ") {
            nodes.push(
                view! {
                    <div style="margin-top:8px;font-size:14px;font-weight:700;letter-spacing:-0.01em;">
                        {strip_inline_markdown(rest)}
                    </div>
                }
                .into_any(),
            );
        } else if let Some(rest) = trimmed.strip_prefix("# ") {
            nodes.push(
                view! {
                    <div style="margin-top:2px;font-size:15px;font-weight:700;letter-spacing:-0.015em;">
                        {strip_inline_markdown(rest)}
                    </div>
                }
                .into_any(),
            );
        } else if let Some(rest) = trimmed
            .strip_prefix("- ")
            .or_else(|| trimmed.strip_prefix("* "))
        {
            nodes.push(
                view! {
                    <div style="display:flex;gap:8px;align-items:flex-start;">
                        <span style="flex:none;margin-top:7px;width:4px;height:4px;border-radius:999px;background:var(--accent);opacity:0.85;"></span>
                        <span style="flex:1;min-width:0;line-height:1.55;">{strip_inline_markdown(rest)}</span>
                    </div>
                }
                .into_any(),
            );
        } else {
            nodes.push(
                view! {
                    <div style="line-height:1.6;">{strip_inline_markdown(trimmed)}</div>
                }
                .into_any(),
            );
        }
    }

    if nodes.is_empty() {
        return view! {
            <div style="font-size:13px;color:var(--text-secondary, rgba(60,60,67,0.72));">
                "本次更新暂无详细说明。"
            </div>
        }
        .into_any();
    }

    view! {
        <div style="display:flex;flex-direction:column;gap:5px;font-size:13px;line-height:1.55;">
            {nodes}
        </div>
    }
    .into_any()
}

/// Secondary window shown as `--mode update` (opened by the host when a new release is found).
#[component]
pub fn UpdateShell(on_accent: Callback<Option<String>>) -> impl IntoView {
    let state = RwSignal::new(UpdateStateDto::default());
    let loaded = RwSignal::new(false);
    let poll_busy = RwSignal::new(false);
    let action_busy = RwSignal::new(false);
    let current_version = RwSignal::new(String::new());

    let has_update = Memo::new(move |_| state.get().has_update);
    let version_badge = Memo::new(move |_| {
        let st = state.get();
        let tag = st.tag_name.trim();
        if !tag.is_empty() {
            tag.to_string()
        } else if !st.version.trim().is_empty() {
            format!("v{}", st.version.trim())
        } else {
            String::new()
        }
    });
    let changelog = Memo::new(move |_| state.get().changelog);
    let phase = Memo::new(move |_| state.get().phase.clone());

    spawn_local(async move {
        if let Ok(s) = ipc_call::<SettingsSnapshot>("settings.get", json!({})).await {
            on_accent.run(s.theme.host_accent_color.clone());
            current_version.set(s.advanced.app_version);
        }
        if let Ok(st) = ipc_call::<UpdateStateDto>("update.getState", json!({})).await {
            state.set(st);
        }
        loaded.set(true);
        show_window().await;
    });

    // Poll the host while a download is active; the host keeps the authoritative progress state.
    let ticker = set_interval_with_handle(
        move || {
            if state.get_untracked().phase != "downloading" || poll_busy.get_untracked() {
                return;
            }
            poll_busy.set(true);
            spawn_local(async move {
                if let Ok(st) = ipc_call::<UpdateStateDto>("update.getState", json!({})).await {
                    state.set(st);
                }
                poll_busy.set(false);
            });
        },
        Duration::from_millis(250),
    );
    on_cleanup(move || {
        if let Ok(h) = ticker {
            h.clear();
        }
    });

    // Traffic-light close behaves like "稍后提醒": cancel an in-flight download, then close.
    let on_close = Callback::new(move |_| {
        spawn_local(async move {
            let _ = ipc_call::<Value>("update.later", json!({})).await;
            close_window().await;
        });
    });

    let start_download = Callback::new(move |_| {
        if action_busy.get_untracked() {
            return;
        }
        action_busy.set(true);
        spawn_local(async move {
            match ipc_call::<UpdateStateDto>("update.download", json!({})).await {
                Ok(st) => {
                    state.set(st);
                }
                Err(e) => {
                    toast_with(format!("启动下载失败：{e}"), Tone::Danger, None);
                }
            }
            action_busy.set(false);
        });
    });

    let cancel_download = Callback::new(move |_| {
        spawn_local(async move {
            match ipc_call::<UpdateStateDto>("update.cancel", json!({})).await {
                Ok(st) => {
                    state.set(st);
                }
                Err(e) => {
                    toast_with(format!("取消下载失败：{e}"), Tone::Danger, None);
                }
            }
        });
    });

    let install_now = Callback::new(move |_| {
        if action_busy.get_untracked() {
            return;
        }
        action_busy.set(true);
        spawn_local(async move {
            match ipc_call::<UpdateStateDto>("update.install", json!({})).await {
                Ok(st) => {
                    state.set(st);
                }
                Err(e) => {
                    toast_with(format!("启动安装程序失败：{e}"), Tone::Danger, None);
                }
            }
            action_busy.set(false);
        });
    });

    let later = Callback::new(move |_| {
        spawn_local(async move {
            let _ = ipc_call::<Value>("update.later", json!({})).await;
            close_window().await;
        });
    });

    let skip = Callback::new(move |_| {
        spawn_local(async move {
            let _ = ipc_call::<Value>("update.skip", json!({})).await;
            close_window().await;
        });
    });

    let open_browser = Callback::new(move |_| {
        spawn_local(async move {
            let _ = ipc_call::<Value>("update.openBrowser", json!({})).await;
            close_window().await;
        });
    });

    view! {
        <AppShell nav_hidden=true>
            <Toolbar>
                <ToolbarChrome>
                    <TrafficLights on_close=on_close />
                </ToolbarChrome>
                <ToolbarLead>
                    {move || {
                        let sub = if !loaded.get() {
                            "正在读取更新信息".to_string()
                        } else {
                            let badge = version_badge.get();
                            if badge.is_empty() {
                                "检查并安装新版本".to_string()
                            } else {
                                format!("新版本 {badge} 可用")
                            }
                        };
                        view! { <ToolbarTitle title="软件更新" subtitle=sub /> }
                    }}
                </ToolbarLead>
                <ToolbarPills>
                    <Cluster class="l-row--1">
                        {move || {
                            let badge = version_badge.get();
                            (!badge.is_empty()).then(|| view! {
                                <Badge label=badge variant=BadgeVariant::Accent />
                            })
                        }}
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
                    {move || {
                        if !loaded.get() {
                            return view! {
                                <div style="flex:1;min-height:0;display:flex;align-items:center;justify-content:center;">
                                    <Spinner label="正在读取更新信息" />
                                </div>
                            }
                            .into_any();
                        }

                        if !has_update.get() {
                            return view! {
                                <div style="flex:1;min-height:0;overflow-y:auto;overscroll-behavior:contain;padding:20px;">
                                    <Empty
                                        icon=IconName::DOWNLOAD
                                        title="暂无待安装的更新"
                                        desc="没有读取到新版本的发行信息，请返回设置中心重新检查更新。"
                                    />
                                </div>
                            }
                            .into_any();
                        }

                        view! {
                            <>
                                <div style="flex:1;min-height:0;overflow-y:auto;overscroll-behavior:contain;">
                                    <div style="padding:16px 20px 12px;box-sizing:border-box;">
                                        <Stack>
                                            <Card>
                                                <div style="padding:20px 22px;display:flex;align-items:center;gap:16px;">
                                                    <div style="width:56px;height:56px;border-radius:16px;display:flex;align-items:center;justify-content:center;background:color-mix(in srgb, var(--accent) 14%, transparent);color:var(--accent);flex:none;">
                                                        <Icon name=IconName::DOWNLOAD size=26 />
                                                    </div>
                                                    <div style="flex:1;min-width:0;">
                                                        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                                                            <span style="font-size:20px;font-weight:700;letter-spacing:-0.02em;">"发现新版本"</span>
                                                            {move || {
                                                                let v = version_badge.get();
                                                                (!v.is_empty()).then(|| view! {
                                                                    <Badge label=v variant=BadgeVariant::Accent />
                                                                })
                                                            }}
                                                        </div>
                                                        <div style="margin-top:4px;font-size:13px;line-height:1.5;color:var(--text-secondary, rgba(60,60,67,0.72));">
                                                            {move || {
                                                                let v = version_badge.get();
                                                                let v = v.trim_start_matches(['v', 'V']).to_string();
                                                                let cur = current_version.get();
                                                                let cur = cur.trim().trim_start_matches(['v', 'V']).to_string();
                                                                let cur = if cur.is_empty() { env!("CARGO_PKG_VERSION").to_string() } else { cur };
                                                                format!("DeskCanvas {v} 可供下载，当前版本 v{cur}。")
                                                            }}
                                                        </div>
                                                    </div>
                                                </div>
                                            </Card>

                                            <SectionTitle>"更新内容"</SectionTitle>
                                            <Card>
                                                <div style="padding:14px 18px;">
                                                    {move || render_changelog(&changelog.get())}
                                                </div>
                                            </Card>
                                        </Stack>
                                    </div>
                                </div>

                                <div style="padding:12px 20px;border-top:1px solid rgba(128,128,138,0.14);flex-shrink:0;">
                                    {move || match phase.get().as_str() {
                                        "downloading" => {
                                            // Only labels and the progress value subscribe to state here, so the
                                            // cancel button stays mounted (and clickable) across progress ticks.
                                            let unknown = Signal::derive(move || state.get().percent < 0.0);
                                            view! {
                                                <div style="display:flex;flex-direction:column;gap:10px;">
                                                    <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;">
                                                        <span style="font-size:13px;font-weight:600;">
                                                            {move || {
                                                                let pct = state.get().percent;
                                                                if pct < 0.0 {
                                                                    "正在下载安装包…".to_string()
                                                                } else {
                                                                    format!("正在下载安装包… {:.0}%", pct)
                                                                }
                                                            }}
                                                        </span>
                                                        <span style="font-size:12px;color:var(--text-secondary, rgba(60,60,67,0.72));font-variant-numeric:tabular-nums;">
                                                            {move || {
                                                                let st = state.get();
                                                                if st.total > 0 {
                                                                    format!("{:.1} MB / {:.1} MB", megabytes(st.downloaded), megabytes(st.total))
                                                                } else {
                                                                    format!("已下载 {:.1} MB", megabytes(st.downloaded))
                                                                }
                                                            }}
                                                        </span>
                                                    </div>
                                                    {move || {
                                                        if unknown.get() {
                                                            view! {
                                                                <Progress value=0.0 max=100.0 indeterminate=true label="下载进度" />
                                                            }
                                                            .into_any()
                                                        } else {
                                                            view! {
                                                                <Progress
                                                                    value=Signal::derive(move || state.get().percent.max(0.0))
                                                                    max=100.0
                                                                    label="下载进度"
                                                                />
                                                            }
                                                            .into_any()
                                                        }
                                                    }}
                                                    <div style="display:flex;justify-content:flex-end;">
                                                        <Button
                                                            label="取消下载"
                                                            variant=ButtonVariant::Secondary
                                                            size=Size::Sm
                                                            on_click=cancel_download
                                                        />
                                                    </div>
                                                </div>
                                            }
                                            .into_any()
                                        }
                                        "completed" => {
                                            let asset_name = state.get_untracked().asset_file_name;
                                            let description = if asset_name.trim().is_empty() {
                                                "安装包已就绪，点击「立即安装」将关闭 DeskCanvas 并启动安装程序。".to_string()
                                            } else {
                                                format!("{} 下载完成，点击「立即安装」将关闭 DeskCanvas 并启动安装程序。", asset_name.trim())
                                            };
                                            view! {
                                                <div style="display:flex;flex-direction:column;gap:12px;">
                                                    <InlineMessage
                                                        tone=Tone::Success
                                                        title="下载完成"
                                                        description=description
                                                    />
                                                    <div style="display:flex;justify-content:flex-end;gap:8px;flex-wrap:wrap;">
                                                        <Button
                                                            label="稍后安装"
                                                            variant=ButtonVariant::Secondary
                                                            size=Size::Sm
                                                            on_click=later
                                                        />
                                                        <Button
                                                            label="立即安装"
                                                            icon=IconName::CIRCLE_CHECK
                                                            variant=ButtonVariant::Primary
                                                            size=Size::Sm
                                                            disabled=Signal::derive(move || action_busy.get())
                                                            on_click=install_now
                                                        />
                                                    </div>
                                                </div>
                                            }
                                            .into_any()
                                        }
                                        "error" => {
                                            let st = state.get_untracked();
                                            let description = if st.error.trim().is_empty() {
                                                "下载安装包失败，请检查网络或代理设置。".to_string()
                                            } else {
                                                format!("下载安装包失败：{}", st.error)
                                            };
                                            let has_download = st.has_download;
                                            view! {
                                                <div style="display:flex;flex-direction:column;gap:12px;">
                                                    <InlineMessage
                                                        tone=Tone::Danger
                                                        title="更新失败"
                                                        description=description
                                                    />
                                                    <div style="display:flex;justify-content:flex-end;gap:8px;flex-wrap:wrap;">
                                                        <Button
                                                            label="关闭"
                                                            variant=ButtonVariant::Plain
                                                            size=Size::Sm
                                                            on_click=later
                                                        />
                                                        <Button
                                                            label="在浏览器中打开"
                                                            icon=IconName::EXTERNAL_LINK
                                                            variant=ButtonVariant::Secondary
                                                            size=Size::Sm
                                                            on_click=open_browser
                                                        />
                                                        {if has_download {
                                                            view! {
                                                                <Button
                                                                    label="重试"
                                                                    icon=IconName::REFRESH_CW
                                                                    variant=ButtonVariant::Primary
                                                                    size=Size::Sm
                                                                    disabled=Signal::derive(move || action_busy.get())
                                                                    on_click=start_download
                                                                />
                                                            }
                                                            .into_any()
                                                        } else {
                                                            view! {
                                                                <Button
                                                                    label="前往下载页"
                                                                    icon=IconName::EXTERNAL_LINK
                                                                    variant=ButtonVariant::Primary
                                                                    size=Size::Sm
                                                                    on_click=open_browser
                                                                />
                                                            }
                                                            .into_any()
                                                        }}
                                                    </div>
                                                </div>
                                            }
                                            .into_any()
                                        }
                                        _ => {
                                            let st = state.get_untracked();
                                            let size_note = if st.asset_file_size > 0 {
                                                format!("安装包约 {:.1} MB", megabytes(st.asset_file_size))
                                            } else {
                                                String::new()
                                            };
                                            let primary = if st.has_download {
                                                view! {
                                                    <Button
                                                        label="下载并安装"
                                                        icon=IconName::DOWNLOAD
                                                        variant=ButtonVariant::Primary
                                                        size=Size::Sm
                                                        disabled=Signal::derive(move || action_busy.get())
                                                        on_click=start_download
                                                    />
                                                }
                                                .into_any()
                                            } else {
                                                view! {
                                                    <Button
                                                        label="前往下载页"
                                                        icon=IconName::EXTERNAL_LINK
                                                        variant=ButtonVariant::Primary
                                                        size=Size::Sm
                                                        on_click=open_browser
                                                    />
                                                }
                                                .into_any()
                                            };
                                            view! {
                                                <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;">
                                                    <span style="font-size:12px;color:var(--text-secondary, rgba(60,60,67,0.72));">{size_note}</span>
                                                    <div style="display:flex;align-items:center;justify-content:flex-end;gap:8px;flex-wrap:wrap;">
                                                        <Button
                                                            label="跳过此版本"
                                                            variant=ButtonVariant::Plain
                                                            size=Size::Sm
                                                            on_click=skip
                                                        />
                                                        <Button
                                                            label="稍后提醒"
                                                            variant=ButtonVariant::Secondary
                                                            size=Size::Sm
                                                            on_click=later
                                                        />
                                                        {primary}
                                                    </div>
                                                </div>
                                            }
                                            .into_any()
                                        }
                                    }}
                                </div>
                            </>
                        }
                        .into_any()
                    }}
                </div>
            </Main>
        </AppShell>
    }
}
