using System.Net;
using System.Text;
using BingDaily.App.ViewModels;
using BingDaily.Core.Matching;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;
using BingDaily.Core.Translation;
using Microsoft.Data.Sqlite;

namespace BingDaily.Core.Tests;

public sealed class NamesTests : IDisposable
{
    private readonly TempFolder _pictures = new(), _data = new();
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeAzure _azure = new();
    private readonly FakeAccounts _accounts = new();
    private PictureLibrary _library;

    public NamesTests() => _library = new PictureLibrary(_data.File("test.db"));

    public void Dispose()
    {
        _library.Dispose();
        _pictures.Dispose();
        _data.Dispose();
    }

    private static Market M(string code) => Markets.Find(code)!;

    [Theory]
    [InlineData("JP", "2021-04-04", "｢首里城の久慶門｣沖縄, 那覇市", true)]
    [InlineData("JP", "2017-09-16", "Oktoberfest ferris wheel, Germany", false)]
    [InlineData("CN", "2024-10-11", "黄山云海，安徽省，中国", true)]
    [InlineData("DE", "2020-08-31", "Burg Eltz, Rheinland-Pfalz", true)]
    [InlineData("DE", "2016-10-10", "Hedgehog, Emsland, Lower Saxony, Germany", false)]
    [InlineData("DE", "2020-07-22", "Sinwell Tower of the Imperial Castle, Nuremberg, Bavaria", false)]
    [InlineData("DE", "2018-02-05", "Schafherde in der Nähe von Mespelbrunn im Spessart, Bayern, Deutschland", true)]
    [InlineData("FR", "2017-05-01", "La Rochelle, France", false)]
    [InlineData("FR", "2024-05-26", "Monte Carlo au crépuscule, Monaco", true)]
    [InlineData("IT", "2026-06-21", "Barche a vela tradizionali, Porto Canale Leonardesco", true)]
    [InlineData("BR", "2018-04-02", "Butterflies in the State Park meeting of the waters", false)]
    [InlineData("GB", "2022-01-01", "Château de Chambord", false)]
    public void Tells_which_captions_are_not_English(string market, string date, string caption, bool isForeign) =>
        Assert.Equal(isForeign, ForeignCaption.IsForeign(caption, M(market), DateOnly.Parse(date)));

    [Theory]
    [InlineData("JP", "｢折り鶴の灯篭｣広島, 元安川", "折り鶴の灯篭, 元安川, 広島")]
    [InlineData("JP", "大堰川の紅葉, 京都 嵐山", "大堰川の紅葉, 嵐山, 京都")]
    [InlineData("JP", "｢餅花｣", "餅花")]
    [InlineData("JP", "笑う 2 つのカボチャ", "笑う 2 つのカボチャ")]
    [InlineData("CN", "【今日除夕】（© DANNY HU）", "今日除夕")]
    [InlineData("CN", "黄山云海，安徽省，中国", "黄山云海, 安徽省, 中国")]
    [InlineData("DE", "Burg Eltz, Rheinland-Pfalz", "Burg Eltz, Rheinland-Pfalz")]
    public void Prepares_captions_for_translation(string market, string caption, string expected) =>
        Assert.Equal(expected, ForeignCaption.Prepare(caption, M(market)));

    [Theory]
    [InlineData("the \"Bean\": a sculpture?", "The 'Bean' - a sculpture")]
    [InlineData("  Two  spaces. ", "Two spaces")]
    [InlineData("", "")]
    public void Tidies_titles(string text, string expected) => Assert.Equal(expected, ForeignCaption.Tidy(text));

