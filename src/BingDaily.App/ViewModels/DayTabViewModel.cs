using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BingDaily.App.ViewModels;

/// <summary>A day in the strip of recent days.</summary>
public sealed partial class DayTabViewModel(DateOnly date) : ObservableObject
{
    public DateOnly Date => date;
    public string Weekday => date.ToString("ddd", CultureInfo.InvariantCulture);
    public string Label => date.ToString("d MMM", CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    /// <summary>How many saved pictures are dated this day.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SavedText), nameof(AccessibleName))]
    public partial int SavedCount { get; set; }

    public string SavedText => SavedCount > 0 ? $"✓ {SavedCount}" : "–";
    public string AccessibleName => $"{Weekday} {Label}, {(SavedCount > 0 ? $"{SavedCount} saved" : "nothing saved")}";
}
