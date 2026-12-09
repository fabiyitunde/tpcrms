using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Programmes;

/// <summary>
/// One asset's REA subsidy under NAPEIFP (CRMS-LR-019 NAP-008, NAP-SUBSIDY, ADP-012, ADP-013, DOD-08), tracked apart from the loan on its
/// own ledger (<see cref="ProgrammeSubsidyEntry"/>): the gross asset cost, the approved entitlement (capped by the product policy's
/// percentage), the conditions, the verified KPI completion, the claim, each confirmed receipt and any authorised treatment of the loan
/// principal, each held separately.
/// <para>
/// Approval is never cash: nothing is received until a person records a receipt and a different person confirms it. Nothing reduces the
/// loan principal unless the policy carries the approved treatment rule, and even then only through a four-stage approval and a posting
/// the LR-013 orchestrator makes and core banking confirms; the subsidy is never netted into the core banking balance. One subsidy per
/// asset (unique).
/// </para>
/// </summary>
public class ProgrammeSubsidy : AggregateRoot
{
    public string ProgrammeCode { get; private set; } = string.Empty;
    public Guid AssetId { get; private set; }
    public string AssetReference { get; private set; } = string.Empty;
    public Guid ApplicationId { get; private set; }
    public Guid EspParticipantId { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public decimal GrossCost { get; private set; }
    /// <summary>The policy's cap when the entitlement was recorded (for example 60).</summary>
    public decimal MaxPercent { get; private set; }
    public decimal EntitlementPercent { get; private set; }
    public decimal EntitlementAmount { get; private set; }
    public string Conditions { get; private set; } = string.Empty;
    public string ReaApprovalReference { get; private set; } = string.Empty;
    public Guid EntitlementRecordedByUserId { get; private set; }
    public string EntitlementRecordedBy { get; private set; } = string.Empty;
    public Guid? EntitlementApprovedByUserId { get; private set; }
    public string? EntitlementApprovedBy { get; private set; }

    public string? KpiReference { get; private set; }
    public DateOnly? KpiCompletedOn { get; private set; }
    public Guid? KpiRecordedByUserId { get; private set; }
    public Guid? KpiVerifiedByUserId { get; private set; }
    public string? KpiVerifiedBy { get; private set; }

    public string? ClaimReference { get; private set; }
    public decimal ClaimedAmount { get; private set; }
    public DateOnly? ClaimedOn { get; private set; }

    public decimal? PendingReceiptAmount { get; private set; }
    public string? PendingReceiptReference { get; private set; }
    public DateOnly? PendingReceiptDate { get; private set; }
    public Guid? PendingReceiptRecordedByUserId { get; private set; }

    /// <summary>Confirmed by two people. Held on the subsidy ledger; never the loan's until an approved treatment is posted.</summary>
    public decimal ReceivedAmount { get; private set; }
    /// <summary>Applied to the loan principal by a confirmed posting under the approved rule.</summary>
    public decimal AppliedToPrincipal { get; private set; }
    /// <summary>Asked to be applied and not yet confirmed or failed.</summary>
    public decimal TreatmentPendingAmount { get; private set; }
    public Guid? TreatmentApprovalRequestId { get; private set; }
    public string? TreatmentApprovalReference { get; private set; }
    public Guid? TreatmentInstructionId { get; private set; }
    public Guid? TreatmentFacilityId { get; private set; }

    public ProgrammeSubsidyStatus Status { get; private set; }
    public int EntryCount { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    /// <summary>Concurrency token, raised on every change: two people never write the same step at once.</summary>
    public int Version { get; private set; }

    private ProgrammeSubsidy() { }

    /// <summary>Held on the subsidy ledger and not applied to the loan: the part that is never netted into the core banking balance.</summary>
    public decimal HeldSeparately => ReceivedAmount - AppliedToPrincipal - TreatmentPendingAmount;

    public bool EntitlementApproved => EntitlementApprovedByUserId is not null && Status != ProgrammeSubsidyStatus.Rejected;
    public bool KpiVerified => KpiVerifiedByUserId is not null;

    private ProgrammeSubsidyEntry Entry(ProgrammeSubsidyEntryType type, string? reference, string? note, Guid? userId, string actor, DateTime nowUtc,
        decimal entitlement = 0, decimal claimed = 0, decimal received = 0, decimal applied = 0, decimal pending = 0, string? receiptKey = null)
    {
        EntryCount++;
        UpdatedAt = nowUtc;
        Version++;
        return new ProgrammeSubsidyEntry(Id, EntryCount, type, entitlement, claimed, received, applied, pending, reference, note, receiptKey, userId, actor,
            nowUtc);
    }

    /// <summary>
    /// The first person records REA's approved entitlement (NAP-SUBSIDY): the gross cost (the asset's), the percentage within the policy's
    /// cap, the conditions and REA's approval reference. No money: the entitlement is never a receipt and never reduces the loan (ADP-012).
    /// </summary>
    public static Result<(ProgrammeSubsidy Subsidy, ProgrammeSubsidyEntry Entry)> RecordEntitlement(ProgrammeAsset asset, decimal maxPercent,
        decimal entitlementPercent, string conditions, string reaApprovalReference, Guid userId, string userName, DateTime nowUtc)
    {
        if (maxPercent is <= 0 or > 100)
            return Result.Failure<(ProgrammeSubsidy, ProgrammeSubsidyEntry)>("The product policy carries no subsidy cap; a subsidy needs an approved policy rule first.");
        if (entitlementPercent <= 0 || entitlementPercent > maxPercent)
            return Result.Failure<(ProgrammeSubsidy, ProgrammeSubsidyEntry)>($"The entitlement must be above 0% and at most the policy's {maxPercent:0.##}%.");
        if (string.IsNullOrWhiteSpace(conditions))
            return Result.Failure<(ProgrammeSubsidy, ProgrammeSubsidyEntry)>("Record the subsidy's conditions (the qualifying KPIs).");
        if (string.IsNullOrWhiteSpace(reaApprovalReference) || reaApprovalReference.Trim().Length > 100)
            return Result.Failure<(ProgrammeSubsidy, ProgrammeSubsidyEntry)>("Give REA's approval reference (up to 100 characters).");
        if (userId == Guid.Empty)
            return Result.Failure<(ProgrammeSubsidy, ProgrammeSubsidyEntry)>("Sign in again.");
        var amount = Math.Round(asset.GrossCost * entitlementPercent / 100m, 2, MidpointRounding.ToZero);
        var s = new ProgrammeSubsidy
        {
            ProgrammeCode = asset.ProgrammeCode,
            AssetId = asset.Id,
            AssetReference = asset.Reference,
            ApplicationId = asset.ApplicationId,
            EspParticipantId = asset.EspParticipantId,
            Currency = asset.Currency,
            GrossCost = asset.GrossCost,
            MaxPercent = maxPercent,
            EntitlementPercent = entitlementPercent,
            EntitlementAmount = amount,
            Conditions = conditions.Trim(),
            ReaApprovalReference = reaApprovalReference.Trim(),
            EntitlementRecordedByUserId = userId,
            EntitlementRecordedBy = userName,
            Status = ProgrammeSubsidyStatus.EntitlementPending,
        };
        s.SetAuditInfo(userName, isNew: true);
        var e = s.Entry(ProgrammeSubsidyEntryType.EntitlementRecorded, s.ReaApprovalReference,
            $"Gross cost {s.Currency} {s.GrossCost:N2}; {entitlementPercent:0.##}% of it, capped at {maxPercent:0.##}%. Conditions: {s.Conditions}", userId,
            userName, nowUtc, entitlement: amount);
        return Result.Success((s, e));
    }

    /// <summary>A different person approves or rejects the recorded entitlement.</summary>
    public Result<ProgrammeSubsidyEntry> DecideEntitlement(bool approve, string? reason, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status != ProgrammeSubsidyStatus.EntitlementPending)
            return Result.Failure<ProgrammeSubsidyEntry>("There is no entitlement waiting for a decision.");
        if (userId == Guid.Empty) return Result.Failure<ProgrammeSubsidyEntry>("Sign in again.");
        if (userId == EntitlementRecordedByUserId)
            return Result.Failure<ProgrammeSubsidyEntry>("You recorded this entitlement, so a second person must approve it.");
        if (!approve && string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ProgrammeSubsidyEntry>("Give the reason for rejecting the entitlement.");
        EntitlementApprovedByUserId = approve ? userId : null;
        EntitlementApprovedBy = approve ? userName : null;
        Status = approve ? ProgrammeSubsidyStatus.Entitled : ProgrammeSubsidyStatus.Rejected;
        return Result.Success(approve
            ? Entry(ProgrammeSubsidyEntryType.EntitlementApproved, ReaApprovalReference, "Entitlement approved; no money is due until a receipt is confirmed.",
                userId, userName, nowUtc)
            : Entry(ProgrammeSubsidyEntryType.EntitlementRejected, ReaApprovalReference, reason!.Trim(), userId, userName, nowUtc,
                entitlement: -EntitlementAmount));
    }

    /// <summary>One person records the KPI completion REA's conditions name (with its evidence reference).</summary>
    public Result<ProgrammeSubsidyEntry> RecordKpi(string reference, DateOnly completedOn, string note, Guid userId, string userName, DateOnly today,
        DateTime nowUtc)
    {
        if (Status is not (ProgrammeSubsidyStatus.Entitled or ProgrammeSubsidyStatus.KpiPending))
            return Result.Failure<ProgrammeSubsidyEntry>(Status == ProgrammeSubsidyStatus.EntitlementPending
                ? "The entitlement has not been approved by a second person yet."
                : $"The subsidy is {Status}; its KPI completion is already recorded.");
        if (Status == ProgrammeSubsidyStatus.KpiPending)
            return Result.Failure<ProgrammeSubsidyEntry>("A KPI completion is already waiting for verification.");
        if (string.IsNullOrWhiteSpace(reference) || reference.Trim().Length > 100)
            return Result.Failure<ProgrammeSubsidyEntry>("Give the KPI evidence reference (up to 100 characters).");
        if (completedOn > today)
            return Result.Failure<ProgrammeSubsidyEntry>("A KPI cannot be completed in the future.");
        if (string.IsNullOrWhiteSpace(note)) return Result.Failure<ProgrammeSubsidyEntry>("Say what the KPI evidence shows.");
        if (userId == Guid.Empty) return Result.Failure<ProgrammeSubsidyEntry>("Sign in again.");
        KpiReference = reference.Trim();
        KpiCompletedOn = completedOn;
        KpiRecordedByUserId = userId;
        Status = ProgrammeSubsidyStatus.KpiPending;
        return Result.Success(Entry(ProgrammeSubsidyEntryType.KpiRecorded, KpiReference, note.Trim(), userId, userName, nowUtc));
    }

    /// <summary>A different person verifies (or rejects) the KPI completion.</summary>
    public Result<ProgrammeSubsidyEntry> VerifyKpi(bool confirm, string? reason, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status != ProgrammeSubsidyStatus.KpiPending)
            return Result.Failure<ProgrammeSubsidyEntry>("There is no KPI completion waiting for verification.");
        if (userId == Guid.Empty) return Result.Failure<ProgrammeSubsidyEntry>("Sign in again.");
        if (userId == KpiRecordedByUserId)
            return Result.Failure<ProgrammeSubsidyEntry>("You recorded this KPI completion, so a second person must verify it.");
        if (!confirm && string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ProgrammeSubsidyEntry>("Give the reason for rejecting the KPI evidence.");
        if (confirm)
        {
            KpiVerifiedByUserId = userId;
            KpiVerifiedBy = userName;
            Status = ProgrammeSubsidyStatus.KpiVerified;
            return Result.Success(Entry(ProgrammeSubsidyEntryType.KpiVerified, KpiReference, "KPI completion verified.", userId, userName, nowUtc));
        }
        Status = ProgrammeSubsidyStatus.Entitled;
        var e = Entry(ProgrammeSubsidyEntryType.KpiRejected, KpiReference, reason!.Trim(), userId, userName, nowUtc);
        KpiReference = null;
        KpiCompletedOn = null;
        KpiRecordedByUserId = null;
        return Result.Success(e);
    }

    /// <summary>The claim lodged with REA, after the KPI is verified and the asset's installation is verified (the caller checks the asset).
    /// Still no money: a claim is never a receipt.</summary>
    public Result<ProgrammeSubsidyEntry> Claim(string reference, decimal amount, DateOnly claimedOn, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status != ProgrammeSubsidyStatus.KpiVerified)
            return Result.Failure<ProgrammeSubsidyEntry>(Status is ProgrammeSubsidyStatus.Entitled or ProgrammeSubsidyStatus.KpiPending
                ? "The KPI completion is not verified by two people, so nothing can be claimed."
                : $"The subsidy is {Status}; it has already been claimed.");
        if (string.IsNullOrWhiteSpace(reference) || reference.Trim().Length > 100)
            return Result.Failure<ProgrammeSubsidyEntry>("Give the claim reference (up to 100 characters).");
        if (amount <= 0 || amount > EntitlementAmount)
            return Result.Failure<ProgrammeSubsidyEntry>($"A claim must be above zero and at most the approved entitlement of {Currency} {EntitlementAmount:N2}.");
        if (userId == Guid.Empty) return Result.Failure<ProgrammeSubsidyEntry>("Sign in again.");
        ClaimReference = reference.Trim();
        ClaimedAmount = amount;
        ClaimedOn = claimedOn;
        Status = ProgrammeSubsidyStatus.Claimed;
        return Result.Success(Entry(ProgrammeSubsidyEntryType.Claimed, ClaimReference, $"Claimed {Currency} {amount:N2} from REA.", userId, userName, nowUtc,
            claimed: amount));
    }

    /// <summary>One person records money REA paid (the bank's reference). Not cash for any purpose until a second person confirms it.</summary>
    public Result<ProgrammeSubsidyEntry> RecordReceipt(decimal amount, string bankReference, DateOnly receivedOn, Guid userId, string userName, DateOnly today,
        DateTime nowUtc)
    {
        if (Status is not (ProgrammeSubsidyStatus.Claimed or ProgrammeSubsidyStatus.Received))
            return Result.Failure<ProgrammeSubsidyEntry>(Status == ProgrammeSubsidyStatus.ReceiptPending
                ? "A receipt is already waiting for confirmation."
                : "Nothing has been claimed, so no receipt can be recorded. An approved entitlement is not cash.");
        if (amount <= 0 || ReceivedAmount + amount > ClaimedAmount)
            return Result.Failure<ProgrammeSubsidyEntry>($"A receipt must be above zero and, with what was received before, at most the {Currency} {ClaimedAmount:N2} claimed.");
        if (string.IsNullOrWhiteSpace(bankReference) || bankReference.Trim().Length > 100)
            return Result.Failure<ProgrammeSubsidyEntry>("Give the bank's reference for the receipt (up to 100 characters).");
        if (receivedOn > today) return Result.Failure<ProgrammeSubsidyEntry>("A receipt cannot be dated in the future.");
        if (userId == Guid.Empty) return Result.Failure<ProgrammeSubsidyEntry>("Sign in again.");
        PendingReceiptAmount = amount;
        PendingReceiptReference = bankReference.Trim();
        PendingReceiptDate = receivedOn;
        PendingReceiptRecordedByUserId = userId;
        Status = ProgrammeSubsidyStatus.ReceiptPending;
        return Result.Success(Entry(ProgrammeSubsidyEntryType.ReceiptRecorded, PendingReceiptReference,
            $"{Currency} {amount:N2} recorded as received on {receivedOn:dd MMM yyyy}; waiting for a second person.", userId, userName, nowUtc));
    }

    /// <summary>A different person confirms (or rejects) the recorded receipt. Confirmed, it is held on the subsidy ledger; the loan is
    /// untouched (NAP-008).</summary>
    public Result<ProgrammeSubsidyEntry> ConfirmReceipt(bool confirm, string? reason, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status != ProgrammeSubsidyStatus.ReceiptPending || PendingReceiptAmount is not { } amount)
            return Result.Failure<ProgrammeSubsidyEntry>("There is no receipt waiting for confirmation.");
        if (userId == Guid.Empty) return Result.Failure<ProgrammeSubsidyEntry>("Sign in again.");
        if (userId == PendingReceiptRecordedByUserId)
            return Result.Failure<ProgrammeSubsidyEntry>("You recorded this receipt, so a second person must confirm it.");
        if (!confirm && string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ProgrammeSubsidyEntry>("Give the reason for rejecting the receipt.");
        var reference = PendingReceiptReference;
        ProgrammeSubsidyEntry e;
        if (confirm)
        {
            ReceivedAmount += amount;
            e = Entry(ProgrammeSubsidyEntryType.ReceiptConfirmed, reference,
                $"{Currency} {amount:N2} confirmed received; held on the subsidy ledger, apart from the loan.", userId, userName, nowUtc, received: amount,
                receiptKey: $"{ProgrammeCode}:{reference}");
        }
        else
            e = Entry(ProgrammeSubsidyEntryType.ReceiptRejected, reference, reason!.Trim(), userId, userName, nowUtc);
        PendingReceiptAmount = null;
        PendingReceiptReference = null;
        PendingReceiptDate = null;
        PendingReceiptRecordedByUserId = null;
        Status = ReceivedAmount > 0 ? ProgrammeSubsidyStatus.Received : ProgrammeSubsidyStatus.Claimed;
        return Result.Success(e);
    }

    /// <summary>
    /// Asks for part of the confirmed receipts to be applied to the ESP loan's principal (ADP-013): only under the policy's approved rule,
    /// for no more than is held separately, with one treatment in flight at a time. The approval request is the engine's; the posting the
    /// orchestrator's.
    /// </summary>
    public Result<ProgrammeSubsidyEntry> RequestTreatment(ProgrammeSubsidyTreatment rule, decimal amount, Guid facilityId, Guid approvalRequestId,
        string approvalReference, Guid userId, string userName, DateTime nowUtc)
    {
        if (rule != ProgrammeSubsidyTreatment.ApplyConfirmedReceiptToPrincipal)
            return Result.Failure<ProgrammeSubsidyEntry>(
                "The product policy's subsidy rule holds subsidy apart from the loan. No principal is reduced without an approved accounting and financing rule.");
        if (TreatmentPendingAmount > 0)
            return Result.Failure<ProgrammeSubsidyEntry>($"Treatment {TreatmentApprovalReference} is still in progress.");
        if (amount <= 0 || amount > HeldSeparately)
            return Result.Failure<ProgrammeSubsidyEntry>($"Only confirmed receipts not yet applied can be applied: at most {Currency} {HeldSeparately:N2}.");
        if (userId == Guid.Empty) return Result.Failure<ProgrammeSubsidyEntry>("Sign in again.");
        TreatmentPendingAmount = amount;
        TreatmentApprovalRequestId = approvalRequestId;
        TreatmentApprovalReference = approvalReference;
        TreatmentInstructionId = null;
        TreatmentFacilityId = facilityId;
        return Result.Success(Entry(ProgrammeSubsidyEntryType.TreatmentRequested, approvalReference,
            $"{Currency} {amount:N2} asked to be applied to the loan principal; nothing changes until the approval and core banking confirm it.",
            userId, userName, nowUtc, pending: amount));
    }

    public void AttachTreatmentInstruction(Guid instructionId, DateTime nowUtc)
    {
        TreatmentInstructionId = instructionId;
        UpdatedAt = nowUtc;
        Version++;
    }

    /// <summary>Core banking confirmed the treatment posting: the applied amount moves from pending to applied.</summary>
    public Result<ProgrammeSubsidyEntry> TreatmentApplied(string postingReference, DateTime nowUtc)
    {
        if (TreatmentPendingAmount <= 0)
            return Result.Failure<ProgrammeSubsidyEntry>("No treatment is in progress.");
        var amount = TreatmentPendingAmount;
        AppliedToPrincipal += amount;
        TreatmentPendingAmount = 0;
        return Result.Success(Entry(ProgrammeSubsidyEntryType.TreatmentApplied, postingReference,
            $"{Currency} {amount:N2} applied to the loan principal by posting {postingReference}, confirmed by core banking.", null, "Posting orchestrator",
            nowUtc, applied: amount, pending: -amount));
    }

    /// <summary>
    /// An earlier treatment posting that was recorded as rejected or not posted turned out to be in core banking after all (a late
    /// read-back, or its controlled retry landed): the read-back wins, so its amount is applied now. Only ever from what is held
    /// separately, so the same money is never applied twice; one ledger row per posting (the caller checks the reference is new).
    /// </summary>
    public Result<ProgrammeSubsidyEntry> LateTreatmentApplied(string postingReference, decimal amount, DateTime nowUtc)
    {
        if (amount <= 0 || amount > HeldSeparately)
            return Result.Failure<ProgrammeSubsidyEntry>(
                $"Posting {postingReference} for {Currency} {amount:N2} was confirmed late, but only {Currency} {HeldSeparately:N2} is held apart from the loan.");
        AppliedToPrincipal += amount;
        return Result.Success(Entry(ProgrammeSubsidyEntryType.TreatmentApplied, postingReference,
            $"{Currency} {amount:N2} applied to the loan principal by posting {postingReference}, found confirmed in core banking after it was recorded as not posted.",
            null, "Posting orchestrator", nowUtc, applied: amount));
    }

    /// <summary>The source id every treatment posting of a subsidy starts with: <c>SUBSIDY:{id:N}:</c> then the ledger row number.</summary>
    public static string TreatmentSourcePrefix(Guid subsidyId) => $"SUBSIDY:{subsidyId:N}:";

    /// <summary>The subsidy a treatment posting's (or approval's) source id names, or null if it names none.</summary>
    public static Guid? SubsidyIdOfTreatmentSource(string? source)
    {
        if (source is null || !source.StartsWith("SUBSIDY:", StringComparison.Ordinal)) return null;
        var parts = source.Split(':');
        return parts.Length >= 2 && Guid.TryParseExact(parts[1], "N", out var id) ? id : null;
    }

    /// <summary>The treatment was refused, rejected or never posted: the amount is held separately again.</summary>
    public Result<ProgrammeSubsidyEntry> TreatmentFailed(string reason, DateTime nowUtc)
    {
        if (TreatmentPendingAmount <= 0)
            return Result.Failure<ProgrammeSubsidyEntry>("No treatment is in progress.");
        var amount = TreatmentPendingAmount;
        TreatmentPendingAmount = 0;
        var e = Entry(ProgrammeSubsidyEntryType.TreatmentFailed, TreatmentApprovalReference, reason, null, "Programme adapter", nowUtc, pending: -amount);
        TreatmentApprovalRequestId = null;
        TreatmentInstructionId = null;
        return Result.Success(e);
    }

    /// <summary>
    /// The subsidy's own reconciliation (NAP-SUBSIDY): the ledger rows add up to the header, and each step never exceeds the one before it
    /// (claimed within the entitlement, received within the claim, applied within what was received). Empty when it holds.
    /// </summary>
    public IReadOnlyList<string> Reconcile(IReadOnlyList<ProgrammeSubsidyEntry> entries)
    {
        var problems = new List<string>();
        var mine = entries.Where(e => e.SubsidyId == Id).OrderBy(e => e.Sequence).ToList();
        if (mine.Count != EntryCount || mine.Select((e, i) => e.Sequence == i + 1).Any(ok => !ok))
            problems.Add($"The subsidy ledger has {mine.Count} rows; the subsidy says {EntryCount}.");
        var entitled = mine.Sum(e => e.EntitlementDelta);
        var claimed = mine.Sum(e => e.ClaimedDelta);
        var received = mine.Sum(e => e.ReceivedDelta);
        var applied = mine.Sum(e => e.AppliedDelta);
        var pending = mine.Sum(e => e.PendingDelta);
        var expectedEntitlement = Status == ProgrammeSubsidyStatus.Rejected ? 0 : EntitlementAmount;
        if (entitled != expectedEntitlement) problems.Add($"Entitlement rows add up to {entitled:N2}, not {expectedEntitlement:N2}.");
        if (claimed != ClaimedAmount) problems.Add($"Claim rows add up to {claimed:N2}, not {ClaimedAmount:N2}.");
        if (received != ReceivedAmount) problems.Add($"Receipt rows add up to {received:N2}, not {ReceivedAmount:N2}.");
        if (applied != AppliedToPrincipal) problems.Add($"Treatment rows add up to {applied:N2}, not {AppliedToPrincipal:N2}.");
        if (pending != TreatmentPendingAmount) problems.Add($"Pending treatment rows add up to {pending:N2}, not {TreatmentPendingAmount:N2}.");
        if (ClaimedAmount > EntitlementAmount) problems.Add("More was claimed than the entitlement.");
        if (ReceivedAmount > ClaimedAmount) problems.Add("More was received than was claimed.");
        if (AppliedToPrincipal + TreatmentPendingAmount > ReceivedAmount) problems.Add("More was applied to the loan than was confirmed received.");
        if (ReceivedAmount > 0 && !KpiVerified) problems.Add("Money is recorded as received for a subsidy whose KPI completion is not verified.");
        return problems;
    }
}

/// <summary>
/// One row of a subsidy's own ledger (NAP-SUBSIDY): which step, by whom, when, and how each bucket (entitlement, claimed, received, applied,
/// pending treatment) moved. Added through its own set, never edited or deleted; unique per subsidy and sequence, and a confirmed REA receipt's
/// bank reference is unique across the programme, so one payment is never counted twice.
/// </summary>
public class ProgrammeSubsidyEntry : Entity
{
    public Guid SubsidyId { get; private set; }
    public int Sequence { get; private set; }
    public ProgrammeSubsidyEntryType EntryType { get; private set; }
    public decimal EntitlementDelta { get; private set; }
    public decimal ClaimedDelta { get; private set; }
    public decimal ReceivedDelta { get; private set; }
    public decimal AppliedDelta { get; private set; }
    public decimal PendingDelta { get; private set; }
    public string? Reference { get; private set; }
    public string? Note { get; private set; }
    /// <summary>Set on a confirmed receipt only: programme and bank reference. Unique.</summary>
    public string? ReceiptKey { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public DateTime OccurredAt { get; private set; }

    private ProgrammeSubsidyEntry() { }

    internal ProgrammeSubsidyEntry(Guid subsidyId, int sequence, ProgrammeSubsidyEntryType type, decimal entitlement, decimal claimed, decimal received,
        decimal applied, decimal pending, string? reference, string? note, string? receiptKey, Guid? actorUserId, string actor, DateTime at)
    {
        SubsidyId = subsidyId;
        Sequence = sequence;
        EntryType = type;
        EntitlementDelta = entitlement;
        ClaimedDelta = claimed;
        ReceivedDelta = received;
        AppliedDelta = applied;
        PendingDelta = pending;
        Reference = reference is null ? null : Cut(reference, 100);
        Note = note is null ? null : Cut(note, 1000);
        ReceiptKey = receiptKey is null ? null : Cut(receiptKey, 160);
        ActorUserId = actorUserId;
        Actor = Cut(string.IsNullOrWhiteSpace(actor) ? "System" : actor, 200);
        OccurredAt = at;
        CreatedAt = at;
        CreatedBy = Actor;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
