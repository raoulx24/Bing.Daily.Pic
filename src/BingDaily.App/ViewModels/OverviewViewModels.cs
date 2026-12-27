using System.Globalization;
using BingDaily.Core;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BingDaily.App.ViewModels;

/// <summary>A row of the overview.</summary>
public sealed record OverviewYearViewModel(int Year, IReadOnlyList<OverviewMonthViewModel> Months);

/// <summary>How many pictures are missing in a month.</summary>
public sealed partial class OverviewMonthViewModel(DateOnly month) : ObservableObject
{
    public DateOnly Month => month;

    /// <summary>Null when nothing can be known: it is still to come, or before the first picture of the chosen countries.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Exists), nameof(IsChecked), nameof(IsComplete), nameof(Text), nameof(Explanation), nameof(AccessibleName))]
    public partial MonthCount? Count { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial bool IsSelected { get; set; }

    public string AccessibleName => Explanation + (IsSelected ? ", selected" : "");

    public bool Exists => Count is not null;
    public bool IsChecked => Count is { Unchecked: 0 };
    public bool IsComplete => Count is { Unchecked: 0, Missing: 0 };

    public string Text => Count is null ? "" : !IsChecked ? "?" : IsComplete ? "✓" : Count.Missing.ToString(CultureInfo.InvariantCulture);

    public string Explanation => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture) + ": "
        + (Count is null ? "no pictures" : !IsChecked ? "not checked yet" : IsComplete ? "nothing missing" : $"{Count.Missing} missing" + (Count.Unsure > 0 ? $", {Count.Unsure} to compare" : ""));
}
