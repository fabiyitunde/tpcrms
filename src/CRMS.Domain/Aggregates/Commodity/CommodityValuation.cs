using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Commodity;

/// <summary>An itemised adjustment or deduction asked for on a valuation (VAL-006, VAL-007).</summary>
public sealed record CommodityValuationItemInput(CommodityValuationItemKind Kind, string Code, string Description, decimal Amount);

/// <summary>The figures of one valuation, worked out once.</summary>
public sealed record CommodityValuationFigures(decimal Tonnes, decimal PricePerTonne, decimal Gross, decimal Adjustments, decimal Deductions, decimal Net)
{
    /// <summary>
    /// Gross = tonnes × price (VAL-005); net = gross − adjustments − deductions (VAL-008). Decimal throughout,
    /// money rounded half to even to the kobo (VAL-009). Refused when a line is not money, or net falls below zero.
    /// </summary>
    public static Result<CommodityValuationFigures> Calculate(decimal tonnes, decimal pricePerTonne, IReadOnlyList<CommodityValuationItemInput> lines)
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
        var adjustments = lines.Where(l => l.Kind == CommodityValuationItemKind.Adjustment).Sum(l => l.Amount);
        var deductions = lines.Where(l => l.Kind == CommodityValuationItemKind.Deduction).Sum(l => l.Amount);
        var net = gross - adjustments - deductions;
        if (net < 0)
            return Result.Failure<CommodityValuationFigures>($"Adjustments and deductions of {adjustments + deductions:N2} are more than the gross value of {gross:N2}.");
        return Result.Success(new CommodityValuationFigures(tonnes, pricePerTonne, gross, adjustments, deductions, net));
    }
}

