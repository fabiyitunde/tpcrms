using System.Text.Json;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Commodity;

/// <summary>
/// What a registry or a verifying officer found on one receipt (CRMS-LR-008 §3, WR-001 to WR-007). The facts,
/// never a verdict: <see cref="WarehouseReceiptVerification"/> decides what they mean.
/// </summary>
public sealed record ReceiptFacts(
    ReceiptRegistryStatus RegistryStatus,
    ReceiptOwnershipStatus Ownership,
    ReceiptEncumbranceStatus Encumbrance,
    string Commodity,
    string Grade,
    string? WarehouseCode,
    decimal AcceptedTonnes,
    DateOnly? IssueDate,
    DateOnly? ExpiryDate,
    decimal? DeliveredTonnes = null,
    string? ExternalReference = null);

/// <summary>The controlled exceptions a receipt can raise (CRMS-LR-008 §15).</summary>
public enum ReceiptFindingType
{
    UnknownReceipt,
    DuplicateReceipt,
    WrongOwner,
    WrongCommodity,
    WrongWarehouse,
    WrongGrade,
    QuantityMismatch,
    ReceiptPledged,
    ReceiptCancelled,
    ReceiptExpired,
    ReceiptDisputed,
    ExchangeUnavailable,
    InvalidProviderResponse,
    SettlementQuantityConflict,
}

public sealed record ReceiptFinding(ReceiptFindingType Type, string Message);

/// <summary>What a set of facts means for the receipt, and why.</summary>
public sealed record ReceiptEvaluation(ReceiptVerificationStatus Status, IReadOnlyList<ReceiptFinding> Findings, string? VerifiedGrade);

/// <summary>
/// The CRMS's verification record of one electronic warehouse receipt (CRMS-LR-008). One per receipt within
/// its issuing registry: the database holds (exchange, receipt number) unique, so the same receipt can never
/// be registered twice and its quantity never counted twice (EWR-006).
/// <para>
/// Quantities are kept apart (ACC-REC): what the FAC declared, what the exchange or warehouse accepted, what
/// was rejected, and what is valued. Only the accepted quantity can be valued (EWR-007), the valued total can
/// never pass it (EWR-018): <see cref="ClaimForValuation"/> refuses, and <see cref="Revision"/> is the row's
/// concurrency token, so two valuations read from the same version cannot both save (EWR-019). The tonnes each
/// route takes stay in the LR-007 exclusivity register; this only stops the same tonnes being valued twice.
/// </para>
/// <para>
/// A receipt is verified either by an authoritative exchange answer, or by a manual verification recorded by
/// one IC maker and confirmed by a different IC checker. A manual verification never overrides an exchange's
/// rejection. Nothing here changes a loan (VAL-010). Every step adds a <see cref="WarehouseReceiptVerificationEvent"/>
/// that is never changed, so the receipt's whole life can be read back (EWR-024, EWR-025).
/// </para>
/// </summary>
public class WarehouseReceiptVerification : AggregateRoot
{
    public string ReceiptKey { get; private set; } = string.Empty;
    public string ExchangeCode { get; private set; } = string.Empty;
    public string ReceiptNumber { get; private set; } = string.Empty;
    /// <summary>The programme's canonical switch code.</summary>
    public string Programme { get; private set; } = string.Empty;
    public string? GmpBatchReference { get; private set; }
    /// <summary>The FAC (or other party) the grain belongs to: the portal's FAC id, compared with a facility's borrower.</summary>
    public string OwnerPartyId { get; private set; } = string.Empty;
    public string OwnerName { get; private set; } = string.Empty;
    public string Commodity { get; private set; } = string.Empty;
    public string DeclaredGrade { get; private set; } = string.Empty;
    /// <summary>The grade the receipt was verified at; valuation uses this one.</summary>
    public string? Grade { get; private set; }
    /// <summary>The warehouse the batch was sent to, when the portal named one.</summary>
    public string? ExpectedWarehouseCode { get; private set; }
    public string? WarehouseCode { get; private set; }

    public decimal DeclaredTonnes { get; private set; }
    public decimal? DeliveredTonnes { get; private set; }
    /// <summary>The authoritative accepted quantity (WR-004). Null until verified.</summary>
    public decimal? AcceptedTonnes { get; private set; }
    /// <summary>Declared less accepted: traceable, never valued (§5).</summary>
    public decimal? RejectedTonnes { get; private set; }
    /// <summary>Tonnes held by valuations that are pending, approved or settled. Never more than <see cref="AcceptedTonnes"/>.</summary>
    public decimal ValuedTonnes { get; private set; }

    public DateOnly? IssueDate { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }
    public ReceiptRegistryStatus RegistryStatus { get; private set; }
    public ReceiptOwnershipStatus OwnershipStatus { get; private set; }
    public ReceiptEncumbranceStatus EncumbranceStatus { get; private set; }
    public ReceiptVerificationStatus Status { get; private set; }
    public ReceiptVerificationSource Source { get; private set; }
    public string? HoldReason { get; private set; }

