using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PoeAncientsPriceHelper.Market;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace PoeAncientsPriceHelper.Crafting;

// The Expedition page: pick a goal (Grand Expedition / tablets in maps / Olroth) and get the steps,
// the waystone + tablet + atlas setup (from the matching craft plan, so F9 judges items the same
// way), the Remnant slot rules, a rune "never take" list, live Expedition prices and the rumour table.
public partial class ExpeditionView : System.Windows.Controls.UserControl
{
    private AppConfig? _config;
    private CraftService? _craft;
    private ExpeditionData _data = new();
    private Func<MarketSnapshot?> _snapshot = () => null;
    private List<RuneItem> _runes = [];
    private bool _init;

    public ExpeditionView() => InitializeComponent();

    private static bool Thai => App.ThaiUi;

    internal void Init(AppConfig config, CraftService craft, ExpeditionData data, Func<MarketSnapshot?> snapshot)
    {
        _config = config;
        _craft = craft;
        _data = data;
        _snapshot = snapshot;
        _init = true;

        IntroText.Text = UiText.Format("ExpIntro",
            HotkeyBinding.Display(HotkeyBinding.ParseChord(config.CraftHotkey, HotkeyBinding.DefaultCraft)));

        var goals = data.Goals.Select(g => new GoalItem(g, $"{g.Icon} {(Thai && g.NameTh.Length > 0 ? g.NameTh : g.Name)}")).ToList();
        GoalList.ItemsSource = goals;
        GoalList.SelectedItem = goals.FirstOrDefault(g => g.Goal.Id == data.Goal(config.ExpeditionGoal).Id) ?? goals.FirstOrDefault();

        SlotList.ItemsSource = data.RemnantSlots.Select(r => new SlotItem(
            UiText.Format("ExpSlots", r.Slots), Thai && r.Th.Length > 0 ? r.Th : r.Text, SlotBrush(r.Verdict))).ToList();
        RemnantNoteList.ItemsSource = Thai && data.RemnantNotesTh.Length > 0 ? data.RemnantNotesTh : data.RemnantNotes;

        _runes = data.Runes
            .OrderBy(r => r.Tier switch { "danger" => 0, "good" => 1, _ => 2 })
            .Select(r => new RuneItem(r, config.ExpeditionAvoidRunes.Contains(r.Id), OnRuneChanged))
            .ToList();
        RuneList.ItemsSource = _runes;
        UpdateAvoidSummary();

        ShowRumours();
        RefreshPrices();
        DataVersion.Text = UiText.Format("ExpDataVersion", data.GameVersion, data.Updated);
        _init = false;
    }

    // Called when the page is shown, so prices follow the market feed without a timer of our own.
    internal void OnShown() => RefreshPrices();

