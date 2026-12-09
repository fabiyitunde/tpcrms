using System.Text.Json.Serialization;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

// LR-006 read operations for the RH-SHF portal (L6-OP01/02/03/04/05/06): a case's facility, its
// schedule and the schedule's earlier versions, its balance, and its repayments. Every answer is the
// CRMS's mirror of core banking, with the as-of time it was read; none reads core banking on the
// portal's behalf. Scoped to one FAC: the portal names the FAC it is asking for, and a case that is
// not that FAC's, or not an RH-SHF case, is answered as not found.

/// <summary>Why a portal read could not be answered.</summary>
public enum PortalServicingRefusal
{
    NotFound,
    NotEnabled,
    /// <summary>The request is malformed (a write from the portal).</summary>
    Invalid,
    /// <summary>The portal's id was already used with other content (a write from the portal).</summary>
    Conflict,
}

public sealed record PortalServicingResult<T>(T? Data, PortalServicingRefusal? Refusal, string? Message)
{
    public static PortalServicingResult<T> Ok(T data) => new(data, null, null);
    public static PortalServicingResult<T> No(PortalServicingRefusal refusal, string message) => new(default, refusal, message);
    public static PortalServicingResult<T> Invalid(string message) => new(default, PortalServicingRefusal.Invalid, message);
    public static PortalServicingResult<T> Conflict(string message) => new(default, PortalServicingRefusal.Conflict, message);
}

/// <summary>The facility a case was booked as, for the portal.</summary>
public record PortalFacilityDto(
    Guid FacilityId,
    string FacilityReference,
    string CaseReference,
    int Cycle,
    string? Programme,
    string? Season,
    string? FacId,
    string ParticipantType,
    string Status,
    int Version,
    string Currency,
    decimal ApprovedAmount,
    decimal FacilityLimit,
    decimal? BookedPrincipal,
    decimal? DrawnPrincipal,
    string? LoanAccountNumber,
    string? RepaymentAccountMasked,
    DateOnly? BookingDate,
    DateOnly? DisbursementDate,
    /// <summary>The product and version the loan was booked on (CRMS-LR-002 CP-24); omitted for a facility
    /// booked before product versions were switched on.</summary>
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ProductCode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? ProductVersion = null,
    /// <summary>A historical loan (CRMS-LR-015): whether its opening balance is still under certification or certified, and
    /// when. Omitted for a loan the CRMS booked itself.</summary>
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] PortalOpeningStatusDto? OpeningBalance = null);

/// <summary>
/// Where a historical loan's opening balance stands (CRMS-LR-015, LR-016 FAC-R009). UNDER_CERTIFICATION: IC and FC have not
/// certified it, so <c>final</c> is false and no figure is to be shown as final. CERTIFIED: certified on
/// <c>certifiedOn</c>, as at <c>cutoverDate</c>.
/// </summary>
public record PortalOpeningStatusDto(string Status, bool Final, DateOnly? CertifiedOn, DateOnly? CutoverDate)
{
    public static PortalOpeningStatusDto? Of(CreditFacility f) => f.OpeningStanding switch
    {
        FacilityOpeningBalanceStatus.UnderCertification => new("UNDER_CERTIFICATION", false, null, null),
        FacilityOpeningBalanceStatus.Certified => new("CERTIFIED", true,
            f.OpeningBalanceCertifiedAt is { } at ? CreditFacility.BankDate(at) : null, f.OpeningBalanceCutoverDate),
        _ => null,
    };

    public const string UnderCertificationMessage =
        "The opening balance of this loan is under certification. These figures are provisional, not final.";
}

