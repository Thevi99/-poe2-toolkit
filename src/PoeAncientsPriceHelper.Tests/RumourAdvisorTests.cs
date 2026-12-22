using PoeAncientsPriceHelper;

namespace PoeAncientsPriceHelper.Tests;

// Uses a snapshot of the Thai community Island Rumours sheet (rumour_sheet_sample.csv).
public class RumourAdvisorTests
{
    private static readonly string Csv = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rumour_sheet_sample.csv"));
    private static readonly RumourRepository Repo = new(RumourCsv.Parse(Csv));

    private static RumourResultRow Row(string ocr) => new(ocr, Repo.Resolve(ocr));

    [Fact]
    public void ParsesKindsAndStripsNameSuffixes()
    {
        var all = RumourCsv.Parse(Csv);
        var fallen = all.Single(e => e.Rumor == "Fallen Stars");
        Assert.Equal("Grand Expedition", fallen.Kind);
        Assert.Equal("S+", fallen.Rating);
        Assert.Contains("ดีสุด", fallen.Note);
        Assert.Contains("Perfect Flux", fallen.Note);   // the free-text remark under the table is attached
        Assert.Equal("Unique Map", all.Single(e => e.Rumor == "A good fellow").Kind);
        Assert.Equal("Boss", all.Single(e => e.Rumor == "Stardrinker").Kind);
        Assert.Equal("Saga", all.Single(e => e.Rumor == "Aldurs").Kind);
        Assert.Equal("Uhtred's Augury,Uhtred's Omen,Uhtred's Exodus", all.Single(e => e.Rumor == "Olroth").Note);
        Assert.DoesNotContain(all, e => e.Rumor.Contains('('));
    }

    [Theory]
    [InlineData("It's dry at least...", "Sloughed Gully")]
    [InlineData("Warm but risky...", "Grazed Praire")]   // alternate wording from the sheet's bracket
    [InlineData("A good fellow...", "Moment of Zen")]
    [InlineData("Somethin' fishy...", "Bleached Shoals")]
    public void ResolvesOnScreenWording(string ocr, string map) => Assert.Equal(map, Repo.Resolve(ocr)!.MapType);

    [Fact]
    public void ScreenshotPanelIsNotWorthIt()
    {
        // The user's screenshot: dry (D), warm but risky (D), good fellow (C) → skip.
        var a = RumourAdvisor.Advise([Row("It's dry at least..."), Row("Warm but risky..."), Row("A good fellow...")], thai: true);
        Assert.Equal(RumourAdvice.Verdict.Skip, a.Kind);
        Assert.Contains("C", a.Headline);
        Assert.NotNull(a.Tip);
    }

    [Fact]
    public void PicksHighestTier()
    {
        var a = RumourAdvisor.Advise([Row("It's dry at least..."), Row("Fallen stars..."), Row("Cold as ice...")], thai: false);
        Assert.Equal(RumourAdvice.Verdict.Go, a.Kind);
        Assert.Equal(new HashSet<int> { 1 }, a.Best);
        Assert.Contains("Fallen Stars", a.Headline);
        Assert.Contains("Moor", a.Detail);
    }

    [Fact]
    public void TiesAreAllMarkedAndUnknownNeverWins()
    {
        var a = RumourAdvisor.Advise([new RumourResultRow("zzz", null), Row("Nothing to drink"), Row("Sulphite!")], thai: false);
        Assert.Equal(new HashSet<int> { 1, 2 }, a.Best);
        Assert.Equal(RumourAdvice.Verdict.None, RumourAdvisor.Advise([new RumourResultRow("zzz", null)], false).Kind);
    }

    // Regenerates the bundled rumours.json from the sheet snapshot when RUMOUR_REGEN points at it.
    [Fact]
    public void RegenerateBundledSnapshot()
    {
        var target = Environment.GetEnvironmentVariable("RUMOUR_REGEN");
        if (string.IsNullOrEmpty(target)) return;
        File.WriteAllText(target, Newtonsoft.Json.JsonConvert.SerializeObject(RumourCsv.Parse(Csv), Newtonsoft.Json.Formatting.Indented));
    }
}
