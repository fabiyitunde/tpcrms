using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Historical;

/// <summary>Builds the detail view of one onboarding (CRMS-LR-015 H-API "preview opening balance", "get source records",
/// "get exceptions"). Loads one thing after another on the one context.</summary>
public static class HistoricalOnboardingRead
{
    public static async Task<HistoricalOnboardingDetailDto> DetailAsync(IHistoricalOnboardingRepository repo, HistoricalFacilityOnboarding o, CancellationToken ct)
    {
        var snapshot = o.CurrentSnapshotId is { } sid ? await repo.GetSnapshotAsync(sid, ct) : null;
        var exceptions = await repo.GetExceptionsAsync(o.Id, ct);
        var certs = await repo.GetCertificationsAsync(o.Id, ct);
        var pack = o.CurrentPackId is { } pid ? await repo.GetPackAsync(pid, ct) : null;
        var snapshotDto = snapshot is null ? null : HistoricalSnapshotDto.From(snapshot);
        var differences = snapshotDto?.Attributions
            .Where(a => a.Status is not (nameof(HistoricalAttributionStatus.Counted) or nameof(HistoricalAttributionStatus.InformationOnly))).ToList() ?? [];
        return new HistoricalOnboardingDetailDto(HistoricalOnboardingSummaryDto.From(o), snapshotDto, differences,
            exceptions.Select(HistoricalExceptionDto.From).ToList(), certs.Select(OpeningBalanceCertificationDto.From).ToList(),
            pack is null ? null : HistoricalEvidencePackDto.From(pack));
    }
}

public record ListHistoricalOnboardingsQuery(HistoricalOnboardingStatus? Status, int Take = 100) : IRequest<ApplicationResult<List<HistoricalOnboardingSummaryDto>>>;

public class ListHistoricalOnboardingsHandler : IRequestHandler<ListHistoricalOnboardingsQuery, ApplicationResult<List<HistoricalOnboardingSummaryDto>>>
{
    private readonly IHistoricalOnboardingRepository _repo;

    public ListHistoricalOnboardingsHandler(IHistoricalOnboardingRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<HistoricalOnboardingSummaryDto>>> Handle(ListHistoricalOnboardingsQuery q, CancellationToken ct = default) =>
        ApplicationResult<List<HistoricalOnboardingSummaryDto>>.Success((await _repo.ListAsync(q.Status, q.Take, ct))
            .Select(HistoricalOnboardingSummaryDto.From).ToList());
}

public record GetHistoricalOnboardingQuery(Guid OnboardingId) : IRequest<ApplicationResult<HistoricalOnboardingDetailDto>>;

public class GetHistoricalOnboardingHandler : IRequestHandler<GetHistoricalOnboardingQuery, ApplicationResult<HistoricalOnboardingDetailDto>>
{
    private readonly IHistoricalOnboardingRepository _repo;

    public GetHistoricalOnboardingHandler(IHistoricalOnboardingRepository repo) => _repo = repo;

    public async Task<ApplicationResult<HistoricalOnboardingDetailDto>> Handle(GetHistoricalOnboardingQuery q, CancellationToken ct = default)
    {
        var o = await _repo.GetAsync(q.OnboardingId, ct);
        return o is null
            ? ApplicationResult<HistoricalOnboardingDetailDto>.Failure("Historical onboarding not found.")
            : ApplicationResult<HistoricalOnboardingDetailDto>.Success(await HistoricalOnboardingRead.DetailAsync(_repo, o, ct));
    }
}

/// <summary>Every certification of an onboarding, oldest first, with its IC and FC references (H-API "certification history").</summary>
public record GetHistoricalCertificationHistoryQuery(Guid OnboardingId) : IRequest<ApplicationResult<List<OpeningBalanceCertificationDto>>>;

public class GetHistoricalCertificationHistoryHandler : IRequestHandler<GetHistoricalCertificationHistoryQuery, ApplicationResult<List<OpeningBalanceCertificationDto>>>
{
    private readonly IHistoricalOnboardingRepository _repo;

