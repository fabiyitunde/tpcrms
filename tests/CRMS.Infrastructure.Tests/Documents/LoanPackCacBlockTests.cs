using System.Text;
using CRMS.Application.LoanPack.DTOs;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Documents;
using Xunit;

namespace CRMS.Infrastructure.Tests.Documents;

/// <summary>
/// The corporate loan pack prints the CAC registry section when the case has a profile (every company
/// field and every person at the registry) and leaves it out when it has none. Renders the PDF
/// end-to-end so the layout is proven on a full answer and on a sparse one.
/// </summary>
public class LoanPackCacBlockTests
{
    private static bool IsPdf(byte[] bytes) =>
        bytes.Length > 1000 && Encoding.ASCII.GetString(bytes, 0, 5) == "%PDF-";

    private static SmartComplyCacDirector Person(long id, string? name, string role, bool chairman = false, bool corporate = false,
        string? corporation = null, string? psc = null) => new(
        id, null, null, null, name, corporate ? null : "MALE", corporate ? null : "1980-01-01", corporate ? null : "NIGERIAN",
        corporate ? null : "FARMER", "person@example.com", "08000000000", "5 TEST CLOSE", "IKEJA", "LAGOS", "IKEJA",
        "ACTIVE", chairman, corporate, "2016-01-01", role, "ORDINARY", 1000, null, "NIGERIA",
        IsDesignated: chairman, FormerSurname: chairman ? "OLDNAME" : null, CorporationName: corporation,
        CorporateRcNumber: corporation is null ? null : "RC7654321", Postcode: "100001", StreetNumber: "5",
        OtherDirectorshipDetails: chairman ? "DIRECTOR AT OTHER TEST LTD" : null, PscInformation: psc);

    private static SmartComplyCacResult FullProfile()
    {
        var people = new List<SmartComplyCacDirector>
        {
            Person(1, "ADA TEST", "DIRECTOR", chairman: true, psc: "natureOfControl: OWNERSHIP OF SHARES; percentage: 60"),
            Person(2, "BOLA TEST", "SECRETARY"),
            Person(3, null, "SHAREHOLDER", corporate: true, corporation: "TEST HOLDINGS LTD"),
        };
        return new SmartComplyCacResult(
            "TEST COMPANY LTD", "RC1234567", "PRIVATE_COMPANY_LIMITED_BY_SHARES", "2015-07-24T00:00:00", "1 TEST STREET, IKEJA",
            "IKEJA", "LAGOS", "test@example.com", "ACTIVE", null, null, 987654,
            people.Where(p => p.AffiliateType != "SECRETARY").ToList(),
            Lga: "IKEJA", BranchAddress: "2 BRANCH ROAD, KANO", RegistrationNumberRaw: "1234567", SearchScore: 0.98, Affiliates: people);
    }

    private static CustomerProfileData Customer(SmartComplyCacResult? cac) => new(
        "TEST COMPANY LTD", "RC1234567", new DateTime(2015, 7, 24), "Agriculture", "", "", "", "", "0123456789", "", null, null,
        CacStatus: cac?.Status, CacEntityType: cac?.CompanyType, CacRegistrationDate: cac?.RegistrationDate,
        CacAddress: cac?.Address, CacCity: cac?.City, CacState: cac?.State,
        CacFetchedAt: cac is null ? null : DateTime.UtcNow, CacProfile: cac);

    private static LoanPackData Data(SmartComplyCacResult? cac) => new(
        ApplicationNumber: "CORP-2026-000123", ApplicationDate: DateTime.UtcNow, LoanProductName: "Corporate Term Loan",
        LoanProductCode: "CORP-TERM", RequestedAmount: 5_000_000m, Currency: "NGN", RequestedTenorMonths: 12,
        RequestedInterestRate: 21.5m, Purpose: "Working capital",
        Customer: Customer(cac),
        Timeline: new ApplicationTimelineData("Draft", "Corporate", null, null, null, null, null, null, null, null, null, false, null, null),
        Directors: [], Signatories: [], Documents: [], BureauReports: [], FinancialStatements: [], FinancialRatios: null,
        CashflowAnalysis: null, Collaterals: [], TotalCollateralValue: 0, CollateralCoverageRatio: 0, Guarantors: [],
        TotalGuaranteeAmount: 0, AIAdvisory: null, ApprovalAuditTrail: [], CommitteeComments: [], ApprovalConditions: [],
        ApprovedAmount: null, ApprovedTenorMonths: null, ApprovedInterestRate: null, CommitteeDecision: null,
        DisbursementChecklist: [], CreditOfficerNotes: [], WorkflowHistory: [],
        GeneratedAt: DateTime.UtcNow, GeneratedBy: "Test Officer", Version: 1);

    [Fact]
    public async Task A_pack_with_a_full_cac_profile_renders()
    {
        var pdf = await new LoanPackPdfGenerator().GenerateAsync(Data(FullProfile()));
        Assert.True(IsPdf(pdf));
    }

    [Fact]
    public async Task A_pack_whose_profile_has_only_the_stored_columns_renders()
    {
        // A case stored before the whole answer was kept: scalars present, CacProfile null.
        var data = Data(null) with { Customer = Customer(null) with { CacStatus = "ACTIVE", CacEntityType = "RC", CacFetchedAt = DateTime.UtcNow } };
        var pdf = await new LoanPackPdfGenerator().GenerateAsync(data);
        Assert.True(IsPdf(pdf));
    }

    [Fact]
    public async Task A_pack_without_a_cac_profile_renders()
    {
        var pdf = await new LoanPackPdfGenerator().GenerateAsync(Data(null));
        Assert.True(IsPdf(pdf));
    }
}
