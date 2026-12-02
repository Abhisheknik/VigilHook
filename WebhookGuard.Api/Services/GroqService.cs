using Microsoft.Extensions.Options;

namespace WebhookGuard.Api.Services;

/// <summary>
/// Cloud Groq implementation of <see cref="ILlmService"/> (default model: <c>qwen/qwen3-32b</c>).
/// </summary>
public sealed class GroqService(
    HttpClient httpClient,
    IOptions<GroqOptions> options,
    ILogger<GroqService> logger)
    : BaseLlmService(httpClient, logger)
{
    private readonly GroqOptions _options = options.Value;

    protected override string ProviderName => "Groq";
    protected override string ChatCompletionsUrl => BuildChatCompletionsUrl(_options.BaseUrl);
    protected override string ModelName => _options.Model;

    protected override string? BearerToken
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                throw new InvalidOperationException("Groq:ApiKey is not configured.");
            }

            return _options.ApiKey;
        }
    }
}
