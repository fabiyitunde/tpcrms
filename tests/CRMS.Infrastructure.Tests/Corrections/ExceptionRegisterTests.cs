using CRMS.Application.Approvals;
using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Corrections;

/// <summary>
/// The one exception register (CRMS-LR-014 §12, §13; X1 default: in the CRMS): categories, fields, lifecycle, evidence, deduplication,
/// evidence-backed closure, ageing, and that an exception never holds the correction that cures it.
/// </summary>
public class ExceptionRegisterTests
{
    private static readonly Guid Fc = ApprovalHarness.FcChecker;   // FC checker and GM Finance
    private static readonly Guid Fc2 = ApprovalHarness.FcChecker2; // FC checker
    private static readonly Guid Risk = ApprovalHarness.RiskManager;

    private static async Task<RaisedExceptionDto> RaiseDuplicateAsync(CorrectionHarness h, string a = "CBS 101", string b = "CBS 102", decimal? exposure = 50_000m,
        Guid? by = null)
    {
        await using var db = h.Ctx();
        var r = await h.Register(db).RaiseAsync(new RaiseFinancialExceptionCommand(h.FacilityId, FinancialExceptionCategory.DuplicateSuspected,
            ServicingExceptionSeverity.High, a, b, exposure, "Two receipts for the same payer, amount and day", by ?? Fc, ApprovalHarness.Name(by ?? Fc)));
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    private static async Task<Application.Common.ApplicationResult<FinancialExceptionDto>> DoAsync(CorrectionHarness h,
        Func<FinancialExceptionService, Task<Application.Common.ApplicationResult<FinancialExceptionDto>>> action)
    {
        await using var db = h.Ctx();
        return await action(h.Register(db));
    }

    private static async Task<FinancialExceptionEvidenceDto> EvidenceAsync(CorrectionHarness h, Guid id, string text = "bank confirmation", Guid? by = null)
    {
        await using var db = h.Ctx();
        var r = await h.Register(db).AddEvidenceAsync(id, new ExceptionEvidenceFile("confirmation.pdf", "application/pdf",
            System.Text.Encoding.UTF8.GetBytes(text), "Bank confirmation"), by ?? Fc, ApprovalHarness.Name(by ?? Fc));
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    [Fact]
    public void XREG_every_category_of_the_issue_is_in_the_register_and_each_type_has_one()
    {
        Assert.Equal(16, Enum.GetValues<FinancialExceptionCategory>().Length);
        Assert.Equal(FinancialExceptionCategory.PostingUnknown, FinancialExceptionCategories.Of(ServicingExceptionType.PostingOutcomeUnknown));
        Assert.Equal(FinancialExceptionCategory.DuplicateSuspected, FinancialExceptionCategories.Of(ServicingExceptionType.CorrectionDuplicateSuspected));
        Assert.Equal(FinancialExceptionCategory.MissingCBSPosting, FinancialExceptionCategories.Of(ServicingExceptionType.PostingMissingFromCoreBanking));
        Assert.Equal(FinancialExceptionCategory.MissingGLJournal, FinancialExceptionCategories.Of(ServicingExceptionType.PostingGlEntryMissing));
        Assert.Equal(FinancialExceptionCategory.AmountMismatch, FinancialExceptionCategories.Of(ServicingExceptionType.CashAmountMismatch));
        Assert.Equal(FinancialExceptionCategory.CurrencyMismatch, FinancialExceptionCategories.Of(ServicingExceptionType.PostingCurrencyMismatch));
        Assert.Equal(FinancialExceptionCategory.FacilityMismatch, FinancialExceptionCategories.Of(ServicingExceptionType.PostingWrongFacility));
        Assert.Equal(FinancialExceptionCategory.BorrowerMismatch, FinancialExceptionCategories.Of(ServicingExceptionType.PostingWrongBorrower));
        Assert.Equal(FinancialExceptionCategory.ReversalMismatch, FinancialExceptionCategories.Of(ServicingExceptionType.CashReversalMismatch));
        Assert.Equal(FinancialExceptionCategory.AllocationMismatch, FinancialExceptionCategories.Of(ServicingExceptionType.MixedReservationMismatch));
        Assert.Equal(FinancialExceptionCategory.BankReconciliationMismatch, FinancialExceptionCategories.Of(ServicingExceptionType.CashPostingWithoutBankCredit));
        Assert.Equal(FinancialExceptionCategory.GrainSettlementConflict, FinancialExceptionCategories.Of(ServicingExceptionType.GmpQuantityOverAllocated));
        Assert.Equal(FinancialExceptionCategory.InterestCalculationMismatch, FinancialExceptionCategories.Of(ServicingExceptionType.InterestRepaidMismatch));
        // The register's own exceptions are never cleared by a read that simply does not find them again.
        Assert.False(Application.Servicing.ServicingReconciliationRules.ClearsItself(ServicingExceptionType.CorrectionDuplicateSuspected));
        Assert.False(Application.Servicing.ServicingReconciliationRules.ClearsItself(ServicingExceptionType.CorrectionRaisedByStaff));
    }

    [Fact]
    public async Task XFIELDS_and_RC_005_a_suspected_duplicate_carries_every_field_and_is_investigated_never_reversed_on_likeness()
    {
        var h = await CorrectionHarness.StartAsync();
        var raised = await RaiseDuplicateAsync(h);
        var x = raised.Exception;

        Assert.StartsWith("EXC-", x.Reference);
        Assert.Equal(nameof(FinancialExceptionCategory.DuplicateSuspected), x.Category);
        Assert.Equal("High", x.Severity);
        Assert.Equal(50_000m, x.FinancialExposure);
        Assert.Equal("CBS 101", x.SourceTransactionId);
        Assert.Equal(nameof(FinancialExceptionStage.Open), x.Stage);
        Assert.False(string.IsNullOrWhiteSpace(x.Owner));
        Assert.Equal(h.Clock.Now, x.FirstSeenAt);
        Assert.Contains("RC-005", x.Detail);
        // Nothing reversed: no correction, no reversal posting.
        Assert.Empty(await h.CorrectionsAsync());
        Assert.Empty(await h.ReversalPostingsAsync());
    }

    [Fact]
    public async Task XLIFE_and_XEVID_and_RC_006_an_exception_goes_from_open_to_closed_on_evidence_by_two_people_and_can_be_reopened()
    {
        var h = await CorrectionHarness.StartAsync();
        var x = (await RaiseDuplicateAsync(h)).Exception;

        Assert.True((await DoAsync(h, r => r.AssignAsync(x.Id, Fc2, "Fola FC Checker", Fc, "Funmi"))).IsSuccess);
        Assert.False((await DoAsync(h, r => r.StartInvestigationAsync(x.Id, "not mine", Risk, "Remi"))).IsSuccess);
        Assert.Equal(nameof(FinancialExceptionStage.UnderInvestigation),
            (await DoAsync(h, r => r.StartInvestigationAsync(x.Id, "Pulled both bank lines", Fc2, "Fola"))).Data!.Stage);
        Assert.Equal(nameof(FinancialExceptionStage.AwaitingExternalConfirmation),
            (await DoAsync(h, r => r.AwaitExternalAsync(x.Id, "Asked the bank's settlement desk", Fc2, "Fola"))).Data!.Stage);

        // RC-006: resolved only on authoritative evidence; with money at stake, a note alone is not enough.
        Assert.True((await DoAsync(h, r => r.ProposeResolutionAsync(x.Id, "The bank confirms two separate payments; not a duplicate", Fc, "Funmi"))).IsSuccess);
        var noEvidence = await DoAsync(h, r => r.ConfirmResolutionAsync(x.Id, null, Risk, "Remi"));
        Assert.False(noEvidence.IsSuccess);
        Assert.Contains("evidence", noEvidence.Error);
        var file = await EvidenceAsync(h, x.Id, "settlement desk letter", Fc2);
        Assert.Equal(FinancialExceptionEvidence.HashOf(System.Text.Encoding.UTF8.GetBytes("settlement desk letter")), file.ContentHash);
        Assert.Equal(nameof(FinancialExceptionStage.Resolved), (await DoAsync(h, r => r.ConfirmResolutionAsync(x.Id, "Agreed", Risk, "Remi"))).Data!.Stage);

        // A material exception is not closed by the one who proposed its resolution; a second person closes it on the evidence.
        Assert.False((await DoAsync(h, r => r.CloseAsync(x.Id, file.Id, "Closing", Fc, "Funmi"))).IsSuccess);
        var closed = await DoAsync(h, r => r.CloseAsync(x.Id, file.Id, "Two payments confirmed by the bank", Fc2, "Fola"));
        Assert.True(closed.IsSuccess, closed.Error);
        Assert.Equal(nameof(FinancialExceptionStage.Closed), closed.Data!.Stage);
        Assert.Equal(file.Id, closed.Data.ClosureEvidenceId);

        var reopened = await DoAsync(h, r => r.ReopenAsync(x.Id, "The bank withdrew its letter", Risk, "Remi"));
        Assert.True(reopened.IsSuccess, reopened.Error);
        Assert.Equal(nameof(FinancialExceptionStage.Reopened), reopened.Data!.Stage);
        Assert.Equal(nameof(ServicingExceptionStatus.Open), reopened.Data.Status);

        await using var db = h.Ctx();
        var detail = (await h.Register(db).DetailAsync(x.Id, Fc)).Data!;
        var steps = detail.Steps.Select(s => s.Action).ToList();
        Assert.Equal(["Assigned", "InvestigationStarted", "AwaitingExternal", "Requested", "EvidenceAdded", "Confirmed", "Closed", "Reopened"], steps);
        // XEVID: evidence is kept with its uploader and time, never removed.
        var kept = Assert.Single(detail.Evidence);
        Assert.Equal("Fola FC Checker", kept.UploadedBy);
        Assert.Equal(1, await db.FinancialExceptionEvidence.CountAsync());
    }

    [Fact]
    public async Task REV_022_and_DOD_11_an_exception_is_never_closed_without_evidence_or_by_setting_a_status()
    {
        var h = await CorrectionHarness.StartAsync();
        var x = (await RaiseDuplicateAsync(h, exposure: null)).Exception;

        // Still open: closing is refused, whatever the evidence.
        var file = await EvidenceAsync(h, x.Id);
        Assert.False((await DoAsync(h, r => r.CloseAsync(x.Id, file.Id, "close it", Risk, "Remi"))).IsSuccess);
        Assert.True((await DoAsync(h, r => r.ProposeResolutionAsync(x.Id, "Not a duplicate", Fc, "Funmi"))).IsSuccess);
        Assert.True((await DoAsync(h, r => r.ConfirmResolutionAsync(x.Id, null, Risk, "Remi"))).IsSuccess);

        // Resolved, but naming no evidence kept with it: refused.
        var noEvidence = await DoAsync(h, r => r.CloseAsync(x.Id, Guid.NewGuid(), "closing", Risk, "Remi"));
        Assert.False(noEvidence.IsSuccess);
        Assert.Contains("evidence", noEvidence.Error);
        // An administrator, or a role that may not close, cannot either.
        Assert.False((await DoAsync(h, r => r.CloseAsync(x.Id, file.Id, "closing", ApprovalHarness.Admin, "Ade"))).IsSuccess);
        Assert.False((await DoAsync(h, r => r.CloseAsync(x.Id, file.Id, "closing", ApprovalHarness.Outsider, "Lola"))).IsSuccess);
        // The proposer cannot close it (it is of high severity); a second person can.
        Assert.False((await DoAsync(h, r => r.CloseAsync(x.Id, file.Id, "closing", Fc, "Funmi"))).IsSuccess);
        Assert.True((await DoAsync(h, r => r.CloseAsync(x.Id, file.Id, "closing on the bank's letter", Fc2, "Fola"))).IsSuccess);
    }

    [Fact]
    public async Task REV_021_a_duplicate_exception_is_deduplicated_while_open_and_linked_once_resolved()
    {
        var h = await CorrectionHarness.StartAsync();
        var first = await RaiseDuplicateAsync(h, "CBS 201", "CBS 202", exposure: null);
        var again = await RaiseDuplicateAsync(h, "CBS 202", "CBS 201", exposure: null);

        Assert.True(again.Deduplicated);
        Assert.Equal(first.Exception.Id, again.Exception.Id);
        Assert.Equal(2, again.Exception.Occurrences);

        Assert.True((await DoAsync(h, r => r.ProposeResolutionAsync(first.Exception.Id, "Explained", Fc, "Funmi"))).IsSuccess);
        Assert.True((await DoAsync(h, r => r.ConfirmResolutionAsync(first.Exception.Id, null, Risk, "Remi"))).IsSuccess);
        var later = await RaiseDuplicateAsync(h, "CBS 201", "CBS 202", exposure: null);

        Assert.False(later.Deduplicated);
        Assert.NotEqual(first.Exception.Id, later.Exception.Id);
        Assert.Equal(first.Exception.Id, later.LinkedTo);
        Assert.Equal(first.Exception.Id, later.Exception.LinkedExceptionId);
    }

    [Fact]
    public async Task XEVID_a_stored_file_whose_bytes_changed_is_never_served_and_the_same_file_twice_is_refused()
    {
        var h = await CorrectionHarness.StartAsync();
        var x = (await RaiseDuplicateAsync(h)).Exception;
        var file = await EvidenceAsync(h, x.Id, "original letter");

        await using (var db = h.Ctx())
        {
            var twice = await h.Register(db).AddEvidenceAsync(x.Id, new ExceptionEvidenceFile("copy.pdf", "application/pdf",
                System.Text.Encoding.UTF8.GetBytes("original letter")), Fc, "Funmi");
            Assert.False(twice.IsSuccess);
        }
        await using (var db = h.Ctx())
            Assert.True((await h.Register(db).EvidenceFileAsync(file.Id, Fc)).IsSuccess);
        var path = (await (h.Ctx()).FinancialExceptionEvidence.AsNoTracking().SingleAsync(e => e.Id == file.Id)).StoragePath;
        h.Approvals.Storage.Tamper(path);
        await using (var db = h.Ctx())
        {
            var served = await h.Register(db).EvidenceFileAsync(file.Id, Fc);
            Assert.False(served.IsSuccess);
            Assert.Contains("fingerprint", served.Error);
        }
    }

    [Fact]
    public async Task XLIFE_ageing_and_sla_mark_an_open_exception_overdue_by_severity()
    {
        var h = await CorrectionHarness.StartAsync();
        var x = (await RaiseDuplicateAsync(h)).Exception;
        Assert.False(x.Overdue);
        Assert.Equal(24, x.SlaHours);

        h.Clock.Now = h.Clock.Now.AddHours(25);
        await using var db = h.Ctx();
        var overdue = (await h.Register(db).ListAsync(new FinancialExceptionFilter(FacilityId: h.FacilityId), null, overdueOnly: true, Fc)).Data!;
        var row = Assert.Single(overdue);
        Assert.True(row.AgeHours >= 25);
        var byCategory = (await h.Register(db).ListAsync(new FinancialExceptionFilter(FacilityId: h.FacilityId), FinancialExceptionCategory.ReversalMismatch,
            false, Fc)).Data!;
        Assert.Empty(byCategory);
        // Nobody outside the money and control roles sees the register.
        Assert.False((await h.Register(db).ListAsync(new FinancialExceptionFilter(), null, false, ApprovalHarness.Outsider)).IsSuccess);
    }

    [Fact]
    public async Task XLIFE_an_exception_never_holds_the_correction_that_cures_it_and_follows_it_to_reconciliation()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(90_000m, "BANK-DUP-1");
        var x = (await RaiseDuplicateAsync(h, original.ExternalTransactionReference!, "CBS 999")).Exception;

        // The open duplicate holds every other posting on the loan (MC-024) ...
        var other = await h.P.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 10_000m, "BANK-OTHER");
        var held = await h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.CashRepayment, 10_000m, other, "BANK-OTHER"));
        Assert.False(held.IsSuccess);
        Assert.Contains("ReconciliationHold", held.Error);

        // ... but not the reversal raised to cure it.
        var asked = await h.ReverseAsync(original, 90_000m, subject: x.Id, reason: CorrectionReasonCode.DuplicatePosting);
        Assert.True(asked.IsSuccess, asked.Error);
        Assert.Equal(nameof(FinancialExceptionStage.PendingCorrectionApproval), (await h.ExceptionAsync(x.Id)).Stage.ToString());
        var c = await h.ApproveAndRunAsync(asked.Data!.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        var after = await h.ExceptionAsync(x.Id);
        Assert.Equal(FinancialExceptionStage.ReconciliationPending, after.Stage);
        Assert.Equal(c.Id, after.CorrectionRequestId);
        Assert.Equal(c.ApprovalReference, after.ApprovalReference);
        await using var db = h.Ctx();
        var detail = (await h.Register(db).DetailAsync(x.Id, Fc)).Data!;
        Assert.Equal(c.Reference, detail.Correction!.Reference);
        Assert.Equal(nameof(PostingReconciliationStatus.Reconciled), detail.Posting!.ReconciliationStatus);
    }

    [Fact]
    public async Task PERM_COR_assigning_needs_the_right_role_and_an_administrator_has_none()
    {
        var h = await CorrectionHarness.StartAsync();
        var x = (await RaiseDuplicateAsync(h)).Exception;

        Assert.False((await DoAsync(h, r => r.AssignAsync(x.Id, Fc2, "Fola", ApprovalHarness.Admin, "Ade"))).IsSuccess);
        Assert.False((await DoAsync(h, r => r.AssignAsync(x.Id, Fc2, "Fola", ApprovalHarness.FcMaker, "Femi"))).IsSuccess);
        Assert.True((await DoAsync(h, r => r.AssignAsync(x.Id, Fc2, "Fola", Risk, "Remi"))).IsSuccess);
        // The person who proposes cannot confirm, whatever roles they hold.
        Assert.True((await DoAsync(h, r => r.ProposeResolutionAsync(x.Id, "explained", Fc, "Funmi"))).IsSuccess);
        Assert.False((await DoAsync(h, r => r.ConfirmResolutionAsync(x.Id, null, Fc, "Funmi"))).IsSuccess);
    }

    [Fact]
    public async Task SWITCH_the_register_lifecycle_is_off_while_financial_reversals_are_off()
    {
        var h = await CorrectionHarness.StartAsync(reversalsOn: false);
        await using var db = h.Ctx();
        var r = await h.Register(db).RaiseAsync(new RaiseFinancialExceptionCommand(h.FacilityId, FinancialExceptionCategory.HistoricalDataConflict,
            ServicingExceptionSeverity.Medium, "WET-2025-001", null, null, "Opening balance differs from the ledger", Fc, "Funmi"));
        Assert.False(r.IsSuccess);
        Assert.Contains("switched off", r.Error);
    }

    [Fact]
    public async Task XEVID_only_listed_file_kinds_are_kept_each_under_its_own_type_and_every_download_is_logged()
    {
        var h = await CorrectionHarness.StartAsync();
        var x = (await RaiseDuplicateAsync(h)).Exception;

        await using (var db = h.Ctx())
        {
            // A page or script is never kept, whatever type the uploader claims for it.
            var html = await h.Register(db).AddEvidenceAsync(x.Id, new ExceptionEvidenceFile("advice.html", "application/pdf",
                System.Text.Encoding.UTF8.GetBytes("<script>alert(1)</script>")), Fc, "Funmi");
            Assert.False(html.IsSuccess);
            Assert.Equal(ExceptionEvidenceTypes.Refused, html.Error);
        }
        FinancialExceptionEvidenceDto pdf;
        await using (var db = h.Ctx())
        {
            // A PDF said to be HTML is stored as the PDF it is named.
            var r = await h.Register(db).AddEvidenceAsync(x.Id, new ExceptionEvidenceFile("advice.pdf", "text/html",
                System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 bank advice")), Fc, "Funmi");
            Assert.True(r.IsSuccess, r.Error);
            pdf = r.Data!;
        }
        Assert.Equal("application/pdf", pdf.ContentType);

        await using (var db = h.Ctx())
        {
            var download = await h.Register(db).EvidenceFileAsync(pdf.Id, Fc);
            Assert.True(download.IsSuccess, download.Error);
            Assert.Equal("application/pdf", download.Data!.ContentType);
        }
        await using (var db = h.Ctx())
        {
            var log = Assert.Single(await db.DataAccessLogs.AsNoTracking().Where(l => l.EntityId == pdf.Id).ToListAsync());
            Assert.Equal(Fc, log.UserId);
            Assert.Equal(DataAccessType.Download, log.AccessType);
            Assert.Equal("advice.pdf", log.EntityReference);
        }

        // A type not on the list (a row stored before the list existed) is served as plain bytes.
        Assert.Equal(ExceptionEvidenceTypes.OctetStream, ExceptionEvidenceTypes.Safe("text/html"));
        Assert.Equal(ExceptionEvidenceTypes.OctetStream, ExceptionEvidenceTypes.Safe(null));
        Assert.Equal("image/png", ExceptionEvidenceTypes.Safe("IMAGE/PNG; charset=binary"));
    }
}
