using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace PoeAncientsPriceHelper.Market;

public sealed record CategoryChip(string Key, string Label);
public sealed record Option(string Key, string Label)
{
    public override string ToString() => Label;
}

public sealed class MarketViewModel : ObservableObject, IDisposable
{
    public const string AllKey = "*";
    public const string WatchKey = "★";

    private readonly AppConfig _config;
    private readonly MarketService _service;
    private readonly ItemImageCache _images;
    private readonly Watchlist _watchlist = Watchlist.Load();
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _clock;
    private readonly Dictionary<string, MarketItemVm> _byKey = new();
    private readonly Dictionary<string, string> _thaiNames;
    private ImageSource? _divIcon, _exIcon, _chaosIcon;
    private int _historyRequest;

    public ObservableCollection<MarketItemVm> Items { get; } = new();
    public ICollectionView View { get; }
    public ObservableCollection<CategoryChip> Categories { get; } = new();
    public ObservableCollection<MarketItemVm> Gainers { get; } = new();
    public ObservableCollection<MarketItemVm> Losers { get; } = new();
    public ObservableCollection<MarketItemVm> MostTraded { get; } = new();
    public Option[] Currencies { get; }
    public Option[] SortOptions { get; }
    public Option[] Intervals { get; }

    // Raised (UI thread) when a watchlist alert crosses its threshold.
    public event Action<string, string>? AlertRaised;

