using BingDaily.Core.Matching;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;

namespace BingDaily.Core.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly TempFolder _data = new();
    private readonly TempFolder _pictures = new();
    private PictureLibrary _library;

    public StorageTests() => _library = new PictureLibrary(_data.File("test.db"));

    public void Dispose()
    {
        _library.Dispose();
        _data.Dispose();
        _pictures.Dispose();
    }

    /// <summary>A fingerprint with the given number of bits set, so that distances are easy to choose.</summary>
    private static Fingerprint Bits(int count) => new(
        count >= 64 ? ulong.MaxValue : (1UL << count) - 1, count > 64 ? (1UL << (count - 64)) - 1 : 0, 0, 0);

    [Fact]
    public void Near_is_the_same_far_is_new_and_between_is_a_question()
    {
        var first = _library.Resolve(Bits(0));
        var near = _library.Resolve(Bits(20));
        var between = _library.Resolve(Bits(40));
        var far = _library.Resolve(new Fingerprint(0, 0, ulong.MaxValue, ulong.MaxValue));

        Assert.True(first.IsNew);
        Assert.Equal((first.PictureId, false), (near.PictureId, near.IsNew));
        Assert.True(between.IsNew);
        Assert.Equal([first.PictureId], between.PossiblySame);
        Assert.True(far.IsNew);
        Assert.Empty(far.PossiblySame);
    }

    [Fact]
    public void Answer_different_is_remembered()
    {
        var a = _library.Resolve(Bits(0)).PictureId;
        var b = _library.Resolve(Bits(40)).PictureId;
        _library.ConfirmDifferent(b, a);
        Reopen();
        Assert.Empty(_library.Resolve(Bits(40)).PossiblySame);
    }

    [Fact]
    public void Answer_same_joins_everything_known_about_both()
    {
        var a = _library.Resolve(Bits(0)).PictureId;
        var b = _library.Resolve(Bits(40)).PictureId;
        var c = _library.Resolve(Bits(80)).PictureId;
        _library.ConfirmDifferent(b, c);
        _library.PutFile(new LibraryFile("b.jpg", 1, DateTime.UtcNow, 1, 1, null, null), b);
        _library.SetRejected(b, DateTimeOffset.UtcNow);
        _library.RecordAppearance(TestPictures.Image("GB", "2026-12-25", "OHR.B"), b);

        _library.ConfirmSame(a, b);
        Reopen();

        var match = _library.Resolve(Bits(40));
        Assert.Equal((a, false), (match.PictureId, match.IsNew));
        Assert.Empty(match.PossiblySame);
        Assert.True(_library.GetStatus(a) is { IsOwned: true, IsRejected: true });
        Assert.Throws<KeyNotFoundException>(() => _library.GetStatus(b));
    }

    [Fact]
    public void Rejection_is_remembered_and_can_be_undone()
    {
        var id = _library.Resolve(Bits(0)).PictureId;
        _library.SetRejected(id, DateTimeOffset.UtcNow);
        Reopen();
        Assert.True(_library.GetStatus(_library.Resolve(Bits(3)).PictureId).IsRejected);
        _library.SetRejected(id, null);
        Assert.False(_library.GetStatus(id).IsRejected);
    }

    [Fact]
    public async Task Indexing_finds_added_changed_and_removed_files_without_touching_them()
    {
        Write("2026.12.24 RO.Reindeer.jpg", TestPictures.Create(1, 640, 360));
        Write("2026.12.25 GB.Reindeer again.jpg", TestPictures.Create(1, 1280, 720));
        Write("2026.02.26 Grand Canyon.jpg", TestPictures.Create(2, 640, 360));
        Write("2026.12.20 GB.Broken.jpg", [1, 2, 3]);
        var before = Snapshot();

        var first = await FolderIndexer.IndexAsync(_library, _pictures.Path);
        var second = await FolderIndexer.IndexAsync(_library, _pictures.Path);

        Assert.Equal(before, Snapshot());
        Assert.Equal((3, 0, 0, 1), (first.Added, first.Unchanged, first.Removed, first.Unreadable.Count));
        Assert.Equal((0, 3), (second.Added, second.Unchanged));

        var status = _library.GetStatus(Resolve(1));
        Assert.Equal(["GLOBAL", "GB"], status.Files.Select(f => f.Market!.Code));
        Assert.Null(Assert.Single(_library.GetStatus(Resolve(2)).Files).Market);

        File.Delete(_pictures.File("2026.02.26 Grand Canyon.jpg"));
        Assert.Equal(1, (await FolderIndexer.IndexAsync(_library, _pictures.Path)).Removed);
        Assert.False(_library.GetStatus(Resolve(2)).IsOwned);
    }

    [Fact]
    public async Task A_missing_folder_does_not_empty_the_library()
    {
        Write("2026.12.24 GB.A.jpg", TestPictures.Create(1, 640, 360));
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => FolderIndexer.IndexAsync(_library, _pictures.File("elsewhere")));
        Assert.Single(_library.GetFiles());
    }

    [Fact]
    public async Task Saves_the_best_version_under_the_global_name()
    {
        var http = new FakeHttp(url => url.Contains("_UHD") ? TestPictures.Create(1, 3840, 2160) : null);
        var id = Resolve(1);
        _library.SetRejected(id, DateTimeOffset.UtcNow);

        var file = await Saver(http, SaveSize.FourK).SaveAsync(id,
            [TestPictures.Image("JP", "2026-12-25", "OHR.JP", "トナカイ"), TestPictures.Image("GLOBAL", "2026-12-24", "OHR.ROW", "Reindeer: \"Lapland\""),
             TestPictures.Image("GB", "2026-12-25", "OHR.GB", "British")]);

        Assert.Equal("2026.12.24 GLOBAL.Reindeer- -Lapland-.jpg", file.Path);
        Assert.Equal(3840, file.Width);
        Assert.Equal([file.Path], Directory.GetFiles(_pictures.Path).Select(Path.GetFileName));
        Assert.True(_library.GetStatus(id) is { IsOwned: true, IsRejected: false });
        // Indexing afterwards must recognise the file as unchanged.
        Assert.Equal(1, (await FolderIndexer.IndexAsync(_library, _pictures.Path)).Unchanged);
    }

    [Fact]
    public async Task Falls_back_when_the_best_version_is_a_different_picture()
    {
        var http = new FakeHttp(url => url.Contains("_UHD") ? TestPictures.Create(99) : url.Contains("npanuhin") ? null : TestPictures.Create(1));
        var file = await Saver(http, SaveSize.FourK).SaveAsync(Resolve(1), [TestPictures.Image("GB", "2026-12-25", "OHR.GB")]);
        Assert.Equal(1920, file.Width);
    }

    [Theory]
    [InlineData(true, 1920)]
    [InlineData(false, 3840)] // then 4K is better than nothing
    public async Task Saves_1080p_unless_4K_is_chosen(bool hasFullHd, int width)
    {
        var http = new FakeHttp(url => url.EndsWith("_UHD.jpg") ? TestPictures.Create(1, 3840, 2160) : hasFullHd && url.EndsWith("_1920x1080.jpg") ? TestPictures.Create(1) : null);
        Assert.Equal(width, (await Saver(http).SaveAsync(Resolve(1), [TestPictures.Image("GB", "2026-12-25", "OHR.GB")])).Width);
        Assert.Equal(hasFullHd ? 1 : 3, http.Requests.Count);
    }

    [Theory]
    [InlineData(0.05f, 0.12f, 0.8f)]
    [InlineData(0.0f, 0.04f, 0.95f)]
    public async Task Finds_the_same_photo_in_another_crop_both_ways(float x, float y, float size)
    {
        var (wide, tight) = (TestPictures.Create(1), TestPictures.Crop(TestPictures.Create(1), x, y, size));
        foreach (var (saved, shown) in new[] { (wide, tight), (tight, wide) })
        {
            Write("2026.01.01 GB.Saved.jpg", saved);
            for (var seed = 10; seed < 20; seed++)
                Write($"2026.01.01 US.Other {seed}.jpg", TestPictures.Create(seed, 640, 360));
            await FolderIndexer.IndexAsync(_library, _pictures.Path);
            using var finder = new CropFinder(_library, _pictures.Path, _data.File("previews.db"));

            var found = await finder.FindAsync(-1, shown);
            Assert.NotNull(found);
            Assert.Equal("2026.01.01 GB.Saved.jpg", Assert.Single(_library.GetStatus(found.Value).Files).Path);
            Assert.Null(await finder.FindAsync(-1, TestPictures.Create(30)));
        }
    }

    [Fact]
    public async Task The_crop_search_follows_the_folder_and_remembers_the_answers()
    {
        Write("2026.01.01 GB.Saved.jpg", TestPictures.Create(1));
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        var shown = TestPictures.Crop(TestPictures.Create(1), 0.1f, 0.1f, 0.8f);
        var id = _library.Resolve(PictureInspector.Inspect(shown).Fingerprint).PictureId;
        long? saved;
        using (var finder = new CropFinder(_library, _pictures.Path, _data.File("previews.db")))
            saved = await finder.FindAsync(id, shown);
        Assert.NotNull(saved);

        using var again = new CropFinder(_library, _pictures.File("not there"), _data.File("previews.db")); // so it must use the stored previews
        Assert.Equal(saved, await again.FindAsync(id, shown));
        _library.ConfirmDifferent(saved.Value, id);
        Assert.Null(await again.FindAsync(id, shown));

        File.Delete(_pictures.File("2026.01.01 GB.Saved.jpg"));
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        Assert.Null(await again.FindAsync(-1, shown));
    }

    [Fact]
    public void The_save_size_is_remembered()
    {
        var path = _data.File("settings.json");
        File.WriteAllText(path, """{ "PicturesFolder": "D:\\Pictures", "BackupFolder": "E:\\Backup" }"""); // from before there was a choice
        var saver = Saver(new FakeHttp(_ => null));
        var choice = new App.ViewModels.SaveSizeViewModel(saver, new SettingsStore(AppSettings.Load(path), path));
        Assert.Equal((SaveSize.FullHd, "1080p"), (choice.Size, choice.Text));

        choice.Size = SaveSize.FourK;
        Assert.Equal((SaveSize.FourK, "4K"), (saver.Size, choice.Text));
        Assert.Equal(new AppSettings(@"D:\Pictures", @"E:\Backup", SaveSize.FourK), AppSettings.Load(path));
    }

    [Fact]
    public async Task Leaves_nothing_behind_when_no_source_has_the_picture()
    {
        var id = Resolve(1);
        await Assert.ThrowsAsync<PictureUnavailableException>(() =>
            Saver(new FakeHttp(_ => null)).SaveAsync(id, [TestPictures.Image("GB", "2026-12-25", "OHR.GB")]));
        Assert.Empty(Directory.GetFiles(_pictures.Path));
        Assert.False(_library.GetStatus(id).IsOwned);
    }

    [Fact]
    public async Task Does_not_download_what_is_already_there_nor_overwrite_another_picture()
    {
        Write("2026.12.25 GB.A picture.jpg", TestPictures.Create(2, 640, 360));
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        var http = new FakeHttp(_ => TestPictures.Create(1));

        Assert.Equal("2026.12.25 GB.A picture.jpg", (await Saver(http).SaveAsync(Resolve(2), [TestPictures.Image("GB", "2026-12-25", "X")])).Path);
        Assert.Empty(http.Requests);
        Assert.Equal("2026.12.25 GB.A picture (2).jpg", (await Saver(http).SaveAsync(Resolve(1), [TestPictures.Image("GB", "2026-12-25", "Y")])).Path);
    }

    [Fact]
    public void Backups_move_out_of_the_pictures_folder()
    {
        var path = _data.File("settings.json");
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Bing.Daily.Backup");
        new AppSettings(_pictures.Path, _pictures.Path + "/.backup").Save(path);
        Assert.Equal(profile, AppSettings.Load(path).BackupFolder);
        Assert.Equal(profile, AppSettings.Default.BackupFolder);

        string from = AppSettings.Load(path).FormerBackupFolder, to = _data.File("backup");
        Directory.CreateDirectory(from);
        File.WriteAllText(Path.Combine(from, "bing-daily-2026-12-25.db"), "25");
        File.WriteAllText(Path.Combine(from, "mine.txt"), "");
        LibraryBackup.Move(from, to);
        Assert.Equal("25", File.ReadAllText(Path.Combine(to, "bing-daily-2026-12-25.db")));
        Assert.Equal(["mine.txt"], Directory.GetFiles(from).Select(Path.GetFileName)); // not ours

        File.Delete(Path.Combine(from, "mine.txt"));
        LibraryBackup.Move(from, to);
        Assert.False(Directory.Exists(from));
        LibraryBackup.Move(from, to); // nothing left to do
    }

    [Fact]
    public void Backs_up_once_a_day_and_keeps_only_the_newest()
    {
        var id = _library.Resolve(Bits(0)).PictureId;
        Write("holiday.db", [1]);
        for (var day = 1; day <= 10; day++)
            Assert.NotNull(LibraryBackup.Run(_library, _pictures.Path, new DateOnly(2026, 12, day)));
        Assert.Null(LibraryBackup.Run(_library, _pictures.Path, new DateOnly(2026, 12, 10)));

        var names = Directory.GetFiles(_pictures.Path).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(LibraryBackup.Keep + 1, names.Count);
        Assert.Equal(("bing-daily-2026-12-09.db", "holiday.db"), (names[0], names[^1]));
        using var restored = new PictureLibrary(_pictures.File("bing-daily-2026-12-10.db"));
        Assert.Equal(id, restored.Resolve(Bits(0)).PictureId);
    }

    [Theory]
    [InlineData("2026.12.24 RO.First Tadami.jpg", "2026-12-24", "GLOBAL")]
    [InlineData("2016.07.31 AU.Valley of the Giants.jpg", "2016-07-31", "AU")]
    [InlineData("2026.12.24 GLOBAL.First.jpg", "2026-12-24", "GLOBAL")]
    [InlineData("2026.12.24 CN.节日快乐.jpg", "2026-12-24", "CN")]
    [InlineData("2026.02.26 Grand Canyon.jpg", "2026-02-26", null)]
    public void File_names_are_understood(string name, string date, string? market)
    {
        var parsed = PictureFileName.Parse(name);
        Assert.Equal((DateOnly.Parse(date), market), (parsed!.Value.Date, parsed.Value.Market?.Code));
    }

    [Fact]
    public void Other_file_names_are_not_misread() => Assert.Null(PictureFileName.Parse("holiday 2026.jpg"));

    [Fact]
    public void Captions_become_valid_file_names()
    {
        var gb = Markets.Find("GB")!;
        var date = new DateOnly(2026, 12, 5);
        Assert.Equal("2026.12.05 GB.A-B - C.jpg", PictureFileName.Create(date, gb, "A/\\B - C..."));
        Assert.Equal("2026.12.05 GB.Untitled.jpg", PictureFileName.Create(date, gb, " . "));
        Assert.True(PictureFileName.Create(date, gb, new string('x', 500)).Length < 180);
    }

    [Fact]
    public void Settings_survive_a_restart()
    {
        var settings = new AppSettings(@"D:\Pictures", @"E:\Backup");
        settings.Save(_data.File("settings.json"));
        Assert.Equal(settings, AppSettings.Load(_data.File("settings.json")));
        Assert.Equal(AppSettings.Default, AppSettings.Load(_data.File("none.json")));
    }

    [Fact]
    public async Task A_day_groups_markets_by_picture_and_knows_the_history()
    {
        // GB and DE show the same picture under different ids; US shows another one that is already in the folder.
        Write("2025.01.01 RO.Old.jpg", TestPictures.Create(2, 1920, 1080));
        await FolderIndexer.IndexAsync(_library, _pictures.Path);
        var http = new FakeHttp(url =>
        {
            foreach (var (market, seed) in new[] { ("GB-en", 1), ("DE-de", 1), ("US-en", 2) })
            {
                if (url.EndsWith($"{market}.2025.json"))
                    return System.Text.Encoding.UTF8.GetBytes(
                        $$"""[{"title":"In {{market}}","date":"2025-06-01","bing_url":"https://bing.com/th?id=OHR.{{market}}1_UHD.jpg","url":"https://bing.npanuhin.me/{{market}}.jpg"}]""");
                if (url.Contains($"OHR.{market}1"))
                    return TestPictures.Create(seed, 640, 360);
            }
            return url.EndsWith(".json") ? "[]"u8.ToArray() : null;
        });
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
        var catalog = new DayCatalog(new BingSource(http.Client()), new ArchiveSource(http.Client(), _data.Path, clock), new PeapixSource(http.Client(), _data.Path), clock);
        var service = new DayService(catalog, new ImageDownloader(http.Client()), _library);

        var day = await service.GetDayAsync(new DateOnly(2025, 6, 1));

        Assert.Empty(day.Failures);
        Assert.Equal(["GB,DE", "US"], day.Pictures.Select(p => string.Join(",", p.Images.Select(i => i.Market.Code))));
        Assert.Equal([false, true], day.Pictures.Select(p => p.Status.IsOwned));

        // The second time nothing is downloaded again.
        var requests = http.Requests.Count;
        await service.GetDayAsync(new DateOnly(2025, 6, 1));
        Assert.Equal(requests, http.Requests.Count);
    }

    private long Resolve(int seed) => _library.Resolve(PictureInspector.Inspect(TestPictures.Create(seed, 640, 360)).Fingerprint).PictureId;

    private PictureSaver Saver(FakeHttp http, SaveSize size = SaveSize.FullHd) => new(_library, new ImageDownloader(http.Client()), _pictures.Path) { Size = size };

    private void Write(string name, byte[] content) => File.WriteAllBytes(_pictures.File(name), content);

    private List<(string, long, DateTime)> Snapshot() =>
        new DirectoryInfo(_pictures.Path).GetFiles().Select(f => (f.Name, f.Length, f.LastWriteTimeUtc)).Order().ToList();

    private void Reopen()
    {
        _library.Dispose();
        _library = new PictureLibrary(_data.File("test.db"));
    }
}
