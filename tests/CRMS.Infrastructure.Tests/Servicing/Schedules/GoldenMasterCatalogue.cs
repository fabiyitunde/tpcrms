using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;

namespace CRMS.Infrastructure.Tests.Servicing.Schedules;

/// <summary>One instalment as core banking's calculateLoanSchedule answered it.</summary>
public sealed record GoldenRow(int Period, DateOnly Due, decimal Principal, decimal Interest, decimal Total, decimal Balance);

public sealed record GoldenSchedule(IReadOnlyList<GoldenRow> Rows, decimal TotalInterest, decimal TotalRepayment)
{
    public GoldenRow this[int period] => Rows.Single(r => r.Period == period);
}

/// <summary>
/// One golden-master case of CRMS-LR-004 (the issue's AM-001 to AM-017 and AM-025/026): the product
/// settings, the request, and the figures expected from an independent reference (textbook formula with
/// per-period kobo rounding, worked out outside the CRMS and core banking, or core banking's own figures
/// recorded from the sandbox). <see cref="Reference"/> and <see cref="Difference"/> say where each
/// expectation came from and, when core banking's figure differs from the textbook one, why.
/// </summary>
public sealed record GoldenCase(
    string Id,
    string Scenario,
    SimLoanProduct Product,
    Dictionary<string, object> Request,
    string Reference,
    string Difference,
    SimCalendar? Calendar = null);

/// <summary>
/// The golden-master catalogue. The same requests run against the core banking simulator (every build) and,
/// in <c>AmortisationGoldenMasterLiveIntegrationTests</c>, against the sandbox's own calculator on the test
/// products BOA's core banking team sets up (never in the default test filter).
/// </summary>
public static class GoldenMasterCatalogue
{
    public static readonly DateOnly June1 = new(2026, 6, 1);

    public static SimLoanProduct Product(int id, string name, bool equalInstallments = false, bool flat = false,
        SimInterestPeriod period = SimInterestPeriod.SameAsRepaymentPeriod, int daysInYear = 1, int daysInMonth = 1,
        int? multiplesOf = null) =>
        new(id, name, name[..4].ToUpperInvariant(), 12m, 12, 1, equalInstallments, flat, "NGN")
        {
            InterestPeriod = period,
            DaysInYear = daysInYear,
            DaysInMonth = daysInMonth,
            InstallmentAmountInMultiplesOf = multiplesOf,
        };

