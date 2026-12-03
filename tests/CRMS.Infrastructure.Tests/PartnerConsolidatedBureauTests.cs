using CRMS.Application.Advisory.Interfaces;
using CRMS.Application.CreditCheck;
using CRMS.Application.CustomerCheck;
using CRMS.Domain.Aggregates.Access;
using CRMS.Domain.Aggregates.CreditCheck;
using CRMS.Domain.Aggregates.CustomerCheck;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Infrastructure.BackgroundServices;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// The partner customer and company checks on the consolidated SmartComply call: one call, every
/// bureau, the older per-bureau endpoints never touched, the bureau presented chosen in the
/// requester's order, every answering bureau stored for reuse, and the reply shape unchanged.
/// </summary>
public class PartnerConsolidatedBureauTests
{
    private const string Bvn = "22212345678";

    private static CustomerCheckQuery Query(bool includeScore = false)
        => new("req-1", Bvn, [], [CustomerCheckSections.CreditBureau], 12, includeScore, false, null, null);

    private static CompanyCheckQuery CompanyQuery()
        => new("staff-1", "RC123456", "RC", "Alliedsoft Ltd", [], [CompanyCheckSections.CreditBureau], 12, false, null, null, null, null);

    private static CustomerCheckRequester CompanyRequester() => StaffCreditCheckRunner.RequesterFor(
        StaffCreditCheck.Create(StaffCreditCheck.Company, "hash", "RC123456", Guid.NewGuid(), "Ada Obi", "Walk-in enquiry", null,
            [CustomerCheckSections.CreditBureau], "enc:{}").Value, CompanyCheckSections.All);

