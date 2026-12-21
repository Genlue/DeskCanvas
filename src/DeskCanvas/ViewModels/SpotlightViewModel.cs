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

public sealed partial class SpotlightViewModel : INotifyPropertyChanged, IDisposable
{
	private readonly record struct PreviewSnapshot(string Title, string Subtitle, string KindLabel, string ContentText, string Excerpt, Bitmap? Media, IReadOnlyList<SpotlightPreviewRow> Rows, bool HasOpen, bool HasReveal, bool HasRun, bool HasCopy);

	private const int SearchDelayMs = 110;

	/// <summary>
	/// Quiet period before a file's thumbnail is asked for.
	/// <para>
	/// Arrow-key navigation moves the selection faster than the shell can render a thumbnail, and
	/// every request that is superseded still costs a handler round-trip. One pause = one preview;
	/// the pane's icon and detail rows are already painted, so the delay is invisible.
	/// </para>
	/// </summary>
	private const int PreviewDelayMs = 120;

	/// <summary>Hard cap of 最近使用 tiles; the live cap is the grid's column count (see RefreshRecentsAsync).</summary>
	private const int RecentLimit = 8;

	private const int RouteLimit = 40;

	/// <summary>
	/// Per-source cap for a browse. A browse promises "everything this category can list", so it
	/// cannot use the 40-row query budget; 200 is the same ceiling the file source uses and more
	/// rows than the list can usefully scroll.
	/// </summary>
	private const int BrowseLimit = 200;

	private readonly SpotlightQueryRouter router;

	private readonly LauncherCatalog catalog;

	private readonly ShellIconService icons;

	private readonly SpotlightPreviewService previews;

	/// <summary>
	/// The network half of 网页搜索. It is queried <b>after</b> the local sources are on screen:
	/// the inline hits are an enhancement, and a slow DNS must never delay the app/file rows.
	/// </summary>
	private readonly SpotlightWebResults webResults;

	private readonly SpotlightUsageStore usage;

	private readonly SpotlightAppCategoryStore appCategoryStore;

	/// <summary>
	/// &gt; 0 while this view model is the one writing to <see cref="appCategoryStore"/>: its own
	/// mutation already refreshes with intent (the new category selected), so the store's Changed
	/// event must not run a second, selection-losing refresh behind it.
	/// </summary>
	private int categoryMutations;

	private readonly SpotlightRecentLaunchStore recentLaunches;

	private readonly SpotlightSearchHistoryStore searchHistory;

	private readonly SpotlightClipboardService clipboard;

	private readonly FileSearchService files;

	private readonly IAppSettingsProvider settings;

	private string query = string.Empty;

	/// <summary>
	/// The category a browse is locked to (分类圆钮 Alt+1..4), or null for an ordinary query. It is
	/// <b>state of the field</b>, not of the query: an empty query plus a browse kind is "list this
	/// category", an empty query without one is the app grid. See <see cref="BeginBrowse"/>.
	/// </summary>
	private SpotlightCategoryKind? browseKind;

	private int activeCategory;

	private bool prefixOverrodeCategory;

	private int categoryBeforePrefix;

	private bool isSettingCategoryInternal;

	private int iconGeneration;

	private int searchGeneration;

	private int previewGeneration;

	private CancellationTokenSource? previewCancellation;

	private CancellationTokenSource? searchCancellation;

	private bool searching;

	private string? searchHint;

	private IReadOnlyList<SpotlightGroup> lastGroups = Array.Empty<SpotlightGroup>();

	private SpotlightItem? selected;

	private bool disposed;

	private string? calculation;

	private string? calculationValue;

	private SpotlightGlyphKind queryGlyph = SpotlightGlyphKind.Apps;

	/// <summary>
	/// Whether the empty-query surface is the app grid. False in 搜索栏式唤出, where the empty
	/// query is a bare search field: the App Store artwork belongs to the grid, not to the field.
	/// </summary>
	private bool appGridVisible = true;

