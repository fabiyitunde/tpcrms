using System.Globalization;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Historical;

/// <summary>Shared texts and keys of historical onboarding (CRMS-LR-015).</summary>
public static class HistoricalOnboardingSteps
{
    public const string Off = "Historical facility onboarding is switched off (Admin > Financial Controls).";
    public const string NoCutover =
        "The bank has not set the historical cutover date (Admin > Servicing Policy). Nothing is reconstructed or activated until it is set (H1).";
    public const string FinanceOwner = "Financial Control";
    public const string OperationsOwner = "Loan Operations";

    /// <summary>The people who prepare an onboarding (stage A): never an administrator by role alone (no bypass).</summary>
    public static readonly IReadOnlyList<string> PreparerRoles =
        [Roles.DisbursementOfficer, Roles.DeploymentOfficer, Roles.FinancialControlMaker, Roles.InternalControlMaker];

    public static string SubjectKey(Guid onboardingId, string subject) => $"HIST:{onboardingId:N}:{subject}";
    public static string CertificationKey(Guid onboardingId, int snapshotVersion, int certificationVersion) =>
        $"HISTCERT-{onboardingId:N}-S{snapshotVersion}-C{certificationVersion}";
    public static string ActivationKey(Guid onboardingId) => $"HISTACT-{onboardingId:N}";
    public static string OpeningCertifiedKey(Guid facilityId) => $"OC:{facilityId:N}";

    /// <summary>The exceptions a reconstruction finds and clears itself. The others are raised by later checks.</summary>
    public static bool FoundByReconstruction(ServicingExceptionType t) =>
        ServicingReconciliationRules.IsHistoricalCheck(t)
        && t is not (ServicingExceptionType.HistoricalLateArrival or ServicingExceptionType.HistoricalReversalMismatch
            or ServicingExceptionType.HistoricalSnapshotChanged);

    /// <summary>Whether an open exception stops certification and activation. A late arrival or a later reversal is about a
    /// certified history and is a reminder; a changed snapshot is cured by reconstructing, which it must never hold.</summary>
    public static bool BlocksCertification(ServicingExceptionType t) =>
        ServicingReconciliationRules.IsHistoricalCheck(t)
        && t is not (ServicingExceptionType.HistoricalLateArrival or ServicingExceptionType.HistoricalReversalMismatch
            or ServicingExceptionType.HistoricalSnapshotChanged);
}

/// <summary>A reconstruction run, read from core banking and the evidence, not yet written.</summary>
public sealed record HistoricalReconstructionRun(HistoricalReconstructionResult Result, DateOnly Cutover, FineractLoanWithTransactions? Loan,
    HistoricalEvidencePack? Pack, DateTime ReadAtUtc);

