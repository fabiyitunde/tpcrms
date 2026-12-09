using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Programmes;

/// <summary>What one programme booking step did.</summary>
public sealed record ProgrammeBookingResultDto(Guid MappingId, string FacilityReference, Guid? FacilityId, string FacilityStatus, string MappingStatus,
    long? CbsLoanId, string? LoanAccountMasked, Guid? BookingRequestId, string? BookingRequestReference, string Detail);

/// <summary>
/// Books programme facilities through the one shared booking (CRMS-LR-019 CPF-005, NAP-006, DOD-04): the LR-003 booking request with its
/// independent approval in the LR-012 engine (FacilityBooking: the maker raises, GM Finance approves, never the same person, no
/// administrator bypass), the LR-003 booking gate just before core banking, one core banking loan under the mapping's own reference as its
/// externalId (so a retry resumes that loan and never makes a second), and the shared facility recorder. A programme books only through an
/// approved booking request: with FacilityBookingMakerChecker off for the programme nothing is booked. Core banking's product sets the
/// rate, the schedule and the GL; the CRMS sends the policy's tenor and checks the product carries it.
/// </summary>
public class ProgrammeFacilityBooking
{
    private readonly IProgrammeRepository _repo;
    private readonly IProgrammeAdapterRegistry _registry;
    private readonly IFinancialSwitches _switches;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFineractDirectService _cbs;
    private readonly IFacilityBookingGate _gate;
    private readonly IFacilityBookingRecorder _recorder;
    private readonly RaiseFacilityBookingRequestHandler _raise;
    private readonly DecideFacilityBookingRequestHandler _decide;
    private readonly ResolveFacilityBookingHandler? _resolve;
    private readonly ProgrammePortalEvents _events;
    private readonly ILogger<ProgrammeFacilityBooking> _logger;
    private readonly TimeProvider _clock;
    private readonly IActivationScope? _activation;

