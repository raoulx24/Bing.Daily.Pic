using System.Text;
using BingDaily.Core.Sources;

namespace BingDaily.Core.Tests;

public class SourceTests
{
    private static readonly Market Gb = Markets.Find("GB")!;

    [Theory]
    [InlineData("202612250000", "GB", "2026-12-25")]
    [InlineData("202612242300", "DE", "2026-12-25")]
    [InlineData("202612241500", "JP", "2026-12-25")]
    [InlineData("202612241830", "IN", "2026-12-25")]
    [InlineData("202612240300", "BR", "2026-12-24")]
    [InlineData("202612240800", "GLOBAL", "2026-12-24")]
    [InlineData("202607010700", "US", "2026-07-01")]
    // The day US clocks change: the old app put this one on 7 March.
    [InlineData("202603080700", "US", "2026-03-08")]
    [InlineData("202603080800", "US", "2026-03-08")]
    public void Date_is_the_local_day_of_the_market(string start, string market, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), BingSource.LocalDate(start, Markets.Find(market)!));

    [Theory]
    [InlineData("Globes in Salzburg (© A/Getty Images)", "Globes in Salzburg", "© A/Getty Images")]
    [InlineData("Dunes (Erg Chebbi), Morocco (© B)", "Dunes (Erg Chebbi), Morocco", "© B")]
    [InlineData("冬のトナカイ （© C）", "冬のトナカイ", "© C")]
    [InlineData("No author", "No author", null)]
    public void Copyright_is_split_from_the_caption(string text, string caption, string? copyright) =>
        Assert.Equal((caption, copyright), BingSource.SplitCopyright(text));

    [Fact]
    public async Task Bing_pages_are_joined_without_the_overlapping_day()
    {
        static string Entry(int day) =>
            $$"""{"fullstartdate":"202612{{day}}0000","urlbase":"/th?id=OHR.P{{day}}_EN-GB1","copyright":"Day {{day}} (© X)","title":"Info"}""";
        var http = new FakeHttp(url => Json("""{"images":[""" + string.Join(",",
            (url.Contains("idx=0") ? Enumerable.Range(18, 8) : Enumerable.Range(11, 8)).Select(Entry)) + "]}"));

        var images = await new BingSource(http.Client()).GetRecentAsync(Gb);

        Assert.Equal(15, images.Count);
        Assert.Equal(new DateOnly(2026, 12, 25), images[0].Date);
        Assert.Equal(("OHR.P25_EN-GB1", "Day 25", (string?)null), (images[0].BingId, images[0].Caption, images[0].Headline));
    }

    [Fact]
    public async Task Pictures_of_another_market_are_not_accepted()
    {
        var http = new FakeHttp(_ => Json("""
            {"images":[{"fullstartdate":"202612240800","urlbase":"/th?id=OHR.A_EN-IN1","copyright":"India"},
                       {"fullstartdate":"202612230800","urlbase":"/th?id=OHR.B_ROW1","copyright":"Global"}]}
            """));
        Assert.Equal("Global", Assert.Single(await new BingSource(http.Client()).GetRecentAsync(Markets.Global)).Caption);
    }

    [Fact]
    public async Task Archive_entries_are_read_with_and_without_a_bing_id()
    {
        using var folder = new TempFolder();
        var http = new FakeHttp(_ => Json("""
            [{"title":"Fur seal","caption":null,"copyright":"© X","description":"","date":"2025-03-10","bing_url":null,"url":"https://bing.npanuhin.me/a.jpg"},
             {"title":"Reindeer","caption":"Merry Christmas!","date":"2025-12-25","bing_url":"https://bing.com/th?id=OHR.Little_EN-GB37_UHD.jpg","url":"https://bing.npanuhin.me/b.jpg"},
             {"title":"No image at all","date":"2025-12-26","bing_url":null,"url":null}]
            """));

        var images = await Archive(http, folder, out _).GetYearAsync(Gb, 2025);

        Assert.Equal(2, images.Count);
        Assert.Equal("https://bing.npanuhin.me/a.jpg", images[0].Key);
        Assert.Equal(("OHR.Little_EN-GB37", "Reindeer", "Merry Christmas!"), (images[1].Key, images[1].Caption, images[1].Headline));
    }

    [Fact]
    public async Task Archive_uses_the_cached_file_and_survives_being_offline()
    {
        using var folder = new TempFolder();
        var http = new FakeHttp(_ => Json("""[{"title":"A","date":"2026-01-01","bing_url":null,"url":"https://bing.npanuhin.me/a.jpg"}]"""));
        var archive = Archive(http, folder, out var clock);

        await archive.GetYearAsync(Gb, 2026);
        await archive.GetYearAsync(Gb, 2026);
        Assert.Single(http.Requests);

        clock.Now += TimeSpan.FromDays(2);
        http.Offline = true;
        Assert.Single(await archive.GetYearAsync(Gb, 2026));
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task Archive_has_nothing_for_years_before_it_started()
    {
        using var folder = new TempFolder();
        Assert.Empty(await Archive(new FakeHttp(_ => null), folder, out _).GetYearAsync(Gb, 2015));
    }

    [Fact]
    public async Task Archive_does_not_cache_a_broken_answer()
    {
        using var folder = new TempFolder();
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            Archive(new FakeHttp(_ => Json("<html>oops")), folder, out _).GetYearAsync(Gb, 2025));
        Assert.Empty(Directory.GetFiles(folder.Path));
    }

    [Fact]
    public async Task Being_offline_is_reported_per_market_instead_of_failing()
    {
        using var folder = new TempFolder();
        var http = new FakeHttp(_ => null) { Offline = true };
        var archive = Archive(http, folder, out var clock);
        var day = await new DayCatalog(new BingSource(http.Client()), archive, new PeapixSource(http.Client(), folder.Path), clock).GetDayAsync(new DateOnly(2026, 12, 25));

        Assert.Empty(day.Images);
        Assert.Equal(Markets.All.Count, day.Failures.Count);
    }

    [Fact]
    public async Task Older_days_do_not_bother_bing()
    {
        using var folder = new TempFolder();
        var http = new FakeHttp(_ => Json("[]"));
        var archive = Archive(http, folder, out var clock);
        await new DayCatalog(new BingSource(http.Client()), archive, new PeapixSource(http.Client(), folder.Path), clock).GetDayAsync(new DateOnly(2026, 11, 1));

        Assert.All(http.Requests, r => Assert.StartsWith("https://bing.npanuhin.me/", r));
    }

    private static ArchiveSource Archive(FakeHttp http, TempFolder folder, out FakeClock clock)
    {
        clock = new FakeClock(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
        return new ArchiveSource(http.Client(), folder.Path, clock);
    }

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);
}
