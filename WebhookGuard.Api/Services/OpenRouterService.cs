using Microsoft.Extensions.Options;

namespace WebhookGuard.Api.Services;

/// <summary>
/// OpenRouter implementation of <see cref="ILlmService"/> (default model: <c>openrouter/free</c>).
/// </summary>
public sealed class OpenRouterService(
    HttpClient httpClient,
    IOptions<OpenRouterOptions> options,
    ILogger<OpenRouterService> logger)
    : BaseLlmService(httpClient, logger)
{
    private readonly OpenRouterOptions _options = options.Value;

    protected override string ProviderName => "OpenRouter";
    protected override string ChatCompletionsUrl => BuildChatCompletionsUrl(_options.BaseUrl);
    protected override string ModelName => _options.Model;

    protected override string? BearerToken
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                throw new InvalidOperationException("OpenRouter:ApiKey is not configured.");
            }

            return _options.ApiKey;
        }
    }

    protected override void ConfigureRequestHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("HTTP-Referer", "https://vigilhook.dev");
        request.Headers.TryAddWithoutValidation("X-Title", "VigilHook");
    }
}
