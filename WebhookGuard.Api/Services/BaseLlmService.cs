using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebhookGuard.Api.Services;

public sealed class OllamaOptions
{
    public const string SectionName = "Ollama";
    public string BaseUrl { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "qwen2.5:7b";
}

public sealed class GroqOptions
{
    public const string SectionName = "Groq";
    public string BaseUrl { get; set; } = "https://api.groq.com/openai";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "qwen/qwen3-32b";
}

public sealed class OpenRouterOptions
{
    public const string SectionName = "OpenRouter";
    public string BaseUrl { get; set; } = "https://openrouter.ai/api/v1";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "openrouter/free";
}

/// <summary>
/// Shared base for OpenAI-compatible <c>/chat/completions</c> LLM repair providers
/// with strict JSON output and deterministic <see cref="JsonDocument"/> verification.
/// </summary>
public abstract class BaseLlmService(
    HttpClient httpClient,
    ILogger logger) : ILlmService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private const string SystemPrompt = """
        You are a strict JSON schema-drift repair engine.
        Your ONLY task is to map drifted/renamed keys from the incoming JSON payload to the expected target keys.
        NEVER fabricate, invent, or guess missing field values.
        NEVER include keys that do not exist in the incoming JSON payload.
        NEVER map to target keys that are not in the expected fields list.
        Respond ONLY with a strict JSON object matching this exact schema:
        {
          "fieldMappings": { "candidate_email": "email" },
          "confidence": 0.96,
          "reason": "Source payload renamed 'candidate_email' to match target field 'email'."
        }
        """;

    protected abstract string ProviderName { get; }
    protected abstract string ChatCompletionsUrl { get; }
    protected abstract string ModelName { get; }
    protected virtual string? BearerToken => null;

    protected virtual void ConfigureRequestHeaders(HttpRequestMessage request) { }

    protected static string BuildChatCompletionsUrl(string baseUrl)
    {
        var trimmed = baseUrl.TrimEnd('/');
        return trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? $"{trimmed}/chat/completions"
            : $"{trimmed}/v1/chat/completions";
    }

