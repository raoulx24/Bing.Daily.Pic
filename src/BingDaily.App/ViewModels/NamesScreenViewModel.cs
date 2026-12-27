using System.Globalization;
using BingDaily.Core.Storage;
using BingDaily.Core.Translation;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BingDaily.App.ViewModels;

/// <summary>Finds English names for the saved files that have none. Nothing is renamed until the user says so, and that can be undone.</summary>
public sealed partial class NamesScreenViewModel(
    PictureLibrary library, PictureSaver saver, PictureRenamer renamer, EnglishTitles titles, AzureTranslator translator,
    ITranslatorAccountStore accounts, string picturesFolder) : ObservableObject
{
    public const string Foreign = "Not in English", Better = "Better title from Bing";

    /// <summary>By path. Outlives the list, so that nothing typed is lost when that is loaded again.</summary>
    private readonly Dictionary<string, (string Name, string Source, bool IsChosen)> _suggestions = new(StringComparer.OrdinalIgnoreCase);

    private List<NameViewModel> _all = [];
    private int _loadedVersion = -1;
    private CancellationTokenSource? _search;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(AreAllChosen))]
    public partial IReadOnlyList<NameViewModel> Names { get; private set; } = [];

    public IReadOnlyList<string> Lists { get; } = [Foreign, Better];

    [ObservableProperty]
    public partial string List { get; set; } = Foreign;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(IsIdle), nameof(CanRename), nameof(CanTranslate), nameof(CanUndo))]
    public partial bool IsBusy { get; private set; }

    /// <summary>What is going on, or how the last thing went.</summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    /// <summary>The search for Bing's titles is running and can be stopped.</summary>
    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo), nameof(UndoText))]
    public partial int LastRenamed { get; private set; }

    public bool IsIdle => !IsBusy;
    public bool IsEmpty => Names.Count == 0 && !IsBusy;
    public string EmptyText => List == Foreign ? "All names are in English." : "Nothing yet. \"Find Bing's titles\" looks for some.";
    public string Summary => string.Create(CultureInfo.InvariantCulture, $"{_all.Count(n => n.IsForeign):N0} not in English");
    public int ChosenCount => Names.Count(n => n.IsChosen);
    public bool CanRename => IsIdle && ChosenCount > 0;
    public string RenameText => ChosenCount == 0 ? "Rename" : string.Create(CultureInfo.InvariantCulture, $"Rename {ChosenCount:N0}");
    public bool CanUndo => IsIdle && LastRenamed > 0;
    public string UndoText => LastRenamed == 0 ? "Undo last rename" : string.Create(CultureInfo.InvariantCulture, $"Undo last rename ({LastRenamed:N0})");

    /// <summary>Those that have a new name already are not sent.</summary>
    private List<NameViewModel> Untranslated => _all.Where(n => n is { IsForeign: true, NewName: "" }).ToList();

    public bool CanTranslate => IsIdle && Untranslated.Count > 0;

    public bool AreAllChosen => Names.Any(n => n.CanBeChosen) && Names.All(n => n.IsChosen || !n.CanBeChosen);

    public bool HasAccount => accounts.Load() is not null;

    /// <summary>Call when the screen is shown; reloads only when something changed.</summary>
    public async Task ShowAsync()
    {
        if (_loadedVersion == library.Version || IsBusy)
            return;
        IsBusy = true;
        try
        {
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadAsync()
    {
        RememberSuggestions();
        var version = library.Version;
        var names = await Task.Run(() => library.GetCollection()
            .SelectMany(p => p.Status.Files, (p, file) => (p.Status, p.Images, File: file))
            .Where(p => p.File is { Market: { Language: not "en" }, Date: not null })
            .Select(p => new NameViewModel(new PictureViewModel(p.Status, p.Images, null, library, saver, picturesFolder) { PrefersFile = true }, p.File,
                !p.File.IsNameSettled && ForeignCaption.IsForeign(PictureFileName.GetCaption(p.File.Path), p.File.Market!, p.File.Date)))
            .OrderByDescending(n => n.File.Date).ThenBy(n => n.File.Path, StringComparer.Ordinal)
            .ToList());
        foreach (var name in names)
        {
            if (_suggestions.TryGetValue(name.File.Path, out var s))
                name.Suggest(s.Name, s.Source, s.IsChosen);
            name.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(NameViewModel.IsChosen))
                    NotifyChosen();
                else if (e.PropertyName == nameof(NameViewModel.NewName))
                    OnPropertyChanged(nameof(CanTranslate));
            };
        }
        _all = names;
        _loadedVersion = version;
        LastRenamed = library.GetLastRenames().Renames.Count;
        Filter();
    }

    private void RememberSuggestions()
    {
        foreach (var name in _all)
        {
            if (name.CanBeChosen)
                _suggestions[name.File.Path] = (name.NewName, name.Source, name.IsChosen);
            else
                _suggestions.Remove(name.File.Path);
        }
    }

    partial void OnListChanged(string value) => Filter();

    private void Filter()
    {
        Names = _all.Where(n => List == Foreign ? n.IsForeign : !n.IsForeign && n.Source.Length > 0)
            .OrderBy(n => n.NewName.Length == 0).ToList(); // those with something to look at first
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanTranslate));
        NotifyChosen();
    }

    private void NotifyChosen()
    {
        OnPropertyChanged(nameof(ChosenCount));
        OnPropertyChanged(nameof(CanRename));
        OnPropertyChanged(nameof(RenameText));
        OnPropertyChanged(nameof(AreAllChosen));
    }

    /// <summary>Ticks everything in the list that has a new name, or nothing.</summary>
    public void ChooseAll(bool isChosen)
    {
        foreach (var name in Names)
            name.IsChosen = isChosen && name.CanBeChosen;
    }

    private Dictionary<long, DateOnly> Wanted => _all.GroupBy(n => n.Picture.PictureId).ToDictionary(g => g.Key, g => g.First().File.Date!.Value);

    /// <summary>How much <see cref="FindTitlesAsync"/> is going to download, or null when that is not worth asking about.</summary>
    public async Task<string?> DescribeSearchAsync()
    {
        if (IsBusy)
            return null;
        IsBusy = true;
        try
        {
            Message = "Loading the lists of Bing's English editions…";
            var wanted = Wanted;
            var (images, megabytes) = await Task.Run(() => titles.EstimateAsync(wanted));
            Message = "";
            return megabytes < 100 ? null : string.Create(CultureInfo.InvariantCulture,
                $"This downloads {images:N0} pictures, about {megabytes / 1000.0:0.0} GB, to compare them with yours. It takes some minutes. What they look like is remembered, so the next time is quick; the pictures themselves are not kept.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Uses the titles from Bing's English editions wherever the picture was shown there, too.</summary>
    public async Task FindTitlesAsync()
    {
        if (IsBusy)
            return;
        IsBusy = IsSearching = true;
        using var search = _search = new CancellationTokenSource();
        var ct = search.Token; // progress may still be reported when the source is gone
        try
        {
            Message = "Loading the lists of Bing's English editions…";
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (IsSearching && !ct.IsCancellationRequested && (p.Done % 20 == 0 || p.Done == p.Total))
                    Message = string.Create(CultureInfo.InvariantCulture, $"Comparing with Bing's English editions: {p.Done:N0} of {p.Total:N0}");
            });
            var wanted = Wanted;
            var (found, failures) = await Task.Run(() => titles.FindAsync(wanted, progress, ct), ct);

            int foreign = 0, better = 0;
            foreach (var name in _all)
            {
                if (!found.TryGetValue(name.Picture.PictureId, out var image) || name.Source == NameViewModel.FromUser)
                    continue;
                var title = ForeignCaption.Tidy(image.Caption);
                if (title.Equals(name.OldName, StringComparison.OrdinalIgnoreCase))
                    continue;
                // An English name may be fine as it is; that is for the user to say.
                name.Suggest(title, NameViewModel.FromBing, choose: name.IsForeign);
                if (name.IsForeign)
                    foreign++;
                else
                    better++;
            }
            Message = $"Found Bing's title for {foreign} names that are not in English, and maybe a better one for {better} others."
                + (failures > 0 ? $" {failures} images could not be loaded; searching again tries only those." : "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Message = "Stopped. Searching again goes on from here.";
        }
        finally
        {
            _search = null;
            IsBusy = IsSearching = false;
            Filter();
        }
    }

    public void StopSearch() => _search?.Cancel();

    /// <summary>Has Azure translate the names that have no suggestion yet.</summary>
    /// <returns>False when the user has to enter the key first, or again.</returns>
    public async Task<bool> TranslateAsync()
    {
        if (IsBusy)
            return true;
        if (accounts.Load() is not { } account)
            return false;
        IsBusy = true;
        var names = Untranslated;
        int done = 0, unchanged = 0;
        try
        {
            foreach (var batch in names.GroupBy(n => n.File.Market!).SelectMany(g => g.Chunk(AzureTranslator.BatchSize)))
            {
                Message = string.Create(CultureInfo.InvariantCulture, $"Translating: {done:N0} of {names.Count:N0}");
                var market = batch[0].File.Market!;
                var texts = batch.Select(n => ForeignCaption.Prepare(n.OldName, market)).ToList();
                var translated = await translator.ToEnglishAsync(texts, market.Language, account);
                var english = new List<string>();
                foreach (var (name, text) in batch.Zip(translated))
                {
                    var title = ForeignCaption.Tidy(text);
                    // What counts is the file name that would come out.
                    if (title.Length > 0 && PictureFileName.GetCaption(PictureFileName.Create(name.File.Date!.Value, market, title)) == name.OldName)
                    {
                        title = name.OldName;
                        english.Add(name.File.Path);
                    }
                    name.Suggest(title, NameViewModel.FromAzure, choose: true);
                }
                library.NoteEnglishNames(english);
                unchanged += english.Count;
                done += batch.Length;
            }
            Message = string.Create(CultureInfo.InvariantCulture, $"Translated {done:N0} names. Look through them, then rename.")
                + (unchanged > 0 ? string.Create(CultureInfo.InvariantCulture, $" {unchanged:N0} stay as they are and will not be listed again.") : "");
            return true;
        }
        catch (TranslationException e)
        {
            Message = (done > 0 ? string.Create(CultureInfo.InvariantCulture, $"Translated {done:N0} of {names.Count:N0}. ") : "") + e.Message;
            return !e.IsAccountWrong;
        }
        finally
        {
            IsBusy = false;
            Filter();
        }
    }

    public string AccountRegion => accounts.Load()?.Region ?? "";

    public void SetAccount(string key, string region) =>
        accounts.Save(new TranslatorAccount(key.Trim(), region.Replace(" ", "").ToLowerInvariant())); // "West Europe" is westeurope

    public void RemoveAccount()
    {
        accounts.Delete();
        Message = "The key was removed from this computer.";
    }

    /// <summary>Renames the ticked files of the list on screen.</summary>
    public async Task RenameAsync()
    {
        if (!CanRename)
            return;
        var changes = Names.Where(n => n.IsChosen && n.CanBeChosen).Select(n => (n.File, n.NewName.Trim())).ToList();
        await ChangeFilesAsync(() => renamer.Apply(changes), "Renamed");
    }

    public async Task UndoAsync()
    {
        if (!CanUndo)
            return;
        RememberSuggestions();
        foreach (var rename in library.GetLastRenames().Renames)
            if (_suggestions.TryGetValue(rename.OldPath, out var s))
                _suggestions[rename.OldPath] = s with { IsChosen = false };
        await ChangeFilesAsync(renamer.UndoLast, "Gave the old names back to");
    }

    private async Task ChangeFilesAsync(Func<RenameResult> change, string what)
    {
        IsBusy = true;
        try
        {
            var result = await Task.Run(change);
            await LoadAsync();
            Message = string.Create(CultureInfo.InvariantCulture, $"{what} {result.Renamed:N0} {(result.Renamed == 1 ? "file" : "files")}.")
                + (result.Failures.Count > 0 ? $" {result.Failures.Count} kept their name, e.g. {result.Failures[0].Path}: {result.Failures[0].Reason}" : "");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
