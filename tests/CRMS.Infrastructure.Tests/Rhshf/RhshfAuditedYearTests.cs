using CRMS.Application.Common;
using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CRMS.Infrastructure.Tests.Rhshf;

/// <summary>
/// A Credit Officer keys a year in from the FAC's audited accounts PDF, and the Financial Analysis tab
/// reads it back in the bank's terms, with the requested loan added as the pro forma.
/// </summary>
public class RhshfAuditedYearTests
{
    private static RhshfAuditedAccountsFigures Figures(Guid? source) => new(
        source, 100_000_000m, 10_000_000m, 7_000_000m, 2_000_000m,
        30_000_000m, 12_000_000m, 30_000_000m, 20_000_000m, 15_000_000m,
        12_000_000m, 3_000_000m, 5_000_000m, false, 10_000_000m, 25_000_000m,
        "Okoro & Co", "A. Okoro", "FRC/2019/ICAN/00000012345", "14 Mar 2026", "Unqualified (clean)", true);

    /// <summary>A case with one audited accounts PDF covering 2023 to 2025, as Part 1 stores it.</summary>
    private static async Task<(CRMSDbContext Db, string Reference, Guid DocumentId)> CaseWithAccountsAsync()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        await RhshfWorkflowSeeder.SeedAsync(db, NullLogger.Instance);
        var reference = (await handler.Handle(new SubmitConsolidatedEopCommand(
            RhshfEopAmendmentTests.Request(4_000m, revision: 1), "{}"))).Data!.Reference;

