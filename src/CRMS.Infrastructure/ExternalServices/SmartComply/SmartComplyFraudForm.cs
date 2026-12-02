using System.Globalization;
using CRMS.Domain.Interfaces;

namespace CRMS.Infrastructure.ExternalServices.SmartComply;

/// <summary>
/// Builds the body of a loan fraud check the way SmartComply documents it: multipart/form-data,
/// the subject's number in <c>identifier</c> with its kind in <c>identifier_type</c>, gender in
/// lower case, booleans as "true"/"false", and only the fields the docs list. Until 2026-12-02 the
/// CRMS posted JSON with its own field names (bvn, rc_number, identification_type); SmartComply
/// never saw them because the key lacked the fraud permission, but they would have been refused.
/// </summary>
public static class SmartComplyFraudForm
{
    public static MultipartFormDataContent Individual(SmartComplyIndividualLoanRequest r)
    {
        var form = new MultipartFormDataContent();
        Add(form, "first_name", r.FirstName);
        Add(form, "last_name", r.LastName);
        Add(form, "date_of_birth", r.DateOfBirth);
        Add(form, "gender", Gender(r.Gender));
        Add(form, "country", r.Country);
        Add(form, "identifier", r.Bvn);
        Add(form, "identifier_type", "bvn");
        Add(form, "current_address", r.CurrentAddress);
        Add(form, "phone_number", r.PhoneNumber);
        Add(form, "email_address", r.EmailAddress);
        Add(form, "employment_type", r.EmploymentType);
        Add(form, "job_role", r.JobRole);
        Add(form, "employer_name", r.EmployerName);
        Add(form, "annual_income", Number(r.AnnualIncome));
        Add(form, "bank_name", r.BankName);
        Add(form, "account_number", r.AccountNumber);
        AddLoanTerms(form, r.LoanAmountRequested, r.PurposeOfLoan, r.LoanRepaymentDurationType, r.LoanRepaymentDurationValue, r.CollateralRequired, r.CollateralValue, r.RunAmlCheck);
        Add(form, "is_individual", "true");
        return form;
    }

    public static MultipartFormDataContent Business(SmartComplyBusinessLoanRequest r)
    {
        var form = new MultipartFormDataContent();
        Add(form, "business_name", r.BusinessName);
        Add(form, "business_address", r.BusinessAddress);
        Add(form, "city", r.City);
        Add(form, "country", r.Country);
        Add(form, "identifier", BusinessIdentifier(r.RcNumber));
        Add(form, "identifier_type", "rc_number");
        Add(form, "phone_number", r.PhoneNumber);
        Add(form, "email_address", r.EmailAddress);
        Add(form, "annual_revenue", Number(r.AnnualRevenue));
        Add(form, "bank_name", r.BankName);
        Add(form, "account_number", r.AccountNumber);
        AddLoanTerms(form, r.LoanAmountRequested, r.PurposeOfLoan, r.LoanRepaymentDurationType, r.LoanRepaymentDurationValue, r.CollateralRequired, r.CollateralValue, r.RunAmlCheck);
        Add(form, "is_business", "true");
        return form;
    }

    /// <summary>The docs' own example is "RC-123456": the registry prefix, a hyphen, the digits.
    /// Accepts "1293953", "RC1293953", "RC 1293953" or "BN-12345" and keeps the prefix it finds.</summary>
    public static string BusinessIdentifier(string rcNumber)
    {
        var trimmed = (rcNumber ?? "").Trim();
        var prefix = "RC";
        foreach (var p in new[] { "RC", "BN", "IT" })
        {
            if (trimmed.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                prefix = p;
                trimmed = trimmed[p.Length..];
                break;
            }
        }
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        return digits.Length == 0 ? rcNumber?.Trim() ?? "" : $"{prefix}-{digits}";
    }

    /// <summary>SmartComply's enum is "male" / "female".</summary>
    public static string? Gender(string? gender) => gender?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "m" => "male",
        "f" => "female",
        var g => g,
    };

    private static void AddLoanTerms(MultipartFormDataContent form, decimal amount, string? purpose, string durationType, int durationValue, bool collateralRequired, decimal? collateralValue, bool runAml)
    {
        Add(form, "loan_amount_requested", Number(amount));
        Add(form, "purpose_of_loan", purpose);
        Add(form, "loan_repayment_duration_type", durationType?.Trim().ToLowerInvariant());
        Add(form, "loan_repayment_duration_value", durationValue.ToString(CultureInfo.InvariantCulture));
        Add(form, "collateral_required", Bool(collateralRequired));
        if (collateralValue is { } cv)
            Add(form, "collateral", Number(cv));
        Add(form, "run_aml_check", Bool(runAml));
    }

    private static void Add(MultipartFormDataContent form, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        form.Add(new StringContent(value), name);
    }

    private static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Bool(bool value) => value ? "true" : "false";
}