	private PreviewSnapshot previewSnapshot;

	public ObservableCollection<SpotlightItem> Items { get; } = new ObservableCollection<SpotlightItem>();

	/// <summary>
	/// What the app grid actually shows: <see cref="Items"/> filtered by the active app category
	/// (全部 = everything). The grid binds to this collection, while search/recents/lookups keep
	/// reading the unfiltered <see cref="Items"/> — a category is a view of the catalogue, not a
	/// second catalogue.
	/// </summary>
	public ObservableCollection<SpotlightItem> GridItems { get; } = new ObservableCollection<SpotlightItem>();

	/// <summary>
	/// The app-grid category bar: 全部 first, then the user's own categories in creation order.
	/// Distinct from <see cref="Categories"/>, which is the <b>search</b> filter bar (应用/图片/文件…)
	/// — different question, different bar, different persistence.
	/// </summary>
	public IReadOnlyList<LauncherAppCategory> AppCategories => appCategories;

	private List<LauncherAppCategory> appCategories = [];

	/// <summary>Index into <see cref="AppCategories"/>; 0 is always 全部.</summary>
	public int ActiveAppCategory => activeAppCategory;

	private int activeAppCategory;

	/// <summary>The category the grid is filtered by, or null for 全部.</summary>
	public LauncherAppCategory? ActiveAppCategoryValue =>
		activeAppCategory > 0 && activeAppCategory < appCategories.Count
			? appCategories[activeAppCategory]
			: null;

	/// <summary>
	/// A category with nothing in it: the grid is empty although the launcher folder is not. The
	/// view shows its own "这个分类还没有应用" state instead of the import hint.
	/// </summary>
	public bool IsEmptyAppCategory => !IsFiltering && Items.Count > 0 && GridItems.Count == 0;

	public ObservableCollection<SpotlightItem> RecentItems { get; } = new ObservableCollection<SpotlightItem>();

	public ObservableCollection<SpotlightItem> Results { get; } = new ObservableCollection<SpotlightItem>();

	/// <summary>
	/// The category bar, in the order the chips are drawn. Each position is also the chip's
	/// F-key slot only until the user rearranges them (设置 › 类别快捷键): a gesture belongs to a
	/// category, never to a position. 快捷指令 is deliberately absent — its rows live under
	/// 组件 (see <see cref="MatchesCategory"/>).
	/// </summary>
	public IReadOnlyList<SpotlightCategory> Categories => categories;

	private List<SpotlightCategory> categories = [];

	public int ActiveCategory => activeCategory;

	/// <summary>
	/// What the active chip filters by. The chip's <b>position</b> changes when the user rearranges
	/// the bar, so every filter decision reads this, never the index.
	/// </summary>
	public SpotlightCategoryKind ActiveKind =>
		activeCategory >= 0 && activeCategory < categories.Count
			? categories[activeCategory].Kind
			: SpotlightCategoryKind.All;

	public string Query
	{
		get
		{
			return query;
		}
		private set
		{
			if (!(query == value))
			{
				query = value;
				OnPropertyChanged("Query");
				OnPropertyChanged("IsFiltering");
				OnPropertyChanged("IsEmptyFolder");
				UpdateCalculation();
			}
		}
	}

	public string? Calculation => calculation;

	public bool HasCalculation => calculation != null;

	public string? CalculationValue => calculationValue;

	public SpotlightGlyphKind QueryGlyph => queryGlyph;

	public bool GlyphIsFilled => SpotlightGlyphs.IsFilled(queryGlyph);

	/// <summary>
	/// Whether the launcher is showing a list rather than the app grid. Two things put it there: a
	/// query the user typed, and a browse (a locked category with an empty query). They share this
	/// one flag on purpose — the grid / list swap, the preview column's "only while filtering"
	/// rule, the card's full height and the 最近使用 row all hang off it, and a browse wants every
	/// one of them.
	/// </summary>
	public bool IsFiltering => query.Length > 0 || browseKind is not null;