/// <summary>One instalment as core banking scheduled it.</summary>
public record PortalScheduleRowDto(
    int Period,
    DateOnly FromDate,
    DateOnly DueDate,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal FeesDue,
    decimal PenaltiesDue,
    decimal TotalDue,
    decimal TotalPaid,
    decimal TotalOutstanding,
    bool Complete,
    /// <summary>Principal owed at the start of the line, and after it (CRMS-LR-004 SCOPE-4). Set when the
    /// schedule is served from recorded schedule versions (ScheduleVersionsEnabled); null before.</summary>
    decimal? OpeningPrincipal = null,
    decimal? ClosingPrincipal = null,
    /// <summary>Principal still to repay after this instalment, by the schedule. Only while ServicingPortalLifecycleUpdates is on.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? OutstandingScheduledPrincipal = null);

/// <summary>
/// The schedule core banking holds for the loan. Available is false, with no rows, when core banking
/// has never been read for it; the portal must not work a schedule out for itself.
/// </summary>
public record PortalScheduleDto(
    string FacilityReference,
    bool Available,
    string? Message,
    int? ScheduleVersion,
    string? ScheduleHash,
    DateTime? AsOf,
    int? ProjectionVersion,
    string ReconciliationStatus,
    bool IsStale,
    string Currency,
    IReadOnlyList<PortalScheduleRowDto> Periods,
    /// <summary>The terms core banking built the schedule on: principal basis, interest method and annual rate,
    /// frequency, tenor and grace (CRMS-LR-006 section 6). Only while ServicingPortalLifecycleUpdates is on.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ServicingScheduleTerms? Terms = null,
    /// <summary>ACTIVE for the version in force. Only while ServicingPortalLifecycleUpdates is on.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScheduleStatus = null);

/// <summary>One version of the schedule: a change to its dates or amounts due, in the order core banking
/// made them. Payments against a schedule do not make a new version.</summary>
public record PortalScheduleVersionDto(
    int ScheduleVersion,
    string ScheduleHash,
    DateTime FirstSeenAt,
    DateTime LastSeenAt,
    int FromProjectionVersion,
    int ToProjectionVersion,
    IReadOnlyList<PortalScheduleRowDto> Periods,
    /// <summary>ACTIVE or SUPERSEDED, and how the version was recorded (BOOKING, CORE_BANKING_READ,
    /// RESCHEDULE, ADOPTED), when served from schedule versions; the projection versions are then 0.</summary>
    string? Status = null,
    string? Source = null);

public record PortalScheduleHistoryDto(string FacilityReference, string Currency, IReadOnlyList<PortalScheduleVersionDto> Versions);

/// <summary>
/// The loan's balance as core banking last gave it. When Available is false every figure is null: core
/// banking could not be read, and no figure is better than a wrong one. ReconciliationStatus is STALE
/// when the figures are older than the bank's freshness limit (FreshnessHours).
/// </summary>
public record PortalBalanceDto(
    string FacilityReference,
    bool Available,
    string? Message,
    string ReconciliationStatus,
    bool IsStale,
    int FreshnessHours,
    DateTime? AsOf,
    int? ProjectionVersion,
    long? Watermark,
    string Currency,
    decimal? ApprovedPrincipal,
    decimal? DrawnPrincipal,
    decimal? OutstandingPrincipal,
    decimal? OutstandingInterest,
    decimal? OutstandingFees,
    decimal? OutstandingPenalties,
    decimal? TotalOutstanding,
    decimal? DueNow,
    decimal? Overdue,
    int? DaysInArrears,
    decimal? OverpaidCredit,
    decimal? ConfirmedRepaymentsTotal,
    DateOnly? NextDueDate,
    decimal? NextDueAmount,
    DateOnly? MaturityDate,
    DateTime? LastAvailableAsOf,
    /// <summary>Undrawn, accrued and unpaid interest, charges, unapplied funds, reversed repayments, the part not
    /// yet due, settlement status and when the loan last reconciled. Only while the ServicingPortalBalanceTotals
    /// switch is on; omitted otherwise.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalBalanceTotals? Totals = null,
    /// <summary>A historical loan (CRMS-LR-015): its opening balance's certification. While UNDER_CERTIFICATION the figures are
    /// provisional, never final. Omitted for a loan the CRMS booked itself.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalOpeningStatusDto? OpeningBalance = null);

/// <summary>One repayment core banking posted, with what it settled. A reversed one stays in the list,
/// marked, with its amounts as originally posted.</summary>
public record PortalRepaymentDto(
    long CbsTransactionId,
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
    DateTime? ReversalSeenAt);

public record PortalRepaymentHistoryDto(
    string FacilityReference,
    string Currency,
    DateTime? AsOf,
    string ReconciliationStatus,
    IReadOnlyList<PortalRepaymentDto> Repayments);

/// <param name="Reference">The case reference.</param>
/// <param name="FacId">The FAC the portal is asking for; it must be the case's FAC.</param>
/// <param name="Cycle">Which cycle's facility; the latest when not given.</param>
public record PortalServicingRequest(string Reference, string FacId, int? Cycle = null);

public record GetPortalFacilityQuery(PortalServicingRequest Request) : IRequest<PortalServicingResult<PortalFacilityDto>>;
public record GetPortalScheduleQuery(PortalServicingRequest Request) : IRequest<PortalServicingResult<PortalScheduleDto>>;
public record GetPortalScheduleHistoryQuery(PortalServicingRequest Request) : IRequest<PortalServicingResult<PortalScheduleHistoryDto>>;
public record GetPortalBalanceQuery(PortalServicingRequest Request) : IRequest<PortalServicingResult<PortalBalanceDto>>;
public record GetPortalRepaymentsQuery(PortalServicingRequest Request) : IRequest<PortalServicingResult<PortalRepaymentHistoryDto>>;

/// <summary>Finds the facility a portal read is about, and refuses anything the asking FAC may not see.</summary>
public class PortalFacilityResolver
{
    public const string NotFoundMessage = "No booked loan was found for this case and FAC.";
    public const string NotEnabledMessage = "Loan servicing information is not available for this programme yet.";

    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;

    public PortalFacilityResolver(ICreditFacilityRepository facilities, IFinancialSwitches switches)
    {
        _facilities = facilities;
        _switches = switches;
    }

    /// <summary>Whether a portal-contract switch is on for this facility's programme and product.</summary>
    public Task<bool> SwitchOnAsync(string name, CreditFacility facility, CancellationToken ct) =>
        _switches.IsOnAsync(name, SwitchProgrammes.Of(facility), facility.ProductCode, ct);

    /// <summary>Whether the switch is on or in shadow for this facility (CRMS-LR-020 phase 1): only for a flow that ends at the posting
    /// orchestrator, which in shadow records what it would post and sends nothing.</summary>
    public Task<bool> SwitchOnOrShadowAsync(string name, CreditFacility facility, CancellationToken ct) =>
        _switches.IsOnOrShadowAsync(name, SwitchProgrammes.Of(facility), facility.ProductCode, ct);

    public async Task<(CreditFacility? Facility, PortalServicingRefusal? Refusal, string? Message)> ResolveAsync(
        PortalServicingRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reference) || string.IsNullOrWhiteSpace(request.FacId))
            return (null, PortalServicingRefusal.NotFound, NotFoundMessage);

        // Only RH-SHF facilities, and only the asking FAC's. A case that does not exist, another FAC's case
        // and a case on another track all get the same answer, so the portal learns nothing about cases
        // it may not see (LR-006 L6-SEC, INV-09).
        var all = await _facilities.GetAllBySourceReferenceAsync(FacilityTrack.Rhshf, request.Reference.Trim(), ct);
        var facility = request.Cycle is { } cycle ? all.FirstOrDefault(f => f.Cycle == cycle) : all.FirstOrDefault();
        // Booked means core banking holds the loan; an approved offer is never shown as a facility (INT-002).
        if (facility is null || facility.Track != FacilityTrack.Rhshf || facility.CbsLoanId is null
            || string.IsNullOrWhiteSpace(facility.BorrowerPartyId)
            || !string.Equals(facility.BorrowerPartyId.Trim(), request.FacId.Trim(), StringComparison.OrdinalIgnoreCase))
            return (null, PortalServicingRefusal.NotFound, NotFoundMessage);

        if (!await _switches.IsOnAsync(FinancialSwitchNames.ServicingReadBackEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return (null, PortalServicingRefusal.NotEnabled, NotEnabledMessage);

        return (facility, null, null);
    }
}

public class GetPortalFacilityHandler : IRequestHandler<GetPortalFacilityQuery, PortalServicingResult<PortalFacilityDto>>
{
    private readonly PortalFacilityResolver _resolver;

    public GetPortalFacilityHandler(PortalFacilityResolver resolver) => _resolver = resolver;

    public async Task<PortalServicingResult<PortalFacilityDto>> Handle(GetPortalFacilityQuery query, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(query.Request, ct);
        if (f is null)
            return PortalServicingResult<PortalFacilityDto>.No(refusal!.Value, message!);
        return PortalServicingResult<PortalFacilityDto>.Ok(new PortalFacilityDto(
            f.Id, f.FacilityReference, f.SourceReference, f.Cycle, f.Programme, f.Season, f.BorrowerPartyId,
            ServicingPortalVocabulary.ParticipantType(f.BorrowerType), f.Status.ToString(), f.Version, f.Currency, f.ApprovedAmount,
            f.FacilityLimit, f.BookedPrincipal, f.DrawnPrincipal, f.CbsLoanAccountNumber, f.RepaymentAccountNumberMasked,
            f.BookingDate, f.DisbursementDate,
            f.ProductVersionNumber is null ? null : f.ProductCode, f.ProductVersionNumber, PortalOpeningStatusDto.Of(f)));
    }
}

public class GetPortalScheduleHandler : IRequestHandler<GetPortalScheduleQuery, PortalServicingResult<PortalScheduleDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly ILoanServicingRepository _repo;
    private readonly IServicingPolicy? _policy;
    private readonly IScheduleVersionRepository? _versions;
    private readonly IFinancialSwitches? _switches;
    private readonly Func<DateTime> _clock;

    public GetPortalScheduleHandler(PortalFacilityResolver resolver, ILoanServicingRepository repo, IServicingPolicy? policy = null,
        IScheduleVersionRepository? versions = null, IFinancialSwitches? switches = null, Func<DateTime>? clock = null)
    {
        _resolver = resolver;
        _repo = repo;
        _policy = policy;
        _versions = versions;
        _switches = switches;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<PortalServicingResult<PortalScheduleDto>> Handle(GetPortalScheduleQuery query, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(query.Request, ct);
        if (f is null)
            return PortalServicingResult<PortalScheduleDto>.No(refusal!.Value, message!);

        var hours = await GetRepaymentsViewHandler.FreshnessHoursAsync(_policy, ct);
        var latest = await _repo.GetLatestProjectionAsync(f.Id, ct);
        var available = latest is { IsAvailable: true } ? latest : await _repo.GetLatestAvailableProjectionAsync(f.Id, ct);

        // CRMS-LR-004: the schedule is the recorded active version, with opening and closing principal; what is
        // paid against each line still comes from core banking's last read.
        if (_versions is not null && await PortalScheduleVersions.ServedFromVersionsAsync(_switches, f, ct))
        {
            var active = await _versions.GetActiveAsync(f.Id, ct);
            if (active is null)
                return PortalServicingResult<PortalScheduleDto>.Ok(new PortalScheduleDto(f.FacilityReference, false,
                    "The schedule has not been recorded from core banking yet.", null, null, null, null,
                    ServicingPortalVocabulary.Status(ServicingReconciliationStatus.Unavailable), false, f.Currency, []));
            var staleNow = available is null || latest is null || !latest.IsAvailable
                           || GetRepaymentsViewHandler.IsStale(available.AsOf, hours, _clock());
            var status = staleNow ? ServicingReconciliationStatus.Stale : available!.ReconciliationStatus;
            // The LR-006 contract additions (terms, principal left after each line) apply to the recorded
            // version too; its closing principal is that figure.
            var versionContract = await _resolver.SwitchOnAsync(FinancialSwitchNames.ServicingPortalLifecycleUpdates, f, ct);
            var versionRows = PortalScheduleVersions.Rows(active, available?.ScheduleJson);
            return PortalServicingResult<PortalScheduleDto>.Ok(new PortalScheduleDto(
                f.FacilityReference, true, null, active.VersionNumber, active.Fingerprint, available?.AsOf ?? active.AsOf,
                available?.ProjectionVersion, ServicingPortalVocabulary.Status(status), staleNow, f.Currency,
                versionContract
                    ? versionRows.Select(r => r with { OutstandingScheduledPrincipal = r.ClosingPrincipal }).ToList()
                    : versionRows,
                versionContract ? BalanceProjectionBuilder.ReadTerms(available?.ScheduleTermsJson) : null, versionContract ? "ACTIVE" : null));
        }

        if (available?.ScheduleHash is null)
            return PortalServicingResult<PortalScheduleDto>.Ok(new PortalScheduleDto(f.FacilityReference, false,
                "Core banking's schedule for this loan has not been read yet.", null, null, null, null,
                ServicingPortalVocabulary.Status(ServicingReconciliationStatus.Unavailable), false, f.Currency, []));

        var versions = PortalScheduleVersions.Build(await _repo.GetProjectionsAsync(f.Id, ct));
        var stale = latest is null || !latest.IsAvailable || GetRepaymentsViewHandler.IsStale(available.AsOf, hours, _clock());
        var contract = await _resolver.SwitchOnAsync(FinancialSwitchNames.ServicingPortalLifecycleUpdates, f, ct);
        var rows = PortalScheduleVersions.Rows(available.ScheduleJson);
        if (contract)
        {
            var left = PortalScheduleContract.Instalments(BalanceProjectionBuilder.ReadSchedule(available.ScheduleJson))
                .ToDictionary(i => i.Number, i => i.OutstandingScheduledPrincipal);
            rows = rows.Select(r => r with { OutstandingScheduledPrincipal = left.GetValueOrDefault(r.Period) }).ToList();
        }
        return PortalServicingResult<PortalScheduleDto>.Ok(new PortalScheduleDto(
            f.FacilityReference, true, latest is { IsAvailable: false } ? "Core banking could not be read at the last attempt; this is the schedule it last gave." : null,
            versions.Count == 0 ? null : versions[^1].ScheduleVersion, available.ScheduleHash, available.AsOf, available.ProjectionVersion,
            ServicingPortalVocabulary.Status(stale ? ServicingReconciliationStatus.Stale : available.ReconciliationStatus), stale, f.Currency,
            rows, contract ? BalanceProjectionBuilder.ReadTerms(available.ScheduleTermsJson) : null, contract ? "ACTIVE" : null));
    }
}

public class GetPortalScheduleHistoryHandler : IRequestHandler<GetPortalScheduleHistoryQuery, PortalServicingResult<PortalScheduleHistoryDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly ILoanServicingRepository _repo;
    private readonly IScheduleVersionRepository? _versions;
    private readonly IFinancialSwitches? _switches;

    public GetPortalScheduleHistoryHandler(PortalFacilityResolver resolver, ILoanServicingRepository repo,
        IScheduleVersionRepository? versions = null, IFinancialSwitches? switches = null)
    {
        _resolver = resolver;
        _repo = repo;
        _versions = versions;
        _switches = switches;
    }

    public async Task<PortalServicingResult<PortalScheduleHistoryDto>> Handle(GetPortalScheduleHistoryQuery query, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(query.Request, ct);
        if (f is null)
            return PortalServicingResult<PortalScheduleHistoryDto>.No(refusal!.Value, message!);

        // Every version the loan has had, active and superseded, never one that is held (FAC-009, BR-007).
        if (_versions is not null && await PortalScheduleVersions.ServedFromVersionsAsync(_switches, f, ct))
        {
            var recorded = (await _versions.GetAllAsync(f.Id, ct)).Where(v => v.Status != ScheduleVersionStatus.Held)
                .OrderBy(v => v.VersionNumber)
                .Select(v => new PortalScheduleVersionDto(v.VersionNumber, v.Fingerprint, v.ActivatedAt ?? v.CreatedAt,
                    v.SupersededAt ?? v.AsOf, 0, 0, PortalScheduleVersions.Rows(v, null),
                    ScheduleVersionVocabulary.Status(v.Status), ScheduleVersionVocabulary.Source(v.Source)))
                .ToList();
            return PortalServicingResult<PortalScheduleHistoryDto>.Ok(new PortalScheduleHistoryDto(f.FacilityReference, f.Currency, recorded));
        }

        var versions = PortalScheduleVersions.Build(await _repo.GetProjectionsAsync(f.Id, ct));
        return PortalServicingResult<PortalScheduleHistoryDto>.Ok(new PortalScheduleHistoryDto(f.FacilityReference, f.Currency, versions));
    }
}

public class GetPortalBalanceHandler : IRequestHandler<GetPortalBalanceQuery, PortalServicingResult<PortalBalanceDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly ILoanServicingRepository _repo;
    private readonly IServicingPolicy? _policy;
    private readonly Func<DateTime> _clock;

    public GetPortalBalanceHandler(PortalFacilityResolver resolver, ILoanServicingRepository repo, IServicingPolicy? policy = null,
        Func<DateTime>? clock = null)
    {
        _resolver = resolver;
        _repo = repo;
        _policy = policy;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<PortalServicingResult<PortalBalanceDto>> Handle(GetPortalBalanceQuery query, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(query.Request, ct);
        if (f is null)
            return PortalServicingResult<PortalBalanceDto>.No(refusal!.Value, message!);

        var hours = await GetRepaymentsViewHandler.FreshnessHoursAsync(_policy, ct);
        var latest = await _repo.GetLatestProjectionAsync(f.Id, ct);
        // Sequential on purpose: one DbContext.
        var totals = await _resolver.SwitchOnAsync(FinancialSwitchNames.ServicingPortalBalanceTotals, f, ct)
            ? ServicingPortalVocabulary.Totals(f, latest, await _repo.GetLastReconciledAtAsync(f.Id, ct))
            : null;
        if (latest is null || !latest.IsAvailable)
        {
            var lastGood = latest is null ? null : await _repo.GetLatestAvailableProjectionAsync(f.Id, ct);
            return PortalServicingResult<PortalBalanceDto>.Ok(new PortalBalanceDto(
                f.FacilityReference, false,
                latest is null ? "Core banking has not been read for this loan yet." : "Core banking could not be read at the last attempt.",
                ServicingPortalVocabulary.Status(ServicingReconciliationStatus.Unavailable), true, hours, latest?.AsOf, latest?.ProjectionVersion,
                latest?.LastCbsTransactionId, f.Currency, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
                null, lastGood?.AsOf, totals, PortalOpeningStatusDto.Of(f)));
        }

        var stale = GetRepaymentsViewHandler.IsStale(latest.AsOf, hours, _clock());
        var p = latest;
        var opening = PortalOpeningStatusDto.Of(f);
        return PortalServicingResult<PortalBalanceDto>.Ok(new PortalBalanceDto(
            f.FacilityReference, true,
            opening is { Final: false } ? PortalOpeningStatusDto.UnderCertificationMessage
                : stale ? $"These figures are more than {hours} hours old." : null,
            ServicingPortalVocabulary.Status(stale ? ServicingReconciliationStatus.Stale : p.ReconciliationStatus), stale, hours,
            p.AsOf, p.ProjectionVersion, p.LastCbsTransactionId, p.Currency, p.ApprovedPrincipal, p.DrawnPrincipal,
            p.OutstandingPrincipal, p.OutstandingInterest, p.OutstandingFees, p.OutstandingPenalties, p.TotalOutstanding, p.DueNow,
            p.Overdue, p.DaysInArrears, p.OverpaidCredit, p.ConfirmedRepaymentsTotal, p.NextDueDate, p.NextDueAmount, p.MaturityDate,
            p.AsOf, totals, opening));
    }
}

public class GetPortalRepaymentsHandler : IRequestHandler<GetPortalRepaymentsQuery, PortalServicingResult<PortalRepaymentHistoryDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly ILoanServicingRepository _repo;

    public GetPortalRepaymentsHandler(PortalFacilityResolver resolver, ILoanServicingRepository repo)
    {
        _resolver = resolver;
        _repo = repo;
    }

    public async Task<PortalServicingResult<PortalRepaymentHistoryDto>> Handle(GetPortalRepaymentsQuery query, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(query.Request, ct);
        if (f is null)
            return PortalServicingResult<PortalRepaymentHistoryDto>.No(refusal!.Value, message!);

        var latest = await _repo.GetLatestProjectionAsync(f.Id, ct);
        var events = await _repo.GetEventsAsync(f.Id, ct);
        var repayments = events
            .Where(e => e.Revision == 0 && FineractLoanTransaction.IsPaymentType(e.CbsTypeId))
            .OrderBy(e => e.ValueDate).ThenBy(e => e.CbsTransactionId)
            .Select(original =>
            {
                var rows = events.Where(r => r.CbsTransactionId == original.CbsTransactionId).ToList();
                // A reversed repayment is shown as it was posted, flagged; a live one as it stands now.
                var split = original.IsReversed
                    ? LoanEventLedger.Net(rows.Where(r => r.EventType != LoanFinancialEventType.Reversal))
                    : LoanEventLedger.Net(rows);
                var reversal = rows.FirstOrDefault(r => r.EventType == LoanFinancialEventType.Reversal);
                return new PortalRepaymentDto(original.CbsTransactionId, original.ExternalId, original.ValueDate, original.PostingDate,
                    original.IsReversed ? "REVERSED" : original.ConfirmationStatus.ToString().ToUpperInvariant(),
                    split.Amount, split.Applied, split.Overpayment, split.Principal, split.Interest, split.Fees, split.Penalties,
                    ServicingPortalVocabulary.Source(original.Channel), ServicingPortalVocabulary.Channel(original.Channel),
                    original.PaymentType, original.IsReversed, reversal?.FirstSeenAt);
            })
            .ToList();

        return PortalServicingResult<PortalRepaymentHistoryDto>.Ok(new PortalRepaymentHistoryDto(
            f.FacilityReference, f.Currency, latest?.AsOf,
            ServicingPortalVocabulary.Status(latest?.ReconciliationStatus ?? ServicingReconciliationStatus.Unavailable), repayments));
    }
}

/// <summary>Schedule versions from the balance snapshots: a new version each time the schedule's terms
/// hash changes, in order.</summary>
public static class PortalScheduleVersions
{
    public static IReadOnlyList<PortalScheduleVersionDto> Build(IReadOnlyList<LoanBalanceProjection> projections)
    {
        var versions = new List<PortalScheduleVersionDto>();
        foreach (var p in projections.Where(p => p.IsAvailable && p.ScheduleHash is not null).OrderBy(p => p.ProjectionVersion))
        {
            var last = versions.Count == 0 ? null : versions[^1];
            if (last is not null && last.ScheduleHash == p.ScheduleHash)
            {
                versions[^1] = last with { LastSeenAt = p.AsOf, ToProjectionVersion = p.ProjectionVersion };
                continue;
            }
            versions.Add(new PortalScheduleVersionDto(versions.Count + 1, p.ScheduleHash!, p.CreatedAt, p.AsOf, p.ProjectionVersion,
                p.ProjectionVersion, Rows(p.ScheduleJson)));
        }
        return versions;
    }

    /// <summary>Whether the portal's schedule reads are served from recorded schedule versions.</summary>
    public static async Task<bool> ServedFromVersionsAsync(IFinancialSwitches? switches, CreditFacility f, CancellationToken ct) =>
        switches is not null && await switches.IsOnAsync(FinancialSwitchNames.ScheduleVersionsEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);

    /// <summary>A version's lines, with what core banking last reported paid against each (matched on period
    /// and due date) when a read is given; unpaid otherwise.</summary>
    public static IReadOnlyList<PortalScheduleRowDto> Rows(ScheduleVersion v, string? scheduleJson)
    {
        var paid = BalanceProjectionBuilder.ReadSchedule(scheduleJson)
            .GroupBy(r => (r.Period, r.DueDate)).ToDictionary(g => g.Key, g => g.First());
        return v.Lines.OrderBy(l => l.Period).Select(l =>
        {
            var p = paid.GetValueOrDefault((l.Period, l.DueDate));
            return new PortalScheduleRowDto(l.Period, l.FromDate, l.DueDate, l.PrincipalDue, l.InterestDue, l.FeesDue, l.PenaltiesDue,
                l.TotalDue, p?.TotalPaid ?? 0m, p?.TotalOutstanding ?? l.TotalDue, p?.Complete ?? false, l.OpeningPrincipal, l.ClosingPrincipal);
        }).ToList();
    }

    public static IReadOnlyList<PortalScheduleRowDto> Rows(string? scheduleJson) =>
        BalanceProjectionBuilder.ReadSchedule(scheduleJson)
            .Select(r => new PortalScheduleRowDto(r.Period, r.FromDate, r.DueDate, r.PrincipalDue, r.InterestDue, r.FeesDue,
                r.PenaltiesDue, r.TotalDue, r.TotalPaid, r.TotalOutstanding, r.Complete))
            .ToList();
}