/// <summary>
/// The parts of historical onboarding every step shares (CRMS-LR-015): the audit trail, the exception register under the
/// onboarding, and one reconstruction read from core banking, its GL and the portal's evidence. Writes nothing to core banking.
/// </summary>
public class HistoricalOnboardingService
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFineractDirectService _cbs;
    private readonly IServicingPolicy _policy;
    private readonly ServicingReadBackSettings _settings;
    private readonly TimeProvider _clock;

    public HistoricalOnboardingService(IHistoricalOnboardingRepository repo, ILoanServicingRepository servicing, IFineractDirectService cbs,
        IServicingPolicy policy, ServicingReadBackSettings settings, TimeProvider? clock = null)
    {
        _repo = repo;
        _servicing = servicing;
        _cbs = cbs;
        _policy = policy;
        _settings = settings;
        _clock = clock ?? TimeProvider.System;
    }

    public DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public Task<DateOnly?> CutoverAsync(CancellationToken ct) => _policy.GetAsync<DateOnly?>(ServicingPolicyKeys.HistoricalCutoverDate, ct);

    /// <summary>Adds one audit row (HIST-030). Sequenced per onboarding; the database holds the sequence unique.</summary>
    public async Task AuditAsync(HistoricalFacilityOnboarding o, string action, string detail, Guid? userId, string userName, CancellationToken ct)
    {
        var existing = await _repo.GetAuditAsync(o.Id, ct);
        var pendingSequence = _pendingAudit.TryGetValue(o.Id, out var p) ? p : 0;
        var next = Math.Max(existing.Count == 0 ? 0 : existing.Max(a => a.Sequence), pendingSequence) + 1;
        _pendingAudit[o.Id] = next;
        await _repo.AddAuditAsync(HistoricalOnboardingAudit.Record(o.Id, next, action, detail, userId, userName, Now, o.CorrelationId), ct);
    }

    private readonly Dictionary<Guid, int> _pendingAudit = [];

    /// <summary>Forgets audit sequences numbered but not saved (after a save the database refused).</summary>
    public void ForgetPending() => _pendingAudit.Clear();

    /// <summary>
    /// Brings the register's exceptions for the onboarding in line with what the reconstruction found: new ones raised, ones
    /// found again updated, ones no longer found cleared. A difference two people resolved with the same figures is not
    /// raised again (they accepted it). Only the types the reconstruction finds are cleared here.
    /// </summary>
    public async Task<IReadOnlyList<ServicingReconciliationException>> SyncExceptionsAsync(HistoricalFacilityOnboarding o,
        IEnumerable<HistoricalFinding> findings, Func<ServicingExceptionType, bool> scope, CancellationToken ct)
    {
        var now = Now;
        var existing = (await _repo.GetExceptionsAsync(o.Id, ct)).ToList();
        var seen = new HashSet<Guid>();
        foreach (var f in findings)
        {
            var key = HistoricalOnboardingSteps.SubjectKey(o.Id, f.Subject);
            var severity = f.Type is ServicingExceptionType.HistoricalLateArrival ? ServicingExceptionSeverity.Medium : ServicingExceptionSeverity.High;
            var open = existing.FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open && x.ExceptionType == f.Type && x.SubjectKey == key);
            if (open is not null)
            {
                open.SeenAgain(f.Expected, f.Actual, f.Detail, severity, null, now);
                seen.Add(open.Id);
                continue;
            }
            if (existing.Any(x => x.Status == ServicingExceptionStatus.Resolved && x.ExceptionType == f.Type && x.SubjectKey == key
                                  && x.Expected == Cut(f.Expected) && x.Actual == Cut(f.Actual)))
                continue;
            var owner = f.Type is ServicingExceptionType.HistoricalGlDifference or ServicingExceptionType.HistoricalUnclassifiedFinancing
                ? HistoricalOnboardingSteps.FinanceOwner : HistoricalOnboardingSteps.OperationsOwner;
            var x = ServicingReconciliationException.Open(o.FacilityId ?? Guid.Empty, o.FacilityReference ?? o.Reference, f.Type, severity,
                f.Expected, f.Actual, f.Detail, null, now, owner, key);
            await _servicing.AddExceptionAsync(x, ct);
            existing.Add(x);
            seen.Add(x.Id);
        }
        foreach (var x in existing.Where(x => x.Status == ServicingExceptionStatus.Open && !seen.Contains(x.Id) && scope(x.ExceptionType)))
            x.Clear(null, now);
        return existing;
    }

    private static string Cut(string s) => s.Length <= 500 ? s : s[..500];

    public static IReadOnlyList<ServicingReconciliationException> Blocking(IEnumerable<ServicingReconciliationException> exceptions) =>
        exceptions.Where(x => x.Status == ServicingExceptionStatus.Open && HistoricalOnboardingSteps.BlocksCertification(x.ExceptionType)).ToList();

    /// <summary>
    /// Reads the loan, its GL journals and the evidence, and rebuilds the opening position at the cutover. Fails, writing
    /// nothing, when core banking cannot be read: an unread loan is never taken as an empty one.
    /// </summary>
    public async Task<Domain.Common.Result<HistoricalReconstructionRun>> RunAsync(HistoricalFacilityOnboarding o, DateOnly cutover,
        ICreditFacilityRepository facilities, CancellationToken ct)
    {
        FineractLoanWithTransactions? loan = null;
        var extra = new List<HistoricalFinding>();
        if (o.CbsLoanId is { } loanId)
        {
            var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
            if (read.IsFailure)
                return Domain.Common.Result.Failure<HistoricalReconstructionRun>($"Core banking loan {loanId} could not be read: {read.Error}. Nothing was changed.");
            loan = read.Value;
            if (o.CbsClientId is { } client && loan.ClientId is { } readClient && client != readClient)
                extra.Add(new(ServicingExceptionType.HistoricalMissingBorrowerMapping, "client", client.ToString(CultureInfo.InvariantCulture),
                    readClient.ToString(CultureInfo.InvariantCulture), "Core banking now holds the loan under another client than the case's borrower."));
            if (await facilities.GetByCbsLoanIdAsync(loanId, ct) is { } holder && holder.Id != o.FacilityId
                && !(o.SourceId is { } s && holder.SourceId == s && holder.Cycle == o.Cycle))
                extra.Add(new(ServicingExceptionType.HistoricalDuplicateFacility, "facility", "no other facility", holder.FacilityReference,
                    $"Core banking loan {loanId} is already held by facility {holder.FacilityReference}. A loan has one facility."));
            extra.AddRange(await GlFindingsAsync(loan, cutover, ct));
        }
        if (o.SourceId is null || string.IsNullOrWhiteSpace(o.FacId))
            extra.Add(new(ServicingExceptionType.HistoricalMissingBorrowerMapping, "borrower", "a CRMS case and FAC id", "none",
                "The loan is tied to no CRMS case or FAC id. It is never matched by name, phone or narration; an officer must assign its case."));

        var pack = o.CurrentPackId is { } packId ? await _repo.GetPackAsync(packId, ct) : null;
        var records = pack?.Records.ToList() ?? [];
        var cbsIds = loan?.Transactions.Select(t => t.Id.ToString(CultureInfo.InvariantCulture)).ToList() ?? [];
        var claimed = new HashSet<(string, string)>();
        foreach (var c in await _repo.GetClaimsAsync(HistoricalSources.CoreBanking, cbsIds, ct))
            if (c.OnboardingId != o.Id) claimed.Add((c.SourceSystem, c.SourceRecordId));
        foreach (var group in records.GroupBy(r => r.Source))
            foreach (var c in await _repo.GetClaimsAsync(group.Key, group.Select(r => r.SourceRecordId).ToList(), ct))
                if (c.OnboardingId != o.Id) claimed.Add((c.SourceSystem, c.SourceRecordId));

        var identity = new HistoricalIdentity(o.FacId, o.Programme, o.Season, o.CbsLoanId, o.CbsLoanAccountNumber ?? loan?.Loan.AccountNo, o.Currency);
        var result = HistoricalReconstruction.Reconstruct(identity, loan, cutover, records, pack?.PackHash, claimed,
            _settings.GrainOffsetPaymentTypeId, extra);
        return Domain.Common.Result.Success(new HistoricalReconstructionRun(result, cutover, loan, pack, loan?.ReadAtUtc ?? Now));
    }

    /// <summary>
    /// Core banking's GL journal for every transaction counted on or before the cutover (HIST-020, DOD-09): present, balanced,
    /// for the transaction's amount, and, for one reversed, reversed in full. Read only; the CRMS never posts GL.
    /// </summary>
    private async Task<List<HistoricalFinding>> GlFindingsAsync(FineractLoanWithTransactions loan, DateOnly cutover, CancellationToken ct)
    {
        var findings = new List<HistoricalFinding>();
        foreach (var tx in loan.Transactions.Where(t => t.Date <= cutover && t.Amount > 0
                                                        && (t.TypeId == FineractLoanTransaction.Disbursement || FineractLoanTransaction.IsPaymentType(t.TypeId)))
                     .OrderBy(t => t.Id))
        {
            var entries = await _cbs.GetJournalEntriesForTransactionAsync(loan.Loan.Id, tx.Id, ct);
            var subject = $"GL:{tx.Id}";
            if (entries.IsFailure)
            {
                findings.Add(new(ServicingExceptionType.HistoricalGlDifference, subject, $"journal {GlJournalCheck.JournalReference(tx.Id)}", "not readable",
                    $"Core banking's GL journal for transaction {tx.Id} could not be read: {entries.Error}"));
                continue;
            }
            var check = GlJournalCheck.Evaluate(entries.Value, tx.Amount, tx.ManuallyReversed);
            if (check.Status != GlReconciliationStatus.Matched)
                findings.Add(new(ServicingExceptionType.HistoricalGlDifference, subject,
                    $"{check.ExpectedDebit:N2} debit = {check.ExpectedCredit:N2} credit", $"{check.ActualDebit:N2} debit, {check.ActualCredit:N2} credit",
                    $"GL journal {GlJournalCheck.JournalReference(tx.Id)} for core banking transaction {tx.Id}: {check.Detail}"));
        }
        return findings;
    }
}
