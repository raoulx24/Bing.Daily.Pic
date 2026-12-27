using System.Text;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core.Tests;

public sealed class PeapixTests : IDisposable
{
    private static readonly Market Gb = Markets.Find("GB")!;

    private readonly TempFolder _cache = new();

    public void Dispose() => _cache.Dispose();

    /// <summary>A month page, as the site makes them.</summary>
    internal static byte[] Page(params (int Id, string Image, string Caption, string Day)[] pictures) => Encoding.UTF8.GetBytes(
        """<a class="nav-link" href="/bing/gb/2013/12">Dec</a><div class="row">""" + string.Join("\n", pictures.Select(p => $"""
            <div class="col-md-6 col-lg-4"><div class="position-relative">
                <a class="d-block aspect-3/2" href="/bing/{p.Id}">
                    <img class="w-100 lazyload" src="/img/blank.gif" data-src="https://img.peapix.com/{p.Image}_640.jpg" />
                    <div class="bg-linear-gradient"></div>
                </a></div>
                <div class="px-2 py-3">
                    <a class="text-body mb-2 d-block text-truncate" href="/bing/{p.Id}">{p.Caption}</a>
                    <div class="image-list__stats"><span class="text-body-tertiary fs-sm">{p.Day}</span></div>
                </div></div>
            """)) + "</div>");

    private const string Details = """
        <h1 class="fs-4">Bears</h1>
        <p class="text-body-secondary fs-sm mb-3">&#169; Matthias Breiter/plainpicture</p>
        <div class="position-relative"><h3>Bears</h3><p>Located on the shores of <b>Hudson Bay</b>.</p></div>
        <div class="tag-list"><a href="/bing/tags/snow">snow</a></div>
        <h4>Related Images</h4><p>Something else</p>
        """;

    private static byte[]? June(string url) =>
        url == "https://peapix.com/bing/gb/2013/06" ? Page((15378, "965", "Rapa River Valley &amp; more ", "June 01"), (15379, "da1a", "Bears", "June 02"))
        : url == "https://peapix.com/bing/15379" ? Encoding.UTF8.GetBytes(Details) : null;

    private PeapixSource Source(FakeHttp http) => new(http.Client(), _cache.Path);

    [Fact]
    public async Task Reads_a_month_and_asks_for_it_only_once_ever()
    {
        var http = new FakeHttp(June);
        var images = await Source(http).GetMonthAsync(Gb, 2013, 6);

        Assert.Equal([("Rapa River Valley & more", new DateOnly(2013, 6, 1)), ("Bears", new DateOnly(2013, 6, 2))], images.Select(i => (i.Caption, i.Date)));
        Assert.Equal("https://img.peapix.com/965.jpg", images[0].Key);

        http.Offline = true;
        Assert.Equal(images, await Source(http).GetMonthAsync(Gb, 2013, 6)); // a new one, as after a restart
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task A_page_that_is_not_understood_is_an_error_and_not_kept()
    {
        var pages = new Queue<byte[]>([
            "<html>all new</html>"u8.ToArray(),
            [.. Page((1, "a", "A", "June 01")), .. """<a href="/bing/2">Another layout</a>"""u8],
            Page((1, "a", "A", "May 31")),
        ]);
        var source = Source(new FakeHttp(_ => pages.Dequeue()));
        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<HttpRequestException>(() => source.GetMonthAsync(Gb, 2013, 6));
        Assert.Empty(Directory.GetFiles(_cache.Path));
    }

    [Fact]
    public async Task Does_not_ask_for_what_it_cannot_have()
    {
        var http = new FakeHttp(_ => null);
        var source = Source(http);
        Assert.Empty(await source.GetMonthAsync(Markets.Global, 2013, 6));
        Assert.Empty(await source.GetMonthAsync(Markets.Find("IT")!, 2022, 2));
        Assert.Empty(await source.GetMonthAsync(Gb, 2024, 5));
        Assert.Empty(http.Requests);
        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetMonthAsync(Markets.Find("IT")!, 2022, 3)); // the 31st is known
    }

    [Theory]
    [InlineData("Royal Pavilion, Brighton, UK - Steve Day/Photolibrary ©", "Royal Pavilion, Brighton, UK", "© Steve Day/Photolibrary")]
    [InlineData("Kratersee – Rheinland-Pfalz – Heinz Wohner / LOOK-foto ©", "Kratersee – Rheinland-Pfalz", "© Heinz Wohner / LOOK-foto")]
    [InlineData("Dunes (© B)", "Dunes", "© B")]
    [InlineData("Jasper National Park, Alberta © Robert Postma/Getty Images ©", "Jasper National Park, Alberta", "© Robert Postma/Getty Images")]
    [InlineData("Snowdonia National Park, Wales ©", "Snowdonia National Park, Wales", null)]
    [InlineData("Étretat - Normandy", "Étretat - Normandy", null)]
    public void The_author_is_split_from_old_captions(string text, string caption, string? copyright) =>
        Assert.Equal((caption, copyright), PeapixSource.SplitCredit(text));

    [Fact]
    public async Task The_page_of_a_picture_adds_copyright_and_description()
    {
        var http = new FakeHttp(June);
        var image = await Source(http).FindAsync(Gb, new DateOnly(2013, 6, 2));
        Assert.Equal(("© Matthias Breiter/plainpicture", "Located on the shores of Hudson Bay."), (image!.Copyright, image.Description));

        // Without that page there is still the picture.
        Assert.Equal((null, "Rapa River Valley & more"), (await Source(http).FindAsync(Gb, new DateOnly(2013, 6, 1))) is { } other ? (other.Description, other.Caption) : default);
        Assert.Null(await Source(http).FindAsync(Gb, new DateOnly(2013, 6, 3)));
    }

