using CRMS.Application.Common;
using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Queries;

public record GetRhshfCreditPaperQuery(string Reference) : IRequest<ApplicationResult<RhshfCreditPaperViewDto>>;

/// <param name="Paper">The current cycle's paper. Null until the Credit Officer starts it.</param>
/// <param name="Fresh">The paper as the CRMS would fill it now, for refreshing a section and for the
/// stale flags. Null once the paper is frozen, when nothing is compared any more.</param>
/// <param name="StaleFlags">Where the draft no longer matches the CRMS. Empty when there is no draft.</param>
/// <param name="EarlierVersions">Papers from earlier cycles of the case, oldest first.</param>
public record RhshfCreditPaperViewDto(
    int CycleNumber,
    bool IsAtAppraisal,
    RhshfCreditPaperDto? Paper,
    RhshfCreditPaperContent? Fresh,
    IReadOnlyList<RhshfPaperStaleFlag> StaleFlags,
    IReadOnlyList<RhshfCreditPaperVersionDto> EarlierVersions);

public record RhshfCreditPaperDto(
    Guid Id, int CycleNumber, int Version, RhshfCreditPaperStatus Status, int Revision,
    RhshfCreditPaperContent Content,
    string PreparedByName, string LastEditedByName, DateTime LastEditedAt,
    string? FrozenByName, DateTime? FrozenAt);

public record RhshfCreditPaperVersionDto(Guid Id, int CycleNumber, int Version, RhshfCreditPaperStatus Status, DateTime? FrozenAt);

public class GetRhshfCreditPaperHandler : IRequestHandler<GetRhshfCreditPaperQuery, ApplicationResult<RhshfCreditPaperViewDto>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfCreditPaperRepository _papers;
    private readonly RhshfCreditPaperSourceLoader _sources;
    private readonly IUserNameResolver _names;

    public GetRhshfCreditPaperHandler(
        IRhshfCreditProfileRepository repo, IRhshfCreditPaperRepository papers,
        RhshfCreditPaperSourceLoader sources, IUserNameResolver names)
    {
        _repo = repo;
        _papers = papers;
        _sources = sources;
        _names = names;
    }

    public async Task<ApplicationResult<RhshfCreditPaperViewDto>> Handle(GetRhshfCreditPaperQuery request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<RhshfCreditPaperViewDto>.Failure("Case not found.");

        var isAtAppraisal = profile.Status == RhshfCaseStatus.UnderReview && profile.InternalStage == RhshfInternalStage.Appraisal;
        var all = await _papers.GetByProfileAsync(profile.Id, ct);
        var paper = all.FirstOrDefault(p => p.CycleNumber == profile.CurrentCycleNumber);
        var earlier = all.Where(p => p.CycleNumber != profile.CurrentCycleNumber)
            .Select(p => new RhshfCreditPaperVersionDto(p.Id, p.CycleNumber, p.Version, p.Status, p.FrozenAt))
            .ToList();

        // Prefilling reads the whole case and calls core banking for the loan's terms, so it is only
        // done when there is something to compare with or start from: a draft, or none yet at appraisal.
        RhshfCreditPaperContent? fresh = null;
        if (paper?.Status == RhshfCreditPaperStatus.Draft || (paper is null && isAtAppraisal))
        {
            var sources = await _sources.LoadAsync(profile, ct);
            if (sources is not null)
                fresh = RhshfCreditPaperPrefill.Build(sources);
        }

        RhshfCreditPaperDto? dto = null;
        IReadOnlyList<RhshfPaperStaleFlag> flags = [];
        if (paper is not null)
        {
            var content = paper.Content();
            var ids = new List<Guid> { paper.PreparedByUserId, paper.LastEditedByUserId };
            if (paper.FrozenByUserId is { } frozenBy) ids.Add(frozenBy);
            var names = await _names.ResolveManyAsync(ids, ct);
            string Name(Guid id) => names.TryGetValue(id, out var n) ? n : "—";

            dto = new RhshfCreditPaperDto(
                paper.Id, paper.CycleNumber, paper.Version, paper.Status, paper.Revision, content,
                Name(paper.PreparedByUserId), Name(paper.LastEditedByUserId), paper.LastEditedAt,
                paper.FrozenByUserId is { } fb ? Name(fb) : null, paper.FrozenAt);

            if (paper.Status == RhshfCreditPaperStatus.Draft && fresh is not null)
                flags = RhshfCreditPaperComparer.Compare(content, fresh);
        }

        return ApplicationResult<RhshfCreditPaperViewDto>.Success(new RhshfCreditPaperViewDto(
            profile.CurrentCycleNumber, isAtAppraisal, dto, fresh, flags, earlier));
    }
}
