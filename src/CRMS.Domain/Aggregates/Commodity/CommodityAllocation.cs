using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Commodity;

/// <summary>An itemised adjustment or deduction asked for on a valuation (VAL-006, VAL-007).</summary>
public sealed record CommodityValuationLineInput(CommodityValuationLineKind Kind, string Code, string Description, decimal Amount);

/// <summary>The figures of one valuation, worked out once.</summary>
public sealed record CommodityValuationFigures(decimal Tonnes, decimal PricePerTonne, decimal Gross, decimal Adjustments, decimal Deductions, decimal Net)
{
    /// <summary>
    /// Gross = tonnes × price (VAL-005); net = gross − adjustments − deductions (VAL-008). Decimal throughout,
    /// money rounded half to even to the kobo (VAL-009). Refused when a line is not money, or net falls below zero.
    /// </summary>
    public static Result<CommodityValuationFigures> Calculate(decimal tonnes, decimal pricePerTonne, IReadOnlyList<CommodityValuationLineInput> lines)
    {
        if (!CommodityMath.IsTonnes(tonnes))
            return Result.Failure<CommodityValuationFigures>("The quantity must be more than zero tonnes, to the kilogram.");
        if (pricePerTonne <= 0)
            return Result.Failure<CommodityValuationFigures>("There is no price to value the grain at.");
        foreach (var l in lines)
        {
            if (l.Amount <= 0 || decimal.Round(l.Amount, 2) != l.Amount)
                return Result.Failure<CommodityValuationFigures>($"The {l.Kind.ToString().ToLowerInvariant()} '{l.Code}' must be more than zero, to the kobo.");
            if (string.IsNullOrWhiteSpace(l.Code) || string.IsNullOrWhiteSpace(l.Description))
                return Result.Failure<CommodityValuationFigures>($"Every {l.Kind.ToString().ToLowerInvariant()} needs a code and a description.");
        }
        var gross = CommodityMath.Gross(tonnes, pricePerTonne);
        var adjustments = lines.Where(l => l.Kind == CommodityValuationLineKind.Adjustment).Sum(l => l.Amount);
        var deductions = lines.Where(l => l.Kind == CommodityValuationLineKind.Deduction).Sum(l => l.Amount);
        var net = gross - adjustments - deductions;
        if (net < 0)
            return Result.Failure<CommodityValuationFigures>($"Adjustments and deductions of {adjustments + deductions:N2} are more than the gross value of {gross:N2}.");
        return Result.Success(new CommodityValuationFigures(tonnes, pricePerTonne, gross, adjustments, deductions, net));
    }
}

