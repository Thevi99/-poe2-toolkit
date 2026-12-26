using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace PoeAncientsPriceHelper.Campaign;

// The Campaign page: every permanent reward the campaign gives (quest passives, weapon-set points,
// spirit, resistances, ...) grouped by act, with ticks that persist, totals, and the zone the game
// log says the character is in. CampaignService pops the in-game reminder; this page is the list.
public partial class CampaignView : System.Windows.Controls.UserControl
{
    private CampaignService? _service;
    private bool _init;
    private bool _hideDone;

    public CampaignView() => InitializeComponent();

    private static bool Thai => App.ThaiUi;

    internal void Init(CampaignService service, AppConfig config)
    {
        _service = service;
        _init = true;
        RemindersBox.IsChecked = config.CampaignReminders;
        _init = false;
        RemindersBox.Tag = config;
        service.Changed += () => Dispatcher.BeginInvoke(Rebuild);
        var d = service.Data;
        DataVersion.Text = UiText.Format("CampDataVersion", d.GameVersion, d.Updated) +
                           (d.Sources.Length > 0 ? "  ·  " + string.Join("  ·  ", d.Sources) : "");
        Rebuild();
    }

    internal void OnShown() => Rebuild();

    private void Rebuild()
    {
        if (_service is null) return;
        var data = _service.Data;
        var cur = _service.Current;
        var curAct = cur is null ? null : data.ActOf(cur.AreaId);
        var config = (AppConfig)RemindersBox.Tag;
        var visited = config.CampaignVisited;
        var done = config.CampaignDone;

        WhereText.Text = cur is null
            ? UiText.Get("CampWhereUnknown")
            : $"{Named(data, cur)}  ·  {ActName(curAct) ?? cur.AreaId}  ·  {UiText.Format("CampLevel", cur.Level)}";
        LogText.Text = _service.LogPath is { } p ? UiText.Format("CampLogFound", p) : UiText.Get("CampLogMissing");

        TotalList.ItemsSource = data.Totals(done).Select(t => new TotalItem(
            TypeLabel(t.Type), Fmt(t.Done), Fmt(t.Total), ToBrush(CampaignService.TypeColor(t.Type)))).ToList();

        var acts = new List<ActGroup>();
        foreach (var act in data.Acts)
        {
            var entries = data.Entries.Where(e => e.Act == act.Id).ToList();
            if (entries.Count == 0) continue;
            int doneCount = entries.Count(e => done.Contains(e.Id));
            var items = entries
                .Where(e => !_hideDone || !done.Contains(e.Id))
                .Select(e => new EntryItem(e, done.Contains(e.Id),
                    here: cur is not null && e.AreaIds.Any(a => CampaignData.SameArea(a, cur.AreaId)),
                    passed: e.AreaIds.Any(a => visited.Any(v => CampaignData.SameArea(a, v))),
                    OnTick))
                .ToList();
            bool isCurrent = curAct?.Id == act.Id;
            acts.Add(new ActGroup(ActName(act)!, isCurrent ? (Thai ? "  ← อยู่ตรงนี้" : "  ← you are here") : "",
                $"{doneCount} / {entries.Count}",
                doneCount == entries.Count ? Brushes.MediumSeaGreen : (Brush)FindResource("Ds.TextDim"),
                isCurrent ? (Brush)FindResource("Ds.Accent") : (Brush)FindResource("Ds.Stroke"),
                items));
        }
        ActList.ItemsSource = acts;
        EmptyText.Visibility = data.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTick(EntryItem item) => _service?.SetDone(item.Entry.Id, item.Done);

    private static string Named(CampaignData data, AreaEvent cur) =>
        data.AreaName(cur.AreaId) is { Length: > 0 } n ? n : cur.Name.Length > 0 ? cur.Name : cur.AreaId;

    private static string? ActName(CampaignAct? a) => a is null ? null : Thai && a.NameTh.Length > 0 ? a.NameTh : a.Name;

    private static string Fmt(double v) => v == Math.Floor(v) ? ((int)v).ToString() : v.ToString("0.#");

    private static string TypeLabel(string type) => UiText.Get("CampType_" + type);

    private static SolidColorBrush ToBrush(System.Drawing.Color c) => new(Color.FromArgb(c.A, c.R, c.G, c.B));

    private void Reminders_Changed(object sender, RoutedEventArgs e)
    {
        if (_init || RemindersBox.Tag is not AppConfig config) return;
        config.CampaignReminders = RemindersBox.IsChecked == true;
        ConfigStore.Save(config);
    }

    private void HideDone_Changed(object sender, RoutedEventArgs e)
    {
        _hideDone = HideDoneBox.IsChecked == true;
        Rebuild();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show(Window.GetWindow(this)!, UiText.Get("CampResetConfirm"), UiText.Get("CampReset"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _service?.Reset();
    }

    private sealed record TotalItem(string Label, string Done, string Total, Brush Brush);

    private sealed record ActGroup(string Name, string HereMark, string Progress, Brush ProgressBrush, Brush Edge, List<EntryItem> Items);

    private sealed class EntryItem : INotifyPropertyChanged
    {
        private readonly Action<EntryItem> _changed;
        private bool _done;
        private readonly bool _here, _passed;

        public EntryItem(CampaignEntry e, bool done, bool here, bool passed, Action<EntryItem> changed)
        {
            Entry = e;
            _done = done;
            _here = here;
            _passed = passed;
            _changed = changed;
            Brush = ToBrush(CampaignService.TypeColor(e.Type));
        }

        public CampaignEntry Entry { get; }
        public string Reward => Entry.RewardText(Thai);
        public string Area => Entry.AreaText(Thai);
        public string Action => Entry.ActionText(Thai);
        public string Quest => Entry.Quest + (Entry.Unverified ? (Thai ? "  (ยังไม่ยืนยัน)" : "  (unverified)") : "");
        public Brush Brush { get; }

        public bool Done
        {
            get => _done;
            set
            {
                if (_done == value) return;
                _done = value;
                PropertyChanged?.Invoke(this, new(nameof(Done)));
                PropertyChanged?.Invoke(this, new(nameof(RowOpacity)));
                PropertyChanged?.Invoke(this, new(nameof(Tag)));
                _changed(this);
            }
        }

        public double RowOpacity => _done ? 0.55 : 1.0;

        public string Tag =>
            _done ? (Thai ? "✓ ได้แล้ว" : "✓ done")
            : _here ? (Thai ? "● โซนนี้" : "● this zone")
            : _passed ? (Thai ? "! ผ่านมาแล้ว" : "! passed")
            : Entry.Optional ? (Thai ? "ไม่บังคับ" : "optional") : "";

        public Brush TagBrush =>
            _here ? Brushes.DeepSkyBlue : _passed && !_done ? Brushes.Orange : Brushes.Gray;

        public Brush Edge => _here ? Brushes.DeepSkyBlue : _passed && !_done ? Brushes.DarkOrange : Brushes.Transparent;
        public Thickness EdgeThickness => _here || (_passed && !_done) ? new Thickness(1.5) : new Thickness(0);

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
