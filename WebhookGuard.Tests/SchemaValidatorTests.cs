using WebhookGuard.Api.Models;
using WebhookGuard.Api.Services;
using Xunit;

namespace WebhookGuard.Tests;

public class SchemaValidatorTests
{
    private readonly SchemaValidator _sut = new();

    [Fact]
    public void Validate_ValidPayload_ReturnsIsValidTrue()
    {
        var schema = new IntegrationSchema
        {
            SourceName = "Workday",
            RequiredFieldsJson = """["candidate_id","email","job_code"]""",
            MappingRulesJson = "{}"
        };

        var result = _sut.Validate(
            """{"candidate_id":"WD-1","email":"a@b.com","job_code":"ENG-1"}""",
            schema);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorReason);
    }

    [Fact]
    public void Validate_DriftedPayloadWithoutRule_ReturnsMissingFieldError()
    {
        var schema = new IntegrationSchema
        {
            SourceName = "Workday",
            RequiredFieldsJson = """["candidate_id","email","job_code"]""",
            MappingRulesJson = "{}"
        };

        var result = _sut.Validate(
            """{"candidate_id":"WD-1","candidate_email":"a@b.com","job_code":"ENG-1"}""",
            schema);

        Assert.False(result.IsValid);
        Assert.Contains("email", result.ErrorReason);
    }

    [Fact]
    public void Validate_DriftedPayloadWithPromotedRule_AutoHealsAndNormalizes()
    {
        var schema = new IntegrationSchema
        {
            SourceName = "Workday",
            RequiredFieldsJson = """["candidate_id","email","job_code"]""",
            MappingRulesJson = """{"candidate_email":"email"}"""
        };

        var result = _sut.Validate(
            """{"candidate_id":"WD-1","candidate_email":"a@b.com","job_code":"ENG-1"}""",
            schema);

        Assert.True(result.IsValid);
        Assert.NotNull(result.NormalizedPayloadJson);
        Assert.Contains("\"email\":\"a@b.com\"", result.NormalizedPayloadJson);
    }
}
