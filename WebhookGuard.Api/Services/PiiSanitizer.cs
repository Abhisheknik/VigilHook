using System.Text.Json;
using System.Text.Json.Nodes;

namespace WebhookGuard.Api.Services;

public sealed class PiiSanitizer : IPiiSanitizer
{
    private static readonly string[] PiiKeyFragments =
    [
        "name",
        "phone",
        "mobile",
        "ssn",
        "pan",
        "aadhaar",
        "address",
        "token",
        "secret",
        "password",
        "account"
    ];

    private static readonly HashSet<string> ReadableMetadataKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "event_type",
        "status",
        "deal_stage",
        "job_code",
        "currency"
    };

    public string Sanitize(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return rawJson;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(rawJson);
        }
        catch (JsonException)
        {
            return """{"_invalid_json":true}""";
        }

        if (root is null)
        {
            return "null";
        }

        SanitizeNode(root, currentKey: null);
        return root.ToJsonString();
    }

    private static void SanitizeNode(JsonNode node, string? currentKey)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var kvp in obj.ToList())
                {
                    if (kvp.Value is null) continue;

                    if (kvp.Value is JsonValue val && val.TryGetValue<string>(out var strVal))
                    {
                        obj[kvp.Key] = JsonValue.Create(SanitizeString(kvp.Key, strVal));
                    }
                    else
                    {
                        SanitizeNode(kvp.Value, kvp.Key);
                    }
                }
                break;

            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    var item = arr[i];
                    if (item is null) continue;

                    if (item is JsonValue val && val.TryGetValue<string>(out var strVal))
                    {
                        arr[i] = JsonValue.Create(SanitizeString(currentKey, strVal));
                    }
                    else
                    {
                        SanitizeNode(item, currentKey);
                    }
                }
                break;
        }
    }

    private static string SanitizeString(string? key, string value)
    {
        if (value.Contains('@', StringComparison.Ordinal))
        {
            return "[REDACTED_EMAIL]";
        }

        if (!string.IsNullOrEmpty(key))
        {
            foreach (var fragment in PiiKeyFragments)
            {
                if (key.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                {
                    return "[REDACTED_PII]";
                }
            }

            if (ReadableMetadataKeys.Contains(key) || IsIdKey(key))
            {
                return value;
            }
        }

        return $"STR_{value.Length}_CHARS";
    }

    private static bool IsIdKey(string key) =>
        key.Equals("id", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("_id", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("Id", StringComparison.Ordinal);
}
