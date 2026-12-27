using BingDaily.App.ViewModels;
using BingDaily.Core;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;
using BingDaily.Core.Translation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace BingDaily.App;

public partial class App
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => e.Handled = TryHandle(e.Exception);
        SynchronizationContext.SetSynchronizationContext(new UiContext(DispatcherQueue.GetForCurrentThread(), TryHandle));
    }

    /// <summary>One thing that failed, such as an event handler, should not close the app; the user sees what happened.</summary>
    private bool TryHandle(Exception e)
    {
        Log(e);
        _window?.ShowError(e.Message);
        return _window is not null; // without it there is nothing to go on with
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Two copies on the same data would not see each other's changes, so starting it again just shows the first one.
        var main = AppInstance.FindOrRegisterForKey("BingDaily:" + AppSettings.DataFolder.ToUpperInvariant());
        if (!main.IsCurrent)
        {
            await main.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
            Environment.Exit(0);
        }

        _window = new MainWindow();
        main.Activated += (_, _) => _window.DispatcherQueue.TryEnqueue(_window.BringToFront);
        _window.Activate();

        try
        {
            var settings = AppSettings.Load(AppSettings.SettingsPath);
            var library = new PictureLibrary(AppSettings.DatabasePath);
            _window.Closed += (_, _) => library.Dispose();
            await StartScreensAsync(_window, library, settings);
            await Task.Run(() =>
            {
                LibraryBackup.Move(settings.FormerBackupFolder, settings.BackupFolder);
                LibraryBackup.Run(library, settings.BackupFolder, DateOnly.FromDateTime(DateTime.Now));
            });
        }
        catch (Exception e)
        {
            Log(e);
            _window.ShowError(e.Message);
        }
    }

    private static Task StartScreensAsync(MainWindow window, PictureLibrary library, AppSettings settings)
    {
        var store = new SettingsStore(settings, AppSettings.SettingsPath);
        var picturesFolder = settings.PicturesFolder;
        var http = SourceHttp.CreateClient();
        var downloader = new ImageDownloader(http);
        var archive = new ArchiveSource(http, AppSettings.CacheFolder);
        var catalog = new DayCatalog(new BingSource(http), archive, new PeapixSource(http, AppSettings.CacheFolder));
        var crops = new CropFinder(library, picturesFolder, Path.Combine(AppSettings.CacheFolder, "previews.db"));
        window.Closed += (_, _) => crops.Dispose();
        var days = new DayService(catalog, downloader, library, crops);
        var overview = new MonthOverview(catalog, days, library, Path.Combine(AppSettings.CacheFolder, "checked months.json"));
        var saver = new PictureSaver(library, downloader, picturesFolder);
        var names = new NamesScreenViewModel(library, saver, new PictureRenamer(library, picturesFolder), new EnglishTitles(archive, days, library),
            new AzureTranslator(http), new WindowsAccountStore(), picturesFolder);
        window.Closed += (_, _) => names.StopSearch();
        var saveSize = new SaveSizeViewModel(saver, store);
        var download = new DownloadScreenViewModel(new BulkPlanner(catalog, days, library), overview, new BulkSaver(library, saver, picturesFolder, MoveToRecycleBin),
            days, library, saver, saveSize, picturesFolder);
        return window.StartAsync(
            new DayScreenViewModel(days, catalog, library, saver, picturesFolder, onlyRecent: true),
            new DayScreenViewModel(days, catalog, library, saver, picturesFolder),
            new ArchiveScreenViewModel(catalog, days, library, overview: overview),
            new CollectionScreenViewModel(catalog, days, library, saver, picturesFolder, store),
            names,
            download,
            saveSize);
    }

    private static void MoveToRecycleBin(string path)
    {
        try
        {
            var file = Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask().GetAwaiter().GetResult();
            file.DeleteAsync(Windows.Storage.StorageDeleteOption.Default).AsTask().GetAwaiter().GetResult();
        }
        catch (System.Runtime.InteropServices.COMException e)
        {
            throw new IOException(e.Message, e);
        }
    }

    private static void Log(Exception e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataFolder);
            File.AppendAllText(Path.Combine(AppSettings.DataFolder, "errors.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {e}\n\n");
        }
        catch (Exception logging) when (logging is IOException or UnauthorizedAccessException)
        {
            // Nowhere left to report it.
        }
    }
}
