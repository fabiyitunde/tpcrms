using System.Text.Json;
using CRMS.Application.Billing;
using CRMS.Domain.Aggregates.Billing;
using CRMS.Application.Common;
using CRMS.Application.CreditBureau;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Runs per-subject credit bureau checks for a RH-SHF case: the FAC company (by RC number) plus
/// every director carrying a BVN. Replaces the original single flat company-level check that lived
/// on RhshfCreditProfile.
///
/// Mirrors ProcessNampCreditChecksCommand's structure (dedupe by BVN, idempotent on completed
/// reports, ForceRefresh deletes first) with one deliberate departure: NAMP fabricates a
/// creditScore of 600 with grade "DERIVED" when the score lookup fails. That invents data the
/// bureau never returned, and "DERIVED" isn't even handled by NAMP's own grade-badge switch so it
/// renders as a failure. Here an unavailable score stays null and the UI shows "N/A".
/// </summary>
public record ProcessRhshfCreditChecksCommand(string Reference, Guid SystemUserId, bool ForceRefresh = false)
    : IRequest<ApplicationResult<RhshfCreditCheckBatchDto>>;

public record RhshfCreditCheckBatchDto(int Requested, int Successful, int Failed, int Skipped);

public class ProcessRhshfCreditChecksHandler
    : IRequestHandler<ProcessRhshfCreditChecksCommand, ApplicationResult<RhshfCreditCheckBatchDto>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IBureauReportRepository _bureauRepo;
    private readonly IRhshfGuarantorRepository _guarantorRepo;
    private readonly BureauCheckRunner _bureauChecks;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<ProcessRhshfCreditChecksHandler> _logger;

    public ProcessRhshfCreditChecksHandler(
        IRhshfCreditProfileRepository repo, IBureauReportRepository bureauRepo,
        IRhshfGuarantorRepository guarantorRepo,
        BureauCheckRunner bureauChecks, IUnitOfWork uow, ILogger<ProcessRhshfCreditChecksHandler> logger)
    {
        _repo = repo;
        _bureauRepo = bureauRepo;
        _guarantorRepo = guarantorRepo;
        _bureauChecks = bureauChecks;
        _uow = uow;
        _logger = logger;
    }

    private enum CheckOutcome { Success, Failed, Skipped }

    public async Task<ApplicationResult<RhshfCreditCheckBatchDto>> Handle(
        ProcessRhshfCreditChecksCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<RhshfCreditCheckBatchDto>.Failure("Case not found.");
        using var _billing = BillingContext.Begin(BillingFlow.Rhshf, profile.Id, profile.Reference, "Company", request.SystemUserId);

        var existing = await _bureauRepo.GetByRhshfCreditProfileIdAsync(profile.Id, ct);

        // Force refresh starts every check again. Otherwise only the reports worth trying again are
        // removed (failed, not found, a run that never finished, a person without a bureau score)
        // and completed ones are kept, so a re-run never throws away a good report because SmartComply
        // happens to be failing at that moment. Before, the button always forced, and old reports that
        // were not removed sat beside each new one.
        var retry = request.ForceRefresh
            ? existing.ToList()
            : existing.Where(ShouldRetry).ToList();
        if (retry.Count > 0)
        {
            foreach (var report in retry)
                _bureauRepo.Delete(report);
            await _uow.SaveChangesAsync(ct);
            existing = existing.Except(retry).ToList();
        }

        // Individual subjects: directors + individual guarantors with a BVN, deduped by BVN (the same
        // person listed twice — e.g. a director who is also a guarantor — keeps a single check).
        var guarantors = await _guarantorRepo.GetByProfileIdAsync(profile.Id, ct);

        var individualSubjects = profile.GetDirectorsWithBvn()
            .Select(d => (Name: d.FullName, Bvn: d.Bvn!.Trim(), PartyId: (Guid?)d.Id, PartyType: "RhshfDirector"))
            .Concat(guarantors
                .Where(g => g.GuarantorType == RhshfGuarantorType.Individual && !string.IsNullOrWhiteSpace(g.Bvn))
                .Select(g => (Name: g.FullName, Bvn: g.Bvn!.Trim(), PartyId: (Guid?)g.Id, PartyType: "RhshfGuarantor")))
            .GroupBy(s => s.Bvn, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        // Corporate guarantors checked as businesses by RC number, deduped by RC.
        var corporateGuarantorSubjects = guarantors
            .Where(g => g.GuarantorType == RhshfGuarantorType.Corporate && !string.IsNullOrWhiteSpace(g.RcNumber))
            .Select(g => (Name: g.FullName, Rc: g.RcNumber!.Trim()))
            .GroupBy(s => s.Rc, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var hasBusinessCheck = !string.IsNullOrWhiteSpace(profile.RcNumber);
        if (individualSubjects.Count == 0 && corporateGuarantorSubjects.Count == 0 && !hasBusinessCheck)
            return ApplicationResult<RhshfCreditCheckBatchDto>.Success(new RhshfCreditCheckBatchDto(0, 0, 0, 0));

        int successful = 0, failed = 0, skipped = 0;

        // ── Individuals (directors + individual guarantors), CRC by BVN ────
        foreach (var (name, bvn, partyId, partyType) in individualSubjects)
        {
            using var _subject = BillingContext.Subject(partyType);
            switch (await RunIndividualCreditCheckAsync(name, bvn, partyId, partyType, profile.Id, existing, request.SystemUserId, ct))
            {
                case CheckOutcome.Success: successful++; break;
                case CheckOutcome.Skipped: skipped++; break;
                default: failed++; break;
            }
        }

        // ── Corporate guarantors, CRC by RC number (business) ─────────────
        foreach (var (name, rc) in corporateGuarantorSubjects)
        {
            using var _subject = BillingContext.Subject("CorporateGuarantor");
            switch (await RunGuarantorBusinessCheckAsync(name, rc, profile.Id, existing, request.SystemUserId, ct))
            {
                case CheckOutcome.Success: successful++; break;
                case CheckOutcome.Skipped: skipped++; break;
                default: failed++; break;
            }
        }

        // ── Company (business, CRC by RC number) ──────────────────────────
        if (hasBusinessCheck)
        {
            var rcNumber = profile.RcNumber.Trim();
            var alreadyDone = existing.Any(r => r.SubjectType == SubjectType.Business
                                                && r.Status == BureauReportStatus.Completed);
            if (alreadyDone)
            {
                skipped++;
            }
            else
            {
                BureauReport? started = null;
                try
                {
                    var reportResult = BureauReport.Create(
                        CreditBureauProvider.CRC, SubjectType.Business, profile.CompanyName, null, request.SystemUserId,
                        loanApplicationId: null, nampApplicationId: null, taxId: rcNumber,
                        partyId: null, partyType: "RhshfCompany", rhshfCreditProfileId: profile.Id);

                    if (reportResult.IsFailure)
                    {
                        failed++;
                    }
                    else
                    {
                        var bureauReport = reportResult.Value;
                        started = bureauReport;
                        bureauReport.MarkProcessing();
                        await _bureauRepo.AddAsync(bureauReport, ct);
                        await _uow.SaveChangesAsync(ct);

                        var outcome = await _bureauChecks.RunBusinessAsync(bureauReport, rcNumber, ct);
                        if (outcome.Succeeded)
                        {
                            // Keep the profile's flat summary fields in step — the queue and the
                            // advisory still read them, so they must not drift from the report rows.
                            profile.RecordBureauCheck(
                                outcome: bureauReport.DelinquentFacilities > 0
                                    ? RhshfBureauOutcome.Flagged : RhshfBureauOutcome.Cleared,
                                totalLoans: bureauReport.TotalAccounts,
                                activeLoans: bureauReport.ActiveLoans,
                                delinquentFacilities: bureauReport.DelinquentFacilities,
                                totalOutstanding: bureauReport.TotalOutstandingBalance,
                                totalOverdue: bureauReport.TotalOverdue,
                                rawJson: bureauReport.RawResponseJson ?? "{}");
                            successful++;
                        }
                        else
                        {
                            if (outcome.NotFound)
                                profile.RecordBureauCheckNoRecord();
                            else
                                profile.RecordBureauCheckFailure();
                            failed++;
                        }

                        await _uow.SaveChangesAsync(ct);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error running RH-SHF business credit check for {Rc}", rcNumber);
                    await FailStartedAsync(started, ex, ct);
                    failed++;
                }
            }
        }

        return ApplicationResult<RhshfCreditCheckBatchDto>.Success(
            new RhshfCreditCheckBatchDto(
                individualSubjects.Count + corporateGuarantorSubjects.Count + (hasBusinessCheck ? 1 : 0),
                successful, failed, skipped));
    }

    /// <summary>One individual CRC check by BVN — used for directors and individual guarantors; the
    /// partyType tags which. Idempotent on a completed report for the same BVN.</summary>
    private async Task<CheckOutcome> RunIndividualCreditCheckAsync(
        string name, string bvn, Guid? partyId, string partyType, Guid profileId,
        IReadOnlyList<BureauReport> existing, Guid systemUserId, CancellationToken ct)
    {
        if (existing.Any(r => string.Equals(r.BVN, bvn, StringComparison.OrdinalIgnoreCase)
                              && r.Status == BureauReportStatus.Completed))
            return CheckOutcome.Skipped;

        BureauReport? started = null;
        try
        {
            var reportResult = BureauReport.Create(
                CreditBureauProvider.CRC, SubjectType.Individual, name, bvn, systemUserId,
                loanApplicationId: null, nampApplicationId: null,
                partyId: partyId, partyType: partyType, rhshfCreditProfileId: profileId);

            if (reportResult.IsFailure) return CheckOutcome.Failed;

            var bureauReport = reportResult.Value;
            started = bureauReport;
            bureauReport.MarkProcessing();
            await _bureauRepo.AddAsync(bureauReport, ct);
            await _uow.SaveChangesAsync(ct);

            var outcome = await _bureauChecks.RunIndividualAsync(bureauReport, bvn, ct);
            await _uow.SaveChangesAsync(ct);
            return outcome.Succeeded ? CheckOutcome.Success : CheckOutcome.Failed;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running RH-SHF credit check for {Name} ({BVN})", name, bvn);
            await FailStartedAsync(started, ex, ct);
            return CheckOutcome.Failed;
        }
    }

    /// <summary>A corporate guarantor's business CRC check by RC number. Unlike the FAC company check,
    /// it does NOT write back to the profile's flat bureau summary — that summary is the FAC's own
    /// record, not a guarantor's. Idempotent on a completed report for the same RC.</summary>
    private async Task<CheckOutcome> RunGuarantorBusinessCheckAsync(
        string name, string rc, Guid profileId, IReadOnlyList<BureauReport> existing, Guid systemUserId, CancellationToken ct)
    {
        if (existing.Any(r => string.Equals(r.TaxId, rc, StringComparison.OrdinalIgnoreCase)
                              && r.Status == BureauReportStatus.Completed))
            return CheckOutcome.Skipped;

        BureauReport? started = null;
        try
        {
            var reportResult = BureauReport.Create(
                CreditBureauProvider.CRC, SubjectType.Business, name, null, systemUserId,
                loanApplicationId: null, nampApplicationId: null, taxId: rc,
                partyId: null, partyType: "RhshfGuarantor", rhshfCreditProfileId: profileId);

            if (reportResult.IsFailure) return CheckOutcome.Failed;

            var bureauReport = reportResult.Value;
            started = bureauReport;
            bureauReport.MarkProcessing();
            await _bureauRepo.AddAsync(bureauReport, ct);
            await _uow.SaveChangesAsync(ct);

            var outcome = await _bureauChecks.RunBusinessAsync(bureauReport, rc, ct);
            await _uow.SaveChangesAsync(ct);
            return outcome.Succeeded ? CheckOutcome.Success : CheckOutcome.Failed;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running RH-SHF guarantor business check for {Name} ({Rc})", name, rc);
            await FailStartedAsync(started, ex, ct);
            return CheckOutcome.Failed;
        }
    }

    /// <summary>Worth running again: failed, not found, awaiting consent, a run that has sat
    /// unfinished for ten minutes, or a person whose report came without a bureau score (null-grade
    /// reports are from before the reason was kept).</summary>
    private static bool ShouldRetry(BureauReport r) =>
        r.Status is BureauReportStatus.Failed or BureauReportStatus.NotFound or BureauReportStatus.ConsentRequired
        || (r.Status is BureauReportStatus.Pending or BureauReportStatus.Processing && r.CreatedAt < DateTime.UtcNow.AddMinutes(-10))
        || r.IsScoreMissing
        || (r.Status == BureauReportStatus.Completed && r.SubjectType == SubjectType.Individual && r.CreditScore is null);

    /// <summary>A run that threw after its report was saved leaves that report failed, with the
    /// error, instead of Processing for ever.</summary>
    private async Task FailStartedAsync(BureauReport? started, Exception ex, CancellationToken ct)
    {
        if (started is null || started.Status is not (BureauReportStatus.Processing or BureauReportStatus.Pending))
            return;
        try
        {
            started.MarkFailed($"Unexpected error: {ex.Message}");
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception saveError)
        {
            _logger.LogError(saveError, "The failed RH-SHF bureau report {Id} could not be saved.", started.Id);
        }
    }

    /// <summary>Single source of truth for score banding, shared with the UI's score-circle colours.
    /// NAMP duplicates this logic in its Razor file with different thresholds — the two disagree.</summary>
    public static string GetScoreGrade(int score) => score switch
    {
        >= 750 => "A+",
        >= 700 => "A",
        >= 650 => "B",
        >= 600 => "C",
        >= 550 => "D",
        _ => "E"
    };
}