    [Fact]
    public async Task Sends_texts_to_Azure_as_it_wants_them()
    {
        var result = await new AzureTranslator(new HttpClient(_azure)).ToEnglishAsync(["餅花", "梅"], "zh", new TranslatorAccount("secret", "westeurope"));

        Assert.Equal(["EN 餅花", "EN 梅"], result);
        var (url, key, region, body) = Assert.Single(_azure.Requests);
        Assert.Equal("https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=en&from=zh-Hans", url);
        Assert.Equal(("secret", "westeurope"), (key, region));
        Assert.Equal(["餅花", "梅"], System.Text.Json.JsonDocument.Parse(body).RootElement.EnumerateArray().Select(e => e.GetProperty("Text").GetString()));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true, "did not accept the key")]
    [InlineData(HttpStatusCode.Forbidden, false, "free amount")]
    [InlineData(HttpStatusCode.TooManyRequests, false, "break")]
    [InlineData(HttpStatusCode.InternalServerError, false, "500")]
    public async Task Explains_what_Azure_objects_to(HttpStatusCode status, bool isAccountWrong, string expected)
    {
        _azure.Status = status;
        var e = await Assert.ThrowsAsync<TranslationException>(() =>
            new AzureTranslator(new HttpClient(_azure)).ToEnglishAsync(["梅"], "ja", new TranslatorAccount("secret", "x")));
        Assert.Contains(expected, e.Message);
        Assert.DoesNotContain("secret", e.Message);
        Assert.Equal(isAccountWrong, e.IsAccountWrong);
    }

    [Fact]
    public async Task Renames_and_undoes_step_by_step()
    {
        var file = Write("2021.04.04 JP.首里城.jpg", 1);
        var time = File.GetLastWriteTimeUtc(_pictures.File(file));
        await IndexAsync();
        var id = _library.FindPictureId(file);
        var renamer = new PictureRenamer(_library, _pictures.Path);

        Assert.Equal(1, renamer.Apply([(_library.GetFiles()[0], "Shuri castle")]).Renamed);
        Assert.Equal(1, renamer.Apply([(_library.GetFiles()[0], "Shuri Castle")]).Renamed); // only the case differs
        Assert.Equal(["2021.04.04 JP.Shuri Castle.jpg"], FileNames());
        Assert.Equal(time, File.GetLastWriteTimeUtc(_pictures.File(FileNames()[0])));
        Assert.Equal(id, _library.FindPictureId(FileNames()[0]));
        Assert.Equal(new IndexResult(0, 1, 0, []).Unchanged, (await IndexAsync()).Unchanged); // nothing to read again

        Assert.Equal(1, renamer.UndoLast().Renamed);
        Assert.Equal(["2021.04.04 JP.Shuri castle.jpg"], FileNames());
        Assert.Equal(1, renamer.UndoLast().Renamed);
        Assert.Equal([file], FileNames());
        Assert.Equal(file, Assert.Single(_library.GetFiles()).Path);
        Assert.Equal(0, renamer.UndoLast().Renamed);
    }

    [Fact]
    public async Task Never_overwrites_when_renaming_or_undoing()
    {
        Write("2021.04.04 JP.城.jpg", 1);
        Write("2021.04.04 JP.Castle.jpg", 2);
        await IndexAsync();
        var renamer = new PictureRenamer(_library, _pictures.Path);
        renamer.Apply([(_library.GetFiles().Single(f => f.Path.Contains('城')), "Castle")]);
        Assert.Equal(["2021.04.04 JP.Castle (2).jpg", "2021.04.04 JP.Castle.jpg"], FileNames());

        Write("2021.04.04 JP.城.jpg", 3); // meanwhile the old name is taken
        var other = File.ReadAllBytes(_pictures.File("2021.04.04 JP.城.jpg"));
        var undone = renamer.UndoLast();
        Assert.Equal((0, 1), (undone.Renamed, undone.Failures.Count));
        Assert.Equal(other, File.ReadAllBytes(_pictures.File("2021.04.04 JP.城.jpg")));
        Assert.Equal(3, FileNames().Count);
        Assert.Single(_library.GetLastRenames().Renames); // can be tried again
    }

    [Fact]
    public async Task A_file_that_is_gone_keeps_nothing_from_being_renamed()
    {
        Write("2021.04.04 JP.城.jpg", 1);
        Write("2021.04.05 JP.梅.jpg", 2);
        await IndexAsync();
        var files = _library.GetFiles();
        File.Delete(_pictures.File("2021.04.04 JP.城.jpg"));

        var result = new PictureRenamer(_library, _pictures.Path).Apply(files.Select(f => (f, "Name")).ToList());
        Assert.Equal((1, 1), (result.Renamed, result.Failures.Count));
        Assert.Equal(["2021.04.05 JP.Name.jpg"], FileNames());
        Assert.Equal("2021.04.05 JP.梅.jpg", Assert.Single(_library.GetLastRenames().Renames).OldPath);
    }

    [Fact]
    public async Task A_new_file_does_not_inherit_the_renames_of_a_deleted_one()
    {
        Write("2021.04.04 JP.城.jpg", 1);
        await IndexAsync();
        var renamer = new PictureRenamer(_library, _pictures.Path);
        renamer.Apply([(_library.GetFiles()[0], "Fort")]);
        renamer.Apply([(_library.GetFiles()[0], "Castle")]);
        Assert.True(Assert.Single(_library.GetFiles()).IsRenamed);

        File.Delete(_pictures.File("2021.04.04 JP.Castle.jpg"));
        await IndexAsync();
        Assert.Empty(_library.GetLastRenames().Renames); // the step before is forgotten, too

        Write("2021.04.04 JP.Castle.jpg", 2);
        await IndexAsync();
        Assert.False(Assert.Single(_library.GetFiles()).IsRenamed);
        Assert.Equal(0, renamer.UndoLast().Renamed);
        Assert.Equal(["2021.04.04 JP.Castle.jpg"], FileNames());
    }

    [Fact]
    public async Task Deleting_a_file_with_a_former_name_of_another_keeps_the_renames_of_that()
    {
        Write("2021.04.04 JP.城.jpg", 1);
        await IndexAsync();
        var renamer = new PictureRenamer(_library, _pictures.Path);
        renamer.Apply([(_library.GetFiles()[0], "Fort")]);
        renamer.Apply([(_library.GetFiles()[0], "Castle")]);

        Write("2021.04.04 JP.Fort.jpg", 2);
        await IndexAsync();
        File.Delete(_pictures.File("2021.04.04 JP.Fort.jpg"));
        await IndexAsync();

        Assert.Equal(1, renamer.UndoLast().Renamed);
        Assert.Equal(1, renamer.UndoLast().Renamed);
        Assert.Equal(["2021.04.04 JP.城.jpg"], FileNames());
    }

    [Fact]
    public async Task Opens_a_database_from_before_there_were_renames()
    {
        Write("2021.04.04 JP.城.jpg", 1);
        await IndexAsync();
        _library.Dispose();
        using (var connection = new SqliteConnection($"Data Source={_data.File("test.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE downloads; DROP TABLE renames; PRAGMA user_version = 1";
            command.ExecuteNonQuery();
        }

        _library = new PictureLibrary(_data.File("test.db"));
        Assert.Single(_library.GetFiles());
        Assert.Equal(1, new PictureRenamer(_library, _pictures.Path).Apply([(_library.GetFiles()[0], "Castle")]).Renamed);
    }

    [Fact]
    public async Task Suggests_renames_and_undoes_on_the_names_screen()
    {
        Write("2024.09.10 JP.ラパ・ヌイ国立公園, チリ.jpg", 1); // Bing had it in English a few days later
        Write("2021.04.04 JP.｢首里城｣沖縄.jpg", 2);
        Write("2017.10.07 DE.Traces left by dust fiends.jpg", 3); // English, but Bing's own title is better
        Write("2018.10.07 DE.Something in the park.jpg", 4);
        Write("2024.09.10 GB.Not to be touched.jpg", 5);
        await IndexAsync();
        var (screen, _) = CreateScreen();
        await screen.ShowAsync();
        Assert.Equal(2, screen.Names.Count);
        Assert.True(screen is { CanTranslate: true, CanRename: false, CanUndo: false, AreAllChosen: false });

        await screen.FindTitlesAsync();
        Assert.Contains("1 names that are not in English, and maybe a better one for 1", screen.Message);
        Assert.Equal(["Ahu Tongariki, Chile", ""], screen.Names.Select(n => n.NewName));
        Assert.Equal(["Bing's own", ""], screen.Names.Select(n => n.Source));
        Assert.Equal([true, false], screen.Names.Select(n => n.IsChosen));

        Assert.False(await screen.TranslateAsync()); // no key yet
        Assert.Empty(_azure.Requests);
        screen.SetAccount(" key ", "West Europe");
        Assert.Equal(new TranslatorAccount("key", "westeurope"), _accounts.Load());
        Assert.True(await screen.TranslateAsync());
        Assert.Contains("\\u9996\\u91CC\\u57CE, \\u6C96\\u7E04", Assert.Single(_azure.Requests).Body, StringComparison.OrdinalIgnoreCase); // only the one without a title
        Assert.Equal("EN 首里城, 沖縄", screen.Names[1].NewName);
        Assert.True(screen is { AreAllChosen: true, CanTranslate: false, RenameText: "Rename 2" });

        screen.List = NamesScreenViewModel.Better;
        var better = Assert.Single(screen.Names);
        Assert.Equal(("Dust devil trails", false), (better.NewName, better.IsChosen));
        Assert.False(screen.CanRename); // only what is on screen is renamed

        screen.List = NamesScreenViewModel.Foreign;
        screen.Names[1].NewName = "Shuri Castle, Okinawa";
        Assert.Equal(("yours", true), (screen.Names[1].Source, screen.Names[1].IsChosen));
        await screen.RenameAsync();
        Assert.Equal("Renamed 2 files.", screen.Message);
        Assert.Empty(screen.Names);
        Assert.Contains("2021.04.04 JP.Shuri Castle, Okinawa.jpg", FileNames());
        Assert.Contains("2024.09.10 JP.Ahu Tongariki, Chile.jpg", FileNames());
        Assert.Contains("2017.10.07 DE.Traces left by dust fiends.jpg", FileNames());

        await screen.UndoAsync();
        Assert.Contains("2021.04.04 JP.｢首里城｣沖縄.jpg", FileNames());
        Assert.Equal(["Ahu Tongariki, Chile", "Shuri Castle, Okinawa"], screen.Names.Select(n => n.NewName)); // still there, but not ticked
        Assert.True(screen is { ChosenCount: 0, CanUndo: false });
    }

    [Fact]
    public async Task A_renamed_file_is_not_listed_again_until_that_is_undone()
    {
        Write("2020.04.12 DE.Junge Wildkaninchen.jpg", 1);
        await IndexAsync();
        var (screen, _) = CreateScreen();
        await screen.ShowAsync();
        Assert.Single(screen.Names).NewName = "Young wild rabbits"; // nothing in it tells that it is English
        await screen.RenameAsync();
        Assert.Empty(screen.Names);

        (screen, _) = CreateScreen(); // the app was started again
        await screen.ShowAsync();
        Assert.Empty(screen.Names);
        Assert.False(screen.CanTranslate);

        await screen.UndoAsync();
        Assert.Equal("Junge Wildkaninchen", Assert.Single(screen.Names).OldName);
    }

    [Fact]
    public async Task A_name_that_the_translation_does_not_change_is_not_sent_again()
    {
        Write("2020.05.31 FR.Red Foxes, France.jpg", 1);
        Write("2020.06.01 FR.Renards.jpg", 2);
        await IndexAsync();
        _azure.Translate = text => text == "Renards" ? "Foxes" : text;
        var (screen, _) = CreateScreen();
        screen.SetAccount("key", "x");
        await screen.ShowAsync();
        Assert.Equal(2, screen.Names.Count);
        Assert.True(await screen.TranslateAsync());
        Assert.Contains("1 stay as they are", screen.Message);
        Assert.Equal(["no change", "translated"], screen.Names.Select(n => n.Source).Order());
        await screen.RenameAsync();
        Assert.Empty(screen.Names);
        screen.List = NamesScreenViewModel.Better;
        Assert.Empty(screen.Names); // no change is not a better title

        (screen, _) = CreateScreen(); // the app was started again
        await screen.ShowAsync();
        Assert.Empty(screen.Names);
        Assert.False(screen.CanTranslate);
        Assert.Single(_azure.Requests);
    }

    [Fact]
    public async Task A_wrong_key_is_asked_for_again_and_other_problems_are_told()
    {
        Write("2021.04.04 JP.城.jpg", 1);
        await IndexAsync();
        var (screen, _) = CreateScreen();
        await screen.ShowAsync();
        screen.SetAccount("key", "x");
        _azure.Status = HttpStatusCode.Unauthorized;
        Assert.False(await screen.TranslateAsync());
        _azure.Status = HttpStatusCode.TooManyRequests;
        Assert.True(await screen.TranslateAsync());
        Assert.Contains("break", screen.Message);
        Assert.True(screen is { IsBusy: false, CanTranslate: true });
    }

    [Fact]
    public async Task The_search_for_titles_remembers_what_it_has_compared()
    {
        Write("2024.09.10 JP.ラパ・ヌイ.jpg", 1);
        await IndexAsync();
        var (screen, http) = CreateScreen();
        await screen.ShowAsync();
        await screen.FindTitlesAsync();
        var images = http.Requests.Count(IsImage);
        Assert.True(images > 0);
        Assert.Null(await screen.DescribeSearchAsync()); // too little to ask about
        await screen.FindTitlesAsync();
        Assert.Equal(images, http.Requests.Count(IsImage));
        Assert.Single(_library.GetCollection()); // the others are not registered

        static bool IsImage(string url) => url.Contains(".jpg");
    }

    [Fact]
    public async Task The_collection_shows_the_new_name()
    {
        Write("2024.09.10 JP.城.jpg", 1);
        await IndexAsync();
        var id = _library.FindPictureId("2024.09.10 JP.城.jpg")!.Value;
        _library.RecordAppearance(new MarketImage(M("JP"), new DateOnly(2024, 9, 10), "城", null, null, null, "OHR.Castle_JA-JP1", null), id);
        new PictureRenamer(_library, _pictures.Path).Apply([(_library.GetFiles()[0], "Castle")]);

        var (status, images) = Assert.Single(_library.GetCollection());
        var saver = new PictureSaver(_library, new ImageDownloader(new FakeHttp(_ => null).Client()), _pictures.Path);
        Assert.Equal("Castle", new PictureViewModel(status, images, null, _library, saver, _pictures.Path) { PrefersFile = true }.Caption);
        Assert.Equal("城", new PictureViewModel(status, images, null, _library, saver, _pictures.Path).Caption);
        new PictureRenamer(_library, _pictures.Path).UndoLast();
        Assert.Equal("城", new PictureViewModel(_library.GetStatus(id), images, null, _library, saver, _pictures.Path) { PrefersFile = true }.Caption);
    }

    private (NamesScreenViewModel, FakeHttp) CreateScreen()
    {
        var http = new FakeHttp(url =>
            url.EndsWith("/ROW-en.2024.json") ? """[{"title":"Ahu Tongariki, Chile","date":"2024-09-14","bing_url":"https://bing.com/th?id=OHR.Ahu_ROW1_UHD.jpg"}]"""u8.ToArray()
            : url.EndsWith("/US-en.2017.json") ? """[{"title":"Dust devil trails","date":"2017-10-07","url":"https://archive.test/dust.jpg"},{"title":"Other","date":"2017-10-08","url":"https://archive.test/other.jpg"}]"""u8.ToArray()
            : url.EndsWith(".json") ? "[]"u8.ToArray()
            : url.Contains("OHR.Ahu") ? TestPictures.Create(1, 640, 360, 60)
            : url.EndsWith("dust.jpg") ? TestPictures.Create(3, 1366, 768, 70)
            : url.EndsWith("other.jpg") ? TestPictures.Create(99, 1366, 768, 70) : null);
        var downloader = new ImageDownloader(http.Client());
        var archive = new ArchiveSource(http.Client(), _data.File("cache"), _clock);
        var days = new DayService(new DayCatalog(new BingSource(http.Client()), archive, new PeapixSource(http.Client(), _data.File("cache")), _clock), downloader, _library);
        return (new NamesScreenViewModel(_library, new PictureSaver(_library, downloader, _pictures.Path), new PictureRenamer(_library, _pictures.Path),
            new EnglishTitles(archive, days, _library, _clock), new AzureTranslator(new HttpClient(_azure)), _accounts, _pictures.Path), http);
    }

    private string Write(string name, int seed)
    {
        File.WriteAllBytes(_pictures.File(name), TestPictures.Create(seed, 1280, 720));
        return name;
    }

    private Task<IndexResult> IndexAsync() => FolderIndexer.IndexAsync(_library, _pictures.Path);

    private List<string> FileNames() => new DirectoryInfo(_pictures.Path).GetFiles().Select(f => f.Name).Order(StringComparer.Ordinal).ToList();

    private sealed class FakeAccounts : ITranslatorAccountStore
    {
        private TranslatorAccount? _account;
        public TranslatorAccount? Load() => _account;
        public void Save(TranslatorAccount account) => _account = account;
        public void Delete() => _account = null;
    }

    private sealed class FakeAzure : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public Func<string, string> Translate { get; set; } = text => "EN " + text;
        public List<(string Url, string Key, string Region, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.GetValues("Ocp-Apim-Subscription-Key").Single(), request.Headers.GetValues("Ocp-Apim-Subscription-Region").Single(), body));
            var texts = System.Text.Json.JsonDocument.Parse(body).RootElement.EnumerateArray().Select(e => e.GetProperty("Text").GetString());
            var answer = Status == HttpStatusCode.OK
                ? System.Text.Json.JsonSerializer.Serialize(texts.Select(t => new { translations = new[] { new { text = Translate(t!), to = "en" } } }))
                : """{"error":{"code":1,"message":"Details."}}""";
            return new HttpResponseMessage(Status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
