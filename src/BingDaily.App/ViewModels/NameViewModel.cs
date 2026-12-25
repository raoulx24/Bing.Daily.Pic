using System.Globalization;
using BingDaily.Core;
using BingDaily.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BingDaily.App.ViewModels;

/// <summary>A saved file with the name it has and the one it could get.</summary>
public sealed partial class NameViewModel(PictureViewModel picture, LibraryFile file, bool isForeign) : ObservableObject
{
    public const string FromBing = "Bing's own", FromAzure = "translated", FromUser = "yours";

    private bool _isSuggesting;

    public PictureViewModel Picture { get; } = picture;
    public LibraryFile File { get; } = file;
    public string OldName { get; } = PictureFileName.GetCaption(file.Path);

    /// <summary>The name is not in English; otherwise it only could be better.</summary>
    public bool IsForeign { get; } = isForeign;

    public string Origin { get; } = $"{file.Date?.ToString("d MMM yyyy", CultureInfo.InvariantCulture)} · {file.Market?.Name}";

    /// <summary>The user can change it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBeChosen))]
    public partial string NewName { get; set; } = "";

    /// <summary>Where the new name comes from.</summary>
    [ObservableProperty]
    public partial string Source { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    public bool CanBeChosen => !string.IsNullOrWhiteSpace(NewName) && NewName.Trim() != OldName;

    public void Suggest(string name, string source, bool choose)
    {
        _isSuggesting = true;
        NewName = name;
        _isSuggesting = false;
        Source = name.Length == 0 ? "" : name == OldName ? "no change" : source;
        IsChosen = choose && CanBeChosen;
    }

    partial void OnNewNameChanged(string value)
    {
        if (_isSuggesting)
            return;
        Source = value.Length == 0 ? "" : FromUser;
        IsChosen = CanBeChosen;
    }
}