        var profile = (await new RhshfCreditProfileRepository(db).GetByReferenceAsync(reference))!;
        var document = new RhshfSupportingDocument(profile.Id, RhshfDocumentCategory.AuditedFinancials,
            "accounts-2023-2025.pdf", "application/pdf", "p/accounts.pdf", 1024);
        typeof(RhshfSupportingDocument).GetMethod("SetYears", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(document, [new[] { 2023, 2024, 2025 }]);
        ((List<RhshfSupportingDocument>)typeof(RhshfCreditProfile)
            .GetField("_supportingDocuments", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(profile)!).Add(document);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (db, reference, document.Id);
    }

    private static SaveRhshfAuditedYearHandler Saver(CRMSDbContext db) =>
        new(new RhshfCreditProfileRepository(db), new RhshfFinancialStatementRepository(db), db);

    private static GetRhshfFinancialAnalysisHandler Analysis(CRMSDbContext db) =>
        new(new RhshfCreditProfileRepository(db), new RhshfFinancialStatementRepository(db), new Names(),
            new RhshfAppraisalThresholdsRepository(db), new RhshfDocumentRequirementRepository(db));

    [Fact]
    public async Task A_year_keyed_in_from_the_PDF_reads_back_with_its_ratios_and_the_pro_forma()
    {
        var (db, reference, documentId) = await CaseWithAccountsAsync();

        var saved = await Saver(db).Handle(new SaveRhshfAuditedYearCommand(
            reference, null, Guid.NewGuid(), 2025, "31 Dec 2025", Figures(documentId)));
        db.ChangeTracker.Clear();
        var accounts = (await Analysis(db).Handle(new GetRhshfFinancialAnalysisQuery(reference))).Data!.Accounts!;

        Assert.True(saved.IsSuccess, saved.Error);
        var year = Assert.Single(accounts.Years);
        Assert.Equal("accounts-2023-2025.pdf", year.SourceFileName);
        Assert.Equal(0.8m, year.Year.Gearing);
        Assert.True(year.GearingPasses);
        Assert.Empty(year.VerificationGaps);
        // The case asks for 30 farmers × ₦4,000 = ₦120,000: the pro forma adds it to debt.
        Assert.Equal(120_000m, accounts.RequestedLoan);
        Assert.Equal(20_120_000m, accounts.ProForma!.TotalDebt);
        Assert.Equal(2025, accounts.ProFormaYear);
        Assert.Equal(3, accounts.YearsRequired);
        Assert.Equal("accounts-2023-2025.pdf", Assert.Single(accounts.AuditedDocuments).FileName);
    }

    [Fact]
    public async Task Figures_must_come_from_one_of_the_cases_audited_accounts_PDFs()
    {
        var (db, reference, _) = await CaseWithAccountsAsync();

        var saved = await Saver(db).Handle(new SaveRhshfAuditedYearCommand(
            reference, null, Guid.NewGuid(), 2025, null, Figures(Guid.NewGuid())));

        Assert.False(saved.IsSuccess);
        Assert.Contains("audited accounts PDFs", saved.Error);
    }

    [Fact]
    public async Task A_year_already_on_the_case_is_not_entered_twice()
    {
        var (db, reference, documentId) = await CaseWithAccountsAsync();
        await Saver(db).Handle(new SaveRhshfAuditedYearCommand(reference, null, Guid.NewGuid(), 2025, null, Figures(documentId)));
        db.ChangeTracker.Clear();

        var again = await Saver(db).Handle(new SaveRhshfAuditedYearCommand(reference, null, Guid.NewGuid(), 2025, null, Figures(documentId)));

        Assert.False(again.IsSuccess);
        Assert.Contains("already on this case", again.Error);
    }

    /// <summary>The download and the Loan Pack section, from a real analysis: a verified year and a
    /// draft year missing its auditor evidence. Set FINANALYSIS_DUMP to a file path to keep the PDF.</summary>
    [Fact]
    public async Task The_analysis_downloads_as_a_PDF_and_appears_in_the_Loan_Pack()
    {
        var (db, reference, documentId) = await CaseWithAccountsAsync();
        await Saver(db).Handle(new SaveRhshfAuditedYearCommand(reference, null, Guid.NewGuid(), 2025, "31 Dec 2025", Figures(documentId)));
        await Saver(db).Handle(new SaveRhshfAuditedYearCommand(reference, null, Guid.NewGuid(), 2024, "31 Dec 2024",
            Figures(documentId) with { Turnover = 80_000_000m, AuditorFrcNumber = null, AuditOpinion = "Qualified" }));
        db.ChangeTracker.Clear();
        var accounts = (await Analysis(db).Handle(new GetRhshfFinancialAnalysisQuery(reference))).Data!.Accounts!;

        var report = await new CRMS.Infrastructure.Documents.RhshfFinancialAnalysisPdfGenerator().GenerateAsync(
            new CRMS.Application.Rhshf.Interfaces.RhshfFinancialAnalysisReportData(
                "Bank of Agriculture", reference, "Amended Farms Ltd", "RC7654321", "Renewed Hope", "Dry Season 2026",
                "NGN", "Chidi Officer", DateTime.UtcNow, accounts));

        Assert.Equal(25m, accounts.Years.First(y => y.Year.FinancialYear == 2025).TurnoverGrowthPercent);   // 80m to 100m
        Assert.True(report.Length > 1000 && System.Text.Encoding.ASCII.GetString(report, 0, 5) == "%PDF-");
        if (Environment.GetEnvironmentVariable("FINANALYSIS_DUMP") is { Length: > 0 } dump)
            await File.WriteAllBytesAsync(dump, report);

        var workspace = (await new GetRhshfCaseWorkspaceHandler(new RhshfCreditProfileRepository(db), new Names(),
            new RhshfRoutingConfigRepository(db)).Handle(new GetRhshfCaseWorkspaceQuery(reference))).Data!;
        var pack = await new CRMS.Infrastructure.Documents.RhshfLoanPackPdfGenerator().GenerateAsync(
            new CRMS.Application.Rhshf.Interfaces.RhshfLoanPackData(
                "Bank of Agriculture", "Chidi Officer", DateTime.UtcNow, workspace, null, [], null, [], [], null, null, [], null, [],
                AuditedAccounts: accounts));

        Assert.True(pack.Length > 1000 && System.Text.Encoding.ASCII.GetString(pack, 0, 5) == "%PDF-");
    }

    private sealed class Names : IUserNameResolver
    {
        public Task<string> ResolveAsync(Guid userId, CancellationToken ct = default) => Task.FromResult("Officer");
        public Task<string?> ResolveAsync(Guid? userId, CancellationToken ct = default) => Task.FromResult<string?>(userId is null ? null : "Officer");
        public Task<IReadOnlyDictionary<Guid, string>> ResolveManyAsync(IEnumerable<Guid> userIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(userIds.Distinct().ToDictionary(id => id, _ => "Officer"));
    }
}
