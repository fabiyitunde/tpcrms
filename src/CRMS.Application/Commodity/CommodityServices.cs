using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Commodity;

/// <summary>Settings for the receipt checks (configuration section Commodity).</summary>
public class CommoditySettings
{
    public const string SectionName = "Commodity";
    /// <summary>How long an exchange may take to answer a receipt check before it counts as unavailable.</summary>
    public int ExchangeTimeoutSeconds { get; set; } = 15;
    /// <summary>The storage container verification evidence is kept in.</summary>
    public string EvidenceContainer { get; set; } = "commodity-evidence";
}

/// <summary>
/// Raises the receipt and valuation exceptions (CRMS-LR-008 §15) into the one exception register the CRMS keeps
/// (ServicingReconciliationException). They are held against the receipt, not a loan (facility id empty, the
/// receipt key as reference), so a grain problem never holds an unrelated posting on the loan. One open
/// exception per receipt and type: finding it again counts it. Resolving one is the register's own two-person
/// step and never writes money.
/// </summary>
public class CommodityExceptionWriter
{
    public const string InternalControlOwner = "Internal Control";
    public const string FinancialControlOwner = "Financial Control";

    private readonly ILoanServicingRepository _servicing;

    public CommodityExceptionWriter(ILoanServicingRepository servicing) => _servicing = servicing;

    public static string SubjectKey(string receiptKey, ServicingExceptionType type) => $"EWR:{receiptKey}:{type}";

    public static ServicingExceptionType TypeOf(ReceiptFindingType f) => f switch
    {
        ReceiptFindingType.UnknownReceipt => ServicingExceptionType.ReceiptUnknown,
        ReceiptFindingType.DuplicateReceipt => ServicingExceptionType.ReceiptDuplicate,
        ReceiptFindingType.WrongOwner => ServicingExceptionType.ReceiptWrongOwner,
        ReceiptFindingType.WrongCommodity => ServicingExceptionType.ReceiptWrongCommodity,
        ReceiptFindingType.WrongWarehouse => ServicingExceptionType.ReceiptWrongWarehouse,
        ReceiptFindingType.WrongGrade => ServicingExceptionType.ReceiptWrongGrade,
        ReceiptFindingType.QuantityMismatch => ServicingExceptionType.ReceiptQuantityMismatch,
        ReceiptFindingType.ReceiptPledged => ServicingExceptionType.ReceiptPledged,
        ReceiptFindingType.ReceiptCancelled => ServicingExceptionType.ReceiptCancelled,
        ReceiptFindingType.ReceiptExpired => ServicingExceptionType.ReceiptExpired,
        ReceiptFindingType.ReceiptDisputed => ServicingExceptionType.ReceiptDisputed,
        ReceiptFindingType.ExchangeUnavailable => ServicingExceptionType.ExchangeUnavailable,
        ReceiptFindingType.InvalidProviderResponse => ServicingExceptionType.ExchangeInvalidResponse,
        ReceiptFindingType.SettlementQuantityConflict => ServicingExceptionType.CommoditySettlementQuantityConflict,
        _ => ServicingExceptionType.CommodityReconciliationMismatch,
    };

    private static ServicingExceptionSeverity SeverityOf(ServicingExceptionType t) => t switch
    {
        ServicingExceptionType.ReceiptUnknown or ServicingExceptionType.ReceiptDuplicate or ServicingExceptionType.ReceiptCancelled
            or ServicingExceptionType.ReceiptWrongCommodity or ServicingExceptionType.CommoditySettlementQuantityConflict
            or ServicingExceptionType.CommodityValuationDiscrepancy or ServicingExceptionType.CommodityReconciliationMismatch
            or ServicingExceptionType.CommodityWrongFacility => ServicingExceptionSeverity.High,
        ServicingExceptionType.ExchangeUnavailable => ServicingExceptionSeverity.Low,
        _ => ServicingExceptionSeverity.Medium,
    };

    private static string OwnerOf(ServicingExceptionType t) =>
        t is ServicingExceptionType.CommodityPriceMissing or ServicingExceptionType.CommodityPriceStale
            or ServicingExceptionType.CommodityValuationDiscrepancy or ServicingExceptionType.CommodityWrongFacility
            or ServicingExceptionType.CommoditySettlementQuantityConflict
            ? FinancialControlOwner : InternalControlOwner;

    public async Task RaiseAsync(WarehouseReceiptVerification receipt, IEnumerable<ReceiptFinding> findings, DateTime at, CancellationToken ct)
    {
        // One exception per receipt and type, so two findings of a type in one check are raised as one.
        foreach (var g in findings.GroupBy(f => TypeOf(f.Type)))
            await RaiseAsync(receipt, g.Key, Expected(receipt, g.First().Type), Actual(receipt, g.First().Type),
                string.Join(" ", g.Select(f => f.Message)), at, ct);
    }

