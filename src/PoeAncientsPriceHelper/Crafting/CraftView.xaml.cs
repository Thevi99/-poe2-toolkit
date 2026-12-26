using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Clipboard = System.Windows.Clipboard;
using Color = System.Drawing.Color;

namespace PoeAncientsPriceHelper.Crafting;

public partial class CraftView : System.Windows.Controls.UserControl
{
    private AppConfig? _config;
    private CraftService? _craft;
    private List<BlockItem> _blockItems = [];
    private bool _init;

    public CraftView() => InitializeComponent();

    private static bool Thai => App.ThaiUi;

    internal void Init(AppConfig config, CraftService craft)
    {
        _config = config;
        _craft = craft;
        _init = true;
        var hotkey = HotkeyBinding.Display(HotkeyBinding.ParseChord(config.CraftHotkey, HotkeyBinding.DefaultCraft));
        IntroText.Text = UiText.Format("CraftIntro", hotkey);

        var plans = craft.Data.Strategies.Select(s => new PlanItem(s, $"{s.Icon} {CraftService.PlanName(s, Thai)}")).ToList();
        PlanList.ItemsSource = plans;
        PlanList.SelectedItem = plans.FirstOrDefault(p => p.Plan.Id == craft.Data.Strategy(config.CraftStrategy).Id) ?? plans.FirstOrDefault();

        KindBox.ItemsSource = new[]
        {
            new KindItem("all", UiText.Get("CraftKindAll")),
            new KindItem("danger", UiText.Get("CraftKindDanger")),
            new KindItem("waystone", "Waystone"),
            new KindItem("tablet", "Precursor Tablet"),
            new KindItem("blocked", UiText.Get("CraftKindBlocked")),
        };
        KindBox.DisplayMemberPath = nameof(KindItem.Label);
        KindBox.SelectedIndex = 0;

        _blockItems = craft.Data.Mods.Select(m => new BlockItem(m, config.CraftBlockedMods.Contains(m.Id), OnBlockChanged)).ToList();
        ApplyFilter();
        _init = false;

        var gv = craft.Data.GameVersion.Length > 0 ? craft.Data.GameVersion : "?";
        DataVersion.Text = UiText.Format("CraftDataVersion", gv, craft.Data.Updated, craft.Data.Mods.Count);
    }

    // The Expedition page can switch the plan; re-select it here when this page is shown again.
    internal void SyncPlan()
    {
        if (_config is null || _craft is null || PlanList.ItemsSource is not IEnumerable<PlanItem> plans) return;
        var id = _craft.Data.Strategy(_config.CraftStrategy).Id;
        if (PlanList.SelectedItem is PlanItem p && p.Plan.Id == id) return;
        PlanList.SelectedItem = plans.FirstOrDefault(x => x.Plan.Id == id);
    }

