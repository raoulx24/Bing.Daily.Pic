using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace BingDaily.Core.Translation;

/// <param name="Region">As shown beside the key in the Azure portal, e.g. "westeurope" or "global".</param>
public sealed record TranslatorAccount(string Key, string Region);

/// <summary>Where the user's translator key is kept.</summary>
public interface ITranslatorAccountStore
{
    TranslatorAccount? Load();
    void Save(TranslatorAccount account);
    void Delete();
}

/// <summary>Microsoft's Azure Translator. The free tier (F0) covers 2 million characters a month.</summary>
public sealed class AzureTranslator(HttpClient http)
{
    private const string Url = "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=en&from=";

    /// <summary>How many texts to send at once; the service allows 1,000 with 50,000 characters together.</summary>
    public const int BatchSize = 100;

    /// <param name="language">Of all the texts, e.g. "ja".</param>
    /// <param name="texts">At most <see cref="BatchSize"/>.</param>
    /// <exception cref="TranslationException">With a message for the user.</exception>
    public async Task<IReadOnlyList<string>> ToEnglishAsync(IReadOnlyList<string> texts, string language, TranslatorAccount account, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url + (language == "zh" ? "zh-Hans" : language));
        request.Content = JsonContent.Create(texts.Select(t => new { Text = t }), options: JsonSerializerOptions.Default);
        if (!request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", account.Key)
            || !request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Region", account.Region))
            throw new TranslationException("The key or the region contains characters that cannot be in it.", isAccountWrong: true);

        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw await ExplainAsync(response, ct);
            var results = await response.Content.ReadFromJsonAsync<List<Result>>(ct);
            var translated = results?.Select(r => r.Translations?.FirstOrDefault()?.Text?.Trim() ?? "").ToList() ?? [];
            return translated.Count == texts.Count ? translated : throw new TranslationException("Azure Translator gave an unexpected answer.");
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or JsonException)
        {
            throw new TranslationException("Azure Translator could not be reached: " + e.Message);
        }
    }

    private static async Task<TranslationException> ExplainAsync(HttpResponseMessage response, CancellationToken ct)
    {
        Failure? failure = null;
        try
        {
            failure = await response.Content.ReadFromJsonAsync<Failure>(ct);
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or NotSupportedException)
        {
            // The status has to do.
        }
        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new TranslationException("Azure did not accept the key together with this region.", isAccountWrong: true),
            HttpStatusCode.Forbidden => new TranslationException("Azure refused: the free amount for this month is probably used up. " + failure?.Error?.Message),
            HttpStatusCode.TooManyRequests => new TranslationException("Azure wants a break after so many texts. Try again in a few minutes."),
            _ => new TranslationException($"Azure Translator reported a problem ({(int)response.StatusCode}). {failure?.Error?.Message}".TrimEnd()),
        };
    }

    private sealed record Result(List<Translation>? Translations);

    private sealed record Translation(string? Text);

    private sealed record Failure(FailureDetails? Error);

    private sealed record FailureDetails(string? Message);
}

public sealed class TranslationException(string message, bool isAccountWrong = false) : Exception(message)
{
    /// <summary>The user has to enter the key or region again.</summary>
    public bool IsAccountWrong => isAccountWrong;
}
