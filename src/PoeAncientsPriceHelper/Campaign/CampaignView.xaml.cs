using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace PoeAncientsPriceHelper.Campaign;

// The Campaign page: every permanent reward the campaign gives, one card per act. A reward the
// character has already gone past without taking is flagged "Missing" (red bar + pill); choice
// rewards record which option was taken. The filter shows all rewards, only missing ones, or
// everything not taken yet. CampaignService pops the in-game reminder; this page is the list.
public partial class CampaignView : System.Windows.Controls.UserControl
{
    private CampaignService? _service;
    private AppConfig? _config;
    private bool _init;

    public CampaignView() => InitializeComponent();

    private static bool Thai => App.ThaiUi;

    private static readonly SolidColorBrush Red = Frozen(0xFF, 0x6B, 0x6B);
    private static readonly SolidColorBrush RedBack = Frozen(0xE5, 0x48, 0x4D, 0x40);
    private static readonly SolidColorBrush Green = Frozen(0x4C, 0xC3, 0x8A);
    private static readonly SolidColorBrush GreenBack = Frozen(0x4C, 0xC3, 0x8A, 0x30);
    private static readonly SolidColorBrush Blue = Frozen(0x4D, 0xB8, 0xFF);
    private static readonly SolidColorBrush BlueBack = Frozen(0x4D, 0xB8, 0xFF, 0x30);
    private static readonly SolidColorBrush Grey = Frozen(0x5A, 0x63, 0x73);
    private static readonly SolidColorBrush GreyBack = Frozen(0x5A, 0x63, 0x73, 0x40);

    private static SolidColorBrush Frozen(byte r, byte g, byte b, byte a = 0xFF)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    internal void Init(CampaignService service, AppConfig config)
    {
        _service = service;
        _config = config;
        _init = true;
        RemindersBox.IsChecked = config.CampaignReminders;
        var filters = new List<FilterItem>
        {
            new("all", UiText.Get("CampFilterAll")),
            new("missing", UiText.Get("CampFilterMissing")),
            new("todo", UiText.Get("CampFilterTodo")),
        };
        FilterList.ItemsSource = filters;
        FilterList.SelectedItem = filters.FirstOrDefault(f => f.Id == config.CampaignFilter) ?? filters[0];
        _init = false;

        service.Changed += () => Dispatcher.BeginInvoke(Rebuild);
        var d = service.Data;
        DataVersion.Text = UiText.Format("CampDataVersion", d.GameVersion, d.Updated) +
                           (d.Sources.Length > 0 ? "  ·  " + string.Join("  ·  ", d.Sources) : "");
        Rebuild();
    }

    internal void OnShown() => Rebuild();

    private string Filter => (FilterList.SelectedItem as FilterItem)?.Id ?? "all";

