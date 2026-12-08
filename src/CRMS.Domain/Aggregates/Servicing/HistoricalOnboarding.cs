using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

// Historical FAC onboarding and opening-balance certification (CRMS-LR-015, CRMSQA#19). Every enum below is persisted by
// name: never rename a member, only add.

/// <summary>What kind of historical position a facility is (CRMS-LR-015 HFC-001 to HFC-006).</summary>
public enum HistoricalClassification
{
    /// <summary>Not worked out yet.</summary>
    Unclassified,
    /// <summary>HFC-001: core banking holds the loan. Link it and reconcile its opening balance.</summary>
    BookedInCoreBanking,
    /// <summary>HFC-002: credit was approved but core banking holds no loan. Held; no opening balance.</summary>
    CreditApprovedNoBooking,
    /// <summary>HFC-003: financing evidence that cannot be attributed in full. Reconciliation hold.</summary>
    FinancingWithoutAttribution,
    /// <summary>HFC-004: the loan is fully settled. The history is kept and the zero position certified.</summary>
    FullySettled,
    /// <summary>HFC-005: duplicate or conflicting records. Investigated before anything else.</summary>
    DuplicateOrConflicting,
    /// <summary>HFC-006: an EOP or programme participation with no financial authority. History only; no liability.</summary>
    ProgrammeHistoryOnly,
}

/// <summary>Where one historical facility is in the nine-step flow (H-FLOW).</summary>
public enum HistoricalOnboardingStatus
{
    /// <summary>Identified and its facility discovered; no opening balance reconstructed yet.</summary>
    Discovered,
    /// <summary>Reconstructed, with differences or exceptions that must be resolved before certification.</summary>
    Held,
    /// <summary>Reconstructed and reconciled to core banking and its GL; may be put forward for certification.</summary>
    ReadyForCertification,
    /// <summary>A certification is going through the IC and FC maker and checker stages.</summary>
    CertificationPending,
    /// <summary>IC and FC have certified the snapshot; not yet activated.</summary>
    Certified,
    /// <summary>Activated: the loan is the facility's, with its certified opening balance. Nothing was posted.</summary>
    Activated,
    /// <summary>Programme history only (HFC-002, HFC-006): kept, never a liability, never activated.</summary>
    HistoryOnly,
    /// <summary>Cannot go on until its identity is settled (no borrower mapping, no case).</summary>
    Blocked,
}

/// <summary>The kind of record a source attribution is about.</summary>
public enum HistoricalSourceType
{
    CoreBankingDisbursement,
    CoreBankingRepayment,
    CoreBankingAccrual,
    CoreBankingAdjustment,
    CoreBankingRefund,
    CoreBankingOther,
    PortalEop,
    PortalCreditCase,
    PortalLoanBooking,
    PortalSupplierPayment,
    PortalFinancingPayment,
    PortalTranche,
    PortalGrainSettlement,
    PortalRepayment,
    PortalDisbursement,
}

/// <summary>Which part of the opening position a source record bears on.</summary>
public enum HistoricalFinancialComponent
{
    DrawnPrincipal,
    PrincipalRepayment,
    Interest,
    Charges,
    AccruedInterest,
    AuthorisedAdjustment,
    UnappliedCash,
    /// <summary>Supplier, financing and tranche figures: kept apart, never drawn principal (H-SUPP, H2).</summary>
    SupplierFinancing,
    /// <summary>Programme history with no financial effect (an EOP, a credit case, a booking reference).</summary>
    ProgrammeHistory,
    Other,
}

/// <summary>What the reconstruction did with one source record.</summary>
public enum HistoricalAttributionStatus
{
    /// <summary>Confirmed by core banking and counted in the opening position.</summary>
    Counted,
    /// <summary>Not counted: reversed, unconfirmed or unverified.</summary>
    Excluded,
    /// <summary>After the cutover: a new event, never an opening-balance item (HIST-017).</summary>
    AfterCutover,
    /// <summary>Held: it cannot be attributed (HFC-003) or conflicts with core banking.</summary>
    Held,
    /// <summary>Already counted elsewhere (another record, another facility): never twice (HIST-009, HIST-013).</summary>
    Duplicate,
    /// <summary>Evidence that corroborates core banking but adds nothing to the figures.</summary>
    InformationOnly,
    /// <summary>For another season, programme or FAC: refused (HIST-015, HIST-016, HIST-026).</summary>
    Rejected,
}

public enum OpeningBalanceCertificationStatus
{
    /// <summary>Going through the IC and FC stages.</summary>
    Pending,
    Certified,
    Rejected,
    /// <summary>Something in the snapshot changed after it was put forward: a new certification is needed (HIST-023).</summary>
    Superseded,
    Activated,
}

/// <summary>Where a facility's opening balance stands, for staff and the portal (CRMS-LR-015, LR-016 FAC-R009). Null on a
/// facility the CRMS booked itself.</summary>
public enum FacilityOpeningBalanceStatus
{
    /// <summary>A historical loan whose opening balance is not yet certified: figures are provisional, never final.</summary>
    UnderCertification,
    /// <summary>Certified by IC and FC and activated.</summary>
    Certified,
}

