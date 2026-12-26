using System.Drawing;
using PoeAncientsPriceHelper.Crafting;

namespace PoeAncientsPriceHelper.Campaign;

// Ties the game log to the checklist: remembers which zones the character entered, pops a reminder
// card when a zone (or a town, for things already passed) still has an unticked reward, and tells
// the page to refresh. Runs for the whole session, whichever page is open.
internal sealed class CampaignService : IDisposable
{
    private readonly AppConfig _config;
    private readonly ClientLogWatcher _watcher;
    private string _lastReminderArea = "";

    public CampaignData Data { get; }
    public AreaEvent? Current => _watcher.Current;
    public string? LogPath => _watcher.LogPath;

    // Raised (on a worker thread) after a zone change or a tick.
    public event Action? Changed;

    public CampaignService(AppConfig config, CampaignData data)
    {
        _config = config;
        Data = data;
        _watcher = new ClientLogWatcher(() => _config.ClientLogPath);
        _watcher.AreaEntered += OnArea;
    }

    public bool IsDone(string id) => _config.CampaignDone.Contains(id);

    public void SetDone(string id, bool done)
    {
        lock (_config)
        {
            if (done && !_config.CampaignDone.Contains(id)) _config.CampaignDone.Add(id);
            else if (!done) { _config.CampaignDone.Remove(id); _config.CampaignChoices.Remove(id); }
            ConfigStore.Save(_config);
        }
        Changed?.Invoke();
    }

    // Records the option taken for a choice reward, which also ticks it.
    public void SetChoice(string id, int index)
    {
        lock (_config)
        {
            _config.CampaignChoices[id] = index;
            if (!_config.CampaignDone.Contains(id)) _config.CampaignDone.Add(id);
            ConfigStore.Save(_config);
        }
        Changed?.Invoke();
    }

    public int? ChoiceOf(string id) => _config.CampaignChoices.TryGetValue(id, out var c) ? c : null;

    // New character: clear ticks and visited zones.
    public void Reset()
    {
        lock (_config)
        {
            _config.CampaignDone.Clear();
            _config.CampaignVisited.Clear();
            _config.CampaignChoices.Clear();
            ConfigStore.Save(_config);
        }
        Changed?.Invoke();
    }

    private void OnArea(AreaEvent ev)
    {
        CampaignReminder? reminder;
        lock (_config)
        {
            if (!_config.CampaignVisited.Contains(ev.AreaId, StringComparer.OrdinalIgnoreCase))
            {
                _config.CampaignVisited.Add(ev.AreaId);
                ConfigStore.Save(_config);
            }
            reminder = CampaignAdvisor.For(Data, ev, _config.CampaignVisited, _config.CampaignDone);
        }
        AppPaths.LogActivity($"campaign: entered {ev.AreaId} '{ev.Name}' lvl {ev.Level} reminder={(reminder is null ? "none" : $"{reminder.Here.Count}+{reminder.Missed.Count}")}");
        Changed?.Invoke();

        // The same id twice in a row is a re-log or a portal back in: don't repeat the card.
        if (reminder is null || !_config.CampaignReminders || ev.AreaId == _lastReminderArea) return;
        _lastReminderArea = ev.AreaId;
        // Wait out the loading screen so the card lands on the zone, not the load art.
        Task.Delay(2500).ContinueWith(_ => Show(reminder));
    }

    private static void Show(CampaignReminder r)
    {
        var screen = GameWindow.TryGet(out var gw) ? gw.ClientBounds
            : System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        var card = BuildCard(r, App.ThaiUi);
        CraftOverlayManager.PresentTop(card, screen, TimeSpan.FromSeconds(r.Here.Count > 0 ? 14 : 10));
    }

    internal static CraftCard BuildCard(CampaignReminder r, bool thai)
    {
        var lines = new List<CardLine>();
        if (r.Here.Count > 0)
        {
            lines.Add(new CardLine(thai ? "ในโซนนี้" : "In this zone", Color.Gray, Header: true));
            foreach (var e in r.Here)
            {
                lines.Add(new CardLine(e.RewardText(thai), TypeColor(e.Type), "★", e.Optional ? (thai ? "ไม่บังคับ" : "optional") : ""));
                foreach (var part in Wrap(e.ActionText(thai), 56))
                    lines.Add(new CardLine("   " + part, Color.FromArgb(200, 214, 225, 235), ""));
            }
        }
        if (r.Missed.Count > 0)
        {
            lines.Add(new CardLine(thai ? $"ยังไม่ได้ติ๊ก ({r.Missed.Count}) จากโซนที่ผ่านมา" : $"Not ticked yet ({r.Missed.Count}) from zones you passed",
                Color.Gray, Header: true));
            foreach (var e in r.Missed.Take(6))
                lines.Add(new CardLine($"{e.RewardText(thai)} — {e.AreaText(thai)}", TypeColor(e.Type), "!"));
            if (r.Missed.Count > 6)
                lines.Add(new CardLine(thai ? $"…และอีก {r.Missed.Count - 6} รายการ" : $"…and {r.Missed.Count - 6} more", Color.Gray, ""));
        }
        var title = r.AreaName.Length > 0 ? r.AreaName : r.AreaId;
        var sub = thai ? "รางวัลถาวรจากเควสต์" : "Permanent quest rewards";
        var footer = thai ? "ติ๊กว่าทำแล้วได้ที่หน้า Campaign ในโปรแกรม · Esc ปิด" : "Tick them off on the Campaign page · Esc to close";
        return new CraftCard(title, sub, r.Here.Count > 0 ? "!" : "?", Color.FromArgb(255, 196, 92), "", lines, "", footer);
    }

    // Splits on spaces into lines of at most `max` characters (Thai text here uses spaces between phrases).
    internal static IEnumerable<string> Wrap(string text, int max)
    {
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > max) { yield return line; line = word; }
            else line = line.Length == 0 ? word : line + " " + word;
        }
        if (line.Length > 0) yield return line;
    }

    internal static Color TypeColor(string type) => type switch
    {
        "passive" => Color.FromArgb(120, 200, 255),
        "weaponset" => Color.FromArgb(150, 170, 255),
        "spirit" => Color.FromArgb(190, 150, 255),
        "resist" => Color.FromArgb(255, 170, 110),
        "life" => Color.FromArgb(255, 120, 120),
        "ascendancy" => Color.FromArgb(255, 215, 120),
        _ => Color.FromArgb(210, 220, 230),
    };

    public void Dispose() => _watcher.Dispose();
}
