using System.Text.Json;
using WebhookGuard.Api.Models;

namespace WebhookGuard.Api.Services;

public sealed record SchemaValidationResult(
    bool IsValid,
    string? ErrorReason = null,
    string? NormalizedPayloadJson = null);

public interface ISchemaValidator
{
    SchemaValidationResult Validate(string rawPayloadJson, IntegrationSchema schema);
}

/// <summary>
/// Validates incoming JSON payloads against an <see cref="IntegrationSchema"/>'s
/// required fields and any previously approved field mapping rules.
/// </summary>
public sealed class SchemaValidator : ISchemaValidator
{
    public SchemaValidationResult Validate(string rawPayloadJson, IntegrationSchema schema)
    {
        if (string.IsNullOrWhiteSpace(rawPayloadJson))
        {
            return new SchemaValidationResult(false, "Payload body is empty.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawPayloadJson);
        }
        catch (JsonException ex)
        {
            return new SchemaValidationResult(false, $"Invalid JSON payload: {ex.Message}");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new SchemaValidationResult(false, "Payload root must be a JSON object.");
            }

            var requiredFields = JsonSerializer.Deserialize<List<string>>(schema.RequiredFieldsJson) ?? [];
            var mappingRules = JsonSerializer.Deserialize<Dictionary<string, string>>(schema.MappingRulesJson)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Build a case-sensitive/insensitive lookup of payload properties.
            var payloadProps = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                payloadProps[prop.Name] = prop.Value;
            }

            // Determine which required fields are satisfied directly or via approved mapping rules (sourceField -> targetField).
            var missingFields = new List<string>();
            var appliedMappings = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

            foreach (var required in requiredFields)
            {
                if (payloadProps.ContainsKey(required))
                {
                    continue;
                }

                // Look for an approved mapping rule whose target is `required` and whose source key exists in payload.
                var matchedSource = mappingRules
                    .FirstOrDefault(kvp =>
                        string.Equals(kvp.Value, required, StringComparison.OrdinalIgnoreCase) &&
                        payloadProps.ContainsKey(kvp.Key));

                if (!string.IsNullOrEmpty(matchedSource.Key))
                {
                    appliedMappings[required] = payloadProps[matchedSource.Key];
                }
                else
                {
                    missingFields.Add(required);
                }
            }

            if (missingFields.Count > 0)
            {
                return new SchemaValidationResult(
                    false,
                    $"Schema drift detected. Missing required field(s): {string.Join(", ", missingFields)}");
            }

            string? normalizedJson = null;
            if (appliedMappings.Count > 0)
            {
                var merged = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    merged[prop.Name] = prop.Value.Clone();
                }

                foreach (var mapped in appliedMappings)
                {
                    merged[mapped.Key] = mapped.Value.Clone();
                }

                normalizedJson = JsonSerializer.Serialize(merged);
            }

            return new SchemaValidationResult(true, NormalizedPayloadJson: normalizedJson);
        }
    }
}
