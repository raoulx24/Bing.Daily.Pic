using System.Text;
using BingDaily.App.ViewModels;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core.Tests;

public sealed class ArchiveAndCollectionTests : IDisposable
{
    private readonly TempFolder _data = new();
    private readonly TempFolder _pictures = new();
    private readonly PictureLibrary _library;
    private readonly FakeHttp _http;
    private readonly ArchiveScreenViewModel _archive;
    private readonly CollectionScreenViewModel _collection;

    /// <summary>GLOBAL shows picture 1 on 1 Nov 2026, 2 on 2 Nov and so on until the 4th; GB shows picture 9 on 1 Nov.</summary>
    public ArchiveAndCollectionTests()
    {
        _library = new PictureLibrary(_data.File("test.db"));
        _http = new FakeHttp(url =>
        {
            if (url.Contains("HPImageArchive"))
                return "{}"u8.ToArray();
            if (url.EndsWith("/ROW-en.2026.json"))
                return Entries("ROW", [1, 2, 3, 4]);
            if (url.EndsWith("/GB-en.2026.json"))
                return Entries("GB", [9]);
            for (var seed = 1; seed <= 9; seed++)
                if (url.Contains($"_P{seed}_"))
                    return TestPictures.Create(seed, 640, 360);
            return url.EndsWith(".json") ? "[]"u8.ToArray() : null;
        });
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
        var catalog = new DayCatalog(new BingSource(_http.Client()), new ArchiveSource(_http.Client(), _data.Path, clock), new PeapixSource(_http.Client(), _data.Path), clock);
        var downloader = new ImageDownloader(_http.Client());
        var days = new DayService(catalog, downloader, _library);
        _archive = new ArchiveScreenViewModel(catalog, days, _library, clock);
        _collection = new CollectionScreenViewModel(catalog, days, _library, new PictureSaver(_library, downloader, _pictures.Path), _pictures.Path);

        static byte[] Entries(string market, int[] seeds) => Encoding.UTF8.GetBytes("[" + string.Join(",", seeds.Select((seed, i) =>
            $$"""{"title":"{{market}} caption {{seed}}","description":"About {{seed}}","date":"2026-11-0{{i + 1}}","bing_url":"https://bing.com/th?id=OHR.{{market}}_P{{seed}}_1_UHD.jpg","url":"https://bing.npanuhin.me/x.jpg"}""")) + "]");
    }

    public void Dispose()
    {
        _library.Dispose();
        _data.Dispose();
        _pictures.Dispose();
    }

    [Fact]
    public async Task Month_has_its_last_day_first_and_marks_each_day()
    {
        Write("2026.06.01 GB.Seen elsewhere.jpg", 1);
        Write("2026.11.02 DE.Another picture.jpg", 8);
        await Index();
        await ShowNovember();
        _library.SetRejected(_archive.Cells.Single(c => c.DayNumber == "3").Status!.PictureId, DateTimeOffset.Now);
        await _archive.ShowAsync();

        // 30 November 2026 is a Monday, and those are on the right.
        Assert.Equal(6, _archive.Cells.TakeWhile(c => !c.IsInMonth).Count());
        Assert.Equal(["30", "29", "28"], _archive.Cells.Skip(6).Take(3).Select(c => c.DayNumber));
        Assert.Equal(new DateOnly(2026, 11, 30), _archive.DefaultDay);
        Assert.Equal(6 + 30, _archive.Cells.Count);
        Assert.Equal(["✓ Have it", "1 from other countries", "Rejected", "Nothing saved", ""],
            _archive.Cells.Reverse().Take(5).Select(c => c.Mark));
        Assert.True(_archive.Cells[^3].ImageOpacity < 1);
        Assert.Equal("Something saved from 2 of 4 days", _archive.Note);
    }