	/// <summary>The category a browse is locked to, or null. The window paints the orb / chip from it.</summary>
	public SpotlightCategoryKind? BrowseKind => browseKind;

	/// <summary>Whether the list is the whole content of a locked category (no query involved).</summary>
	public bool IsBrowsing => browseKind is not null;

	public bool IsEmptyFolder => !IsFiltering && Items.Count == 0;

	public bool IsEmptyResult => IsFiltering && Results.Count == 0 && !IsSearching && !HasCalculation;

	public bool IsSearching
	{
		get
		{
			return searching;
		}
		private set
		{
			if (searching != value)
			{
				searching = value;
				OnPropertyChanged("IsSearching");
				OnPropertyChanged("IsEmptyResult");
			}
		}
	}

	public string? SearchHint
	{
		get
		{
			return searchHint;
		}
		private set
		{
			if (!(searchHint == value))
			{
				searchHint = value;
				OnPropertyChanged("SearchHint");
				OnPropertyChanged("HasSearchHint");
			}
		}
	}

	public bool HasSearchHint => !string.IsNullOrEmpty(searchHint);

	public FileSearchBackend FileBackend => files.Backend;

	public string Folder => settings.Get().EffectiveLauncher.EffectiveFolder;

	public SpotlightPreviewViewModel Preview { get; } = new SpotlightPreviewViewModel();

	public SpotlightItem? Selected => selected;

	public event Action? OpenSettingsRequested;

	public event PropertyChangedEventHandler? PropertyChanged;

	public SpotlightViewModel(SpotlightQueryRouter router, LauncherCatalog catalog, ShellIconService icons, SpotlightUsageStore usage, SpotlightClipboardService clipboard, FileSearchService files, IAppSettingsProvider settings, SpotlightPreviewService previews, SpotlightWebResults webResults, SpotlightRecentLaunchStore? recentLaunches = null, SpotlightSearchHistoryStore? searchHistory = null, SpotlightAppCategoryStore? appCategoryStore = null)
	{
		this.router = router;
		this.catalog = catalog;
		this.icons = icons;
		this.previews = previews;
		this.usage = usage;
		this.clipboard = clipboard;
		this.files = files;
		this.settings = settings;
		this.webResults = webResults;
		this.recentLaunches = recentLaunches ?? new SpotlightRecentLaunchStore();
		this.searchHistory = searchHistory ?? new SpotlightSearchHistoryStore();
		this.appCategoryStore = appCategoryStore ?? new SpotlightAppCategoryStore();
		categories = BuildCategories(SavedCategoryOrder());
		this.appCategoryStore.Changed += OnAppCategoriesChanged;
		catalog.Changed += OnCatalogChanged;
		settings.DataChanged += OnSettingsChanged;
		usage.Changed += OnUsageChanged;
		clipboard.Changed += OnClipboardChanged;
		BindPreview(null);
	}

	/// <summary>The chip order the settings ask for; a settings file that cannot be read falls back to the default.</summary>
	private IReadOnlyList<string> SavedCategoryOrder()
	{
		try
		{
			return settings.Get().EffectiveLauncher.EffectiveCategoryOrder;
		}
		catch
		{
			return LauncherCategoryKeys.Order;
		}
	}

	/// <summary>Map the stored order onto the localized chips, skipping anything unrecognisable.</summary>
	private static List<SpotlightCategory> BuildCategories(IReadOnlyList<string> order)
	{
		var result = new List<SpotlightCategory>(order.Count);
		foreach (var key in order)
		{
			var kind = KindForKey(key);
			if (kind == null) continue;
			result.Add(new SpotlightCategory(kind.Value, LabelFor(kind.Value)));
		}

		// A settings file can never leave the bar empty: without chips there is no way back.
		if (result.Count == 0)
			result.Add(new SpotlightCategory(SpotlightCategoryKind.All, Locale.Spotlight_Category_All));

		return result;
	}

	private static SpotlightCategoryKind? KindForKey(string key) => SpotlightCategoryVisuals.KindForKey(key);

