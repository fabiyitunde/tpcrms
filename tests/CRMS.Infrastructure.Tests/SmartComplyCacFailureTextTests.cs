using System.Net;
using CRMS.Infrastructure.ExternalServices.SmartComply;
using Xunit;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// What a case officer reads when a CAC lookup fails: the vendor's exact message, with only the JSON
/// wrapper and the vendor's name removed, plus their error code in brackets. The exact wording is kept
/// because it is what identifies the failure and what gets raised with the vendor; bank staff do not
/// need to know which vendor it is. Placeholder registration number only.
/// </summary>
public class SmartComplyCacFailureTextTests
{
    private const string Rc = "1234567";

    [Fact]
    public void The_vendors_message_comes_through_word_for_word_with_its_code_and_without_the_json()
    {
        const string body = """{"status":"failed","data":{"error_code":"NOT_FOUND"},"message":"Corporate Affairs Commission Advanced (CAC) check failed: CAC not found. Provide a valid CAC"}""";

        var text = SmartComplyProvider.CacFailureText(HttpStatusCode.BadRequest, body, Rc);

        Assert.Equal("Corporate Affairs Commission Advanced (CAC) check failed: CAC not found. Provide a valid CAC [NOT_FOUND]", text);
        AssertNoWrapper(text);
    }

    [Fact]
    public void A_message_without_a_code_is_shown_as_it_is()
    {
        const string body = """{"status":"failed","data":[],"message":"Registration Number, Company Name and Company Type are required"}""";
        Assert.Equal("Registration Number, Company Name and Company Type are required",
            SmartComplyProvider.CacFailureText(HttpStatusCode.BadRequest, body, Rc));
    }

    [Fact]
    public void The_vendors_name_is_removed_and_the_sentence_tidied()
    {
        const string body = """{"status":"failed","data":[],"message":"Sorry, SmartComply cannot process your check at the moment. Please try again in a few minutes."}""";
        var text = SmartComplyProvider.CacFailureText(HttpStatusCode.BadRequest, body, Rc);
        Assert.Equal("Sorry, cannot process your check at the moment. Please try again in a few minutes.", text);
        AssertNoWrapper(text);
    }

    [Theory]
    [InlineData("Your account hasn't been verified for Identity Verification Suite", "Your account hasn't been verified for Identity Verification Suite")]
    [InlineData("Insufficient wallet balance. Please fund your SmartComply wallet and try again.", "Insufficient wallet balance. Please fund your wallet and try again.")]
    [InlineData("Authentication credentials were not provided.", "Authentication credentials were not provided.")]
    [InlineData("SmartComply's CAC service is unavailable", "CAC service is unavailable")]
    public void Other_vendor_messages_are_passed_through_minus_the_name(string vendorMessage, string expected)
    {
        var body = $$$"""{"status":"failed","data":[],"message":"{{{vendorMessage}}}"}""";
        Assert.Equal(expected, SmartComplyProvider.CacFailureText(HttpStatusCode.BadRequest, body, Rc));
    }

    [Fact]
    public void A_code_already_in_the_message_is_not_repeated()
    {
        const string body = """{"status":"failed","data":{"error_code":"NOT_FOUND"},"message":"NOT_FOUND: no such company"}""";
        Assert.Equal("NOT_FOUND: no such company", SmartComplyProvider.CacFailureText(HttpStatusCode.BadRequest, body, Rc));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "<html><body>502 Bad Gateway</body></html>", "CAC lookup failed (HTTP 502 BadGateway).")]
    [InlineData(HttpStatusCode.InternalServerError, "", "CAC lookup failed (HTTP 500 InternalServerError).")]
    [InlineData(HttpStatusCode.BadRequest, """{"status":"failed"}""", "CAC lookup failed (HTTP 400 BadRequest).")]
    public void A_body_with_no_message_falls_back_to_the_http_status(HttpStatusCode status, string body, string expected) =>
        Assert.Equal(expected, SmartComplyProvider.CacFailureText(status, body, Rc));

    [Fact]
    public void A_bare_text_body_is_shown_as_the_message() =>
        Assert.Equal("Service temporarily unavailable", SmartComplyProvider.CacFailureText(HttpStatusCode.ServiceUnavailable, "Service temporarily unavailable", Rc));

    [Fact]
    public void No_answer_at_all_shows_the_transport_error_without_the_vendors_host_name()
    {
        var text = SmartComplyProvider.CacUnreachableText(new HttpRequestException("No such host is known. (adhere-api.smartcomply.com:443)"));
        Assert.StartsWith("CAC lookup could not be completed: No such host is known.", text);
        AssertNoWrapper(text);
    }

    private static void AssertNoWrapper(string text)
    {
        Assert.DoesNotContain("SmartComply", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("{", text);
        Assert.DoesNotContain("\"message\"", text);
        Assert.DoesNotContain("API request failed", text);
    }
}
