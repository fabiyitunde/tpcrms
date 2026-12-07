using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>Where the excess came from. Persisted by name: never rename, only add.</summary>
public enum ExcessValueType
{
    /// <summary>Cash worth more than the loan could take when it was reserved (collection-account route).</summary>
    Cash,
    /// <summary>Grain worth more than the loan could take: the tonnes were cut and the rest held (M2).</summary>
    Grain,
    /// <summary>Core banking accepted more than the loan owed (a teller or nightly debit after the loan was paid off)
    /// and holds the loan as OVERPAID.</summary>
    Overpayment,
}

/// <summary>What is done with excess value (CRMS-LR-011 §8, §9). Persisted by name: never rename, only add.</summary>
public enum ExcessTreatment
{
    /// <summary>Kept unapplied where it is (the borrower's own account, or the cash route's unapplied list).</summary>
    Unapplied,
    /// <summary>Held in BOA's suspense pending BOA's treatment (LR-010 Dec 4).</summary>
    Suspense,
    /// <summary>Kept as an authorised advance payment against what falls due later.</summary>
    AdvancePayment,
    /// <summary>Paid back to the borrower through core banking (FT-009), after all four approvals.</summary>
    Refund,
    /// <summary>The grain quantity was cut to fit and the rest held, never posted (M2). The tonnes are the portal's.</summary>
    CutAndHold,
}

/// <summary>Where an excess-value case stands. Persisted by name: never rename, only add.</summary>
public enum ExcessCaseStatus
{
    /// <summary>Found; nobody has proposed what to do with it yet.</summary>
    Open,
    /// <summary>A treatment is proposed and its approval request raised; waiting for every stage.</summary>
    TreatmentProposed,
    /// <summary>Every stage approved; waiting to be carried out (a refund posting, a suspense entry).</summary>
    Approved,
    /// <summary>The refund is with the posting orchestrator; waiting for core banking.</summary>
    Executing,
    /// <summary>Held by the approved policy (excess grain, cut and held); nothing moves in the CRMS.</summary>
    Held,
    /// <summary>Done: the treatment is carried out and confirmed.</summary>
    Resolved,
}