    public DateTime? VerifiedAt { get; private set; }
    public string? VerificationReference { get; private set; }
    public string? ExternalReference { get; private set; }
    /// <summary>SHA-256 (hex) of the evidence the verification rests on: the officer's document or the exchange's answer.</summary>
    public string? EvidenceSha256 { get; private set; }
    public string? EvidenceReference { get; private set; }
    /// <summary>Up by one each time the evidence changes.</summary>
    public int EvidenceVersion { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;

    // The two-person step waiting for a second officer.
    public ReceiptPendingAction PendingAction { get; private set; }
    public Guid? PendingByUserId { get; private set; }
    public string? PendingByName { get; private set; }
    public DateTime? PendingAt { get; private set; }
    public string? PendingFactsJson { get; private set; }
    public string? PendingEvidenceSha256 { get; private set; }
    public string? PendingEvidenceReference { get; private set; }
    public string? PendingReason { get; private set; }
    /// <summary>The status to return to when the pending step is turned down.</summary>
    public ReceiptVerificationStatus? StatusBeforePending { get; private set; }

    /// <summary>The highest exchange notice sequence applied, so an older notice never overwrites newer state (EWR-012).</summary>
    public long? LastNoticeSequence { get; private set; }

    public Guid RegisteredByUserId { get; private set; }
    public string RegisteredByName { get; private set; } = string.Empty;
    public DateTime RegisteredAt { get; private set; }

    // The valuation fixed when the receipt was verified: the accepted tonnes at the approved price in force that day,
    // per route, stored then and never worked out again (a later price change does not move it). Null when no price
    // was in force for the route. Valuing an allocation later uses the price in force then, recorded on its own row.
    public Guid? OffsetPriceVersionId { get; private set; }
    public decimal? OffsetPricePerTonne { get; private set; }
    public decimal? OffsetValueAtVerification { get; private set; }
    public Guid? SalePriceVersionId { get; private set; }
    public decimal? SalePricePerTonne { get; private set; }
    public decimal? SaleValueAtVerification { get; private set; }
    public DateTime? ValuationFixedAt { get; private set; }
    /// <summary>SHA-256 of the verified facts (<see cref="ComputeFingerprint"/>), set each time the receipt is verified.</summary>
    public string? VerificationFingerprint { get; private set; }

    /// <summary>Concurrency token, up by one on every change.</summary>
    public int Revision { get; private set; }

    private readonly List<WarehouseReceiptVerificationEvent> _history = [];
    public IReadOnlyCollection<WarehouseReceiptVerificationEvent> History => _history.AsReadOnly();

    public decimal AvailableTonnes => Math.Max(0, (AcceptedTonnes ?? 0) - ValuedTonnes);

    private WarehouseReceiptVerification() { }

    public static Result<WarehouseReceiptVerification> Register(string exchangeCode, string receiptNumber, string programme, string? gmpBatchReference,
        string ownerPartyId, string ownerName, string commodity, string declaredGrade, decimal declaredTonnes, string? expectedWarehouseCode,
        string correlationId, Guid userId, string userName, IEnumerable<string> roles, DateTime at)
    {
        if (userId == Guid.Empty)
            return Result.Failure<WarehouseReceiptVerification>("Sign in again to register a receipt.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationMakers))
            return Result.Failure<WarehouseReceiptVerification>("Only an IC maker can register a warehouse receipt for verification.");
        if (string.IsNullOrWhiteSpace(exchangeCode) || string.IsNullOrWhiteSpace(receiptNumber))
            return Result.Failure<WarehouseReceiptVerification>("The exchange and the receipt number are required.");
        if (string.IsNullOrWhiteSpace(ownerPartyId))
            return Result.Failure<WarehouseReceiptVerification>("Name the FAC the grain belongs to.");
        if (string.IsNullOrWhiteSpace(commodity) || string.IsNullOrWhiteSpace(declaredGrade))
            return Result.Failure<WarehouseReceiptVerification>("The commodity and grade are required.");
        if (!CommodityMath.IsTonnes(declaredTonnes))
            return Result.Failure<WarehouseReceiptVerification>("The declared quantity must be more than zero tonnes, to the kilogram.");
        if (string.IsNullOrWhiteSpace(programme))
            return Result.Failure<WarehouseReceiptVerification>("The programme is required.");

        var r = new WarehouseReceiptVerification
        {
            ExchangeCode = CommodityMath.Normalise(exchangeCode),
            ReceiptNumber = receiptNumber.Trim().ToUpperInvariant(),
            ReceiptKey = CommodityMath.ReceiptKey(exchangeCode, receiptNumber),
            Programme = CommodityMath.Normalise(programme),
            GmpBatchReference = string.IsNullOrWhiteSpace(gmpBatchReference) ? null : gmpBatchReference.Trim(),
            OwnerPartyId = ownerPartyId.Trim(),
            OwnerName = ownerName.Trim(),
            Commodity = CommodityMath.Normalise(commodity),
            DeclaredGrade = CommodityMath.Normalise(declaredGrade),
            DeclaredTonnes = declaredTonnes,
            ExpectedWarehouseCode = string.IsNullOrWhiteSpace(expectedWarehouseCode) ? null : CommodityMath.Normalise(expectedWarehouseCode),
            Status = ReceiptVerificationStatus.PendingVerification,
            Source = ReceiptVerificationSource.None,
            RegistryStatus = ReceiptRegistryStatus.Unknown,
            OwnershipStatus = ReceiptOwnershipStatus.Unknown,
            EncumbranceStatus = ReceiptEncumbranceStatus.Unknown,
            CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? $"ewr_{Guid.NewGuid():N}" : correlationId.Trim(),
            RegisteredByUserId = userId,
            RegisteredByName = userName,
            RegisteredAt = at,
            Revision = 1,
        };
        r.SetAuditInfo(userName, isNew: true);
        r.Record(ReceiptHistoryAction.Registered, null, userId, userName,
            $"Registered {r.DeclaredTonnes:0.###} MT {r.Commodity} grade {r.DeclaredGrade} declared by {r.OwnerName}.", at);
        return Result.Success(r);
    }

    /// <summary>
    /// Whether the same registration was sent again: same owner, commodity, quantity and batch. A repeat is
    /// answered with this record; anything else under the same receipt number is a duplicate (EWR-006).
    /// </summary>
    public bool IsSameRegistration(string ownerPartyId, string commodity, decimal declaredTonnes, string? gmpBatchReference) =>
        string.Equals(OwnerPartyId, ownerPartyId.Trim(), StringComparison.Ordinal)
        && Commodity == CommodityMath.Normalise(commodity)
        && DeclaredTonnes == declaredTonnes
        && string.Equals(GmpBatchReference ?? string.Empty, (gmpBatchReference ?? string.Empty).Trim(), StringComparison.Ordinal);

    public void RecordDuplicateRefused(string detail, Guid? userId, string actor, DateTime at)
    {
        Record(ReceiptHistoryAction.DuplicateRefused, null, userId, actor, detail, at);
        Revision++;
    }

    /// <summary>Verified, and verified within <paramref name="freshnessHours"/> of <paramref name="now"/> (WR-009, EWR-013).</summary>
    public bool IsFresh(DateTime now, int freshnessHours) =>
        Status == ReceiptVerificationStatus.Verified && VerifiedAt is { } at && at >= now.AddHours(-freshnessHours);

    /// <summary>True when the last answer was the exchange's own refusal, which no manual verification may override.</summary>
    public bool ExchangeRefused => Source == ReceiptVerificationSource.Exchange
                                   && Status is ReceiptVerificationStatus.Rejected or ReceiptVerificationStatus.Ineligible;

    // ── Exchange answers ───────────────────────────────────────────────────────────────────────

    /// <summary>The exchange could not be reached or did not answer in time: the receipt stays unverified (WR-010, EWR-010).</summary>
    public void RecordExchangeUnavailable(string detail, DateTime at)
    {
        if (Status is ReceiptVerificationStatus.PendingVerification or ReceiptVerificationStatus.Reversed)
            SetStatus(ReceiptVerificationStatus.PendingVerification, null);
        Record(ReceiptHistoryAction.ExchangeUnavailable, null, null, "Exchange", detail, at);
        Revision++;
    }

    /// <summary>The exchange answered but its answer could not be relied on (§13): treated as no answer.</summary>
    public void RecordExchangeInvalidResponse(string detail, string? answerSha256, DateTime at)
    {
        if (Status is ReceiptVerificationStatus.PendingVerification or ReceiptVerificationStatus.Reversed)
            SetStatus(ReceiptVerificationStatus.PendingVerification, null);
        Record(ReceiptHistoryAction.ExchangeInvalidResponse, null, null, "Exchange", detail, at, answerSha256);
        Revision++;
    }

    /// <summary>The exchange does not know the receipt (EWR-002).</summary>
    public ReceiptEvaluation RecordExchangeNotFound(string? answerSha256, string? reference, DateTime at)
    {
        var finding = new ReceiptFinding(ReceiptFindingType.UnknownReceipt, $"{ExchangeCode} holds no receipt {ReceiptNumber}.");
        var eval = new ReceiptEvaluation(ReceiptVerificationStatus.Rejected, [finding], null);
        Source = ReceiptVerificationSource.Exchange;
        RegistryStatus = ReceiptRegistryStatus.Unknown;
        EvidenceSha256 = answerSha256;
        EvidenceReference = reference;
        EvidenceVersion++;
        VerifiedAt = null;
        SetStatus(ReceiptVerificationStatus.Rejected, finding.Message);
        Record(ReceiptHistoryAction.ExchangeChecked, null, null, "Exchange", finding.Message, at, answerSha256);
        Revision++;
        return eval;
    }

    /// <summary>The exchange's authoritative facts, judged the same way a manual verification is.</summary>
    public ReceiptEvaluation ApplyExchangeFacts(ReceiptFacts facts, string answerSha256, string? reference, bool verifiedGradePriced, DateTime at)
    {
        var eval = Evaluate(facts, DateOnly.FromDateTime(at), verifiedGradePriced);
        ApplyFacts(facts, eval, ReceiptVerificationSource.Exchange, answerSha256, reference, at);
        Record(ReceiptHistoryAction.ExchangeChecked, null, null, "Exchange", Describe(eval), at, answerSha256);
        Revision++;
        return eval;
    }

    // ── Manual verification: one records, a second confirms ───────────────────────────────────

    public Result RecordManualVerification(ReceiptFacts facts, string evidenceSha256, string? evidenceReference, Guid userId, string userName,
        IEnumerable<string> roles, DateTime at)
    {
        if (userId == Guid.Empty)
            return Result.Failure("Sign in again to record a verification.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationMakers))
            return Result.Failure("Only an IC maker can record a manual verification.");
        if (PendingAction != ReceiptPendingAction.None)
            return Result.Failure("A step is already waiting for a second officer on this receipt. Have it decided first.");
        if (ExchangeRefused)
            return Result.Failure($"{ExchangeCode} itself refused this receipt ({HoldReason}). A manual verification cannot override the exchange.");
        // A manual refusal may be looked at again with new evidence (a second verification is a new pair of officers).
        if (!IsSha256(evidenceSha256))
            return Result.Failure("Attach the evidence; its SHA-256 fingerprint is kept with the verification.");
        if (!CommodityMath.IsTonnes(facts.AcceptedTonnes))
            return Result.Failure("The accepted quantity must be more than zero tonnes, to the kilogram.");
        if (facts.DeliveredTonnes is { } d && !CommodityMath.IsTonnes(d))
            return Result.Failure("The delivered quantity must be more than zero tonnes, to the kilogram.");
        if (string.IsNullOrWhiteSpace(facts.Commodity) || string.IsNullOrWhiteSpace(facts.Grade))
            return Result.Failure("Record the commodity and grade the receipt shows.");

        StatusBeforePending = Status;
        PendingAction = ReceiptPendingAction.ManualVerification;
        PendingByUserId = userId;
        PendingByName = userName;
        PendingAt = at;
        PendingFactsJson = JsonSerializer.Serialize(facts);
        PendingEvidenceSha256 = evidenceSha256.ToLowerInvariant();
        PendingEvidenceReference = evidenceReference;
        PendingReason = null;
        Status = ReceiptVerificationStatus.AwaitingConfirmation;
        Record(ReceiptHistoryAction.ManualRecorded, StatusBeforePending, userId, userName,
            $"Recorded {facts.AcceptedTonnes:0.###} MT accepted, {facts.RegistryStatus}, owner {facts.Ownership}, {facts.Encumbrance}, grade {facts.Grade}.",
            at, PendingEvidenceSha256);
        Revision++;
        return Result.Success();
    }

    public ReceiptFacts? PendingFacts => PendingFactsJson is null ? null : JsonSerializer.Deserialize<ReceiptFacts>(PendingFactsJson);

    /// <summary>The second officer confirms what the first recorded, and the facts are judged (EWR-001 to EWR-009).</summary>
    public Result<ReceiptEvaluation> ConfirmManualVerification(Guid userId, string userName, IEnumerable<string> roles, bool verifiedGradePriced,
        DateTime at, int? expectedRevision = null)
    {
        var refused = CheckSecondOfficer(ReceiptPendingAction.ManualVerification, userId, roles, expectedRevision, "confirm");
        if (refused is not null) return Result.Failure<ReceiptEvaluation>(refused);

        var facts = PendingFacts!;
        var evidence = PendingEvidenceSha256!;
        var reference = PendingEvidenceReference;
        ClearPending();
        var eval = Evaluate(facts, DateOnly.FromDateTime(at), verifiedGradePriced);
        ApplyFacts(facts, eval, ReceiptVerificationSource.Manual, evidence, reference, at);
        VerificationReference = $"MANUAL:{userId:N}:{at:yyyyMMddHHmmss}";
        Record(ReceiptHistoryAction.ManualConfirmed, ReceiptVerificationStatus.AwaitingConfirmation, userId, userName, Describe(eval), at, evidence);
        Revision++;
        return Result.Success(eval);
    }

    public Result RejectManualVerification(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime at,
        int? expectedRevision = null)
    {
        var refused = CheckSecondOfficer(ReceiptPendingAction.ManualVerification, userId, roles, expectedRevision, "reject");
        if (refused is not null) return Result.Failure(refused);
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason for turning the verification down.");
        var back = StatusBeforePending ?? ReceiptVerificationStatus.PendingVerification;
        ClearPending();
        Status = back;
        Record(ReceiptHistoryAction.ManualRejected, ReceiptVerificationStatus.AwaitingConfirmation, userId, userName, reason.Trim(), at);
        Revision++;
        return Result.Success();
    }

    // ── Reversal: one asks, a second confirms; the history stays (EWR-024) ─────────────────────

    public Result RequestReversal(Guid userId, string userName, IEnumerable<string> roles, string reason, bool hasLivePledge, DateTime at)
    {
        if (userId == Guid.Empty) return Result.Failure("Sign in again to reverse a verification.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationMakers))
            return Result.Failure("Only an IC maker can ask for a verification to be reversed.");
        if (PendingAction != ReceiptPendingAction.None)
            return Result.Failure("A step is already waiting for a second officer on this receipt.");
        if (Status is not (ReceiptVerificationStatus.Verified or ReceiptVerificationStatus.Held))
            return Result.Failure("Only a verified or held receipt can have its verification reversed.");
        if (ValuedTonnes > 0)
            return Result.Failure($"{ValuedTonnes:0.###} MT of this receipt is valued for settlement. Release those valuations first; a settled one is never undone.");
        if (hasLivePledge)
            return Result.Failure("The receipt is pledged as security. Release the pledge first.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason for the reversal.");

        StatusBeforePending = Status;
        PendingAction = ReceiptPendingAction.Reversal;
        PendingByUserId = userId;
        PendingByName = userName;
        PendingAt = at;
        PendingReason = reason.Trim();
        Record(ReceiptHistoryAction.ReversalRequested, Status, userId, userName, PendingReason, at);
        Revision++;
        return Result.Success();
    }

    public Result DecideReversal(bool confirm, Guid userId, string userName, IEnumerable<string> roles, string? note, DateTime at,
        int? expectedRevision = null)
    {
        var refused = CheckSecondOfficer(ReceiptPendingAction.Reversal, userId, roles, expectedRevision, confirm ? "confirm" : "reject");
        if (refused is not null) return Result.Failure(refused);
        var reason = PendingReason;
        var before = StatusBeforePending ?? Status;
        ClearPending();
        if (!confirm)
        {
            if (string.IsNullOrWhiteSpace(note)) return Result.Failure("Give the reason for turning the reversal down.");
            Record(ReceiptHistoryAction.ReversalRejected, before, userId, userName, note.Trim(), at);
            Revision++;
            return Result.Success();
        }
        if (ValuedTonnes > 0)
            return Result.Failure("Part of the receipt was valued after the reversal was asked for. Release it first.");
        SetStatus(ReceiptVerificationStatus.Reversed, reason);
        VerifiedAt = null;
        Record(ReceiptHistoryAction.ReversalConfirmed, before, userId, userName,
            string.IsNullOrWhiteSpace(note) ? reason : $"{reason} | Confirmed: {note.Trim()}", at);
        Revision++;
        return Result.Success();
    }

    // ── Status notices relayed from the exchange (EWR-011, EWR-012) ────────────────────────────

    /// <summary>
    /// Applies a newer notice: a cancellation or expiry makes the receipt ineligible, an encumbrance or dispute
    /// holds it, and a notice that clears it never approves it: a receipt held by a notice must be verified
    /// again. An allocation already settled is never changed; one still open is flagged as a conflict.
    /// </summary>
    public (ReceiptNoticeOutcome Outcome, IReadOnlyList<ReceiptFinding> Findings) ApplyNotice(long sequence, ReceiptRegistryStatus? registryStatus,
        ReceiptEncumbranceStatus? encumbrance, string source, string eventId, DateTime at)
    {
        if (LastNoticeSequence is { } last && sequence <= last)
        {
            Record(ReceiptHistoryAction.StatusNoticeOutOfOrder, Status, null, source,
                $"Notice {eventId} (sequence {sequence}) is older than the last applied ({last}); kept, not applied.", at);
            Revision++;
            return (ReceiptNoticeOutcome.OutOfOrder, []);
        }
        LastNoticeSequence = sequence;
        var before = Status;
        var findings = new List<ReceiptFinding>();
        if (registryStatus is { } rs) RegistryStatus = rs;
        if (encumbrance is { } enc) EncumbranceStatus = enc;

        if (RegistryStatus is ReceiptRegistryStatus.Cancelled or ReceiptRegistryStatus.Expired)
        {
            var type = RegistryStatus == ReceiptRegistryStatus.Cancelled ? ReceiptFindingType.ReceiptCancelled : ReceiptFindingType.ReceiptExpired;
            findings.Add(new(type, $"{ExchangeCode} reports the receipt {RegistryStatus.ToString().ToLowerInvariant()}."));
            SetStatus(ReceiptVerificationStatus.Ineligible, findings[^1].Message);
            Source = ReceiptVerificationSource.Exchange;
        }
        else if (RegistryStatus is ReceiptRegistryStatus.Suspended or ReceiptRegistryStatus.Disputed
                 || EncumbranceStatus is ReceiptEncumbranceStatus.Pledged or ReceiptEncumbranceStatus.Locked or ReceiptEncumbranceStatus.Disputed)
        {
            var type = EncumbranceStatus is ReceiptEncumbranceStatus.Pledged or ReceiptEncumbranceStatus.Locked
                ? ReceiptFindingType.ReceiptPledged : ReceiptFindingType.ReceiptDisputed;
            findings.Add(new(type, $"{ExchangeCode} reports the receipt {RegistryStatus}, {EncumbranceStatus}. Held pending authority."));
            if (Status is ReceiptVerificationStatus.Verified or ReceiptVerificationStatus.PendingVerification)
                SetStatus(ReceiptVerificationStatus.Held, findings[^1].Message);
        }
        else if (Status == ReceiptVerificationStatus.Held && RegistryStatus == ReceiptRegistryStatus.Active
                 && EncumbranceStatus == ReceiptEncumbranceStatus.Clear)
        {
            // Cleared at the exchange; it is still not approved until verified again.
            SetStatus(ReceiptVerificationStatus.PendingVerification, "The exchange cleared the hold; verify the receipt again before use.");
            VerifiedAt = null;
        }

        if (findings.Count > 0 && ValuedTonnes > 0)
            findings.Add(new(ReceiptFindingType.SettlementQuantityConflict,
                $"{ValuedTonnes:0.###} MT is valued for settlement from a receipt the exchange now reports {RegistryStatus}, {EncumbranceStatus}."));

        Record(ReceiptHistoryAction.StatusNoticeApplied, before, null, source,
            $"Notice {eventId} (sequence {sequence}): {RegistryStatus}, {EncumbranceStatus}; now {Status}.", at);
        Revision++;
        return (ReceiptNoticeOutcome.Applied, findings);
    }

    // ── Quantity (QCONS) ───────────────────────────────────────────────────────────────────────

    /// <summary>Claims tonnes for a valuation. Refused when the receipt is not freshly verified or the tonnes are not there.</summary>
    public Result ClaimForValuation(decimal tonnes, Guid valuationId, CommodityRoute route, Guid? userId, string actor, DateTime at, int freshnessHours)
    {
        if (!CommodityMath.IsTonnes(tonnes))
            return Result.Failure("The quantity must be more than zero tonnes, to the kilogram.");
        if (Status != ReceiptVerificationStatus.Verified)
            return Result.Failure($"The receipt is {Status}, not verified, so none of it can be valued.");
        if (!IsFresh(at, freshnessHours))
            return Result.Failure($"The receipt was verified on {VerifiedAt:dd MMM yyyy HH:mm} UTC, more than {freshnessHours} hours ago. Verify it again before valuing it.");
        if (tonnes > AvailableTonnes)
            return Result.Failure($"Only {AvailableTonnes:0.###} MT of the {AcceptedTonnes:0.###} MT accepted is not yet valued; {tonnes:0.###} MT cannot be valued.");
        ValuedTonnes += tonnes;
        Record(ReceiptHistoryAction.QuantityReserved, Status, userId, actor, $"{tonnes:0.###} MT claimed for {route} valuation {valuationId}.", at);
        Revision++;
        return Result.Success();
    }

    public void ReleaseValuation(decimal tonnes, Guid valuationId, Guid? userId, string actor, string why, DateTime at)
    {
        ValuedTonnes = Math.Max(0, ValuedTonnes - tonnes);
        Record(ReceiptHistoryAction.QuantityReleased, Status, userId, actor, $"{tonnes:0.###} MT of valuation {valuationId} released: {why}", at);
        Revision++;
    }

    public void NoteSettled(decimal tonnes, Guid valuationId, string reference, DateTime at)
    {
        Record(ReceiptHistoryAction.QuantitySettled, Status, null, "Settlement", $"{tonnes:0.###} MT of valuation {valuationId} settled ({reference}).", at);
        Revision++;
    }

    /// <summary>
    /// Fixes the receipt's valuation at the moment it is verified: the accepted tonnes at each route's approved price in
    /// force (null when none is). Called once per verification; the figures are kept as they were.
    /// </summary>
    public Result FixValuationAtVerification(CommodityPriceVersion? offsetPrice, CommodityPriceVersion? salePrice, DateTime at)
    {
        if (Status != ReceiptVerificationStatus.Verified || AcceptedTonnes is not { } qa || Grade is null)
            return Result.Failure("Only a verified receipt has its valuation fixed.");
        foreach (var p in new[] { offsetPrice, salePrice })
            if (p is not null && (p.Commodity != Commodity || p.Grade != Grade || p.Programme != Programme))
                return Result.Failure($"Price version {p.Version} is not for {Commodity} grade {Grade}.");
        OffsetPriceVersionId = offsetPrice?.Id;
        OffsetPricePerTonne = offsetPrice?.PricePerTonne;
        OffsetValueAtVerification = offsetPrice is null ? null : CommodityMath.Gross(qa, offsetPrice.PricePerTonne);
        SalePriceVersionId = salePrice?.Id;
        SalePricePerTonne = salePrice?.PricePerTonne;
        SaleValueAtVerification = salePrice is null ? null : CommodityMath.Gross(qa, salePrice.PricePerTonne);
        ValuationFixedAt = at;
        Record(ReceiptHistoryAction.ValuationFixed, Status, null, "Valuation",
            $"{qa:0.###} MT valued at verification: offset {(offsetPrice is null ? "no approved price" : $"v{offsetPrice.Version} {OffsetValueAtVerification:N2}")}, " +
            $"sale {(salePrice is null ? "no approved price" : $"v{salePrice.Version} {SaleValueAtVerification:N2}")}.", at);
        Revision++;
        return Result.Success();
    }

    /// <summary>
    /// SHA-256 (lower-case hex) of the verified facts: the receipt, owner, commodity, grade, warehouse, accepted tonnes,
    /// statuses, the evidence fingerprint and version and when it was verified. A re-verification, a reversal or a
    /// notice that changes any of them changes it, so a grain offset holding the old one is stopped before posting.
    /// </summary>
    public string ComputeFingerprint()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var parts = new object?[]
        {
            ReceiptKey, OwnerPartyId, Commodity, Grade, WarehouseCode, AcceptedTonnes?.ToString("0.000", inv),
            RegistryStatus, OwnershipStatus, EncumbranceStatus, Status, EvidenceSha256, EvidenceVersion, VerifiedAt?.ToString("O", inv),
        };
        var text = string.Join("|", parts.Select(p => Convert.ToString(p, inv)));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    public void NotePledge(bool recorded, Guid pledgeId, string detail, Guid? userId, string actor, DateTime at)
    {
        Record(recorded ? ReceiptHistoryAction.PledgeRecorded : ReceiptHistoryAction.PledgeCleared, Status, userId, actor, $"Pledge {pledgeId}: {detail}", at);
        Revision++;
    }

    // ── Judgement ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// What the facts mean (WR-001 to WR-007, EWR-001 to EWR-009). The most serious finding decides: rejected
    /// (unknown commodity, an unpriced grade) before ineligible (cancelled, expired) before held (owner,
    /// encumbrance, dispute, warehouse, quantity). Only a receipt with no finding is verified.
    /// </summary>
    public ReceiptEvaluation Evaluate(ReceiptFacts facts, DateOnly today, bool verifiedGradePriced)
    {
        var rejected = new List<ReceiptFinding>();
        var ineligible = new List<ReceiptFinding>();
        var held = new List<ReceiptFinding>();
        var grade = CommodityMath.Normalise(facts.Grade);

        if (CommodityMath.Normalise(facts.Commodity) != Commodity)
            rejected.Add(new(ReceiptFindingType.WrongCommodity, $"The receipt is for {CommodityMath.Normalise(facts.Commodity)}, not the {Commodity} declared."));
        if (grade != DeclaredGrade && !verifiedGradePriced)
            rejected.Add(new(ReceiptFindingType.WrongGrade, $"The receipt is grade {grade}, not the {DeclaredGrade} declared, and grade {grade} has no approved price."));

        if (facts.RegistryStatus == ReceiptRegistryStatus.Cancelled)
            ineligible.Add(new(ReceiptFindingType.ReceiptCancelled, "The receipt is cancelled."));
        if (facts.RegistryStatus == ReceiptRegistryStatus.Expired || facts.ExpiryDate is { } exp && exp < today)
            ineligible.Add(new(ReceiptFindingType.ReceiptExpired, $"The receipt expired{(facts.ExpiryDate is { } e ? $" on {e:dd MMM yyyy}" : "")}."));

        if (facts.RegistryStatus is ReceiptRegistryStatus.Suspended or ReceiptRegistryStatus.Disputed or ReceiptRegistryStatus.Unknown)
            held.Add(new(ReceiptFindingType.ReceiptDisputed, $"The registry status is {facts.RegistryStatus}, not active."));
        if (facts.Ownership != ReceiptOwnershipStatus.Confirmed)
            held.Add(new(ReceiptFindingType.WrongOwner, $"{OwnerName}'s entitlement to the receipt is {facts.Ownership.ToString().ToLowerInvariant()}, not confirmed."));
        if (facts.Encumbrance != ReceiptEncumbranceStatus.Clear)
            held.Add(new(ReceiptFindingType.ReceiptPledged, $"The receipt is {facts.Encumbrance.ToString().ToLowerInvariant()}: held until it is released or consent is given."));
        if (ExpectedWarehouseCode is { } wh && CommodityMath.Normalise(facts.WarehouseCode) != wh)
            held.Add(new(ReceiptFindingType.WrongWarehouse, $"The grain is at {CommodityMath.Normalise(facts.WarehouseCode)}, not {wh} where the batch was sent."));
        if (facts.AcceptedTonnes > DeclaredTonnes)
            held.Add(new(ReceiptFindingType.QuantityMismatch, $"{facts.AcceptedTonnes:0.###} MT accepted is more than the {DeclaredTonnes:0.###} MT declared."));
        if (facts.DeliveredTonnes is { } delivered && facts.AcceptedTonnes > delivered)
            held.Add(new(ReceiptFindingType.QuantityMismatch, $"{facts.AcceptedTonnes:0.###} MT accepted is more than the {delivered:0.###} MT delivered."));
        if (facts.AcceptedTonnes < ValuedTonnes)
            held.Add(new(ReceiptFindingType.SettlementQuantityConflict, $"{ValuedTonnes:0.###} MT is already valued, more than the {facts.AcceptedTonnes:0.###} MT now accepted."));

        var status = rejected.Count > 0 ? ReceiptVerificationStatus.Rejected
            : ineligible.Count > 0 ? ReceiptVerificationStatus.Ineligible
            : held.Count > 0 ? ReceiptVerificationStatus.Held
            : ReceiptVerificationStatus.Verified;
        return new ReceiptEvaluation(status, [.. rejected, .. ineligible, .. held], grade);
    }

    private void ApplyFacts(ReceiptFacts facts, ReceiptEvaluation eval, ReceiptVerificationSource source, string evidenceSha256, string? reference,
        DateTime at)
    {
        RegistryStatus = facts.RegistryStatus;
        OwnershipStatus = facts.Ownership;
        EncumbranceStatus = facts.Encumbrance;
        Grade = eval.VerifiedGrade;
        WarehouseCode = string.IsNullOrWhiteSpace(facts.WarehouseCode) ? null : CommodityMath.Normalise(facts.WarehouseCode);
        AcceptedTonnes = facts.AcceptedTonnes;
        DeliveredTonnes = facts.DeliveredTonnes;
        RejectedTonnes = Math.Max(0, DeclaredTonnes - facts.AcceptedTonnes);
        IssueDate = facts.IssueDate;
        ExpiryDate = facts.ExpiryDate;
        ExternalReference = facts.ExternalReference;
        Source = source;
        EvidenceSha256 = evidenceSha256.ToLowerInvariant();
        EvidenceReference = reference;
        EvidenceVersion++;
        VerifiedAt = eval.Status == ReceiptVerificationStatus.Verified ? at : null;
        if (source == ReceiptVerificationSource.Exchange) VerificationReference = reference;
        SetStatus(eval.Status, eval.Findings.Count == 0 ? null : string.Join(" ", eval.Findings.Select(f => f.Message)));
        VerificationFingerprint = Status == ReceiptVerificationStatus.Verified ? ComputeFingerprint() : null;
    }

    private string? CheckSecondOfficer(ReceiptPendingAction action, Guid userId, IEnumerable<string> roles, int? expectedRevision, string verb)
    {
        if (PendingAction != action)
            return action == ReceiptPendingAction.Reversal
                ? "There is no reversal waiting for a decision on this receipt."
                : "There is no verification waiting for a second officer on this receipt.";
        if (expectedRevision is { } r && r != Revision)
            return "The receipt has changed since you opened it. Reload and check it again.";
        if (userId == Guid.Empty)
            return $"Sign in again to {verb}.";
        // On the user id alone: no role lets one person do both steps.
        if (userId == PendingByUserId)
            return $"The officer who recorded this step cannot {verb} it. A second officer must.";
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationCheckers))
            return $"Only an IC checker can {verb} this step.";
        return null;
    }

    private void ClearPending()
    {
        PendingAction = ReceiptPendingAction.None;
        PendingByUserId = null;
        PendingByName = null;
        PendingAt = null;
        PendingFactsJson = null;
        PendingEvidenceSha256 = null;
        PendingEvidenceReference = null;
        PendingReason = null;
        StatusBeforePending = null;
    }

    private void SetStatus(ReceiptVerificationStatus status, string? reason)
    {
        Status = status;
        if (status != ReceiptVerificationStatus.Verified) VerificationFingerprint = null;
        HoldReason = reason is { Length: > 2000 } ? reason[..2000] : reason;
    }

    private static string Describe(ReceiptEvaluation eval) =>
        eval.Findings.Count == 0 ? "Verified." : $"{eval.Status}: {string.Join(" ", eval.Findings.Select(f => f.Message))}";

    public static bool IsSha256(string? hex) =>
        hex is { Length: 64 } && hex.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    private void Record(ReceiptHistoryAction action, ReceiptVerificationStatus? from, Guid? userId, string actor, string? detail, DateTime at,
        string? evidenceSha256 = null) =>
        _history.Add(WarehouseReceiptVerificationEvent.Create(this, _history.Count + 1, action, from, userId, actor, detail, at,
            evidenceSha256 ?? EvidenceSha256));
}

/// <summary>
/// One line of a receipt's history, with the quantities and status as they stood after it. Written once and
/// never changed (EWR-024); read in order, the lines rebuild the receipt's life (EWR-025).
/// </summary>
public class WarehouseReceiptVerificationEvent : Entity
{
    public Guid ReceiptId { get; private set; }
    /// <summary>1, 2, 3... per receipt; unique with <see cref="ReceiptId"/>.</summary>
    public int Sequence { get; private set; }
    public ReceiptHistoryAction Action { get; private set; }
    public ReceiptVerificationStatus? FromStatus { get; private set; }
    public ReceiptVerificationStatus ToStatus { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    public string? Detail { get; private set; }
    public decimal? AcceptedTonnes { get; private set; }
    public decimal ValuedTonnes { get; private set; }
    public string? EvidenceSha256 { get; private set; }
    public int EvidenceVersion { get; private set; }
    public DateTime OccurredAt { get; private set; }

    private WarehouseReceiptVerificationEvent() { }

    internal static WarehouseReceiptVerificationEvent Create(WarehouseReceiptVerification r, int sequence, ReceiptHistoryAction action,
        ReceiptVerificationStatus? from, Guid? userId, string actor, string? detail, DateTime at, string? evidenceSha256)
    {
        var e = new WarehouseReceiptVerificationEvent
        {
            ReceiptId = r.Id,
            Sequence = sequence,
            Action = action,
            FromStatus = from,
            ToStatus = r.Status,
            ActorUserId = userId,
            ActorName = actor.Length > 200 ? actor[..200] : actor,
            Detail = detail is { Length: > 2000 } ? detail[..2000] : detail,
            AcceptedTonnes = r.AcceptedTonnes,
            ValuedTonnes = r.ValuedTonnes,
            EvidenceSha256 = evidenceSha256,
            EvidenceVersion = r.EvidenceVersion,
            OccurredAt = at,
        };
        e.SetAuditInfo(e.ActorName, isNew: true);
        return e;
    }
}
