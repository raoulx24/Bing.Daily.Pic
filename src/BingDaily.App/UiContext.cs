using Microsoft.UI.Dispatching;

namespace BingDaily.App;

/// <summary>
/// Continues async methods on the UI thread, like <see cref="DispatcherQueueSynchronizationContext"/>, but does not let their
/// errors end the app: what an async void method throws after its first await never gets to Application.UnhandledException.
/// </summary>
/// <param name="tryHandle">Returns false when the app cannot go on.</param>
internal sealed class UiContext(DispatcherQueue queue, Func<Exception, bool> tryHandle) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => queue.TryEnqueue(() =>
    {
        try
        {
            d(state);
        }
        catch (Exception e) when (tryHandle(e))
        {
            // Logged and shown.
        }
    });

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public override SynchronizationContext CreateCopy() => new UiContext(queue, tryHandle);
}
