using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Core.Services;
using DeskCanvas.Locales;
using DeskCanvas.Services;

namespace DeskCanvas.ViewModels;

public sealed partial class SpotlightViewModel
{
	private void ApplyResults()
	{
		Results.Clear();
		var category = ActiveKind;
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		int generation = Volatile.Read(in iconGeneration);
		foreach (SpotlightGroup lastGroup in lastGroups)
		{
			// Group-level gate first: a category that only shows files never maps app rows, so
			// the icon extraction for those rows is not even started.
			if (!GroupMatchesCategory(lastGroup.Kind, category))
			{
				continue;
			}

			// A formula already has its answer in the field's pill; offering 在浏览器中搜索 the
			// same text would put two answers on screen, one of which is a detour.
			if (HasCalculation && lastGroup.Kind == SpotlightResultKind.Web)
			{
				continue;
			}

			List<SpotlightItem> mapped = new List<SpotlightItem>(lastGroup.Items.Count);
			foreach (SpotlightResult item in lastGroup.Items)
			{
				SpotlightItem? spotlightItem = MapResult(item, generation);
				if (spotlightItem != null && MatchesCategory(spotlightItem, category))
				{
					mapped.Add(spotlightItem);
				}
			}

			if (mapped.Count == 0)
			{
				continue;
			}

			string? text = HeaderFor(lastGroup, category);
			if (text != null && hashSet.Add(text))
			{
				Results.Add(SpotlightItem.CreateHeader(text));
			}
			foreach (SpotlightItem item in mapped)
			{
				Results.Add(item);
			}
		}
		OnPropertyChanged("IsEmptyResult");

		// The list was just rebuilt, so its selection is gone (the collection was cleared). The view
		// re-seats it — both when a category switch re-filters and when the inline web hits land
		// after the local rows.
		OnPropertyChanged("Results");
		UpdateGlyph();
	}

	/// <summary>
	/// Whether a whole result group can contribute to <paramref name="category"/>. 组件 owns both
	/// the widget data rows and the 快捷指令 workflows, so those two kinds pass together.
	/// <para>
	/// 网页 is the one kind that is <b>excluded</b> from every other locked category: "show me the
	/// apps that match" must not end with a row that opens a browser.
	/// </para>
	/// </summary>
	private static bool GroupMatchesCategory(SpotlightResultKind kind, SpotlightCategoryKind category) => category switch
	{
		SpotlightCategoryKind.All => true,
		SpotlightCategoryKind.Apps => kind == SpotlightResultKind.App,
		SpotlightCategoryKind.Images or SpotlightCategoryKind.Files or SpotlightCategoryKind.Folders
			=> kind == SpotlightResultKind.File,
		SpotlightCategoryKind.Widgets => kind is SpotlightResultKind.Workflow or SpotlightResultKind.Widget,
		SpotlightCategoryKind.Clipboard => kind == SpotlightResultKind.Clipboard,
		SpotlightCategoryKind.Web => kind == SpotlightResultKind.Web,
		_ => true,
	};

	/// <summary>
	/// Whether one row belongs to <paramref name="category"/>. The three file views are
	/// mutually exclusive — an image is 图片, a directory is 文件夹, everything else is 文件 — so
	/// the same hit never shows up under two chips.
	/// <para>
	/// Public because it is the category contract, not a rendering detail: the headless checks
	/// assert it without a window, a file index or a search backend.
	/// </para>
	/// </summary>
	public static bool MatchesCategory(SpotlightItem item, SpotlightCategoryKind category) => category switch
	{
		SpotlightCategoryKind.All => true,
		SpotlightCategoryKind.Apps => item.Kind == SpotlightItemKind.App,
		SpotlightCategoryKind.Images => item.Kind == SpotlightItemKind.File
			&& !item.IsFolder && SpotlightFileKinds.IsImage(item.FilePath),
		SpotlightCategoryKind.Files => item.Kind == SpotlightItemKind.File
			&& !item.IsFolder && !SpotlightFileKinds.IsImage(item.FilePath),
		SpotlightCategoryKind.Folders => item.Kind == SpotlightItemKind.File && item.IsFolder,
		SpotlightCategoryKind.Widgets => item.Kind is SpotlightItemKind.Workflow or SpotlightItemKind.Widget,
		SpotlightCategoryKind.Clipboard => item.Kind == SpotlightItemKind.Clipboard,
		SpotlightCategoryKind.Web => item.Kind is SpotlightItemKind.Web or SpotlightItemKind.WebResult,
		_ => true,
	};

	/// <summary>
	/// The caption above a group. A locked file view renames the single 文件 group to the chip's
	/// own label (图片 / 文件夹), while 组件 keeps its sub-captions (快捷指令 / 清单 / 课程) so the
	/// merged category still says where each row came from.
	/// </summary>
	private string? HeaderFor(SpotlightGroup group, SpotlightCategoryKind category)
	{
		if (category is SpotlightCategoryKind.Images or SpotlightCategoryKind.Files or SpotlightCategoryKind.Folders)
		{
			return Categories[activeCategory].Label;
		}
		return group.Title ?? HeaderLabel(group.Kind);
	}