/// <summary>
/// One route's share of a verified receipt (CRMS-LR-008 §7 to §9): the tonnes, the route, and the valuation
/// fixed when it was raised: the price version used, its price, the gross, each adjustment and deduction on
/// its own line, and the net. Stored once and never worked out again; a different price needs a new allocation.
/// <para>
/// Raised by an FC maker and approved by a different FC checker. Its tonnes are reserved on the receipt from
/// the moment it is raised, so two allocations can never claim the same tonnes (QCONS). Approving it moves no
/// money and changes no loan (VAL-010): a loan offset is posted only through the posting orchestrator, from its
/// own two-person approval, and the loan changes only when core banking confirms the posting.
/// </para>
/// </summary>
public class CommodityAllocation : AggregateRoot
{
    public Guid ReceiptId { get; private set; }
    public string ReceiptKey { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string OwnerPartyId { get; private set; } = string.Empty;
    public CommodityRoute Route { get; private set; }
    /// <summary>The portal's own allocation id, when it sent one: unique, so a repeat finds this row.</summary>
    public string? ExternalAllocationId { get; private set; }
    /// <summary>The loan a <see cref="CommodityRoute.LoanOffset"/> allocation repays; null for an ordinary sale.</summary>
    public Guid? FacilityId { get; private set; }
    public string? FacilityReference { get; private set; }

    public decimal Tonnes { get; private set; }
    public string Commodity { get; private set; } = string.Empty;
    public string Grade { get; private set; } = string.Empty;
    public Guid PriceVersionId { get; private set; }
    public int PriceVersion { get; private set; }
    public decimal PricePerTonne { get; private set; }
    public DateOnly PriceDate { get; private set; }
    public string PriceSource { get; private set; } = string.Empty;
    public string Currency { get; private set; } = CommodityMath.Currency;
    public decimal GrossValue { get; private set; }
    public decimal AdjustmentsTotal { get; private set; }
    public decimal DeductionsTotal { get; private set; }
    public decimal NetValue { get; private set; }
    public DateTime ValuedAt { get; private set; }
    /// <summary>The receipt's evidence version the valuation relied on.</summary>
    public int ReceiptEvidenceVersion { get; private set; }
    /// <summary>For a loan offset: what core banking said the loan owed at the last cap check, and when.</summary>
    public decimal? OutstandingAtCheck { get; private set; }
    public DateTime? OutstandingCheckedAt { get; private set; }

    public CommodityAllocationStatus Status { get; private set; }
    public Guid MakerUserId { get; private set; }
    public string MakerName { get; private set; } = string.Empty;
    public DateTime RaisedAt { get; private set; }
    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }
    public Guid? ReleaseRequestedByUserId { get; private set; }
    public string? ReleaseRequestedBy { get; private set; }
    public string? ReleaseReason { get; private set; }
    public DateTime? ReleasedAt { get; private set; }
    public string? SettlementReference { get; private set; }
    public DateTime? SettledAt { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;

    public int Revision { get; private set; }

    private readonly List<CommodityValuationLine> _lines = [];
    public IReadOnlyCollection<CommodityValuationLine> Lines => _lines.AsReadOnly();

    /// <summary>Pending, approved, or waiting for its release: its tonnes are held and, for an offset, its value claims the loan.</summary>
    public bool HoldsQuantity => Status is CommodityAllocationStatus.PendingApproval or CommodityAllocationStatus.Approved
        or CommodityAllocationStatus.ReleasePending or CommodityAllocationStatus.Settled;

    private CommodityAllocation() { }

    public static Result<CommodityAllocation> Raise(WarehouseReceiptVerification receipt, CommodityRoute route, decimal tonnes,
        CommodityPriceVersion price, IReadOnlyList<CommodityValuationLineInput> lines, Guid? facilityId, string? facilityReference,
        string? externalAllocationId, string correlationId, Guid makerUserId, string makerName, IEnumerable<string> makerRoles, DateTime at)
    {
        if (makerUserId == Guid.Empty)
            return Result.Failure<CommodityAllocation>("Sign in again to allocate grain.");
        if (!CommodityRoles.Holds(makerRoles, CommodityRoles.ValuationMakers))
            return Result.Failure<CommodityAllocation>("Only an FC maker can allocate grain and value it.");
        if (route == CommodityRoute.LoanOffset && facilityId is null)
            return Result.Failure<CommodityAllocation>("Name the loan the offset repays.");
        if (route == CommodityRoute.OrdinarySale && facilityId is not null)
            return Result.Failure<CommodityAllocation>("An ordinary sale repays no loan; leave the facility out.");
        if (price.Route != route || price.Commodity != receipt.Commodity || price.Grade != receipt.Grade || price.Programme != receipt.Programme)
            return Result.Failure<CommodityAllocation>($"Price version {price.Version} is for {price.Commodity} grade {price.Grade} {price.Route}, not this allocation.");
        var figures = CommodityValuationFigures.Calculate(tonnes, price.PricePerTonne, lines);
        if (figures.IsFailure) return Result.Failure<CommodityAllocation>(figures.Error);

        var a = new CommodityAllocation
        {
            ReceiptId = receipt.Id,
            ReceiptKey = receipt.ReceiptKey,
            Programme = receipt.Programme,
            OwnerPartyId = receipt.OwnerPartyId,
            Route = route,
            ExternalAllocationId = string.IsNullOrWhiteSpace(externalAllocationId) ? null : externalAllocationId.Trim(),
            FacilityId = facilityId,
            FacilityReference = facilityReference,
            Tonnes = tonnes,
            Commodity = receipt.Commodity,
            Grade = receipt.Grade!,
            PriceVersionId = price.Id,
            PriceVersion = price.Version,
            PricePerTonne = price.PricePerTonne,
            PriceDate = price.PriceDate,
            PriceSource = price.PriceSource,
            Currency = price.Currency,
            GrossValue = figures.Value.Gross,
            AdjustmentsTotal = figures.Value.Adjustments,
            DeductionsTotal = figures.Value.Deductions,
            NetValue = figures.Value.Net,
            ValuedAt = at,
            ReceiptEvidenceVersion = receipt.EvidenceVersion,
            Status = CommodityAllocationStatus.PendingApproval,
            MakerUserId = makerUserId,
            MakerName = makerName,
            RaisedAt = at,
            CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? $"alloc_{Guid.NewGuid():N}" : correlationId.Trim(),
            Revision = 1,
        };
        foreach (var l in lines)
            a._lines.Add(CommodityValuationLine.Create(a.Id, l));
        a.SetAuditInfo(makerName, isNew: true);
        return Result.Success(a);
    }

    public void RecordCapCheck(decimal outstanding, DateTime at)
    {
        OutstandingAtCheck = outstanding;
        OutstandingCheckedAt = at;
    }

    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> roles, string? note, DateTime at, int? expectedRevision = null)
    {
        var refused = CheckChecker(checkerUserId, roles, expectedRevision, "approve");
        if (refused is not null) return Result.Failure(refused);
        if (Status != CommodityAllocationStatus.PendingApproval)
            return Result.Failure("Only an allocation waiting for approval can be approved.");
        Status = CommodityAllocationStatus.Approved;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = at;
        DecisionNote = note?.Trim();
        Revision++;
        return Result.Success();
    }

