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
        var catalog = new DayCatalog(new BingSource(_http.Client()), new ArchiveSource(_http.Client(), _data.Path, clock), clock);
        var downloader = new ImageDownloader(_http.Client());
        _crops = new CropFinder(_library, _pictures.Path, _data.File("previews.db"));
        var days = new DayService(catalog, downloader, _library, _crops);
        _saver = new PictureSaver(_library, downloader, _pictures.Path);
        _screen = new DownloadScreenViewModel(new BulkPlanner(catalog, days, _library, clock),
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
        Assert.NotEmpty(_screen.Items.Single(i => i.Picture.Caption == "ROW caption 3").Problem);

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

        await _screen.AnswerSimilarAsync(unsure[0], isSame: true);
        await _screen.AnswerSimilarAsync(unsure[1], isSame: false);
        Assert.Equal(["ROW caption 5", "ROW caption 4", "ROW caption 2", "ROW caption 1"], _screen.Items.Where(i => i.IsWanted).Select(i => i.Picture.Caption));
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

    [Fact]
    public Task Before_2024_only_the_united_states_is_asked() => UiThread.Run(async () =>
    {
        _screen.Open(new DateOnly(2012, 5, 1), Markets.Global);
        Assert.Contains("Tick that country", _screen.Hint);
        _screen.ChooseCountries(all: true);
        await _screen.SearchAsync(_ => Task.FromResult(true));
        Assert.Equal("US caption 7", Assert.Single(_screen.Items).Picture.Caption);
        Assert.DoesNotContain(_http.Requests, r => r.EndsWith("/GB-en.2012.json"));
    });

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
    public void Choosing_months_keeps_them_in_order()
    {
        _screen.Open(November, Markets.Global);
        _screen.ChooseFrom(new DateOnly(2026, 12, 1));
        Assert.Equal(new DateOnly(2026, 12, 1), _screen.To);
        _screen.ChooseTo(new DateOnly(2010, 1, 1));
        Assert.Equal(new DateOnly(2010, 1, 1), _screen.From);
        _screen.ChooseFrom(new DateOnly(2027, 5, 1)); // the future
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1)), (_screen.From, _screen.To));
        _screen.ChooseMonths(new DateOnly(2020, 1, 1), new DateOnly(2021, 1, 1));
        Assert.Equal((new DateOnly(2020, 1, 1), new DateOnly(2021, 1, 1)), (_screen.From, _screen.To));
    }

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
