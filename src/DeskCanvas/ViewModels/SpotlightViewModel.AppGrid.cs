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
	// ---- app-grid categories (macOS-Launchpad-style clusters) ------------------------------
	//
	// A second, independent bar from the search filter chips: the grid groups the user's own
	// shortcuts into named clusters ("开发" / "游戏" / …), persisted in launcher-categories.json.
	// The 全部 position is synthetic (it owns no entries) and always sits at index 0, so the
	// stored ids never collide with it.

	/// <summary>Rebuild the bar from the store, keeping the user on the same category when it still exists.</summary>
	/// <param name="selectId">Category to select instead (a freshly created one), or null to keep the current.</param>
	public void RefreshAppCategories(string? selectId = null)
	{
		var previousId = selectId
			?? (ActiveAppCategoryValue?.Id);
		var stored = appCategoryStore.Categories;

		var next = new List<LauncherAppCategory>(stored.Count + 1)
		{
			new(string.Empty, Locale.Spotlight_Category_All, []),
		};
		next.AddRange(stored.Where(category => category.Name.Length > 0));

		var index = 0;
		if (!string.IsNullOrEmpty(previousId))
		{
			var found = next.FindIndex(category => category.Id == previousId);
			if (found > 0) index = found;
		}

		appCategories = next;
		activeAppCategory = Math.Clamp(index, 0, next.Count - 1);

		OnPropertyChanged(nameof(AppCategories));
		OnPropertyChanged(nameof(ActiveAppCategory));
		OnPropertyChanged(nameof(ActiveAppCategoryValue));
		RebuildGridItems();
	}

	/// <summary>Filter the grid by a position in <see cref="AppCategories"/> (0 = 全部).</summary>
	public void SetAppCategory(int index)
	{
		var clamped = Math.Clamp(index, 0, Math.Max(0, appCategories.Count - 1));
		if (clamped == activeAppCategory) return;

		activeAppCategory = clamped;
		OnPropertyChanged(nameof(ActiveAppCategory));
		OnPropertyChanged(nameof(ActiveAppCategoryValue));
		RebuildGridItems();
	}

	/// <summary>Step the bar by <paramref name="delta"/> positions, wrapping at both ends.</summary>
	public void StepAppCategory(int delta)
	{
		var count = appCategories.Count;
		if (count <= 1) return;
		SetAppCategory(((activeAppCategory + delta) % count + count) % count);
	}

	/// <summary>Create a category (named <paramref name="name"/>, or a localized default) and select it.</summary>
	public LauncherAppCategory CreateAppCategory(string? name)
	{
		var fallback = string.Format(Locale.Spotlight_AppCategory_DefaultName, appCategories.Count);
		LauncherAppCategory? created = null;

		categoryMutations++;
		try
		{
			created = appCategoryStore.Create(string.IsNullOrWhiteSpace(name) ? fallback : name);
		}
		finally
		{
			categoryMutations--;
		}

		RefreshAppCategories(created.Id);
		return created;
	}

	/// <summary>Rename a category. Blank names fall back to the store's normalization.</summary>
	public void RenameAppCategory(string id, string? name) =>
		MutateAppCategories(() => appCategoryStore.Rename(id, name));

	/// <summary>Delete a category; its entries fall back to 全部.</summary>
	public void DeleteAppCategory(string id) =>
		MutateAppCategories(() => appCategoryStore.Delete(id));

	/// <summary>File an entry into a category (<c>null</c> = unfile it, i.e. 全部 only).</summary>
	public void MoveToAppCategory(string entryKey, string? categoryId) =>
		MutateAppCategories(() => appCategoryStore.Assign(entryKey, categoryId));

	/// <summary>The category that owns <paramref name="entryKey"/>, or null when it is unfiled.</summary>
	public LauncherAppCategory? CategoryOfEntry(string entryKey) => appCategoryStore.CategoryOf(entryKey);

	private void MutateAppCategories(Action mutate)
	{
		categoryMutations++;
		try
		{
			mutate();
		}
		finally
		{
			categoryMutations--;
		}

		// Our own write: refresh here (with the current selection preserved by id) instead of
		// letting the store's event do it a second time.
		RefreshAppCategories();
	}

	/// <summary>Drop stored keys whose shortcut no longer exists in the catalogue.</summary>
	private void PruneAppCategoryKeys()
	{
		var live = Items.Where(item => item.Entry != null).Select(item => item.Entry!.Key).ToList();
		if (live.Count == 0) return;

		categoryMutations++;
		try
		{
			appCategoryStore.Prune(live);
		}
		finally
		{
			categoryMutations--;
		}
	}

	private void RebuildGridItems()
	{
		var active = ActiveAppCategoryValue;

		GridItems.Clear();
		foreach (var item in Items)
		{
			if (active is not null)
			{
				if (item.Entry is not { } entry || !active.Contains(entry.Key)) continue;
			}

			GridItems.Add(item);
		}

		OnPropertyChanged(nameof(GridItems));
		OnPropertyChanged(nameof(IsEmptyAppCategory));
	}

	private void OnAppCategoriesChanged()
	{
		if (categoryMutations > 0) return;
		Dispatcher.UIThread.Post(() =>
		{
			if (!disposed) RefreshAppCategories();
		});
	}

	/// <summary>
	/// The grid's display order. Pinned tiles are floated first in every mode — a pin is a
	/// placement, not a sort key — and each mode keeps the name order as its tie-breaker so the
	/// grid never reshuffles between two apps that score the same.
	/// </summary>
	private static IEnumerable<SpotlightItem> OrderTiles(
		List<SpotlightItem> tiles, LauncherSortMode sortMode)
	{
		IEnumerable<SpotlightItem> ordered = sortMode switch
		{
			LauncherSortMode.LastUsed => tiles
				.OrderByDescending(item => item.LastLaunchedUtc ?? DateTime.MinValue)
				.ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
			LauncherSortMode.MostUsed => tiles
				.OrderByDescending(item => item.LaunchCount)
				.ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
			// Name (default): the catalogue already sorted by display name, but ordering here
			// keeps the rule independent of the catalogue's own implementation.
			_ => tiles.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
		};

		return ordered.Where(item => item.IsPinned).Concat(ordered.Where(item => !item.IsPinned));
	}

	public void SetQuery(string? text)
	{
		var raw = text ?? string.Empty;

		// 空格视图：一个空格 = 最近搜索记录；两个及以上空格 = 最近通过搜索打开（由设置开关
		// 控制）。两者都保留原始未剪裁的查询文本，StartQuery 按长度区分走哪条路径。
		bool whitespaceOnly = raw.Length > 0 && string.IsNullOrWhiteSpace(raw);
		bool showSearchHistory = whitespaceOnly && raw.Length == 1;
		bool showRecentLaunches = whitespaceOnly && raw.Length >= 2
			&& settings.Get().EffectiveLauncher.SpaceShowsRecentLaunches;
		if (showSearchHistory || showRecentLaunches)
		{
			if (prefixOverrodeCategory)
			{
				prefixOverrodeCategory = false;
				SetCategory(categoryBeforePrefix);
			}
			Query = raw;
			StartQuery();
			return;
		}

		var trimmed = raw.Trim();
		if (TryMatchPrefix(trimmed, out var targetKind, out var stripped))
		{
			if (!prefixOverrodeCategory)
			{
				categoryBeforePrefix = activeCategory;
				prefixOverrodeCategory = true;
			}
			SetCategoryByKind(targetKind);
			Query = trimmed;
			StartQuery(targetKind, stripped);
			return;
		}

		if (prefixOverrodeCategory)
		{
			prefixOverrodeCategory = false;
			SetCategory(categoryBeforePrefix);
		}

		Query = trimmed;
		StartQuery();
	}

	public void ResetIcons()
	{
		Interlocked.Increment(ref iconGeneration);
		icons.ClearMemoryCache();
		foreach (SpotlightItem item in Items)
		{
			item.Icon = null;
		}
	}

	public void RefreshFileIndex()
	{
		files.InvalidateIndex();
	}

	private void StartQuery(SpotlightCategoryKind? targetKind = null, string? strippedQuery = null)
	{
		if (disposed) return;

		int generation = Interlocked.Increment(ref searchGeneration);
		searchCancellation?.Cancel();
		searchCancellation?.Dispose();
		searchCancellation = null;

		// 单空格：最近的搜索记录。列表里的每一行只是把文字填回输入框（由窗口拦截，不执行
		// 任何动作），条数复用"最近打开展示数量"设置。
		if (query.Length == 1 && char.IsWhiteSpace(query[0]))
		{
			IsSearching = false;
			SearchHint = null;
			lastGroups = Array.Empty<SpotlightGroup>();
			int historyCount = settings.Get().EffectiveLauncher.SpaceRecentLaunchesCount;
			var history = searchHistory.GetRecent(historyCount);
			Results.Clear();
			if (history.Count > 0)
			{
				Results.Add(SpotlightItem.CreateHeader(Locale.Spotlight_SearchHistory_Header));
				foreach (var entry in history)
				{
					Results.Add(SpotlightItem.ForSearchHistory(entry.Query, entry.Timestamp, FormatRelative(entry.Timestamp)));
				}
			}
			OnPropertyChanged("IsEmptyResult");
			OnPropertyChanged("Results");
			UpdateGlyph();
			return;
		}

		// 双空格（或更多空白）且 SpaceShowsRecentLaunches 开启:
		// Display recently opened items from search results.
		if (string.IsNullOrWhiteSpace(query) && query.Length > 0 && settings.Get().EffectiveLauncher.SpaceShowsRecentLaunches)
		{
			IsSearching = false;
			SearchHint = null;
			lastGroups = Array.Empty<SpotlightGroup>();
			var maxCount = settings.Get().EffectiveLauncher.SpaceRecentLaunchesCount;
			var recents = recentLaunches.GetRecent(maxCount);
			Results.Clear();
			if (recents.Count > 0)
			{
				Results.Add(SpotlightItem.CreateHeader(Locale.Spotlight_RecentLaunches_Header));
				int iconGen = Volatile.Read(in iconGeneration);
				foreach (var recent in recents)
				{
					var item = MapRecentLaunch(recent, iconGen);
					if (item != null)
					{
						Results.Add(item);
					}
				}
			}
			OnPropertyChanged("IsEmptyResult");
			OnPropertyChanged("Results");
			UpdateGlyph();
			return;
		}

		if (!IsFiltering)
		{
			IsSearching = false;
			SearchHint = null;
			lastGroups = Array.Empty<SpotlightGroup>();
			ApplyResults();
			_ = RefreshRecentsAsync();
			return;
		}

		// 浏览：锁定类别 + 空查询不是"没得搜"，而是"这个类别里有什么"。它取代下面的网格分支，
		// 但走同一条 generation / 取消令牌——浏览必须和普通查询一样便宜、一样可取消。
		if (query.Length == 0 && browseKind is { } browse)
		{
			lastGroups = Array.Empty<SpotlightGroup>();
			IsSearching = true;
			SearchHint = null;
			var browseCancellation = new CancellationTokenSource();
			searchCancellation = browseCancellation;
			_ = RouteBrowseAsync(browse, generation, browseCancellation.Token);
			return;
		}

		if (!targetKind.HasValue && TryMatchPrefix(query, out var matchedKind, out var stripped))
		{
			targetKind = matchedKind;
			strippedQuery = stripped;
		}

		// When query is just the prefix (stripped query is empty):
		// Switch category chip and show category default list / app list.
		if (targetKind.HasValue && string.IsNullOrEmpty(strippedQuery))
		{
			IsSearching = false;
			SearchHint = null;
			lastGroups = Array.Empty<SpotlightGroup>();
			Results.Clear();

			if (targetKind.Value == SpotlightCategoryKind.Apps)
			{
				Results.Add(SpotlightItem.CreateHeader(Locale.Spotlight_Category_Apps));
				foreach (var item in Items)
				{
					Results.Add(item);
				}
			}
			else if (targetKind.Value == SpotlightCategoryKind.Clipboard)
			{
				var entries = clipboard.Entries;
				if (entries.Count > 0)
				{
					Results.Add(SpotlightItem.CreateHeader(Locale.Spotlight_Category_Clipboard));
					foreach (var entry in entries)
					{
						Results.Add(CreateClipboardItem(entry));
					}
				}
			}

			OnPropertyChanged("IsEmptyResult");
			OnPropertyChanged("Results");
			UpdateGlyph();
			return;
		}

		string searchText = strippedQuery ?? query;
		CancellationTokenSource cancellationTokenSource = (searchCancellation = new CancellationTokenSource());
		IsSearching = true;
		_ = RouteFastAppsAsync(searchText, generation, cancellationTokenSource.Token);
		_ = RouteAsync(searchText, generation, cancellationTokenSource.Token);
	}

	/// <summary>
	/// 一条剪贴板历史 → 一行。三种格式的差异集中在这里：标题来自 Provider（图片尺寸 / 第一个文件名），
	/// 副标题是"数量 · 来源 · 相对时间"，图标按格式取（图片解码缩略图、文件取系统图标、文本用剪贴板字形）。
	/// </summary>
	private SpotlightItem CreateClipboardItem(ClipboardEntry entry)
	{
		var captured = entry;
		var item = SpotlightItem.ForClipboard(
			entry.Id,
			entry.Text,
			entry.IsLink,
			entry.CapturedUtc,
			entry.SourceProcess,
			() => Task.FromResult(clipboard.CopyBack(captured.Id) is not null),
			entry.Kind,
			// A text row keeps showing the whole body (multi-line, first line readable); only the
			// two binary kinds need a composed name.
			title: entry.Kind == ClipboardContentKind.Text ? null : SpotlightClipboardProvider.TitleOf(entry),
			entry.ImagePath,
			entry.FilePaths,
			entry.ImageWidth,
			entry.ImageHeight);

		item.Subtitle = SpotlightClipboardProvider.SubtitleOf(entry);
		LoadClipboardIcon(item, Volatile.Read(in iconGeneration));
		return item;
	}

	/// <summary>
	/// The row's picture, per format: an image gets its own pixels (a 72 px thumbnail decoded from
	/// the stored PNG — its shell icon would be a generic picture), files get the first file's shell
	/// icon, and text already wears the clip glyph. Both are asynchronous: a 4K PNG decode must not
	/// block the keystroke that built the list.
	/// </summary>
	private void LoadClipboardIcon(SpotlightItem item, int generation)
	{
		switch (item.ClipboardKind)
		{
			case ClipboardContentKind.Image when item.ClipboardImagePath is { Length: > 0 } imagePath:
				_ = LoadClipboardThumbnailAsync(item, imagePath, generation);
				break;
			case ClipboardContentKind.Files when item.ClipboardFilePaths is { Count: > 0 } files:
				_ = LoadResultIconAsync(item, files[0], generation);
				break;
		}
	}

	/// <summary>Decode one clipboard image down to row size. Same generation guard as the shell
	/// icon path: the list may have been rebuilt before the decode finished.</summary>
	private async Task LoadClipboardThumbnailAsync(SpotlightItem item, string imagePath, int generation)
	{
		try
		{
			Bitmap? bitmap = await Task.Run(() =>
			{
				using var stream = File.OpenRead(imagePath);
				return Bitmap.DecodeToWidth(stream, 72, BitmapInterpolationMode.MediumQuality);
			}).ConfigureAwait(continueOnCapturedContext: false);

			if (bitmap == null || disposed) return;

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
			// A thumbnail is cosmetic: the row keeps the letter placeholder / clip glyph.
		}
	}

	private SpotlightItem? MapRecentLaunch(SpotlightRecentLaunch recent, int generation)
	{
		switch (recent.Kind)
		{
		case SpotlightItemKind.App:
		{
			var entry = catalog.Entries.FirstOrDefault(e => e.Key == recent.Id || e.Target == recent.Target)
				?? new LauncherEntry(recent.Display, recent.Target ?? recent.Id, recent.Target, IsBroken: false);
			var item = new SpotlightItem(entry)
			{
				Subtitle = recent.Sub ?? entry.ShortcutPath
			};
			ApplyUsage(item);
			if (!string.IsNullOrEmpty(entry.ShortcutPath))
			{
				_ = LoadResultIconAsync(item, entry.ShortcutPath, generation);
			}
			return item;
		}
		case SpotlightItemKind.File:
		{
			var path = recent.Target ?? recent.Id;
			bool isFolder = Directory.Exists(path);
			long size = 0L;
			if (!isFolder && File.Exists(path))
			{
				try { size = new FileInfo(path).Length; } catch { }
			}
			var item = new SpotlightItem(new FileSearchHit(recent.Display, path, isFolder, size, 0));
			if (!string.IsNullOrEmpty(recent.Sub))
			{
				item.Subtitle = recent.Sub;
			}
			_ = LoadResultIconAsync(item, path, generation);
			return item;
		}
		case SpotlightItemKind.Clipboard:
		{
			var capturedId = recent.Id.StartsWith("clip:", StringComparison.Ordinal)
				? recent.Id["clip:".Length..]
				: recent.Id;

			// The live entry knows which format this was (text / image / files) and carries the
			// payload the row needs; the recents record only kept the display strings. Falling back
			// to the record covers an entry that has since aged out of the history.
			if (clipboard.Entries.FirstOrDefault(e => string.Equals(e.Id, capturedId, StringComparison.Ordinal)) is { } entry)
			{
				return CreateClipboardItem(entry);
			}

			return SpotlightItem.ForClipboard(
				capturedId, recent.Display, isLink: false, recent.Timestamp, recent.Sub,
				() => Task.FromResult(clipboard.CopyBack(capturedId) is not null));
		}
		case SpotlightItemKind.Web:
		case SpotlightItemKind.WebResult:
		{
			var url = recent.Target ?? recent.Id;
			return SpotlightItem.ForWebHit(
				new SpotlightWebHit(recent.Display, url, recent.Sub ?? string.Empty),
				() =>
				{
					var browser = settings.Get().EffectiveLauncher.EffectiveSearchBrowser;
					if (!SpotlightWebProvider.Open(new SpotlightWebQuery(string.Empty, string.Empty, string.Empty, url, string.Empty, browser)))
					{
						LauncherCatalog.OpenPath(url);
					}
					return Task.FromResult(true);
				});
		}
		default:
		{
			return SpotlightItem.ForWorkflow(
				recent.Id, recent.Display, recent.Sub, null,
				() =>
				{
					if (!string.IsNullOrEmpty(recent.Target))
					{
						LauncherCatalog.OpenPath(recent.Target);
						return Task.FromResult(true);
					}
					return Task.FromResult(false);
				});
		}
		}
	}

	private async Task RouteFastAppsAsync(string text, int generation, CancellationToken cancellationToken)
	{
		try
		{
			var fastGroups = await router.RouteFastAppsAsync(text, 40, cancellationToken).ConfigureAwait(false);
			if (cancellationToken.IsCancellationRequested) return;

			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				if (!disposed && generation == Volatile.Read(in searchGeneration))
				{
					if (lastGroups.Count == 0 || (lastGroups.Count == 1 && lastGroups[0].Kind == SpotlightResultKind.App))
					{
						lastGroups = fastGroups;
						ApplyResults();
					}
				}
			});
		}
		catch
		{
		}
	}

	/// <summary>
	/// Run one browse request and land its groups in <see cref="lastGroups"/>.
	/// <para>
	/// Deliberately no <see cref="SearchDelayMs"/> debounce: a browse is a direct gesture (Alt+1 or a
	/// click), not a keystroke, so waiting would only make the launcher feel heavy. The generation
	/// gate and the token are the same ones the query path uses, so a browse superseded by a
	/// keystroke is dropped exactly like a stale query.
	/// </para>
	/// </summary>
	private async Task RouteBrowseAsync(SpotlightCategoryKind kind, int generation, CancellationToken cancellationToken)
	{
		IReadOnlyList<SpotlightGroup> groups = Array.Empty<SpotlightGroup>();
		try
		{
			var request = new SpotlightQueryRequest(string.Empty, BrowseLimit, Browse: BrowseKindOf(kind));
			var outcome = await router.RouteAsync(request, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			cancellationToken.ThrowIfCancellationRequested();
			groups = outcome.Groups;
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch
		{
		}

		await Dispatcher.UIThread.InvokeAsync(() =>
		{
			if (!disposed && generation == Volatile.Read(in searchGeneration))
			{
				lastGroups = groups;
				IsSearching = false;
				SearchHint = null;
				ApplyResults();
			}
		});
	}

	private async Task RouteAsync(string text, int generation, CancellationToken cancellationToken)
	{
		IReadOnlyList<SpotlightGroup> groups = Array.Empty<SpotlightGroup>();
		bool stillSearching = false;
		string? hint = null;
		try
		{
			await Task.Delay(110, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			SpotlightQueryOutcome outcome = await router.RouteAsync(new SpotlightQueryRequest(text), cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			cancellationToken.ThrowIfCancellationRequested();
			groups = outcome.Groups;
			stillSearching = outcome.SearchingFiles;
			hint = outcome.Hint ?? BuildFileHint();
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch
		{
		}
		await Dispatcher.UIThread.InvokeAsync(() =>
		{
			if (!disposed && generation == Volatile.Read(in searchGeneration))
			{
				lastGroups = groups;
				IsSearching = stillSearching;
				SearchHint = hint;
				ApplyResults();
			}
		});

		// Second phase: the local rows are on screen already, so the network round-trip cannot
		// delay them. The hits merge into the same 网页 group and arrive as their own repaint.
		_ = LoadWebResultsAsync(text, generation, cancellationToken);
	}

	/// <summary>
	/// Fetch the engine's own answers for <paramref name="text"/> and fold them into the group the
	/// action row lives in. Best effort: a cancelled, slow or refused request leaves the list
	/// exactly as the local sources left it.
	/// </summary>
	private async Task LoadWebResultsAsync(string text, int generation, CancellationToken cancellationToken)
	{
		// A formula already has its answer in the pill; searching it would spend a request on
		// something the list is explicitly hiding (see ApplyResults).
		if (HasCalculation) return;

		try
		{
			var hits = await webResults.QueryAsync(text, cancellationToken).ConfigureAwait(false);
			if (hits.Count == 0 || cancellationToken.IsCancellationRequested) return;

			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				if (disposed || generation != Volatile.Read(in searchGeneration)) return;

				lastGroups = SpotlightQueryRouter.WithWebResults(lastGroups, hits);
				ApplyResults();
			});
		}
		catch
		{
			// The inline list is an enhancement; its failure is not the search's failure.
		}
	}

	private string? BuildFileHint()
	{
		string? detail = files.Detail;
		if (1 == 0)
		{
		}
		string? result;
		if (detail == "invalid-regex")
		{
			result = Locale.Spotlight_Search_InvalidRegex;
		}
		else if (detail == "everything-elevated")
		{
			result = Locale.Spotlight_Search_EverythingElevated;
		}
		else if (detail == "everything-unresponsive")
		{
			// Everything is on screen but did not answer this query. Saying "start Everything"
			// here is the confusing case users report: the program is already running.
			result = Locale.Spotlight_Search_EverythingUnresponsive;
		}
		else
		{
			result = ((files.Backend == FileSearchBackend.LocalIndex) ? Locale.Spotlight_Search_LocalIndex : null);
		}
		if (1 == 0)
		{
		}
		return result;
	}

}