	private static string LabelFor(SpotlightCategoryKind kind) => SpotlightCategoryVisuals.LabelFor(kind);

	/// <summary>
	/// Re-read the saved chip order (设置 › 类别快捷键 rearranges it). The <b>filter</b> the user
	/// is on survives the move: it is the same category at a new position, not a new category.
	/// </summary>
	private void RebuildCategories()
	{
		var kind = ActiveKind;
		var next = BuildCategories(SavedCategoryOrder());

		var same = next.Count == categories.Count;
		for (var i = 0; same && i < next.Count; i++)
			same = next[i].Kind == categories[i].Kind && next[i].Label == categories[i].Label;
		if (same) return;

		categories = next;
		var index = categories.FindIndex(category => category.Kind == kind);
		activeCategory = index >= 0 ? index : 0;

		OnPropertyChanged("Categories");
		OnPropertyChanged("ActiveCategory");
		OnPropertyChanged("PlaceholderText");
		ApplyResults();
	}

	public void SetCategory(int index)
	{
		int num = Math.Clamp(index, 0, Categories.Count - 1);
		if (activeCategory != num)
		{
			if (!isSettingCategoryInternal)
			{
				prefixOverrodeCategory = false;
				categoryBeforePrefix = num;
			}
			activeCategory = num;
			// A browse belongs to exactly ONE category: picking another chip (including 全部)
			// leaves it. With the query empty that is precisely "back to the app grid", which is
			// the documented second way out besides Esc.
			if (browseKind.HasValue && categories[num].Kind != browseKind.Value)
			{
				browseKind = null;
				NotifyBrowseChanged();
			}
			OnPropertyChanged("ActiveCategory");
			OnPropertyChanged("PlaceholderText");
			ApplyResults();
		}
	}

	public void SetCategoryByKind(SpotlightCategoryKind kind)
	{
		var index = categories.FindIndex(c => c.Kind == kind);
		if (index >= 0)
		{
			var prevInternal = isSettingCategoryInternal;
			isSettingCategoryInternal = true;
			try
			{
				SetCategory(index);
			}
			finally
			{
				isSettingCategoryInternal = prevInternal;
			}
		}
	}

	public static bool TryMatchPrefix(string text, out SpotlightCategoryKind kind, out string strippedQuery)
	{
		kind = SpotlightCategoryKind.All;
		strippedQuery = string.Empty;
		if (string.IsNullOrEmpty(text)) return false;

		(string Prefix, SpotlightCategoryKind Kind)[] wordPrefixes =
		[
			("clipboard:", SpotlightCategoryKind.Clipboard),
			("folder:", SpotlightCategoryKind.Folders),
			("widget:", SpotlightCategoryKind.Widgets),
			("image:", SpotlightCategoryKind.Images),
			("file:", SpotlightCategoryKind.Files),
			("app:", SpotlightCategoryKind.Apps),
			("img:", SpotlightCategoryKind.Images),
			("dir:", SpotlightCategoryKind.Folders),
			("web:", SpotlightCategoryKind.Web),
			("cb:", SpotlightCategoryKind.Clipboard),
			("sc:", SpotlightCategoryKind.Widgets),
		];

		foreach (var (prefix, catKind) in wordPrefixes)
		{
			if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			{
				kind = catKind;
				strippedQuery = text[prefix.Length..].TrimStart();
				return true;
			}
		}

		char first = text[0];
		SpotlightCategoryKind? symbolKind = first switch
		{
			'>' => SpotlightCategoryKind.Apps,
			'#' => SpotlightCategoryKind.Files,
			'%' => SpotlightCategoryKind.Images,
			'/' => SpotlightCategoryKind.Folders,
			'@' => SpotlightCategoryKind.Widgets,
			'!' => SpotlightCategoryKind.Web,
			'?' => SpotlightCategoryKind.Web,
			'$' => SpotlightCategoryKind.Clipboard,
			_ => null
		};

		if (symbolKind.HasValue)
		{
			kind = symbolKind.Value;
			strippedQuery = text[1..].TrimStart();
			return true;
		}

		return false;
	}