    public async Task<ServicingReconciliationException> RaiseAsync(WarehouseReceiptVerification receipt, ServicingExceptionType type, string expected,
        string actual, string detail, DateTime at, CancellationToken ct)
    {
        var key = SubjectKey(receipt.ReceiptKey, type);
        var who = $"Receipt {receipt.ReceiptKey}, owner {receipt.OwnerPartyId}, {receipt.Commodity}, " +
                  $"{receipt.AcceptedTonnes ?? receipt.DeclaredTonnes:0.###} MT, {receipt.Status}";
        var open = (await _servicing.GetOpenExceptionsOfTypeAsync(type, ct))
            .FirstOrDefault(x => x.FacilityId == Guid.Empty && x.SubjectKey == key);
        if (open is not null)
        {
            open.SeenAgain(expected, actual, $"{detail} ({who})", SeverityOf(type), null, at);
            return open;
        }
        var x = ServicingReconciliationException.Open(Guid.Empty, receipt.ReceiptKey, type, SeverityOf(type), expected, actual,
            $"{detail} ({who})", null, at, OwnerOf(type), key);
        await _servicing.AddExceptionAsync(x, ct);
        return x;
    }

    private static string Expected(WarehouseReceiptVerification r, ReceiptFindingType t) => t switch
    {
        ReceiptFindingType.WrongCommodity => r.Commodity,
        ReceiptFindingType.WrongGrade => r.DeclaredGrade,
        ReceiptFindingType.WrongOwner => $"{r.OwnerPartyId} entitled",
        ReceiptFindingType.WrongWarehouse => r.ExpectedWarehouseCode ?? "",
        ReceiptFindingType.QuantityMismatch or ReceiptFindingType.SettlementQuantityConflict => $"{r.DeclaredTonnes:0.###} MT declared",
        _ => "Active, clear, entitled",
    };

    private static string Actual(WarehouseReceiptVerification r, ReceiptFindingType t) => t switch
    {
        ReceiptFindingType.WrongGrade => r.Grade ?? "",
        ReceiptFindingType.WrongWarehouse => r.WarehouseCode ?? "",
        ReceiptFindingType.QuantityMismatch => $"{r.AcceptedTonnes:0.###} MT accepted",
        ReceiptFindingType.SettlementQuantityConflict => $"{r.AllocatedTonnes:0.###} MT allocated of {r.AcceptedTonnes:0.###} MT",
        _ => $"{r.RegistryStatus}, {r.EncumbranceStatus}, owner {r.OwnershipStatus}",
    };
}

/// <summary>Why no price could value the grain.</summary>
public sealed record CommodityPriceLookup(CommodityPriceVersion? Price, ServicingExceptionType? Problem, string? Message)
{
    public bool Found => Price is not null && Problem is null;
}

/// <summary>Which approved price values grain on a day (VAL-001, VAL-003; EWR-014, EWR-015).</summary>
public static class CommodityPriceRules
{
    /// <param name="line">Every version of the price line.</param>
    /// <param name="named">The version the caller wants used, when it names one: it must still be in force.</param>
    public static CommodityPriceLookup InForce(IReadOnlyList<CommodityPriceVersion> line, DateOnly day, int maxAgeDays, Guid? named,
        string what)
    {
        CommodityPriceVersion? price;
        if (named is { } id)
        {
            price = line.FirstOrDefault(p => p.Id == id);
            if (price is null)
                return new(null, ServicingExceptionType.CommodityPriceMissing, $"Price version {id} is not a price for {what}.");
            if (!price.Covers(day))
                return new(null, ServicingExceptionType.CommodityPriceStale,
                    $"Price version {price.Version} for {what} is {(price.Status is CommodityPriceStatus.PendingApproval or CommodityPriceStatus.Rejected ? price.Status.ToString().ToLowerInvariant() : "no longer in force")} " +
                    $"on {day:dd MMM yyyy}{(price.EffectiveTo is { } to ? $" (it ended on {to:dd MMM yyyy})" : "")}. An expired price cannot value grain.");
        }
        else
        {
            price = line.Where(p => p.Covers(day)).OrderByDescending(p => p.Version).FirstOrDefault();
            if (price is null)
            {
                var ended = line.Where(p => p.Status is CommodityPriceStatus.Active or CommodityPriceStatus.Superseded)
                    .OrderByDescending(p => p.Version).FirstOrDefault();
                return ended is null
                    ? new(null, ServicingExceptionType.CommodityPriceMissing, $"There is no approved price for {what}. Nothing can be valued until FC approves one.")
                    : new(null, ServicingExceptionType.CommodityPriceStale,
                        $"The approved price for {what} (version {ended.Version}) does not cover {day:dd MMM yyyy}; it has expired. FC must approve a current one.");
            }
        }
        if (price.IsStale(day, maxAgeDays))
            return new(null, ServicingExceptionType.CommodityPriceStale,
                $"The price for {what} (version {price.Version}) was quoted on {price.PriceDate:dd MMM yyyy}, more than {maxAgeDays} days ago. FC must approve a fresh quote.");
        return new(price, null, null);
    }
}