	private static string? HeaderLabel(SpotlightResultKind kind)
	{
		return kind switch
		{
			SpotlightResultKind.App => Locale.Spotlight_Category_Apps,
			SpotlightResultKind.Workflow => Locale.Spotlight_Category_Shortcuts,
			SpotlightResultKind.File => Locale.Spotlight_Category_Files,
			SpotlightResultKind.Clipboard => Locale.Spotlight_Category_Clipboard,
			SpotlightResultKind.Widget => Locale.Spotlight_Category_Widgets,
			SpotlightResultKind.Web => Locale.Spotlight_Web_Group,
			_ => null,
		};
	}

	private SpotlightItem? MapResult(SpotlightResult result, int generation)
	{
		switch (result.Kind)
		{
		case SpotlightResultKind.App:
		{
			SpotlightItem? spotlightItem = Items.FirstOrDefault((SpotlightItem candidate) => candidate.Id == result.Id);
			if (spotlightItem == null)
			{
				LauncherEntry launcherEntry = catalog.Entries.FirstOrDefault((LauncherEntry candidate) => candidate.Key == result.Id) ?? new LauncherEntry(result.Title, result.TargetPath ?? result.Id, result.TargetPath, result.IsBroken);
				spotlightItem = new SpotlightItem(launcherEntry);
				_ = LoadResultIconAsync(spotlightItem, launcherEntry.ShortcutPath, generation);
			}
			else
			{
				_ = LoadResultIconAsync(spotlightItem, spotlightItem.Entry?.ShortcutPath, generation);
			}
			if (spotlightItem.IsBroken)
			{
				spotlightItem.Subtitle = Locale.Spotlight_Broken;
			}
			ApplyUsage(spotlightItem);
			return spotlightItem;
		}
		case SpotlightResultKind.File:
		{
			string? targetPath = result.TargetPath;
			if (string.IsNullOrEmpty(targetPath))
			{
				return null;
			}
			bool flag = Directory.Exists(targetPath);
			long size = 0L;
			if (!flag)
			{
				try
				{
					size = new FileInfo(targetPath).Length;
				}
				catch
				{
				}
			}
			SpotlightItem spotlightItem2 = new SpotlightItem(new FileSearchHit(result.Title, targetPath, flag, size, (int)result.Score));
			if (result.IsBroken)
			{
				spotlightItem2.Subtitle = Locale.Spotlight_Broken;
			}
			_ = LoadResultIconAsync(spotlightItem2, targetPath, generation);
			return spotlightItem2;
		}
		case SpotlightResultKind.Clipboard:
		{
			if (result.RunAsync == null)
			{
				return null;
			}
			string id2 = (result.Id.StartsWith("clip:", StringComparison.Ordinal) ? result.Id.Substring("clip:".Length) : result.Id);
			SpotlightItem clipboardItem = SpotlightItem.ForClipboard(
				id2,
				result.ClipboardText ?? string.Empty,
				result.IsLink,
				result.CapturedUtc ?? DateTime.MinValue,
				result.SourceProcess,
				result.RunAsync,
				result.ClipboardKind,
				// Text rows show the body itself (multi-line is the point); the provider's title is
				// the composed name for the two formats that have no text to show.
				title: result.ClipboardKind == ClipboardContentKind.Text ? null : result.Title,
				imagePath: result.ClipboardImagePath,
				filePaths: result.ClipboardFilePaths,
				imageWidth: result.ClipboardImageWidth,
				imageHeight: result.ClipboardImageHeight);
			clipboardItem.Subtitle = result.Subtitle ?? string.Empty;
			LoadClipboardIcon(clipboardItem, generation);
			return clipboardItem;
		}
		case SpotlightResultKind.Workflow:
		{
			if (result.RunAsync == null)
			{
				return null;
			}
			string id = (result.Id.StartsWith("wf:", StringComparison.Ordinal) ? result.Id.Substring("wf:".Length) : result.Id);
			return SpotlightItem.ForWorkflow(id, result.Title, result.Subtitle, result.Badge, result.RunAsync);
		}
		case SpotlightResultKind.Widget:
		{
			if (result.RunAsync == null)
			{
				return null;
			}
			string id3 = (result.Id.StartsWith("wd:", StringComparison.Ordinal) ? result.Id.Substring("wd:".Length) : result.Id);
			return SpotlightItem.ForWidget(id3, result.Title, result.Subtitle, result.GroupTitle, result.RunAsync);
		}
		case SpotlightResultKind.Web:
		{
			// The row's two lines and its icon are composed by the factory: the pipeline only
			// says which engine/browser/address the query resolved to.
			if (result.RunAsync == null)
			{
				return null;
			}

			// A hit (WebUrl set) is a specific page; the action row carries the prepared target.
			if (result.WebUrl is { Length: > 0 } url)
			{
				return SpotlightItem.ForWebHit(
					new SpotlightWebHit(result.Title, url, result.WebSnippet ?? string.Empty),
					result.RunAsync);
			}

			if (result.WebQuery == null)
			{
				return null;
			}
			return SpotlightItem.ForWeb(result.WebQuery, result.RunAsync);
		}
		default:
			return null;
		}
	}