    public ProgrammeFacilityBooking(IProgrammeRepository repo, IProgrammeAdapterRegistry registry, IFinancialSwitches switches,
        ICreditFacilityRepository facilities, IFineractDirectService cbs, IFacilityBookingGate gate, IFacilityBookingRecorder recorder,
        RaiseFacilityBookingRequestHandler raise, DecideFacilityBookingRequestHandler decide, ProgrammePortalEvents events,
        ILogger<ProgrammeFacilityBooking> logger, ResolveFacilityBookingHandler? resolve = null, TimeProvider? clock = null,
        IActivationScope? activation = null)
    {
        _repo = repo;
        _registry = registry;
        _switches = switches;
        _facilities = facilities;
        _cbs = cbs;
        _gate = gate;
        _recorder = recorder;
        _raise = raise;
        _decide = decide;
        _resolve = resolve;
        _events = events;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _activation = activation;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public const string MakerCheckerRequired =
        "A programme facility is booked only through a booking request a second person approved. Turn on \"Booking: request and independent " +
        "approval\" (FacilityBookingMakerChecker) for the programme in Admin > Financial Controls. Nothing has been sent to Core Banking.";

    private static ApplicationResult<ProgrammeBookingResultDto> Fail(string e) => ApplicationResult<ProgrammeBookingResultDto>.Failure(e);

    private async Task<(ProgrammeFacilityMapping? Mapping, IProgrammeFinancingAdapter? Adapter, string? Error)> ReadyAsync(Guid mappingId, CancellationToken ct)
    {
        var mapping = await _repo.GetMappingAsync(mappingId, ct);
        if (mapping is null)
            return (null, null, "Facility mapping not found.");
        var adapter = _registry.ForProgramme(mapping.ProgrammeCode);
        if (adapter is null || !adapter.Identity.RoutesThroughAdapter)
            return (null, null, $"Programme {mapping.ProgrammeCode} has no programme adapter.");
        if (!await _switches.IsOnAsync(adapter.Identity.SwitchName, adapter.Identity.ProgrammeCode, null, ct))
            return (null, null, ProgrammeFinancingService.NotEnabled);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.FacilityBookingMakerChecker, adapter.Identity.ProgrammeCode, null, ct))
            return (null, null, MakerCheckerRequired);
        return (mapping, adapter, null);
    }

    private ProgrammeBookingResultDto Describe(ProgrammeFacilityMapping m, CreditFacility? f, FacilityBookingRequestDto? request, string detail) =>
        new(m.Id, m.FacilityReference, f?.Id, f?.Status.ToString() ?? "NotRecorded", m.Status.ToString(), f?.CbsLoanId, CreditFacility.Mask(f?.CbsLoanAccountNumber),
            request?.Id, request?.Reference, detail);

    /// <summary>The booking maker raises the shared booking request for one mapping; the facility record is made (or found) by it, and the
    /// mapping names it. The same idempotency key gives the same request back.</summary>
    public async Task<ApplicationResult<ProgrammeBookingResultDto>> RaiseBookingRequestAsync(Guid mappingId, Guid userId, string userName,
        string? idempotencyKey = null, CancellationToken ct = default)
    {
        var (mapping, adapter, error) = await ReadyAsync(mappingId, ct);
        if (mapping is null) return Fail(error!);
        if (!mapping.IsBookable)
            return Fail($"Mapping {mapping.FacilityReference} is {mapping.Status}; it is not booked.");
        var raised = await _raise.Handle(new RaiseFacilityBookingRequestCommand(adapter!.Identity.Track, mapping.Id, userId, userName, mapping.Amount,
            IdempotencyKey: idempotencyKey, CorrelationId: mapping.CorrelationId), ct);
        if (!raised.IsSuccess)
            return Fail(raised.Error ?? "The booking request could not be raised.");
        var facility = await _facilities.GetByIdAsync(raised.Data!.FacilityId, ct);
        if (facility is null)
            return Fail("The facility record could not be read back.");
        var fresh = await _repo.GetMappingAsync(mappingId, ct) ?? mapping;
        var linked = fresh.LinkFacility(facility, Now);
        if (linked.IsFailure)
            return Fail(linked.Error);
        await _repo.AddAuditAsync(ProgrammeIntegrationAudit.Record(fresh.ProgrammeCode, fresh.FacilityReference, "Mapping", fresh.Id, fresh.ApplicationId,
            "RaiseBookingRequest", ProgrammeAuditStatus.Recorded, userId, userName, Now, fresh.CorrelationId,
            $"{raised.Data.Reference} for {facility.Currency} {raised.Data.Amount:N2}."), ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail("Someone else changed this mapping a moment ago. Reload it.");
        return ApplicationResult<ProgrammeBookingResultDto>.Success(Describe(fresh, facility, raised.Data,
            $"Booking request {raised.Data.Reference} raised; a second person (GM Finance by default) must approve it."));
    }

    /// <summary>The independent checker decides the booking request, through the shared handler and the engine.</summary>
    public async Task<ApplicationResult<ProgrammeBookingResultDto>> DecideBookingRequestAsync(Guid mappingId, Guid requestId, bool approve, string? reason,
        Guid userId, string userName, CancellationToken ct = default)
    {
        var (mapping, adapter, error) = await ReadyAsync(mappingId, ct);
        if (mapping is null) return Fail(error!);
        var decided = await _decide.Handle(new DecideFacilityBookingRequestCommand(requestId, approve, reason, userId, userName), ct);
        if (!decided.IsSuccess)
            return Fail(decided.Error ?? "The decision could not be recorded.");
        if (decided.Data!.FacilityId != mapping.FacilityId)
            return Fail("That booking request is for a different facility.");
        var facility = await _facilities.GetByIdAsync(decided.Data.FacilityId, ct);
        await _repo.AddAuditAsync(ProgrammeIntegrationAudit.Record(mapping.ProgrammeCode, mapping.FacilityReference, "Mapping", mapping.Id, mapping.ApplicationId,
            approve ? "ApproveBookingRequest" : "RejectBookingRequest", ProgrammeAuditStatus.Recorded, userId, userName, Now, mapping.CorrelationId, reason), ct);
        await _repo.TrySaveAsync(ct);
        return ApplicationResult<ProgrammeBookingResultDto>.Success(Describe(mapping, facility, decided.Data, $"Booking request {decided.Data.Status}."));
    }

    /// <summary>
    /// Books the mapping's facility in core banking (CPF-005): only once its booking request is approved and the shared gate clears it,
    /// for exactly the approved amount, for the verified legal borrower, on the policy's core banking product and tenor (the product must
    /// carry that tenor; the rate is the product's). A loan core banking already holds under the reference is resumed, never booked again;
    /// an answer core banking never gave leaves the facility pending reconciliation, read back later (ADP-023).
    /// </summary>
    public async Task<ApplicationResult<ProgrammeBookingResultDto>> BookAsync(Guid mappingId, Guid userId, string userName, CancellationToken ct = default)
    {
        var (mapping, adapter, error) = await ReadyAsync(mappingId, ct);
        if (mapping is null || adapter is null) return Fail(error!);
        var facility = mapping.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
        if (facility is null)
            return Fail("Raise the booking request first: it records the facility a second person then approves. Nothing has been sent to Core Banking.");
        if (facility.IsLive)
        {
            await MarkBookedAsync(mapping, facility, userId, userName, ct);
            return ApplicationResult<ProgrammeBookingResultDto>.Success(Describe(mapping, facility, null, $"Already booked as loan {facility.CbsLoanAccountNumber}."));
        }
        var terms = await adapter.BookingTermsAsync(mapping.Id, ct);
        if (terms.IsFailure) return Fail(terms.Error + " Nothing has been sent to Core Banking.");

        var product = await _cbs.GetLoanProductAsync(terms.Value.CbsProductId, ct);
        if (product.IsFailure) return Fail($"The core banking product could not be read: {product.Error}. Nothing has been sent to Core Banking.");
        var productTenor = product.Value.DefaultNumberOfRepayments * Math.Max(1, product.Value.RepaymentEvery);
        if (productTenor != terms.Value.TenorMonths)
            return Fail($"Core banking product {product.Value.Name} runs {productTenor} months, but the policy's tenor is {terms.Value.TenorMonths}. " +
                        "Configure the product to the approved policy, or approve a policy for the product. Nothing has been sent to Core Banking.");

        var cleared = await _gate.CheckAsync(new FacilityBookingGateRequest(adapter.Identity.Track, mapping.Id, CreditFacility.SingleCycle, terms.Value.Principal,
            userId, userName), ct);
        if (!cleared.Allowed) return Fail(cleared.Refusal!);

        // The adapter switch's activation phase (CRMS-LR-020 §11): in shadow nothing is booked; a pilot books only its facilities and
        // branches, within its per-booking and daily limits.
        if (_activation is not null)
        {
            var verdict = await _activation.CheckBookingAsync(facility, terms.Value.Principal,
                await _facilities.CountBookedOnAsync(facility.Track, CreditFacility.BankDate(Now), ct), ct);
            if (verdict.Kind is ActivationVerdictKind.Shadow or ActivationVerdictKind.OutsidePilot)
                return Fail($"{verdict.Reason} Nothing has been sent to Core Banking.");
        }

        var origin = await adapter.BuildOriginAsync(mapping.Id, ct);
        if (origin.IsFailure) return Fail(origin.Error);
        var booking = await _cbs.BookApprovedLoanAsync(new FineractLoanBookingRequest(
            ClientId: terms.Value.CbsClientId,
            ProductId: terms.Value.CbsProductId,
            Principal: terms.Value.Principal,
            TenorMonths: terms.Value.TenorMonths,
            InterestRatePerAnnum: product.Value.AnnualInterestRate,
            ValueDate: Now,
            RepaymentAccountNumber: terms.Value.RepaymentAccountNumber,
            DisburseToSavings: true,
            ExternalId: terms.Value.ExternalId,
            ApproveOnly: cleared.ApproveOnly), ct);

        CreditFacility? recorded;
        string detail;
        if (booking.IsFailure)
        {
            recorded = await _recorder.RecordAsync(origin.Value, FacilityBookingAttemptFactory.FromFailure(booking.Error, userId, null, terms.Value.CbsClientId), ct);
            detail = $"Core Banking refused the booking: {booking.Error}";
        }
        else
        {
            var b = booking.Value;
            DateOnly? disbursedOn = b.Disbursed ? await FacilityBookingRecorder.ReadCoreBankingDisbursedOnAsync(_cbs, b.LoanId, ct) : null;
            recorded = await _recorder.RecordAsync(origin.Value, FacilityBookingAttemptFactory.FromBooking(b, terms.Value.Principal, userId, null,
                terms.Value.CbsClientId, b.Disbursed ? null : b.NotDisbursedAdvice, disbursedOn), ct);
            detail = b.Disbursed ? $"Booked and disbursed as loan {b.LoanAccountNumber}."
                : b.OutcomeUnconfirmed ? "Core Banking did not confirm the outcome. The facility is pending reconciliation: read it back; never book again."
                : b.NotDisbursedAdvice;
        }
        facility = recorded ?? await _facilities.GetByIdAsync(facility.Id, ct) ?? facility;
        await _repo.AddAuditAsync(ProgrammeIntegrationAudit.Record(mapping.ProgrammeCode, mapping.FacilityReference, "Mapping", mapping.Id, mapping.ApplicationId,
            "Book", facility.IsLive ? ProgrammeAuditStatus.Accepted : ProgrammeAuditStatus.Recorded, userId, userName, Now, mapping.CorrelationId,
            $"{detail} Facility {facility.Status}."), ct);
        await _repo.TrySaveAsync(ct);
        if (facility.IsLive)
            await MarkBookedAsync(mapping, facility, userId, userName, ct);
        return booking.IsFailure && !facility.IsLive
            ? Fail(detail)
            : ApplicationResult<ProgrammeBookingResultDto>.Success(Describe(mapping, facility, null, detail));
    }

    /// <summary>
    /// Reads back a booking core banking never confirmed, through the shared LR-003 read-back (by the facility's reference; never books),
    /// then records the mapping as booked if core banking holds the loan disbursed (ADP-023, ADP-028).
    /// </summary>
    public async Task<ApplicationResult<ProgrammeBookingResultDto>> ReadBackAsync(Guid mappingId, Guid userId, string userName, CancellationToken ct = default)
    {
        var (mapping, adapter, error) = await ReadyAsync(mappingId, ct);
        if (mapping is null) return Fail(error!);
        if (mapping.FacilityId is not { } facilityId) return Fail("Nothing has been booked for this mapping.");
        if (_resolve is null) return Fail("Booking reconciliation is not available here.");
        var resolved = await _resolve.Handle(new ResolveFacilityBookingCommand(facilityId, userId, userName), ct);
        if (!resolved.IsSuccess) return Fail(resolved.Error ?? "The booking could not be read back.");
        var facility = await _facilities.GetByIdAsync(facilityId, ct);
        if (facility?.IsLive == true)
            await MarkBookedAsync(mapping, facility, userId, userName, ct);
        return ApplicationResult<ProgrammeBookingResultDto>.Success(Describe(mapping, facility, null, $"{resolved.Data!.Outcome}: {resolved.Data.Detail}"));
    }

    /// <summary>The facility is live: the mapping records core banking's reference, the policy version is now in use (immutable), and the
    /// programme source hears PROGRAMME_FACILITY_BOOKED once.</summary>
    private async Task MarkBookedAsync(ProgrammeFacilityMapping mapping, CreditFacility facility, Guid userId, string userName, CancellationToken ct)
    {
        var fresh = await _repo.GetMappingAsync(mapping.Id, ct) ?? mapping;
        if (!fresh.MarkBooked(facility, Now))
            return;
        if (await _repo.GetPolicyAsync(fresh.PolicyId, ct) is { } policy)
            policy.MarkUsed(Now);
        await _repo.AddAuditAsync(ProgrammeIntegrationAudit.Record(fresh.ProgrammeCode, fresh.FacilityReference, "Mapping", fresh.Id, fresh.ApplicationId,
            "Booked", ProgrammeAuditStatus.Accepted, userId, userName, Now, fresh.CorrelationId,
            $"Core banking loan {facility.CbsLoanAccountNumber} ({facility.CbsLoanId}) for {facility.Currency} {facility.BookedPrincipal:N2}."), ct);
        var application = await _repo.GetApplicationAsync(fresh.ApplicationId, ct);
        var applicant = application is null ? null : await _repo.GetParticipantAsync(application.ApplicantParticipantId, ct);
        if (application is not null && applicant is not null)
            await _events.BookedAsync(facility, fresh, application, applicant, Now, ct);
        if (!await _repo.TrySaveAsync(ct))
            _logger.LogWarning("Programme mapping {Reference}: the booked state could not be saved; the next read records it.", fresh.FacilityReference);
    }
}