    [Fact]
    public async Task Days_with_different_pictures_show_what_is_known_about_each()
    {
        Write("2025.01.01 US.Seen before.jpg", 9);
        await Index();
        await ShowNovember();

        var first = _archive.Cells[^1];
        Assert.Equal(["ROW caption 1", "GB caption 9"], first.Pictures.Select(p => p.Caption));
        Assert.Equal([true, false], first.Pictures.Select(p => p.IsCurrent));
        Assert.Equal(["Not saved", "Have it: 1 Jan 2025 US"], first.Pictures.Select(p => p.StateText));
        Assert.EndsWith("2 different pictures, 1 saved", first.AccessibleName);
        Assert.False(_archive.Cells[^2].HasSeveral);
        Assert.False(_archive.IsLoading);

        _library.SetRejected(first.Pictures[0].Picture.Status.PictureId, DateTimeOffset.Now);
        await _archive.ShowAsync();
        Assert.True(first.Pictures[0].IsRejected);

        await _archive.ChooseCountryAsync(Markets.Find("GB")!);
        Assert.Equal(["GB caption 9", "ROW caption 1"], _archive.Cells[^1].Pictures.Select(p => p.Caption)); // the chosen country first
        Assert.Equal("ROW caption 2", Assert.Single(_archive.Cells[^2].Pictures).Caption); // GB had nothing, others did
        Assert.False(_archive.Cells[^2].Pictures[0].IsCurrent);
    }

    [Fact]
    public async Task Starts_with_this_month_and_does_not_go_further()
    {
        await _archive.ShowAsync();
        Assert.Equal("December 2026", _archive.Title);
        Assert.False(_archive.NextMonthCommand.CanExecute(null));
        await _archive.ChooseYearAsync(2010);
        Assert.Equal("December 2010", _archive.Title);
        Assert.Equal("Global: pictures are known since April 2024.", _archive.Note);
        Assert.Equal((2026, 2010), (_archive.Years[0], _archive.Years[^1]));
    }

    [Fact]
    public async Task The_timeline_has_the_months_in_the_order_of_the_list()
    {
        Write("2026.11.02 GB.A.jpg", 1);
        Write("2026.11.01 GB.B.jpg", 2);
        Write("2025.03.05 GB.C.jpg", 3);
        Write("Without a day.jpg", 4);
        await Index();
        await _collection.ShowAsync();
        Assert.Equal([("November 2026", 0), ("March 2025", 2)], _collection.Periods.Select(p => (p.Text, p.First)));
        _collection.Sort = CollectionScreenViewModel.OldestFirst;
        Assert.Equal([("March 2025", 0), ("November 2026", 1)], _collection.Periods.Select(p => (p.Text, p.First)));
        _collection.Search = "C";
        Assert.Single(_collection.Periods);
        _collection.Sort = CollectionScreenViewModel.NameUp;
        Assert.Empty(_collection.Periods);
    }

    [Fact]
    public void Size_choices_do_not_overwrite_each_other()
    {
        var path = _data.File("settings.json");
        var store = new SettingsStore(AppSettings.Load(path), path);
        var saver = new PictureSaver(_library, new ImageDownloader(new HttpClient()), _pictures.Path);
        var collection = new CollectionScreenViewModel(null!, null!, _library, saver, _pictures.Path, store);
        Assert.Equal(4, collection.Columns);
        collection.Columns = 9;
        new SaveSizeViewModel(saver, store).Size = SaveSize.FourK;
        Assert.Equal((7, SaveSize.FourK), (AppSettings.Load(path).CollectionColumns, AppSettings.Load(path).SaveSize));
    }

    [Fact]
    public Task Country_can_be_changed_and_only_the_last_choice_is_shown() => UiThread.Run(async () =>
    {
        await ShowNovember();
        for (var i = 0; i < 50; i++)
        {
            await Task.WhenAll(_archive.PreviousMonthCommand.ExecuteAsync(null), _archive.NextMonthCommand.ExecuteAsync(null),
                _archive.ChooseCountryAsync(Markets.Find("GB")!));
            Assert.Equal("November 2026", _archive.Title);
            Assert.Equal("GB caption 9", Assert.Single(_archive.Cells, c => c.Image is not null).Caption);
            Assert.False(_archive.IsLoading);
            await _archive.ChooseCountryAsync(Markets.Global);
        }
    });

    [Fact]
    public async Task Being_offline_is_explained_in_the_archive()
    {
        _http.Offline = true;
        await _archive.ShowAsync();
        Assert.Contains("online", _archive.Problem);
        Assert.False(_archive.IsLoading);
    }