    // ---- goal -----------------------------------------------------------------------------------
    private void GoalList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_config is null || _craft is null || GoalList.SelectedItem is not GoalItem g) return;
        var plan = _craft.Data.Strategy(g.Goal.Strategy);
        if (!_init && (_config.ExpeditionGoal != g.Goal.Id || _config.CraftStrategy != plan.Id))
        {
            // The goal also picks the craft plan, so F9 on a waystone / tablet judges it for this goal.
            _config.ExpeditionGoal = g.Goal.Id;
            _config.CraftStrategy = plan.Id;
            ConfigStore.Save(_config);
        }
        ShowGoal(g.Goal, plan);
    }

    private void ShowGoal(ExpeditionGoal goal, StrategyDef plan)
    {
        var data = _craft!.Data;
        GoalTitle.Text = $"{goal.Icon} {(Thai && goal.NameTh.Length > 0 ? goal.NameTh : goal.Name)}";
        var current = data.Strategy(_config!.CraftStrategy);
        PlanLink.Text = current.Id == plan.Id
            ? UiText.Format("ExpPlanLinked", CraftService.PlanName(plan, Thai))
            : UiText.Format("ExpPlanOther", CraftService.PlanName(current, Thai), CraftService.PlanName(plan, Thai));

        var steps = Thai && goal.StepsTh.Length > 0 ? goal.StepsTh : goal.Steps;
        StepList.ItemsSource = steps.Select((s, i) => new StepItem(i + 1, s)).ToList();

        WaystoneText.Text = Thai && plan.SummaryTh.Length > 0 ? plan.SummaryTh : plan.Summary;
        AvoidList.ItemsSource = plan.AvoidMods
            .Select(id => data.ById(id))
            .Where(m => m is not null && m.Item == "waystone")
            .Select(m => UiText.Format("ExpAvoidMod", Thai && m!.Th.Length > 0 ? $"{m.Text} — {m.Th}" : m!.Text))
            .ToList();

        TabletList.ItemsSource = plan.Tablets;
        TabletModList.ItemsSource = plan.TabletMods
            .Select(id => data.ById(id))
            .Where(m => m is not null)
            .Select(m => new TabletModItem(
                m!.Note.Length > 0 ? m.Note.Split('—')[0].Trim() : m.Id,
                Thai && m.Th.Length > 0 ? m.Th : m.Text,
                RangeText(m)))
            .ToList();
        AtlasList.ItemsSource = plan.Atlas;
    }

    internal static string RangeText(ModDef m)
    {
        if (m.Range is not [var min, var max]) return "";
        string unit = m.Text.Contains("#%", StringComparison.Ordinal) ? "%" : "";
        return min == max ? $"{min:0.#}{unit}" : $"{min:0.#}–{max:0.#}{unit}";
    }

    // ---- runes ----------------------------------------------------------------------------------
    private void OnRuneChanged()
    {
        if (_init || _config is null) return;
        _config.ExpeditionAvoidRunes = _runes.Where(r => r.Avoid).Select(r => r.Def.Id).ToList();
        ConfigStore.Save(_config);
        UpdateAvoidSummary();
    }

    private void UpdateAvoidSummary()
    {
        var names = _runes.Where(r => r.Avoid).Select(r => r.Def.Name).ToList();
        AvoidSummary.Text = names.Count == 0
            ? UiText.Get("ExpAvoidNone")
            : UiText.Format("ExpAvoidList", string.Join(", ", names));
    }

    private void RunesSuggested_Click(object sender, RoutedEventArgs e) =>
        SetRunes(r => r.Def.Suggest || r.Avoid);

    private void RunesClear_Click(object sender, RoutedEventArgs e) => SetRunes(_ => false);

    private void SetRunes(Func<RuneItem, bool> avoid)
    {
        _init = true;
        foreach (var r in _runes) r.Avoid = avoid(r);
        _init = false;
        OnRuneChanged();
    }

    // ---- prices ---------------------------------------------------------------------------------
    private void PricesRefresh_Click(object sender, RoutedEventArgs e) => RefreshPrices();

    private void RefreshPrices()
    {
        var snap = _snapshot();
        var board = _data.PriceBoard(snap);
        if (snap is null || board.Count == 0)
        {
            PricesStatus.Text = UiText.Get("ExpPricesLoading");
            PriceList.ItemsSource = null;
            return;
        }
        PricesStatus.Text = UiText.Format("ExpPricesStatus", snap.League, snap.FetchedAt.ToLocalTime().ToString("HH:mm"));
        PriceList.ItemsSource = board.Select(b => new PriceItem(
            b.Quote.Name,
            FormatPrice(b.Quote),
            b.Quote.Divine >= 1 ? Res("Ds.Gold") : Res("Ds.Text"),
            b.Quote.Change7d is { } c ? $"{(c >= 0 ? "▲" : "▼")} {Math.Abs(c):0.#}%" : "",
            b.Quote.Change7d is >= 0 ? Res("Ds.Up") : Res("Ds.Down"),
            b.Info is null ? "" : Thai && b.Info.Th.Length > 0 ? b.Info.Th : b.Info.Text)).ToList();
    }

    internal static string FormatPrice(MarketQuote q) =>
        q.Divine >= 1 ? $"{q.Divine:0.##} div"
        : q.Exalted >= 1 ? $"{q.Exalted:0.#} ex"
        : $"{q.Exalted:0.##} ex";

    // ---- rumours --------------------------------------------------------------------------------
    private void ShowRumours()
    {
        RumourRepository repo;
        try { repo = RumourRepository.Load(); }
        catch { RumourList.ItemsSource = null; return; }
        RumourList.ItemsSource = repo.Entries
            .OrderBy(r => RatingRank(r.Rating)).ThenBy(r => r.Rumor)
            .Select(r =>
            {
                var note = _data.RumourNote(r.Rumor, Thai);
                var extra = r.Note.Length > 0 ? r.Note : "";
                var text = string.Join(" · ", new[] { r.Mods, note, extra }.Where(s => s.Length > 0));
                return new RumourItem(r.Rating, r.Rumor, $"{r.MapType}{(r.Kind.Length > 0 ? $" ({r.Kind})" : "")}", text, RatingBrush(r.Rating));
            }).ToList();
    }

    internal static int RatingRank(string rating) => rating.Trim().Split(' ')[0].ToUpperInvariant() switch
    {
        "S+" => 0, "S" => 1, "A+" => 2, "A" => 3, "B+" => 4, "B" => 5, "C" => 6, "D" => 7, "F" => 8, _ => 9,
    };

    private Brush RatingBrush(string rating) => RatingRank(rating) switch
    {
        <= 1 => Res("Ds.Gold"),
        <= 3 => Res("Ds.Up"),
        <= 5 => Res("Ds.Accent"),
        6 => Res("Ds.TextDim"),
        _ => Res("Ds.Down"),
    };

    private Brush SlotBrush(string verdict) => verdict switch
    {
        "great" => Res("Ds.Gold"),
        "good" => Res("Ds.Up"),
        "ok" => Res("Ds.Accent"),
        _ => Res("Ds.Down"),
    };

    private Brush Res(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    // ---- row view models ------------------------------------------------------------------------
    private sealed record GoalItem(ExpeditionGoal Goal, string Label);
    private sealed record StepItem(int Number, string Text);
    private sealed record TabletModItem(string Name, string Detail, string Range);
    private sealed record SlotItem(string Title, string Text, Brush Brush);
    private sealed record PriceItem(string Name, string Price, Brush PriceBrush, string Change, Brush ChangeBrush, string Note);
    private sealed record RumourItem(string Rating, string Rumour, string Map, string Note, Brush Brush);

    private sealed class RuneItem : INotifyPropertyChanged
    {
        private readonly Action _changed;
        private bool _avoid;

        public RuneItem(RuneDef def, bool avoid, Action changed)
        {
            Def = def;
            _avoid = avoid;
            _changed = changed;
        }

        public RuneDef Def { get; }
        public string Name => Def.Name;
        public string Text
        {
            get
            {
                var t = Thai && Def.Th.Length > 0 ? Def.Th : Def.Text;
                return Def.Kills.Length > 0 ? $"{t} ({UiText.Format("ExpRuneKills", Def.Kills)})" : t;
            }
        }
        public string Marker => Def.Tier switch { "good" => "★", "danger" => "⚠", _ => "·" };
        public string AvoidLabel => UiText.Get("ExpRuneAvoid");
        public Brush Brush => Def.Tier switch
        {
            "good" => Find("Ds.Up"),
            "danger" => Find("Ds.Down"),
            _ => Find("Ds.TextDim"),
        };
        public Brush Edge => _avoid ? Find("Ds.Down") : Find("Ds.StrokeSoft");

        public bool Avoid
        {
            get => _avoid;
            set
            {
                if (_avoid == value) return;
                _avoid = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Avoid)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Edge)));
                _changed();
            }
        }

        private static Brush Find(string key) =>
            System.Windows.Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
