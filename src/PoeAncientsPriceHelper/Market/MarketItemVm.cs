using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PoeAncientsPriceHelper.Market;

public sealed class MarketItemVm : ObservableObject
{
    private static readonly Brush UpBrush = Frozen(0x3D, 0xDC, 0x84);
    private static readonly Brush DownBrush = Frozen(0xFF, 0x5C, 0x6C);
    private static readonly Brush FlatBrush = Frozen(0x8A, 0x93, 0xA6);

    public MarketItemVm(MarketQuote quote, string displayName, string? subName)
    {
        _quote = quote;
        Key = quote.ApiType + "|" + quote.Id;
        DisplayName = displayName;
        SubName = subName;
        SearchText = (displayName + " " + quote.Name + " " + quote.Category).ToLowerInvariant();
    }

    public string Key { get; }
    public string DisplayName { get; }
    public string? SubName { get; }
    public bool HasSubName => !string.IsNullOrEmpty(SubName);
    public string SearchText { get; }

    private MarketQuote _quote;
    public MarketQuote Quote { get => _quote; set { if (SetProperty(ref _quote, value)) OnQuoteChanged(value); } }
    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { SetProperty(ref _icon, value); } }
    private ImageSource? _currencyIcon;
    public ImageSource? CurrencyIcon { get => _currencyIcon; set { SetProperty(ref _currencyIcon, value); } }
    private string _priceText = "—";
    public string PriceText { get => _priceText; set { SetProperty(ref _priceText, value); } }
    private string _currencyCode = "";
    public string CurrencyCode { get => _currencyCode; set { SetProperty(ref _currencyCode, value); } }
    private double _sortValue;
    public double SortValue { get => _sortValue; set { SetProperty(ref _sortValue, value); } }
    private bool _isWatched;
    public bool IsWatched { get => _isWatched; set { SetProperty(ref _isWatched, value); } }
    private bool _hasAlert;
    public bool HasAlert { get => _hasAlert; set { SetProperty(ref _hasAlert, value); } }
    // Movement since the previous live refresh (not the 7-day figure). Drives the row flash.
    private int _tick;
    public int Tick { get => _tick; set { if (SetProperty(ref _tick, value)) OnTickChanged(value); } }              // +1 up, -1 down, 0 unchanged
    private string _tickText = "";
    public string TickText { get => _tickText; set { SetProperty(ref _tickText, value); } }
    private int _flashGeneration;
    public int FlashGeneration { get => _flashGeneration; set { SetProperty(ref _flashGeneration, value); } }   // bumped to retrigger the flash animation

    public string Category => Quote.Category;
    public double? Change => Quote.Change7d;
    public double ChangeSort => Quote.Change7d ?? double.MinValue;
    public double VolumeSort => (double)Quote.VolumeDivine;
    public string ChangeText => Quote.Change7d is { } c ? (c > 0 ? "▲ " : c < 0 ? "▼ " : "") + Math.Abs(c).ToString("0.#") + "%" : "—";
    public Brush ChangeBrush => Quote.Change7d is { } c ? (c > 0.5 ? UpBrush : c < -0.5 ? DownBrush : FlatBrush) : FlatBrush;
    public Brush TickBrush => Tick > 0 ? UpBrush : Tick < 0 ? DownBrush : FlatBrush;
    public string VolumeText => Quote.VolumeDivine <= 0 ? "—" : Format.Compact(Quote.VolumeDivine);
    public IReadOnlyList<double?> Spark => Quote.Sparkline;

    private void OnQuoteChanged(MarketQuote value)
    {
        OnPropertyChanged(nameof(Change));
        OnPropertyChanged(nameof(ChangeSort));
        OnPropertyChanged(nameof(ChangeText));
        OnPropertyChanged(nameof(ChangeBrush));
        OnPropertyChanged(nameof(VolumeSort));
        OnPropertyChanged(nameof(VolumeText));
        OnPropertyChanged(nameof(Spark));
        OnPropertyChanged(nameof(Category));
    }

    private void OnTickChanged(int value) => OnPropertyChanged(nameof(TickBrush));

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}

public static class Format
{
    public static string Price(decimal v)
    {
        if (v == 0) return "0";
        var a = Math.Abs(v);
        return a >= 10000 ? Compact(v)
             : a >= 100 ? v.ToString("#,0")
             : a >= 10 ? v.ToString("0.#")
             : a >= 1 ? v.ToString("0.##")
             : a >= 0.01m ? v.ToString("0.###")
             : v.ToString("0.#####");
    }

    public static string Compact(decimal v)
    {
        var a = Math.Abs(v);
        return a >= 1_000_000 ? (v / 1_000_000m).ToString("0.#") + "M"
             : a >= 1_000 ? (v / 1_000m).ToString("0.#") + "K"
             : a >= 10 ? v.ToString("0")
             : v.ToString("0.#");
    }
}