    [Fact]
    public async Task Collection_shows_each_picture_once_newest_first()
    {
        Write("2026.11.01 RO.Old name.jpg", 1);
        Write("2026.11.05 GB.Same again.jpg", 1);
        Write("2025.07.01 JP.ゲレメ.jpg", 2);
        Write("2026.12.01 GB.Göreme.jpg", 3);
        Write("Holiday.jpg", 4);
        await Index();
        await _collection.ShowAsync();

        Assert.Equal(["Göreme", "Old name", "ゲレメ", "Holiday"], _collection.Pictures.Select(p => p.Caption));
        Assert.Equal("1 Nov 2026 · 640 px · 2 files", _collection.Pictures[1].FileText);
        Assert.Equal(["GLOBAL", "GB"], _collection.Pictures[1].FileCountries.Select(m => m.Code));
        Assert.Equal("Have it: 1 Nov 2026 GLOBAL  +1", _collection.Pictures[1].OwnedShort);
        Assert.StartsWith("4 pictures in 5 files", _collection.Summary);
        Assert.Equal(["All years", "2026", "2025"], _collection.Years);

        _collection.Search = "goreme";
        Assert.Equal("Göreme", Assert.Single(_collection.Pictures).Caption);
        _collection.Search = "";
        _collection.Country = "GB";
        Assert.Equal(2, _collection.Pictures.Count);
        _collection.Country = CollectionScreenViewModel.AnyCountry;
        _collection.Year = "2025";
        Assert.Equal("ゲレメ", Assert.Single(_collection.Pictures).Caption);
    }

    [Fact]
    public async Task Collection_can_be_sorted()
    {
        Write("2026.11.01 RO.beta.jpg", 1);
        Write("2025.07.01 GB.Alpha.jpg", 2);
        Write("Émile.jpg", 3);
        Write("2026.12.01 GB.Zeta.jpg", 4);
        File.SetLastWriteTimeUtc(_pictures.File("2025.07.01 GB.Alpha.jpg"), DateTime.UtcNow.AddHours(1));
        await Index();
        await _collection.ShowAsync();
        string[] Sorted(string sort)
        {
            _collection.Sort = sort;
            return _collection.Pictures.Select(p => p.Caption).ToArray();
        }

        Assert.Equal(["Zeta", "beta", "Alpha", "Émile"], Sorted(CollectionScreenViewModel.NewestFirst));
        Assert.Equal(["Alpha", "beta", "Zeta", "Émile"], Sorted(CollectionScreenViewModel.OldestFirst));
        Assert.Equal(["Alpha", "beta", "Émile", "Zeta"], Sorted(CollectionScreenViewModel.NameUp));
        Assert.Equal(["Zeta", "Émile", "beta", "Alpha"], Sorted(CollectionScreenViewModel.NameDown));
        Assert.Equal("Alpha", Sorted(CollectionScreenViewModel.RecentlySaved)[0]);

        _collection.Sort = CollectionScreenViewModel.OldestFirst;
        _collection.Year = "2026";
        Assert.Equal(["beta", "Zeta"], _collection.Pictures.Select(p => p.Caption));
    }

    [Fact]
    public async Task Keyboard_starts_on_today_and_stays_within_known_days()
    {
        await _archive.ShowAsync();
        Assert.Equal(_archive.Limit(DateOnly.MaxValue), _archive.DefaultDay);
        await _archive.ShowMonthAsync(new DateOnly(2026, 11, 15));
        Assert.Equal(("November 2026", new DateOnly(2026, 11, 30)), (_archive.Title, _archive.DefaultDay));
        Assert.Equal(DayScreenViewModel.FirstDay, _archive.Limit(DateOnly.MinValue));
    }

    [Fact]
    public async Task Collection_reloads_only_after_changes_and_keeps_the_filter()
    {
        Write("2026.11.01 RO.A.jpg", 1);
        Write("2025.11.01 RO.B.jpg", 2);
        await Index();
        await _collection.ShowAsync();
        _collection.Year = "2026";
        var shown = _collection.Pictures;
        await _collection.ShowAsync();
        Assert.Same(shown, _collection.Pictures);

        Write("2026.11.02 RO.C.jpg", 3);
        await Index();
        await _collection.ShowAsync();
        Assert.Equal(("2026", 2), (_collection.Year, _collection.Pictures.Count));
    }

