namespace BingDaily.Core;

/// <summary>The settings while the app runs; every change is written at once.</summary>
public sealed class SettingsStore(AppSettings settings, string path)
{
    public AppSettings Current { get; private set; } = settings;

    public void Update(Func<AppSettings, AppSettings> change)
    {
        Current = change(Current);
        try
        {
            Current.Save(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The choice still counts until the app is closed.
        }
    }
}
