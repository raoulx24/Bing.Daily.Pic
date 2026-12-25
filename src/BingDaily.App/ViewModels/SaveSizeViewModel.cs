using BingDaily.Core;
using BingDaily.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BingDaily.App.ViewModels;

/// <summary>The user's choice between 1080p and 4K for saving, remembered between runs.</summary>
public sealed partial class SaveSizeViewModel : ObservableObject
{
    private readonly PictureSaver _saver;
    private readonly SettingsStore _settings;

    public SaveSizeViewModel(PictureSaver saver, SettingsStore settings)
    {
        _saver = saver;
        _settings = settings;
        _saver.Size = settings.Current.SaveSize;
    }

    public string Text => GetText(Size);

    public SaveSize Size
    {
        get => _saver.Size;
        set
        {
            if (value == _saver.Size)
                return;
            _saver.Size = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Text));
            _settings.Update(s => s with { SaveSize = value });
        }
    }

    public static string GetText(SaveSize size) => size == SaveSize.FourK ? "4K" : "1080p";
}