    [Fact]
    public void Never_uses_the_blown_up_version()
    {
        static MarketImage On(string date) => new(Gb, DateOnly.Parse(date), "A", null, null, null, null, new Uri("https://img.peapix.com/12.jpg"));
        static IEnumerable<string> Names(IEnumerable<Uri> urls) => urls.Select(u => u.Segments[^1]);
        var (small, large) = (On("2013-06-01"), On("2023-06-01"));

        Assert.Equal(["12.jpg"], Names(ImageDownloader.SaveUrls(small, SaveSize.FullHd)));
        Assert.Equal(["12.jpg"], Names(ImageDownloader.SaveUrls(small, SaveSize.FourK)));
        Assert.Equal(["12_1920.jpg", "12.jpg"], Names(ImageDownloader.SaveUrls(large, SaveSize.FullHd)));
        Assert.Equal(["12.jpg"], Names(ImageDownloader.SaveUrls(large, SaveSize.FourK)));
        Assert.Equal(["12_640.jpg", "12.jpg"], Names(ImageDownloader.DisplayUrls(small, 640)));
        Assert.Equal(["12.jpg"], Names(ImageDownloader.DisplayUrls(small, 2560)));
        Assert.Equal(["12_3840.jpg", "12.jpg"], Names(ImageDownloader.DisplayUrls(large, 2560)));
        Assert.Equal("https://peapix.com/bing/gb/2013/06", PeapixSource.PageOf(small).AbsoluteUri);
    }

    [Fact]
    public async Task Fills_only_the_days_that_the_archive_does_not_have()
    {
        var http = new FakeHttp(url =>
            url.EndsWith("/GB-en.2024.json") ? """[{"title":"Archive","date":"2024-04-02","bing_url":"https://bing.com/th?id=OHR.B_EN-GB1_UHD.jpg"}]"""u8.ToArray()
            : url == "https://peapix.com/bing/gb/2024/04" ? Page((1, "a", "Peapix 1", "April 01"), (2, "b", "Peapix 2", "April 02")) : June(url));
        var catalog = new DayCatalog(new BingSource(http.Client()), new ArchiveSource(http.Client(), _cache.Path), Source(http), new FakeClock(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero)));

        var (images, failure) = await catalog.GetMonthAsync(Gb, 2024, 4);
        Assert.Null(failure);
        Assert.Equal(["Peapix 1", "Archive"], images.Select(i => i.Caption));

        Assert.Equal(2, (await catalog.GetMonthAsync(Gb, 2013, 6)).Images.Count);
        Assert.StartsWith("Located", (await catalog.FindAsync(Gb, new DateOnly(2013, 6, 2)))!.Description);
        var day = await catalog.GetDayAsync(new DateOnly(2013, 6, 2));
        Assert.Equal("GB", Assert.Single(day.Images).Market.Code);
        Assert.Contains(day.Failures, f => f.Market.Code == "DE"); // its page is missing here
        Assert.DoesNotContain(day.Failures, f => f.Market.Code is "GB" or "IN" or "GLOBAL");
        Assert.DoesNotContain(http.Requests, r => r.EndsWith("/GB-en.2013.json"));
    }

    [Fact]
    public async Task Pictures_of_the_us_get_a_small_copy_when_the_captions_agree()
    {
        var http = new FakeHttp(url =>
            url.EndsWith("/US-en.2013.json") ? """[{"title":"Silk moth (Actias) on a pine","date":"2013-06-01","url":"https://bing.npanuhin.me/1.jpg"},{"title":"Something else","date":"2013-06-02","url":"https://bing.npanuhin.me/2.jpg"}]"""u8.ToArray()
            : url == "https://peapix.com/bing/us/2013/06" ? Page((1, "a", "Silk moth", "June 01"), (2, "b", "Bears", "June 02"), (3, "c", "Not in the archive", "June 03")) : null);
        var catalog = new DayCatalog(new BingSource(http.Client()), new ArchiveSource(http.Client(), _cache.Path), Source(http), new FakeClock(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero)));

        var (images, _) = await catalog.GetMonthAsync(Markets.Find("US")!, 2013, 6);
        Assert.Equal(["https://img.peapix.com/a_640.jpg", "https://bing.npanuhin.me/2.jpg", "https://img.peapix.com/c_640.jpg"], images.Select(i => ImageDownloader.DisplayUrls(i, 640).First().AbsoluteUri));
        Assert.Equal("https://bing.npanuhin.me/1.jpg", ImageDownloader.SaveUrls(images[0], SaveSize.FullHd).Single().AbsoluteUri);

        // Without the small copies nothing is missing.
        var offline = new DayCatalog(new BingSource(http.Client()), new ArchiveSource(http.Client(), _cache.Path), new PeapixSource(new FakeHttp(_ => null).Client(), _cache.File("other")), new FakeClock(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero)));
        Assert.Equal((2, null), await offline.GetMonthAsync(Markets.Find("US")!, 2013, 6) is var (kept, failure) ? (kept.Count, failure) : default);
    }

    [Fact]
    public void The_history_knows_where_a_picture_came_from()
    {
        using var library = new PictureLibrary(_cache.File("test.db"));
        var id = library.Resolve(new Matching.Fingerprint(1, 2, 3, 4)).PictureId;
        library.RecordAppearance(new MarketImage(Gb, new DateOnly(2013, 6, 1), "A", null, null, null, null, new Uri("https://img.peapix.com/12.jpg")), id);
        Assert.True(PeapixSource.IsFrom(Assert.Single(library.GetAppearances(id))));
    }
}