/// <summary>
/// Value received above what a loan could take, and what was done with it (CRMS-LR-011 Stage G, §12 ExcessValueCase).
/// Each case names its source (the reservation that was cut, or core banking's overpayment and the repayment that made
/// it), its amount and currency, the treatment, who proposed and who approved it through the LR-012 matrix, and the
/// posting that carried it out. No excess is ever applied to the loan as negative debt (MIX-R009), refunded automatically
/// (Dec 3) or changed without a recorded step (MIX-R010).
/// </summary>
public class ExcessValueCase
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public string Reference { get; private set; } = string.Empty;
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public ExcessValueType ExcessType { get; private set; }
    /// <summary>One case per source: a reservation's key, or the overpayment of a loan at one core banking read.</summary>
    public string DedupKey { get; private set; } = string.Empty;
    public Guid? ReservationId { get; private set; }
    public ReservationChannel? SourceChannel { get; private set; }
    public string? SourceKey { get; private set; }
    /// <summary>For an overpayment: the core banking repayment(s) that took the loan over, newest first.</summary>
    public string? SourceTransactionReference { get; private set; }
    /// <summary>The reconciliation exception (LoanOverpaid) an overpayment refund resolves; its approval names it.</summary>
    public Guid? ExceptionId { get; private set; }

    /// <summary>Links the open LoanOverpaid difference the refund approval names as its subject.</summary>
    public void LinkException(Guid exceptionId)
    {
        if (ExceptionId == exceptionId) return;
        ExceptionId = exceptionId;
        Version++;
    }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public ExcessCaseStatus Status { get; private set; }
    public ExcessTreatment? Treatment { get; private set; }
    /// <summary>The policy the treatment rests on (ExcessGrain v1 for cut and hold; the approval otherwise).</summary>
    public string? PolicyReference { get; private set; }
    public Guid? ProposedByUserId { get; private set; }
    public string? ProposedBy { get; private set; }
    public DateTime? ProposedAt { get; private set; }
    public Guid? ApprovalRequestId { get; private set; }
    public int? ApprovalVersion { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public Guid? PostingInstructionId { get; private set; }
    public DateTime DetectedAt { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public string? ResolutionNote { get; private set; }
    public string? CorrelationId { get; private set; }
    public int Version { get; private set; }

    private ExcessValueCase() { }

    public static Result<ExcessValueCase> Detect(Guid facilityId, string facilityReference, ExcessValueType type, string dedupKey, decimal amount,
        string currency, DateTime at, Guid? reservationId = null, ReservationChannel? channel = null, string? sourceKey = null,
        string? sourceTransactionReference = null, Guid? exceptionId = null, string? correlationId = null)
    {
        if (facilityId == Guid.Empty) return Result.Failure<ExcessValueCase>("An excess case needs its loan.");
        if (amount <= 0) return Result.Failure<ExcessValueCase>("An excess case is for more than zero.");
        if (decimal.Round(amount, 2) != amount) return Result.Failure<ExcessValueCase>("Money has at most two decimal places.");
        if (string.IsNullOrWhiteSpace(dedupKey)) return Result.Failure<ExcessValueCase>("An excess case needs the source it came from.");
        var c = new ExcessValueCase
        {
            FacilityId = facilityId,
            FacilityReference = facilityReference,
            ExcessType = type,
            DedupKey = dedupKey.Trim(),
            ReservationId = reservationId,
            SourceChannel = channel,
            SourceKey = sourceKey,
            SourceTransactionReference = sourceTransactionReference,
            ExceptionId = exceptionId,
            Amount = amount,
            Currency = string.IsNullOrWhiteSpace(currency) ? "NGN" : currency.Trim().ToUpperInvariant(),
            Status = ExcessCaseStatus.Open,
            DetectedAt = at,
            CorrelationId = correlationId,
            Version = 1,
        };
        c.Reference = $"XS-{at:yyyyMMdd}-{c.Id.ToString("N")[..8].ToUpperInvariant()}";
        return Result.Success(c);
    }

    public bool IsOpen => Status is not (ExcessCaseStatus.Resolved or ExcessCaseStatus.Held);

    /// <summary>
    /// The approved policy itself is the treatment (M2: cut the tonnes, hold the rest). Nothing moves in the CRMS: the
    /// held tonnes go elsewhere only by the portal's own separate approved allocation (MIX-009).
    /// </summary>
    public Result HoldByPolicy(string policyReference, DateTime at)
    {
        if (Status != ExcessCaseStatus.Open) return Result.Failure($"Case {Reference} is {Status}.");
        if (ExcessType != ExcessValueType.Grain) return Result.Failure("Only excess grain is held by policy; cash needs an approved treatment.");
        Treatment = ExcessTreatment.CutAndHold;
        PolicyReference = policyReference;
        Status = ExcessCaseStatus.Held;
        ResolvedAt = at;
        Version++;
        return Result.Success();
    }

    /// <summary>Whether a treatment can apply to this kind of excess at all.</summary>
    public Result CheckTreatment(ExcessTreatment treatment)
    {
        if (treatment == ExcessTreatment.CutAndHold)
            return Result.Failure("Cut and hold is the grain policy, not a treatment someone proposes.");
        if (ExcessType == ExcessValueType.Grain)
            return Result.Failure("Excess grain is held by policy (cut the tonnes, hold the rest); it moves only by the portal's own approved allocation.");
        if (treatment != ExcessTreatment.Refund && ExcessType == ExcessValueType.Overpayment)
            return Result.Failure("Core banking holds the overpayment on the loan; only a refund takes it off.");
        return Result.Success();
    }

    /// <summary>The maker proposes a treatment and names the approval request raised for it (CRMS-LR-012).</summary>
    public Result Propose(ExcessTreatment treatment, Guid approvalRequestId, Guid userId, string userName, DateTime at)
    {
        if (Status is not ExcessCaseStatus.Open)
            return Result.Failure($"Case {Reference} is {Status}; a treatment is proposed only on an open case.");
        var fits = CheckTreatment(treatment);
        if (fits.IsFailure) return fits;
        Treatment = treatment;
        ApprovalRequestId = approvalRequestId;
        ApprovalVersion = null;
        ProposedByUserId = userId;
        ProposedBy = userName;
        ProposedAt = at;
        Status = ExcessCaseStatus.TreatmentProposed;
        Version++;
        return Result.Success();
    }

    /// <summary>
    /// Core banking now holds a different overpayment on the loan (another payment came in, or part was reversed) before
    /// anyone proposed what to do: the case follows core banking. Once a treatment is proposed the amount is fixed; a
    /// difference then is settled by core banking's own refusal of a refund above what it holds.
    /// </summary>
    public Result Reassess(decimal amount, string? sourceTransactionReference, DateTime at)
    {
        if (Status != ExcessCaseStatus.Open || ExcessType != ExcessValueType.Overpayment)
            return Result.Failure($"Case {Reference} is {Status}; its amount is fixed.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount) return Result.Failure("An excess is for more than zero, in at most two decimal places.");
        if (amount == Amount && sourceTransactionReference == SourceTransactionReference) return Result.Success();
        Amount = amount;
        SourceTransactionReference = sourceTransactionReference ?? SourceTransactionReference;
        Version++;
        return Result.Success();
    }

    /// <summary>The approval came back returned, rejected or cancelled: the case is open again for a new proposal.</summary>
    public Result Withdraw(string reason, DateTime at)
    {
        if (Status != ExcessCaseStatus.TreatmentProposed) return Result.Failure($"Case {Reference} is {Status}.");
        ResolutionNote = reason;
        Treatment = null;
        ApprovalRequestId = null;
        Status = ExcessCaseStatus.Open;
        Version++;
        return Result.Success();
    }

    /// <summary>The gate found every stage approved on <paramref name="version"/>.</summary>
    public Result MarkApproved(int version, DateTime at)
    {
        if (Status != ExcessCaseStatus.TreatmentProposed) return Result.Failure($"Case {Reference} is {Status}, not waiting for approval.");
        ApprovalVersion = version;
        ApprovedAt = at;
        Status = ExcessCaseStatus.Approved;
        Version++;
        return Result.Success();
    }

    /// <summary>The refund is handed to the posting orchestrator: one posting for the case, never a second.</summary>
    public Result StartExecution(Guid instructionId, DateTime at)
    {
        if (PostingInstructionId == instructionId && Status == ExcessCaseStatus.Executing) return Result.Success();
        if (Status != ExcessCaseStatus.Approved) return Result.Failure($"Case {Reference} is {Status}, not approved.");
        if (PostingInstructionId is not null) return Result.Failure($"Case {Reference} already has posting {PostingInstructionId}.");
        PostingInstructionId = instructionId;
        Status = ExcessCaseStatus.Executing;
        Version++;
        return Result.Success();
    }

    /// <summary>
    /// The refund posting failed for good (refused, not posted): nothing reached the borrower. Its approval was used by that
    /// posting and cannot carry another, and core banking may now hold a different amount over, so the case goes back to
    /// open: it follows core banking's figure again and a retry is a fresh proposal, a fresh approval and a fresh posting.
    /// The failed attempt stays in the audit trail.
    /// </summary>
    public Result ExecutionFailed(string reason, DateTime at)
    {
        if (Status != ExcessCaseStatus.Executing) return Result.Failure($"Case {Reference} is {Status}.");
        ResolutionNote = reason;
        Treatment = null;
        ApprovalRequestId = null;
        ApprovalVersion = null;
        ApprovedAt = null;
        PostingInstructionId = null;
        ProposedByUserId = null;
        ProposedBy = null;
        ProposedAt = null;
        Status = ExcessCaseStatus.Open;
        Version++;
        return Result.Success();
    }

    /// <summary>
    /// The source a refund posting and its approval name: the case's reference for the first attempt, and a fresh one for
    /// each retry after a failed refund, so the retry is a new posting rather than the failed one found again.
    /// </summary>
    public string RefundSourceKey(int failedAttempts) => failedAttempts <= 0 ? Reference : $"{Reference}-R{failedAttempts + 1}";

    public Result Resolve(string note, DateTime at)
    {
        if (Status == ExcessCaseStatus.Resolved) return Result.Success();
        if (Status is not (ExcessCaseStatus.Approved or ExcessCaseStatus.Executing))
            return Result.Failure($"Case {Reference} is {Status}; it is resolved only once its treatment is approved and carried out.");
        ResolutionNote = note;
        ResolvedAt = at;
        Status = ExcessCaseStatus.Resolved;
        Version++;
        return Result.Success();
    }

    /// <summary>Core banking no longer holds the overpayment and nobody refunded it (a reversal took it off). Closed with
    /// the reason; nothing is paid.</summary>
    public Result Lapse(string note, DateTime at)
    {
        if (ExcessType != ExcessValueType.Overpayment || Status is not (ExcessCaseStatus.Open or ExcessCaseStatus.TreatmentProposed))
            return Result.Failure($"Case {Reference} is {Status}.");
        ResolutionNote = note;
        ResolvedAt = at;
        Status = ExcessCaseStatus.Resolved;
        Version++;
        return Result.Success();
    }
}
