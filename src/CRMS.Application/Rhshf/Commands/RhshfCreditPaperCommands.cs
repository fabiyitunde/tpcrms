using CRMS.Application.Common;
using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Starts the credit paper for the case's current cycle, for the Credit Officer to edit. Only at
/// appraisal, and only once per cycle. The first paper is prefilled by the CRMS. A later cycle's paper
/// starts as a copy of the previous one, so the officer's writing carries over; the tab then flags every
/// figure the case has moved past. <paramref name="StartFresh"/> prefills it from the CRMS instead.
/// </summary>
public record StartRhshfCreditPaperCommand(string Reference, Guid UserId, bool StartFresh = false) : IRequest<ApplicationResult>;

public class StartRhshfCreditPaperHandler : IRequestHandler<StartRhshfCreditPaperCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfCreditPaperRepository _papers;
    private readonly RhshfCreditPaperSourceLoader _sources;
    private readonly IUnitOfWork _uow;

    public StartRhshfCreditPaperHandler(
        IRhshfCreditProfileRepository repo, IRhshfCreditPaperRepository papers,
        RhshfCreditPaperSourceLoader sources, IUnitOfWork uow)
    {
        _repo = repo;
        _papers = papers;
        _sources = sources;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(StartRhshfCreditPaperCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");
        if (profile.Status != RhshfCaseStatus.UnderReview || profile.InternalStage != RhshfInternalStage.Appraisal)
            return ApplicationResult.Failure("The credit paper is prepared while the case is at appraisal.");

        var existing = await _papers.GetByProfileAsync(profile.Id, ct);
        if (existing.Any(p => p.CycleNumber == profile.CurrentCycleNumber))
            return ApplicationResult.Failure("This cycle already has a credit paper.");

        var previous = existing.OrderByDescending(p => p.CycleNumber).FirstOrDefault();
        RhshfCreditPaperContent content;
        if (previous is not null && !request.StartFresh)
            content = previous.Content();
        else
        {
            var sources = await _sources.LoadAsync(profile, ct);
            if (sources is null)
                return ApplicationResult.Failure("The case could not be read to prefill the credit paper.");
            content = RhshfCreditPaperPrefill.Build(sources);
        }

        var version = existing.Count == 0 ? 1 : existing.Max(p => p.Version) + 1;
        var paper = RhshfCreditPaper.Start(profile.Id, profile.CurrentCycleNumber, version, request.UserId, content);
        if (paper.IsFailure)
            return ApplicationResult.Failure(paper.Error);

        await _papers.AddAsync(paper.Value, ct);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}

/// <summary>Saves the Credit Officer's edits to the current cycle's draft paper. The save names the
/// revision it was made from, so an edit from a stale window is refused rather than overwriting.</summary>
public record SaveRhshfCreditPaperCommand(
    string Reference, Guid UserId, RhshfCreditPaperContent Content, int ExpectedRevision) : IRequest<ApplicationResult>;

public class SaveRhshfCreditPaperHandler : IRequestHandler<SaveRhshfCreditPaperCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfCreditPaperRepository _papers;
    private readonly IUnitOfWork _uow;

    public SaveRhshfCreditPaperHandler(IRhshfCreditProfileRepository repo, IRhshfCreditPaperRepository papers, IUnitOfWork uow)
    {
        _repo = repo;
        _papers = papers;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(SaveRhshfCreditPaperCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");
        if (profile.Status != RhshfCaseStatus.UnderReview || profile.InternalStage != RhshfInternalStage.Appraisal)
            return ApplicationResult.Failure("The credit paper can only be edited while the case is at appraisal.");

        var paper = await _papers.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        if (paper is null)
            return ApplicationResult.Failure("This cycle has no credit paper yet.");

        var result = paper.Save(request.UserId, request.Content, request.ExpectedRevision);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
