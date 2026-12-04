using System.Net;
using CRMS.Infrastructure.ExternalServices;
using Xunit;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// A core banking refusal reaches the case as the sentence core banking sent, not as its JSON. The
/// gateway and Fineract wrap their sentences differently; both are unwrapped the same way.
/// </summary>
public class CoreBankingErrorTextTests
{
    [Fact]
    public void The_gateways_error_sentence_is_shown_without_its_wrapper()
    {
        const string body = """{"error":"Savings account with external identifier 0000000029 does not exist","detailedMessage":"Core Banking Exception: Savings account with external identifier 0000000029 does not exist","httpStatus":"NOT_FOUND"}""";

        Assert.Equal("Savings account with external identifier 0000000029 does not exist",
            CoreBankingErrorText.Describe(HttpStatusCode.NotFound, body));
    }

    [Fact]
    public void Fineracts_field_errors_are_joined_into_sentences()
    {
        const string body = """
            {"developerMessage":"The request caused a data integrity issue to be fired by the database.",
             "httpStatusCode":"403","defaultUserMessage":"Request was understood but caused a domain rule violation.",
             "userMessageGlobalisationCode":"validation.msg.domain.rule.violation",
             "errors":[{"developerMessage":"Loan product with identifier 999 does not exist","defaultUserMessage":"Loan product with identifier 999 does not exist","userMessageGlobalisationCode":"error.msg.loanproduct.id.invalid","parameterName":"productId"},
                       {"defaultUserMessage":"The parameter principal must be greater than 0.","parameterName":"principal"}]}
            """;

        Assert.Equal("Loan product with identifier 999 does not exist. The parameter principal must be greater than 0.",
            CoreBankingErrorText.Describe(HttpStatusCode.BadRequest, body));
    }

    [Fact]
    public void Fineracts_top_level_message_is_used_when_there_is_no_field_list()
    {
        const string body = """{"developerMessage":"...","httpStatusCode":"404","defaultUserMessage":"Loan with identifier 261 does not exist","errors":[]}""";
        Assert.Equal("Loan with identifier 261 does not exist", CoreBankingErrorText.Describe(HttpStatusCode.NotFound, body));
    }

    [Fact]
    public void A_core_banking_exception_label_is_dropped()
    {
        const string body = """{"detailedMessage":"Core Banking Exception: Customer is dormant"}""";
        Assert.Equal("Customer is dormant", CoreBankingErrorText.Describe(HttpStatusCode.BadRequest, body));
    }

    [Theory]
    [InlineData("<html><body>502 Bad Gateway</body></html>", HttpStatusCode.BadGateway, "Core banking returned HTTP 502 (BadGateway).")]
    [InlineData("", HttpStatusCode.InternalServerError, "Core banking returned HTTP 500 (InternalServerError).")]
    [InlineData("""{"httpStatus":"FORBIDDEN"}""", HttpStatusCode.Forbidden, "Core banking returned HTTP 403 (Forbidden).")]
    public void A_body_with_no_sentence_falls_back_to_the_http_status(string body, HttpStatusCode status, string expected) =>
        Assert.Equal(expected, CoreBankingErrorText.Describe(status, body));

    [Fact]
    public void Plain_text_is_shown_as_it_is() =>
        Assert.Equal("Service Unavailable", CoreBankingErrorText.Describe(HttpStatusCode.ServiceUnavailable, "Service Unavailable"));

    [Fact]
    public void Nothing_shown_contains_braces()
    {
        var text = CoreBankingErrorText.Describe(HttpStatusCode.NotFound,
            """{"error":"Savings account with external identifier 0000000001 does not exist","detailedMessage":"x","httpStatus":"NOT_FOUND"}""");
        Assert.DoesNotContain("{", text);
        Assert.DoesNotContain("\"error\"", text);
    }
}