    private static (CustomerCheckService Service, Mock<ISmartComplyProvider> SmartComply, Mock<ICustomerCheckRepository> Repository) IndividualService()
    {
        var smartComply = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        var repository = new Mock<ICustomerCheckRepository>();
        repository.Setup(r => r.FindBureauReportAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CustomerBureauReport?)null);
        var service = new CustomerCheckService(
            smartComply.Object, new Mock<ICoreBankingService>().Object, new Mock<IFineractDirectService>().Object,
            new Mock<Application.PartyExposure.IPartyExposureService>().Object, new Mock<IAIAdvisoryService>().Object,
            repository.Object, new Mock<IUnitOfWork>().Object, Options.Create(new CustomerCheckSettings()),
            Options.Create(new ExternalServices.Rhshf.RhshfSettings { CallbackSigningSecret = "secret" }),
            NullLogger<CustomerCheckService>.Instance, null, new FixedBureauOptions(ConsolidatedCredit: true));
        return (service, smartComply, repository);
    }

    private static (CompanyCheckService Service, Mock<ISmartComplyProvider> SmartComply) CompanyService()
    {
        var smartComply = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        var db = new CRMSDbContext(new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase("Company_" + Guid.NewGuid()).Options);
        var service = new CompanyCheckService(
            smartComply.Object, new Mock<ICoreBankingService>().Object, new Mock<IFineractDirectService>().Object, new Mock<IAIAdvisoryService>().Object, db,
            Options.Create(new CustomerCheckSettings()), NullLogger<CompanyCheckService>.Instance, new FixedBureauOptions(ConsolidatedCredit: true));
        return (service, smartComply);
    }

    private static SmartComplyMoney N(decimal amount) => new(amount, "NGN");

    private static SmartComplyBureauSection Section(CreditBureauProvider bureau, string name, SmartComplyBureauStatus status, int loans = 0, SmartComplyBureauScore? score = null) =>
        new(bureau, name, status, status == SmartComplyBureauStatus.Ok ? "full" : null, DateTime.UtcNow, status == SmartComplyBureauStatus.Ok, null,
            status == SmartComplyBureauStatus.Ok
                ? new SmartComplyBureauTotals(loans, null, 1, loans - 1, loans, 0, 0, null, N(100_000), N(0), null, null, null, 0, null, null, 0, null, null, "0")
                : null,
            null, [], [], [], [], [], [], score, [], [], [], [], [], [], null, "{}");

    private static SmartComplyCreditPull Pull(SmartComplyCreditProduct product, params SmartComplyBureauSection[] sections) =>
        new(product, 200, new SmartComplyConsolidatedCreditReport("rid", product, 1,
                sections.Any(s => s.Status == SmartComplyBureauStatus.Unavailable) ? "partial" : "complete",
                sections.Any(s => s.Status == SmartComplyBureauStatus.Ok), DateTime.UtcNow, null, [],
                new SmartComplyReportSubject(Bvn, "RC123456", "ADEBAYO MUSA OKORO", "Male", new DateOnly(1985, 3, 14), null, null, null, null, null, "08031234567", null, "Kaduna"),
                sections),
            null, null, "{}", 100, "req");

    [Fact]
    public async Task One_consolidated_call_presents_the_first_bureau_in_the_requesters_order_and_stores_every_bureau_with_a_file()
    {
        var (service, smartComply, repository) = IndividualService();
        smartComply.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.IndividualFull,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Ok, loans: 3),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Ok, loans: 2,
                    score: new SmartComplyBureauScore(802, "FIRST_CENTRAL", "LOW RISK", null, null, [])),
                Section(CreditBureauProvider.CreditRegistry, "CREDIT_REGISTRY", SmartComplyBureauStatus.Unavailable)));
        var consumer = ApiConsumer.Create("AgriPay", ApiKeys.Hash("k"), "crms_abc", CustomerCheckSections.All, 30, false, 30, null, Guid.NewGuid()).Value;

        var outcome = await service.CheckAsync(consumer, Query());

        var bureau = outcome.Response.CreditBureau;
        Assert.Equal(SectionStatuses.Ok, bureau.Status);
        // The default order is First Central, CRC, Credit Registry; First Central answered, so it leads.
        Assert.Equal("FIRST_CENTRAL", bureau.Bureau);
        Assert.Equal(2, bureau.Summary!.TotalLoans);
        Assert.Equal(["CREDIT_REGISTRY"], bureau.BureausSkipped);
        Assert.Null(bureau.Score);                        // not asked for
        // Both bureaus with a file are stored, so a later check reusing either costs nothing.
        repository.Verify(r => r.AddBureauReportAsync(It.IsAny<CustomerBureauReport>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        smartComply.VerifyAll();
    }

    [Fact]
    public async Task With_a_score_asked_for_the_first_bureau_in_order_that_scored_leads()
    {
        var (service, smartComply, _) = IndividualService();
        smartComply.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.IndividualFull,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Ok, loans: 3,
                    score: new SmartComplyBureauScore(640, "CRC", "FAIR", null, null, [])),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Ok, loans: 2)));
        var consumer = ApiConsumer.Create("AgriPay", ApiKeys.Hash("k"), "crms_abc", CustomerCheckSections.All, 30, false, 30, null, Guid.NewGuid()).Value;

        var outcome = await service.CheckAsync(consumer, Query(includeScore: true));

        var bureau = outcome.Response.CreditBureau;
        Assert.Equal("CRC", bureau.Bureau);
        Assert.Equal(640, bureau.Score!.Value);
        Assert.Equal("FAIR", bureau.Score.Band);
        Assert.Equal("CRC", bureau.Score.Source);
    }

    [Fact]
    public async Task Every_bureau_saying_no_record_is_a_no_record_section_and_an_unknown_bvn_too()
    {
        var (service, smartComply, _) = IndividualService();
        smartComply.SetupSequence(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.IndividualFull,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.NoRecord),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.NoRecord),
                Section(CreditBureauProvider.CreditRegistry, "CREDIT_REGISTRY", SmartComplyBureauStatus.NoRecord)))
            .ReturnsAsync(new SmartComplyCreditPull(SmartComplyCreditProduct.IndividualFull, 404, null, "bvn_not_found",
                "Subject not found in credit bureau: No record exists for this BVN", "{}", 50, "req"));
        var consumer = ApiConsumer.Create("AgriPay", ApiKeys.Hash("k"), "crms_abc", CustomerCheckSections.All, 30, false, 30, null, Guid.NewGuid()).Value;

        var allNoRecord = await service.CheckAsync(consumer, Query());
        var unknown = await service.CheckAsync(consumer, Query());

        Assert.Equal(SectionStatuses.NoRecord, allNoRecord.Response.CreditBureau.Status);
        Assert.Equal("FIRST_CENTRAL", allNoRecord.Response.CreditBureau.Bureau);
        Assert.Equal(SectionStatuses.NoRecord, unknown.Response.CreditBureau.Status);
    }

    // The same reading the loan tracks give a consolidated answer (BureauReport.ApplyConsolidatedPull):
    // when every bureau that answered holds no file, that is "no record", and the bureaus that did not
    // answer are named rather than turning the whole section into "unavailable".
    [Fact]
    public async Task A_report_in_which_only_silent_bureaus_are_missing_is_no_record_and_names_them()
    {
        var (service, smartComply, _) = IndividualService();
        smartComply.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.IndividualFull,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.NoRecord),
                Section(CreditBureauProvider.CreditRegistry, "CREDIT_REGISTRY", SmartComplyBureauStatus.Unavailable)));
        var consumer = ApiConsumer.Create("AgriPay", ApiKeys.Hash("k"), "crms_abc", CustomerCheckSections.All, 30, false, 30, null, Guid.NewGuid()).Value;

        var outcome = await service.CheckAsync(consumer, Query());

        var bureau = outcome.Response.CreditBureau;
        Assert.Equal(SectionStatuses.NoRecord, bureau.Status);
        Assert.Equal("FIRST_CENTRAL", bureau.Bureau);
        Assert.Equal(["CRC", "CREDIT_REGISTRY"], bureau.BureausSkipped);
        Assert.Equal("FIRST_CENTRAL holds no record for this BVN; CRC and CREDIT_REGISTRY did not answer.", bureau.Reason);
    }

    [Fact]
    public async Task A_report_in_which_no_bureau_answered_at_all_is_unavailable_not_no_record()
    {
        var (service, smartComply, _) = IndividualService();
        smartComply.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.IndividualFull,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.CreditRegistry, "CREDIT_REGISTRY", SmartComplyBureauStatus.Unavailable)));
        var consumer = ApiConsumer.Create("AgriPay", ApiKeys.Hash("k"), "crms_abc", CustomerCheckSections.All, 30, false, 30, null, Guid.NewGuid()).Value;

        var outcome = await service.CheckAsync(consumer, Query());

        Assert.Equal(SectionStatuses.Unavailable, outcome.Response.CreditBureau.Status);
        Assert.Equal(["CRC", "FIRST_CENTRAL", "CREDIT_REGISTRY"], outcome.Response.CreditBureau.BureausSkipped);
    }

    [Fact]
    public async Task A_company_unknown_to_the_only_bureau_that_answered_is_no_record_with_the_silent_bureau_named()
    {
        var (service, smartComply) = CompanyService();
        smartComply.Setup(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.Business,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.NoRecord)));

        var outcome = await service.CheckAsync(CompanyRequester(), CompanyQuery());

        var bureau = outcome.Response.CreditBureau;
        Assert.Equal(SectionStatuses.NoRecord, bureau.Status);
        Assert.Equal("FIRST_CENTRAL", bureau.Bureau);
        Assert.Equal(["CRC"], bureau.BureausSkipped);
        Assert.Equal("FIRST_CENTRAL holds no business record for this registration number; CRC did not answer.", bureau.Reason);
    }

    [Fact]
    public async Task A_company_check_makes_one_consolidated_call_and_keeps_its_reply_shape()
    {
        var (service, smartComply) = CompanyService();
        smartComply.Setup(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.Business,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Ok, loans: 3)));

        var outcome = await service.CheckAsync(CompanyRequester(), CompanyQuery());

        var bureau = outcome.Response.CreditBureau;
        Assert.Equal(SectionStatuses.Ok, bureau.Status);
        Assert.Equal("FIRST_CENTRAL", bureau.Bureau);
        Assert.Equal(["CRC"], bureau.BureausSkipped);
        Assert.Equal(3, bureau.Summary!.TotalLoans);
        Assert.Null(bureau.Score);
        smartComply.VerifyAll();
    }

    [Fact]
    public async Task A_company_number_no_bureau_accepts_is_refused_before_any_call()
    {
        var (service, smartComply) = CompanyService();

        var outcome = await service.CheckAsync(CompanyRequester(),
            new CompanyCheckQuery("staff-1", "RC 123456789", "RC", "Alliedsoft Ltd", [], [CompanyCheckSections.CreditBureau], 12, false, null, null, null, null));

        Assert.Equal(SectionStatuses.Unavailable, outcome.Response.CreditBureau.Status);
        Assert.StartsWith("Invalid registration number", outcome.Response.CreditBureau.Reason);
        smartComply.VerifyNoOtherCalls();
    }
}
