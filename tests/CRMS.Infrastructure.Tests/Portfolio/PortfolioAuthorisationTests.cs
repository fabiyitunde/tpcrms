using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using static CRMS.Infrastructure.Tests.Portfolio.PortfolioHarness;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>
/// CRMS-LR-017 access (§10, §16): every read and export limited to the reader's programmes, identifiers masked unless their role needs them,
/// exports only for the roles allowed them, nobody granting themselves, and every view, refusal and download audited.
/// </summary>
public class PortfolioAuthorisationTests
{
    private static async Task<(PortfolioHarness H, Domain.Aggregates.Servicing.CreditFacility Rhshf, Domain.Aggregates.Servicing.CreditFacility Namp)> TwoProgrammesAsync(string name)
    {
        var h = new PortfolioHarness(name);
        var rhshf = h.Facility("RH-1", 5_000_000m, 5_000_000m, borrowerId: "FAC-123456789");
        var namp = h.Facility("NA-1", 3_000_000m, 3_000_000m, programme: "NAMP", track: FacilityTrack.Namp, type: FacilityBorrowerType.Individual,
            borrowerId: "22233344455");
        h.Balance(rhshf, 5_000_000m);
        h.Balance(namp, 3_000_000m);
        await h.SnapshotAsync();
        return (h, rhshf, namp);
    }

    [Fact]
    public async Task P_FILTER_P_ROLES_and_DOD_11_a_programme_manager_sees_only_the_programmes_granted_to_them()
    {
        var (h, _, _) = await TwoProgrammesAsync(nameof(P_FILTER_P_ROLES_and_DOD_11_a_programme_manager_sees_only_the_programmes_granted_to_them));
        Assert.False((await h.Queries.GetSummaryAsync(ProgrammeManager, "PM", PortfolioFilterInput.None)).IsSuccess);   // no grant yet: nothing
        await h.GrantAsync(ProgrammeManager, "RH-SHF");

        var summary = await h.Ok(h.Queries.GetSummaryAsync(ProgrammeManager, "PM", PortfolioFilterInput.None));
        var page = await h.Ok(h.Queries.GetFacilitiesAsync(ProgrammeManager, "PM", PortfolioFilterInput.None, 1, 50, null));
        var byProgramme = await h.Ok(h.Queries.GetBreakdownAsync(ProgrammeManager, "PM", "programme", PortfolioFilterInput.None));

        Assert.Equal(5_000_000m, summary.ByCurrency.Single().OutstandingPrincipal);
        Assert.Equal(["RH-1"], page.Rows.Select(r => r.FacilityReference));
        Assert.Equal(["RHSHF"], byProgramme.Groups.Select(g => g.Key));
        // The whole-portfolio roles see both.
        Assert.Equal(8_000_000m, (await h.Ok(h.Queries.GetSummaryAsync(Exec, "MD", PortfolioFilterInput.None))).ByCurrency.Single().OutstandingPrincipal);
    }

    [Fact]
    public async Task PORT_025_asking_for_another_programme_is_refused_and_audited_not_silently_emptied()
    {
        var (h, _, namp) = await TwoProgrammesAsync(nameof(PORT_025_asking_for_another_programme_is_refused_and_audited_not_silently_emptied));
        await h.GrantAsync(ProgrammeManager, "RH-SHF");

        var r = await h.Queries.GetSummaryAsync(ProgrammeManager, "PM", new PortfolioFilterInput(Programme: "NAMP"));
        var d = await h.Queries.GetFacilityAsync(ProgrammeManager, "PM", namp.Id, null);

        Assert.False(r.IsSuccess);
        Assert.Equal(PortfolioAccess.ProgrammeNotAllowed, r.Error);
        Assert.False(d.IsSuccess);
        Assert.Equal(2, h.Db.PortfolioReportingAudits.Count(a => a.Action == PortfolioAuditAction.AccessDenied && a.ActorUserId == ProgrammeManager));
        Assert.False((await h.Queries.GetSummaryAsync(Nobody, "Nobody", PortfolioFilterInput.None)).IsSuccess);
        Assert.False((await h.Queries.GetSummaryAsync(Admin, "Admin", PortfolioFilterInput.None)).IsSuccess);   // an administrator sees no figures
    }