	/// <summary>
	/// The field's placeholder. A locked category says so ("搜索图片…") — the only immediate
	/// feedback a category key can give while the query is still empty.
	/// </summary>
	public string PlaceholderText => ActiveKind == SpotlightCategoryKind.All
		? (!string.IsNullOrWhiteSpace(settings.Get().EffectiveLauncher.SearchPlaceholder)
			? settings.Get().EffectiveLauncher.SearchPlaceholder!
			: Locale.Spotlight_Placeholder)
		: string.Format(Locale.Spotlight_Placeholder_Category, Categories[activeCategory].Label);

	/// <summary>
	/// The line the list shows when it has nothing. A browse with no rows is <b>not</b> a failed
	/// search — "没有匹配的结果" would describe a query the user never typed — so the one category
	/// that cannot enumerate without a query (文件) borrows the launcher's own "输入关键词" hint
	/// instead of inventing a new string. Every other empty state keeps the existing wording.
	/// </summary>
	public string NoResultsText => browseKind == SpotlightCategoryKind.Files
		? Locale.Spotlight_SearchMode_Hint
		: Locale.Spotlight_NoResults;

	/// <summary>
	/// Enter a browse: lock the category, drop any query and list the category's whole content.
	/// <para>
	/// Only the four categories the launcher can enumerate are accepted (应用 / 文件 / 组件 /
	/// 剪贴板) — the orb row's contract. The chip position is moved to the matching chip so the
	/// filter bar and the placeholder agree with the locked category, and the routing is the
	/// ordinary cancellable query path with a browse request (see <see cref="StartQuery"/>).
	/// </para>
	/// </summary>
	public void BeginBrowse(SpotlightCategoryKind kind)
	{
		if (disposed || BrowseKindOf(kind) is null) return;

		browseKind = kind;
		Query = string.Empty;

		var index = categories.FindIndex(category => category.Kind == kind);
		if (index >= 0 && index != activeCategory)
		{
			activeCategory = index;
			OnPropertyChanged("ActiveCategory");
		}

		NotifyBrowseChanged();
		OnPropertyChanged("PlaceholderText");
		StartQuery();
	}

	/// <summary>
	/// Open <paramref name="kind"/> the way a 分类圆钮 asks for it: a real <b>browse</b> when the
	/// category has one (应用 / 文件 / 组件 / 剪贴板 can list themselves with no query), otherwise a
	/// plain <b>filter lock</b> — 图片 / 文件夹 / 网页 have nothing to enumerate without a keyword,
	/// and a circle that silently did nothing would read as a broken button.
	/// </summary>
	public void OpenCategory(SpotlightCategoryKind kind)
	{
		if (BrowseKindOf(kind) != null)
		{
			BeginBrowse(kind);
			return;
		}

		SelectCategory(kind);
	}

	/// <summary>
	/// Lock the filter on <paramref name="kind"/> — the chip click, addressed by category instead of
	/// by position (the 分类圆钮 know which category they open, not where its chip currently sits).
	/// </summary>
	public void SelectCategory(SpotlightCategoryKind kind)
	{
		var index = categories.FindIndex(category => category.Kind == kind);
		if (index >= 0) SetCategory(index);
	}

	/// <summary>
	/// Leave a browse: back to the app grid (全部, empty query, no rows). The query is already empty
	/// by definition — a browse that got typed into is a normal filter and exits through
	/// <see cref="SetCategory"/> / the window's clear path instead.
	/// </summary>
	public void EndBrowse()
	{
		if (browseKind is null) return;

		browseKind = null;
		activeCategory = 0;
		lastGroups = Array.Empty<SpotlightGroup>();
		NotifyBrowseChanged();
		OnPropertyChanged("ActiveCategory");
		OnPropertyChanged("PlaceholderText");
		ApplyResults();
		_ = RefreshRecentsAsync();
	}