/// <summary>The record types a portal evidence pack may carry (the portal's §1 source-of-truth matrix on CRMSQA#19).</summary>
public static class HistoricalEvidenceRecordTypes
{
    public const string Eop = "EOP";
    public const string CreditCase = "CREDIT_CASE";
    public const string LoanBooking = "LOAN_BOOKING";
    public const string SupplierPayment = "SUPPLIER_PAYMENT";
    public const string FinancingPayment = "FINANCING_PAYMENT";
    public const string Tranche = "TRANCHE";
    public const string GrainSettlement = "GRAIN_SETTLEMENT";
    public const string Repayment = "REPAYMENT";
    public const string Disbursement = "DISBURSEMENT";

    public static readonly IReadOnlyList<string> All =
        [Eop, CreditCase, LoanBooking, SupplierPayment, FinancingPayment, Tranche, GrainSettlement, Repayment, Disbursement];

    public static HistoricalSourceType SourceTypeOf(string recordType) => recordType switch
    {
        Eop => HistoricalSourceType.PortalEop,
        CreditCase => HistoricalSourceType.PortalCreditCase,
        LoanBooking => HistoricalSourceType.PortalLoanBooking,
        SupplierPayment => HistoricalSourceType.PortalSupplierPayment,
        FinancingPayment => HistoricalSourceType.PortalFinancingPayment,
        Tranche => HistoricalSourceType.PortalTranche,
        GrainSettlement => HistoricalSourceType.PortalGrainSettlement,
        Repayment => HistoricalSourceType.PortalRepayment,
        Disbursement => HistoricalSourceType.PortalDisbursement,
        _ => throw new ArgumentOutOfRangeException(nameof(recordType), recordType, "Not an evidence record type."),
    };
}

/// <summary>The source systems a record can come from. With the record's own id they are unique (H-DUP).</summary>
public static class HistoricalSources
{
    public const string CoreBanking = "CBS";
    public const string RhshfPortal = "RHSHF-PORTAL";
    public const string Crms = "CRMS";
}

/// <summary>Hashing helpers for packs and snapshots: SHA-256, lower-case hex, over a canonical text.</summary>
public static class HistoricalHashing
{
    public static string Sha256(string text) => Sha256(Encoding.UTF8.GetBytes(text));
    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    public static string Money(decimal v) => decimal.Round(v, 2).ToString("0.00", CultureInfo.InvariantCulture);
    public static string Money(decimal? v) => v is { } d ? Money(d) : "-";
    public static string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";

    /// <summary>
    /// The pack hash the CRMS checks a portal pack against: SHA-256 of one line per record, ordered by the record id
    /// (ordinal), each line <c>sourceRecordId|recordType|amount(0.00)|date(yyyy-MM-dd)|cbsReference|evidenceHash</c>, the
    /// lines joined with a line feed. The evidence hash is lower-cased; a missing CBS reference is empty.
    /// </summary>
    public static string PackHash(IEnumerable<(string SourceRecordId, string RecordType, decimal Amount, DateOnly Date, string? CbsReference, string EvidenceHash)> records) =>
        Sha256(string.Join("\n", records
            .OrderBy(r => r.SourceRecordId.Trim(), StringComparer.Ordinal)
            .Select(r => string.Join("|", r.SourceRecordId.Trim(), r.RecordType.Trim().ToUpperInvariant(), Money(r.Amount), Day(r.Date),
                r.CbsReference?.Trim() ?? "", r.EvidenceHash.Trim().ToLowerInvariant()))));
}

// ── The onboarding case ───────────────────────────────────────────────────────────────────────

