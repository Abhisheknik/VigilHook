using Microsoft.Extensions.Options;

namespace WebhookGuard.Api.Services;

/// <summary>
/// Local Ollama implementation of <see cref="ILlmService"/> (default model: <c>qwen2.5:7b</c>).
/// </summary>
public sealed class OllamaService(
    HttpClient httpClient,
    IOptions<OllamaOptions> options,
    ILogger<OllamaService> logger)
    : BaseLlmService(httpClient, logger)
{
    private readonly OllamaOptions _options = options.Value;

    protected override string ProviderName => "Ollama";
    protected override string ChatCompletionsUrl => BuildChatCompletionsUrl(_options.BaseUrl);
    protected override string ModelName => _options.Model;
}