/// <summary>How much a loan offset may be, from the loan as core banking holds it now (EWR-021).</summary>
public sealed record CommodityOffsetCapacity(decimal Outstanding, decimal ClaimedByOtherOffsets, decimal Maximum, string Basis, DateTime ReadAt);

/// <summary>
/// The debt a grain offset may not pass: what the loan owes now, read live from core banking (the agreed cap
/// basis, full outstanding by default), less what other unsettled offsets on the loan already claim. Never the
/// CRMS's own snapshot, and never a guess: when core banking cannot be read, there is no capacity.
/// </summary>
public class CommodityOffsetCap
{
    private readonly IFineractDirectService _cbs;
    private readonly ICommodityRepository _commodity;
    private readonly IServicingPolicy _policy;
    private readonly TimeProvider _clock;

    public CommodityOffsetCap(IFineractDirectService cbs, ICommodityRepository commodity, IServicingPolicy policy, TimeProvider? clock = null)
    {
        _cbs = cbs;
        _commodity = commodity;
        _policy = policy;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<Result<CommodityOffsetCapacity>> ReadAsync(CreditFacility facility, Guid? excludingAllocationId, CancellationToken ct)
    {
        if (facility.CbsLoanId is not { } loanId)
            return Result.Failure<CommodityOffsetCapacity>($"Facility {facility.FacilityReference} has no loan in core banking.");
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
            return Result.Failure<CommodityOffsetCapacity>($"Core banking could not be read, so what the loan owes is not known: {read.Error}");
        var s = read.Value.Loan.Summary;
        if (!read.Value.Loan.SummaryReported)
            return Result.Failure<CommodityOffsetCapacity>("Core banking gave no summary for the loan, so what it owes is not known.");
        var basis = await _policy.GetAsync<string>(ServicingPolicyKeys.CapBasis, ct);
        var owed = basis == "DueAndOverdue" ? s.TotalOverdue : s.TotalOutstanding;
        var claimed = (await _commodity.GetOpenOffsetAllocationsAsync(facility.Id, ct))
            .Where(a => a.Id != excludingAllocationId && a.Status != CommodityAllocationStatus.Settled)
            .Sum(a => a.NetValue);
        return Result.Success(new CommodityOffsetCapacity(owed, claimed, Math.Max(0, owed - claimed), basis, _clock.GetUtcNow().UtcDateTime));
    }
}

/// <summary>
/// The facility checks every loan offset and pledge makes (EWR-020, EWR-023): an open loan, of the receipt's
/// programme, whose borrower is the FAC that owns the grain.
/// </summary>
public static class CommodityFacilityRules
{
    public static string? OffsetRefusal(CreditFacility? facility, WarehouseReceiptVerification receipt)
    {
        if (facility is null)
            return "There is no such facility. The offset is refused.";
        if (facility.Status is not (CreditFacilityStatus.Booked or CreditFacilityStatus.Active) || facility.CbsLoanId is null)
            return $"Facility {facility.FacilityReference} is {facility.Status}, not an open loan. The offset is refused.";
        return Ownership(facility, receipt);
    }

    public static string? PledgeRefusal(CreditFacility? facility, WarehouseReceiptVerification receipt)
    {
        if (facility is null)
            return "There is no such facility.";
        if (facility.Status is CreditFacilityStatus.Cancelled or CreditFacilityStatus.BookingFailed or CreditFacilityStatus.Settled)
            return $"Facility {facility.FacilityReference} is {facility.Status}; it cannot take security.";
        return Ownership(facility, receipt);
    }

    private static string? Ownership(CreditFacility facility, WarehouseReceiptVerification receipt)
    {
        if (!string.Equals(facility.BorrowerPartyId?.Trim(), receipt.OwnerPartyId, StringComparison.Ordinal))
            return $"Facility {facility.FacilityReference} is not {receipt.OwnerPartyId}'s: grain can only repay or secure its own FAC's loan.";
        if (SwitchProgrammes.Of(facility) != SwitchProgrammes.Canonical(receipt.Programme))
            return $"Facility {facility.FacilityReference} is on programme {SwitchProgrammes.Of(facility)}, the receipt on {receipt.Programme}.";
        return null;
    }
}

/// <summary>Who may read receipts and valuations: the roles in <see cref="CommodityRoles.Viewers"/>, read from the database.</summary>
public static class CommodityAccess
{
    public static async Task<IReadOnlyList<string>> RolesAsync(IRoleRepository roles, Guid userId, CancellationToken ct) =>
        userId == Guid.Empty ? [] : (await roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();

    public const string NotAllowed = "Only Internal Control, Financial Control, risk management, GM Finance and audit can see warehouse receipts and valuations.";
}