    // ---- plan picker + guide -------------------------------------------------------------------
    private void PlanList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_config is null || _craft is null || PlanList.SelectedItem is not PlanItem p) return;
        if (!_init && _config.CraftStrategy != p.Plan.Id)
        {
            _config.CraftStrategy = p.Plan.Id;
            ConfigStore.Save(_config);
        }
        ShowGuide(p.Plan);
        if (ItemBox.Text.Length > 0 && ResultPanel.Visibility == Visibility.Visible) Check();
    }

    private void ShowGuide(StrategyDef s)
    {
        var data = _craft!.Data;
        GuideTitle.Text = $"{s.Icon} {CraftService.PlanName(s, Thai)}";
        GuideSummary.Text = Thai && s.SummaryTh.Length > 0 ? s.SummaryTh : s.Summary;
        // Tablet mods are searched for by their in-game name ("of Undertaking"), kept in Note.
        string ModName(string id)
        {
            if (data.ById(id) is not { } m) return id;
            if (Thai && m.Th.Length > 0) return m.Item == "tablet" ? m.Th : $"{m.Text} — {m.Th}";
            return m.Item == "tablet" && m.Note.Length > 0 ? $"{m.Note}: {m.Text}" : m.Text;
        }

        var want = s.WantMods.Select(ModName).ToList();
        foreach (var (prop, w) in s.PropertyWeights.OrderByDescending(kv => kv.Value))
            if (w > 0) want.Add(UiText.Format("CraftWantProperty", CraftService.PropertyLabel(prop, Thai), w.ToString("0.#")));
        GuideWant.ItemsSource = want;
        GuideAvoid.ItemsSource = s.AvoidMods.Select(ModName).DefaultIfEmpty(UiText.Get("CraftGuideNone")).ToList();
        var tablets = s.Tablets.ToList();
        tablets.AddRange(s.TabletMods.Select(id => "   ↳ " + ModName(id)));
        GuideTablets.ItemsSource = tablets.DefaultIfEmpty(UiText.Get("CraftGuideNone")).ToList();
        GuideAtlas.ItemsSource = s.Atlas.DefaultIfEmpty(UiText.Get("CraftGuideNone")).ToList();
        var tips = (Thai && s.TipsTh.Length > 0 ? s.TipsTh : s.Tips).ToList();
        tips.AddRange(data.Rules.Notes);
        GuideTips.ItemsSource = tips.DefaultIfEmpty(UiText.Get("CraftGuideNone")).ToList();
    }

    // ---- manual check --------------------------------------------------------------------------
    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try { if (Clipboard.ContainsText()) ItemBox.Text = Clipboard.GetText(); } catch { }
        Check();
    }

    private void Check_Click(object sender, RoutedEventArgs e) => Check();

    private void Check()
    {
        if (_config is null || _craft is null) return;
        var item = ItemText.Parse(ItemBox.Text);
        if (item is null)
        {
            ResultPanel.Visibility = Visibility.Visible;
            ResultTitle.Text = UiText.Get("CraftNoItem");
            ResultSub.Text = UiText.Get("CraftHowTo");
            ResultVerdict.Text = "";
            HighlightList.ItemsSource = null;
            ResultMods.ItemsSource = null;
            NextStepText.Text = "";
            GradeText.Text = "?";
            ScoreText.Text = "";
            return;
        }
        ShowEvaluation(ItemBox.Text, _craft.Evaluate(item, _config));
    }

    // Also called after an in-game hotkey check, so the page mirrors the last card.
    internal void ShowEvaluation(string text, CraftEvaluation e)
    {
        if (ItemBox.Text != text) ItemBox.Text = text;
        var card = _craft!.BuildCard(e, Thai, "");
        ResultPanel.Visibility = Visibility.Visible;
        ResultTitle.Text = card.Title;
        ResultSub.Text = card.Subtitle;
        var gradeBrush = Brush(card.GradeColor);
        GradeText.Text = card.Grade;
        GradeText.Foreground = gradeBrush;
        ScoreText.Text = card.ScoreText;
        ScoreText.Foreground = gradeBrush;
        GradeBadge.BorderBrush = gradeBrush;
        GradeBadge.Background = Brush(Color.FromArgb(40, card.GradeColor));

        string verdict = !e.Runnable ? UiText.Format("CraftVerdictBlocked", e.BlockedCount)
            : e.DangerCount > 0 ? UiText.Format("CraftVerdictDanger", e.DangerCount)
            : UiText.Get("CraftVerdictOk");
        ResultVerdict.Text = verdict;
        ResultVerdict.Foreground = Brush(!e.Runnable ? CraftService.VerdictColor(Verdict.Blocked)
            : e.DangerCount > 0 ? CraftService.VerdictColor(Verdict.Danger) : CraftService.VerdictColor(Verdict.Good));

        HighlightList.ItemsSource = e.Highlights.Select(h => new ResultRow("•", $"{CraftService.PropertyLabel(h.Name, Thai)}  {h.Value}", "", "",
            Brush(Color.FromArgb(200, 214, 255)))).ToList();
        ResultMods.ItemsSource = e.Mods.Select(m => new ResultRow(CraftService.VerdictMarker(m.Verdict), m.Line.Text,
            CraftService.ModNote(m, Thai), Detail(m), Brush(CraftService.VerdictColor(m.Verdict)))).ToList();
        NextStepText.Text = card.NextStep;
    }

    private static string Detail(ModVerdict m)
    {
        if (m.Def is null) return UiText.Get("CraftUnknownMod");
        var parts = new List<string>();
        if (Thai && m.Def.Th.Length > 0) parts.Add(m.Def.Th);
        else if (m.Def.Note.Length > 0) parts.Add(m.Def.Note);
        if (m.Verdict == Verdict.Blocked) parts.Add(UiText.Get("CraftBlockedTag"));
        return string.Join(" · ", parts);
    }

    private static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    // ---- blocked mods --------------------------------------------------------------------------
    private void OnBlockChanged(BlockItem item)
    {
        if (_config is null || _init) return;
        _config.CraftBlockedMods.Remove(item.Def.Id);
        if (item.Blocked) _config.CraftBlockedMods.Add(item.Def.Id);
        ConfigStore.Save(_config);
        UpdateBlockCount();
        if (ResultPanel.Visibility == Visibility.Visible && ItemBox.Text.Length > 0) Check();
    }

    private void Suggested_Click(object sender, RoutedEventArgs e)
    {
        // Suggested set: everything rated "bricks many builds".
        _init = true;
        foreach (var b in _blockItems) b.Blocked = b.Def.Danger >= 3;
        _init = false;
        SaveBlocks();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _init = true;
        foreach (var b in _blockItems) b.Blocked = false;
        _init = false;
        SaveBlocks();
    }

    private void SaveBlocks()
    {
        if (_config is null) return;
        _config.CraftBlockedMods.Clear();
        _config.CraftBlockedMods.AddRange(_blockItems.Where(b => b.Blocked).Select(b => b.Def.Id));
        ConfigStore.Save(_config);
        ApplyFilter();
        if (ResultPanel.Visibility == Visibility.Visible && ItemBox.Text.Length > 0) Check();
    }

    private void Filter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_craft is null) return;
        var q = FilterBox.Text.Trim();
        var kind = (KindBox.SelectedItem as KindItem)?.Id ?? "all";
        BlockList.ItemsSource = _blockItems.Where(b =>
                (q.Length == 0 || b.Def.Text.Contains(q, StringComparison.OrdinalIgnoreCase) || b.Def.Th.Contains(q, StringComparison.OrdinalIgnoreCase))
                && kind switch
                {
                    "danger" => b.Def.Danger >= 2,
                    "waystone" => b.Def.Item == "waystone",
                    "tablet" => b.Def.Item == "tablet",
                    "blocked" => b.Blocked,
                    _ => true,
                })
            .OrderByDescending(b => b.Def.Danger).ThenBy(b => b.Def.Item).ThenBy(b => b.Def.Text)
            .ToList();
        UpdateBlockCount();
    }

    private void UpdateBlockCount() =>
        BlockCount.Text = UiText.Format("CraftBlockCount", _blockItems.Count(b => b.Blocked), _blockItems.Count);

    // ---- small view models -------------------------------------------------------------------
    private sealed record PlanItem(StrategyDef Plan, string Label);
    private sealed record KindItem(string Id, string Label);
    private sealed record ResultRow(string Marker, string Text, string Note, string Detail, System.Windows.Media.Brush Brush)
    {
        public bool HasDetail => Detail.Length > 0;
    }

    private sealed class BlockItem : INotifyPropertyChanged
    {
        private readonly Action<BlockItem> _changed;
        private bool _blocked;

        public BlockItem(ModDef def, bool blocked, Action<BlockItem> changed)
        {
            Def = def;
            _blocked = blocked;
            _changed = changed;
            var c = def.Danger switch
            {
                >= 3 => CraftService.VerdictColor(Verdict.Blocked),
                2 => CraftService.VerdictColor(Verdict.Danger),
                1 => CraftService.VerdictColor(Verdict.Warn),
                _ => Color.FromArgb(70, 255, 255, 255),
            };
            Edge = Brush(Color.FromArgb(def.Danger > 0 ? 140 : 40, c));
            DetailBrush = Brush(def.Danger > 0 ? c : Color.FromArgb(154, 163, 181));
            string kind = def.Item == "tablet" ? "Tablet" : "Waystone";
            string danger = def.Danger switch { >= 3 => "☠ ", 2 => "⚠ ", 1 => "! ", _ => "" };
            var note = Thai && def.Th.Length > 0 ? def.Th : def.Note;
            Detail = $"{danger}{kind}{(def.Affix.Length > 0 ? " · " + def.Affix : "")}{(note.Length > 0 ? " · " + note : "")}";
        }

        public ModDef Def { get; }
        public string Text => Def.Text;
        public string Detail { get; }
        public bool HasDetail => Detail.Length > 0;
        public System.Windows.Media.Brush Edge { get; }
        public System.Windows.Media.Brush DetailBrush { get; }

        public bool Blocked
        {
            get => _blocked;
            set
            {
                if (_blocked == value) return;
                _blocked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Blocked)));
                _changed(this);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