    [Fact]
    public async Task Rejected_pictures_can_be_found_and_restored()
    {
        await ShowNovember();
        _library.SetRejected(_archive.Cells.Single(c => c.DayNumber == "3").Status!.PictureId, DateTimeOffset.Now);
        await _collection.ShowAsync();
        Assert.Empty(_collection.Pictures);

        _collection.ShowsRejected = true;
        var picture = Assert.Single(_collection.Pictures);
        Assert.Equal(("ROW caption 3", "1 picture rejected"), (picture.Caption, _collection.Summary));
        picture.ToggleRejectedCommand.Execute(null);
        await _collection.ShowAsync();
        Assert.Empty(_collection.Pictures);
    }

    [Fact]
    public async Task A_missing_description_comes_from_the_archive()
    {
        Write("2026.11.01 RO.Right.jpg", 1);
        await Index();
        var id = _library.Resolve(Matching.PictureInspector.Inspect(TestPictures.Create(1, 640, 360)).Fingerprint).PictureId;
        _library.RecordAppearance(TestPictures.Image("GLOBAL", "2026-11-01", "OHR.ROW_P1_1", "From Bing"), id);
        await _collection.ShowAsync();
        var picture = Assert.Single(_collection.Pictures);
        await _collection.LoadDetailsAsync(picture);
        Assert.Equal(("From Bing", "About 1"), (picture.Caption, picture.Description));
    }

    [Fact]
    public async Task Browsing_another_country_does_not_change_the_language_of_a_saved_picture()
    {
        Write("2026.11.01 RO.Snow globes.jpg", 1);
        await Index();
        var id = _library.Resolve(Matching.PictureInspector.Inspect(TestPictures.Create(1, 640, 360)).Fingerprint).PictureId;
        _library.RecordAppearance(TestPictures.Image("DE", "2026-11-01", "OHR.DE1", "Schneekugeln"), id);
        await _collection.ShowAsync();
        var picture = Assert.Single(_collection.Pictures);
        Assert.Equal("Snow globes", picture.Caption);
        await _collection.LoadDetailsAsync(picture);
        Assert.Equal(("ROW caption 1", "About 1", "GLOBAL  DE"), (picture.Caption, picture.Description, picture.Countries));
    }

    [Fact]
    public async Task Details_are_looked_up_only_when_it_is_really_that_picture()
    {
        Write("2026.11.01 RO.Right.jpg", 1);
        Write("2026.11.02 RO.Wrongly dated.jpg", 7);
        await Index();
        await _collection.ShowAsync();
        foreach (var picture in _collection.Pictures)
        {
            var changed = new List<string?>();
            picture.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            Assert.True(picture.PreviewUrls[0].IsFile);
            var loading = _collection.LoadDetailsAsync(picture);
            Assert.True(picture is { IsAwaitingDescription: true, HasNoDescription: false });
            await loading;
            Assert.False(picture.IsAwaitingDescription);
            Assert.DoesNotContain(nameof(picture.PreviewUrls), changed); // it would flicker
        }
        Assert.Equal([true, false], _collection.Pictures.Select(p => p.HasNoDescription));
        Assert.Equal([0, 1], _collection.Pictures.Select(p => p.SharpUrls.Count(u => u.Query.Contains("w=3840"))));

        Assert.Equal(["", "About 1"], _collection.Pictures.Select(p => p.Description));
        Assert.Equal(["Wrongly dated", "ROW caption 1"], _collection.Pictures.Select(p => p.Caption));
    }

    [Fact]
    public void Description_is_in_the_language_of_the_caption()
    {
        var id = _library.Resolve(new Matching.Fingerprint(1, 2, 3, 4)).PictureId;
        MarketImage Image(string market, string? description) => TestPictures.Image(market, "2026-12-25", "OHR." + market) with { Description = description };
        PictureViewModel Show(params MarketImage[] images) => new(_library.GetStatus(id), images, null, _library, null!, _pictures.Path);

        Assert.Equal("", Show(Image("GB", null), Image("JP", "日本語")).Description);
        Assert.Equal("English", Show(Image("GB", null), Image("JP", "日本語"), Image("US", "English")).Description);
        Assert.Equal("日本語", Show(Image("JP", "日本語")).Description);
    }

    private async Task ShowNovember()
    {
        await _archive.ShowAsync();
        await _archive.PreviousMonthCommand.ExecuteAsync(null);
    }

    private Task Index() => FolderIndexer.IndexAsync(_library, _pictures.Path);

    private void Write(string name, int seed) => File.WriteAllBytes(_pictures.File(name), TestPictures.Create(seed, 640, 360));
}
