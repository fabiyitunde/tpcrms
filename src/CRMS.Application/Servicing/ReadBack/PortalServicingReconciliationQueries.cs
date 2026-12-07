using System.Text;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

// LR-006 read operations L6-OP07 (GetRepaymentAllocation) and L6-OP08 (GetReconciliationStatus) for the
// RH-SHF portal. Same rules as the other portal reads: one FAC sees only its own booked loans, and
// everything comes from the CRMS's last read of core banking, never from a fresh call on the portal's
// behalf.

/// <summary>
/// How one repayment core banking posted was split (L6-OP07): what it paid toward principal, interest,
/// fees and penalties, what core banking holds unapplied as overpayment, and where the money came from.
/// A live repayment is shown as it stands now, after any replay; a reversed one as it was posted, flagged.
/// </summary>
public record PortalRepaymentAllocationDto(
    string FacilityReference,
    string Currency,
    long CbsTransactionId,
    string? EventId,
    string? ExternalId,
    DateOnly ValueDate,
    DateOnly? PostingDate,
    string PostingStatus,
    decimal Received,
    decimal Applied,
    decimal Unapplied,
    decimal Principal,
    decimal Interest,
    decimal Fees,
    decimal Penalties,
    string Source,
    string Channel,
    string? PaymentType,
    bool Reversed,
    DateTime? ReversalSeenAt,
    int Adjustments,
    DateTime FirstSeenAt,
    DateTime? AsOf);

/// <summary>One open difference between the CRMS's record and core banking's, as the portal may see it:
/// what kind, how serious, the figure each side holds and when it was first found. Staff notes are not
/// included.</summary>
public record PortalReconciliationExceptionDto(
    string Type,
    string Severity,
    string Expected,
    string Actual,
    DateTime OpenedAt,
    DateTime LastSeenAt);

/// <summary>
/// Whether the CRMS's record of the loan agrees with core banking's (L6-OP08): CLEAN, MISMATCH, STALE or
/// UNAVAILABLE, as of the last read, with the projection version, the transaction watermark and the
/// differences still open.
/// </summary>
public record PortalReconciliationDto(
    string FacilityReference,
    string ReconciliationStatus,
    bool IsStale,
    int FreshnessHours,
    DateTime? AsOf,
    int? ProjectionVersion,
    long? Watermark,
    int OpenExceptionCount,
    IReadOnlyList<PortalReconciliationExceptionDto> OpenExceptions);

/// <param name="EventId">Core banking's transaction id, or the eventId of the REPAYMENT_CONFIRMED (or
/// REPAYMENT_REVERSED) update the portal was sent for it.</param>
public record GetPortalRepaymentAllocationQuery(PortalServicingRequest Request, string EventId)
    : IRequest<PortalServicingResult<PortalRepaymentAllocationDto>>;

public record GetPortalReconciliationQuery(PortalServicingRequest Request) : IRequest<PortalServicingResult<PortalReconciliationDto>>;