	/// <summary>
	/// Drop the browse state without routing. The caller (a fresh summon) is about to re-run the
	/// query itself, and a browse re-route in between would only race that one.
	/// </summary>
	public void ResetBrowse()
	{
		if (browseKind is null) return;
		browseKind = null;
		NotifyBrowseChanged();
	}

	private void NotifyBrowseChanged()
	{
		OnPropertyChanged("BrowseKind");
		OnPropertyChanged("IsBrowsing");
		OnPropertyChanged("IsFiltering");
		OnPropertyChanged("IsEmptyFolder");
		OnPropertyChanged("IsEmptyResult");
		OnPropertyChanged("NoResultsText");
	}

	/// <summary>Which provider can enumerate a category. Null = the category is a filter only.</summary>
	private static SpotlightBrowseKind? BrowseKindOf(SpotlightCategoryKind kind) => kind switch
	{
		SpotlightCategoryKind.Apps => SpotlightBrowseKind.Apps,
		SpotlightCategoryKind.Files => SpotlightBrowseKind.Files,
		SpotlightCategoryKind.Widgets => SpotlightBrowseKind.Widgets,
		SpotlightCategoryKind.Clipboard => SpotlightBrowseKind.Clipboard,
		_ => null,
	};

	/// <summary>
	/// Told by the window which surface the empty query is: the app grid (应用列表式唤出) or a
	/// bare search field (搜索栏式唤出). Only the grid may wear the App Store artwork.
	/// </summary>
	public void SetAppGridVisible(bool visible)
	{
		if (appGridVisible == visible) return;
		appGridVisible = visible;
		UpdateGlyph();
	}

	private void UpdateGlyph()
	{
		// The App Store artwork belongs to the app GRID only. 全部 is the search itself, so it wears
		// the magnifier the moment there is a query — whatever the first group happens to be — and a
		// locked category says what it searches even before anything is typed.
		SpotlightGlyphKind spotlightGlyphKind;
		if (HasCalculation)
		{
			spotlightGlyphKind = SpotlightGlyphKind.Calculator;
		}
		else if (ActiveKind != SpotlightCategoryKind.All)
		{
			spotlightGlyphKind = CategoryGlyph(ActiveKind);
		}
		else if (!IsFiltering)
		{
			// Only the app grid wears the App Store artwork; the 搜索栏式 empty field is a search.
			spotlightGlyphKind = appGridVisible ? SpotlightGlyphKind.Apps : SpotlightGlyphKind.Search;
		}
		else
		{
			spotlightGlyphKind = SpotlightGlyphKind.Search;
		}
		if (spotlightGlyphKind != queryGlyph)
		{
			queryGlyph = spotlightGlyphKind;
			OnPropertyChanged("QueryGlyph");
			OnPropertyChanged("GlyphIsFilled");
		}
	}

	/// <summary>The mark a locked category wears: every chip has its own artwork, so the field
	/// says which surface it is searching before the first keystroke.</summary>
	private static SpotlightGlyphKind CategoryGlyph(SpotlightCategoryKind kind)
		=> SpotlightCategoryVisuals.GlyphFor(kind);

	private void UpdateCalculation()
	{
		string? text = ExpressionCalculator.TryFormat(query);
		string? text2 = ((text == null) ? null : ("= " + text));
		if (!(text2 == calculation))
		{
			calculation = text2;
			calculationValue = text;
			OnPropertyChanged("Calculation");
			OnPropertyChanged("HasCalculation");
			OnPropertyChanged("CalculationValue");
			OnPropertyChanged("IsEmptyResult");
			UpdateGlyph();
		}
	}

	public void RequestOpenSettings()
	{
		OpenSettingsRequested?.Invoke();
	}

	public void SetSelected(SpotlightItem? item)
	{
		if (selected != item)
		{
			selected = item;
			OnPropertyChanged("Selected");
			BindPreview(item);
		}
	}

