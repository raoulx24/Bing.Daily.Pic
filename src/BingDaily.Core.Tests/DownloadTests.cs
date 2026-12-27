using System.Text;
using BingDaily.App.ViewModels;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core.Tests;

public sealed class DownloadTests : IDisposable
{
    private static readonly DateOnly November = new(2026, 11, 1);

    private readonly TempFolder _data = new();
    private readonly TempFolder _pictures = new();
    private readonly TempFolder _bin = new();
    private readonly PictureLibrary _library;
    private readonly CropFinder _crops;
    private readonly PictureSaver _saver;
    private readonly FakeHttp _http;
    private readonly HashSet<int> _broken = [];
    private readonly DownloadScreenViewModel _screen;
    private (int From, int To)? _swap;
    private bool _wrongThread;
    private Action<string> _onImage = _ => { };

    /// <summary>GLOBAL shows pictures 1 to 5 from 1 Nov 2026 on; GB shows 2 on 1 Nov and 9 on 2 Nov; the US has picture 7 on 3 May 2012.</summary>
    public DownloadTests()
    {
        _library = new PictureLibrary(_data.File("test.db"));
        _http = new FakeHttp(url =>
        {
            if (url.Contains("HPImageArchive"))
                return "{}"u8.ToArray();
            if (url.EndsWith("/ROW-en.2026.json"))
                return Entries("ROW", "2026-11-0", [1, 2, 3, 4, 5]);
            if (url.EndsWith("/GB-en.2026.json"))
                return Entries("GB", "2026-11-0", [2, 9]);
            if (url.EndsWith("/US-en.2012.json"))
                return Entries("US", "2012-05-0", [7]);
            if (url == "https://peapix.com/bing/de/2012/05" || url == "https://peapix.com/bing/gb/2012/05")
                return PeapixTests.Page((1, "77", "Picture 7 again", "May 04"), (2, "88", "Picture 8", "May 05"));
            if (url.StartsWith("https://img.peapix.com/"))
                return url.Contains("_640") ? TestPictures.Create(url.Contains("/77") ? 7 : 8, 640, 342) : TestPictures.Create(url.Contains("/77") ? 7 : 8, 958, 512);
            for (var seed = 1; seed <= 9; seed++)
            {
                if (!url.Contains($"_P{seed}_"))
                    continue;
                _onImage(url);
                var isSmall = url.Contains("w=") && !url.Contains("w=1920");
                return _broken.Contains(seed) && !isSmall ? null : isSmall ? TestPictures.Create(seed, 640, 360) : TestPictures.Create(seed == _swap?.From ? _swap.Value.To : seed, 960, 540);
            }
            return url.EndsWith(".json") ? "[]"u8.ToArray() : null;
        });
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
        var catalog = new DayCatalog(new BingSource(_http.Client()), new ArchiveSource(_http.Client(), _data.Path, clock), new PeapixSource(_http.Client(), _data.Path), clock);
        var downloader = new ImageDownloader(_http.Client());
        _crops = new CropFinder(_library, _pictures.Path, _data.File("previews.db"));
        var days = new DayService(catalog, downloader, _library, _crops);
        _saver = new PictureSaver(_library, downloader, _pictures.Path);
        _screen = new DownloadScreenViewModel(new BulkPlanner(catalog, days, _library, clock), new MonthOverview(catalog, days, _library, _data.File("checked.json"), clock),
            new BulkSaver(_library, _saver, _pictures.Path, path => File.Move(path, _bin.File(Path.GetFileName(path)))), days, _library, _saver,
            new SaveSizeViewModel(_saver, new SettingsStore(AppSettings.Load(_data.File("settings.json")), _data.File("settings.json"))), _pictures.Path, clock);

        static byte[] Entries(string market, string date, int[] seeds) => Encoding.UTF8.GetBytes("[" + string.Join(",", seeds.Select((seed, i) =>
            $$"""{"title":"{{market}} caption {{seed}}","description":"","date":"{{date}}{{i + 1}}","bing_url":"https://bing.com/th?id=OHR.{{market}}_P{{seed}}_1_UHD.jpg","url":"https://bing.npanuhin.me/x.jpg"}""")) + "]");
    }