/// <summary>
/// The CRMS's valuation of one GMP allocation the portal sent (CRMS-LR-008 §7 to §9). The allocation itself is
/// <c>GrainAllocation</c> (CRMS-LR-007), named here by its id and the portal's allocation id; this record adds the
/// verified receipt it rests on and the value fixed when it was raised: the price version used, its price, the
/// gross, each adjustment and deduction on its own line, and the net. Stored once and never worked out again; a
/// different price needs a new valuation. It is not a second allocation register: the tonnes on each route stay
/// claimed in the LR-007 exclusivity register, and money is reserved on a loan only by the per-loan reservation
/// (RepaymentReservationService).
/// <para>
/// Raised by an FC maker and approved by a different FC checker. The tonnes it values are claimed on the receipt
/// from the moment it is raised, so the same physical tonnes can never be valued twice for competing routes (§7);
/// <see cref="LiveGrainAllocationId"/> is unique, so one allocation has one live valuation. Approving it moves no
/// money and changes no loan (VAL-010): a loan offset is posted only through the posting orchestrator, and the
/// loan changes only when core banking confirms the posting.
/// </para>
/// </summary>
public class CommodityValuation : AggregateRoot
{
    /// <summary>The LR-007 allocation (GrainAllocation.Id) this valuation is for.</summary>
    public Guid GrainAllocationId { get; private set; }
    /// <summary>The allocation id while the valuation is live (pending, approved, release pending, settled); null afterwards. Unique.</summary>
    public Guid? LiveGrainAllocationId { get; private set; }
    /// <summary>The portal's allocation id, as the portal knows the allocation.</summary>
    public string PortalAllocationId { get; private set; } = string.Empty;
    public Guid ReceiptId { get; private set; }
    public string ReceiptKey { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string OwnerPartyId { get; private set; } = string.Empty;
    public CommodityRoute Route { get; private set; }
    /// <summary>The loan a <see cref="CommodityRoute.LoanOffset"/> valuation is for; null for an ordinary sale.</summary>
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
    /// <summary>SHA-256 of the approved figures (<see cref="ComputeFingerprint"/>), set at approval. The grain offset keeps
    /// it, and the check before posting refuses a posting whose valuation no longer matches.</summary>
    public string? Fingerprint { get; private set; }

    public CommodityValuationStatus Status { get; private set; }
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

    private readonly List<CommodityValuationItem> _items = [];
    public IReadOnlyCollection<CommodityValuationItem> Items => _items.AsReadOnly();

    /// <summary>Pending, approved, waiting for its release, or settled: its tonnes stay claimed on the receipt.</summary>
    public bool HoldsQuantity => Status is CommodityValuationStatus.PendingApproval or CommodityValuationStatus.Approved
        or CommodityValuationStatus.ReleasePending or CommodityValuationStatus.Settled;

    private CommodityValuation() { }

    public static Result<CommodityValuation> Raise(WarehouseReceiptVerification receipt, Guid grainAllocationId, string portalAllocationId,
        CommodityRoute route, decimal tonnes, CommodityPriceVersion price, IReadOnlyList<CommodityValuationItemInput> lines, Guid? facilityId,
        string? facilityReference, string correlationId, Guid makerUserId, string makerName, IEnumerable<string> makerRoles, DateTime at)
    {
        if (makerUserId == Guid.Empty)
            return Result.Failure<CommodityValuation>("Sign in again to value grain.");
        if (!CommodityRoles.Holds(makerRoles, CommodityRoles.ValuationMakers))
            return Result.Failure<CommodityValuation>("Only an FC maker can value grain.");
        if (grainAllocationId == Guid.Empty || string.IsNullOrWhiteSpace(portalAllocationId))
            return Result.Failure<CommodityValuation>("Name the portal's allocation the valuation is for.");
        if (route == CommodityRoute.LoanOffset && facilityId is null)
            return Result.Failure<CommodityValuation>("Name the loan the offset is for.");
        if (route == CommodityRoute.OrdinarySale && facilityId is not null)
            return Result.Failure<CommodityValuation>("An ordinary sale repays no loan; leave the facility out.");
        if (receipt.Grade is null)
            return Result.Failure<CommodityValuation>("The receipt has no verified grade; only verified grain is valued.");
        if (price.Route != route || price.Commodity != receipt.Commodity || price.Grade != receipt.Grade || price.Programme != receipt.Programme)
            return Result.Failure<CommodityValuation>($"Price version {price.Version} is for {price.Commodity} grade {price.Grade} {price.Route}, not this valuation.");
        var figures = CommodityValuationFigures.Calculate(tonnes, price.PricePerTonne, lines);
        if (figures.IsFailure) return Result.Failure<CommodityValuation>(figures.Error);

        var v = new CommodityValuation
        {
            GrainAllocationId = grainAllocationId,
            LiveGrainAllocationId = grainAllocationId,
            PortalAllocationId = portalAllocationId.Trim(),
            ReceiptId = receipt.Id,
            ReceiptKey = receipt.ReceiptKey,
            Programme = receipt.Programme,
            OwnerPartyId = receipt.OwnerPartyId,
            Route = route,
            FacilityId = facilityId,
            FacilityReference = facilityReference,
            Tonnes = tonnes,
            Commodity = receipt.Commodity,
            Grade = receipt.Grade,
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
            Status = CommodityValuationStatus.PendingApproval,
            MakerUserId = makerUserId,
            MakerName = makerName,
            RaisedAt = at,
            CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? $"val_{Guid.NewGuid():N}" : correlationId.Trim(),
            Revision = 1,
        };
        foreach (var l in lines)
            v._items.Add(CommodityValuationItem.Create(v.Id, l));
        v.SetAuditInfo(makerName, isNew: true);
        return Result.Success(v);
    }

    /// <summary>Whether the same valuation request was sent again (same receipt, route and tonnes for the same allocation).</summary>
    public bool IsSameRequest(Guid receiptId, CommodityRoute route, decimal tonnes) =>
        ReceiptId == receiptId && Route == route && Tonnes == tonnes;

    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> roles, string? note, DateTime at, int? expectedRevision = null)
    {
        var refused = CheckChecker(checkerUserId, roles, expectedRevision, "approve");
        if (refused is not null) return Result.Failure(refused);
        if (Status != CommodityValuationStatus.PendingApproval)
            return Result.Failure("Only a valuation waiting for approval can be approved.");
        Status = CommodityValuationStatus.Approved;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = at;
        DecisionNote = note?.Trim();
        Fingerprint = ComputeFingerprint();
        Revision++;
        return Result.Success();
    }

    /// <summary>Turned down; the caller returns its tonnes to the receipt in the same save.</summary>
    public Result Reject(Guid checkerUserId, string checkerName, IEnumerable<string> roles, string reason, DateTime at, int? expectedRevision = null)
    {
        if (Status != CommodityValuationStatus.PendingApproval)
            return Result.Failure("Only a valuation waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason for rejecting the valuation.");
        // The maker may withdraw their own; anyone else needs the checker role.
        if (checkerUserId != MakerUserId)
        {
            var refused = CheckChecker(checkerUserId, roles, expectedRevision, "reject");
            if (refused is not null) return Result.Failure(refused);
        }
        Status = CommodityValuationStatus.Rejected;
        LiveGrainAllocationId = null;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = at;
        DecisionNote = reason.Trim();
        Revision++;
        return Result.Success();
    }

