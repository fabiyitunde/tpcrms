using System.Text.Json;
using CRMS.Application.Approvals;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Booking;

/// <summary>What a track's booking is about to do.</summary>
/// <param name="Principal">The principal the booking will send to core banking.</param>
public sealed record FacilityBookingGateRequest(FacilityTrack Track, Guid SourceId, int Cycle, decimal Principal, Guid UserId, string? UserName = null);

/// <summary>
/// Whether the booking may go to core banking. <see cref="ApproveOnly"/>: the approved request is for a
/// progressive facility, so core banking approves the loan for the limit and nothing is disbursed now.
/// </summary>
public sealed record FacilityBookingGateResult(bool Allowed, string? Refusal, Guid? BookingRequestId = null, bool ApproveOnly = false)
{
    public static readonly FacilityBookingGateResult Allow = new(true, null);
    public static FacilityBookingGateResult Refuse(string reason) => new(false, reason);
}

/// <summary>
/// The one check every booking path makes just before it calls core banking (CRMS-LR-003 FR-001, FR-006, FR-007,
/// BI-01, BI-06, BI-07, BI-08, BI-11, BK-29, BK-30), so the three tracks behave alike.
/// <list type="bullet">
/// <item>A facility linked to a loan core banking already held is never booked again (always; it only arises for
/// links, which need HistoricalFacilityOnboardingEnabled).</item>
/// <item>FacilityBookingReadinessGate on: every readiness condition except "not already booked" must pass (a
/// booked loan is the path's own idempotent concern, BK-06).</item>
/// <item>FacilityBookingMakerChecker on: an approved booking request for the facility, verified through the
/// approval gate, for exactly this principal, within the authority; the booker holds the track's booking role
/// (no administrator bypass); the approval is used once, under the request's instruction reference, and a retry
/// after an unclear answer continues that same instruction.</item>
/// </list>
/// Nothing here books, and nothing here is recorded against the case.
/// </summary>
public interface IFacilityBookingGate
{
    Task<FacilityBookingGateResult> CheckAsync(FacilityBookingGateRequest request, CancellationToken ct = default);
}