    public GetHistoricalCertificationHistoryHandler(IHistoricalOnboardingRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<OpeningBalanceCertificationDto>>> Handle(GetHistoricalCertificationHistoryQuery q, CancellationToken ct = default) =>
        ApplicationResult<List<OpeningBalanceCertificationDto>>.Success((await _repo.GetCertificationsAsync(q.OnboardingId, ct))
            .Select(OpeningBalanceCertificationDto.From).ToList());
}

/// <summary>Every step of an onboarding, in order (H-API "get audit", HIST-030).</summary>
public record GetHistoricalOnboardingAuditQuery(Guid OnboardingId) : IRequest<ApplicationResult<List<HistoricalAuditDto>>>;

public class GetHistoricalOnboardingAuditHandler : IRequestHandler<GetHistoricalOnboardingAuditQuery, ApplicationResult<List<HistoricalAuditDto>>>
{
    private readonly IHistoricalOnboardingRepository _repo;

    public GetHistoricalOnboardingAuditHandler(IHistoricalOnboardingRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<HistoricalAuditDto>>> Handle(GetHistoricalOnboardingAuditQuery q, CancellationToken ct = default) =>
        ApplicationResult<List<HistoricalAuditDto>>.Success((await _repo.GetAuditAsync(q.OnboardingId, ct)).Select(HistoricalAuditDto.From).ToList());
}

/// <summary>
/// The portal's read of one FAC's historical opening balances (CRMS-LR-015 H-PANEL, LR-016 FAC-R009): only that FAC's, found by
/// its id. Nothing is final until IC and FC have certified it and it is activated: until then the status is UNDER_CERTIFICATION
/// and no figure is given. Programme history (no booking) is HISTORY_ONLY and is never a liability.
/// </summary>
public record GetPortalHistoricalOpeningsQuery(string FacId, string? Season) : IRequest<ApplicationResult<List<PortalHistoricalOpeningDto>>>;

public class GetPortalHistoricalOpeningsHandler : IRequestHandler<GetPortalHistoricalOpeningsQuery, ApplicationResult<List<PortalHistoricalOpeningDto>>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly IFinancialSwitches _switches;

    public GetPortalHistoricalOpeningsHandler(IHistoricalOnboardingRepository repo, IFinancialSwitches switches)
    {
        _repo = repo;
        _switches = switches;
    }

    public async Task<ApplicationResult<List<PortalHistoricalOpeningDto>>> Handle(GetPortalHistoricalOpeningsQuery q, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q.FacId))
            return ApplicationResult<List<PortalHistoricalOpeningDto>>.Success([]);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, SwitchProgrammes.Rhshf, null, ct))
            return ApplicationResult<List<PortalHistoricalOpeningDto>>.Failure(HistoricalOnboardingSteps.Off);
        var list = new List<PortalHistoricalOpeningDto>();
        foreach (var o in await _repo.GetByFacAsync(q.FacId, q.Season, null, ct))
        {
            if (o.Track != FacilityTrack.Rhshf || o.FacId is null)
                continue;
            if (o.Status == HistoricalOnboardingStatus.Activated && o.CurrentCertificationId is { } cid && await _repo.GetCertificationAsync(cid, ct) is { } cert)
            {
                var payload = ActivateHistoricalFacilityHandler.Payload(cert, cert.ActivatedAt ?? o.ActivatedAt ?? o.UpdatedAt);
                list.Add(new(o.Reference, o.FacId, o.Programme, o.Season, "CERTIFIED", true, o.CaseReference, o.FacilityReference,
                    payload.CertifiedOn, cert.CutoverDate, payload));
                continue;
            }
            var status = o.Status == HistoricalOnboardingStatus.HistoryOnly ? "HISTORY_ONLY" : "UNDER_CERTIFICATION";
            list.Add(new(o.Reference, o.FacId, o.Programme, o.Season, status, false, o.CaseReference, o.FacilityReference, null, o.CutoverDate, null));
        }
        return ApplicationResult<List<PortalHistoricalOpeningDto>>.Success(list);
    }
}