	public async Task<bool> ActivateAsync(SpotlightItem item, bool reveal = false)
	{
		try
		{
			bool launched = false;
			switch (item.Kind)
			{
			case SpotlightItemKind.App:
			{
				if (item.Entry is not { } entry)
				{
					return false;
				}
				if (reveal)
				{
					LauncherCatalog.RevealInExplorer(entry.ShortcutPath);
					return true;
				}
				LauncherCatalog.Launch(entry);
				RecordLaunch(item);
				launched = true;
				break;
			}
			case SpotlightItemKind.File:
			{
				string? path = item.FilePath;
				if (path == null)
				{
					return false;
				}
				if (reveal)
				{
					LauncherCatalog.RevealInExplorer(path);
					return true;
				}
				LauncherCatalog.OpenPath(path);
				launched = true;
				break;
			}
			case SpotlightItemKind.Clipboard:
			case SpotlightItemKind.Workflow:
			case SpotlightItemKind.Widget:
			case SpotlightItemKind.Web:
			case SpotlightItemKind.WebResult:
			{
				Func<Task<bool>>? run = item.Run;
				if (run == null)
				{
					return false;
				}
				launched = await run().ConfigureAwait(continueOnCapturedContext: true);
				break;
			}
			default:
				return false;
			}

			if (launched && !reveal && IsFiltering)
			{
				recentLaunches.RecordLaunch(item);

				// The query led somewhere, so it belongs in the 单空格 search-history list.
				// Whitespace-only queries (the space views themselves) are not searches.
				var usedQuery = query.Trim();
				if (usedQuery.Length > 0)
				{
					searchHistory.Record(usedQuery);
				}
			}

			return launched;
		}
		catch
		{
			return false;
		}
	}

	public async Task<bool> OpenItem(SpotlightItem item) => await ActivateAsync(item);

	public async Task<bool> LaunchSelected() => selected != null ? await ActivateAsync(selected) : false;

	public void RecordLaunch(SpotlightItem item)
	{
		usage.RecordLaunch(item.Id);
		ApplyUsage(item);
		_ = RefreshRecentsAsync();
		if (IsFiltering)
		{
			recentLaunches.RecordLaunch(item);
			var usedQuery = query.Trim();
			if (usedQuery.Length > 0)
			{
				searchHistory.Record(usedQuery);
			}
		}
	}

	public void Start()
	{
		catalog.Start(Folder);
		Reload();
	}

	public void Reload()
	{
		if (disposed)
		{
			return;
		}
		Dictionary<string, Bitmap?> dictionary = Items.Where((SpotlightItem item) => item.Entry != null).ToDictionary((SpotlightItem item) => item.Id, (SpotlightItem item) => item.Icon, StringComparer.Ordinal);
		bool showNames = settings.Get().EffectiveLauncher.ShowNames;
		List<SpotlightItem> list = new List<SpotlightItem>(catalog.Entries.Count);
		foreach (LauncherEntry entry in catalog.Entries)
		{
			SpotlightItem spotlightItem = new SpotlightItem(entry)
			{
				ShowName = showNames
			};
			if (entry.IsBroken)
			{
				spotlightItem.Subtitle = Locale.Spotlight_Broken;
			}
			ApplyUsage(spotlightItem);
			if (dictionary.TryGetValue(entry.Key, out var value))
			{
				spotlightItem.Icon = value;
			}
			list.Add(spotlightItem);
		}
		Items.Clear();
		foreach (SpotlightItem item in OrderTiles(list, settings.Get().EffectiveLauncher.SortMode))
		{
			Items.Add(item);
		}
		// The catalogue moved under the categories: a shortcut may be gone (its key is dropped)
		// and the filtered grid has to be rebuilt from the new items.
		PruneAppCategoryKeys();
		RefreshAppCategories();
		OnPropertyChanged("IsEmptyFolder");
		_ = RefreshRecentsAsync();
		StartQuery();
		StartIconLoad();
	}

}