    [Fact]
    public async Task P_ROLES_borrower_identifiers_are_masked_for_roles_that_do_not_need_them()
    {
        var (h, rhshf, _) = await TwoProgrammesAsync(nameof(P_ROLES_borrower_identifiers_are_masked_for_roles_that_do_not_need_them));

        var risk = await h.Ok(h.Queries.GetFacilitiesAsync(Risk, "Risk", PortfolioFilterInput.None, 1, 50, "reference"));
        var exec = await h.Ok(h.Queries.GetFacilitiesAsync(Exec, "MD", PortfolioFilterInput.None, 1, 50, "reference"));

        Assert.Equal("22233344455", risk.Rows.Single(r => r.FacilityReference == "NA-1").BorrowerId);
        Assert.Equal("*******4455", exec.Rows.Single(r => r.FacilityReference == "NA-1").BorrowerId);
        Assert.Equal("*********6789", exec.Rows.Single(r => r.FacilityId == rhshf.Id).BorrowerId);
    }

    [Fact]
    public async Task PORT_026_an_export_is_refused_to_a_role_not_allowed_one_and_to_anyone_but_the_person_who_asked()
    {
        var (h, _, _) = await TwoProgrammesAsync(nameof(PORT_026_an_export_is_refused_to_a_role_not_allowed_one_and_to_anyone_but_the_person_who_asked));
        await h.GrantAsync(Officer, "RH-SHF");

        var officer = await h.Exports.RequestAsync(PortfolioExportKind.Portfolio, PortfolioExportFormat.Csv, PortfolioFilterInput.None, Officer, "Officer");
        Assert.False(officer.IsSuccess);
        Assert.Equal(PortfolioAccess.ExportNotAllowed, officer.Error);
        Assert.False((await h.Exports.RequestAsync(PortfolioExportKind.Portfolio, PortfolioExportFormat.Csv, PortfolioFilterInput.None, Nobody, "Nobody")).IsSuccess);

        var mine = await h.Ok(h.Exports.RequestAsync(PortfolioExportKind.Portfolio, PortfolioExportFormat.Csv, PortfolioFilterInput.None, Risk, "Risk"));
        await h.Exports.ProcessPendingAsync();
        Assert.False((await h.Exports.DownloadAsync(mine.Id, Exec, "MD")).IsSuccess);          // someone else's export
        Assert.True((await h.Exports.DownloadAsync(mine.Id, Risk, "Risk")).IsSuccess);
        Assert.Contains(h.Db.PortfolioReportingAudits, a => a.Action == PortfolioAuditAction.AccessDenied && a.ActorUserId == Officer);
    }

    [Fact]
    public async Task P_ROLES_an_export_whose_requester_lost_access_before_it_was_made_is_not_made()
    {
        var (h, _, _) = await TwoProgrammesAsync(nameof(P_ROLES_an_export_whose_requester_lost_access_before_it_was_made_is_not_made));
        await h.GrantAsync(ProgrammeManager, "RH-SHF");
        var req = await h.Ok(h.Exports.RequestAsync(PortfolioExportKind.Arrears, PortfolioExportFormat.Csv, PortfolioFilterInput.None, ProgrammeManager, "PM"));
        var grant = h.Db.PortfolioAccessGrants.Single(g => g.UserId == ProgrammeManager);
        Assert.True((await h.Access.RevokeAsync(grant.Id, Admin, "Admin")).IsSuccess);

        await h.Exports.ProcessPendingAsync();

        Assert.Equal(PortfolioExportStatus.Failed, h.Db.PortfolioExports.Single(e => e.Id == req.Id).Status);
    }

