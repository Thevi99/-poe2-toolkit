using PoeAncientsPriceHelper.Campaign;

namespace PoeAncientsPriceHelper.Tests;

public class CampaignTests
{
    private static readonly CampaignData Shipped = CampaignData.FromJson(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Campaign", "campaign_data.json")));

    // Lines as PoE2 writes them (from a real Client.txt, chat removed).
    private static readonly string[] LogLines =
    [
        "2026/12/26 20:29:25 14508640 2caa061b [DEBUG Client 23352] Generating level 48 area \"G4_2_1\" with seed 784321734",
        "2026/12/26 20:29:26 14508900 f0c29e1e [INFO Client 23352] Tile hash: 4122917287",
        "2026/12/26 20:29:26 14508968 775ae813 [INFO Client 23352] [SCENE] Set Source [(null)]",
        "2026/12/26 20:29:26 14508968 775ae813 [INFO Client 23352] [SCENE] Set Source [Kingsmarch]",
        "2026/12/26 20:33:21 14745453 2caa061b [DEBUG Client 23352] Generating level 49 area \"G4_2_2\" with seed 1075562055",
        "2026/12/26 20:33:22 14745968 775ae813 [INFO Client 23352] [SCENE] Set Source [(null)]",
        "2026/12/26 20:33:22 14745968 775ae813 [INFO Client 23352] [SCENE] Set Source [Journey's End]",
        "2026/12/26 20:33:34 14757890 3ef23181 [INFO Client 23352] Freya Hartlin: Stop! Don't come near the circle!",
    ];

    private static CampaignData Sample() => CampaignData.FromJson("""
        {
          "acts": [
            { "id": "1", "name": "Act 1", "prefixes": ["G1_"] },
            { "id": "4", "name": "Act 4", "prefixes": ["G4_"] }
          ],
          "entries": [
            { "id": "a1", "act": "1", "areaIds": ["G1_3"], "area": "Mud Burrow", "reward": "+2 Passive", "type": "passive", "amount": 2 },
            { "id": "a2", "act": "1", "areaIds": ["G1_town"], "area": "Clearfell Encampment", "reward": "+30 Spirit", "type": "spirit", "amount": 30 },
            { "id": "a3", "act": "4", "areaIds": ["G4_2_2"], "area": "Journey's End", "reward": "+1 Passive", "type": "passive", "amount": 1 },
            { "id": "a4", "act": "4", "areaIds": ["G4_2_2"], "area": "Journey's End", "reward": "Optional", "type": "other", "optional": true }
          ]
        }
        """);

    [Fact]
    public void Parser_reads_area_id_level_and_scene_name()
    {
        var g = ClientLogParser.Generating(LogLines[4]);
        Assert.NotNull(g);
        Assert.Equal("G4_2_2", g!.Value.AreaId);
        Assert.Equal(49, g.Value.Level);
        Assert.Equal(new DateTime(2026, 12, 26, 20, 33, 21), g.Value.When);
        Assert.Equal("Journey's End", ClientLogParser.Scene(LogLines[6]));
        Assert.Null(ClientLogParser.Scene(LogLines[5]));   // "(null)" is not a name
        Assert.Null(ClientLogParser.Generating(LogLines[7]));
    }

    [Fact]
    public void Reader_pairs_each_zone_with_its_scene_name()
    {
        var events = ClientLogParser.All(LogLines);
        Assert.Equal(2, events.Count);
        Assert.Equal(("G4_2_1", "Kingsmarch"), (events[0].AreaId, events[0].Name));
        Assert.Equal(("G4_2_2", "Journey's End"), (events[1].AreaId, events[1].Name));
    }

    [Fact]
    public void Reader_reports_a_zone_without_scene_by_id()
    {
        var events = ClientLogParser.All([LogLines[0], LogLines[4], LogLines[6]]);
        Assert.Equal(2, events.Count);
        Assert.Equal(("G4_2_1", ""), (events[0].AreaId, events[0].Name));
        Assert.Equal("Journey's End", events[1].Name);
    }

    [Fact]
    public void Chat_text_cannot_fake_a_zone_change()
    {
        var chat = "2026/12/26 20:33:22 14746359 3ef23181 [INFO Client 23352] #someone: Generating level 99 area \"G9_9\" with seed 1";
        Assert.Empty(ClientLogParser.All([chat]));
        Assert.Null(ClientLogParser.Scene("2026/12/26 20:33:22 1 3ef23181 [INFO Client 1] #x: ] [SCENE] Set Source [Fake]"));
    }

    [Fact]
    public void Act_comes_from_the_longest_prefix()
    {
        var data = Sample();
        Assert.Equal("4", data.ActOf("G4_2_2")?.Id);
        Assert.Equal("1", data.ActOf("g1_town")?.Id);
        Assert.Null(data.ActOf("MapHideout"));
    }

    [Fact]
    public void Entering_a_zone_lists_its_unticked_rewards()
    {
        var data = Sample();
        var ev = new AreaEvent("G4_2_2", 49, "Journey's End", DateTime.Now);
        var r = CampaignAdvisor.For(data, ev, [], []);
        Assert.NotNull(r);
        Assert.Equal(["a3", "a4"], r!.Here.Select(e => e.Id));
        Assert.Empty(r.Missed);

        Assert.Equal(["a4"], CampaignAdvisor.For(data, ev, [], ["a3"])!.Here.Select(e => e.Id));
        Assert.Null(CampaignAdvisor.For(data, ev, [], ["a3", "a4"]));
    }

    [Fact]
    public void Town_lists_rewards_from_zones_already_passed()
    {
        var data = Sample();
        var town = new AreaEvent("G1_town", 15, "Clearfell Encampment", DateTime.Now);
        var r = CampaignAdvisor.For(data, town, visited: ["G1_3", "G1_town"], done: []);
        Assert.NotNull(r);
        Assert.Equal(["a2"], r!.Here.Select(e => e.Id));
        Assert.Equal(["a1"], r.Missed.Select(e => e.Id));   // not repeated from Here

        // Optional rewards are never nagged about.
        var r2 = CampaignAdvisor.For(data, town, visited: ["G4_2_2"], done: ["a2", "a3"]);
        Assert.Null(r2);
    }

    [Fact]
    public void No_town_nag_outside_towns()
    {
        var data = Sample();
        var field = new AreaEvent("G1_5", 10, "Somewhere", DateTime.Now);
        Assert.Null(CampaignAdvisor.For(data, field, visited: ["G1_3"], done: []));
    }

    [Fact]
    public void Totals_add_amounts_per_type()
    {
        var totals = Sample().Totals(["a1"]).ToDictionary(t => t.Type);
        Assert.Equal((2, 3), (totals["passive"].Done, totals["passive"].Total));
        Assert.Equal((0, 30), (totals["spirit"].Done, totals["spirit"].Total));
    }

    [Fact]
    public void Reminder_card_lists_zone_and_missed_rewards()
    {
        var data = Sample();
        var r = CampaignAdvisor.For(data, new AreaEvent("G1_town", 15, "Clearfell Encampment", DateTime.Now), ["G1_3"], [])!;
        var card = CampaignService.BuildCard(r, thai: false);
        Assert.Equal("Clearfell Encampment", card.Title);
        Assert.Contains(card.Lines, l => l.Text == "+30 Spirit");
        Assert.Contains(card.Lines, l => l.Text.StartsWith("+2 Passive"));
        Assert.Equal("", card.NextStep);
    }

    [Fact]
    public void Watcher_reads_appended_lines_only()
    {
        var dir = Directory.CreateTempSubdirectory();
        var log = Path.Combine(dir.FullName, "Client.txt");
        try
        {
            File.WriteAllLines(log, LogLines[..4]);   // already in the file when the app starts
            using var w = new ClientLogWatcher(() => log);
            var seen = new List<AreaEvent>();
            w.AreaEntered += e => { lock (seen) seen.Add(e); };
            SpinWait.SpinUntil(() => w.Current is not null, 5000);
            Assert.Equal("G4_2_1", w.Current?.AreaId);   // learned from the tail, no event

            File.AppendAllLines(log, LogLines[4..7]);
            SpinWait.SpinUntil(() => { lock (seen) return seen.Count > 0; }, 5000);
            lock (seen)
            {
                Assert.Single(seen);
                Assert.Equal(("G4_2_2", "Journey's End"), (seen[0].AreaId, seen[0].Name));
            }
        }
        finally { dir.Delete(true); }
    }

    // ---- the shipped list ------------------------------------------------------------------

    [Fact]
    public void Shipped_data_is_consistent()
    {
        var types = CampaignData.TypeOrder.ToHashSet();
        var acts = Shipped.Acts.Select(a => a.Id).ToHashSet();
        Assert.Equal(Shipped.Entries.Count, Shipped.Entries.Select(e => e.Id).Distinct().Count());
        foreach (var e in Shipped.Entries)
        {
            Assert.True(acts.Contains(e.Act), $"{e.Id}: unknown act {e.Act}");
            Assert.True(types.Contains(e.Type), $"{e.Id}: unknown type {e.Type}");
            Assert.False(string.IsNullOrWhiteSpace(e.Reward), $"{e.Id}: no reward");
            Assert.False(string.IsNullOrWhiteSpace(e.Area), $"{e.Id}: no area");
            Assert.NotEmpty(e.AreaIds);
            foreach (var a in e.AreaIds)
            {
                Assert.True(Shipped.ActOf(a)?.Id == e.Act, $"{e.Id}: area {a} is not in act {e.Act}");
                Assert.True(Shipped.AreaName(a).Length > 0, $"{e.Id}: no zone name for {a}");
            }
        }
    }

    [Fact]
    public void Shipped_totals_match_the_1_0_guides()
    {
        // Maxroll and EZG (1.0): 12 books x 2 = 24 quest passive points, 100 Spirit.
        var totals = Shipped.Totals([]).ToDictionary(t => t.Type);
        Assert.Equal(24, totals["passive"].Total);
        Assert.Equal(100, totals["spirit"].Total);
        Assert.Equal(2, Shipped.Entries.Count(e => e.Type == "passive" && e.Act == "4"));
    }

    [Fact]
    public void Lettered_zone_variants_match_their_base_zone()
    {
        Assert.Equal("G4_8", CampaignData.BaseId("G4_8b"));
        Assert.Equal("G1_town", CampaignData.BaseId("G1_town"));
        Assert.Equal("G3_10_Airlock", CampaignData.BaseId("G3_10_Airlock"));
        Assert.True(CampaignData.SameArea("G2_3a", "G2_3"));
        Assert.False(CampaignData.SameArea("G2_3", "G2_4"));
        Assert.Equal("Journey's End", Shipped.AreaName("G4_2_2"));
    }

    [Fact]
    public void Reminder_uses_the_data_zone_name_when_the_log_gives_none()
    {
        var r = CampaignAdvisor.For(Shipped, new AreaEvent("G4_2_2", 49, "", DateTime.Now), [], []);
        Assert.NotNull(r);
        Assert.Equal("Journey's End", r!.AreaName);
        Assert.Contains(r.Here, e => e.Id == "a4_omniphobia");
    }

    [Fact]
    public void Missing_means_an_earlier_act_or_a_visited_zone()
    {
        var data = Sample();
        var a1 = data.Entries.Single(e => e.Id == "a1");   // act 1
        var a3 = data.Entries.Single(e => e.Id == "a3");   // act 4, G4_2_2
        var a4 = data.Entries.Single(e => e.Id == "a4");   // act 4, optional

        // In act 4: everything in act 1 is behind us.
        Assert.True(data.IsMissing(a1, "G4_town", [], []));
        Assert.False(data.IsMissing(a1, "G4_town", [], ["a1"]));
        // Same act, zone not entered yet: still ahead.
        Assert.False(data.IsMissing(a3, "G4_town", [], []));
        Assert.True(data.IsMissing(a3, "G4_town", ["G4_2_2"], []));
        // Optional alternatives are never missing.
        Assert.False(data.IsMissing(a4, "G4_town", ["G4_2_2"], []));
        // Back in act 1: act 4 is ahead.
        Assert.False(data.IsMissing(a3, "G1_town", [], []));
    }

    [Fact]
    public void Tattoo_counts_toward_resistances_only_when_resistance_was_picked()
    {
        var tawhoa = Shipped.Entries.Single(e => e.Id == "a4_tawhoa");
        Assert.Equal(2, tawhoa.Choices.Count);
        double Resist(int pick) => Shipped.Totals(["a4_tawhoa"], new Dictionary<string, int> { ["a4_tawhoa"] = pick })
            .Single(t => t.Type == "resist").Done;
        Assert.Equal(5, Resist(0));
        Assert.Equal(0, Resist(1));
    }

    [Fact]
    public void Shipped_choice_rewards_have_options()
    {
        foreach (var id in new[] { "a2_medallion", "a3_venom", "a4_greatwhite", "a4_justice" })
            Assert.True(Shipped.Entries.Single(e => e.Id == id).Choices.Count >= 2, id);
        Assert.Equal(3, Shipped.Entries.Single(e => e.Id == "a3_venom").Choices.Count);
    }
}