public class FacilityBookingGate : IFacilityBookingGate
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFacilityBookingRequestRepository _requests;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly GetFacilityBookingReadinessHandler _readiness;
    private readonly IApprovalGate _approvalGate;
    private readonly IApprovalRepository _approvals;
    private readonly IFacilityBookingEvents? _events;
    private readonly ILogger<FacilityBookingGate> _logger;
    private readonly IFacilityCaseOrigins? _origins;

    public FacilityBookingGate(ICreditFacilityRepository facilities, IFacilityBookingRequestRepository requests, IFinancialSwitches switches,
        IRoleRepository roles, GetFacilityBookingReadinessHandler readiness, IApprovalGate approvalGate, IApprovalRepository approvals,
        ILogger<FacilityBookingGate> logger, IFacilityBookingEvents? events = null, IFacilityCaseOrigins? origins = null)
    {
        _origins = origins;
        _facilities = facilities;
        _requests = requests;
        _switches = switches;
        _roles = roles;
        _readiness = readiness;
        _approvalGate = approvalGate;
        _approvals = approvals;
        _logger = logger;
        _events = events;
    }

    /// <summary>The canonical switch programme (<see cref="SwitchProgrammes"/>): the facility's when it exists, else the
    /// case's own programme, else the track's. The same before a facility exists as after.</summary>
    public static string ProgrammeOf(FacilityTrack track, CreditFacility? facility, string? caseProgramme = null) =>
        SwitchProgrammes.Of(facility) ?? SwitchProgrammes.Of(track, caseProgramme);

    public async Task<FacilityBookingGateResult> CheckAsync(FacilityBookingGateRequest request, CancellationToken ct = default)
    {
        var facility = await _facilities.GetBySourceAsync(request.Track, request.SourceId, request.Cycle, ct);

        // BI-11, BK-16: a loan core banking already held was linked here; a booking would make a second loan.
        if (facility?.Attempts.FirstOrDefault(a => a.Outcome == FacilityBookingOutcome.Linked) is { } link)
            return FacilityBookingGateResult.Refuse(
                $"This facility is linked to core banking loan {link.CbsLoanAccountNumber ?? link.CbsLoanId?.ToString()}, which already exists. " +
                "It is never booked again. Nothing has been sent to Core Banking.");
        // CRMS-LR-015: a historical loan being onboarded (or onboarded) already exists in core banking; booking it would make a
        // second loan. Its facility is only ever linked, at activation.
        if (facility?.OpeningBalanceStatus is not null)
            return FacilityBookingGateResult.Refuse(
                $"Facility {facility.FacilityReference} is a historical loan being onboarded from core banking. It is linked, never booked. " +
                "Nothing has been sent to Core Banking.");

        if (await _switches.SwitchedOnAsync(FinancialSwitchNames.FacilityBookingReadinessGate, ct))
        {
            var ready = await _readiness.Handle(new GetFacilityBookingReadinessQuery(request.Track, request.SourceId, request.Principal), ct);
            if (!ready.IsSuccess)
                return FacilityBookingGateResult.Refuse(ready.Error ?? "The booking readiness could not be checked.");
            var failing = ready.Data!.Conditions.Where(c => !c.Passed && c.Code != ReadinessConditions.NotAlreadyBooked).ToList();
            if (failing.Count > 0)
                return FacilityBookingGateResult.Refuse(
                    "The booking is not ready: " + string.Join("; ", failing.Select(c => c.Detail is null ? c.Description : $"{c.Description} ({c.Detail})")) +
                    ". Nothing has been sent to Core Banking.");
        }

        // Before a facility exists (a first booking), the case's own programme and product stand in, so a switch scoped
        // to a programme or product is read the same as once the facility exists.
        var origin = facility is null && _origins is not null
            ? await _origins.BuildAsync(request.Track, request.SourceId, request.Cycle, ct: ct)
            : null;
        var caseOrigin = origin is { IsSuccess: true } ? origin.Value : null;
        var programme = ProgrammeOf(request.Track, facility, caseOrigin?.Programme);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.FacilityBookingMakerChecker, programme, facility?.ProductCode ?? caseOrigin?.ProductCode, ct))
            return FacilityBookingGateResult.Allow;

        // BK-30: checked here, on the server, the same way on all three tracks.
        if (!await BookingRoles.HoldsAsync(_roles, request.UserId, [BookingRoles.MakerRole(request.Track)], ct))
            return FacilityBookingGateResult.Refuse(
                $"Only a {BookingRoles.MakerRole(request.Track)} can book a {BookingRoles.TrackLabel(request.Track)} loan. Nothing has been sent to Core Banking.");

        // Core banking already holds this loan disbursed and the facility records it (settled by reading it back):
        // the path only records it on the case, resuming the same loan by its reference. Nothing new is booked.
        if (facility is { IsLive: true })
            return FacilityBookingGateResult.Allow;

        // BI-08: no booking without an approved request.
        var booking = facility is null ? null : await _requests.GetOpenForFacilityAsync(facility.Id, ct);
        if (booking is { Status: FacilityBookingRequestStatus.AwaitingApproval })
            await FollowApprovalAsync(booking, _approvals, _requests, ct);
        if (facility is null || booking is null || !booking.MayBook || booking.ApprovalRequestId is not { } approvalId)
            return FacilityBookingGateResult.Refuse(
                booking is { Status: FacilityBookingRequestStatus.AwaitingApproval }
                    ? $"Booking request {booking.Reference} is still waiting for its independent approval. Nothing has been sent to Core Banking."
                    : "This loan needs a booking request approved by a second person before it can be booked. Nothing has been sent to Core Banking.");

        // FR-010: an amendment since the request was approved (amount or offer) needs a new request.
        if (booking.ApprovedAmount != facility.ApprovedAmount || booking.OfferId != facility.OfferId
            || (booking.OfferVersion is not null && facility.OfferVersion is not null && booking.OfferVersion != facility.OfferVersion))
            return FacilityBookingGateResult.Refuse(
                $"The offer or approved amount has changed since booking request {booking.Reference} was approved. Cancel it and raise a new one. Nothing has been sent to Core Banking.");

        // BK-29: exactly what was approved, never more than the authority.
        if (request.Principal != booking.Amount || request.Principal > facility.ApprovedAmount)
            return FacilityBookingGateResult.Refuse(
                $"The booking is for {facility.Currency} {request.Principal:N2}, but {facility.Currency} {booking.Amount:N2} was approved " +
                $"(authority {facility.Currency} {facility.ApprovedAmount:N2}). Nothing has been sent to Core Banking.");

        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        if (approval is null)
            return FacilityBookingGateResult.Refuse("The booking request's approval cannot be found. Nothing has been sent to Core Banking.");
        // The booking's own instruction reference is passed as the execution key: a retry of the same instruction is
        // then not a second use, but it still goes through every other check, the reconciliation hold (MC-024) included.
        var verified = await _approvalGate.VerifyAsync(approvalId, approval.Version, booking.Amount, facility.Id, ApprovalActionType.FacilityBooking, ct,
            booking.InstructionReference);
        var retryOfSameInstruction = approval.ExecutionClaimKey == booking.InstructionReference;
        if (!verified.IsEligible)
            return FacilityBookingGateResult.Refuse(
                (verified.Outcome == ApprovalGateOutcome.ReconciliationHold
                    ? "The loan is held while its records and core banking disagree: "
                    : "The booking approval does not hold: ") + string.Join(" ", verified.Problems) + " Nothing has been sent to Core Banking.");

        if (!retryOfSameInstruction)
        {
            var claimed = await _approvalGate.ClaimExecutionAsync(approvalId, approval.Version, booking.InstructionReference, ct);
            if (claimed.IsFailure)
                return FacilityBookingGateResult.Refuse(claimed.Error + " Nothing has been sent to Core Banking.");
        }

        var submitted = booking.MarkSubmitted(request.UserId, request.UserName ?? "Booking officer", DateTime.UtcNow);
        if (submitted.IsFailure)
            return FacilityBookingGateResult.Refuse(submitted.Error);
        // BK-07, BK-21: two officers pressing at once, or a cancellation racing the booking: only one save lands.
        if (!await _requests.TrySaveAsync(ct))
            return FacilityBookingGateResult.Refuse(
                "Someone else changed this booking a moment ago. Reload the case to see where it stands. Nothing has been sent to Core Banking.");

        if (_events is not null)
            await _events.RaiseAsync(facility, RhshfCallbackEventType.BookingSubmitted, booking, ct: ct);

        var progressive = booking.DrawdownBasis == FacilityDrawdownBasis.Progressive
                          && await _switches.IsOnAsync(FinancialSwitchNames.FacilityPartialDrawdowns, programme, facility.ProductCode, ct);
        _logger.LogInformation("Facility {Reference}: booking request {Request} cleared to book (instruction {Instruction}{Progressive}).",
            facility.FacilityReference, booking.Reference, booking.InstructionReference, progressive ? ", approve only" : "");
        return new FacilityBookingGateResult(true, null, booking.Id, progressive);
    }

    /// <summary>
    /// A checker may decide the booking on My Approvals, the approval engine's own page, rather than through the
    /// booking request: the request then follows the engine's final decision, made by the person the engine
    /// recorded. The engine has already checked that person's role, limit and independence.
    /// </summary>
    public static async Task FollowApprovalAsync(FacilityBookingRequest booking, IApprovalRepository approvals,
        IFacilityBookingRequestRepository requests, CancellationToken ct)
    {
        if (booking.Status != FacilityBookingRequestStatus.AwaitingApproval || booking.ApprovalRequestId is not { } id)
            return;
        var approval = await approvals.ReadRequestAsync(id, ct);
        if (approval is null || approval.Status is not (ApprovalRequestStatus.Approved or ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Returned))
            return;
        var final = approval.Decisions.Where(d => d.RequestVersion == approval.Version || approval.Status != ApprovalRequestStatus.Approved)
            .OrderByDescending(d => d.DecidedAt).FirstOrDefault();
        if (final is null)
            return;
        var moved = approval.Status == ApprovalRequestStatus.Approved
            ? booking.MarkApproved(final.DeciderUserId, final.DeciderName, final.Comment, final.DecidedAt)
            : booking.MarkRejected(final.DeciderUserId, final.DeciderName, final.Comment ?? "Rejected in the approval engine.", final.DecidedAt);
        if (moved.IsSuccess)
            await requests.TrySaveAsync(ct);
    }

    /// <summary>The readiness conditions as evidence sealed on a booking request.</summary>
    public static string Evidence(FacilityBookingReadinessDto readiness) =>
        JsonSerializer.Serialize(readiness.Conditions.Select(c => new { c.Code, c.Description, c.Passed, c.Detail }),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
}
