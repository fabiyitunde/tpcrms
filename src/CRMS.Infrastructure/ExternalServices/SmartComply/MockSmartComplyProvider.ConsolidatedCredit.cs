using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.ExternalServices.SmartComply;

/// <summary>
/// The consolidated credit calls answered from the same mock subjects as the older per-bureau
/// calls, so a BVN that is "clean" or "delinquent" in the mock reads the same way on either path.
/// Individuals get CRC and First Central sections with a file, and Credit Registry with none;
/// companies get CRC and First Central. A badly formed identifier is refused the way SmartComply
/// refuses it, with the same error codes.
/// </summary>
public partial class MockSmartComplyProvider
{
    public Task<SmartComplyCreditPull> GetConsolidatedIndividualSummaryAsync(string bvn, CancellationToken ct = default) =>
        Task.FromResult(MockIndividualPull(bvn, SmartComplyCreditProduct.IndividualSummary));

    public Task<SmartComplyCreditPull> GetConsolidatedIndividualFullAsync(string bvn, CancellationToken ct = default) =>
        Task.FromResult(MockIndividualPull(bvn, SmartComplyCreditProduct.IndividualFull));

    public Task<SmartComplyCreditPull> GetConsolidatedBusinessReportAsync(string rcNumber, CancellationToken ct = default) =>
        Task.FromResult(MockBusinessPull(rcNumber));

