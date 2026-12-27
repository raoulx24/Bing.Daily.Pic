using System.Net;
using SkiaSharp;

namespace BingDaily.Core.Tests;

/// <summary>A temporary folder, deleted afterwards.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("bing-daily-tests-").FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>Answers from a function instead of the network, and remembers what was asked.</summary>
public sealed class FakeHttp(Func<string, byte[]?> respond) : HttpMessageHandler
{
    private readonly List<string> _requests = [];

    public IReadOnlyList<string> Requests { get { lock (_requests) return _requests.ToList(); } }
    public bool Offline { get; set; }

    public HttpClient Client() => new(this);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.AbsoluteUri;
        lock (_requests)
            _requests.Add(url);
        if (Offline)
            throw new HttpRequestException("offline");
        return Task.FromResult(respond(url) is { } content
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

public sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

public static class TestPictures
{
    /// <summary>A picture made of soft random blobs: the same seed gives the same picture at any size and quality.</summary>
    public static byte[] Create(int seed, int width = 1920, int height = 1080, int quality = 90)
    {
        var random = new Random(seed);
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.Gray);
        for (var i = 0; i < 60; i++)
        {
            var center = new SKPoint(random.NextSingle() * width, random.NextSingle() * height);
            var radius = (0.05f + random.NextSingle() * 0.2f) * width;
            var color = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            using var paint = new SKPaint();
            paint.Shader = SKShader.CreateRadialGradient(center, radius, [color, color.WithAlpha(0)], SKShaderTileMode.Clamp);
            surface.Canvas.DrawCircle(center, radius, paint);
        }
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }

    /// <summary>Cuts a part out of a picture and blows it up to the size of the whole.</summary>
    public static byte[] Crop(byte[] content, float x, float y, float size)
    {
        using var whole = SKImage.FromEncodedData(content);
        using var surface = SKSurface.Create(new SKImageInfo(whole.Width, whole.Height));
        surface.Canvas.DrawImage(whole, new SKRect(x * whole.Width, y * whole.Height, (x + size) * whole.Width, (y + size) * whole.Height),
            new SKRect(0, 0, whole.Width, whole.Height), new SKSamplingOptions(SKFilterMode.Linear));
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    public static MarketImage Image(string market, string date, string bingId, string caption = "A picture") =>
        new(Markets.Find(market)!, DateOnly.Parse(date), caption, null, null, null, bingId, new Uri($"https://bing.npanuhin.me/{bingId}.jpg"));
}

/// <summary>Runs a test as the app runs its view models: everything after an await comes back to one thread.</summary>
public sealed class UiThread : SynchronizationContext
{
    private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> _queue = [];

    public override void Post(SendOrPostCallback callback, object? state)
    {
        try
        {
            _queue.Add((callback, state));
        }
        catch (InvalidOperationException)
        {
            // Something that the test did not wait for, such as counting again, ended after it.
        }
    }

    public static Task Run(Func<Task> test) => Task.Factory.StartNew(() =>
    {
        var context = new UiThread();
        SetSynchronizationContext(context);
        var running = test();
        running.ContinueWith(_ => context._queue.CompleteAdding(), TaskScheduler.Default);
        foreach (var (callback, state) in context._queue.GetConsumingEnumerable())
            callback(state);
        running.GetAwaiter().GetResult();
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
