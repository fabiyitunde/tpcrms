using System.Net;
using System.Text.Json;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.SmartComply;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// The exact bodies the identity and fraud calls send, held against SmartComply's documentation
/// (docs.smartcomply.com, read 2026-12-02). An independent audit that day found four places where the
/// CRMS sent something the docs do not describe: NIN under "nin" instead of identification_number,
/// basic CAC with a lone rc_number instead of registration_number + company_name + company_type,
/// BVN advanced without date_of_birth, and the fraud check as JSON with its own field names instead of
/// multipart/form-data with identifier + identifier_type. The key lacked the identity and fraud
/// permissions, so SmartComply had never got far enough to refuse them.
/// </summary>
public class SmartComplyRequestShapeTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public string Body { get; set; } = """{"status":"success","message":"ok","data":{}}""";
        public string? Path { get; private set; }
        public string? ContentType { get; private set; }
        public string Content { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Path = request.RequestUri!.AbsolutePath;
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            Content = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    private static (SmartComplyProvider Provider, StubHandler Handler) Build()
    {
        var handler = new StubHandler();
        var settings = Options.Create(new SmartComplySettings { BaseUrl = "https://smartcomply.test", ApiKey = "k", UseMock = false });
        return (new SmartComplyProvider(new HttpClient(handler), settings, NullLogger<SmartComplyProvider>.Instance), handler);
    }

    private static Dictionary<string, JsonElement> Json(string body) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body)!;

    /// <summary>Reads a multipart body back into name/value pairs.</summary>
    private static Dictionary<string, string> Form(string body)
    {
        var parts = new Dictionary<string, string>();
        foreach (var chunk in body.Split("Content-Disposition: form-data; name=").Skip(1))
        {
            // .NET writes the part name unquoted (name=identifier); the docs' curl quotes it. Accept both.
            var name = chunk[..chunk.IndexOf("\r\n", StringComparison.Ordinal)].Split(';')[0].Trim().Trim('"');
            var afterHeaders = chunk.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
            var end = chunk.IndexOf("\r\n--", afterHeaders, StringComparison.Ordinal);
            parts[name] = chunk[afterHeaders..(end < 0 ? chunk.Length : end)];
        }
        return parts;
    }

    [Fact]
    public async Task NIN_goes_as_identification_number()
    {
        var (provider, handler) = Build();
        handler.Body = """{"status":"success","message":"ok","data":{"nin":"70123456789","firstname":"A","surname":"B"}}""";

        await provider.VerifyNinAsync("70123456789");

        Assert.Equal("/api/onboarding/nigeria_kyc/nin/", handler.Path);
        Assert.Equal("application/json", handler.ContentType);
        var json = Json(handler.Content);
        Assert.Equal("70123456789", json["identification_number"].GetString());
        Assert.DoesNotContain("nin", json.Keys);
    }

    [Fact]
    public async Task Basic_CAC_sends_the_three_fields_the_docs_require_with_digits_only()
    {
        var (provider, handler) = Build();

        await provider.VerifyCacAsync("RC1234567", " TEST COMPANY LTD ", "rc");

        Assert.Equal("/api/onboarding/nigeria_kyc/cac/", handler.Path);
        var json = Json(handler.Content);
        Assert.Equal("1234567", json["registration_number"].GetString());
        Assert.Equal("TEST COMPANY LTD", json["company_name"].GetString());
        Assert.Equal("RC", json["company_type"].GetString());
        Assert.DoesNotContain("rc_number", json.Keys);
    }

    [Fact]
    public async Task BVN_advanced_sends_the_date_of_birth_when_known_and_leaves_it_out_when_not()
    {
        var (provider, handler) = Build();

        await provider.VerifyBvnAdvancedAsync("22200000001", "1990-01-15");
        var withDob = Json(handler.Content);
        Assert.Equal("/api/onboarding/nigeria_kyc/bvn_advanced/", handler.Path);
        Assert.Equal("22200000001", withDob["bvn"].GetString());
        Assert.Equal("1990-01-15", withDob["date_of_birth"].GetString());

        await provider.VerifyBvnAdvancedAsync("22200000001");
        var without = Json(handler.Content);
        Assert.Equal("22200000001", without["bvn"].GetString());
        Assert.DoesNotContain("date_of_birth", without.Keys);
    }

    [Fact]
    public async Task Individual_fraud_check_is_multipart_with_identifier_and_identifier_type()
    {
        var (provider, handler) = Build();
        handler.Body = """{"status":"success","message":"ok","data":{"id":1,"fraud_risk_score":12,"recommendation":"approve","status":"reviewed","is_individual":true,"is_business":false}}""";
        var request = new SmartComplyIndividualLoanRequest(
            "ADA", "OKORO", "N", "1990-01-15", "Female", "Nigeria", "Lagos", "1 Test Street", "22200000001", "08000000000", "ada@example.test",
            null, null, null, 0, null, null, 5_000_000m, "Working capital", "Months", 12, true, 2_500_000.5m, false);

        var result = await provider.CheckIndividualLoanFraudAsync(request);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("/api/v1/loan/fraud_check/", handler.Path);
        Assert.Equal("multipart/form-data", handler.ContentType);
        var form = Form(handler.Content);
        Assert.Equal("22200000001", form["identifier"]);
        Assert.Equal("bvn", form["identifier_type"]);
        Assert.Equal("female", form["gender"]);
        Assert.Equal("months", form["loan_repayment_duration_type"]);
        Assert.Equal("5000000", form["loan_amount_requested"]);
        Assert.Equal("true", form["collateral_required"]);
        Assert.Equal("2500000.5", form["collateral"]);
        Assert.Equal("true", form["is_individual"]);
        Assert.Equal("false", form["run_aml_check"]);
        Assert.Equal("ADA", form["first_name"]);
        Assert.Equal("1990-01-15", form["date_of_birth"]);
        foreach (var notDocumented in new[] { "bvn", "identification_type", "identification_number", "other_name", "city", "collateral_value", "account_name" })
            Assert.DoesNotContain(notDocumented, form.Keys);
        Assert.DoesNotContain("employment_type", form.Keys);   // null fields are left out, not sent as "null"
    }

    [Fact]
    public async Task Business_fraud_check_sends_the_RC_number_as_the_docs_show_it()
    {
        var (provider, handler) = Build();
        handler.Body = """{"status":"Success","message":"ok","data":{"id":2,"fraud_risk_score":30,"recommendation":"review","status":"reviewed","is_individual":false,"is_business":true}}""";
        var request = new SmartComplyBusinessLoanRequest(
            "TEST COMPANY LTD", "1 Test Road, Abuja", "RC1234567", "Abuja", "Nigeria", null, "b@example.test", 0, null, "0000000001",
            5_000_000m, "Working capital", "months", 12, false, null, true);

        var result = await provider.CheckBusinessLoanFraudAsync(request);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("multipart/form-data", handler.ContentType);
        var form = Form(handler.Content);
        Assert.Equal("RC-1234567", form["identifier"]);
        Assert.Equal("rc_number", form["identifier_type"]);
        Assert.Equal("TEST COMPANY LTD", form["business_name"]);
        Assert.Equal("Abuja", form["city"]);
        Assert.Equal("0", form["annual_revenue"]);
        Assert.Equal("0000000001", form["account_number"]);
        Assert.Equal("true", form["is_business"]);
        Assert.Equal("true", form["run_aml_check"]);
        Assert.DoesNotContain("rc_number", form.Keys);
        Assert.DoesNotContain("phone_number", form.Keys);
    }

    [Theory]
    [InlineData("1234567", "RC-1234567")]
    [InlineData("RC1234567", "RC-1234567")]
    [InlineData("rc 1234567", "RC-1234567")]
    [InlineData("RC-1234567", "RC-1234567")]
    [InlineData("BN12345", "BN-12345")]
    [InlineData("IT/10056", "IT-10056")]
    public void The_business_identifier_takes_the_docs_form_whatever_the_caller_had(string given, string expected) =>
        Assert.Equal(expected, SmartComplyFraudForm.BusinessIdentifier(given));

    [Theory]
    [InlineData("Male", "male")]
    [InlineData("FEMALE", "female")]
    [InlineData("M", "male")]
    [InlineData("f", "female")]
    [InlineData(null, null)]
    public void Gender_is_lower_case_as_the_docs_enum_has_it(string? given, string? expected) =>
        Assert.Equal(expected, SmartComplyFraudForm.Gender(given));
}