/// <summary>
/// One historical facility being brought into the CRMS (CRMS-LR-015 H-TBL HistoricalFacilityOnboarding): who it is
/// (H-ID: FAC, borrower, programme, season, EOP, credit case, offer, facility, core banking loan, currency, cutover; never
/// a name, phone or narration), what kind of position it is (HFC-001 to 006) and where it is in the nine steps. One per
/// core banking loan and one per case and cycle: the database holds both unique (H-DUP). The facility it ends on is the
/// CRMS's one <see cref="CreditFacility"/>; activation links the loan to it and never books or posts anything.
/// </summary>
public class HistoricalFacilityOnboarding : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    public string SourceSystem { get; private set; } = HistoricalSources.CoreBanking;
    public FacilityTrack Track { get; private set; }
    /// <summary>The CRMS case (credit application) the loan belongs to; null when none was found (Blocked).</summary>
    public Guid? SourceId { get; private set; }
    public int Cycle { get; private set; }
    /// <summary>The case reference (RH-SHF) or application number. Unique with the cycle while the case is known.</summary>
    public string? CaseReference { get; private set; }
    /// <summary>"{case id}:{cycle}" while the case is known: unique, so a case and cycle is onboarded once.</summary>
    public string? CaseKey { get; private set; }
    public Guid? OfferId { get; private set; }
    public string? FacId { get; private set; }
    public string? BorrowerPartyName { get; private set; }
    public string? Programme { get; private set; }
    public string? Season { get; private set; }
    public string? EopReference { get; private set; }
    public long? CbsClientId { get; private set; }
    /// <summary>Core banking's loan id. Unique: a loan is onboarded once.</summary>
    public long? CbsLoanId { get; private set; }
    public string? CbsLoanAccountNumber { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public Guid? FacilityId { get; private set; }
    public string? FacilityReference { get; private set; }
    public HistoricalClassification Classification { get; private set; }
    public HistoricalOnboardingStatus Status { get; private set; }
    public string? StatusReason { get; private set; }
    /// <summary>The cutover date the current snapshot was reconstructed at (the two-person policy setting).</summary>
    public DateOnly? CutoverDate { get; private set; }
    public Guid? CurrentSnapshotId { get; private set; }
    public Guid? CurrentPackId { get; private set; }
    public Guid? CurrentCertificationId { get; private set; }
    public string? CertificationReference { get; private set; }
    public DateTime? CertifiedAt { get; private set; }
    public DateTime? ActivatedAt { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public DateTime DiscoveredAt { get; private set; }
    public string DiscoveredBy { get; private set; } = string.Empty;
    public DateTime UpdatedAt { get; private set; }
    /// <summary>Concurrency token, up by one on every change: two people (or two servers) acting on the same version
    /// cannot both land (HIST-028).</summary>
    public int Revision { get; private set; }

    private HistoricalFacilityOnboarding() { }

    public static HistoricalFacilityOnboarding Discover(string sourceSystem, FacilityTrack track, Guid? sourceId, int cycle, string? caseReference,
        Guid? offerId, string? facId, string? borrowerName, string? programme, string? season, long? cbsClientId, long? cbsLoanId,
        string? cbsLoanAccountNumber, string currency, HistoricalClassification classification, HistoricalOnboardingStatus status,
        string? statusReason, string discoveredBy, DateTime nowUtc)
    {
        var o = new HistoricalFacilityOnboarding
        {
            SourceSystem = sourceSystem,
            Track = track,
            SourceId = sourceId,
            Cycle = Math.Max(1, cycle),
            CaseReference = Cut(caseReference, 100),
            CaseKey = sourceId is { } s ? $"{s:N}:{Math.Max(1, cycle)}" : null,
            OfferId = offerId,
            FacId = Cut(facId, 100),
            BorrowerPartyName = Cut(borrowerName, 300),
            Programme = Cut(programme, 100),
            Season = Cut(season, 100),
            CbsClientId = cbsClientId,
            CbsLoanId = cbsLoanId,
            CbsLoanAccountNumber = Cut(cbsLoanAccountNumber, 50),
            Currency = string.IsNullOrWhiteSpace(currency) ? "NGN" : currency.Trim().ToUpperInvariant(),
            Classification = classification,
            Status = status,
            StatusReason = Cut(statusReason, 1000),
            DiscoveredAt = nowUtc,
            DiscoveredBy = Cut(discoveredBy, 200) ?? "",
            UpdatedAt = nowUtc,
            Revision = 1,
        };
        o.Reference = cbsLoanId is { } loan ? $"HIST-L{loan}" : $"HIST-{o.Id.ToString("N")[..10].ToUpperInvariant()}";
        o.CorrelationId = $"hist_{o.Id:N}";
        return o;
    }

    public bool HasLiability => Status is not (HistoricalOnboardingStatus.HistoryOnly);
    public bool IsClosed => Status is HistoricalOnboardingStatus.Activated or HistoricalOnboardingStatus.HistoryOnly;

    public void Reclassify(HistoricalClassification classification, HistoricalOnboardingStatus status, string? reason, DateTime nowUtc)
    {
        if (IsClosed) return;
        Classification = classification;
        Status = status;
        StatusReason = Cut(reason, 1000);
        Touch(nowUtc);
    }

    public void AttachPack(Guid packId, string? eopReference, DateTime nowUtc)
    {
        CurrentPackId = packId;
        EopReference ??= Cut(eopReference, 100);
        Touch(nowUtc);
    }

    /// <summary>A new snapshot was taken. The status follows what the reconstruction found; a certification in flight on an
    /// older snapshot is the caller's to supersede.</summary>
    public void RecordSnapshot(Guid snapshotId, DateOnly cutover, bool blocked, string? reason, DateTime nowUtc)
    {
        if (IsClosed) return;
        CurrentSnapshotId = snapshotId;
        CutoverDate = cutover;
        if (Status is HistoricalOnboardingStatus.CertificationPending or HistoricalOnboardingStatus.Certified)
        {
            CurrentCertificationId = null;
            CertificationReference = null;
            CertifiedAt = null;
        }
        Status = blocked ? HistoricalOnboardingStatus.Held : HistoricalOnboardingStatus.ReadyForCertification;
        StatusReason = Cut(reason, 1000);
        Touch(nowUtc);
    }

    public void UseFacility(Guid facilityId, string facilityReference, DateTime nowUtc)
    {
        FacilityId = facilityId;
        FacilityReference = facilityReference;
        Touch(nowUtc);
    }

    public void CertificationRaised(Guid certificationId, string reference, DateTime nowUtc)
    {
        CurrentCertificationId = certificationId;
        CertificationReference = reference;
        Status = HistoricalOnboardingStatus.CertificationPending;
        StatusReason = null;
        Touch(nowUtc);
    }

    public void CertificationEnded(bool certified, string? reason, DateTime nowUtc)
    {
        if (certified)
        {
            Status = HistoricalOnboardingStatus.Certified;
            CertifiedAt = nowUtc;
        }
        else
        {
            Status = HistoricalOnboardingStatus.Held;
            CurrentCertificationId = null;
        }
        StatusReason = Cut(reason, 1000);
        Touch(nowUtc);
    }

    /// <summary>Something in the certified (or pending) snapshot changed: back to reconstruction (HIST-023).</summary>
    public void NeedsRecertification(string reason, DateTime nowUtc)
    {
        if (Status is not (HistoricalOnboardingStatus.CertificationPending or HistoricalOnboardingStatus.Certified
            or HistoricalOnboardingStatus.ReadyForCertification))
            return;
        Status = HistoricalOnboardingStatus.Held;
        CurrentCertificationId = null;
        CertificationReference = null;
        CertifiedAt = null;
        StatusReason = Cut(reason, 1000);
        Touch(nowUtc);
    }

    public Result Activate(DateTime nowUtc)
    {
        if (Status == HistoricalOnboardingStatus.Activated)
            return Result.Failure("This facility is already activated.");
        if (Status != HistoricalOnboardingStatus.Certified)
            return Result.Failure($"Only a certified opening balance can be activated; this one is {Status}.");
        Status = HistoricalOnboardingStatus.Activated;
        ActivatedAt = nowUtc;
        StatusReason = null;
        Touch(nowUtc);
        return Result.Success();
    }

    public void SetBorrower(FacilityTrack track, Guid sourceId, int cycle, string? caseReference, Guid? offerId, string? facId, string? name,
        string? programme, string? season, DateTime nowUtc)
    {
        Track = track;
        SourceId = sourceId;
        Cycle = Math.Max(1, cycle);
        CaseKey = $"{sourceId:N}:{Math.Max(1, cycle)}";
        CaseReference = Cut(caseReference, 100);
        OfferId = offerId;
        FacId = Cut(facId, 100);
        BorrowerPartyName = Cut(name, 300);
        Programme = Cut(programme, 100);
        Season = Cut(season, 100);
        Touch(nowUtc);
    }

    private void Touch(DateTime nowUtc)
    {
        UpdatedAt = nowUtc;
        Revision++;
    }

    internal static string? Cut(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];
}

/// <summary>One step of an onboarding, written once and never changed (H-TBL HistoricalOnboardingAudit, HIST-030).</summary>
public class HistoricalOnboardingAudit : Entity
{
    public Guid OnboardingId { get; private set; }
    public int Sequence { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string Detail { get; private set; } = string.Empty;
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    public DateTime At { get; private set; }
    public string? CorrelationId { get; private set; }

    private HistoricalOnboardingAudit() { }

    public static HistoricalOnboardingAudit Record(Guid onboardingId, int sequence, string action, string detail, Guid? actorUserId, string actorName,
        DateTime at, string? correlationId) => new()
    {
        OnboardingId = onboardingId,
        Sequence = sequence,
        Action = HistoricalFacilityOnboarding.Cut(action, 60) ?? "",
        Detail = HistoricalFacilityOnboarding.Cut(detail, 2000) ?? "",
        ActorUserId = actorUserId,
        ActorName = HistoricalFacilityOnboarding.Cut(actorName, 200) ?? "System",
        At = at,
        CorrelationId = HistoricalFacilityOnboarding.Cut(correlationId, 100),
    };
}

// ── The reconstructed snapshot ───────────────────────────────────────────────────────────────

/// <summary>Every figure of one reconstruction (CRMS-LR-015 H-BAL, H-F1 to H-F3), as at the cutover.</summary>
public sealed record HistoricalOpeningFigures(
    decimal ApprovedLimit,
    decimal DrawnPrincipal,
    decimal PrincipalRepaid,
    decimal AuthorisedAdjustments,
    decimal OpeningPrincipal,
    decimal PostedUnpaidInterest,
    decimal? AccruedUnpostedInterest,
    decimal ChargesOutstanding,
    decimal OtherAuthorised,
    decimal OpeningTotal,
    decimal Due,
    decimal Overdue,
    decimal UnappliedCash,
    decimal ConfirmedRepayments,
    decimal CashRepaid,
    decimal GrainRepaid,
    decimal ConfirmedReversals,
    decimal InterestPaid,
    decimal ChargesPaid,
    decimal SupplierFinancingTotal,
    decimal? CbsPrincipalAtCutover,
    decimal? CbsInterestPaidAtCutover,
    decimal? CbsChargesPaidAtCutover,
    decimal? CbsDisbursedAtCutover);

/// <summary>
/// One reconstruction of a historical facility's opening position at the cutover (H-TBL HistoricalFinancialSnapshot):
/// the figures, the core banking watermark it was cut at, and the hash of everything a certification relies on. Written
/// once and never changed (DOD-10): a later reconstruction that finds anything different is a new version with a new
/// hash; one that finds nothing different is not written at all (HIST-029).
/// </summary>
public class HistoricalFinancialSnapshot : AggregateRoot
{
    public Guid OnboardingId { get; private set; }
    public int SnapshotVersion { get; private set; }
    public DateOnly CutoverDate { get; private set; }
    /// <summary>The last core banking transaction id counted at the cutover (H1): later ids are new events.</summary>
    public long? SourceWatermark { get; private set; }
    public DateTime ReadAtUtc { get; private set; }
    public long? CbsLoanId { get; private set; }
    public string Currency { get; private set; } = "NGN";

    public decimal ApprovedLimit { get; private set; }
    public decimal DrawnPrincipal { get; private set; }
    public decimal PrincipalRepaid { get; private set; }
    public decimal AuthorisedAdjustments { get; private set; }
    public decimal PrincipalOutstanding { get; private set; }
    public decimal PostedInterestOutstanding { get; private set; }
    public decimal? AccruedInterest { get; private set; }
    public decimal ChargesOutstanding { get; private set; }
    public decimal OtherAuthorised { get; private set; }
    public decimal OpeningTotal { get; private set; }
    public decimal Due { get; private set; }
    public decimal Overdue { get; private set; }
    public decimal UnappliedCash { get; private set; }
    public decimal ConfirmedRepayments { get; private set; }
    public decimal CashRepaid { get; private set; }
    public decimal GrainRepaid { get; private set; }
    public decimal ConfirmedReversals { get; private set; }
    public decimal InterestPaid { get; private set; }
    public decimal ChargesPaid { get; private set; }
    public decimal SupplierFinancingTotal { get; private set; }
    public decimal? CbsPrincipalAtCutover { get; private set; }
    public decimal? CbsInterestPaidAtCutover { get; private set; }
    public decimal? CbsChargesPaidAtCutover { get; private set; }
    public decimal? CbsDisbursedAtCutover { get; private set; }

    /// <summary>Clean when core banking, its GL and the evidence agree; Mismatch when anything is held.</summary>
    public ServicingReconciliationStatus ReconciliationStatus { get; private set; }
    public int FindingCount { get; private set; }
    public Guid? PackId { get; private set; }
    public string? PackHash { get; private set; }
    public string SnapshotHash { get; private set; } = string.Empty;
    public string? CorrelationId { get; private set; }
    public string TakenBy { get; private set; } = string.Empty;

    private readonly List<HistoricalSourceAttribution> _attributions = [];
    public IReadOnlyCollection<HistoricalSourceAttribution> Attributions => _attributions.AsReadOnly();

    private HistoricalFinancialSnapshot() { }

    public static HistoricalFinancialSnapshot Take(Guid onboardingId, int version, DateOnly cutover, long? watermark, DateTime readAtUtc, long? cbsLoanId,
        string currency, HistoricalOpeningFigures f, int findings, Guid? packId, string? packHash, string hash,
        IEnumerable<HistoricalAttributionDraft> attributions, string takenBy, string? correlationId)
    {
        var s = new HistoricalFinancialSnapshot
        {
            OnboardingId = onboardingId,
            SnapshotVersion = version,
            CutoverDate = cutover,
            SourceWatermark = watermark,
            ReadAtUtc = readAtUtc,
            CbsLoanId = cbsLoanId,
            Currency = currency,
            ApprovedLimit = f.ApprovedLimit,
            DrawnPrincipal = f.DrawnPrincipal,
            PrincipalRepaid = f.PrincipalRepaid,
            AuthorisedAdjustments = f.AuthorisedAdjustments,
            PrincipalOutstanding = f.OpeningPrincipal,
            PostedInterestOutstanding = f.PostedUnpaidInterest,
            AccruedInterest = f.AccruedUnpostedInterest,
            ChargesOutstanding = f.ChargesOutstanding,
            OtherAuthorised = f.OtherAuthorised,
            OpeningTotal = f.OpeningTotal,
            Due = f.Due,
            Overdue = f.Overdue,
            UnappliedCash = f.UnappliedCash,
            ConfirmedRepayments = f.ConfirmedRepayments,
            CashRepaid = f.CashRepaid,
            GrainRepaid = f.GrainRepaid,
            ConfirmedReversals = f.ConfirmedReversals,
            InterestPaid = f.InterestPaid,
            ChargesPaid = f.ChargesPaid,
            SupplierFinancingTotal = f.SupplierFinancingTotal,
            CbsPrincipalAtCutover = f.CbsPrincipalAtCutover,
            CbsInterestPaidAtCutover = f.CbsInterestPaidAtCutover,
            CbsChargesPaidAtCutover = f.CbsChargesPaidAtCutover,
            CbsDisbursedAtCutover = f.CbsDisbursedAtCutover,
            ReconciliationStatus = findings == 0 ? ServicingReconciliationStatus.Clean : ServicingReconciliationStatus.Mismatch,
            FindingCount = findings,
            PackId = packId,
            PackHash = packHash,
            SnapshotHash = hash,
            TakenBy = HistoricalFacilityOnboarding.Cut(takenBy, 200) ?? "System",
            CorrelationId = HistoricalFacilityOnboarding.Cut(correlationId, 100),
        };
        foreach (var a in attributions)
            s._attributions.Add(new HistoricalSourceAttribution(s.Id, onboardingId, a));
        return s;
    }

    public HistoricalOpeningFigures Figures => new(ApprovedLimit, DrawnPrincipal, PrincipalRepaid, AuthorisedAdjustments, PrincipalOutstanding,
        PostedInterestOutstanding, AccruedInterest, ChargesOutstanding, OtherAuthorised, OpeningTotal, Due, Overdue, UnappliedCash,
        ConfirmedRepayments, CashRepaid, GrainRepaid, ConfirmedReversals, InterestPaid, ChargesPaid, SupplierFinancingTotal,
        CbsPrincipalAtCutover, CbsInterestPaidAtCutover, CbsChargesPaidAtCutover, CbsDisbursedAtCutover);
}

/// <summary>One source record's attribution, before it is written.</summary>
public sealed record HistoricalAttributionDraft(
    string SourceSystem,
    string SourceRecordId,
    HistoricalSourceType SourceType,
    HistoricalFinancialComponent Component,
    decimal Amount,
    DateOnly? ValueDate,
    HistoricalAttributionStatus Status,
    string? Reason,
    string? ReconciliationReference);

/// <summary>
/// Which source record a snapshot counted, excluded or held, and why (H-TBL HistoricalSourceAttribution). Written with its
/// snapshot and never changed. Unique per snapshot on (source system, source record id): a record is attributed once.
/// </summary>
public class HistoricalSourceAttribution : Entity
{
    public Guid SnapshotId { get; private set; }
    public Guid OnboardingId { get; private set; }
    public string SourceSystem { get; private set; } = string.Empty;
    public string SourceRecordId { get; private set; } = string.Empty;
    public HistoricalSourceType SourceType { get; private set; }
    public HistoricalFinancialComponent FinancialComponent { get; private set; }
    public decimal Amount { get; private set; }
    public DateOnly? ValueDate { get; private set; }
    public HistoricalAttributionStatus AttributionStatus { get; private set; }
    public string? Reason { get; private set; }
    public string? ReconciliationReference { get; private set; }

    private HistoricalSourceAttribution() { }

    internal HistoricalSourceAttribution(Guid snapshotId, Guid onboardingId, HistoricalAttributionDraft d)
    {
        SnapshotId = snapshotId;
        OnboardingId = onboardingId;
        SourceSystem = d.SourceSystem;
        SourceRecordId = HistoricalFacilityOnboarding.Cut(d.SourceRecordId, 100) ?? "";
        SourceType = d.SourceType;
        FinancialComponent = d.Component;
        Amount = d.Amount;
        ValueDate = d.ValueDate;
        AttributionStatus = d.Status;
        Reason = HistoricalFacilityOnboarding.Cut(d.Reason, 500);
        ReconciliationReference = HistoricalFacilityOnboarding.Cut(d.ReconciliationReference, 100);
    }
}

/// <summary>
/// The first onboarding to count a source record claims it (H-DUP, §9): unique on (source system, source record id), so the
/// same supplier payment, tranche or core banking transaction is never counted for two facilities (HIST-013, HIST-026).
/// </summary>
public class HistoricalSourceClaim : Entity
{
    public string SourceSystem { get; private set; } = string.Empty;
    public string SourceRecordId { get; private set; } = string.Empty;
    public Guid OnboardingId { get; private set; }
    public DateTime ClaimedAt { get; private set; }

    private HistoricalSourceClaim() { }

    public static HistoricalSourceClaim Claim(string sourceSystem, string sourceRecordId, Guid onboardingId, DateTime at) => new()
    {
        SourceSystem = sourceSystem,
        SourceRecordId = HistoricalFacilityOnboarding.Cut(sourceRecordId, 100) ?? "",
        OnboardingId = onboardingId,
        ClaimedAt = at,
    };
}

// ── Certification ────────────────────────────────────────────────────────────────────────────

/// <summary>
/// One certification of a snapshot by IC and FC (H-TBL OpeningBalanceCertification, H-REC): the facility, borrower,
/// currency, cutover, opening figures, core banking and reconciliation references, the snapshot hash, the IC and FC
/// references (the approval engine's decisions), when, and its version. The four stages run in the money approval
/// engine (CRMS-LR-012); this record follows it. <see cref="LiveKey"/> holds the onboarding id while the certification is
/// pending, certified or activated, and is unique, so an onboarding has one live certification (and one activation).
/// </summary>
public class OpeningBalanceCertification : AggregateRoot
{
    public Guid OnboardingId { get; private set; }
    public string OnboardingReference { get; private set; } = string.Empty;
    public Guid SnapshotId { get; private set; }
    public int SnapshotVersion { get; private set; }
    public string SnapshotHash { get; private set; } = string.Empty;
    public int CertificationVersion { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public string? LiveKey { get; private set; }
    public OpeningBalanceCertificationStatus Status { get; private set; }

    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string? BorrowerId { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateOnly CutoverDate { get; private set; }
    public long? SourceWatermark { get; private set; }
    public long? CbsLoanId { get; private set; }
    public string? CbsLoanAccountNumber { get; private set; }
    public decimal OpeningPrincipal { get; private set; }
    public decimal PostedInterest { get; private set; }
    public decimal? AccruedInterest { get; private set; }
    public decimal Charges { get; private set; }
    public decimal OpeningTotal { get; private set; }
    public decimal Due { get; private set; }
    public decimal Overdue { get; private set; }
    public decimal UnappliedCash { get; private set; }
    public string ReconciliationReference { get; private set; } = string.Empty;

    public Guid ApprovalRequestId { get; private set; }
    public string ApprovalReference { get; private set; } = string.Empty;
    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }
    public Guid? IcMakerDecisionId { get; private set; }
    public Guid? IcCheckerDecisionId { get; private set; }
    public Guid? FcMakerDecisionId { get; private set; }
    public Guid? FcCheckerDecisionId { get; private set; }
    /// <summary>The IC reference: the IC checker's decision in the approval engine.</summary>
    public string? IcApprovalReference { get; private set; }
    /// <summary>The FC reference: the FC checker's decision in the approval engine.</summary>
    public string? FcApprovalReference { get; private set; }
    public DateTime? CertifiedAt { get; private set; }
    public DateTime? ActivatedAt { get; private set; }
    public DateTime? EndedAt { get; private set; }
    public string? EndReason { get; private set; }
    public int Revision { get; private set; }

    private OpeningBalanceCertification() { }

    public static OpeningBalanceCertification Raise(HistoricalFacilityOnboarding o, HistoricalFinancialSnapshot s, int version, Guid facilityId,
        string facilityReference, Guid approvalRequestId, string approvalReference, Guid userId, string userName, DateTime nowUtc) => new()
    {
        OnboardingId = o.Id,
        OnboardingReference = o.Reference,
        SnapshotId = s.Id,
        SnapshotVersion = s.SnapshotVersion,
        SnapshotHash = s.SnapshotHash,
        CertificationVersion = version,
        Reference = $"{o.Reference}-C{version}",
        LiveKey = o.Id.ToString("N"),
        Status = OpeningBalanceCertificationStatus.Pending,
        FacilityId = facilityId,
        FacilityReference = facilityReference,
        BorrowerId = o.FacId,
        Currency = s.Currency,
        CutoverDate = s.CutoverDate,
        SourceWatermark = s.SourceWatermark,
        CbsLoanId = o.CbsLoanId,
        CbsLoanAccountNumber = o.CbsLoanAccountNumber,
        OpeningPrincipal = s.PrincipalOutstanding,
        PostedInterest = s.PostedInterestOutstanding,
        AccruedInterest = s.AccruedInterest,
        Charges = s.ChargesOutstanding,
        OpeningTotal = s.OpeningTotal,
        Due = s.Due,
        Overdue = s.Overdue,
        UnappliedCash = s.UnappliedCash,
        ReconciliationReference = $"{o.Reference}-S{s.SnapshotVersion}",
        ApprovalRequestId = approvalRequestId,
        ApprovalReference = approvalReference,
        RequestedByUserId = userId,
        RequestedByName = HistoricalFacilityOnboarding.Cut(userName, 200) ?? "",
        RequestedAt = nowUtc,
        Revision = 1,
    };

    public bool IsLive => Status is OpeningBalanceCertificationStatus.Pending or OpeningBalanceCertificationStatus.Certified
        or OpeningBalanceCertificationStatus.Activated;

    public void RecordStage(Approvals.ApprovalStage stage, Guid decisionId)
    {
        switch (stage)
        {
            case Approvals.ApprovalStage.InternalControlMaker: IcMakerDecisionId = decisionId; break;
            case Approvals.ApprovalStage.InternalControlChecker:
                IcCheckerDecisionId = decisionId;
                IcApprovalReference = $"IC-{decisionId.ToString("N")[..12].ToUpperInvariant()}";
                break;
            case Approvals.ApprovalStage.FinancialControlMaker: FcMakerDecisionId = decisionId; break;
            case Approvals.ApprovalStage.FinancialControlChecker:
                FcCheckerDecisionId = decisionId;
                FcApprovalReference = $"FC-{decisionId.ToString("N")[..12].ToUpperInvariant()}";
                break;
        }
        Revision++;
    }

    public void MarkCertified(DateTime nowUtc)
    {
        if (Status != OpeningBalanceCertificationStatus.Pending) return;
        Status = OpeningBalanceCertificationStatus.Certified;
        CertifiedAt = nowUtc;
        Revision++;
    }

    public void End(OpeningBalanceCertificationStatus status, string reason, DateTime nowUtc)
    {
        if (status is not (OpeningBalanceCertificationStatus.Rejected or OpeningBalanceCertificationStatus.Superseded)) return;
        if (Status is not (OpeningBalanceCertificationStatus.Pending or OpeningBalanceCertificationStatus.Certified)) return;
        Status = status;
        LiveKey = null;
        EndedAt = nowUtc;
        EndReason = HistoricalFacilityOnboarding.Cut(reason, 1000);
        Revision++;
    }

    public Result MarkActivated(DateTime nowUtc)
    {
        if (Status == OpeningBalanceCertificationStatus.Activated)
            return Result.Failure("This certification has already been activated.");
        if (Status != OpeningBalanceCertificationStatus.Certified)
            return Result.Failure($"Only a certified opening balance can be activated; this certification is {Status}.");
        Status = OpeningBalanceCertificationStatus.Activated;
        ActivatedAt = nowUtc;
        Revision++;
        return Result.Success();
    }
}

// ── The portal's evidence pack ────────────────────────────────────────────────────────────────

/// <summary>
/// The portal's read-only evidence pack for one FAC and season (CRMS-LR-015 H-PACK; the portal's §2 on CRMSQA#19): one row
/// per source record with its hash, and a hash of the whole pack, cut at the cutover watermark. Unique on (source, pack id):
/// the same pack sent again is answered as a duplicate and changes nothing. A changed pack is a new pack id with a new hash,
/// and a certification made on the old one must be made again (HIST-023). The portal is an evidence source only: nothing in a
/// pack is ever a facility id, an interest figure or a balance.
/// </summary>
public class HistoricalEvidencePack : AggregateRoot
{
    public string Source { get; private set; } = string.Empty;
    public string PackId { get; private set; } = string.Empty;
    public string FacId { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string Season { get; private set; } = string.Empty;
    public DateTime? CutoverAt { get; private set; }
    public string PackHash { get; private set; } = string.Empty;
    /// <summary>SHA-256 of the body or file exactly as received.</summary>
    public string BodySha256 { get; private set; } = string.Empty;
    public string? FileStoragePath { get; private set; }
    public string ReceivedVia { get; private set; } = "API";
    public DateTime ReceivedAt { get; private set; }
    public string ReceivedBy { get; private set; } = string.Empty;
    public Guid? OnboardingId { get; private set; }

    private readonly List<HistoricalEvidenceRecord> _records = [];
    public IReadOnlyCollection<HistoricalEvidenceRecord> Records => _records.AsReadOnly();

    private HistoricalEvidencePack() { }

    public static HistoricalEvidencePack Receive(string source, string packId, string facId, string programme, string season, DateTime? cutoverAt,
        string packHash, string bodySha256, string via, string receivedBy, DateTime nowUtc, IEnumerable<HistoricalEvidenceRecordDraft> records)
    {
        var p = new HistoricalEvidencePack
        {
            Source = source.Trim().ToUpperInvariant(),
            PackId = packId.Trim(),
            FacId = facId.Trim(),
            Programme = programme.Trim(),
            Season = season.Trim(),
            CutoverAt = cutoverAt,
            PackHash = packHash.Trim().ToLowerInvariant(),
            BodySha256 = bodySha256,
            ReceivedVia = via,
            ReceivedAt = nowUtc,
            ReceivedBy = HistoricalFacilityOnboarding.Cut(receivedBy, 200) ?? "",
        };
        foreach (var r in records)
            p._records.Add(new HistoricalEvidenceRecord(p.Id, p.Source, r));
        return p;
    }

    public void LinkOnboarding(Guid onboardingId) => OnboardingId = onboardingId;
    public void KeepFile(string path) => FileStoragePath ??= path;
}

/// <summary>One record of an evidence pack, as the portal sent it.</summary>
public sealed record HistoricalEvidenceRecordDraft(
    string SourceRecordId,
    string RecordType,
    decimal Amount,
    string Currency,
    DateOnly Date,
    string? CbsReference,
    string? Maker,
    string? Checker,
    string EvidenceHash,
    string? Classification,
    bool AfterCutover,
    string? FacId,
    string? Programme,
    string? Season,
    string? EopReference,
    string? CreditCaseReference,
    string? Purpose);

/// <summary>One record of a portal evidence pack (H-PACK). Unique in its pack on the source record id.</summary>
public class HistoricalEvidenceRecord : Entity
{
    public Guid PackId { get; private set; }
    public string Source { get; private set; } = string.Empty;
    public string SourceRecordId { get; private set; } = string.Empty;
    public string RecordType { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateOnly Date { get; private set; }
    public string? CbsReference { get; private set; }
    public string? Maker { get; private set; }
    public string? Checker { get; private set; }
    public string EvidenceHash { get; private set; } = string.Empty;
    public string? Classification { get; private set; }
    public bool AfterCutover { get; private set; }
    public string? FacId { get; private set; }
    public string? Programme { get; private set; }
    public string? Season { get; private set; }
    public string? EopReference { get; private set; }
    public string? CreditCaseReference { get; private set; }
    public string? Purpose { get; private set; }
    /// <summary>Where the evidence file is kept, once the portal or an officer has sent it and its SHA-256 matched.</summary>
    public string? FileStoragePath { get; private set; }

    private HistoricalEvidenceRecord() { }

    internal HistoricalEvidenceRecord(Guid packId, string source, HistoricalEvidenceRecordDraft d)
    {
        PackId = packId;
        Source = source;
        SourceRecordId = d.SourceRecordId.Trim();
        RecordType = d.RecordType.Trim().ToUpperInvariant();
        Amount = d.Amount;
        Currency = string.IsNullOrWhiteSpace(d.Currency) ? "NGN" : d.Currency.Trim().ToUpperInvariant();
        Date = d.Date;
        CbsReference = HistoricalFacilityOnboarding.Cut(d.CbsReference, 100);
        Maker = HistoricalFacilityOnboarding.Cut(d.Maker, 200);
        Checker = HistoricalFacilityOnboarding.Cut(d.Checker, 200);
        EvidenceHash = d.EvidenceHash.Trim().ToLowerInvariant();
        Classification = HistoricalFacilityOnboarding.Cut(d.Classification, 20)?.ToUpperInvariant();
        AfterCutover = d.AfterCutover;
        FacId = HistoricalFacilityOnboarding.Cut(d.FacId, 100);
        Programme = HistoricalFacilityOnboarding.Cut(d.Programme, 100);
        Season = HistoricalFacilityOnboarding.Cut(d.Season, 100);
        EopReference = HistoricalFacilityOnboarding.Cut(d.EopReference, 100);
        CreditCaseReference = HistoricalFacilityOnboarding.Cut(d.CreditCaseReference, 100);
        Purpose = HistoricalFacilityOnboarding.Cut(d.Purpose, 100);
    }

    /// <summary>Keeps the evidence file, once: only a file whose SHA-256 is the record's evidence hash.</summary>
    public Result KeepFile(byte[] content, string storagePath)
    {
        if (HistoricalHashing.Sha256(content) != EvidenceHash)
            return Result.Failure("The file's SHA-256 is not the evidence hash this record was sent with.");
        FileStoragePath ??= storagePath;
        return Result.Success();
    }
}
