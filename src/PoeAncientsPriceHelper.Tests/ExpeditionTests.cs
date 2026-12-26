using PoeAncientsPriceHelper.Crafting;
using PoeAncientsPriceHelper.Market;

namespace PoeAncientsPriceHelper.Tests;

public class ExpeditionTests
{
    private static readonly CraftData Craft = CraftData.FromJson(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Crafting", CraftData.FileName)))!;

    private static readonly ExpeditionData Data = ExpeditionData.FromJson(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Crafting", ExpeditionData.FileName)))!;

    // Built from the 1.0 Expedition Tablet mod pool (poe2db) in the advanced-copy layout of a real tablet.
    private const string ExpeditionTablet = """
        Item Class: Tablet
        Rarity: Magic
        Breeding Expedition Tablet of Remnants
        --------
        Item Level: 81
        --------
        { Implicit Modifier }
        Adds a Kalguuran Expedition to a Map
        10 uses remaining
        --------
        { Prefix Modifier "Breeding" (Tier: 1) }
        7(5-7)% increased Pack Size in Map
        { Suffix Modifier "of Remnants" (Tier: 1) }
        Expeditions have +35(30-40)% Surpassing chance to contain an additional Verisium Remnant
        --------
        Can be used in a personal Map Device to add modifiers to a Map.
        """;

    [Fact]
    public void Data_loads_with_goals_runes_and_items()
    {
        Assert.Equal("1.0.1", Data.GameVersion);
        Assert.Equal(3, Data.Goals.Count);
        Assert.True(Data.Runes.Count >= 30);
        Assert.Equal(4, Data.RemnantSlots.Count);
        Assert.All(Data.Goals, g =>
        {
            Assert.NotEmpty(g.Steps);
            Assert.Equal(g.Steps.Length, g.StepsTh.Length);
        });
    }

    [Fact]
    public void Every_goal_points_at_an_existing_craft_plan()
    {
        foreach (var g in Data.Goals)
            Assert.Contains(Craft.Strategies, s => s.Id == g.Strategy);
    }

    [Fact]
    public void Runes_have_unique_ids_known_tiers_and_thai_text()
    {
        Assert.Equal(Data.Runes.Count, Data.Runes.Select(r => r.Id).Distinct().Count());
        Assert.All(Data.Runes, r =>
        {
            Assert.Contains(r.Tier, new[] { "good", "neutral", "danger" });
            Assert.False(string.IsNullOrWhiteSpace(r.Th));
        });
        // The suggested never-take set is only dangerous runes.
        Assert.All(Data.Runes.Where(r => r.Suggest), r => Assert.Equal("danger", r.Tier));
        Assert.Contains(Data.Runes, r => r.Suggest);
    }

    [Fact]
    public void Every_bundled_rumour_has_a_note()
    {
        var repo = RumourRepository.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, RumourRepository.BundledFileName)));
        var missing = repo.Entries.Where(e => Data.RumourNote(e.Rumor, thai: false).Length == 0).Select(e => e.Rumor).ToList();
        Assert.True(missing.Count == 0, "rumours without a note: " + string.Join(", ", missing));
        Assert.Contains("10-rune", Data.RumourNote("Fallen Stars", thai: false));
        Assert.Contains("Remnant", Data.RumourNote("Fallen stars...", thai: true));
        Assert.Equal("Item rarity and a hidden boss.", Data.RumourNote("Sulphite!", thai: false));
    }

    [Theory]
    [InlineData("Perfect Flux", "flux")]
    [InlineData("Chilling Flux", "flux")]
    [InlineData("Thaumaturgic Flux (Level 20)", "flux")]
    [InlineData("Celestial Alloy", "alloy")]
    [InlineData("The Runefather's Alloy", "alloy")]
    [InlineData("Revered Starlit Ore", "ore")]
    [InlineData("Olroth's Crest of the Sun", "crest")]
    [InlineData("Liquid Verisium", "verisium")]
    [InlineData("Exceptional Verisium", "verisium")]
    [InlineData("Expedition Logbook", "logbook")]
    public void Price_board_items_get_a_source_note(string name, string kind)
    {
        Assert.Equal(kind, Data.InfoFor(name)?.Kind);
        Assert.Contains("20", Data.InfoFor("Perfect Flux")!.Text);   // the specific entry wins over the generic Flux one
    }

    [Fact]
    public void Price_board_keeps_expedition_and_verisium_sorted_by_value()
    {
        static MarketQuote Q(string name, string type, decimal div) =>
            new(name, name, name, type, type, null, div, div * 300, div * 20, 0, null, [], true);
        var snap = new MarketSnapshot("Test", [
            Q("Expedition Logbook", "Expedition", 0.07m),
            Q("Divine Orb", "Currency", 1m),
            Q("Perfect Flux", "Expedition", 26m),
            Q("Celestial Alloy", "Verisium", 0.6m),
        ], 300, 20, DateTime.UtcNow);

        var board = Data.PriceBoard(snap);
        Assert.Equal(new[] { "Perfect Flux", "Celestial Alloy", "Expedition Logbook" }, board.Select(b => b.Quote.Name));
        Assert.Empty(Data.PriceBoard(null));
    }

    [Fact]
    public void Expedition_tablet_mods_have_ranges()
    {
        foreach (var id in new[] { "te_remnants", "te_twins", "te_runic_mod", "te_logbooks", "te_runic_markers", "te_monster_rarity" })
            Assert.Equal(2, Craft.ById(id)!.Range.Length);
        Assert.Equal("30–40%", ExpeditionView.RangeText(Craft.ById("te_remnants")!));
        Assert.Equal("1–2", ExpeditionView.RangeText(Craft.ById("te_ancient_evil")!));
    }

    [Fact]
    public void Tablet_check_reports_roll_quality()
    {
        var e = new WaystoneEvaluator(Craft).Evaluate(ItemText.Parse(ExpeditionTablet)!, "expedition_juice", []);
        var remnants = e.Mods.Single(m => m.Def?.Id == "te_remnants");
        var pack = e.Mods.Single(m => m.Def?.Id == "t_pack_size");
        Assert.Equal(50, RollQuality.Of(remnants));
        Assert.Equal(100, RollQuality.Of(pack));
        Assert.Contains("roll 50%", CraftService.ModNote(remnants, thai: false));
        Assert.Contains("โรล 100%", CraftService.ModNote(pack, thai: true));
        Assert.Equal(Verdict.Good, remnants.Verdict);
    }

    [Fact]
    public void Roll_quality_ignores_values_far_outside_the_range()
    {
        var def = new ModDef { Id = "x", Text = "#% increased Pack Size in Map", Range = [5, 7] };
        var line = new ModLine("25% increased Pack Size in Map", AffixKind.Prefix, "Breeding", 1);
        Assert.Null(RollQuality.Of(new ModVerdict(line, def, Verdict.Neutral)));
        Assert.Null(RollQuality.Of(new ModVerdict(line, new ModDef { Text = "x" }, Verdict.Neutral)));
    }

    [Theory]
    [InlineData("S+", 0)]
    [InlineData("a", 3)]
    [InlineData("F", 8)]
    [InlineData("?", 9)]
    [InlineData("S+ (RNG)", 0)]
    public void Rating_rank_orders_best_first(string rating, int rank) =>
        Assert.Equal(rank, ExpeditionView.RatingRank(rating));
}
