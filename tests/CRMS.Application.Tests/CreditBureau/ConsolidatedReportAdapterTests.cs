using CRMS.Application.CreditBureau;
using CRMS.Application.CustomerCheck;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Tests.CreditBureau;

/// <summary>
/// A consolidated report read in the older per-bureau shape, which the partner API, its stored
/// reports and the Diagnostics probe still speak. Totals are the bureau's own where given and are
/// derived from naira loans only where not.
/// </summary>
public class ConsolidatedReportAdapterTests
{
    private static readonly DateTime Retrieved = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);

    private static SmartComplyMoney N(decimal amount, string currency = "NGN") => new(amount, currency);

    private static SmartComplyBureauLoan Loan(string lender, decimal amount, decimal outstanding = 0, decimal overdue = 0, string status = "open",
        string performance = "Performing", int? days = null, string currency = "NGN", params string[] codes) =>
        new(lender, "1 Lender Road", "ACC-" + lender, "Term loan", N(amount, currency), N(outstanding, currency), N(overdue, currency),
            N(1000, currency), null, status, performance, days, new DateOnly(2025, 1, 1), new DateOnly(2027, 1, 1), new DateOnly(2026, 11, 1),
            new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 30), "24", "Monthly", null, null, null, null, null, null,
            codes.Select((c, i) => new SmartComplyPaymentMonth(i + 1, $"2026-{12 - i:D2}", c)).ToList(), null);

    private static SmartComplyBureauSection Section(CreditBureauProvider bureau, SmartComplyBureauStatus status,
        SmartComplyBureauTotals? totals = null, IReadOnlyList<SmartComplyBureauLoan>? loans = null, SmartComplyBureauScore? score = null,
        IReadOnlyList<SmartComplyBureauDirector>? directors = null) =>
        new(bureau, bureau.ToString().ToUpperInvariant(), status, status == SmartComplyBureauStatus.Ok ? "full" : null, Retrieved,
            status == SmartComplyBureauStatus.Ok, new DateOnly(2026, 11, 30), totals,
            new SmartComplyEnquiryCounts(1, 2, 3), loans ?? [], [],
            [new SmartComplyBureauEnquiry("BANK Z", "Loan", "Personal", "Bank", new DateOnly(2026, 10, 1), null)],
            [new SmartComplyBureauCreditor("S1", "BANK A", "0800", "Lagos")],
            [], [], score, [], [], [], [], directors ?? [], [], "0", "{}");

    private static SmartComplyConsolidatedCreditReport Report(SmartComplyCreditProduct product, DateTime? searchedAt, params SmartComplyBureauSection[] sections) =>
        new("rid-9", product, 1, sections.Any(s => s.Status == SmartComplyBureauStatus.Unavailable) ? "partial" : "complete",
            sections.Any(s => s.Status == SmartComplyBureauStatus.Ok), Retrieved, searchedAt, [],
            new SmartComplyReportSubject("22200000001", "RC123456", "TEST PERSON", "male", new DateOnly(1990, 1, 13),
                new DateOnly(2015, 7, 24), "LIMITED LIABILITY COMPANY", "AGRICULTURE", "0000-0001", null, "08000000000", "t@example.com", "1 TEST STREET"),
            sections);

    [Fact]
    public void Headline_follows_crc_first_and_can_prefer_a_scored_bureau()
    {
        var report = Report(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, new SmartComplyBureauTotals(1, null, null, null, null, 0, null, null, null, null, null, null, null, null, null, null, null, null, null, null)),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, score: new SmartComplyBureauScore(802, "FIRST_CENTRAL", "LOW RISK", new DateOnly(2026, 12, 1), null, [])),
            Section(CreditBureauProvider.CreditRegistry, SmartComplyBureauStatus.Unavailable));

        Assert.Equal(CreditBureauProvider.CRC, ConsolidatedReportAdapter.Headline(report)!.Bureau);
        Assert.Equal(CreditBureauProvider.FirstCentral, ConsolidatedReportAdapter.Headline(report, preferScored: true)!.Bureau);
        Assert.Null(ConsolidatedReportAdapter.Headline(Report(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.NoRecord))));
    }

    [Fact]
    public void Individual_report_takes_the_bureaus_totals_and_carries_loans_both_ways()
    {
        var totals = new SmartComplyBureauTotals(3, 2, 2, 1, 3, 0, 0, N(900_000), N(150_000), N(0), N(500_000), N(12_500), 0, 0, N(0), null, 0, N(0), null, "0");
        var section = Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, totals,
            [Loan("BANK A", 500_000, 150_000, codes: ["#", "0", "0"]), Loan("BANK B", 400_000, status: "closed")],
            new SmartComplyBureauScore(802, "FIRST_CENTRAL", "LOW RISK", new DateOnly(2026, 12, 1), null, []));
        var report = Report(SmartComplyCreditProduct.IndividualFull, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), section);

        var legacy = ConsolidatedReportAdapter.ToIndividual(report, section);

        Assert.Equal("rid-9", legacy.Id);
        Assert.Equal("22200000001", legacy.Bvn);
        Assert.Equal("TEST PERSON", legacy.Name);
        Assert.Equal("1990-01-13", legacy.DateOfBirth);
        Assert.Equal(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), legacy.SearchedDate);
        Assert.Equal(3, legacy.Summary.TotalNoOfLoans);
        Assert.Equal(2, legacy.Summary.TotalNoOfInstitutions);
        Assert.Equal(900_000m, legacy.Summary.TotalBorrowed);
        Assert.Equal(150_000m, legacy.Summary.TotalOutstanding);
        Assert.Equal(500_000m, legacy.Summary.HighestLoanAmount);
        Assert.Equal(12_500m, legacy.Summary.TotalMonthlyInstallment);
        Assert.Equal("rid-9", legacy.Summary.ReportOrderNumber);
        Assert.Equal(2, legacy.LoanHistory.Count);
        Assert.Equal(2, legacy.LoanPerformance.Count);
        Assert.Equal("#00", legacy.LoanHistory[0].PaymentHistory);
        Assert.Equal(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), legacy.LoanHistory[0].DisbursedDate);
        Assert.Equal("closed", legacy.LoanPerformance[1].Status);
        Assert.Equal("BANK Z", Assert.Single(legacy.CreditEnquiries).LoanProvider);
        Assert.Equal("S1", Assert.Single(legacy.Creditors).SubscriberId);

        var score = ConsolidatedReportAdapter.ToScore(section)!;
        Assert.Equal(802, score.Score);
        Assert.Equal("LOW RISK", score.Grade);
        Assert.Equal("FIRST_CENTRAL", score.Provider);
        Assert.Null(ConsolidatedReportAdapter.ToScore(Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok)));
    }

    [Fact]
    public void Missing_totals_are_derived_from_naira_loans_only()
    {
        var section = Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, totals: null, loans:
        [
            Loan("BANK A", 1_000_000, 400_000, 50_000, performance: "Non-performing", days: 45),
            Loan("BANK B", 98_500.50m, 98_500.50m, currency: "USD"),
            Loan("BANK A", 250_000, status: "closed"),
        ]);
        var report = Report(SmartComplyCreditProduct.IndividualFull, null, section);

        var s = ConsolidatedReportAdapter.ToIndividual(report, section).Summary;

        Assert.Equal(3, s.TotalNoOfLoans);
        Assert.Equal(2, s.TotalNoOfInstitutions);
        Assert.Equal(2, s.TotalNoOfActiveLoans);
        Assert.Equal(1, s.TotalNoOfClosedLoans);
        Assert.Equal(1, s.TotalNoOfDelinquentFacilities);
        Assert.Equal(1_250_000m, s.TotalBorrowed);          // the USD loan is left out
        Assert.Equal(400_000m, s.TotalOutstanding);
        Assert.Equal(50_000m, s.TotalOverdue);
        Assert.Equal(1_000_000m, s.HighestLoanAmount);
        Assert.Equal(45, s.MaxNoOfDays);
        Assert.Equal(Retrieved, ConsolidatedReportAdapter.ToIndividual(report, section).SearchedDate);
    }

    [Fact]
    public void Company_report_carries_the_company_fields_and_director_count()
    {
        var totals = new SmartComplyBureauTotals(3, null, null, null, 3, 0, 1, null, N(2_512_842), N(0), null, N(193), null, 0, N(0), null, 0, N(0), null, "0");
        var section = Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, totals,
            [Loan("Sterling Bank Plc", 192.89m), Loan("Access Bank Plc", 2_000_000, 2_512_842)],
            directors: [new SmartComplyBureauDirector("TEST PERSON SAMPLE", new DateOnly(1990, 1, 1), null)]);
        var report = Report(SmartComplyCreditProduct.Business, null, section);

        var legacy = ConsolidatedReportAdapter.ToBusiness(report, section);

        Assert.Equal("RC123456", legacy.BusinessRegNo);
        Assert.Equal("TEST PERSON", legacy.Name);
        Assert.Equal("2015-07-24", legacy.DateOfRegistration);
        Assert.Equal("LIMITED LIABILITY COMPANY", legacy.BusinessType);
        Assert.Equal("AGRICULTURE", legacy.Industry);
        Assert.Equal("0000-0001", legacy.TaxIdentificationNumber);
        Assert.Equal(1, legacy.NoOfDirectors);
        Assert.Equal(3, legacy.Summary.TotalNoOfLoans);
        Assert.Equal(1, legacy.Summary.TotalNoOfOverdueAccounts);
        Assert.Equal(2_512_842m, legacy.Summary.TotalOutstanding);
        Assert.Equal(193m, legacy.Summary.TotalMonthlyInstallment);
        Assert.Equal("2026-11-30", legacy.Summary.LastReportedDate);
        Assert.Equal(2, legacy.LoanHistory!.Count);
        Assert.Equal(2, legacy.LoanPerformance!.Count);
    }

    [Fact]
    public void Partner_bureau_names_match_the_customer_check_contract()
    {
        Assert.Equal(Bureaus.Crc, ConsolidatedReportAdapter.PartnerBureauName(CreditBureauProvider.CRC));
        Assert.Equal(Bureaus.FirstCentral, ConsolidatedReportAdapter.PartnerBureauName(CreditBureauProvider.FirstCentral));
        Assert.Equal(Bureaus.CreditRegistry, ConsolidatedReportAdapter.PartnerBureauName(CreditBureauProvider.CreditRegistry));
        Assert.Null(ConsolidatedReportAdapter.PartnerBureauName(CreditBureauProvider.SmartComply));
    }
}