    public void Dispose()
    {
        _crops.Dispose();
        _library.Dispose();
        foreach (var folder in (TempFolder[])[_data, _pictures, _bin])
            folder.Dispose();
    }

    [Fact]
    public Task Finds_what_is_missing_each_picture_once_and_saves_nothing_yet() => UiThread.Run(async () =>
    {
        Write("2026.11.01 GLOBAL.One.jpg", TestPictures.Create(1, 960, 540));
        await SearchAsync("GLOBAL", "GB");

        Assert.Equal(["ROW caption 5", "ROW caption 4", "ROW caption 3", "ROW caption 2", "GB caption 9"], _screen.Items.OrderBy(i => i.Picture.Caption.StartsWith("GB")).Select(i => i.Picture.Caption));
        Assert.Equal(["GLOBAL", "GB"], _screen.Items.Single(i => i.Picture.Caption == "ROW caption 2").Found.Images.Select(i => i.Market.Code));
        Assert.StartsWith("5 missing · 1 you have already", _screen.Message);
        Assert.Equal("Download 5 (about 2 MB)", _screen.DownloadText);
        Assert.Single(Files);
    });

    [Fact]
    public Task Downloads_the_ticked_ones_and_can_undo_that_without_touching_others() => UiThread.Run(async () =>
    {
        Write("2026.11.01 GLOBAL.One.jpg", TestPictures.Create(1, 960, 540));
        await SearchAsync("GLOBAL");
        _screen.Items.Single(i => i.Picture.Caption == "ROW caption 3").IsChosen = false;
        await _screen.DownloadAsync();

        Assert.Equal(["2026.11.01 GLOBAL.One.jpg", "2026.11.02 GLOBAL.ROW caption 2.jpg", "2026.11.04 GLOBAL.ROW caption 4.jpg", "2026.11.05 GLOBAL.ROW caption 5.jpg"], Files);
        Assert.Equal("Saved 3 of 3.", _screen.Message);
        Assert.Equal((false, true, "Undo last download (3)"), (_screen.CanDownload, _screen.CanUndo, _screen.UndoText));

        await _screen.UndoAsync();
        Assert.Equal(["2026.11.01 GLOBAL.One.jpg"], Files);
        Assert.Equal(3, Directory.GetFiles(_bin.Path).Length);
        Assert.False(_screen.CanUndo);
        Assert.Equal(3, _screen.Items.Count(i => i.IsWanted)); // could be downloaded again
    });

    [Fact]
    public Task Can_be_stopped_and_goes_on_with_the_rest() => UiThread.Run(async () =>
    {
        await SearchAsync("GLOBAL");
        var count = 0;
        _onImage = _ =>
        {
            if (Interlocked.Increment(ref count) == 2)
                _screen.Stop();
        };
        await _screen.DownloadAsync();
        Assert.InRange(Files.Count, 0, 4);
        Assert.Contains("Stopped", _screen.Message);
        Assert.True(_screen.CanDownload);
        Assert.Empty(Directory.GetFiles(_pictures.Path, "*.part"));

        await _screen.DownloadAsync();
        Assert.Equal(5, Files.Count);
        Assert.False(_screen.CanDownload);
    });

    [Fact]
    public Task A_picture_that_cannot_be_loaded_is_marked_and_the_others_are_saved() => UiThread.Run(async () =>
    {
        await SearchAsync("GLOBAL");
        _broken.Add(3);
        await _screen.DownloadAsync();
        Assert.Equal(4, Files.Count);
        Assert.StartsWith("Saved 4 of 5. 1 could not", _screen.Message);
        var failed = _screen.Items.Single(i => i.Picture.Caption == "ROW caption 3");
        Assert.Equal("Not there any more (404)", failed.Problem);
        Assert.Contains("(404): https://", failed.ProblemDetails);
        Assert.Contains("(Not there any more (404))", _screen.Message);

        _broken.Clear();
        await _screen.DownloadAsync();
        Assert.Equal((5, "Saved 1 of 1."), (Files.Count, _screen.Message));
    });