    public async Task<LlmRepairResult> ProposeFieldMappingAsync(
        string rawJson,
        IReadOnlyList<string> expectedFields,
        CancellationToken cancellationToken = default)
    {
        string? retryFeedback = null;

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var contentJson = await SendChatCompletionAsync(rawJson, expectedFields, retryFeedback, cancellationToken);
                var cleanedJson = StripMarkdownCodeFences(contentJson);
                var parsed = JsonSerializer.Deserialize<LlmProposalPayload>(cleanedJson, JsonOptions);

                if (parsed?.FieldMappings is null)
                {
                    retryFeedback = "Your previous response did not contain a valid 'fieldMappings' JSON object.";
                    logger.LogWarning(
                        "{Provider} attempt {Attempt} returned invalid JSON structure. {Feedback}",
                        ProviderName,
                        attempt,
                        retryFeedback);
                    continue;
                }

                var verificationError = VerifyMappings(rawJson, expectedFields, parsed.FieldMappings);
                if (verificationError is null)
                {
                    var mappingJson = JsonSerializer.Serialize(parsed.FieldMappings);
                    var confidence = Math.Clamp(parsed.Confidence, 0.0, 1.0);
                    var reason = string.IsNullOrWhiteSpace(parsed.Reason)
                        ? "AI-suggested field mapping."
                        : parsed.Reason;

                    return new LlmRepairResult(mappingJson, confidence, reason, IsVerified: true);
                }

                retryFeedback = verificationError;
                logger.LogWarning(
                    "{Provider} attempt {Attempt} failed deterministic verification (hallucinated key): {Error}",
                    ProviderName,
                    attempt,
                    verificationError);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                logger.LogWarning(
                    ex,
                    "{Provider} endpoint failed on attempt {Attempt}.",
                    ProviderName,
                    attempt);

                return new LlmRepairResult(
                    SuggestedMappingJson: "{}",
                    ConfidenceScore: 0.0,
                    Explanation: $"{ProviderName} LLM repair unavailable: {ex.Message}",
                    IsVerified: false);
            }
        }

        return new LlmRepairResult(
            SuggestedMappingJson: "{}",
            ConfidenceScore: 0.0,
            Explanation: $"Rejected after retry: {retryFeedback ?? "LLM hallucinated invalid keys."}",
            IsVerified: false);
    }

    internal static string? VerifyMappings(
        string rawJson,
        IReadOnlyList<string> expectedFields,
        IReadOnlyDictionary<string, string> fieldMappings)
    {
        if (fieldMappings.Count == 0)
        {
            return "fieldMappings was empty.";
        }

        using var doc = JsonDocument.Parse(rawJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return "RawPayloadJson is not a JSON object.";
        }

        var rawKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            rawKeys.Add(prop.Name);
        }

        var expectedSet = new HashSet<string>(expectedFields, StringComparer.Ordinal);

        foreach (var (sourceKey, targetKey) in fieldMappings)
        {
            if (!rawKeys.Contains(sourceKey))
            {
                return $"Hallucinated source key '{sourceKey}' does not exist in RawPayloadJson.";
            }

            if (!expectedSet.Contains(targetKey))
            {
                return $"Hallucinated target key '{targetKey}' does not exist in ExpectedFields.";
            }
        }

        return null;
    }

    internal static string StripMarkdownCodeFences(string content)
    {
        var trimmed = content.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewLine = trimmed.IndexOf('\n');
        if (firstNewLine < 0)
        {
            return trimmed;
        }

        var withoutOpening = trimmed[(firstNewLine + 1)..];
        var lastFence = withoutOpening.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence >= 0)
        {
            withoutOpening = withoutOpening[..lastFence];
        }

        return withoutOpening.Trim();
    }

    private async Task<string> SendChatCompletionAsync(
        string rawJson,
        IReadOnlyList<string> expectedFields,
        string? retryFeedback,
        CancellationToken cancellationToken)
    {
        var userPrompt = BuildUserPrompt(rawJson, expectedFields, retryFeedback);

        using var response = await SendPayloadAsync(userPrompt, includeResponseFormat: true, cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            logger.LogInformation(
                "{Provider} rejected response_format; retrying request without response_format.",
                ProviderName);
            using var fallbackResponse = await SendPayloadAsync(userPrompt, includeResponseFormat: false, cancellationToken);
            fallbackResponse.EnsureSuccessStatusCode();
            return await ExtractMessageContentAsync(fallbackResponse, cancellationToken);
        }

        response.EnsureSuccessStatusCode();
        return await ExtractMessageContentAsync(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendPayloadAsync(
        string userPrompt,
        bool includeResponseFormat,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ChatCompletionsUrl);
        if (!string.IsNullOrWhiteSpace(BearerToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken);
        }

        ConfigureRequestHeaders(request);

        var messages = new[]
        {
            new { role = "system", content = SystemPrompt },
            new { role = "user", content = userPrompt }
        };

        object payload = includeResponseFormat
            ? new
            {
                model = ModelName,
                temperature = 0.1,
                max_tokens = 1000,
                response_format = new { type = "json_object" },
                messages
            }
            : new
            {
                model = ModelName,
                temperature = 0.1,
                max_tokens = 1000,
                messages
            };

        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        return await httpClient.SendAsync(request, cancellationToken);
    }

    private static async Task<string> ExtractMessageContentAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(responseBody);

        return doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "{}";
    }

    private static string BuildUserPrompt(
        string rawJson,
        IReadOnlyList<string> expectedFields,
        string? retryFeedback)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ExpectedFields: {JsonSerializer.Serialize(expectedFields)}");
        sb.AppendLine("RawPayloadJson:");
        sb.AppendLine(rawJson);

        if (!string.IsNullOrWhiteSpace(retryFeedback))
        {
            sb.AppendLine();
            sb.AppendLine($"CORRECTION REQUIRED: Your previous output was rejected because: {retryFeedback}");
            sb.AppendLine("Only map keys that literally exist in RawPayloadJson to keys that literally exist in ExpectedFields.");
        }

        return sb.ToString();
    }

    private sealed class LlmProposalPayload
    {
        [JsonPropertyName("fieldMappings")]
        public Dictionary<string, string>? FieldMappings { get; set; }

        [JsonPropertyName("confidence")]
        public double Confidence { get; set; }

        [JsonPropertyName("reason")]
        public string? Reason { get; set; }
    }
}