    /// <summary>Turned down; the caller returns its tonnes to the receipt in the same save.</summary>
    public Result Reject(Guid checkerUserId, string checkerName, IEnumerable<string> roles, string reason, DateTime at, int? expectedRevision = null)
    {
        if (Status != CommodityAllocationStatus.PendingApproval)
            return Result.Failure("Only an allocation waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason for rejecting the allocation.");
        // The maker may withdraw their own; anyone else needs the checker role.
        if (checkerUserId != MakerUserId)
        {
            var refused = CheckChecker(checkerUserId, roles, expectedRevision, "reject");
            if (refused is not null) return Result.Failure(refused);
        }
        Status = CommodityAllocationStatus.Rejected;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = at;
        DecisionNote = reason.Trim();
        Revision++;
        return Result.Success();
    }

    public Result RequestRelease(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime at)
    {
        if (Status != CommodityAllocationStatus.Approved)
            return Result.Failure(Status == CommodityAllocationStatus.Settled
                ? "A settled allocation is never released; a correction goes through a reversal."
                : "Only an approved allocation can be released.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again to release an allocation.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.ValuationMakers))
            return Result.Failure("Only an FC maker can ask for an allocation to be released.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason for the release.");
        Status = CommodityAllocationStatus.ReleasePending;
        ReleaseRequestedByUserId = userId;
        ReleaseRequestedBy = userName;
        ReleaseReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    /// <summary>A second person confirms the release (the caller returns the tonnes) or turns it down.</summary>
    public Result DecideRelease(bool confirm, Guid userId, string userName, IEnumerable<string> roles, DateTime at, int? expectedRevision = null)
    {
        if (Status != CommodityAllocationStatus.ReleasePending)
            return Result.Failure("There is no release waiting for a decision on this allocation.");
        if (expectedRevision is { } r && r != Revision)
            return Result.Failure("The allocation has changed since you opened it. Reload and check it again.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again.");
        if (userId == ReleaseRequestedByUserId)
            return Result.Failure("The person who asked for the release cannot decide it. A second person must.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.ValuationCheckers))
            return Result.Failure("Only an FC checker can decide a release.");
        if (confirm)
        {
            Status = CommodityAllocationStatus.Released;
            ReleasedAt = at;
        }
        else
        {
            Status = CommodityAllocationStatus.Approved;
            ReleaseRequestedByUserId = null;
            ReleaseRequestedBy = null;
            ReleaseReason = null;
        }
        Revision++;
        return Result.Success();
    }

    /// <summary>
    /// The settlement was confirmed: for a loan offset, the posting orchestrator's confirmed posting (core banking
    /// shows it); for a sale, the cash settlement's reference. The tonnes stay allocated for good.
    /// </summary>
    public Result MarkSettled(string reference, DateTime at)
    {
        if (Status == CommodityAllocationStatus.Settled && SettlementReference == reference) return Result.Success();
        if (Status != CommodityAllocationStatus.Approved)
            return Result.Failure("Only an approved allocation can be settled.");
        if (string.IsNullOrWhiteSpace(reference)) return Result.Failure("Name the confirmed settlement.");
        Status = CommodityAllocationStatus.Settled;
        SettlementReference = reference.Trim();
        SettledAt = at;
        Revision++;
        return Result.Success();
    }

    private string? CheckChecker(Guid userId, IEnumerable<string> roles, int? expectedRevision, string verb)
    {
        if (expectedRevision is { } r && r != Revision)
            return "The allocation has changed since you opened it. Reload and check it again.";
        if (userId == Guid.Empty) return $"Sign in again to {verb} an allocation.";
        // On the user id alone (EWR-022): no role lets the maker check their own allocation.
        if (userId == MakerUserId) return $"The person who raised the allocation cannot {verb} it. A second person must.";
        if (!CommodityRoles.Holds(roles, CommodityRoles.ValuationCheckers)) return $"Only an FC checker can {verb} an allocation.";
        return null;
    }
}

/// <summary>One itemised adjustment or deduction on an allocation's valuation. Written with it, never changed.</summary>
public class CommodityValuationLine : Entity
{
    public Guid AllocationId { get; private set; }
    public CommodityValuationLineKind Kind { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }

    private CommodityValuationLine() { }

    internal static CommodityValuationLine Create(Guid allocationId, CommodityValuationLineInput input) => new()
    {
        AllocationId = allocationId,
        Kind = input.Kind,
        Code = CommodityMath.Normalise(input.Code),
        Description = input.Description.Trim(),
        Amount = input.Amount,
    };
}