    private string _search = "";
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) OnSearchChanged(value); } }
    private CategoryChip? _selectedCategory;
    public CategoryChip? SelectedCategory { get => _selectedCategory; set { if (SetProperty(ref _selectedCategory, value)) OnSelectedCategoryChanged(value); } }
    private Option _selectedCurrency;
    public Option SelectedCurrency { get => _selectedCurrency; set { if (SetProperty(ref _selectedCurrency, value)) OnSelectedCurrencyChanged(value); } }
    private Option _selectedSort;
    public Option SelectedSort { get => _selectedSort; set { if (SetProperty(ref _selectedSort, value)) OnSelectedSortChanged(value); } }
    private Option _selectedInterval;
    public Option SelectedInterval { get => _selectedInterval; set { if (SetProperty(ref _selectedInterval, value)) OnSelectedIntervalChanged(value); } }
    private bool _hideNoData = true;
    public bool HideNoData { get => _hideNoData; set { if (SetProperty(ref _hideNoData, value)) OnHideNoDataChanged(value); } }
    private MarketItemVm? _selected;
    public MarketItemVm? Selected { get => _selected; set { if (SetProperty(ref _selected, value)) OnSelectedChanged(value); } }

    private string _divineRateText = "—";
    public string DivineRateText { get => _divineRateText; set { SetProperty(ref _divineRateText, value); } }
    private string _chaosRateText = "—";
    public string ChaosRateText { get => _chaosRateText; set { SetProperty(ref _chaosRateText, value); } }
    private string _itemCountText = "—";
    public string ItemCountText { get => _itemCountText; set { SetProperty(ref _itemCountText, value); } }
    private string _lastUpdateText = "—";
    public string LastUpdateText { get => _lastUpdateText; set { SetProperty(ref _lastUpdateText, value); } }
    private string _countdownText = "";
    public string CountdownText { get => _countdownText; set { SetProperty(ref _countdownText, value); } }
    private double _countdownProgress;
    public double CountdownProgress { get => _countdownProgress; set { SetProperty(ref _countdownProgress, value); } }
    private bool _isRefreshing;
    public bool IsRefreshing { get => _isRefreshing; set { SetProperty(ref _isRefreshing, value); } }
    private string _statusText = "";
    public string StatusText { get => _statusText; set { SetProperty(ref _statusText, value); } }
    private bool _hasError;
    public bool HasError { get => _hasError; set { SetProperty(ref _hasError, value); } }
    private int _visibleCount;
    public int VisibleCount { get => _visibleCount; set { SetProperty(ref _visibleCount, value); } }
    private int _movedCount;
    public int MovedCount { get => _movedCount; set { SetProperty(ref _movedCount, value); } }

    private ImageSource? _divineIcon;
    public ImageSource? DivineIcon { get => _divineIcon; set { SetProperty(ref _divineIcon, value); } }
    private ImageSource? _exaltedIcon;
    public ImageSource? ExaltedIcon { get => _exaltedIcon; set { SetProperty(ref _exaltedIcon, value); } }
    private ImageSource? _chaosIconPublic;
    public ImageSource? ChaosIconPublic { get => _chaosIconPublic; set { SetProperty(ref _chaosIconPublic, value); } }

    // Detail pane
    private ISeries[] _historySeries = [];
    public ISeries[] HistorySeries { get => _historySeries; set { SetProperty(ref _historySeries, value); } }
    private Axis[] _historyX = [new Axis()];
    public Axis[] HistoryX { get => _historyX; set { SetProperty(ref _historyX, value); } }
    private Axis[] _historyY = [new Axis()];
    public Axis[] HistoryY { get => _historyY; set { SetProperty(ref _historyY, value); } }
    private bool _historyLoading;
    public bool HistoryLoading { get => _historyLoading; set { SetProperty(ref _historyLoading, value); } }
    private string _historyNote = "";
    public string HistoryNote { get => _historyNote; set { SetProperty(ref _historyNote, value); } }
    private string _detailPrice = "";
    public string DetailPrice { get => _detailPrice; set { SetProperty(ref _detailPrice, value); } }
    private string _detailAlt1 = "";
    public string DetailAlt1 { get => _detailAlt1; set { SetProperty(ref _detailAlt1, value); } }
    private string _detailAlt2 = "";
    public string DetailAlt2 { get => _detailAlt2; set { SetProperty(ref _detailAlt2, value); } }
    private ImageSource? _detailCurrencyIcon;
    public ImageSource? DetailCurrencyIcon { get => _detailCurrencyIcon; set { SetProperty(ref _detailCurrencyIcon, value); } }
    private string _alertAbove = "";
    public string AlertAbove { get => _alertAbove; set { SetProperty(ref _alertAbove, value); } }
    private string _alertBelow = "";
    public string AlertBelow { get => _alertBelow; set { SetProperty(ref _alertBelow, value); } }
    private string _alertUnit = "";
    public string AlertUnit { get => _alertUnit; set { SetProperty(ref _alertUnit, value); } }
    private string _historyHigh = "—";
    public string HistoryHigh { get => _historyHigh; set { SetProperty(ref _historyHigh, value); } }
    private string _historyLow = "—";
    public string HistoryLow { get => _historyLow; set { SetProperty(ref _historyLow, value); } }
    private string _historyAvgVol = "—";
    public string HistoryAvgVol { get => _historyAvgVol; set { SetProperty(ref _historyAvgVol, value); } }

    public CommunityToolkit.Mvvm.Input.IAsyncRelayCommand RefreshCommand => field ??= new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(Refresh);
    public CommunityToolkit.Mvvm.Input.IRelayCommand SelectCategoryCommand => field ??= new CommunityToolkit.Mvvm.Input.RelayCommand<CategoryChip>(p => SelectCategory(p!));
    public CommunityToolkit.Mvvm.Input.IRelayCommand ToggleWatchCommand => field ??= new CommunityToolkit.Mvvm.Input.RelayCommand<MarketItemVm?>(p => ToggleWatch(p!));
    public CommunityToolkit.Mvvm.Input.IRelayCommand SaveAlertCommand => field ??= new CommunityToolkit.Mvvm.Input.RelayCommand(SaveAlert);
    public CommunityToolkit.Mvvm.Input.IRelayCommand ClearAlertCommand => field ??= new CommunityToolkit.Mvvm.Input.RelayCommand(ClearAlert);
    public CommunityToolkit.Mvvm.Input.IRelayCommand OpenOnNinjaCommand => field ??= new CommunityToolkit.Mvvm.Input.RelayCommand(OpenOnNinja);
    public CommunityToolkit.Mvvm.Input.IRelayCommand ClearSelectionCommand => field ??= new CommunityToolkit.Mvvm.Input.RelayCommand(ClearSelection);

    public bool HasSelection => Selected is not null;

    internal MarketViewModel(AppConfig config, MarketService service, ItemImageCache images, Dispatcher ui)
    {
        _config = config;
        _service = service;
        _images = images;
        _ui = ui;
        _thaiNames = LoadThaiNames();

        Currencies =
        [
            new("Auto", UiText.Get("MkCurAuto")),
            new("Divine", "Divine Orb"),
            new("Exalted", "Exalted Orb"),
            new("Chaos", "Chaos Orb"),
        ];
        SortOptions =
        [
            new("value", UiText.Get("MkSortValue")),
            new("gain", UiText.Get("MkSortGain")),
            new("loss", UiText.Get("MkSortLoss")),
            new("volume", UiText.Get("MkSortVolume")),
            new("name", UiText.Get("MkSortName")),
        ];
        Intervals = new[] { 1, 2, 5, 10, 30 }.Select(m => new Option(m.ToString(), UiText.Format("MkEveryMin", m))).ToArray();

        _selectedCurrency = Currencies.FirstOrDefault(c => c.Key == config.MarketCurrency) ?? Currencies[0];
        _selectedSort = SortOptions[0];
        _selectedInterval = Intervals.FirstOrDefault(i => i.Key == config.MarketRefreshMinutes.ToString()) ?? Intervals[1];

        Categories.Add(new CategoryChip(AllKey, UiText.Get("MkAll")));
        Categories.Add(new CategoryChip(WatchKey, "★ " + UiText.Get("MkWatchlist")));
        foreach (var (_, label) in MarketService.Categories) Categories.Add(new CategoryChip(label, label));
        _selectedCategory = Categories[0];

        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = Filter;
        ApplySort();

        _service.Updated += snap => _ui.BeginInvoke(() => Apply(snap));
        _service.Failed += msg => _ui.BeginInvoke(() =>
        {
            HasError = true;
            StatusText = UiText.Format("MkFetchFailed", msg);
        });
        _service.RefreshStarted += () => _ui.BeginInvoke(() => IsRefreshing = true);

        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => UpdateCountdown();
        _clock.Start();
    }

    public void Start(string league)
    {
        Items.Clear();
        _byKey.Clear();
        Selected = null;
        StatusText = UiText.Get("MkLoading");
        _service.Start(league, TimeSpan.FromMinutes(int.Parse(SelectedInterval.Key)));
    }

    private Task Refresh() => _service.RefreshAsync();

    private void SelectCategory(CategoryChip chip) => SelectedCategory = chip;

    private void ToggleWatch(MarketItemVm? item)
    {
        item ??= Selected;
        if (item is null) return;
        if (item.IsWatched) _watchlist.Remove(item.Key);
        else _watchlist.Add(item.Key, item.Quote.Name);
        item.IsWatched = !item.IsWatched;
        item.HasAlert = false;
        if (ReferenceEquals(item, Selected)) LoadAlertFields();
        if (SelectedCategory?.Key == WatchKey) View.Refresh();
    }

    private void SaveAlert()
    {
        if (Selected is not { } item) return;
        var e = _watchlist.Add(item.Key, item.Quote.Name);
        item.IsWatched = true;
        e.AlertAboveDivine = ParseThreshold(AlertAbove, item.Quote);
        e.AlertBelowDivine = ParseThreshold(AlertBelow, item.Quote);
        e.LastFired = 0;
        _watchlist.Save();
        item.HasAlert = e.AlertAboveDivine is not null || e.AlertBelowDivine is not null;
        StatusText = UiText.Format("MkAlertSaved", item.DisplayName);
        if (_service.Current is { } snap) FireAlerts(_watchlist.Evaluate(snap));
    }

    private void ClearAlert()
    {
        AlertAbove = AlertBelow = "";
        if (Selected is { } item && _watchlist.Get(item.Key) is { } e)
        {
            e.AlertAboveDivine = e.AlertBelowDivine = null;
            e.LastFired = 0;
            _watchlist.Save();
            item.HasAlert = false;
        }
    }

    private void OpenOnNinja()
    {
        if (Selected is not { } item) return;
        var slug = _service.Current?.League.Replace(" ", "").ToLowerInvariant() ?? "";
        var type = item.Quote.ApiType switch
        {
            "Ritual" => "omens",
            var t when MarketService.IsUniqueType(t) => "unique-" + t[6..].ToLowerInvariant().Replace("sanctumrelics", "relics"),
            var t => t.ToLowerInvariant(),
        };
        var url = $"https://poe.ninja/poe2/economy/{slug}/{type}/{item.Quote.DetailsId}";
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Console.Error.WriteLine($"[Market] open: {ex.Message}"); }
    }

    private void ClearSelection() => Selected = null;

    private decimal? ParseThreshold(string text, MarketQuote q)
    {
        if (!decimal.TryParse(text.Trim(), System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out var v) || v <= 0) return null;
        var (_, perDivine) = CurrencyFor(q);
        return perDivine > 0 ? v / perDivine : null;
    }

    // --- snapshot application -------------------------------------------------------------------

    private void Apply(MarketSnapshot snap)
    {
        IsRefreshing = false;
        HasError = false;
        var previous = _service.Previous;
        var prevByKey = previous?.Quotes.ToDictionary(q => q.ApiType + "|" + q.Id);

        int moved = 0;
        var live = new HashSet<string>();
        foreach (var q in snap.Quotes)
        {
            if (q.IsVariant) continue;
            var key = q.ApiType + "|" + q.Id;
            live.Add(key);
            if (!_byKey.TryGetValue(key, out var vm))
            {
                string display = q.Name; string? sub = null;
                if (App.ThaiUi && _thaiNames.TryGetValue(q.Name, out var th)) { display = th; sub = q.Name; }
                vm = new MarketItemVm(q, display, sub);
                vm.IsWatched = _watchlist.Contains(key);
                vm.HasAlert = _watchlist.Get(key) is { } we && (we.AlertAboveDivine is not null || we.AlertBelowDivine is not null);
                _byKey[key] = vm;
                Items.Add(vm);
                _ = LoadIconAsync(vm);
            }
            else vm.Quote = q;

            vm.Tick = 0; vm.TickText = "";
            if (prevByKey is not null && prevByKey.TryGetValue(key, out var old) && old.Divine > 0 && q.Divine > 0 && old.Divine != q.Divine)
            {
                var pct = (double)((q.Divine - old.Divine) / old.Divine * 100m);
                if (Math.Abs(pct) >= 0.05)
                {
                    vm.Tick = Math.Sign(pct);
                    vm.TickText = (pct > 0 ? "+" : "") + pct.ToString("0.0") + "%";
                    vm.FlashGeneration++;
                    moved++;
                }
            }
        }
        foreach (var gone in _byKey.Keys.Where(k => !live.Contains(k)).ToList())
        {
            Items.Remove(_byKey[gone]);
            _byKey.Remove(gone);
        }

        // Currency icons come from the same feed.
        string? Img(string id) => snap.Quotes.FirstOrDefault(q => q.ApiType == "Currency" && q.Id == id)?.ImageUrl;
        _ = LoadCurrencyIconsAsync(Img("divine"), Img("exalted"), Img("chaos"));

        MovedCount = moved;
        DivineRateText = snap.ExaltedPerDivine > 0 ? Format.Price(snap.ExaltedPerDivine) : "—";
        ChaosRateText = snap.ChaosPerDivine > 0 ? Format.Price(snap.ChaosPerDivine) : "—";
        ItemCountText = snap.Quotes.Count(q => q.HasMarketData).ToString("#,0");
        LastUpdateText = snap.FetchedAt.ToString("HH:mm:ss");
        StatusText = previous is null ? UiText.Format("MkLoaded", snap.Quotes.Count)
                   : moved > 0 ? UiText.Format("MkMoved", moved) : UiText.Get("MkNoChange");

        RepriceAll();
        RebuildMovers();
        View.Refresh();
        UpdateVisibleCount();
        if (Selected is not null) UpdateDetailPrice();
        FireAlerts(_watchlist.Evaluate(snap));
    }

    private void FireAlerts(List<(WatchEntry Entry, MarketQuote Quote, bool Above)> fired)
    {
        if (!_config.MarketAlertsEnabled) return;
        foreach (var (e, q, above) in fired)
        {
            var (code, per) = CurrencyFor(q);
            var name = _byKey.TryGetValue(e.Key, out var vm) ? vm.DisplayName : q.Name;
            var price = Format.Price(q.Divine * per) + " " + code;
            AlertRaised?.Invoke(UiText.Get(above ? "MkAlertUp" : "MkAlertDown"), $"{name} → {price}");
        }
    }

    private async Task LoadIconAsync(MarketItemVm vm) => vm.Icon = await _images.GetAsync(vm.Quote.ImageUrl);

    private async Task LoadCurrencyIconsAsync(string? div, string? ex, string? chaos)
    {
        _divIcon ??= await _images.GetAsync(div);
        _exIcon ??= await _images.GetAsync(ex);
        _chaosIcon ??= await _images.GetAsync(chaos);
        DivineIcon = _divIcon; ExaltedIcon = _exIcon; ChaosIconPublic = _chaosIcon;
        RepriceAll();
        if (Selected is not null) UpdateDetailPrice();
    }

    // Returns the currency code and the multiplier from Divine for a quote under the current setting.
    private (string Code, decimal PerDivine) CurrencyFor(MarketQuote q)
    {
        var snap = _service.Current;
        decimal exPer = snap?.ExaltedPerDivine ?? 0, chPer = snap?.ChaosPerDivine ?? 0;
        return SelectedCurrency.Key switch
        {
            "Divine" => ("div", 1m),
            "Exalted" => ("ex", exPer),
            "Chaos" => ("c", chPer),
            _ => q.Divine >= 1 || exPer == 0 ? ("div", 1m) : ("ex", exPer),
        };
    }

    private ImageSource? IconFor(string code) => code switch { "div" => _divIcon, "ex" => _exIcon, _ => _chaosIcon };

    private void RepriceAll()
    {
        foreach (var vm in Items)
        {
            var q = vm.Quote;
            vm.SortValue = (double)q.Divine;
            if (!q.HasMarketData) { vm.PriceText = UiText.Get("MkNoData"); vm.CurrencyCode = ""; vm.CurrencyIcon = null; continue; }
            var (code, per) = CurrencyFor(q);
            vm.PriceText = Format.Price(q.Divine * per);
            vm.CurrencyCode = code;
            vm.CurrencyIcon = IconFor(code);
        }
    }

    private void RebuildMovers()
    {
        var liquid = Items.Where(i => i.Quote.HasMarketData && i.Change is not null && i.Quote.VolumeDivine >= 1m).ToList();
        Replace(Gainers, liquid.OrderByDescending(i => i.Change).Take(6));
        Replace(Losers, liquid.OrderBy(i => i.Change).Take(6));
        Replace(MostTraded, Items.Where(i => i.Quote.HasMarketData).OrderByDescending(i => i.Quote.VolumeDivine).Take(6));
    }

    private static void Replace(ObservableCollection<MarketItemVm> target, IEnumerable<MarketItemVm> src)
    {
        target.Clear();
        foreach (var i in src) target.Add(i);
    }

    // --- filtering / sorting --------------------------------------------------------------------

    private bool Filter(object o)
    {
        if (o is not MarketItemVm vm) return false;
        if (HideNoData && !vm.Quote.HasMarketData) return false;
        var cat = SelectedCategory?.Key ?? AllKey;
        if (cat == WatchKey ? !vm.IsWatched : cat != AllKey && vm.Category != cat) return false;
        var s = Search.Trim().ToLowerInvariant();
        return s.Length == 0 || s.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(vm.SearchText.Contains);
    }

    private void ApplySort()
    {
        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            switch (SelectedSort.Key)
            {
                case "gain": View.SortDescriptions.Add(new(nameof(MarketItemVm.ChangeSort), ListSortDirection.Descending)); break;
                case "loss": View.SortDescriptions.Add(new(nameof(MarketItemVm.ChangeSort), ListSortDirection.Ascending)); break;
                case "volume": View.SortDescriptions.Add(new(nameof(MarketItemVm.VolumeSort), ListSortDirection.Descending)); break;
                case "name": View.SortDescriptions.Add(new(nameof(MarketItemVm.DisplayName), ListSortDirection.Ascending)); break;
                default: View.SortDescriptions.Add(new(nameof(MarketItemVm.SortValue), ListSortDirection.Descending)); break;
            }
        }
    }

    private void UpdateVisibleCount() => VisibleCount = View.Cast<object>().Count();

    private void OnSearchChanged(string value) { View.Refresh(); UpdateVisibleCount(); }
    private void OnHideNoDataChanged(bool value) { View.Refresh(); UpdateVisibleCount(); }
    private void OnSelectedCategoryChanged(CategoryChip? value) { View.Refresh(); UpdateVisibleCount(); }
    private void OnSelectedSortChanged(Option value) => ApplySort();

    private void OnSelectedCurrencyChanged(Option value)
    {
        _config.MarketCurrency = value.Key;
        ConfigStore.Save(_config);
        RepriceAll();
        if (Selected is not null) { UpdateDetailPrice(); LoadAlertFields(); _ = LoadHistoryAsync(Selected); }
    }

    private void OnSelectedIntervalChanged(Option value)
    {
        var m = int.Parse(value.Key);
        _config.MarketRefreshMinutes = m;
        ConfigStore.Save(_config);
        _service.SetInterval(TimeSpan.FromMinutes(m));
    }

    private void OnSelectedChanged(MarketItemVm? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        if (value is null) return;
        UpdateDetailPrice();
        LoadAlertFields();
        _ = LoadHistoryAsync(value);
    }

    private void UpdateCountdown()
    {
        if (_service.IsRefreshing) { CountdownText = UiText.Get("MkRefreshing"); CountdownProgress = 1; return; }
        if (_service.NextRefreshAt is not { } next) { CountdownText = ""; return; }
        var left = next - DateTime.Now;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        CountdownText = UiText.Format("MkNextIn", left.ToString(@"m\:ss"));
        CountdownProgress = 1 - left.TotalSeconds / Math.Max(1, _service.Interval.TotalSeconds);
    }

    // --- detail pane ----------------------------------------------------------------------------

    private void UpdateDetailPrice()
    {
        if (Selected is not { } vm) return;
        var q = vm.Quote;
        if (!q.HasMarketData) { DetailPrice = UiText.Get("MkNoData"); DetailAlt1 = DetailAlt2 = ""; DetailCurrencyIcon = null; return; }
        var (code, per) = CurrencyFor(q);
        DetailPrice = Format.Price(q.Divine * per);
        DetailCurrencyIcon = IconFor(code);
        var alts = new[] { ("div", q.Divine), ("ex", q.Exalted), ("c", q.Chaos) }.Where(a => a.Item1 != code && a.Item2 > 0)
            .Select(a => $"≈ {Format.Price(a.Item2)} {a.Item1}").ToArray();
        DetailAlt1 = alts.ElementAtOrDefault(0) ?? "";
        DetailAlt2 = alts.ElementAtOrDefault(1) ?? "";
    }

    private void LoadAlertFields()
    {
        if (Selected is not { } vm) return;
        var (code, per) = CurrencyFor(vm.Quote);
        AlertUnit = code;
        var e = _watchlist.Get(vm.Key);
        AlertAbove = e?.AlertAboveDivine is { } hi ? Format.Price(hi * per).Replace(",", "") : "";
        AlertBelow = e?.AlertBelowDivine is { } lo ? Format.Price(lo * per).Replace(",", "") : "";
    }

    private static readonly SKColor Accent = new(0x7C, 0x9C, 0xFF);
    private static readonly SKColor Grid = new(0xFF, 0xFF, 0xFF, 0x14);
    private static readonly SKColor AxisText = new(0x9A, 0xA3, 0xB5);

    private async Task LoadHistoryAsync(MarketItemVm vm)
    {
        int req = ++_historyRequest;
        HistoryLoading = true;
        HistoryNote = "";
        try
        {
            var (code, _) = CurrencyFor(vm.Quote);
            var pairId = code switch { "div" => "divine", "ex" => "exalted", _ => "chaos" };
            var (pair, points) = await _service.FetchHistoryAsync(vm.Quote, pairId);
            if (req != _historyRequest) return;
            if (points.Count < 2)
            {
                HistorySeries = [];
                HistoryNote = UiText.Get("MkNoHistory");
                HistoryHigh = HistoryLow = HistoryAvgVol = "—";
                return;
            }
            var unit = pair switch { "divine" => "div", "exalted" => "ex", _ => "c" };
            HistoryHigh = Format.Price((decimal)points.Max(p => p.Rate)) + " " + unit;
            HistoryLow = Format.Price((decimal)points.Min(p => p.Rate)) + " " + unit;
            HistoryAvgVol = Format.Compact((decimal)points.Average(p => p.Volume));

            HistorySeries =
            [
                new ColumnSeries<DateTimePoint>
                {
                    Name = UiText.Get("MkVolume"),
                    Values = points.Select(p => new DateTimePoint(p.Time, p.Volume)).ToArray(),
                    Fill = new SolidColorPaint(new SKColor(0x7C, 0x9C, 0xFF, 0x30)),
                    Stroke = null,
                    MaxBarWidth = 14,
                    ScalesYAt = 1,
                    YToolTipLabelFormatter = cp => $"{UiText.Get("MkVolume")}: {Format.Compact((decimal)(cp.Model?.Value ?? 0))}",
                },
                new LineSeries<DateTimePoint>
                {
                    Name = unit,
                    Values = points.Select(p => new DateTimePoint(p.Time, p.Rate)).ToArray(),
                    Stroke = new SolidColorPaint(Accent) { StrokeThickness = 2.5f },
                    Fill = new LinearGradientPaint(
                        [new SKColor(0x7C, 0x9C, 0xFF, 0x70), new SKColor(0x7C, 0x9C, 0xFF, 0x00)],
                        new SKPoint(0.5f, 0), new SKPoint(0.5f, 1)),
                    GeometrySize = 7,
                    GeometryStroke = new SolidColorPaint(Accent) { StrokeThickness = 2 },
                    GeometryFill = new SolidColorPaint(new SKColor(0x14, 0x17, 0x22)),
                    LineSmoothness = 0.6,
                    YToolTipLabelFormatter = cp => $"{Format.Price((decimal)(cp.Model?.Value ?? 0))} {unit}",
                },
            ];
            HistoryX =
            [
                new DateTimeAxis(TimeSpan.FromDays(1), d => d.ToString("d MMM"))
                {
                    LabelsPaint = new SolidColorPaint(AxisText),
                    TextSize = 11,
                    SeparatorsPaint = null,
                }
            ];
            HistoryY =
            [
                new Axis
                {
                    LabelsPaint = new SolidColorPaint(AxisText),
                    TextSize = 11,
                    SeparatorsPaint = new SolidColorPaint(Grid) { StrokeThickness = 1 },
                    Labeler = v => Format.Price((decimal)v),
                },
                new Axis
                {
                    IsVisible = false,
                    Position = LiveChartsCore.Measure.AxisPosition.End,
                    MinLimit = 0,
                    MaxLimit = points.Max(p => p.Volume) * 3.2,   // keep volume bars in the bottom third
                },
            ];
        }
        catch (Exception ex)
        {
            if (req != _historyRequest) return;
            HistorySeries = [];
            HistoryNote = UiText.Format("MkHistoryFailed", ex.Message);
        }
        finally
        {
            if (req == _historyRequest) HistoryLoading = false;
        }
    }

    private static Dictionary<string, string> LoadThaiNames()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "locales", "th.json");
            if (!File.Exists(path)) return [];
            var entries = JObject.Parse(File.ReadAllText(path))["entries"] as JObject;
            return entries?.Properties().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.OrdinalIgnoreCase) ?? [];
        }
        catch { return []; }
    }

    public void Dispose() => _clock.Stop();
}