    [Fact]
    public async Task P_ROLES_nobody_grants_themselves_and_only_scoped_roles_take_a_grant()
    {
        var h = new PortfolioHarness(nameof(P_ROLES_nobody_grants_themselves_and_only_scoped_roles_take_a_grant));
        h.Roles.ByUser[Admin] = [Roles.SystemAdmin, Roles.ProgrammeManager];

        Assert.False((await h.Access.GrantAsync(Admin, "Admin", "RH-SHF", "Self", Admin, "Admin")).IsSuccess);
        Assert.False((await h.Access.GrantAsync(Exec, "MD", "RH-SHF", "Not scoped", Admin, "Admin")).IsSuccess);
        Assert.False((await h.Access.GrantAsync(ProgrammeManager, "PM", "RH-SHF", "Lead", ProgrammeManager, "PM")).IsSuccess);   // not a grant manager
        Assert.True((await h.Access.GrantAsync(ProgrammeManager, "PM", "RH-SHF", "Lead", Admin, "Admin")).IsSuccess);
        Assert.False((await h.Access.GrantAsync(ProgrammeManager, "PM", "rh-shf", "Again", Admin, "Admin")).IsSuccess);           // one active grant
    }

    [Fact]
    public void P_ROLES_the_dashboard_moves_no_money_its_services_never_touch_the_posting_orchestrator_or_core_banking_writes()
    {
        Type[] services = [typeof(PortfolioQueryService), typeof(PortfolioSnapshotService), typeof(PortfolioExportService), typeof(RecoveryCaseService),
            typeof(PortfolioFeedService), typeof(PortfolioAccessService)];
        foreach (var t in services)
            foreach (var ctor in t.GetConstructors())
                foreach (var p in ctor.GetParameters())
                {
                    Assert.NotEqual(typeof(CRMS.Application.Posting.FinancialPostingOrchestrator), p.ParameterType);
                    Assert.NotEqual(typeof(Domain.Interfaces.IFineractDirectService), p.ParameterType);
                    Assert.NotEqual(typeof(Domain.Interfaces.IFinancialPostingRepository), p.ParameterType);
                    Assert.NotEqual(typeof(Domain.Interfaces.ILoanServicingRepository), p.ParameterType);
                }
    }

    [Fact]
    public async Task PORT_030_every_view_export_download_case_change_and_refusal_is_in_the_reporting_audit()
    {
        var (h, rhshf, _) = await TwoProgrammesAsync(nameof(PORT_030_every_view_export_download_case_change_and_refusal_is_in_the_reporting_audit));
        await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", new PortfolioFilterInput(Programme: "RH-SHF")));
        var x = await h.Ok(h.Exports.RequestAsync(PortfolioExportKind.Recovery, PortfolioExportFormat.Excel, PortfolioFilterInput.None, Risk, "Risk"));
        await h.Exports.ProcessPendingAsync();
        await h.Ok(h.Exports.DownloadAsync(x.Id, Risk, "Risk"));
        await h.Ok(h.Cases.OpenAsync(rhshf.Id, RecoveryPriority.Low, null, null, Risk, "Risk"));
        await h.Queries.GetSummaryAsync(Nobody, "Nobody", PortfolioFilterInput.None);

        var audit = await h.Ok(h.Access.GetAuditAsync(Risk, null, 100));

        Assert.Contains(audit, a => a.Action == "SnapshotBuilt");
        Assert.Contains(audit, a => a.Action == "Viewed" && a.ReportReference == "Summary" && a.Filters!.Contains("RH-SHF") && a.SnapshotReference == "PS-20261207-1");
        Assert.Contains(audit, a => a.Action == "ExportRequested" && a.ReportReference == x.Reference);
        var generated = Assert.Single(audit, a => a.Action == "ExportGenerated" && a.ReportReference == x.Reference);
        var downloaded = Assert.Single(audit, a => a.Action == "ExportDownloaded" && a.ReportReference == x.Reference);
        Assert.Equal(generated.FileSha256, downloaded.FileSha256);
        Assert.Contains(audit, a => a.Action == "CaseChanged" && a.Outcome == "Opened");
        Assert.Contains(audit, a => a.Action == "AccessDenied" && a.Actor == "Nobody");
        // Read only by those who may see the whole portfolio or manage access.
        Assert.False((await h.Access.GetAuditAsync(Officer, null, 10)).IsSuccess);
    }
}