	private async Task RefreshRecentsAsync()
	{
		var launcher = settings.Get().EffectiveLauncher;
		if (!launcher.RecentApps)
		{
			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				if (!disposed)
				{
					RecentItems.Clear();
				}
			});
			return;
		}

		// 最近使用 is one row of the grid's own tiles, so it can only hold as many tiles as the
		// grid has columns: a ninth tile in a seven-column grid would wrap the strip into a second
		// row and break both "one row" and the alignment with the grid underneath.
		var limit = Math.Clamp(launcher.Columns, 1, RecentLimit);

		IReadOnlyList<SpotlightResult> recents;
		try
		{
			recents = (await router.RouteAsync(new SpotlightQueryRequest(string.Empty, limit), CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false)).Recents;
		}
		catch
		{
			return;
		}
		await Dispatcher.UIThread.InvokeAsync(() =>
		{
			if (disposed)
			{
				return;
			}
			RecentItems.Clear();
			foreach (SpotlightResult item in recents)
			{
				SpotlightItem? spotlightItem = MapRecent(item);
				if (spotlightItem != null)
				{
					RecentItems.Add(spotlightItem);
				}
			}
		});
	}

	private SpotlightItem? MapRecent(SpotlightResult result)
	{
		if (result.Kind != SpotlightResultKind.App)
		{
			return null;
		}
		SpotlightItem? spotlightItem = Items.FirstOrDefault((SpotlightItem candidate) => candidate.Id == result.Id);
		if (spotlightItem == null)
		{
			LauncherEntry launcherEntry = catalog.Entries.FirstOrDefault((LauncherEntry candidate) => candidate.Key == result.Id) ?? new LauncherEntry(result.Title, result.TargetPath ?? result.Id, result.TargetPath, result.IsBroken);
			spotlightItem = new SpotlightItem(launcherEntry);
			if (spotlightItem.IsBroken)
			{
				spotlightItem.Subtitle = Locale.Spotlight_Broken;
			}
			_ = LoadResultIconAsync(spotlightItem, launcherEntry.ShortcutPath, Volatile.Read(in iconGeneration));
		}
		ApplyUsage(spotlightItem);
		return spotlightItem;
	}

	private void ApplyUsage(SpotlightItem item)
	{
		LauncherUsage launcherUsage = usage.Get(item.Id);
		item.LaunchCount = launcherUsage.LaunchCount;
		item.LastLaunchedUtc = launcherUsage.LastLaunchedUtc;
		item.IsPinned = launcherUsage.Pinned;
	}

	public void StartIconLoad(int? pixels = null)
	{
		if (!disposed)
		{
			int pixels2 = pixels ?? 256;
			int generation = Interlocked.Increment(ref iconGeneration);
			SpotlightItem[] array = Items.Where((SpotlightItem item) => item.Icon == null).ToArray();
			if (array.Length != 0)
			{
				_ = LoadIconsAsync(array, pixels2, generation);
			}
		}
	}

	private async Task LoadIconsAsync(SpotlightItem[] snapshot, int pixels, int generation)
	{
		try
		{
			foreach (SpotlightItem item in snapshot)
			{
				if (disposed || generation != Volatile.Read(in iconGeneration))
				{
					break;
				}
				if (item.Entry is not { } entry)
				{
					continue;
				}
				Bitmap? bitmap = await icons.GetIconAsync(entry.ShortcutPath, pixels).ConfigureAwait(continueOnCapturedContext: false);
				if (bitmap == null)
				{
					continue;
				}
				if (disposed || generation != Volatile.Read(in iconGeneration))
				{
					break;
				}
				await Dispatcher.UIThread.InvokeAsync(() =>
				{
					if (generation == Volatile.Read(in iconGeneration))
					{
						item.Icon = bitmap;
					}
				});
			}
		}
		catch
		{
		}
	}

	private async Task LoadResultIconAsync(SpotlightItem item, string? path, int generation)
	{
		if (path == null)
		{
			return;
		}
		try
		{
			Bitmap? bitmap = await icons.GetIconAsync(path, 256).ConfigureAwait(continueOnCapturedContext: false);
			if (bitmap == null || disposed)
			{
				return;
			}
			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				if (!disposed && generation == Volatile.Read(in iconGeneration))
				{
					item.Icon = bitmap;
				}
			});
		}
		catch
		{
		}
	}

	private void BindPreview(SpotlightItem? item)
	{
		int generation = Interlocked.Increment(ref previewGeneration);

		// A new selection owns the pane: whatever the previous one was still extracting (a shell
		// thumbnail, a 30 MB deck's XML) is now wasted work.
		previewCancellation?.Cancel();
		previewCancellation?.Dispose();
		previewCancellation = null;

		Preview.Bind(item);
		switch (item?.Kind)
		{
		case SpotlightItemKind.App:
		{
			if (item.Entry is not { } entry)
			{
				break;
			}
			LauncherUsage launcherUsage = usage.Get(item.Id);
			ApplyPreview(item.Name, item.Subtitle, Locale.Spotlight_Preview_Kind_App, string.Empty, new SpotlightPreviewRow[4]
			{
				new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Target, entry.Target ?? entry.ShortcutPath),
				new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Location, Path.GetDirectoryName(entry.ShortcutPath) ?? string.Empty),
				new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Recent, FormatRelative(launcherUsage.LastLaunchedUtc)),
				new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Launches, launcherUsage.LaunchCount.ToString(CultureInfo.CurrentCulture))
			}, hasOpen: true, hasReveal: true, hasRun: false, hasCopy: false);
			_ = LoadPreviewIconAsync(entry.ShortcutPath, generation);
			break;
		}
		case SpotlightItemKind.File:
		{
			if (item.FilePath is not { } filePath)
			{
				break;
			}

			// The type line is known before any IO — classification is extension-only, the same
			// rule the category bar uses. Waiting for the thumbnail to say "图片" would leave the
			// pane reading "文件" for every hit until the handler answered.
			SpotlightPreviewFlavor flavor = SpotlightPreviewService.Classify(filePath, item.IsFolder);
			ApplyPreview(item.Name, item.Subtitle, KindLabelFor(flavor, item.IsFolder), string.Empty, new SpotlightPreviewRow[2]
			{
				new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Location, Path.GetDirectoryName(filePath) ?? string.Empty),
				new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Size, FormatSize(item))
			}, hasOpen: true, hasReveal: true, hasRun: false, hasCopy: false);

			// The icon is the immediate fallback: a thumbnail can take a beat, and an empty frame
			// in the meantime is worse than the type's generic icon.
			_ = LoadPreviewIconAsync(filePath, generation);

			CancellationTokenSource cancellation = new CancellationTokenSource();
			previewCancellation = cancellation;
			_ = LoadFilePreviewAsync(item, filePath, generation, cancellation.Token);
			break;
		}
		case SpotlightItemKind.Clipboard:
		{
			// The pane shows what was copied, in the shape of the format that was copied: the body
			// for text, the picture for an image, the path list for files. "复制" is always there —
			// Enter repeats it — while 打开 / 在文件夹中显示 belong to files alone (a text entry has
			// no location, and an image lives in the history, not on the user's disk).
			var clipboardRows = new List<SpotlightPreviewRow>(3);
			string clipboardKindLabel;
			string clipboardContent;

			switch (item.ClipboardKind)
			{
				case ClipboardContentKind.Image:
					clipboardKindLabel = Locale.Spotlight_Preview_Kind_Image;
					clipboardContent = string.Empty;
					if (item.ClipboardImageWidth > 0 && item.ClipboardImageHeight > 0)
					{
						clipboardRows.Add(new SpotlightPreviewRow(
							Locale.Spotlight_Preview_Label_Dimensions,
							$"{item.ClipboardImageWidth}×{item.ClipboardImageHeight}"));
					}
					break;

				case ClipboardContentKind.Files:
					clipboardKindLabel = Locale.Spotlight_Preview_Kind_File;
					clipboardContent = item.ClipboardFilePaths is { Count: > 0 } filePaths
						? string.Join(Environment.NewLine, filePaths)
						: string.Empty;
					if (item.ClipboardFilePaths is { Count: > 0 } counted)
					{
						clipboardRows.Add(new SpotlightPreviewRow(
							Locale.Spotlight_Preview_Label_Items, counted.Count.ToString()));
					}
					break;

				default:
					clipboardKindLabel = Locale.Spotlight_Preview_Kind_Clipboard;
					clipboardContent = item.ClipboardText ?? string.Empty;
					break;
			}

			clipboardRows.Add(new SpotlightPreviewRow(
				Locale.Spotlight_Preview_Label_Captured, FormatRelative(item.CapturedUtc)));
			clipboardRows.Add(new SpotlightPreviewRow(
				Locale.Spotlight_Preview_Label_Source,
				string.IsNullOrEmpty(item.SourceProcess) ? "—" : item.SourceProcess));

			// hasOpen follows the link flag exactly as it did for text-only entries; an image or a
			// file list has nowhere to "open" (the history is the only place it lives).
			ApplyPreview(item.Name, string.Empty, clipboardKindLabel, clipboardContent, clipboardRows,
				item.IsLink, hasReveal: false, hasRun: false, hasCopy: true);

			if (item.ClipboardKind == ClipboardContentKind.Image
			    && item.ClipboardImagePath is { Length: > 0 } clipboardImage)
			{
				_ = LoadClipboardImagePreviewAsync(clipboardImage, generation);
			}

			break;
		}
		case SpotlightItemKind.Workflow:
			// The badge is the workflow's own hotkey, not a launcher-assigned quick key; it is
			// read-only information, so the pane only shows it when the workflow has one.
			ApplyPreview(item.Name, item.Subtitle, Locale.Spotlight_Preview_Kind_Workflow, string.Empty,
				string.IsNullOrEmpty(item.Badge)
					? Array.Empty<SpotlightPreviewRow>()
					: new SpotlightPreviewRow[1]
					{
						new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Hotkey, item.Badge)
					},
				hasOpen: false, hasReveal: false, hasRun: true, hasCopy: false);
			break;
		case SpotlightItemKind.Widget:
			// The widget owns both lines: the subtitle is its own summary (list name + state,
			// teacher · room · slot) and the group title is its type line. Enter runs the row's
			// own action — toggle the checklist item / open the timetable panel.
			ApplyPreview(item.Name, item.Subtitle, item.GroupTitle ?? Locale.Spotlight_Preview_Kind_Widget, string.Empty, Array.Empty<SpotlightPreviewRow>(), hasOpen: false, hasReveal: false, hasRun: true, hasCopy: false);
			break;
		case SpotlightItemKind.Web:
			// The pane answers "where is this going?" — engine, browser and the exact address —
			// because that is the only thing the user cannot see from the row. 打开 repeats Enter.
			ApplyPreview(item.Name, string.Empty, Locale.Spotlight_Preview_Kind_Web, string.Empty,
				item.Web is { } target
					? new SpotlightPreviewRow[3]
					{
						new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Engine, target.EngineName),
						new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Browser, target.BrowserName),
						new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Address, target.Url)
					}
					: Array.Empty<SpotlightPreviewRow>(),
				hasOpen: true, hasReveal: false, hasRun: false, hasCopy: false, icon: item.Icon);
			break;
		case SpotlightItemKind.WebResult:
			// A hit has nowhere to "reveal": the pane answers "which page is this?" with the
			// snippet and the exact address, and 打开 repeats Enter.
			ApplyPreview(item.Name, item.Subtitle, Locale.Spotlight_Preview_Kind_Web,
				item.Subtitle,
				item.LinkUrl is { Length: > 0 } link
					? new SpotlightPreviewRow[1]
					{
						new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Address, link)
					}
					: Array.Empty<SpotlightPreviewRow>(),
				hasOpen: true, hasReveal: false, hasRun: false, hasCopy: false, icon: item.Icon);
			break;
		case SpotlightItemKind.SearchHistory:
			// The pane answers "what does this row do?" — it puts the query back in the field,
			// exactly as if it were typed; 打开 repeats that fill.
			ApplyPreview(item.Name, string.Empty, Locale.Spotlight_SearchHistory_Header, string.Empty,
				new SpotlightPreviewRow[1]
				{
					new SpotlightPreviewRow(Locale.Spotlight_Preview_Label_Searched, FormatRelative(item.CapturedUtc))
				},
				hasOpen: true, hasReveal: false, hasRun: false, hasCopy: false, icon: item.Icon);
			break;
		default:
			ApplyPreview(Locale.Spotlight_Preview_Empty, string.Empty, string.Empty, string.Empty, Array.Empty<SpotlightPreviewRow>(), hasOpen: false, hasReveal: false, hasRun: false, hasCopy: false);
			break;
		}
	}

	/// <summary>
	/// Fill the pane's rich half — hero thumbnail, text excerpt, extra facts — without ever
	/// touching the UI thread until the result is ready.
	/// <para>
	/// The generation check is the whole correctness argument: a slow thumbnail for row 3 must not
	/// land on row 7's pane. Cancellation covers the common case (the user kept typing), the
	/// generation covers the race (the task finished just as the selection moved).
	/// </para>
	/// </summary>
	private async Task LoadFilePreviewAsync(SpotlightItem item, string path, int generation, CancellationToken cancellationToken)
	{
		try
		{
			await Task.Delay(PreviewDelayMs, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

			SpotlightPreviewContent content = await previews.LoadAsync(path, item.IsFolder, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			cancellationToken.ThrowIfCancellationRequested();

			// One line per completed preview. "The pane is blank" has several very different
			// causes (no handler, an unreadable file, a layout that never ran), and this is the
			// only place that can tell them apart after the fact.
			GlassDiagnostics.Event(
				$"[spotlight] preview {content.Flavor} media={(content.Media != null ? "yes" : "no")} " +
				$"excerpt={content.Excerpt.Length} facts={content.Facts.Count} exists={File.Exists(path)} path='{path}'");

			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				if (disposed || generation != Volatile.Read(in previewGeneration))
				{
					return;
				}

				PreviewSnapshot snapshot = previewSnapshot;
				IReadOnlyList<SpotlightPreviewRow> rows = MergeRows(snapshot.Rows, content.Facts);
				string kindLabel = KindLabelFor(content.Flavor, item.IsFolder);
				previewSnapshot = snapshot with
				{
					KindLabel = kindLabel,
					Excerpt = content.Excerpt,
					Media = content.Media,
					Rows = rows
				};
				Preview.Set(snapshot.Title, snapshot.Subtitle, kindLabel, snapshot.ContentText,
					content.Excerpt, content.Media, Preview.Icon, rows,
					snapshot.HasOpen, snapshot.HasReveal, snapshot.HasRun, snapshot.HasCopy);
			});
		}
		catch (OperationCanceledException)
		{
			// The selection moved on; the pane already belongs to another row.
		}
		catch
		{
			// A preview is an enhancement: any failure leaves the icon + rows baseline standing.
		}
	}

	/// <summary>
	/// The hero image of a clipboard image entry. It is decoded off the UI thread and only then
	/// pushed into the pane — a full-screen PNG decoded inline would stall the arrow key that
	/// selected the row. The guard is the preview generation, the same one the file thumbnails use.
	/// </summary>
	private async Task LoadClipboardImagePreviewAsync(string imagePath, int generation)
	{
		try
		{
			Bitmap? bitmap = await Task.Run(() =>
			{
				using var stream = File.OpenRead(imagePath);
				return Bitmap.DecodeToWidth(stream, 720, BitmapInterpolationMode.HighQuality);
			}).ConfigureAwait(continueOnCapturedContext: false);

			if (bitmap == null || disposed) return;

			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				if (disposed || generation != Volatile.Read(in previewGeneration)) return;

				PreviewSnapshot snapshot = previewSnapshot;
				previewSnapshot = snapshot with { Media = bitmap };
				Preview.Set(snapshot.Title, snapshot.Subtitle, snapshot.KindLabel, snapshot.ContentText,
					snapshot.Excerpt, bitmap, Preview.Icon, snapshot.Rows,
					snapshot.HasOpen, snapshot.HasReveal, snapshot.HasRun, snapshot.HasCopy);
			});
		}
		catch
		{
			// A missing / corrupt PNG leaves the pane's rows standing; the row itself still copies
			// nothing, which the copy-back already reports.
		}
	}

	private async Task LoadPreviewIconAsync(string path, int generation)
	{
		try
		{
			Bitmap? bitmap = await icons.GetIconAsync(path, 256).ConfigureAwait(continueOnCapturedContext: false);
			if (bitmap == null || disposed)
			{
				return;
			}
			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				if (!disposed && generation == Volatile.Read(in previewGeneration))
				{
					PreviewSnapshot snapshot = previewSnapshot;
					Preview.Set(snapshot.Title, snapshot.Subtitle, snapshot.KindLabel, snapshot.ContentText,
						snapshot.Excerpt, snapshot.Media, bitmap, snapshot.Rows,
						snapshot.HasOpen, snapshot.HasReveal, snapshot.HasRun, snapshot.HasCopy);
				}
			});
		}
		catch
		{
		}
	}

	private void ApplyPreview(string title, string subtitle, string kindLabel, string contentText, IReadOnlyList<SpotlightPreviewRow> rows, bool hasOpen, bool hasReveal, bool hasRun, bool hasCopy, string excerpt = "", Bitmap? media = null, Bitmap? icon = null)
	{
		previewSnapshot = new PreviewSnapshot(title, subtitle, kindLabel, contentText, excerpt, media, rows, hasOpen, hasReveal, hasRun, hasCopy);
		Preview.Set(title, subtitle, kindLabel, contentText, excerpt, media, icon, rows, hasOpen, hasReveal, hasRun, hasCopy);
	}

	/// <summary>The pane's type line, localized. The flavor itself is language-neutral.</summary>
	private static string KindLabelFor(SpotlightPreviewFlavor flavor, bool isFolder) => flavor switch
	{
		SpotlightPreviewFlavor.Image => Locale.Spotlight_Preview_Kind_Image,
		SpotlightPreviewFlavor.Pdf => Locale.Spotlight_Preview_Kind_Pdf,
		SpotlightPreviewFlavor.Document => Locale.Spotlight_Preview_Kind_Document,
		SpotlightPreviewFlavor.Presentation => Locale.Spotlight_Preview_Kind_Presentation,
		SpotlightPreviewFlavor.Spreadsheet => Locale.Spotlight_Preview_Kind_Spreadsheet,
		SpotlightPreviewFlavor.Text => Locale.Spotlight_Preview_Kind_Text,
		SpotlightPreviewFlavor.Video => Locale.Spotlight_Preview_Kind_Video,
		SpotlightPreviewFlavor.Audio => Locale.Spotlight_Preview_Kind_Audio,
		SpotlightPreviewFlavor.Archive => Locale.Spotlight_Preview_Kind_Archive,
		SpotlightPreviewFlavor.Folder => Locale.Spotlight_Preview_Kind_Folder,
		_ => isFolder ? Locale.Spotlight_Preview_Kind_Folder : Locale.Spotlight_Preview_Kind_File,
	};

    /// <summary>
    /// Append the facts the preview service discovered to the rows the view model already built.
    /// Dimensions, page count and item count belong above the path (they describe the thing);
    /// timestamps and sheet names belong below it (they describe its metadata).
    /// </summary>
    private static IReadOnlyList<SpotlightPreviewRow> MergeRows(IReadOnlyList<SpotlightPreviewRow> rows, IReadOnlyList<SpotlightPreviewFact> facts)
    {
        if (facts.Count == 0)
        {
            return rows;
        }

        List<SpotlightPreviewRow> leading = new List<SpotlightPreviewRow>(2);
        List<SpotlightPreviewRow> trailing = new List<SpotlightPreviewRow>(2);
        foreach (SpotlightPreviewFact fact in facts)
        {
            string label = FactLabel(fact.Kind);
            if (label.Length == 0)
            {
                continue;
            }

            SpotlightPreviewRow row = new SpotlightPreviewRow(label, fact.Value);
            if (fact.Kind is SpotlightPreviewFactKind.Dimensions or SpotlightPreviewFactKind.Items or SpotlightPreviewFactKind.Pages)
            {
                leading.Add(row);
            }
            else
            {
                trailing.Add(row);
            }
        }

        List<SpotlightPreviewRow> merged = new List<SpotlightPreviewRow>(leading.Count + rows.Count + trailing.Count);
        merged.AddRange(leading);
        merged.AddRange(rows);
        merged.AddRange(trailing);
        return merged;
    }

    private static string FactLabel(SpotlightPreviewFactKind kind) => kind switch
    {
        SpotlightPreviewFactKind.Dimensions => Locale.Spotlight_Preview_Label_Dimensions,
        SpotlightPreviewFactKind.Modified => Locale.Spotlight_Preview_Label_Modified,
        SpotlightPreviewFactKind.Items => Locale.Spotlight_Preview_Label_Items,
        SpotlightPreviewFactKind.Sheets => Locale.Spotlight_Preview_Label_Sheets,
        SpotlightPreviewFactKind.Pages => Locale.Spotlight_Preview_Label_Pages,
        _ => string.Empty,
    };

	private static string FormatRelative(DateTime? utc)
	{
		if (utc.HasValue)
		{
			DateTime valueOrDefault = utc.GetValueOrDefault();
			if (true)
			{
				TimeSpan timeSpan = DateTime.UtcNow - valueOrDefault;
				if (timeSpan < TimeSpan.Zero)
				{
					timeSpan = TimeSpan.Zero;
				}
				if (timeSpan < TimeSpan.FromMinutes(1L))
				{
					return "now";
				}
				if (!(timeSpan < TimeSpan.FromHours(1)))
				{
					if (!(timeSpan < TimeSpan.FromDays(1)))
					{
						return $"{(int)timeSpan.TotalDays}d";
					}
					return $"{(int)timeSpan.TotalHours}h";
				}
				return $"{(int)timeSpan.TotalMinutes}m";
			}
		}
		return "—";
	}

	private static string FormatSize(SpotlightItem item)
	{
		if (item.IsFolder || item.Size <= 0)
		{
			return "—";
		}
		string result;
		if (item.Size >= 1048576)
		{
			IFormatProvider currentCulture = CultureInfo.CurrentCulture;
			IFormatProvider provider = currentCulture;
			DefaultInterpolatedStringHandler handler = new DefaultInterpolatedStringHandler(3, 1, currentCulture);
			handler.AppendFormatted((double)item.Size / 1048576.0, "0.#");
			handler.AppendLiteral(" MB");
			result = string.Create(provider, ref handler);
		}
		else
		{
			IFormatProvider currentCulture = CultureInfo.CurrentCulture;
			IFormatProvider provider2 = currentCulture;
			DefaultInterpolatedStringHandler handler2 = new DefaultInterpolatedStringHandler(3, 1, currentCulture);
			handler2.AppendFormatted((double)item.Size / 1024.0, "0.#");
			handler2.AppendLiteral(" KB");
			result = string.Create(provider2, ref handler2);
		}
		return result;
	}

	public void Dispose()
	{
		if (!disposed)
		{
			disposed = true;
			catalog.Changed -= OnCatalogChanged;
			settings.DataChanged -= OnSettingsChanged;
			usage.Changed -= OnUsageChanged;
			clipboard.Changed -= OnClipboardChanged;
			appCategoryStore.Changed -= OnAppCategoriesChanged;
			Interlocked.Increment(ref iconGeneration);
			Interlocked.Increment(ref searchGeneration);
			Interlocked.Increment(ref previewGeneration);
			previewCancellation?.Cancel();
			previewCancellation?.Dispose();
			previewCancellation = null;
			searchCancellation?.Cancel();
			searchCancellation?.Dispose();
			searchCancellation = null;
		}
	}

	private void OnCatalogChanged()
	{
		Dispatcher.UIThread.Post(Reload);
	}

	private void OnUsageChanged()
	{
		Dispatcher.UIThread.Post(() =>
		{
			if (!disposed)
			{
				_ = RefreshRecentsAsync();
			}
		});
	}

	private void OnClipboardChanged()
	{
		Dispatcher.UIThread.Post(() =>
		{
			if (!disposed && ActiveKind == SpotlightCategoryKind.Clipboard)
			{
				SetQuery(query);
			}
		});
	}

	private void OnSettingsChanged(object? sender, AppSettings? oldData, AppSettings newData)
	{
		if (oldData?.EffectiveLauncher.SearchPlaceholder != newData.EffectiveLauncher.SearchPlaceholder)
		{
			Dispatcher.UIThread.Post(() => OnPropertyChanged("PlaceholderText"));
		}
		if (oldData?.EffectiveLauncher.ShowNames != newData.EffectiveLauncher.ShowNames)
		{
			bool showNames = newData.EffectiveLauncher.ShowNames;
			Dispatcher.UIThread.Post(() =>
			{
				foreach (SpotlightItem item in Items)
				{
					item.ShowName = showNames;
				}
			});
		}
		if (oldData?.EffectiveLauncher.FileSearch != newData.EffectiveLauncher.FileSearch)
		{
			Dispatcher.UIThread.Post(() =>
			{
				if (IsFiltering)
				{
					StartQuery();
				}
			});
		}
		// 网页搜索: the row is re-prepared on every query, so a settings change has to re-run the
		// query that is on screen — otherwise the row keeps the engine the user just replaced.
		// The inline result count is part of the same answer: a new count means a new fetch.
		if (oldData?.EffectiveLauncher.WebSearch != newData.EffectiveLauncher.WebSearch
			|| oldData?.EffectiveLauncher.EffectiveSearchEngine != newData.EffectiveLauncher.EffectiveSearchEngine
			|| oldData?.EffectiveLauncher.EffectiveSearchEngineUrl != newData.EffectiveLauncher.EffectiveSearchEngineUrl
			|| oldData?.EffectiveLauncher.EffectiveSearchBrowser != newData.EffectiveLauncher.EffectiveSearchBrowser
			|| oldData?.EffectiveLauncher.EffectiveWebResultCount != newData.EffectiveLauncher.EffectiveWebResultCount)
		{
			Dispatcher.UIThread.Post(() =>
			{
				if (IsFiltering)
				{
					StartQuery();
				}
			});
		}
		// 类别排序: the chips are rebuilt in place; the filter the user is on follows its category.
		if (!(oldData?.EffectiveLauncher.EffectiveCategoryOrder ?? LauncherCategoryKeys.Order)
				.SequenceEqual(newData.EffectiveLauncher.EffectiveCategoryOrder, StringComparer.Ordinal))
		{
			Dispatcher.UIThread.Post(RebuildCategories);
		}
		// Columns decides how many tiles the strip may hold (one row of the grid's cells), so a
		// column change has to re-ask for the recents, not just re-flow the grid.
		if (oldData?.EffectiveLauncher.RecentApps != newData.EffectiveLauncher.RecentApps
			|| oldData?.EffectiveLauncher.Columns != newData.EffectiveLauncher.Columns)
		{
			_ = RefreshRecentsAsync();
		}
		if (oldData?.EffectiveLauncher.ClipboardHistory != newData.EffectiveLauncher.ClipboardHistory)
		{
			clipboard.RefreshSettings();
		}
		// 排序方式 changes the grid's order, not its content: a reload is the one path that
		// re-applies usage metadata and the mode in the same pass.
		if (oldData?.EffectiveLauncher.SortMode != newData.EffectiveLauncher.SortMode)
		{
			Dispatcher.UIThread.Post(Reload);
		}
		string? a = oldData?.EffectiveLauncher.EffectiveFolder;
		string current = newData.EffectiveLauncher.EffectiveFolder;
		if (!string.Equals(a, current, StringComparison.OrdinalIgnoreCase))
		{
			Dispatcher.UIThread.Post(() =>
			{
				catalog.Start(current);
				Reload();
			});
		}
	}

	private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}
}