    [Fact]
    public Task Only_empty_days_and_rejected_ones() => UiThread.Run(async () =>
    {
        Write("2026.11.02 DE.Something else.jpg", TestPictures.Create(50, 960, 540));
        await SearchAsync("GLOBAL");
        _library.SetRejected(_screen.Items.Single(i => i.Picture.Caption == "ROW caption 4").Picture.PictureId, DateTimeOffset.Now);

        _screen.OnlyEmptyDays = true;
        await SearchAsync("GLOBAL");
        Assert.Equal(["ROW caption 5", "ROW caption 3", "ROW caption 1"], _screen.Items.Select(i => i.Picture.Caption));
        Assert.Contains("1 rejected", _screen.Message);
        _screen.IncludeRejected = true;
        await SearchAsync("GLOBAL");
        Assert.Equal(4, _screen.Items.Count);
    });

    [Fact]
    public Task Another_crop_of_a_saved_picture_waits_for_the_answer() => UiThread.Run(async () =>
    {
        Write("2025.01.01 GB.Two.jpg", TestPictures.Crop(TestPictures.Create(2), 0.05f, 0.12f, 0.8f));
        Write("2025.01.02 GB.Three.jpg", TestPictures.Crop(TestPictures.Create(3), 0.05f, 0.12f, 0.8f));
        await SearchAsync("GLOBAL");
        var unsure = _screen.Items.Where(i => i.Picture.HasSimilar).ToList();
        Assert.Equal(["ROW caption 3", "ROW caption 2"], unsure.Select(i => i.Picture.Caption));
        Assert.All(unsure, i => Assert.False(i.IsWanted));

        // Later hides the question, but the picture still waits.
        var picture = unsure[0].Picture;
        Assert.Equal((true, false), (picture.AsksSimilar, picture.IsSimilarForLater));
        Assert.NotEmpty(picture.SimilarUrls);
        picture.AskSimilar(isLater: true);
        Assert.Equal((false, true, false), (picture.AsksSimilar, picture.IsSimilarForLater, unsure[0].IsWanted));
        picture.AskSimilar(isLater: false);
        Assert.True(picture.AsksSimilar);

        await _screen.AnswerSimilarAsync(unsure[0], isSame: true);
        await _screen.AnswerSimilarAsync(unsure[1], isSame: false);
        Assert.Equal(["ROW caption 5", "ROW caption 4", "ROW caption 2", "ROW caption 1"], _screen.Items.Where(i => i.IsWanted).Select(i => i.Picture.Caption));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task One_answer_can_be_given_for_all_that_remain(bool isSame) => UiThread.Run(async () =>
    {
        foreach (var seed in new[] { 2, 3, 4 })
            Write($"2025.01.0{seed} GB.Known {seed}.jpg", TestPictures.Crop(TestPictures.Create(seed), 0.05f, 0.12f, 0.8f));
        await SearchAsync("GLOBAL");
        Assert.Equal((true, "3 to compare"), (_screen.CanAnswerAll, _screen.UnsureText));
        await _screen.AnswerSimilarAsync(_screen.Items.Single(i => i.Picture.Caption == "ROW caption 4"), !isSame);
        _screen.Items.Single(i => i.Picture.Caption == "ROW caption 2").Picture.AskSimilar(isLater: true); // counts as remaining

        await _screen.AnswerAllSimilarAsync(isSame, _ => Task.FromResult(false));
        Assert.Equal("2 to compare", _screen.UnsureText);
        await _screen.AnswerAllSimilarAsync(isSame, question =>
        {
            Assert.StartsWith("2 pictures will count as", question);
            return Task.FromResult(true);
        });
        Assert.False(_screen.HasUnsure);
        Assert.Equal(isSame ? "2 pictures marked as the same." : "2 pictures marked as different.", _screen.Message);
        Assert.Equal(isSame ? [5, 4, 1] : [5, 3, 2, 1], _screen.Items.Where(i => i.IsWanted).Select(i => i.Found.Images[0].Date.Day));

        await _screen.SearchAsync(_ => Task.FromResult(true)); // and it is remembered
        Assert.False(_screen.HasUnsure);
        Assert.Equal(isSame ? 3 : 4, _screen.Items.Count);
        Assert.False(_wrongThread);
    });

    [Fact]
    public Task Stopping_leaves_the_rest_for_an_answer() => UiThread.Run(async () =>
    {
        Write("2025.01.01 GB.Two.jpg", TestPictures.Crop(TestPictures.Create(2), 0.05f, 0.12f, 0.8f));
        await SearchAsync("GLOBAL");
        await _screen.AnswerAllSimilarAsync(true, _ =>
        {
            _screen.Stop();
            return Task.FromResult(true);
        });
        Assert.Equal((true, "Stopped. The others still wait for an answer."), (_screen.CanAnswerAll, _screen.Message));
    });

    [Fact]
    public Task The_list_can_be_sorted() => UiThread.Run(async () =>
    {
        Write("2025.01.01 GB.Two.jpg", TestPictures.Crop(TestPictures.Create(2), 0.05f, 0.12f, 0.8f));
        await SearchAsync("GLOBAL");
        Assert.Equal([5, 4, 3, 2, 1], Days());
        _screen.Sort = DownloadSort.LookalikesFirst;
        Assert.Equal([2, 5, 4, 3, 1], Days());
        _screen.Sort = DownloadSort.Oldest;
        Assert.Equal([1, 2, 3, 4, 5], Days());
        await _screen.SearchAsync(_ => Task.FromResult(true));
        Assert.Equal([1, 2, 3, 4, 5], Days()); // stays
        _screen.Items[0].IsChosen = false;
        Assert.StartsWith("Download 3 ", _screen.DownloadText);

        IEnumerable<int> Days() => _screen.Items.Select(i => i.Found.Images[0].Date.Day);
    });

    [Fact]
    public Task The_answer_counts_at_once_also_during_a_download() => UiThread.Run(async () =>
    {
        Write("2025.01.01 GB.Two.jpg", TestPictures.Crop(TestPictures.Create(2), 0.05f, 0.12f, 0.8f));
        await SearchAsync("GLOBAL");
        var unsure = _screen.Items.Single(i => i.Picture.HasSimilar);
        var download = _screen.DownloadAsync();
        Assert.True(_screen.IsBusy);

        var answer = _screen.AnswerSimilarAsync(unsure, isSame: false);
        Assert.False(unsure.Picture.HasSimilar); // before looking for yet another one, which takes a while
        Assert.True(unsure.IsWanted);
        await answer;
        await download;
        Assert.True(unsure.IsWanted);
        Assert.Equal("Download 1 (about 1 MB)", _screen.DownloadText);
        await _screen.DownloadAsync();
        Assert.Equal(6, Files.Count);
    });

    [Fact]
    public Task One_answer_is_enough_however_many_others_look_similar() => UiThread.Run(async () =>
    {
        var print = Matching.PictureInspector.Inspect(TestPictures.Create(2, 640, 360)).Fingerprint;
        foreach (var bits in new[] { 28, 32, 36, 40 })
        {
            var known = _library.Resolve(print with { A = print.A ^ (ulong.MaxValue >> (64 - bits / 2)), B = print.B ^ ulong.MaxValue >> (64 - bits / 2) << (bits - 28) * 2 }).PictureId;
            _library.PutFile(new LibraryFile($"known {bits}.jpg", 1, DateTime.UtcNow, 1, 1, null, null), known);
        }
        Assert.True(_library.GetFiles().Count >= 2);
        _screen.Open(November, Markets.Global);
        await _screen.SearchAsync(_ => Task.FromResult(true));
        var item = Assert.Single(_screen.Items, i => i.Picture.HasSimilar);

        await _screen.AnswerSimilarAsync(item, isSame: false);
        Assert.False(item.Picture.HasSimilar);
        Assert.True(item.IsWanted);
        await _screen.SearchAsync(_ => Task.FromResult(true)); // and it is remembered
        Assert.DoesNotContain(_screen.Items, i => i.Picture.HasSimilar);
    });

    [Theory]
    [InlineData(50, false)] // looks different in detail
    [InlineData(2, true)] // the same in another cut
    public Task Is_only_asked_when_the_details_agree_too(int seed, bool isAsked) => UiThread.Run(async () =>
    {
        // A fingerprint that is not clearly different, as dark pictures have.
        var print = Matching.PictureInspector.Inspect(TestPictures.Create(2, 640, 360)).Fingerprint;
        Write("known.jpg", TestPictures.Crop(TestPictures.Create(seed), 0.01f, 0.01f, 0.97f));
        var known = _library.Resolve(print with { A = print.A ^ 0x3FFFFFFF }).PictureId;
        _library.PutFile(new LibraryFile("known.jpg", 1, DateTime.UtcNow, 1920, 1080, null, null), known);

        _screen.Open(November, Markets.Global);
        await _screen.SearchAsync(_ => Task.FromResult(true));
        var item = _screen.Items.Single(i => i.Picture.Caption == "ROW caption 2");
        Assert.Equal((isAsked, !isAsked), (item.Picture.HasSimilar, item.IsWanted));
        Assert.Equal(!isAsked, _library.AreDifferent(known, item.Picture.PictureId));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a dummy that Bing delivers instead
    public Task A_large_version_with_a_slightly_other_fingerprint_is_accepted_if_the_details_agree(bool isSame) => UiThread.Run(async () =>
    {
        await SearchAsync("GLOBAL");
        var item = _screen.Items.Single(i => i.Picture.Caption == "ROW caption 3");
        _screen.ChooseAll(false);
        item.IsChosen = true;
        // As if the small version had looked like this.
        var small = Matching.PictureInspector.Inspect(TestPictures.Create(isSame ? 3 : 4, 960, 540)).Fingerprint;
        var shifted = small with { A = small.A ^ 0x3FFFFFFF };
        var picture = _library.Resolve(shifted).PictureId;
        var image = item.Found.Images[0];
        _library.RememberFingerprint(image.Key, shifted);
        if (!isSame)
            _swap = (3, 4);

        if (isSame)
        {
            Assert.False(_library.IsPicture(picture, small));
            Assert.Equal(960, (await _saver.SaveAsync(picture, [image])).Width);
            Assert.True(_library.IsPicture(picture, small)); // so it is recognised when the folder is read again
        }
        else
        {
            await Assert.ThrowsAsync<PictureUnavailableException>(() => _saver.SaveAsync(picture, [image]));
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_dark_picture_whose_small_version_has_quite_another_fingerprint_is_recognised_by_its_details(bool isOwned) => UiThread.Run(async () =>
    {
        if (isOwned)
            Write("2018.07.27 DE.Eclipse.jpg", TestPictures.Create(3, 960, 540));
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        // Noise in black areas, as measured on an eclipse: 69 bits, more than between many different pictures.
        var full = Matching.PictureInspector.Inspect(TestPictures.Create(3, 960, 540)).Fingerprint;
        var noisy = full with { A = ~full.A, B = full.B ^ 0xFFFF };
        var image = TestPictures.Image("GLOBAL", "2026-11-03", "OHR.ROW_P3_1");
        _library.RememberFingerprint(image.Key, noisy);
        var picture = _library.Resolve(noisy).PictureId;
        Assert.False(_library.IsPicture(picture, full, Matching.Fingerprint.UnsureLimit));

        var (file, isNew) = await _saver.SaveOnceAsync(picture, [image]);
        Assert.Equal(!isOwned, isNew);
        Assert.Single(Files);
        Assert.Equal(isOwned, file.Path == "2018.07.27 DE.Eclipse.jpg");
        Assert.True(_library.GetStatus(picture).IsOwned);
        Assert.True(_library.IsPicture(picture, full)); // so it is not missing again
    });

    [Fact]
    public Task Old_months_have_other_countries_too_and_a_shared_picture_once() => UiThread.Run(async () =>
    {
        _screen.Open(new DateOnly(2012, 5, 1), Markets.Global);
        Assert.Equal("Known only from later on: Global since April 2024.", _screen.Hint);
        Assert.Equal(["Global (since 2024)", "Germany", "India (since 2018)"], _screen.Countries.Where(c => c.Market.Code is "GLOBAL" or "DE" or "IN").Select(c => c.Text));
        await SearchOldAsync("GB", "US", "DE", "IN");

        Assert.Equal(["Picture 8", "Picture 7 again"], _screen.Items.Select(i => i.Picture.Caption));
        Assert.Equal(["GB", "US", "DE"], _screen.Items[1].Found.Images.Select(i => i.Market.Code));
        Assert.Equal("https://peapix.com/bing/gb/2012/05", _screen.Items[0].Picture.SourcePage?.AbsoluteUri);
        Assert.DoesNotContain(_http.Requests, r => r.Contains("/in/") || r.EndsWith("/GB-en.2012.json"));
        // The small versions are enough to look at them.
        Assert.Equal(2, _http.Requests.Count(r => r.StartsWith("https://img.peapix.com/")));

        await _screen.DownloadAsync();
        Assert.Equal(["2012.05.04 GB.Picture 7 again.jpg", "2012.05.05 GB.Picture 8.jpg"], Files);
        Assert.All(_library.GetFiles(), f => Assert.Equal(958, f.Width));
    });

    [Fact]
    public Task The_overview_counts_what_is_missing_in_months_that_were_checked() => UiThread.Run(async () =>
    {
        Write("2025.01.01 US.Seven.jpg", TestPictures.Create(7, 960, 540));
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        _screen.Open(new DateOnly(2012, 5, 1), Markets.Find("DE")!);
        await _screen.RefreshOverviewAsync();
        var may = Month(2012, 5);
        Assert.Equal(("?", true), (may.Text, _screen.ShowsOverview));
        Assert.Equal((2026, 2010), (_screen.Overview[0].Year, _screen.Overview[^1].Year));

        Assert.Equal((true, "May 2012: not checked yet", "Download…"), (may.IsSelected, _screen.OverviewSummary, _screen.DownloadMonthsText));
        await _screen.SearchAsync(_ => Task.FromResult(true));
        Assert.Equal((false, "May 2012, 1 missing"), (_screen.ShowsOverview, _screen.Title));
        Assert.Equal("Picture 8", Assert.Single(_screen.Items).Picture.Caption);
        await _screen.RefreshOverviewAsync();
        Assert.Equal(("1", "May 2012: 1 missing"), (may.Text, may.Explanation));
        Assert.True(_screen.GoBack());
        Assert.Equal((true, "Download many", ""), (_screen.ShowsOverview, _screen.Title, _screen.Message));
        Assert.False(_screen.GoBack()); // leaves the page

        // Another country is counted together with the first, a shared picture once.
        _screen.Countries.Single(c => c.Market.Code == "GB").IsChosen = true;
        await _screen.RefreshOverviewAsync();
        Assert.Equal("?", may.Text);
        _screen.SelectAllMonths();
        await _screen.CheckAsync(_ => Task.FromResult(true));
        Assert.Equal("1", may.Text);
        Assert.Equal("?", Month(2012, 6).Text); // its page is missing here
        Assert.Contains("could not be checked", _screen.Message);

        _library.SetRejected(_screen.Items[0].Picture.PictureId, DateTimeOffset.Now);
        await _screen.RefreshOverviewAsync();
        Assert.Equal("✓", may.Text);

        // Nothing is known of the time before the first picture.
        _screen.ChooseCountries(all: false);
        _screen.Countries.Single(c => c.Market == Markets.Global).IsChosen = true;
        await _screen.RefreshOverviewAsync();
        Assert.False(may.Exists);
        Assert.Equal("?", Month(2024, 4).Text);
        Assert.False(_wrongThread);
    });

    [Fact]
    public Task Checking_can_be_declined_and_stopped() => UiThread.Run(async () =>
    {
        _screen.Open(November, Markets.Global);
        _screen.ChooseCountries(all: true);
        _screen.SelectAllMonths();
        var before = _http.Requests.Count;
        await _screen.CheckAsync(question =>
        {
            Assert.Contains("You can stop at any time", question);
            return Task.FromResult(false);
        });
        Assert.Equal((before, ""), (_http.Requests.Count, _screen.Message));

        await _screen.CheckAsync(_ =>
        {
            _screen.Stop();
            return Task.FromResult(true);
        });
        Assert.StartsWith("Stopped", _screen.Message);
        Assert.True(_screen.CanCheck);
    });

    [Fact]
    public async Task What_was_checked_is_remembered_but_not_for_a_month_that_goes_on()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
        var http = new FakeHttp(url => url.EndsWith("/GB-en.2026.json")
            ? """[{"title":"A","date":"2026-11-01","bing_url":"https://bing.com/th?id=OHR.A_1_UHD.jpg"},{"title":"B","date":"2026-12-01","bing_url":"https://bing.com/th?id=OHR.B_1_UHD.jpg"}]"""u8.ToArray()
            : url.Contains("HPImageArchive") ? "{}"u8.ToArray() : url.Contains("OHR.") ? TestPictures.Create(url.Contains("OHR.A") ? 1 : 2, 640, 360) : null);
        var catalog = new DayCatalog(new BingSource(http.Client()), new ArchiveSource(http.Client(), _data.Path, clock), new PeapixSource(http.Client(), _data.Path), clock);
        MonthOverview Create() => new(catalog, new DayService(catalog, new ImageDownloader(http.Client()), _library), _library, _data.File("months.json"), clock);
        Market[] gb = [Markets.Find("GB")!];
        var december = new DateOnly(2026, 12, 1);

        var overview = Create();
        Assert.Equal((0, 0), (await overview.CheckAsync(gb, November), await overview.CheckAsync(gb, december)));
        var requests = http.Requests.Count;
        Assert.Equal(0, await overview.CheckAsync(gb, december));
        Assert.Equal(requests, http.Requests.Count);
        Assert.Equal([new MonthCount(1, 0), new MonthCount(1, 0)], overview.Count(gb, November, december).Values);
        Assert.Equal([new MonthCount(1, 0), new MonthCount(1, 1)], Create().Count(gb, November, december).Values); // after a restart
        clock.Now += TimeSpan.FromDays(1);
        Assert.Equal(1, overview.Count(gb, december, december)[december].Unchecked);
    }

    private OverviewMonthViewModel Month(int year, int month) => _screen.Overview.Single(y => y.Year == year).Months[month - 1];

    private Task SearchOldAsync(params string[] countries)
    {
        foreach (var choice in _screen.Countries)
            choice.IsChosen = countries.Contains(choice.Market.Code);
        return _screen.SearchAsync(_ => Task.FromResult(true));
    }

    [Fact]
    public Task Being_offline_ends_the_download_with_an_explanation() => UiThread.Run(async () =>
    {
        await SearchAsync("GLOBAL");
        _http.Offline = true;
        await _screen.DownloadAsync();
        Assert.Empty(Files);
        Assert.StartsWith("Saved 0 of 5. 5 could not", _screen.Message);
        Assert.True(_screen.CanDownload);
    });

    [Fact]
    public Task Selects_a_month_a_year_or_everything_in_between() => UiThread.Run(async () =>
    {
        _screen.Open(November, Markets.Global);
        await _screen.RefreshOverviewAsync();
        Assert.Equal((November, November, "November 2026"), (_screen.From, _screen.To, _screen.PeriodText));
        _screen.SelectMonths(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 1), extend: true);
        Assert.Equal("September 2026 to November 2026", _screen.PeriodText);
        Assert.Equal([9, 10, 11], _screen.Overview.SelectMany(y => y.Months).Where(m => m.IsSelected).Select(m => m.Month.Month));
        Assert.Equal("Check 3 months", _screen.CheckText);
        _screen.SelectMonths(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1), extend: true); // from the first one again
        Assert.Equal("November 2026 to December 2026", _screen.PeriodText);

        _screen.SelectYear(2025);
        Assert.Equal((new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 1), "2025"), (_screen.From, _screen.To, _screen.PeriodText));
        _screen.SelectYear(2026, extend: true);
        Assert.Equal("January 2025 to December 2026", _screen.PeriodText);
        _screen.SelectYear(2012);
        Assert.Equal((false, false, false), (_screen.CanCheck, _screen.CanShowPictures, _screen.CanDownloadMonths)); // Global is not known then
        _screen.SelectAllMonths();
        Assert.Equal((new DateOnly(2010, 1, 1), new DateOnly(2026, 12, 1), false), (_screen.From, _screen.To, _screen.HasSelection));
        Assert.DoesNotContain(_screen.Overview.SelectMany(y => y.Months), m => m.IsSelected);
        Assert.Equal("Check 33 months", _screen.CheckText); // since April 2024
    });

    [Fact]
    public Task Downloads_selected_months_from_the_overview_after_asking() => UiThread.Run(async () =>
    {
        Write("2025.01.01 GB.Two.jpg", TestPictures.Crop(TestPictures.Create(2), 0.05f, 0.12f, 0.8f));
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        _screen.Open(November, Markets.Global);
        await _screen.CheckAsync(_ => Task.FromResult(true));
        Assert.Equal(("Download 4…", "Compare 1…", "November 2026: 5 missing, 1 to compare first"), (_screen.DownloadMonthsText, _screen.CompareText, _screen.OverviewSummary));
        var requests = _http.Requests.Count;

        var question = "";
        await _screen.DownloadMonthsAsync(_ => throw new InvalidOperationException("Too small to ask"), q => Answer(q, false));
        Assert.Equal("November 2026: 4 pictures, about 1 MB. 1 looks like a picture you know and is left out: Show pictures lets you compare.", question);
        Assert.Equal((1, "", true), (Files.Count, _screen.Message, _screen.ShowsOverview));
        Assert.Equal(requests, _http.Requests.Count); // the check has found out everything

        await _screen.DownloadMonthsAsync(_ => Task.FromResult(true), q => Answer(q, true));
        Assert.Equal(5, Files.Count);
        Assert.StartsWith("Saved 4 of 4. 1 looks like", _screen.Message);
        Assert.True(_screen.ShowsOverview);
        await _screen.RefreshOverviewAsync();
        Assert.Equal(("1", "November 2026: 1 missing, 1 to compare"), (Month(2026, 11).Text, Month(2026, 11).Explanation));
        Assert.Equal((false, true), (_screen.CanDownloadMonths, _screen.HasUnsureInMonths)); // it would do nothing

        // When that is not known before, it leads to the question.
        _library.RememberSimilar(_screen.Items.Single(i => i.Picture.HasSimilar).Picture.PictureId, null);
        await _screen.RefreshOverviewAsync();
        Assert.Equal("Download 1…", _screen.DownloadMonthsText);
        await _screen.DownloadMonthsAsync(_ => Task.FromResult(true), _ => throw new InvalidOperationException("Nothing to ask"));
        Assert.Equal((false, "Nothing to download yet: this one looks like a picture you know. Say Same or Diff first."), (_screen.ShowsOverview, _screen.Message));

        await _screen.AnswerAllSimilarAsync(isSame: false, _ => Task.FromResult(true));
        Assert.True(_screen.GoBack());
        await _screen.RefreshOverviewAsync();
        Assert.Equal((true, false), (_screen.CanDownloadMonths, _screen.HasUnsureInMonths));

        Task<bool> Answer(string asked, bool answer)
        {
            question = asked;
            return Task.FromResult(answer);
        }
    });

    [Fact]
    public Task Stopping_the_search_leads_back_to_the_overview() => UiThread.Run(async () =>
    {
        _onImage = _ => _screen.Stop();
        _screen.Open(November, Markets.Global);
        await _screen.SearchAsync(_ => Task.FromResult(true));
        Assert.Equal((true, "Stopped. Show pictures goes on from here."), (_screen.ShowsOverview, _screen.Message));
    });

    private IReadOnlyList<string> Files => Directory.GetFiles(_pictures.Path).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToList();

    private void Write(string name, byte[] content) => File.WriteAllBytes(_pictures.File(name), content);

    private async Task SearchAsync(params string[] countries)
    {
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        var thread = Environment.CurrentManagedThreadId;
        _screen.PropertyChanged += (_, _) => _wrongThread |= Environment.CurrentManagedThreadId != thread; // would crash the app
        _screen.Open(November, Markets.Global);
        foreach (var choice in _screen.Countries)
            choice.IsChosen = countries.Contains(choice.Market.Code);
        await _screen.SearchAsync(_ => throw new InvalidOperationException("Too small to ask"));
        Assert.False(_wrongThread);
    }
}
