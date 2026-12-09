using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Programmes;

/// <summary>
/// The PROGRAMME_* updates (CRMS-LR-019 A19-EVT): application received, credit decided, facility booked, exception raised, each once
/// (dedup key), stored at schemaVersion 1 with its family version and the programme and participant type, and queued on the shared outbox
/// to the callback the programme source registered. Raised only while ServicingPortalEventsEnabled is on for the programme and the
/// programme has a portal; never stops what raised it. The caller saves.
/// </summary>
public class ProgrammePortalEvents
{
    private readonly ServicingPortalEventWriter _writer;
    private readonly IFinancialSwitches _switches;
    private readonly IProgrammeAdapterRegistry _registry;
    private readonly ILogger<ProgrammePortalEvents> _logger;

    public ProgrammePortalEvents(ServicingPortalEventWriter writer, IFinancialSwitches switches, IProgrammeAdapterRegistry registry,
        ILogger<ProgrammePortalEvents> logger)
    {
        _writer = writer;
        _switches = switches;
        _registry = registry;
        _logger = logger;
    }

    private async Task<bool> OnAsync(string programme, CancellationToken ct) =>
        _registry.ForProgramme(programme) is { Identity.PortalEvents: true }
        && await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Canonical(programme), null, ct);

    /// <summary>The applicant's participant type as every update carries it: COOPERATIVE for CPF, ESP for NAPEIFP.</summary>
    public static string ApplicantType(ProgrammeParticipant applicant) => applicant.ParticipantType switch
    {
        ProgrammeParticipantType.Esp => ServicingPortalVocabulary.ParticipantType(FacilityBorrowerType.Esp),
        _ => ServicingPortalVocabulary.ParticipantType(FacilityBorrowerType.Cooperative),
    };

    /// <summary>
    /// PROGRAMME_SUBSIDY_CONFIRMED (NAPEIFP, NAP-SUBSIDY): a REA subsidy receipt two people confirmed, or its approved treatment of the loan
    /// principal confirmed by core banking. Once per ledger row (dedup key). The payload says what was received, what is held apart from the
    /// loan and what was applied, so a receiver never mistakes an approval for cash.
    /// </summary>
    public async Task SubsidyAsync(ProgrammeFinancingApplication a, ProgrammeParticipant applicant, ProgrammeSubsidy s, ProgrammeSubsidyEntry entry,
        DateTime at, CancellationToken ct)
    {
        try
        {
            if (!await OnAsync(a.ProgrammeCode, ct))
                return;
            var payload = Describe(a, applicant, s.Status.ToString(),
                $"{entry.EntryType}: asset {s.AssetReference}; received {s.Currency} {s.ReceivedAmount:N2}, held apart from the loan " +
                $"{s.Currency} {s.HeldSeparately:N2}, applied to principal {s.Currency} {s.AppliedToPrincipal:N2}.");
            await _writer.RaiseProgrammeAsync(a.Id, a.Id, a.ProgrammeCode, ApplicantType(applicant), a.SourceApplicationId, applicant.SourceParticipantId,
                a.Reference, null, a.Currency, a.Season, RhshfCallbackEventType.ProgrammeSubsidy, $"PS:{s.Id:N}:{entry.Sequence}", at, a.CorrelationId,
                payload, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Programme application {Reference}: PROGRAMME_SUBSIDY_CONFIRMED could not be raised.", a.Reference);
        }
    }

    public static PortalProgrammePayload Describe(ProgrammeFinancingApplication a, ProgrammeParticipant applicant, string status, string? reason = null,
        IReadOnlyList<ProgrammeFacilityMapping>? mappings = null, IReadOnlyDictionary<Guid, ProgrammeParticipant>? members = null) => new(
        ProgrammeId: a.ProgrammeCode,
        ParticipantType: ApplicantType(applicant),
        ParticipantId: applicant.SourceParticipantId,
        ApplicantId: applicant.SourceParticipantId,
        LegalBorrowerId: null,
        LegalBorrowerType: a.BorrowerModel?.ToString(),
        SourceApplicationId: a.SourceApplicationId,
        SourceApplicationVersion: a.SourceVersion,
        ApplicationId: a.Id,
        ApplicationReference: a.Reference,
        Status: status,
        RequestedAmount: a.RequestedAmount,
        ApprovedAmount: a.ApprovedAmount,
        BorrowerStructure: a.BorrowerModel?.ToString(),
        PolicyCode: a.PolicyCode,
        PolicyVersion: a.PolicyVersion,
        CreditApplicationId: a.CreditApplicationId,
        ApprovedOfferId: a.Status == ProgrammeApplicationStatus.Approved ? a.CreditApprovalRequestId : null,
        ApprovedOfferReference: a.Status == ProgrammeApplicationStatus.Approved ? a.CreditApprovalReference : null,
        MappingId: null,
        FacilityId: null,
        FacilityReference: null,
        CbsReference: null,
        ExceptionType: null,
        ExceptionReference: null,
        Reason: reason,
        Members: a.Allocations.Select(m => new PortalProgrammeMember(m.MemberSourceId, m.RequestedAmount, m.SubLimit, m.Status.ToString(),
            mappings?.FirstOrDefault(x => x.MemberAllocationId == m.Id)?.FacilityReference)).ToList());

    public async Task ApplicationAsync(ProgrammeFinancingApplication a, ProgrammeParticipant applicant, RhshfCallbackEventType type, string status,
        string? reason, IReadOnlyList<ProgrammeFacilityMapping>? mappings, DateTime at, CancellationToken ct)
    {
        try
        {
            if (!await OnAsync(a.ProgrammeCode, ct))
                return;
            await _writer.RaiseProgrammeAsync(a.Id, a.Id, a.ProgrammeCode, ApplicantType(applicant),
                a.SourceApplicationId, applicant.SourceParticipantId, a.Reference, null, a.Currency, a.Season, type,
                $"PG:{type}:{a.Id:N}:{a.SourceVersion}:{status}:{a.Version}", at, a.CorrelationId, Describe(a, applicant, status, reason, mappings), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Programme application {Reference}: the {Type} update could not be raised.", a.Reference, type);
        }
    }

    public async Task BookedAsync(CreditFacility facility, ProgrammeFacilityMapping mapping, ProgrammeFinancingApplication a, ProgrammeParticipant applicant,
        DateTime at, CancellationToken ct)
    {
        try
        {
            if (!await OnAsync(a.ProgrammeCode, ct))
                return;
            var payload = Describe(a, applicant, facility.Status.ToString()) with
            {
                LegalBorrowerId = facility.BorrowerPartyId,
                LegalBorrowerType = mapping.LegalBorrowerType.ToString(),
                MappingId = mapping.Id,
                ParticipantType = ServicingPortalVocabulary.ParticipantType(facility.BorrowerType),
            };
            await _writer.RaiseProgrammeAsync(facility.Id, facility.SourceId, a.ProgrammeCode, ServicingPortalVocabulary.ParticipantType(facility.BorrowerType),
                a.SourceApplicationId, facility.BorrowerPartyId, facility.FacilityReference, facility.CbsLoanAccountNumber, facility.Currency, a.Season,
                RhshfCallbackEventType.ProgrammeBooked, ServicingPortalEventWriter.ProgrammeBookedKey(facility.Id), at, a.CorrelationId,
                ServicingPortalEventWriter.ProgrammeBookedPayload(facility, payload), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Programme facility {Reference}: PROGRAMME_FACILITY_BOOKED could not be raised.", facility.FacilityReference);
        }
    }

    public async Task ExceptionAsync(ProgrammeFinancingApplication a, ProgrammeParticipant applicant, ServicingReconciliationException x, DateTime at,
        CancellationToken ct)
    {
        try
        {
            if (!await OnAsync(a.ProgrammeCode, ct))
                return;
            var payload = Describe(a, applicant, a.Status.ToString(), x.Detail) with
            {
                ExceptionType = x.ExceptionType.ToString(),
                ExceptionReference = x.DisplayReference,
            };
            await _writer.RaiseProgrammeAsync(a.Id, a.Id, a.ProgrammeCode, ApplicantType(applicant),
                a.SourceApplicationId, applicant.SourceParticipantId, a.Reference, null, a.Currency, a.Season, RhshfCallbackEventType.ProgrammeException,
                $"PX:{x.Id:N}", at, a.CorrelationId, payload, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Programme application {Reference}: PROGRAMME_EXCEPTION_RAISED could not be raised.", a.Reference);
        }
    }
}

/// <summary>
/// Opens the programme adapters' exceptions in the one exception register (CRMS-LR-019 A19-EXC, LR-014 X1). Held on the facility when
/// there is one, else on the programme application's id (never a facility's). Once per subject and type while one is open. None clears
/// itself (<see cref="ServicingReconciliationRules.IsProgrammeCheck"/>); each is closed by the register's two-person resolution.
/// The caller saves.
/// </summary>
public class ProgrammeExceptions
{
    private readonly ILoanServicingRepository _servicing;

    public ProgrammeExceptions(ILoanServicingRepository servicing) => _servicing = servicing;

    public async Task<ServicingReconciliationException?> OpenAsync(Guid subjectId, string reference, ServicingExceptionType type,
        ServicingExceptionSeverity severity, string expected, string actual, string detail, string subjectKey, DateTime at, CancellationToken ct)
    {
        var open = (await _servicing.GetExceptionsAsync(subjectId, ct))
            .FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open && x.ExceptionType == type && x.SubjectKey == subjectKey);
        if (open is not null)
            return null;
        var x = ServicingReconciliationException.Open(subjectId, reference, type, severity, expected, actual, detail, null, at,
            "Programme Operations", subjectKey);
        await _servicing.AddExceptionAsync(x, ct);
        return x;
    }
}