    private SmartComplyCreditPull MockIndividualPull(string bvn, SmartComplyCreditProduct product)
    {
        _logger.LogInformation("[MOCK] Consolidated {Product} for BVN ****{BvnSuffix}", product, bvn?.Length >= 4 ? bvn[^4..] : bvn);

        if (string.IsNullOrWhiteSpace(bvn))
            return Refused(product, 400, "bvn_required", "bvn is required.");
        if (bvn.Length != 11 || !bvn.All(char.IsAsciiDigit))
            return Refused(product, 400, "invalid_bvn", "bvn must be exactly 11 digits (e.g. 22200000001).");

        if (!_individualData.TryGetValue(bvn, out var data))
            data = GenerateFallbackIndividualData(bvn);

        var full = product == SmartComplyCreditProduct.IndividualFull;
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var totals = IndividualTotals(data);
        var loans = full ? IndividualLoans(data, today) : [];
        var score = full ? CalculateCreditScore(data) : (int?)null;

        var subject = new SmartComplyReportSubject(
            Bvn: bvn, RegistrationNumber: null, Name: data.Name, Gender: data.Gender, DateOfBirth: Day(data.DateOfBirth),
            RegistrationDate: null, BusinessType: null, Industry: null, TaxId: null, Website: null,
            Phone: data.Phone, Email: $"{data.Name.ToLower().Replace(" ", ".")}@email.com", Address: "Lagos, Nigeria");

        var sections = new List<SmartComplyBureauSection>
        {
            Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Ok, full ? "full" : "loans", now, totals, loans,
                creditors: data.Creditors.Select((c, i) => new SmartComplyBureauCreditor($"CR{100000 + i}", c, $"+234800000000{i}", "Lagos, Nigeria")).ToList(),
                score: score is null ? null : new SmartComplyBureauScore(score, "CRC", Rating(score.Value), today, null,
                    [new("repayment_history", 180, 192), new("amount_owed", 150, 165), new("types_of_credit", 40, 55)])),
            Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Ok, full ? "full" : "totals", now, totals, full ? loans : [],
                score: score is null ? null : new SmartComplyBureauScore(score + 5, "FIRST_CENTRAL", Rating(score.Value), today, null,
                    [new("repayment_history", 185, 192), new("length_of_credit_history", 80, 83)])),
            Section(CreditBureauProvider.CreditRegistry, "CREDIT_REGISTRY", SmartComplyBureauStatus.NoRecord, null, now, null, []),
        };

        var report = new SmartComplyConsolidatedCreditReport(
            ReportId: Guid.NewGuid().ToString(), Product: product, SchemaVersion: 1, ReportStatus: "complete",
            HasCreditHistory: true, RetrievedAt: now, SearchedAt: now.AddDays(-14), Warnings: [], Subject: subject, Sections: sections);
        return new SmartComplyCreditPull(product, 200, report, null, null, null, 120, Guid.NewGuid().ToString());
    }

    private SmartComplyCreditPull MockBusinessPull(string rcNumber)
    {
        const SmartComplyCreditProduct product = SmartComplyCreditProduct.Business;
        _logger.LogInformation("[MOCK] Consolidated business report for {Rc}", rcNumber);

        if (string.IsNullOrWhiteSpace(rcNumber))
            return Refused(product, 400, "registration_number_required", "registration_number is required.");
        var normalized = SmartComplyProvider.BureauRegistrationNumber(rcNumber);
        if (normalized.Length < 3 || !normalized[2..].All(char.IsAsciiDigit) || normalized.Length > 10)
            return Refused(product, 400, "invalid_registration_number", "registration_number must be RC, BN or IT followed by 1 to 8 digits, e.g. RC123456.");

        if (!_businessData.TryGetValue(rcNumber, out var data) && !_businessData.TryGetValue(normalized, out data))
            data = GenerateFallbackBusinessData(rcNumber);

        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var totals = new SmartComplyBureauTotals(
            data.TotalLoans, Math.Max(1, data.TotalLoans / 2), data.ActiveLoans, data.ClosedLoans, data.PerformingLoans,
            data.DelinquentFacilities, data.DelinquentFacilities, N(data.TotalBorrowed), N(data.TotalOutstanding), N(data.TotalOverdue),
            N(data.HighestLoanAmount), N(data.TotalOutstanding > 0 ? Math.Round(data.TotalOutstanding / 12, 2) : 0),
            data.DelinquentFacilities > 0 ? 90 : 0, 0, N(0), null, 0, N(0), null, data.DelinquentFacilities > 0 ? "3" : "0");
        var loans = Enumerable.Range(0, Math.Min(data.TotalLoans, 4)).Select(i => new SmartComplyBureauLoan(
            Lender: i % 2 == 0 ? "Sterling Bank Plc" : "Access Bank Plc", LenderAddress: null, AccountNumber: $"00{i:D8}",
            Type: i % 2 == 0 ? "COMMERCIAL OVERDRAFT" : "TERM LOAN", Amount: N(Math.Round(data.TotalBorrowed / Math.Max(1, data.TotalLoans), 2)),
            Outstanding: N(i == 0 ? data.TotalOutstanding : 0), Overdue: N(i == 0 ? data.TotalOverdue : 0), Instalment: null, WrittenOff: null,
            Status: i < data.ActiveLoans ? "open" : "closed", PerformanceStatus: i < data.DelinquentFacilities ? "Non-performing" : "Performing",
            DaysOverdue: i < data.DelinquentFacilities ? 90 : null, DisbursedDate: today.AddYears(-2 - i), MaturityDate: today.AddYears(-i),
            LastPaymentDate: null, LastUpdated: null, ReportedDate: today.AddMonths(-1), Duration: "730", RepaymentFrequency: "MONTHLY",
            Collateral: null, CollateralValue: null, Guarantor: null, Purpose: null, Reason: null, Ranking: null,
            PaymentHistory: Months(today, 12, i < data.DelinquentFacilities ? "3" : "0"), PaymentProfile: null)).ToList();

        var subject = new SmartComplyReportSubject(
            Bvn: null, RegistrationNumber: normalized, Name: data.Name, Gender: null, DateOfBirth: null,
            RegistrationDate: Day(data.DateOfRegistration), BusinessType: data.BusinessType, Industry: null, TaxId: null, Website: null,
            Phone: data.Phone, Email: null, Address: data.Address);

        var sections = new List<SmartComplyBureauSection>
        {
            Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Ok, "loans", now, totals, loans,
                profileIndicators: [new("MAX_OVERDUE_DAYS", "Maximum number of days overdue in the last 12 months", (data.DelinquentFacilities > 0 ? 90 : 0).ToString())]),
            Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Ok, "full", now, totals, loans,
                directors: [new("TEST PERSON SAMPLE", new DateOnly(1990, 1, 1), null)],
                addressHistory: [new(data.Address, "L", today.AddYears(-1))],
                highestDelinquencyRating: data.DelinquentFacilities > 0 ? "3" : "0"),
        };

        var report = new SmartComplyConsolidatedCreditReport(
            ReportId: Guid.NewGuid().ToString(), Product: product, SchemaVersion: 1, ReportStatus: "complete",
            HasCreditHistory: true, RetrievedAt: now, SearchedAt: null, Warnings: [], Subject: subject, Sections: sections);
        return new SmartComplyCreditPull(product, 200, report, null, null, null, 110, Guid.NewGuid().ToString());
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────

    private static SmartComplyCreditPull Refused(SmartComplyCreditProduct product, int status, string code, string message) =>
        new(product, status, null, code, SmartComplyProvider.DescribeConsolidatedError(status, code, message), null, 5, Guid.NewGuid().ToString());

    private static SmartComplyBureauTotals IndividualTotals(MockIndividualData data) => new(
        data.TotalLoans, data.Creditors.Count, data.ActiveLoans, data.ClosedLoans, data.PerformingLoans, data.DelinquentFacilities,
        data.DelinquentFacilities, N(data.TotalBorrowed), N(data.TotalOutstanding), N(data.TotalOverdue), N(data.HighestLoanAmount),
        N(data.TotalOutstanding > 0 ? Math.Round(data.TotalOutstanding / 12, 2) : 0), data.MaxDelinquencyDays, 0, N(0), null, 0, N(0), null,
        data.DelinquentFacilities > 0 ? "3" : "0");

    private static List<SmartComplyBureauLoan> IndividualLoans(MockIndividualData data, DateOnly today) =>
        data.Creditors.Select((lender, i) => new SmartComplyBureauLoan(
            Lender: lender, LenderAddress: null, AccountNumber: $"00{i:D8}", Type: "Personal fixed term loan",
            Amount: N(Math.Round(data.HighestLoanAmount / (i + 1), 2)), Outstanding: N(i == 0 ? data.TotalOutstanding : 0),
            Overdue: N(i == 0 ? data.TotalOverdue : 0), Instalment: null, WrittenOff: null,
            Status: i < data.ActiveLoans ? "open" : "closed", PerformanceStatus: i < data.DelinquentFacilities ? "Non-performing" : "Performing",
            DaysOverdue: i < data.DelinquentFacilities ? data.MaxDelinquencyDays : null, DisbursedDate: today.AddYears(-1 - i),
            MaturityDate: today.AddYears(1 - i), LastPaymentDate: null, LastUpdated: null, ReportedDate: today.AddMonths(-1),
            Duration: "24 Month(s)", RepaymentFrequency: "Monthly", Collateral: null, CollateralValue: null, Guarantor: null,
            Purpose: null, Reason: null, Ranking: null, PaymentHistory: Months(today, 24, i < data.DelinquentFacilities ? "3" : "0"),
            PaymentProfile: null)).ToList();

    private static SmartComplyBureauSection Section(
        CreditBureauProvider bureau, string name, SmartComplyBureauStatus status, string? detail, DateTime now,
        SmartComplyBureauTotals? totals, List<SmartComplyBureauLoan> loans,
        List<SmartComplyBureauCreditor>? creditors = null, SmartComplyBureauScore? score = null,
        List<SmartComplyBureauDirector>? directors = null, List<SmartComplyProfileIndicator>? profileIndicators = null,
        List<SmartComplyAddressRecord>? addressHistory = null, string? highestDelinquencyRating = null) =>
        new(bureau, name, status, detail, now, status == SmartComplyBureauStatus.Ok ? true : status == SmartComplyBureauStatus.NoRecord ? false : null,
            status == SmartComplyBureauStatus.Ok ? DateOnly.FromDateTime(now).AddMonths(-1) : null, totals, null, loans, [], [], creditors ?? [],
            [], [], score, [], addressHistory ?? [], [], [], directors ?? [], profileIndicators ?? [], highestDelinquencyRating,
            $$$"""{"bureau": "{{{name}}}", "status": "{{{status.ToString().ToLowerInvariant()}}}", "mock": true}""");

    private static List<SmartComplyPaymentMonth> Months(DateOnly today, int count, string code) =>
        Enumerable.Range(1, count).Select(p => new SmartComplyPaymentMonth(p, today.AddMonths(1 - p).ToString("yyyy-MM"), p == 1 ? "#" : code)).ToList();

    private static SmartComplyMoney N(decimal amount) => new(amount, "NGN");

    private static string Rating(int score) => score switch { >= 750 => "LOW RISK", >= 650 => "MEDIUM RISK", _ => "HIGH RISK" };

    private static DateOnly? Day(string? text) => DateOnly.TryParse(text, out var d) ? d : null;
}
