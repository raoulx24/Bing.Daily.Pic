using System.Text;
using BingDaily.App.ViewModels;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core.Tests;

public sealed class DayScreenTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    private readonly TempFolder _data = new();
    private readonly TempFolder _pictures = new();
    private readonly PictureLibrary _library;
    private readonly FakeHttp _http;
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly DayScreenViewModel _screen;

    /// <summary>GB and DE show picture 1 every day; US shows picture 2, but has nothing on the 25th.</summary>
    public DayScreenTests()
    {
        _library = new PictureLibrary(_data.File("test.db"));
        _http = new FakeHttp(url =>
        {
            if (url.Contains("HPImageArchive"))
                return "{}"u8.ToArray();
            foreach (var (key, seed) in new[] { ("GB-en", 1), ("DE-de", 1), ("US-en", 2) })
            {
                if (url.EndsWith($"/{key}.2026.json"))
                    return Encoding.UTF8.GetBytes("[" + string.Join(",", new[] { 23, 24, 25, 26 }.Where(d => seed == 1 || d != 25).Select(d =>
                        $$"""{"title":"{{key}} {{d}}","date":"2026-12-{{d}}","bing_url":"https://bing.com/th?id=OHR.{{key}}{{d}}_UHD.jpg","url":"https://bing.npanuhin.me/{{key}}.jpg"}""")) + "]");
                if (url.Contains("OHR." + key))
                    return TestPictures.Create(seed, 640, 360);
            }
            return url.EndsWith(".json") ? "[]"u8.ToArray() : null;
        });
        var catalog = new DayCatalog(new BingSource(_http.Client()), new ArchiveSource(_http.Client(), _data.Path, _clock), new PeapixSource(_http.Client(), _data.Path), _clock);
        var downloader = new ImageDownloader(_http.Client());
        _screen = new DayScreenViewModel(new DayService(catalog, downloader, _library), catalog, _library,
            new PictureSaver(_library, downloader, _pictures.Path), _pictures.Path, _clock);
    }

    public void Dispose()
    {
        _library.Dispose();
        _data.Dispose();
        _pictures.Dispose();
    }

    [Fact]
    public void Global_picture_comes_first_then_by_first_country()
    {
        var status = _library.GetStatus(_library.Resolve(new Matching.Fingerprint(1, 2, 3, 4)).PictureId);
        DayPicture Picture(params string[] markets) =>
            new(status, markets.Select(m => TestPictures.Image(m, "2026-12-25", "OHR." + m)).ToList(), []);

        var ordered = DayScreenViewModel.InDisplayOrder([Picture("GB", "DE"), Picture("US", "GLOBAL"), Picture("IN", "CN"), Picture("BR"), Picture("JP")]);
        Assert.Equal(["US,GLOBAL", "BR", "IN,CN", "GB,DE", "JP"], ordered.Select(p => string.Join(",", p.Images.Select(i => i.Market.Code))));
        Assert.Equal(["GLOBAL", "CA", "GB", "US"], Markets.InDisplayOrder([Markets.Find("US")!, Markets.Find("GB")!, Markets.Global, Markets.Find("CA")!]).Select(m => m.Code));
    }

    [Fact]
    public async Task Starts_with_today_and_what_is_already_in_the_folder()
    {
        File.WriteAllBytes(_pictures.File("2026.12.20 RO.Old.jpg"), TestPictures.Create(1));
        await _screen.StartAsync();

        var picture = Assert.Single(_screen.Pictures);
        Assert.Equal(("DE  GB", "Have it: 20 Dec 2026 GLOBAL"), (picture.Countries, picture.OwnedText));
        Assert.False(picture.SaveCommand.CanExecute(null));
        Assert.Contains("Not published yet: Global, United States", _screen.Note);
        Assert.False(_screen.HasProblem || _screen.IsLoading);
        Assert.Equal(Enumerable.Range(0, 15).Select(i => Today.AddDays(-i)), _screen.RecentDays.Select(d => d.Date));
        Assert.Equal(1, _screen.RecentDays.Single(d => d.Date == new DateOnly(2026, 12, 20)).SavedCount);
        Assert.Equal(Today, _screen.RecentDays.Single(d => d.IsCurrent).Date);
    }

    [Fact]
    public async Task Cannot_go_beyond_today()
    {
        await _screen.StartAsync();
        Assert.False(_screen.NextDayCommand.CanExecute(null));
        await _screen.PreviousDayCommand.ExecuteAsync(null);
        Assert.Equal((new DateOnly(2026, 12, 24), 2), (_screen.Date, _screen.Pictures.Count));
        Assert.True(_screen.NextDayCommand.CanExecute(null));
        await _screen.GoToAsync(new DateOnly(2030, 1, 1));
        Assert.Equal(Today, _screen.Date);
    }

    [Fact]
    public async Task The_daily_screen_goes_back_as_far_as_bing_and_others_to_2010()
    {
        var clock = new FakeClock(_clock.Now);
        var downloader = new ImageDownloader(_http.Client());
        var catalog = new DayCatalog(new BingSource(_http.Client()), new ArchiveSource(_http.Client(), _data.Path, clock), new PeapixSource(_http.Client(), _data.Path), clock);
        var daily = new DayScreenViewModel(new DayService(catalog, downloader, _library), catalog, _library,
            new PictureSaver(_library, downloader, _pictures.Path), _pictures.Path, clock, onlyRecent: true);
        await daily.StartAsync();
        await daily.GoToAsync(new DateOnly(2013, 6, 1));
        Assert.Equal((new DateOnly(2026, 12, 11), false), (daily.Date, daily.PreviousDayCommand.CanExecute(null)));
        Assert.Equal(daily.RecentDays[^1].Date, daily.Date);

        clock.Now += TimeSpan.FromDays(1); // the day on screen is now too old
        await daily.ResumeAsync();
        Assert.Equal((new DateOnly(2026, 12, 12), daily.RecentDays[^1].Date), (daily.Date, daily.Date));

        await _screen.GoToAsync(new DateOnly(2000, 1, 1));
        Assert.Equal(DayScreenViewModel.FirstDay, _screen.Date);
    }

    [Fact]
    public async Task Saving_the_selection_marks_pictures_and_day()
    {
        await _screen.GoToAsync(new DateOnly(2026, 12, 24));
        _screen.Selected = _screen.Pictures.ToList();
        Assert.True(_screen.HasSeveralSelected && _screen.HasUnsaved);
        await _screen.SaveSelectedCommand.ExecuteAsync(null);

        Assert.All(_screen.Pictures, p => Assert.True(p.IsOwned && !p.HasError));
        Assert.False(_screen.HasUnsaved);
        Assert.Equal(2, Directory.GetFiles(_pictures.Path, "*.jpg").Length);
        Assert.Equal(2, _screen.RecentDays.Single(d => d.IsCurrent).SavedCount);
    }

    [Fact]
    public async Task Asks_about_another_crop_and_then_has_the_picture()
    {
        File.WriteAllBytes(_pictures.File("2020.01.01 US.Wider.jpg"), TestPictures.Create(5));
        var http = new FakeHttp(url =>
            url.EndsWith("/GB-en.2026.json") ? """[{"title":"Tight","date":"2026-12-25","bing_url":"https://bing.com/th?id=OHR.Tight_UHD.jpg"}]"""u8.ToArray()
            : url.Contains("HPImageArchive") ? "{}"u8.ToArray() : url.EndsWith(".json") ? "[]"u8.ToArray()
            : url.Contains("OHR.Tight") ? TestPictures.Crop(TestPictures.Create(5, 960, 540), 0.1f, 0.05f, 0.8f) : null);
        using var data = new TempFolder();
        var catalog = new DayCatalog(new BingSource(http.Client()), new ArchiveSource(http.Client(), data.Path, _clock), new PeapixSource(http.Client(), data.Path), _clock);
        var downloader = new ImageDownloader(http.Client());
        using var crops = new CropFinder(_library, _pictures.Path, data.File("previews.db"));
        var screen = new DayScreenViewModel(new DayService(catalog, downloader, _library, crops), catalog, _library,
            new PictureSaver(_library, downloader, _pictures.Path), _pictures.Path, _clock);

        await screen.StartAsync();
        var picture = Assert.Single(screen.Pictures);
        Assert.True(picture is { HasSimilar: true, IsOwned: false });

        await screen.AnswerSimilarAsync(picture, isSame: true);
        picture = Assert.Single(screen.Pictures);
        Assert.True(picture is { HasSimilar: false, IsOwned: true });
    }

    [Fact]
    public async Task A_rejected_picture_is_dimmed_on_other_days_too_until_undone()
    {
        await _screen.StartAsync();
        _screen.Pictures[0].ToggleRejectedCommand.Execute(null);
        await _screen.GoToAsync(new DateOnly(2026, 12, 23));

        var picture = _screen.Pictures.Single(p => p.Countries.Contains("GB"));
        Assert.True(picture.IsRejected && picture.ImageOpacity < 1);
        picture.ToggleRejectedCommand.Execute(null);
        Assert.False(picture.IsRejected);
    }

    [Fact]
    public async Task A_failed_save_is_reported_and_can_be_repeated()
    {
        await _screen.StartAsync();
        _http.Offline = true;
        await _screen.Pictures[0].SaveCommand.ExecuteAsync(null);
        Assert.True(_screen.Pictures[0].HasError);

        _http.Offline = false;
        await _screen.Pictures[0].SaveCommand.ExecuteAsync(null);
        Assert.True(_screen.Pictures[0] is { HasError: false, IsOwned: true });
    }

    [Fact]
    public async Task Being_offline_is_explained()
    {
        _http.Offline = true;
        await _screen.StartAsync();
        Assert.Empty(_screen.Pictures);
        Assert.Contains("online", _screen.Problem);
    }

    [Fact]
    public Task Only_the_last_requested_day_is_shown() => UiThread.Run(async () =>
    {
        await _screen.StartAsync();
        for (var i = 0; i < 50; i++)
        {
            await Task.WhenAll(_screen.GoToAsync(new DateOnly(2026, 12, 23)), _screen.GoToAsync(new DateOnly(2026, 12, 24)), _screen.GoToAsync(Today));
            Assert.Equal(Today, _screen.Date);
            Assert.Equal("GB-en 25", Assert.Single(_screen.Pictures).Caption);
            Assert.False(_screen.IsLoading);
        }
    });

    [Fact]
    public Task Can_browse_on_while_a_day_is_loading() => UiThread.Run(async () =>
    {
        await _screen.StartAsync();
        var first = _screen.PreviousDayCommand.ExecuteAsync(null);
        Assert.True(_screen.PreviousDayCommand.CanExecute(null));
        await Task.WhenAll(first, _screen.PreviousDayCommand.ExecuteAsync(null));
        Assert.Equal(new DateOnly(2026, 12, 23), _screen.Date);
        Assert.Equal(2, _screen.Pictures.Count);
    });

    [Fact]
    public async Task Coming_back_notices_a_new_day_and_deleted_files()
    {
        await _screen.StartAsync();
        await _screen.Pictures[0].SaveCommand.ExecuteAsync(null);
        File.Delete(Assert.Single(Directory.GetFiles(_pictures.Path)));
        await _screen.ResumeAsync();
        Assert.False(_screen.Pictures[0].IsOwned);

        _clock.Now += TimeSpan.FromDays(1);
        await _screen.ResumeAsync();
        Assert.Equal(new DateOnly(2026, 12, 26), _screen.Date);
        Assert.Equal(_screen.Date, _screen.RecentDays[0].Date);
    }

    [Fact]
    public async Task Similar_picture_is_asked_about_once()
    {
        // Something known that differs from today's picture by 30 bits: too far to be sure, too near to ignore.
        var print = Matching.PictureInspector.Inspect(TestPictures.Create(1, 640, 360)).Fingerprint;
        var known = _library.Resolve(print with { A = print.A ^ 0x3FFFFFFF }).PictureId;
        _library.PutFile(new LibraryFile("known.jpg", 1, DateTime.UtcNow, 1, 1, null, null), known);

        await _screen.GoToAsync(Today);
        Assert.True(_screen.Pictures[0] is { HasSimilar: true, IsOwned: false });
        Assert.Equal("known.jpg", _screen.Pictures[0].SimilarCaption);
        await _screen.AnswerSimilarAsync(_screen.Pictures[0], isSame: true);
        Assert.True(_screen.Pictures[0] is { HasSimilar: false, IsOwned: true });
    }
}