public class GetPortalRepaymentAllocationHandler
    : IRequestHandler<GetPortalRepaymentAllocationQuery, PortalServicingResult<PortalRepaymentAllocationDto>>
{
    public const string RepaymentNotFoundMessage = "No repayment with that id was found on this loan.";

    private readonly PortalFacilityResolver _resolver;
    private readonly ILoanServicingRepository _repo;

    public GetPortalRepaymentAllocationHandler(PortalFacilityResolver resolver, ILoanServicingRepository repo)
    {
        _resolver = resolver;
        _repo = repo;
    }

    public async Task<PortalServicingResult<PortalRepaymentAllocationDto>> Handle(GetPortalRepaymentAllocationQuery query, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(query.Request, ct);
        if (f is null)
            return PortalServicingResult<PortalRepaymentAllocationDto>.No(refusal!.Value, message!);

        var portalEvents = await _repo.GetPortalEventsAsync(f.Id, ct);
        var transactionId = TransactionIdOf(query.EventId, f.Id, portalEvents);
        if (transactionId is null)
            return PortalServicingResult<PortalRepaymentAllocationDto>.No(PortalServicingRefusal.NotFound, RepaymentNotFoundMessage);

        var events = await _repo.GetEventsAsync(f.Id, ct);
        var rows = events.Where(e => e.CbsTransactionId == transactionId).OrderBy(e => e.Revision).ToList();
        var original = rows.FirstOrDefault(e => e.Revision == 0);
        // Only a repayment has an allocation; a disbursement or a charge is not found here.
        if (original is null || !FineractLoanTransaction.IsPaymentType(original.CbsTypeId))
            return PortalServicingResult<PortalRepaymentAllocationDto>.No(PortalServicingRefusal.NotFound, RepaymentNotFoundMessage);

        var split = original.IsReversed
            ? LoanEventLedger.Net(rows.Where(r => r.EventType != LoanFinancialEventType.Reversal))
            : LoanEventLedger.Net(rows);
        var reversal = rows.FirstOrDefault(r => r.EventType == LoanFinancialEventType.Reversal);
        var confirmed = portalEvents.FirstOrDefault(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed
            && e.DedupKey == ServicingPortalEventWriter.RepaymentConfirmedKey(f.Id, original.CbsTransactionId));
        var latest = await _repo.GetLatestProjectionAsync(f.Id, ct);

        return PortalServicingResult<PortalRepaymentAllocationDto>.Ok(new PortalRepaymentAllocationDto(
            f.FacilityReference, original.Currency, original.CbsTransactionId, confirmed?.EventId, original.ExternalId,
            original.ValueDate, original.PostingDate,
            original.IsReversed ? "REVERSED" : original.ConfirmationStatus.ToString().ToUpperInvariant(),
            split.Amount, split.Applied, split.Overpayment, split.Principal, split.Interest, split.Fees, split.Penalties,
            ServicingPortalVocabulary.Source(original.Channel), ServicingPortalVocabulary.Channel(original.Channel),
            original.PaymentType, original.IsReversed, reversal?.FirstSeenAt,
            rows.Count(r => r.EventType == LoanFinancialEventType.RepaymentAdjustment), original.FirstSeenAt, latest?.AsOf));
    }

    /// <summary>The core banking transaction an id names: a transaction id as given, or the transaction a
    /// repayment update the portal was sent is about. Null when it names neither on this facility.</summary>
    public static long? TransactionIdOf(string? id, Guid facilityId, IEnumerable<ServicingPortalEvent> portalEvents)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var trimmed = id.Trim();
        if (long.TryParse(trimmed, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var tx))
            return tx;

        var sent = portalEvents.FirstOrDefault(e => e.FacilityId == facilityId
            && string.Equals(e.EventId, trimmed, StringComparison.Ordinal)
            && e.EventType is RhshfCallbackEventType.RepaymentConfirmed or RhshfCallbackEventType.RepaymentReversed);
        if (sent is null)
            return null;
        // RC:{facility}:{transaction} or RR:{facility}:{transaction}
        var last = sent.DedupKey.LastIndexOf(':');
        return last >= 0 && long.TryParse(sent.DedupKey[(last + 1)..], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var fromKey) ? fromKey : null;
    }
}

public class GetPortalReconciliationHandler : IRequestHandler<GetPortalReconciliationQuery, PortalServicingResult<PortalReconciliationDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly ILoanServicingRepository _repo;
    private readonly IServicingPolicy? _policy;

    public GetPortalReconciliationHandler(PortalFacilityResolver resolver, ILoanServicingRepository repo, IServicingPolicy? policy = null)
    {
        _resolver = resolver;
        _repo = repo;
        _policy = policy;
    }

    public async Task<PortalServicingResult<PortalReconciliationDto>> Handle(GetPortalReconciliationQuery query, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(query.Request, ct);
        if (f is null)
            return PortalServicingResult<PortalReconciliationDto>.No(refusal!.Value, message!);

        var hours = await GetRepaymentsViewHandler.FreshnessHoursAsync(_policy, ct);
        var latest = await _repo.GetLatestProjectionAsync(f.Id, ct);
        var open = (await _repo.GetExceptionsAsync(f.Id, ct))
            .Where(x => x.Status == ServicingExceptionStatus.Open)
            .OrderByDescending(x => x.Severity).ThenBy(x => x.FirstSeenAt)
            .Select(x => new PortalReconciliationExceptionDto(Code(x.ExceptionType.ToString()), x.Severity.ToString().ToUpperInvariant(),
                x.Expected, x.Actual, x.FirstSeenAt, x.LastSeenAt))
            .ToList();

        ServicingReconciliationStatus status;
        bool stale;
        if (latest is null || !latest.IsAvailable)
        {
            status = ServicingReconciliationStatus.Unavailable;
            stale = true;
        }
        else
        {
            stale = GetRepaymentsViewHandler.IsStale(latest.AsOf, hours, DateTime.UtcNow);
            status = stale ? ServicingReconciliationStatus.Stale : latest.ReconciliationStatus;
        }

        return PortalServicingResult<PortalReconciliationDto>.Ok(new PortalReconciliationDto(
            f.FacilityReference, ServicingPortalVocabulary.Status(status), stale, hours, latest?.AsOf, latest?.ProjectionVersion,
            latest?.LastCbsTransactionId, open.Count, open));
    }

    /// <summary>DrawnPrincipalMismatch becomes DRAWN_PRINCIPAL_MISMATCH, the portal's style for codes.</summary>
    public static string Code(string name)
    {
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
                sb.Append('_');
            sb.Append(char.ToUpperInvariant(name[i]));
        }
        return sb.ToString();
    }
}