    private void Rebuild()
    {
        if (_service is null || _config is null) return;
        var data = _service.Data;
        var cur = _service.Current;
        var curAct = cur is null ? null : data.ActOf(cur.AreaId);
        var visited = _config.CampaignVisited;
        var done = _config.CampaignDone;

        WhereText.Text = cur is null
            ? UiText.Get("CampWhereUnknown")
            : $"{Named(data, cur)}  ·  {ActName(curAct) ?? cur.AreaId}  ·  {UiText.Format("CampLevel", cur.Level)}";
        LogText.Text = _service.LogPath is { } p ? UiText.Format("CampLogFound", p) : UiText.Get("CampLogMissing");

        TotalList.ItemsSource = data.Totals(done, _config.CampaignChoices).Select(t => new TotalItem(
            TypeLabel(t.Type), Fmt(t.Done), Fmt(t.Total), ToBrush(CampaignService.TypeColor(t.Type)))).ToList();

        string filter = Filter;
        int missingTotal = 0;
        var acts = new List<ActGroup>();
        foreach (var act in data.Acts)
        {
            var entries = data.Entries.Where(e => e.Act == act.Id).ToList();
            if (entries.Count == 0) continue;
            var items = entries.Select(e => new EntryItem(e,
                    done.Contains(e.Id),
                    missing: data.IsMissing(e, cur?.AreaId, visited, done),
                    here: cur is not null && e.AreaIds.Any(a => CampaignData.SameArea(a, cur.AreaId)),
                    choice: _service.ChoiceOf(e.Id),
                    OnTick, OnChoice))
                .ToList();
            int missing = items.Count(i => i.Missing);
            missingTotal += missing;
            int doneCount = items.Count(i => i.Done);
            var shown = filter switch
            {
                "missing" => items.Where(i => i.Missing).ToList(),
                "todo" => items.Where(i => !i.Done && !i.Entry.Optional).ToList(),
                _ => items,
            };
            if (shown.Count == 0 && filter != "all") continue;
            bool isCurrent = curAct?.Id == act.Id;
            acts.Add(new ActGroup(ActName(act)!, isCurrent ? (Thai ? "   ← อยู่ตรงนี้" : "   ← you are here") : "",
                missing > 0 ? UiText.Format("CampActMissing", missing, doneCount, entries.Count) : $"{doneCount} / {entries.Count}",
                missing > 0 ? Red : doneCount == entries.Count ? Green : (Brush)FindResource("Ds.TextDim"),
                isCurrent ? (Brush)FindResource("Ds.Accent") : (Brush)FindResource("Ds.Stroke"),
                shown));
        }
        ActList.ItemsSource = acts;

        MissingText.Text = UiText.Format("CampMissingCount", missingTotal);
        MissingBadge.Background = missingTotal > 0 ? RedBack : GreenBack;
        MissingText.Foreground = missingTotal > 0 ? Red : Green;

        EmptyText.Text = data.Entries.Count == 0 ? UiText.Get("CampEmpty")
            : acts.Count == 0 ? UiText.Get(filter == "missing" ? "CampNothingMissing" : "CampAllDone") : "";
        EmptyText.Visibility = EmptyText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTick(EntryItem item) => _service?.SetDone(item.Entry.Id, item.Done);
    private void OnChoice(EntryItem item, int index) => _service?.SetChoice(item.Entry.Id, index);

    private static string Named(CampaignData data, AreaEvent cur) =>
        data.AreaName(cur.AreaId) is { Length: > 0 } n ? n : cur.Name.Length > 0 ? cur.Name : cur.AreaId;

    private static string? ActName(CampaignAct? a) => a is null ? null : Thai && a.NameTh.Length > 0 ? a.NameTh : a.Name;

    private static string Fmt(double v) => v == Math.Floor(v) ? ((int)v).ToString() : v.ToString("0.#");

    private static string TypeLabel(string type) => UiText.Get("CampType_" + type);

    private static SolidColorBrush ToBrush(System.Drawing.Color c) => new(Color.FromArgb(c.A, c.R, c.G, c.B));

    private void Filter_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_init || _config is null) return;
        _config.CampaignFilter = Filter;
        ConfigStore.Save(_config);
        Rebuild();
    }

    private void Reminders_Changed(object sender, RoutedEventArgs e)
    {
        if (_init || _config is null) return;
        _config.CampaignReminders = RemindersBox.IsChecked == true;
        ConfigStore.Save(_config);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show(Window.GetWindow(this)!, UiText.Get("CampResetConfirm"), UiText.Get("CampReset"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _service?.Reset();
    }

    private sealed record FilterItem(string Id, string Label);

    private sealed record TotalItem(string Label, string Done, string Total, Brush Brush);

    private sealed record ActGroup(string Name, string HereMark, string Progress, Brush ProgressBrush, Brush Edge, List<EntryItem> Items);

    private sealed class EntryItem : INotifyPropertyChanged
    {
        private readonly Action<EntryItem> _ticked;
        private readonly Action<EntryItem, int> _chose;
        private bool _done;
        private int _choice;

        public EntryItem(CampaignEntry e, bool done, bool missing, bool here, int? choice,
            Action<EntryItem> ticked, Action<EntryItem, int> chose)
        {
            Entry = e;
            _done = done;
            Missing = missing;
            Here = here;
            _choice = choice ?? -1;
            _ticked = ticked;
            _chose = chose;
            Brush = ToBrush(CampaignService.TypeColor(e.Type));
        }

        public CampaignEntry Entry { get; }
        public bool Missing { get; }
        public bool Here { get; }
        public string Area => Entry.AreaText(Thai);
        public string Quest => Entry.Quest + (Entry.Unverified ? (Thai ? "  (ยังไม่ยืนยัน)" : "  (unverified)") : "");
        public string Action => Entry.ActionText(Thai);
        public Brush Brush { get; }

        // With a choice made, the reward line says how many options there were, and the pick shows below.
        public string Reward => Entry.Choices.Count > 0 && !_done
            ? UiText.Format("CampChoices", Entry.Choices.Count) + "  ·  " + Entry.RewardText(Thai)
            : Entry.RewardText(Thai);

        public List<string> ChoiceLabels => Entry.Choices.Select(c => c.Label(Thai)).ToList();
        public Visibility ChoiceVisibility => Entry.Choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        public int ChoiceIndex
        {
            get => _choice;
            set
            {
                if (_choice == value || value < 0) return;
                _choice = value;
                _chose(this, value);   // also ticks it; the page rebuilds
            }
        }

        public string Chosen => _done && _choice >= 0 && _choice < Entry.Choices.Count
            ? "✓ " + Entry.Choices[_choice].Label(Thai) : "";
        public Visibility ChosenVisibility => Chosen.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        public bool Done
        {
            get => _done;
            set
            {
                if (_done == value) return;
                _done = value;
                if (!value) _choice = -1;
                _ticked(this);   // the page rebuilds from config
            }
        }

        public Brush Bar => Missing ? Red : _done ? Green : Here ? Blue : Grey;

        public string Pill =>
            Missing ? (Thai ? "ขาด" : "Missing")
            : _done ? (Thai ? "ได้แล้ว" : "Done")
            : Here ? (Thai ? "โซนนี้" : "This zone")
            : Entry.Optional ? (Thai ? "ไม่บังคับ" : "Optional") : "";

        public Brush PillBack => Missing ? RedBack : _done ? GreenBack : Here ? BlueBack : GreyBack;
        public Brush PillFore => Missing ? Red : _done ? Green : Here ? Blue : (Brush)Brushes.Silver;
        public Visibility PillVisibility => Pill.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }
    }
}
