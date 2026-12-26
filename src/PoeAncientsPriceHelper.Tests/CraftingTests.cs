using PoeAncientsPriceHelper.Crafting;

namespace PoeAncientsPriceHelper.Tests;

// Item texts are real PoE 2 1.0 clipboard copies (Ctrl+Alt+C and Ctrl+C).
public class CraftingTests
{
    private static readonly CraftData Data = CraftData.FromJson(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Crafting", CraftData.FileName)))!;

    private const string CorruptedT15 = """
        Item Class: Waystones
        Rarity: Rare
        Secluded Order
        Waystone (Tier 15)
        --------
        Monster Level: 79
        Revives Available: 0 (augmented)
        Item Rarity: +30% (augmented)
        Pack Size: +22% (augmented)
        Monster Rarity: +41% (augmented)
        Monster Effectiveness: +13% (augmented)
        Waystone Drop Chance: +115% (augmented)
        --------
        Item Level: 82
        --------
        { Prefix Modifier "Profane" (Tier: 1) }
        Monsters deal 17(15-19)% of Damage as Extra Chaos
        { Prefix Modifier "Venomous" (Tier: 1) }
        Monsters have 28(27-33)% chance to Poison on Hit
        { Prefix Modifier "Tough" (Tier: 1) }
        22(20-25)% more Monster Life
        { Prefix Modifier "Puncturing" (Tier: 1) }
        Monsters have 19(15-20)% chance to inflict Bleeding on Hit
        { Suffix Modifier "of Obstruction" (Tier: 1) }
        Monsters take 29(26-30)% reduced Extra Damage from Critical Hits
        { Suffix Modifier "of Slowing" (Tier: 1) }
        Players are periodically Cursed with Temporal Chains — Unscalable Value
        { Suffix Modifier "of Drought" (Tier: 1) }
        Players gain 34(35-30)% reduced Flask Charges
        { Suffix Modifier "of Smothering" (Tier: 1) }
        Players have 40(40-36)% less Recovery Rate of Life and Energy Shield
        --------
        Can be used in a Map Device, allowing you to enter a Map. Waystones can only be used once.
        --------
        Corrupted
        """;

    private const string PlainRare = """
        Item Class: Waystones
        Rarity: Rare
        Stained Panorama
        Waystone (Tier 1)
        --------
        Monster Level: 65
        Revives Available: 1
        Item Rarity: +22%
        Pack Size: +7%
        Monster Rarity: +41%
        Waystone Drop Chance: +60%
        --------
        Item Level: 67
        --------
        12% more Monster Life
        Monsters take 18% reduced Extra Damage from Critical Hits
        Monsters have 14% chance to Poison on Hit
        25% less effect of Curses on Monsters
        Players have 15% less Cooldown Recovery Rate
        """;

    private const string MagicT15 = """
        Item Class: Waystones
        Rarity: Magic
        Impacting Waystone (Tier 15) of Enfeebling
        --------
        Revives Available: 4 (augmented)
        Monster Effectiveness: +29% (augmented)
        Waystone Drop Chance: +35% (augmented)
        --------
        Item Level: 81
        --------
        { Prefix Modifier "Impacting" (Tier: 1) }
        Monsters have 97(90-100)% increased Stun Buildup
        { Suffix Modifier "of Enfeebling" (Tier: 1) }
        Players are periodically Cursed with Enfeeble — Unscalable Value
        --------
        Can be used in a Map Device, allowing you to enter a Map. Waystones can only be used once.
        """;

    private const string NormalT11 = """
        Item Class: Waystones
        Rarity: Normal
        Waystone (Tier 11)
        --------
        Monster Level: 75
        Revives Available: 5
        --------
        Item Level: 79
        --------
        Can be used in a Map Device, allowing you to enter a Map. Waystones can only be used once.
        """;

    private const string RitualTablet = """
        Item Class: Tablet
        Rarity: Rare
        Celestial Judgment
        Ritual Tablet
        --------
        Item Level: 80
        --------
        { Implicit Modifier }
        Adds Ritual Altars to a Map
        10 uses remaining
        --------
        { Prefix Modifier "Crystallised" (Tier: 1) }
        Map contains an additional Essence — Unscalable Value
        { Prefix Modifier "Collector's" (Tier: 1) }
        8(8-12)% increased Rarity of Items found in Map
        { Suffix Modifier "of Devotion" (Tier: 1) }
        Deferring Favours at Ritual Altars in Map costs 30(30-20)% reduced Tribute
        { Suffix Modifier "of the Dogma" (Tier: 1) }
        Rerolling Favours at Ritual Altars in Map costs 27(30-20)% reduced Tribute
        --------
        Can be used in a personal Map Device to add modifiers to a Map.
        """;

    private const string PlainBreachTablet = """
        Item Class: Tablet
        Rarity: Magic
        Gilded Breach Tablet of Shrines
        --------
        Item Level: 80
        --------
        Adds an Otherworldy Breach to a Map (implicit)
        4 uses remaining (implicit)
        --------
        27% increased Gold found in Map (Gold Piles)
        Map has 75% increased chance to contain Shrines
        --------
        Corrupted
        """;

    private static CraftEvaluation Eval(string text, string plan = "general", params string[] blocked) =>
        new WaystoneEvaluator(Data).Evaluate(ItemText.Parse(text)!, plan, blocked);

    [Fact]
    public void ParsesAdvancedCorruptedWaystone()
    {
        var item = ItemText.Parse(CorruptedT15)!;
        Assert.True(item.IsWaystone);
        Assert.Equal(RarityKind.Rare, item.RarityKind);
        Assert.Equal("Secluded Order", item.Name);
        Assert.Equal(15, item.Tier);
        Assert.Equal(82, item.ItemLevel);
        Assert.True(item.Corrupted);
        Assert.True(item.Advanced);
        Assert.Equal(22m, item.Number("Pack Size"));
        Assert.Equal(8, item.Mods.Count);
        Assert.Equal(AffixKind.Prefix, item.Mods[0].Affix);
        Assert.Equal("Profane", item.Mods[0].AffixName);
        Assert.Equal("Monsters deal 17% of Damage as Extra Chaos", item.Mods[0].Text);
        Assert.Equal("Players are periodically Cursed with Temporal Chains", item.Mods[5].Text);
        Assert.Equal("Players gain 34% reduced Flask Charges", item.Mods[6].Text);   // reversed range stripped
    }

    [Theory]
    [InlineData(nameof(CorruptedT15))]
    [InlineData(nameof(PlainRare))]
    [InlineData(nameof(MagicT15))]
    [InlineData(nameof(RitualTablet))]
    [InlineData(nameof(PlainBreachTablet))]
    public void EveryRealModIsInTheCatalog(string fixture)
    {
        var text = (string)typeof(CraftingTests).GetField(fixture, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var e = Eval(text);
        Assert.DoesNotContain(e.Mods, m => m.Verdict == Verdict.Unknown);
    }

    [Fact]
    public void BrickModsAreDangerAndBlockedListWins()
    {
        var e = Eval(CorruptedT15);
        Assert.True(e.Runnable);
        Assert.Equal(Verdict.Danger, e.Mods.Single(m => m.Def!.Id == "w_flask_charges").Verdict);
        Assert.Equal(Verdict.Danger, e.Mods.Single(m => m.Def!.Id == "w_temporal_chains").Verdict);

        var blocked = Eval(CorruptedT15, "general", "w_less_recovery");
        Assert.False(blocked.Runnable);
        Assert.Equal("✖", blocked.Grade);
        Assert.Equal(1, blocked.BlockedCount);
        Assert.Null(blocked.Next.CurrencyKey);   // corrupted: nothing can fix it
    }

    [Fact]
    public void PlainCopyWithoutAffixesStillMatches()
    {
        var e = Eval(PlainRare);
        Assert.Equal(5, e.Mods.Count);
        Assert.Equal(1, ItemText.Parse(PlainRare)!.Tier);
        Assert.Contains(e.Mods, m => m.Def?.Id == "w_curse_effect");
    }

    [Fact]
    public void MagicNameCarriesTheTier()
    {
        var item = ItemText.Parse(MagicT15)!;
        Assert.Equal(15, item.Tier);
        Assert.Equal(RarityKind.Magic, item.RarityKind);
        Assert.Equal("regal", Eval(MagicT15).Next.CurrencyKey);
    }

    [Fact]
    public void AdvisorFollowsTheTierRecipe()
    {
        Assert.Equal("alchemy", Eval(NormalT11).Next.CurrencyKey);
        var low = NormalT11.Replace("Tier 11", "Tier 3");
        Assert.Equal("transmute", Eval(low).Next.CurrencyKey);
        // T1 rare with 5 mods: below the exalt tier → just run it.
        Assert.Null(Eval(PlainRare).Next.CurrencyKey);
    }

    [Fact]
    public void ExaltsT15RareUpToFiveMods()
    {
        // Uncorrupted 4-mod T15 → exalt.
        var four = string.Join('\n', CorruptedT15.Split('\n').Where(l => !l.Contains("Corrupted")).Take(23)) +
                   "\n--------\nCan be used in a Map Device, allowing you to enter a Map. Waystones can only be used once.";
        var e = Eval(four);
        Assert.Equal(4, e.Mods.Count);
        Assert.Equal("exalt", e.Next.CurrencyKey);
    }

    [Fact]
    public void ContinuationLinesFoldIntoOneMod()
    {
        const string text = """
            Item Class: Waystones
            Rarity: Magic
            Destructive Waystone (Tier 15)
            --------
            Revives Available: 5 (augmented)
            Pack Size: +9% (augmented)
            --------
            Item Level: 81
            --------
            Monsters have 220% increased Critical Hit Chance
            Monsters have +23% Critical Damage Bonus
            """;
        var e = Eval(text);
        Assert.Single(e.Mods);
        Assert.Equal("w_crit", e.Mods[0].Def!.Id);
    }

    [Fact]
    public void TabletsParseAndScoreForTheirPlan()
    {
        var item = ItemText.Parse(RitualTablet)!;
        Assert.True(item.IsTablet);
        Assert.Equal("Ritual Tablet", item.BaseType);
        Assert.Equal(80, item.ItemLevel);
        Assert.Equal(4, Eval(RitualTablet).Mods.Count);   // implicit lines skipped
        Assert.True(Eval(RitualTablet, "ritual").Score > Eval(RitualTablet, "breach").Score);
        Assert.Equal(Verdict.Good, Eval(RitualTablet, "ritual").Mods.Single(m => m.Def!.Id == "tr_defer_cost").Verdict);

        var breach = Eval(PlainBreachTablet);
        Assert.Equal(2, breach.Mods.Count);
        Assert.True(breach.Item.Corrupted);
    }

    [Fact]
    public void ExpeditionGrandPrefersRarity()
    {
        // Same map, different plans: Grand Expedition weights rarity, Ritual weights pack size.
        var rarityMap = PlainRare.Replace("Item Rarity: +22%", "Item Rarity: +60%").Replace("Pack Size: +7%", "Pack Size: +5%");
        var packMap = PlainRare.Replace("Item Rarity: +22%", "Item Rarity: +5%").Replace("Pack Size: +7%", "Pack Size: +40%");
        Assert.True(Eval(rarityMap, "expedition_grand").Score > Eval(packMap, "expedition_grand").Score);
        Assert.True(Eval(packMap, "ritual").Score > Eval(rarityMap, "ritual").Score);
    }

    [Theory]
    [InlineData(0, 5, 1)]
    [InlineData(2, 4, 1)]
    [InlineData(4, 2, 2)]
    [InlineData(5, 1, 2)]
    [InlineData(6, 0, 3)]
    [InlineData(8, 0, 3)]
    public void RevivesAndTabletSlots(int mods, int revives, int slots)
    {
        Assert.Equal(revives, WaystoneEvaluator.Revives(mods));
        Assert.Equal(slots, WaystoneEvaluator.TabletSlots(mods));
    }

    [Fact]
    public void RejectsNonItemsAndOtherClasses()
    {
        Assert.Null(ItemText.Parse("hello world"));
        Assert.Null(ItemText.Parse(""));
        var ring = ItemText.Parse("Item Class: Rings\nRarity: Rare\nDoom Loop\nRuby Ring\n--------\nItem Level: 80\n--------\n+30% to Fire Resistance")!;
        Assert.False(ring.IsWaystone || ring.IsTablet);
    }

    [Fact]
    public void EveryPlanReferencesKnownMods()
    {
        var ids = Data.Mods.Select(m => m.Id).ToHashSet();
        foreach (var s in Data.Strategies)
            foreach (var id in s.AvoidMods.Concat(s.WantMods).Concat(s.TabletMods))
                Assert.True(ids.Contains(id), $"{s.Id} → {id}");
        Assert.Contains(Data.Strategies, s => s.Id.StartsWith("expedition"));
    }
}
