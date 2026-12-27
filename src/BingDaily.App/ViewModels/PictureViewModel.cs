using System.Globalization;
using BingDaily.Core;
using BingDaily.Core.Sources;
using BingDaily.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BingDaily.App.ViewModels;

/// <summary>One picture, on the daily screen with the countries that had it that day, or in the collection with all it is known from.</summary>
public sealed partial class PictureViewModel(
    PictureStatus status, IReadOnlyList<MarketImage> images, PictureStatus? similar, PictureLibrary library, PictureSaver saver, string picturesFolder) : ObservableObject
{
    private IReadOnlyList<MarketImage> _images = images;

    private MarketImage? Main => _images.Count > 0 ? _images[0] : null;

    /// <summary>An English caption should not get, say, a Japanese description.</summary>
    private IEnumerable<MarketImage> SameLanguage => _images.Where(i => i.Market.Language == Main?.Market.Language);

    public long PictureId => Status.PictureId;
    public bool HasImages => _images.Count > 0;

    /// <summary>What Bing called it, except in the collection when the user has given the file another name.</summary>
    public string Caption => PrefersFile && Status.Files.FirstOrDefault(f => f.IsRenamed) is { } renamed ? PictureFileName.GetCaption(renamed.Path)
        : Main?.Caption ?? (IsOwned ? PictureFileName.GetCaption(Status.Files[0].Path) : "Untitled");

    public string Headline => Main?.Headline ?? "";
    public string Copyright => Main?.Copyright ?? "";
    /// <summary>The page the picture comes from, when that is a site that wants to be named; otherwise null.</summary>
    public Uri? SourcePage => Main is { } main && PeapixSource.IsFrom(main) ? PeapixSource.PageOf(main) : null;
    public bool HasSourcePage => SourcePage is not null;

    public string Description => SameLanguage.Select(i => i.Description).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)) ?? "";
    public string Countries => string.Join("  ", CountryList.Select(m => m.Code));
    public IReadOnlyList<Market> CountryList => Markets.InDisplayOrder(_images.Select(i => i.Market));
    public string CountryNames => string.Join(", ", CountryList.Select(m => m.Name));

    /// <summary>To show on screen, best first. Large enough to stay sharp on a high-resolution display.</summary>
    public IReadOnlyList<Uri> CardUrls => OnlineUrls(2560);

    /// <summary>In the collection the saved file itself, which is there at once; elsewhere the best one online.</summary>
    public IReadOnlyList<Uri> PreviewUrls => FileUrl is not { } file ? OnlineUrls(3840) : PrefersFile ? [file, .. OnlineUrls(3840)] : [.. OnlineUrls(3840), file];

    public bool PrefersFile { get; init; }

    /// <summary>For zooming: the 4K version online, when <see cref="PreviewUrls"/> starts with a smaller file.</summary>
    public IReadOnlyList<Uri> SharpUrls => PrefersFile && IsOwned && Status.Files.Max(f => f.Width) < 3840 ? OnlineUrls(3840) : [];

    /// <summary>Small, and from the saved file when there is one, so that the collection also works offline.</summary>
    public IReadOnlyList<Uri> ThumbnailUrls => FileUrl is { } file ? [file, .. OnlineUrls(640)] : OnlineUrls(640);

    /// <summary>The best saved file, or null.</summary>
    public string? FilePath => Status.Files.MaxBy(f => f.Width) is { } best ? Path.Combine(picturesFolder, best.Path) : null;

    /// <summary>The day it was saved from, or else the first day it was shown.</summary>
    public DateOnly? Day => Status.Files.Select(f => f.Date).FirstOrDefault(d => d is not null) ?? _images.Select(i => (DateOnly?)i.Date).Min();

    /// <summary>The countries it was saved under.</summary>
    public IReadOnlyList<Market> FileCountries => IsOwned ? Markets.InDisplayOrder(Status.Files.Select(f => f.Market).OfType<Market>()) : CountryList;

    /// <summary>For the collection, e.g. "24 Dec 2026 · 4K · 2 files".</summary>
    public string FileText
    {
        get
        {
            var date = Day is { } day ? day.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : "";
            if (Status.Files.Count == 0)
                return date;
            var width = Status.Files.Max(f => f.Width);
            var size = width >= 3840 ? "4K" : width >= 1920 ? "1080p" : $"{width} px";
            return (date.Length > 0 ? $"{date} · {size}" : size) + (Status.Files.Count > 1 ? $" · {Status.Files.Count} files" : "");
        }
    }

    private Uri? FileUrl => FilePath is { } path ? new Uri(path) : null;

    private IReadOnlyList<Uri> OnlineUrls(int width) => Main is { } main ? ImageDownloader.DisplayUrls(main, width).ToList() : [];

    /// <summary>Adds what was found out about the picture after it was first shown.</summary>
    public void SetImages(IReadOnlyList<MarketImage> images)
    {
        var hadImages = HasImages;
        _images = images;
        foreach (var name in (string[])[nameof(Caption), nameof(Headline), nameof(Copyright), nameof(Description), nameof(Countries), nameof(CountryNames), nameof(CountryList), nameof(HasNoDescription), nameof(SharpUrls), nameof(SourcePage), nameof(HasSourcePage)])
            OnPropertyChanged(name);
        if (!hadImages && FileUrl is null) // otherwise the picture on screen would needlessly be loaded again
            OnPropertyChanged(nameof(PreviewUrls));
    }

    /// <summary>Runs what may find a description, and meanwhile says so. Does nothing when there is one already.</summary>
    public async Task LoadDetailsAsync(Func<Task> load)
    {
        if (Description.Length > 0 || IsAwaitingDescription)
            return;
        IsAwaitingDescription = true;
        try
        {
            await load();
        }
        finally
        {
            IsAwaitingDescription = false;
        }
    }

    /// <summary>Bing's own feed and the lists of Peapix have no descriptions; gets the one from the archive or the picture's own page.</summary>
    public async Task FindDescriptionAsync(DayCatalog catalog)
    {
        foreach (var image in SameLanguage.ToList())
        {
            var found = await Task.Run(() => catalog.FindAsync(image.Market, image.Date));
            if (found?.Key != image.Key)
                continue;
            var better = image with { Description = found.Description, Copyright = string.IsNullOrWhiteSpace(image.Copyright) ? found.Copyright : image.Copyright };
            if (better != image)
                SetImages(_images.Select(i => i == image ? better : i).ToList());
            if (Description.Length > 0)
                return;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOwned), nameof(HasSimilar), nameof(AsksSimilar), nameof(IsSimilarForLater), nameof(IsRejected), nameof(OwnedText), nameof(OwnedShort), nameof(ImageOpacity), nameof(RejectText), nameof(CanSave), nameof(FilePath), nameof(FileText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial PictureStatus Status { get; private set; } = status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(ToggleRejectedCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoDescription))]
    public partial bool IsAwaitingDescription { get; private set; }

    public bool HasNoDescription => Description.Length == 0 && !IsAwaitingDescription;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError => Error.Length > 0;
    public bool IsOwned => Status.IsOwned;
    public bool IsRejected => Status.IsRejected && !IsOwned;
    public bool CanSave => !IsOwned && !IsSaving;
    public double ImageOpacity => IsRejected ? 0.3 : 1;
    public string RejectText => IsRejected ? "Undo reject" : "Reject";

    /// <summary>When and under which country it was saved, e.g. "Have it: 24 Dec 2026 GB".</summary>
    public string OwnedText => IsOwned ? "Have it: " + string.Join(", ", Status.Files.Select(Describe).Distinct()) : "";

    /// <summary>The same for a small pill: only the first, and how many more.</summary>
    public string OwnedShort => IsOwned ? "Have it: " + Describe(Status.Files[0]) + (Status.Files.Count > 1 ? $"  +{Status.Files.Count - 1}" : "") : "";

    /// <summary>A known picture that looks similar; the user should say whether it is the same.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSimilar), nameof(AsksSimilar), nameof(IsSimilarForLater), nameof(SimilarUrls), nameof(SimilarCaption))]
    public partial PictureStatus? Similar { get; private set; } = similar;
    public bool HasSimilar => Similar is not null && !IsOwned;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AsksSimilar), nameof(IsSimilarForLater))]
    private partial bool IsPostponed { get; set; }

    /// <summary>Shows both side by side, with the question whether they are the same.</summary>
    public bool AsksSimilar => HasSimilar && !IsPostponed;

    /// <summary>The user did not want to decide yet.</summary>
    public bool IsSimilarForLater => HasSimilar && IsPostponed;

    public void AskSimilar(bool isLater) => IsPostponed = isLater;

    /// <summary>Where to find an image of the similar picture: the saved file, or else online.</summary>
    public IReadOnlyList<Uri> SimilarUrls => Similar is not { } known ? [] :
        known.Files.Select(f => new Uri(Path.Combine(picturesFolder, f.Path)))
            .Concat(library.GetAppearances(known.PictureId).SelectMany(a => ImageDownloader.DisplayUrls(a, 1280))).ToList();

    public string SimilarCaption => Similar is not { } known ? "" :
        known.Files.Select(f => f.Path).Concat(library.GetAppearances(known.PictureId).Select(a => $"{a.Date:yyyy-MM-dd} {a.Market.Code}: {a.Caption}"))
            .FirstOrDefault() ?? "";

    /// <summary>What it still looks like after the user said that it is not the last one.</summary>
    public void SetSimilar(PictureStatus? similar) => (Similar, IsPostponed) = (similar, false);

    /// <summary>Looks for the same photo in another crop, unless the user has decided about this picture already.</summary>
    public async Task FindOtherCropAsync(DayService days, CancellationToken ct)
    {
        if (Main is not { } image || IsOwned || IsRejected || HasSimilar)
            return;
        if (await days.FindOtherCropAsync(PictureId, image, ct) is { } found && !ct.IsCancellationRequested)
            Similar = found;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        IsSaving = true;
        Error = "";
        try
        {
            await Task.Run(() => saver.SaveAsync(PictureId, _images));
            Refresh();
        }
        catch (Exception e) when (e is PictureUnavailableException or IOException or UnauthorizedAccessException)
        {
            Error = "Not saved: " + (e is PictureUnavailableException unavailable ? $"{unavailable.Reason}\n{e.Message}" : e.Message.Split('\n')[0]);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanReject => !IsSaving;

    [RelayCommand(CanExecute = nameof(CanReject))]
    private void ToggleRejected()
    {
        if (IsOwned)
            return;
        library.SetRejected(PictureId, IsRejected ? null : DateTimeOffset.Now);
        Refresh();
    }

    /// <summary>Reads again what the library knows, e.g. after files were added or deleted.</summary>
    public void Refresh() => Status = library.FindStatus(PictureId) ?? Status; // it may have been merged with another

    private static string Describe(LibraryFile file) =>
        file.Date is { } date ? $"{date.ToString("d MMM yyyy", CultureInfo.InvariantCulture)} {file.Market?.Code}".TrimEnd() : file.Path;
}