    public Result RequestRelease(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime at)
    {
        if (Status != CommodityValuationStatus.Approved)
            return Result.Failure(Status == CommodityValuationStatus.Settled
                ? "A settled valuation is never released; a correction goes through a reversal."
                : "Only an approved valuation can be released.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again to release a valuation.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.ValuationMakers))
            return Result.Failure("Only an FC maker can ask for a valuation to be released.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason for the release.");
        Status = CommodityValuationStatus.ReleasePending;
        ReleaseRequestedByUserId = userId;
        ReleaseRequestedBy = userName;
        ReleaseReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    /// <summary>A second person confirms the release (the caller returns the tonnes) or turns it down.</summary>
    public Result DecideRelease(bool confirm, Guid userId, string userName, IEnumerable<string> roles, DateTime at, int? expectedRevision = null)
    {
        if (Status != CommodityValuationStatus.ReleasePending)
            return Result.Failure("There is no release waiting for a decision on this valuation.");
        if (expectedRevision is { } r && r != Revision)
            return Result.Failure("The valuation has changed since you opened it. Reload and check it again.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again.");
        if (userId == ReleaseRequestedByUserId)
            return Result.Failure("The person who asked for the release cannot decide it. A second person must.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.ValuationCheckers))
            return Result.Failure("Only an FC checker can decide a release.");
        if (confirm)
        {
            Status = CommodityValuationStatus.Released;
            LiveGrainAllocationId = null;
            ReleasedAt = at;
        }
        else
        {
            Status = CommodityValuationStatus.Approved;
            ReleaseRequestedByUserId = null;
            ReleaseRequestedBy = null;
            ReleaseReason = null;
        }
        Revision++;
        return Result.Success();
    }

    /// <summary>
    /// The settlement was confirmed: for a loan offset, core banking's confirmed posting (read back); for a sale, the
    /// portal's cash settlement reference. The tonnes stay claimed for good.
    /// </summary>
    public Result MarkSettled(string reference, DateTime at)
    {
        if (Status == CommodityValuationStatus.Settled && SettlementReference == reference?.Trim()) return Result.Success();
        if (Status != CommodityValuationStatus.Approved)
            return Result.Failure("Only an approved valuation can be settled.");
        if (string.IsNullOrWhiteSpace(reference)) return Result.Failure("Name the confirmed settlement.");
        Status = CommodityValuationStatus.Settled;
        SettlementReference = reference.Trim();
        SettledAt = at;
        Revision++;
        return Result.Success();
    }

    /// <summary>
    /// SHA-256 (lower-case hex) of everything the value rests on: the allocation, receipt, route, loan, tonnes, the
    /// price version and price, each line and the net. A change to any of them changes the fingerprint.
    /// </summary>
    public string ComputeFingerprint()
    {
        var sb = new StringBuilder();
        void Add(object? v) => sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)).Append('|');
        Add(GrainAllocationId); Add(PortalAllocationId); Add(ReceiptKey); Add(Route); Add(FacilityId);
        Add(Tonnes.ToString("0.000", CultureInfo.InvariantCulture)); Add(Commodity); Add(Grade); Add(PriceVersionId); Add(PriceVersion);
        Add(PricePerTonne.ToString("0.00", CultureInfo.InvariantCulture)); Add(Currency); Add(GrossValue.ToString("0.00", CultureInfo.InvariantCulture));
        foreach (var i in _items.OrderBy(i => i.Kind).ThenBy(i => i.Code, StringComparer.Ordinal))
        {
            Add(i.Kind); Add(i.Code); Add(i.Amount.ToString("0.00", CultureInfo.InvariantCulture));
        }
        Add(NetValue.ToString("0.00", CultureInfo.InvariantCulture));
        Add(ReceiptEvidenceVersion);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private string? CheckChecker(Guid userId, IEnumerable<string> roles, int? expectedRevision, string verb)
    {
        if (expectedRevision is { } r && r != Revision)
            return "The valuation has changed since you opened it. Reload and check it again.";
        if (userId == Guid.Empty) return $"Sign in again to {verb} a valuation.";
        // On the user id alone (EWR-022): no role lets the maker check their own valuation.
        if (userId == MakerUserId) return $"The person who raised the valuation cannot {verb} it. A second person must.";
        if (!CommodityRoles.Holds(roles, CommodityRoles.ValuationCheckers)) return $"Only an FC checker can {verb} a valuation.";
        return null;
    }
}

/// <summary>One itemised adjustment or deduction on a valuation. Written with it, never changed.</summary>
public class CommodityValuationItem : Entity
{
    public Guid ValuationId { get; private set; }
    public CommodityValuationItemKind Kind { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }

    private CommodityValuationItem() { }

    internal static CommodityValuationItem Create(Guid valuationId, CommodityValuationItemInput input) => new()
    {
        ValuationId = valuationId,
        Kind = input.Kind,
        Code = CommodityMath.Normalise(input.Code),
        Description = input.Description.Trim(),
        Amount = input.Amount,
    };
}