    public static Dictionary<string, object> Body(int productId, decimal principal, int repayments, decimal rate, DateOnly disbursed,
        int amortisation, int interestType = 0, int interestPeriod = 1, int every = 1, int frequency = 2,
        params (string Key, object Value)[] extra)
    {
        var body = new Dictionary<string, object>
        {
            ["dateFormat"] = "dd MMMM yyyy",
            ["locale"] = "en",
            ["productId"] = productId,
            ["loanType"] = "individual",
            ["principal"] = principal,
            ["loanTermFrequency"] = repayments * every,
            ["loanTermFrequencyType"] = frequency,
            ["numberOfRepayments"] = repayments,
            ["repaymentEvery"] = every,
            ["repaymentFrequencyType"] = frequency,
            ["interestRatePerPeriod"] = rate,
            ["interestRateFrequencyType"] = 3,
            ["amortizationType"] = amortisation,
            ["interestType"] = interestType,
            ["interestCalculationPeriodType"] = interestPeriod,
            ["transactionProcessingStrategyId"] = 1,
            ["expectedDisbursementDate"] = disbursed.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture),
            ["submittedOnDate"] = disbursed.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture),
        };
        foreach (var (key, value) in extra)
            body[key] = value is DateOnly d ? d.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture) : value;
        return body;
    }

    public static readonly IReadOnlyList<GoldenCase> Cases =
    [
        new("AM-001", "Zero-interest equal instalment",
            Product(101, "Zero rate equal instalment", equalInstallments: true),
            Body(101, 1_000_000m, 12, 0m, June1, amortisation: 1),
            "1,000,000 / 12 = 83,333.33 a month; the last takes the 4 kobo left: 83,333.37.", "None."),
        new("AM-002", "Fixed-rate annuity, instalment rounded to the nearest 100 (the sandbox's test products)",
            Product(102, "Annuity rounded to 100", equalInstallments: true, multiplesOf: 100),
            Body(102, 1_000_000m, 12, 12m, June1, amortisation: 1),
            "Recorded from the sandbox's calculator on 27 Nov 2026 (CRMSQA#8 reply): 88,800.00 a month, interest 10,000.00 then 9,212.00, " +
            "last 89,418.75, total interest 66,218.75. The textbook with the same rounding to 100 gives the same figures.",
            "Against the unrounded textbook annuity (88,848.79, total interest 66,185.45): +33.30 interest, from the product's " +
            "installmentAmountInMultiplesOf = 100, not from the interest calculation."),
        new("AM-002K", "Fixed-rate annuity to the kobo (needs a sandbox product without instalment rounding)",
            Product(112, "Annuity to the kobo", equalInstallments: true),
            Body(112, 1_000_000m, 12, 12m, June1, amortisation: 1),
            "PM's reference: P x r / (1 - (1 + r)^-n) at r = 1% = 88,848.79; interest 10,000.00, 9,211.51; last 88,848.76; total interest 66,185.45.",
            "None: core banking works the instalment out in floating point and rounds it half to even to the kobo."),
        new("AM-003", "Equal principal, declining instalments",
            Product(103, "Equal principal"),
            Body(103, 1_200_000m, 12, 12m, June1, amortisation: 0),
            "100,000 principal a month; interest 1% of the balance: 12,000, 11,000 ... 1,000; total interest 78,000.", "None."),
        new("AM-004", "Flat interest on the original principal",
            Product(104, "Flat equal instalment", equalInstallments: true, flat: true),
            Body(104, 1_200_000m, 12, 12m, June1, amortisation: 1, interestType: 1),
            "1,200,000 x 12% x 1 year = 144,000, spread evenly: 12,000 interest and 100,000 principal a month.", "None."),
        new("AM-005", "Bullet principal at maturity, interest monthly",
            Product(105, "Bullet"),
            Body(105, 1_000_000m, 6, 12m, June1, amortisation: 0, extra: [("graceOnPrincipalPayment", 5)]),
            "Five months of 10,000 interest only; the sixth pays 1,000,000 principal and 10,000 interest.", "None."),
        new("AM-005S", "Bullet: one repayment after six months (the RH-SHF shape)",
            Product(115, "Single repayment"),
            Body(115, 1_000_000m, 1, 12m, June1, amortisation: 0, every: 6),
            "1,000,000 x 12% x 6/12 = 60,000 interest with the principal on 1 Dec 2026.", "None."),
        new("AM-006", "Balloon: 10% of principal a month, the rest at maturity",
            Product(106, "Balloon"),
            Body(106, 1_000_000m, 6, 12m, June1, amortisation: 0, extra: [("fixedPrincipalPercentagePerInstallment", 10)]),
            "100,000 principal for five months, 500,000 in the sixth; interest 1% of the balance: 10,000, 9,000 ... 5,000.", "None."),
        new("AM-007", "Interest-only grace of two months, then equal instalments",
            Product(107, "Interest-only grace", equalInstallments: true),
            Body(107, 1_000_000m, 6, 12m, June1, amortisation: 1, extra: [("graceOnPrincipalPayment", 2)]),
            "Two months of 10,000 interest with the balance unchanged, then the annuity over four months: 256,281.09 " +
            "(interest 10,000.00, 7,537.19, 5,049.75, 2,537.44; last 256,281.11).", "None."),
        new("AM-008", "Full-payment grace: nothing due for two months, the interest deferred, not added to principal",
            Product(108, "Full grace"),
            Body(108, 1_000_000m, 6, 12m, June1, amortisation: 0, extra: [("graceOnPrincipalPayment", 2), ("graceOnInterestPayment", 2)]),
            "Months 1-2: nothing due. Month 3: the 20,000 deferred plus 10,000 = 30,000 interest and 250,000 principal; " +
            "then 7,500, 5,000, 2,500 interest. Total interest 45,000; the balance stays 1,000,000 through the grace.", "None."),
        new("AM-009", "Interest-free grace: two months charge no interest and none is capitalised",
            Product(109, "Interest-free grace"),
            Body(109, 1_000_000m, 6, 12m, June1, amortisation: 0, extra: [("graceOnPrincipalPayment", 2), ("graceOnInterestCharged", 2)]),
            "Months 1-2: no interest and no principal. Months 3-6: 250,000 principal and 1% of the balance: 10,000, 7,500, 5,000, 2,500.",
            "None. Core banking's generator has no capitalising grace; interest is only ever deferred or waived."),
        new("AM-010", "Actual/365, interest per day",
            Product(110, "Daily actual 365", period: SimInterestPeriod.Daily, daysInYear: 365),
            Body(110, 1_000_000m, 3, 12m, June1, amortisation: 0, interestPeriod: 0),
            "B x 12% x days / 365 on 30, 31, 31 days: 9,863.01, 6,794.52, 3,397.26.",
            "None at 2 places. Core banking holds the daily rate to 8 significant digits (0.00032876712)."),
        new("AM-011", "Actual/360, interest per day",
            Product(111, "Daily actual 360", period: SimInterestPeriod.Daily, daysInYear: 360),
            Body(111, 1_000_000m, 3, 12m, June1, amortisation: 0, interestPeriod: 0),
            "B x 12% x days / 360 on 30, 31, 31 days: 10,000.00, 6,888.89, 3,444.44.",
            "None at 2 places: core banking's 8-digit daily rate gives 9,999.9999 for the first month, which rounds to 10,000.00."),
        new("AM-012", "Leap year: February 2028 has 29 days",
            Product(120, "Daily actual", period: SimInterestPeriod.Daily, daysInYear: 1),
            Body(120, 1_000_000m, 1, 12m, new DateOnly(2028, 2, 1), amortisation: 0, interestPeriod: 0),
            "Actual/365 Fixed: 1,000,000 x 12% x 29 / 365 = 9,534.25. Actual/Actual would be 29 / 366 = 9,508.20.",
            "Core banking's 'Actual' days in the year is 365 in leap years too (DefaultPaymentPeriodsInOneYearCalculator): " +
            "26.05 more than Actual/Actual. BOA to confirm the convention (CRMS-LR-004 rule 3)."),
        new("AM-013", "Month-end: disbursed on 31 January in a common year",
            Product(121, "Month end"),
            Body(121, 900_000m, 3, 12m, new DateOnly(2027, 1, 31), amortisation: 0),
            "A month-end rule would give 28 Feb, 31 Mar, 30 Apr 2027.",
            "Core banking gives 28 Feb, 28 Mar, 28 Apr 2027: once February clamps the date to the 28th, the next dates keep the " +
            "28th (CalendarUtils.adjustDate only restores a day past the 28th). In a leap year it gives 29 Feb, 31 Mar, 30 Apr. " +
            "BOA to set the month-end rule (CRMS-LR-004 rule 5)."),
        new("AM-014", "Weekend and holiday due dates move to the next working day",
            Product(122, "Working days"),
            Body(122, 1_000_000m, 4, 12m, June1, amortisation: 0),
            "1 Aug 2026 is a Saturday: due Monday 3 Aug. 1 Oct 2026 is a public holiday: due Friday 2 Oct. " +
            "Monthly interest is per period, so the amounts do not change.",
            "None. The rule (next working day) and the holiday list are core banking configuration BOA loads (rule 5).",
            SimCalendar.MondayToFriday(SimNonWorkingDayRule.MoveToNextWorkingDay,
                new SimHoliday(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1)))),
        new("AM-015", "Harvest-aligned dates: first repayment on the harvest, daily interest",
            Product(123, "Harvest", period: SimInterestPeriod.Daily, daysInYear: 365),
            Body(123, 1_000_000m, 2, 12m, June1, amortisation: 0, interestPeriod: 0, every: 2,
                extra: [("repaymentsStartingFromDate", new DateOnly(2026, 10, 15))]),
            "Due 15 Oct and 15 Dec 2026. Interest B x 12% x days / 365: 136 days on 1,000,000 = 44,712.33; 61 days on 500,000 = 10,027.40.",
            "None."),
        new("AM-015P", "Onion pilot shape: six months, four months' grace, repaid in months five and six",
            Product(124, "Onion pilot"),
            Body(124, 1_000_000m, 6, 12m, June1, amortisation: 0, extra: [("graceOnPrincipalPayment", 4), ("graceOnInterestPayment", 4)]),
            "Months 1-4 nothing due; month 5: 40,000 deferred + 10,000 = 50,000 interest and 500,000 principal; month 6: 5,000 and 500,000.",
            "None. Configuration only: the tenor and grace are the core banking product's or the loan's terms, not code."),
    ];

    public static GoldenCase Get(string id) => Cases.Single(c => c.Id == id);

    /// <summary>Asks a calculator (the simulator or the sandbox) for the schedule. Stores nothing.</summary>
    public static async Task<(GoldenSchedule? Schedule, string? Error)> CalculateAsync(HttpClient http, Dictionary<string, object> body)
    {
        var response = await http.PostAsJsonAsync("loans?command=calculateLoanSchedule", body);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            return (null, text);
        using var doc = JsonDocument.Parse(text);
        var rows = new List<GoldenRow>();
        foreach (var p in doc.RootElement.GetProperty("periods").EnumerateArray())
        {
            if (!p.TryGetProperty("period", out var n) || n.ValueKind != JsonValueKind.Number) continue;
            var due = p.GetProperty("dueDate");
            rows.Add(new GoldenRow(n.GetInt32(), new DateOnly(due[0].GetInt32(), due[1].GetInt32(), due[2].GetInt32()),
                p.GetProperty("principalDue").GetDecimal(), p.GetProperty("interestDue").GetDecimal(),
                p.GetProperty("totalDueForPeriod").GetDecimal(), p.GetProperty("principalLoanBalanceOutstanding").GetDecimal()));
        }
        return (new GoldenSchedule(rows, doc.RootElement.GetProperty("totalInterestCharged").GetDecimal(),
            doc.RootElement.GetProperty("totalRepaymentExpected").GetDecimal()), null);
    }
}
