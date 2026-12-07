using CRMS.Application.Namp.Authorization;
using CRMS.Application.Common;
using CRMS.Application.CreditBureau.Interfaces;
using CRMS.Application.Namp.DTOs;
using CRMS.Application.Namp.Interfaces;
using CRMS.Application.Namp.Queries;
using CRMS.Application.OfferLetter.Interfaces;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Committee;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Application.Namp.Commands;

// ── Stage 1: Submit ────────────────────────────────────────────────────────

public record SubmitNampApplicationCommand(Guid NampApplicationId, Guid UserId)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class SubmitNampApplicationHandler
    : IRequestHandler<SubmitNampApplicationCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly ICreditCheckOutbox _outbox;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public SubmitNampApplicationHandler(INampApplicationRepository repo, ICreditCheckOutbox outbox, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _outbox = outbox;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        SubmitNampApplicationCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Submit, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.Submit(request.UserId);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        // Enqueue bureau checks atomically — background service picks this up within 30 seconds.
        // Committed in the same SaveChanges as the status change so no outbox entry is lost.
        await _outbox.EnqueueForNampAsync(app.Id, request.UserId, ct);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 2: Financial Appraisal Decision ─────────────────────────────────

public record SubmitNampFinancialAppraisalCommand(
    Guid NampApplicationId,
    Guid UserId,
    bool IsApproved,
    string? Note
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class SubmitNampFinancialAppraisalHandler
    : IRequestHandler<SubmitNampFinancialAppraisalCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly IBureauReportRepository _bureauRepo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public SubmitNampFinancialAppraisalHandler(INampApplicationRepository repo, IBureauReportRepository bureauRepo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _bureauRepo = bureauRepo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        SubmitNampFinancialAppraisalCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.FinancialAppraisal, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var report = await _repo.GetFinancialAppraisalReportAsync(request.NampApplicationId, ct);
        if (report is null)
            return ApplicationResult<NampApplicationDto>.Failure("Financial appraisal report must be saved before submitting a decision.");

        var bureauReports = await _bureauRepo.GetByNampApplicationIdAsync(request.NampApplicationId, ct);
        var hasBureauResult = bureauReports.Any(r =>
            r.Status == BureauReportStatus.Completed ||
            r.Status == BureauReportStatus.NotFound);
        if (!hasBureauResult)
            return ApplicationResult<NampApplicationDto>.Failure("Credit bureau checks must be run before submitting a financial appraisal decision. Go to the Bureau tab and run checks first.");

        var result = app.SubmitFinancialAppraisal(request.UserId, request.IsApproved, request.Note);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 2b: Return Financial Appraisal to Loan Officer ─────────────────

public record ReturnNampFinancialAppraisalCommand(
    Guid NampApplicationId,
    Guid UserId,
    string Reason
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class ReturnNampFinancialAppraisalHandler
    : IRequestHandler<ReturnNampFinancialAppraisalCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public ReturnNampFinancialAppraisalHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        ReturnNampFinancialAppraisalCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.FinancialAppraisal, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.ReturnFinancialAppraisalToLoanOfficer(request.UserId, request.Reason);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 3: Risk Review ──────────────────────────────────────────────────

public record ApproveNampRiskReviewCommand(
    Guid NampApplicationId,
    Guid UserId,
    string? Note
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class ApproveNampRiskReviewHandler
    : IRequestHandler<ApproveNampRiskReviewCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public ApproveNampRiskReviewHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        ApproveNampRiskReviewCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.RiskReview, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.ApproveRiskReview(request.UserId, request.Note);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

public record ReturnNampRiskReviewCommand(
    Guid NampApplicationId,
    Guid UserId,
    string Reason
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class ReturnNampRiskReviewHandler
    : IRequestHandler<ReturnNampRiskReviewCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public ReturnNampRiskReviewHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        ReturnNampRiskReviewCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.RiskReview, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.ReturnFromRiskReview(request.UserId, request.Reason);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

public record DeclineNampRiskReviewCommand(
    Guid NampApplicationId,
    Guid UserId,
    string Reason
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class DeclineNampRiskReviewHandler
    : IRequestHandler<DeclineNampRiskReviewCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public DeclineNampRiskReviewHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        DeclineNampRiskReviewCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.RiskReview, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.DeclineAtRiskReview(request.UserId, request.Reason);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 4a: Circulate to Committee ─────────────────────────────────────

public record NampCommitteeMemberInput(Guid UserId, string UserName, string Role, bool IsChairperson = false);

public record CirculateNampToCommitteeCommand(
    Guid NampApplicationId,
    Guid CirculatedByUserId,
    List<NampCommitteeMemberInput> Members,
    int RequiredVotes,
    int MinimumApprovalVotes,
    int DeadlineHours = 72
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class CirculateNampToCommitteeHandler
    : IRequestHandler<CirculateNampToCommitteeCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly ICommitteeReviewRepository _committeeRepo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public CirculateNampToCommitteeHandler(
        INampApplicationRepository repo,
        ICommitteeReviewRepository committeeRepo,
        INampStageAuthorizer auth,
        IUnitOfWork uow)
    {
        _repo = repo;
        _committeeRepo = committeeRepo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        CirculateNampToCommitteeCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.CirculatedByUserId, NampStageAction.CirculateToCommittee, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var committeeType = app.CommitteeTier switch
        {
            NampCommitteeTier.Branch => CommitteeType.BranchCredit,
            NampCommitteeTier.Zonal => CommitteeType.ZonalCredit,
            NampCommitteeTier.Regional => CommitteeType.RegionalCredit,
            NampCommitteeTier.HeadOffice => CommitteeType.HeadOfficeCredit,
            _ => throw new InvalidOperationException($"Unknown tier: {app.CommitteeTier}")
        };

        // Use Guid.Empty as loanApplicationId — NAMP applications are not LoanApplications
        var review = CommitteeReview.Create(
            loanApplicationId: Guid.Empty,
            applicationNumber: app.ApplicationNumber,
            committeeType: committeeType,
            circulatedByUserId: request.CirculatedByUserId,
            requiredVotes: request.RequiredVotes,
            minimumApprovalVotes: request.MinimumApprovalVotes,
            deadlineHours: request.DeadlineHours);

        if (review.IsFailure)
            return ApplicationResult<NampApplicationDto>.Failure(review.Error);

        var committeeReview = review.Value;
        foreach (var m in request.Members)
        {
            var addResult = committeeReview.AddMember(m.UserId, m.UserName, m.Role, m.IsChairperson);
            if (addResult.IsFailure)
                return ApplicationResult<NampApplicationDto>.Failure($"Could not add member {m.UserName}: {addResult.Error}");
        }

        // Auto-start voting immediately upon circulation
        var startResult = committeeReview.StartVoting();
        if (startResult.IsFailure)
            return ApplicationResult<NampApplicationDto>.Failure(startResult.Error);

        await _committeeRepo.AddAsync(committeeReview, ct);

        var circulateResult = app.CirculateToCommittee(committeeReview.Id, request.CirculatedByUserId);
        if (circulateResult.IsFailure)
            return ApplicationResult<NampApplicationDto>.Failure(circulateResult.Error);

        app.SetAuditInfo(request.CirculatedByUserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 4b: Cast Individual Committee Vote ───────────────────────────────

public record CastNampCommitteeVoteCommand(
    Guid CommitteeReviewId,
    Guid UserId,
    string Vote,
    string? Comment
) : IRequest<ApplicationResult<NampCommitteeReviewDto>>;

public class CastNampCommitteeVoteHandler
    : IRequestHandler<CastNampCommitteeVoteCommand, ApplicationResult<NampCommitteeReviewDto>>
{
    private readonly ICommitteeReviewRepository _committeeRepo;
    private readonly INampApplicationRepository _nampRepo;
    private readonly IUnitOfWork _uow;

    public CastNampCommitteeVoteHandler(
        ICommitteeReviewRepository committeeRepo,
        INampApplicationRepository nampRepo,
        IUnitOfWork uow)
    {
        _committeeRepo = committeeRepo;
        _nampRepo = nampRepo;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampCommitteeReviewDto>> Handle(
        CastNampCommitteeVoteCommand request, CancellationToken ct = default)
    {
        var review = await _committeeRepo.GetByIdAsync(request.CommitteeReviewId, ct);
        if (review is null) return ApplicationResult<NampCommitteeReviewDto>.Failure("Committee review not found.");

        if (!Enum.TryParse<CommitteeVote>(request.Vote, ignoreCase: true, out var vote))
            return ApplicationResult<NampCommitteeReviewDto>.Failure($"Invalid vote value: '{request.Vote}'.");

        var result = review.CastVote(request.UserId, vote, request.Comment);
        if (result.IsFailure) return ApplicationResult<NampCommitteeReviewDto>.Failure(result.Error);

        var outcome = await NampCommitteeOutcome.RecordIfVotingCompleteAsync(review, _nampRepo, request.UserId, ct);
        if (outcome.IsFailure) return ApplicationResult<NampCommitteeReviewDto>.Failure(outcome.Error);

        _committeeRepo.Update(review);
        await _uow.SaveChangesAsync(ct);

        var dto = new NampCommitteeReviewDto(
            review.Id, review.CommitteeType.ToString(), review.Status.ToString(),
            review.CirculatedAt, review.DeadlineAt, review.RequiredVotes, review.MinimumApprovalVotes,
            review.ApprovalVotes, review.RejectionVotes, review.AbstainVotes, review.PendingVotes,
            review.HasQuorum, review.HasMajorityApproval, review.IsOverdue,
            review.Members.Select(m => new NampCommitteeMemberViewDto(
                m.UserId, m.UserName, m.Role, m.IsChairperson, m.AssignedAt,
                m.Vote?.ToString(), m.VotedAt, m.VoteComment
            )).ToList()
        );
        return ApplicationResult<NampCommitteeReviewDto>.Success(dto);
    }
}

/// <summary>
/// Moves a NAMP case on once its committee has finished voting: to Ratification on a majority, or to
/// the tier's declined status otherwise. Called from every path that can cast the final vote.
/// <para>
/// There are two of those paths. The NAMP case page uses <see cref="CastNampCommitteeVoteHandler"/>;
/// Committee &gt; My Votes lists NAMP reviews alongside corporate ones and votes through the shared
/// <see cref="Committee.Commands.CastVoteHandler"/>. Until that second path called this too, a final vote
/// cast from My Votes closed the review but left the case at Committee Circulation with nothing to
/// move it, which is what stranded a case in production in November 2026.
/// </para>
/// </summary>
public static class NampCommitteeOutcome
{
    public static async Task<Result> RecordIfVotingCompleteAsync(
        CommitteeReview review, INampApplicationRepository nampRepo, Guid userId, CancellationToken ct)
    {
        if (review.Status != CommitteeReviewStatus.VotingComplete)
            return Result.Success();

        var app = await nampRepo.GetByCommitteeReviewIdAsync(review.Id, ct);
        if (app is null)
            return Result.Failure("The vote was recorded, but the NAMP case this committee review belongs to could not be found.");

        var recorded = app.RecordCommitteeOutcome(userId, review.HasMajorityApproval, note: null);
        if (recorded.IsFailure)
            return Result.Failure($"The vote was recorded, but the case could not be moved on: {recorded.Error}");

        app.SetAuditInfo(userId.ToString());
        return Result.Success();
    }
}

// ── Stage 4c: Return a circulating committee case for rework ──────────────

/// <summary>
/// Sends a case back from committee circulation to the Loan Officer, Credit Officer or Risk Officer,
/// with a compulsory reason the receiving officer is shown.
/// <para>
/// Deliberately not a committee action. Returning a case unwinds votes already cast, so it sits with
/// the tier's ratifier — the manager who holds credit authority over that case anyway — rather than
/// with the chairperson or a voting member. SystemAdmin is allowed as a break-glass for when the
/// ratifier is unavailable; both are recorded by name either way.
/// </para>
/// </summary>
public record ReturnNampFromCommitteeCommand(
    Guid NampApplicationId,
    Guid UserId,
    NampCommitteeReturnTarget Target,
    string Reason
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class ReturnNampFromCommitteeHandler
    : IRequestHandler<ReturnNampFromCommitteeCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly ICommitteeReviewRepository _committeeRepo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public ReturnNampFromCommitteeHandler(
        INampApplicationRepository repo, ICommitteeReviewRepository committeeRepo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _committeeRepo = committeeRepo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        ReturnNampFromCommitteeCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.ReturnFromCommittee, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        // Close the round before moving the case, so a failure here cannot leave a detached review
        // still marked as voting. Deferred is the shared enum's existing "requires more information"
        // decision — the round is recorded as concluded without approval, not deleted.
        var reviewId = app.CurrentCommitteeReviewId;
        if (reviewId.HasValue)
        {
            var review = await _committeeRepo.GetByIdAsync(reviewId.Value, ct);
            if (review is not null)
            {
                // Supersede, not RecordDecision: a case can be returned before quorum is reached,
                // and a formal decision requires it. The rationale carries the same reason the
                // officer will see, so the closed round explains itself to whoever reads the
                // committee history later.
                var superseded = review.Supersede(request.UserId, $"Returned for rework: {request.Reason}");
                if (superseded.IsFailure)
                    return ApplicationResult<NampApplicationDto>.Failure(superseded.Error);

                _committeeRepo.Update(review);
            }
        }

        var result = app.ReturnFromCommittee(request.UserId, request.Target, request.Reason);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 5: Ratification ─────────────────────────────────────────────────

public record RatifyNampDecisionCommand(
    Guid NampApplicationId,
    Guid UserId,
    string BankName,
    string BranchName,
    string? Note = null
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class RatifyNampDecisionHandler
    : IRequestHandler<RatifyNampDecisionCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly ILoanProductRepository _productRepo;
    private readonly IFineractDirectService _fineractService;
    private readonly INampOfferLetterPdfGenerator _pdfGenerator;
    private readonly INampLeaseAgreementPdfGenerator _leasePdfGenerator;
    private readonly INampGpsConsentFormPdfGenerator _gpsPdfGenerator;
    private readonly INampDocumentTemplateRepository _templateRepo;
    private readonly IFileStorageService _fileStorage;
    private readonly IUnitOfWork _uow;
    private readonly IFinancialSwitches? _switches;
    private readonly ProductCatalog.Versions.IProductVersionGate? _productGate;

    public RatifyNampDecisionHandler(
        INampApplicationRepository repo,
        ILoanProductRepository productRepo,
        IFineractDirectService fineractService,
        INampOfferLetterPdfGenerator pdfGenerator,
        INampLeaseAgreementPdfGenerator leasePdfGenerator,
        INampGpsConsentFormPdfGenerator gpsPdfGenerator,
        INampDocumentTemplateRepository templateRepo,
        IFileStorageService fileStorage,
        INampStageAuthorizer auth,
        IUnitOfWork uow,
        IFinancialSwitches? switches = null,
        ProductCatalog.Versions.IProductVersionGate? productGate = null)
    {
        _switches = switches;
        _productGate = productGate;
        _repo = repo;
        _productRepo = productRepo;
        _fineractService = fineractService;
        _pdfGenerator = pdfGenerator;
        _leasePdfGenerator = leasePdfGenerator;
        _gpsPdfGenerator = gpsPdfGenerator;
        _templateRepo = templateRepo;
        _fileStorage = fileStorage;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        RatifyNampDecisionCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Ratification, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        if (app.LoanAmount is null or <= 0)
            return ApplicationResult<NampApplicationDto>.Failure("Loan amount must be set before ratification.");

        // ── Resolve product, interest rate and tenor from Fineract ────────────
        // Fineract is the source of truth for both values. Always fetch the live
        // product so we use current figures rather than values cached at recall.
        var fineractProductId = app.FineractProductId ?? 0;
        if (fineractProductId <= 0)
        {
            var product = await _productRepo.GetByIdAsync(app.LoanProductId, ct);
            fineractProductId = product?.FineractProductId ?? 0;
        }

        if (fineractProductId <= 0)
            return ApplicationResult<NampApplicationDto>.Failure(
                "No Fineract product linked to this application. Cannot resolve interest rate or tenor.");

        var productsResult = await _fineractService.GetLoanProductsAsync(activeOnly: false, ct);
        if (!productsResult.IsSuccess)
            return ApplicationResult<NampApplicationDto>.Failure(
                $"Could not fetch Fineract product catalogue: {productsResult.Error}");

        var fineractProduct = productsResult.Value.FirstOrDefault(p => p.Id == fineractProductId);
        if (fineractProduct is null)
            return ApplicationResult<NampApplicationDto>.Failure(
                $"Fineract product {fineractProductId} not found in catalogue.");

        var interestRate = fineractProduct.AnnualInterestRate;
        // In months: the product's number of repayments times its repayment interval.
        var tenorMonths  = fineractProduct.DefaultNumberOfRepayments * Math.Max(1, fineractProduct.RepaymentEvery);

        // Product versions (CRMS-LR-002), only while ProductVersioningEnabled is on: the offer is made on the
        // version in force today, or not at all. Asked before anything on the application changes.
        var productGate = await NampProductGate.CheckAsync(_productGate, app, tenorMonths, "Offer", null, ct);
        if (!productGate.Allowed)
            return ApplicationResult<NampApplicationDto>.Failure(productGate.Refusal!);
        if (productGate.Version is { } offerVersion)
            app.RecordOfferProductVersion(offerVersion.Id, offerVersion.VersionNumber);

        // Lock both onto the application so downstream steps (offer letter, deployment) read from the app
        app.SetApprovedInterestRate(interestRate);
        app.SetResolvedTenor(tenorMonths);

        // ── Calculate repayment schedule ───────────────────────────────────────
        // The schedule of the loan deployment will book: same product, customer, amount, tenor and rate.
        var scheduleResult = await _fineractService.PreviewBookingScheduleAsync(new LoanSchedulePreviewRequest(
            ClientId: app.FineractClientId ?? 0,
            ProductId: fineractProductId,
            Principal: app.LoanAmount.Value,
            TenorMonths: tenorMonths,
            InterestRatePerAnnum: interestRate,
            ExpectedDisbursementDate: DateTime.Today.AddDays(14)), ct);
        if (scheduleResult.IsFailure)
            return ApplicationResult<NampApplicationDto>.Failure(
                $"Failed to calculate repayment schedule: {scheduleResult.Error}");

        var schedule = scheduleResult.Value;
        var methodWording = await _switches.SwitchedOnAsync(FinancialSwitchNames.ProductMethodWording, ct);
        var scheduleSource = methodWording
            ? RepaymentMethodWording.Source(schedule.FromCoreBanking)
            : schedule.SourceLabel;
        // The same figure the portal is sent (NampOfferFigures), so letter and portal agree.
        var monthlyInstallment = Services.NampOfferFigures.LetterInstalment(schedule);

        // ── Fetch document templates (gracefully fall back if not seeded yet) ──
        var tokenVars = new Dictionary<string, string>
        {
            ["ApplicationNumber"] = app.ApplicationNumber,
            ["Date"]              = DateTime.UtcNow.ToString("dd-MMM-yyyy"),
            ["ApplicantName"]     = app.ApplicantName,
            ["BoaAccountNumber"]  = app.BoaAccountNumber,
            ["EquipmentDescription"] = app.EquipmentDescription,
            ["EquipmentValue"]    = $"{app.EquipmentValue:N2}",
            ["LoanAmount"]        = app.LoanAmount.HasValue ? $"{app.LoanAmount:N2}" : "—",
            ["EquityAmount"]      = app.EquityAmount.HasValue ? $"{app.EquityAmount:N2}" : "—",
            ["TenorMonths"]       = tenorMonths.ToString(),
            ["InterestRate"]      = $"{interestRate:N2}",
            ["MonthlyInstallment"] = $"{monthlyInstallment:N2}",
            ["BranchName"]        = request.BranchName,
        };

        var offerTemplate = await _templateRepo.GetByTypeAsync(NampDocumentType.OfferLetter, ct);
        var leaseTemplate = await _templateRepo.GetByTypeAsync(NampDocumentType.LeaseAgreement, ct);
        var gpsTemplate   = await _templateRepo.GetByTypeAsync(NampDocumentType.GpsConsentForm, ct);

        // ── Build and generate offer letter PDF ────────────────────────────────
        var offerData = new NampOfferLetterData(
            ApplicationNumber: app.ApplicationNumber,
            ApplicationReference: app.ApplicationReference,
            GeneratedDate: DateTime.UtcNow,
            ApplicantName: app.ApplicantName,
            BoaAccountNumber: app.BoaAccountNumber,
            ApplicantCategory: app.ApplicantCategory.ToString(),
            EquipmentDescription: app.EquipmentDescription,
            EquipmentValue: app.EquipmentValue,
            LoanAmount: app.LoanAmount,
            EquityAmount: app.EquityAmount,
            EquityPercent: app.EquityPercent,
            TenorMonths: tenorMonths,
            InterestRatePerAnnum: interestRate,
            LoanPurpose: app.LoanPurpose,
            CommitteeConditions: app.CommitteeDecisionNote,
            BankName: request.BankName,
            BranchName: request.BranchName,
            RepaymentSchedule: schedule.Installments.Select(i => new ScheduleInstallmentData(
                InstallmentNumber: i.PeriodNumber,
                DueDate: i.DueDate,
                Principal: i.PrincipalDue,
                Interest: i.InterestDue,
                TotalPayment: i.TotalDue,
                OutstandingBalance: i.OutstandingBalance
            )).ToList(),
            TotalPrincipal: schedule.TotalPrincipal,
            TotalInterest: schedule.TotalInterest,
            TotalRepayment: schedule.TotalRepayment,
            MonthlyInstallment: monthlyInstallment,
            ScheduleSource: scheduleSource,
            RenderedIntro: offerTemplate?.RenderBody(tokenVars),
            RenderedConditions: offerTemplate?.RenderConditions(tokenVars),
            RepaymentFrequency: methodWording ? RepaymentMethodWording.Frequency(fineractProduct) : null,
            AmortizationMethod: methodWording ? RepaymentMethodWording.Method(fineractProduct) : null,
            EstimateNotice: methodWording && !schedule.FromCoreBanking ? RepaymentMethodWording.EstimateNotice : null,
            IndicativeNotice: await IndicativePreview.NoticeAsync(_switches, ct)
        );

        var pdfBytes = await _pdfGenerator.GenerateAsync(offerData, ct);
        var fileName = $"NAMP_OfferLetter_{app.ApplicationNumber}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf";
        var storagePath = await _fileStorage.UploadAsync(
            "namp-offerletters",
            $"{app.ApplicationNumber}/{fileName}",
            pdfBytes,
            "application/pdf",
            ct);

        // ── Generate lease agreement PDF ──────────────────────────────────────
        string? leaseStoragePath = null;
        if (leaseTemplate is not null)
        {
            var leaseData = new NampAgreementDocumentData(
                ApplicationNumber: app.ApplicationNumber,
                DocumentTitle: leaseTemplate.Title,
                GeneratedDate: DateTime.UtcNow,
                ApplicantName: app.ApplicantName,
                BoaAccountNumber: app.BoaAccountNumber,
                EquipmentDescription: app.EquipmentDescription,
                EquipmentValue: app.EquipmentValue,
                LoanAmount: app.LoanAmount,
                EquityAmount: app.EquityAmount,
                TenorMonths: tenorMonths,
                InterestRatePerAnnum: interestRate,
                MonthlyInstallment: monthlyInstallment,
                BankName: request.BankName,
                BranchName: request.BranchName,
                RenderedBody: leaseTemplate.RenderBody(tokenVars)
            );
            var leaseBytes = await _leasePdfGenerator.GenerateAsync(leaseData, ct);
            var leaseFileName = $"NAMP_LeaseAgreement_{app.ApplicationNumber}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf";
            leaseStoragePath = await _fileStorage.UploadAsync(
                "namp-offerletters",
                $"{app.ApplicationNumber}/{leaseFileName}",
                leaseBytes,
                "application/pdf",
                ct);
        }

        // ── Generate GPS consent form PDF ─────────────────────────────────────
        string? gpsStoragePath = null;
        if (gpsTemplate is not null)
        {
            var gpsData = new NampAgreementDocumentData(
                ApplicationNumber: app.ApplicationNumber,
                DocumentTitle: gpsTemplate.Title,
                GeneratedDate: DateTime.UtcNow,
                ApplicantName: app.ApplicantName,
                BoaAccountNumber: app.BoaAccountNumber,
                EquipmentDescription: app.EquipmentDescription,
                EquipmentValue: app.EquipmentValue,
                LoanAmount: app.LoanAmount,
                EquityAmount: app.EquityAmount,
                TenorMonths: tenorMonths,
                InterestRatePerAnnum: interestRate,
                MonthlyInstallment: monthlyInstallment,
                BankName: request.BankName,
                BranchName: request.BranchName,
                RenderedBody: gpsTemplate.RenderBody(tokenVars)
            );
            var gpsBytes = await _gpsPdfGenerator.GenerateAsync(gpsData, ct);
            var gpsFileName = $"NAMP_GpsConsentForm_{app.ApplicationNumber}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf";
            gpsStoragePath = await _fileStorage.UploadAsync(
                "namp-offerletters",
                $"{app.ApplicationNumber}/{gpsFileName}",
                gpsBytes,
                "application/pdf",
                ct);
        }

        var result = app.Ratify(request.UserId, storagePath, request.Note, leaseStoragePath, gpsStoragePath);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

public record DeclineNampRatificationCommand(
    Guid NampApplicationId,
    Guid UserId,
    string? Note
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class DeclineNampRatificationHandler
    : IRequestHandler<DeclineNampRatificationCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public DeclineNampRatificationHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        DeclineNampRatificationCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Ratification, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.DeclineRatification(request.UserId, request.Note);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 5b: Offer ───────────────────────────────────────────────────────

public record RecordNampOfferAcceptanceCommand(Guid NampApplicationId, Guid UserId)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class RecordNampOfferAcceptanceHandler
    : IRequestHandler<RecordNampOfferAcceptanceCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public RecordNampOfferAcceptanceHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        RecordNampOfferAcceptanceCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Offer, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.RecordOfferAcceptance(request.UserId);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        // Auto-route to LegalClearance in the same transaction
        var legalResult = app.BeginLegalClearance(request.UserId);
        if (legalResult.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(legalResult.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 5c: Legal Clearance ─────────────────────────────────────────────

public record GrantNampLegalClearanceCommand(Guid NampApplicationId, Guid UserId, string? Note)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class GrantNampLegalClearanceHandler
    : IRequestHandler<GrantNampLegalClearanceCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly INampPreDeploymentChecklistTemplateRepository _templateRepo;
    private readonly IUnitOfWork _uow;

    public GrantNampLegalClearanceHandler(
        INampApplicationRepository repo,
        INampPreDeploymentChecklistTemplateRepository templateRepo,
        INampStageAuthorizer auth,
        IUnitOfWork uow)
    {
        _repo = repo;
        _templateRepo = templateRepo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        GrantNampLegalClearanceCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.LegalClearance, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.GrantLegalClearance(request.UserId, request.Note);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        // Seed pre-deployment checklist items (skip if already seeded)
        if (!app.PreDeploymentChecklist.Any())
        {
            var templates = await _templateRepo.GetAllAsync(ct);
            var items = templates
                .Where(t => t.IsActive)
                .OrderBy(t => t.SortOrder)
                .Select(t => NampPreDeploymentChecklistItem.FromTemplate(app.Id, t))
                .ToList();

            if (items.Count > 0)
                await _repo.AddPreDeploymentChecklistItemsAsync(items, ct);
        }

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

public record ReturnFromNampLegalCommand(Guid NampApplicationId, Guid UserId, string Note)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class ReturnFromNampLegalHandler
    : IRequestHandler<ReturnFromNampLegalCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public ReturnFromNampLegalHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        ReturnFromNampLegalCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.LegalClearance, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.ReturnFromLegal(request.UserId, request.Note);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

public record ResubmitToNampLegalCommand(Guid NampApplicationId, Guid UserId)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class ResubmitToNampLegalHandler
    : IRequestHandler<ResubmitToNampLegalCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public ResubmitToNampLegalHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        ResubmitToNampLegalCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.LegalClearance, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.ResubmitToLegal(request.UserId);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

public record DeclineNampLegalCommand(Guid NampApplicationId, Guid UserId, string Note)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class DeclineNampLegalHandler
    : IRequestHandler<DeclineNampLegalCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public DeclineNampLegalHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        DeclineNampLegalCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.LegalClearance, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.DeclineLegal(request.UserId, request.Note);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

public record LapseNampOfferCommand(Guid NampApplicationId, Guid UserId)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class LapseNampOfferHandler
    : IRequestHandler<LapseNampOfferCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public LapseNampOfferHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        LapseNampOfferCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Offer, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.LapseOffer(request.UserId);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 6: Pre-Deployment Verification ──────────────────────────────────

public record BeginNampPreDeploymentVerificationCommand(Guid NampApplicationId, Guid UserId)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class BeginNampPreDeploymentVerificationHandler
    : IRequestHandler<BeginNampPreDeploymentVerificationCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly INampPreDeploymentChecklistTemplateRepository _templateRepo;
    private readonly IUnitOfWork _uow;

    public BeginNampPreDeploymentVerificationHandler(
        INampApplicationRepository repo,
        INampPreDeploymentChecklistTemplateRepository templateRepo,
        INampStageAuthorizer auth,
        IUnitOfWork uow)
    {
        _repo = repo;
        _templateRepo = templateRepo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        BeginNampPreDeploymentVerificationCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Deployment, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.BeginPreDeploymentVerification(request.UserId);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        // Seed checklist items from active templates (skip if already seeded)
        if (!app.PreDeploymentChecklist.Any())
        {
            var templates = await _templateRepo.GetAllAsync(ct);
            var items = templates
                .Where(t => t.IsActive)
                .OrderBy(t => t.SortOrder)
                .Select(t => NampPreDeploymentChecklistItem.FromTemplate(app.Id, t))
                .ToList();

            if (items.Count > 0)
                await _repo.AddPreDeploymentChecklistItemsAsync(items, ct);
        }

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

public record CompleteNampPreDeploymentVerificationCommand(
    Guid NampApplicationId,
    Guid UserId,
    string? Note
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class CompleteNampPreDeploymentVerificationHandler
    : IRequestHandler<CompleteNampPreDeploymentVerificationCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public CompleteNampPreDeploymentVerificationHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        CompleteNampPreDeploymentVerificationCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Deployment, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.CompletePreDeploymentVerification(request.UserId, request.Note);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 6: Deployment ───────────────────────────────────────────────────

public record ConfirmNampDeploymentCommand(
    Guid NampApplicationId,
    Guid UserId,
    bool GpsActivated,
    string? Note
) : IRequest<ApplicationResult<NampApplicationDto>>;

public class ConfirmNampDeploymentHandler
    : IRequestHandler<ConfirmNampDeploymentCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly ILoanProductRepository _productRepo;
    private readonly IFineractDirectService _fineractService;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<ConfirmNampDeploymentHandler> _logger;
    private readonly IFinancialSwitches _switches;
    private readonly IFacilityBookingRecorder? _facilities;
    private readonly ProductCatalog.Versions.IProductVersionGate? _productGate;
    private readonly Servicing.Booking.IFacilityBookingGate? _bookingGate;

    public ConfirmNampDeploymentHandler(
        INampApplicationRepository repo,
        INampStageAuthorizer auth,
        ILoanProductRepository productRepo,
        IFineractDirectService fineractService,
        IUnitOfWork uow,
        ILogger<ConfirmNampDeploymentHandler> logger,
        IFinancialSwitches switches,
        IFacilityBookingRecorder? facilities = null,
        ProductCatalog.Versions.IProductVersionGate? productGate = null,
        Servicing.Booking.IFacilityBookingGate? bookingGate = null)
    {
        _repo           = repo;
        _auth           = auth;
        _productRepo    = productRepo;
        _fineractService = fineractService;
        _uow            = uow;
        _logger         = logger;
        _switches       = switches;
        _facilities     = facilities;
        _productGate    = productGate;
        _bookingGate    = bookingGate;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        ConfirmNampDeploymentCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Deployment, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        // The stage check ConfirmDeployment makes, made before booking rather than after (CRMSQA#7): a
        // loan booked for an application that then cannot be deployed was left with nothing recording it.
        var claimStage = await _switches.IsOnAsync(FinancialSwitchNames.ClaimStageBeforeBooking, ct: ct);
        if (claimStage)
        {
            var ready = app.CheckReadyForCoreBankingBooking();
            if (ready.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(ready.Error);
        }

        // ── Fineract loan booking ─────────────────────────────────────────────
        // All conditions below are hard failures — deployment is blocked until CBS booking succeeds.
        if (app.FineractClientId is null)
            return ApplicationResult<NampApplicationDto>.Failure(
                "CBS client ID is not set on this application — the BOA account lookup failed at recall time. " +
                "Check Core Banking System connectivity and retry recall, or contact the system administrator.");

        var fineractProductId = app.FineractProductId ?? 0;
        if (fineractProductId <= 0)
        {
            var product = await _productRepo.GetByIdAsync(app.LoanProductId, ct);
            fineractProductId = product?.FineractProductId ?? 0;
        }
        if (fineractProductId <= 0)
            return ApplicationResult<NampApplicationDto>.Failure(
                "No Fineract product ID is configured for this loan product. Contact the system administrator.");

        if (app.LoanAmount is null or <= 0)
            return ApplicationResult<NampApplicationDto>.Failure(
                "Loan amount is not set on this application — ratification must complete before deployment.");

        if (app.ApprovedInterestRate is null)
            return ApplicationResult<NampApplicationDto>.Failure(
                "Approved interest rate is not set — ratification must complete before deployment.");

        if (app.RequestedTenorMonths is null or <= 0)
            return ApplicationResult<NampApplicationDto>.Failure(
                "Loan tenor is not set — ratification must complete before deployment.");

        // Product versions (CRMS-LR-002), only while ProductVersioningEnabled is on: the version in force today
        // must allow this booking and book the terms the offer was made on. A loan core banking already
        // created is being resumed, not booked, and is not asked again.
        var productGate = app.FineractLoanId is not null
            ? ProductCatalog.Versions.ProductGateResult.NotApplicable
            : await NampProductGate.CheckAsync(_productGate, app, app.RequestedTenorMonths.Value, "Booking", app.OfferProductVersionId, ct);
        if (!productGate.Allowed)
            return ApplicationResult<NampApplicationDto>.Failure(productGate.Refusal!);

        var bookingRequest = new FineractLoanBookingRequest(
            ClientId: app.FineractClientId.Value,
            ProductId: fineractProductId,
            Principal: app.LoanAmount.Value,
            TenorMonths: app.RequestedTenorMonths.Value,
            InterestRatePerAnnum: app.ApprovedInterestRate.Value,
            ValueDate: DateTime.UtcNow,
            RepaymentAccountNumber: app.BoaAccountNumber,
            DisburseToSavings: false,
            CreateRepaymentStandingInstruction: true,
            ExternalId: app.ApplicationNumber
        );

        // The facility record and the Farmer 360 check (CRMS-LR-003): recorded beside the booking, never
        // deciding it.
        // CRMS-LR-003: readiness, the approved booking request and the booking role, when their switches are on;
        // and never a second loan for a facility linked to one core banking already held.
        if (_bookingGate is not null)
        {
            var cleared = await _bookingGate.CheckAsync(new Servicing.Booking.FacilityBookingGateRequest(
                FacilityTrack.Namp, app.Id, CreditFacility.SingleCycle, app.LoanAmount!.Value, request.UserId), ct);
            if (!cleared.Allowed)
                return ApplicationResult<NampApplicationDto>.Failure(cleared.Refusal!);
        }

        var origin = _facilities is null ? null
            : FacilityOrigins.ForNamp(app, null) with { CbsProductId = fineractProductId };
        if (origin is not null && productGate.Version is { } bookedVersion)
            origin = origin with { ProductVersionId = bookedVersion.Id, ProductVersionNumber = bookedVersion.VersionNumber };
        var exposure = origin is null ? null
            : await _facilities!.CheckExposureAsync(
                origin, new FacilityBorrowerIdentifiers(app.Bvn, app.Nin, [app.BoaAccountNumber]), request.UserId, ct);

        var bookingResult = FineractBookingResult.NotBookedAsFailure(await _fineractService.BookApprovedLoanAsync(bookingRequest, ct));
        if (bookingResult.IsFailure)
        {
            _logger.LogError("NAMP deployment: Fineract loan booking failed for application {Id}: {Error}",
                app.Id, bookingResult.Error);
            if (origin is not null)
                await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromFailure(
                    bookingResult.Error, request.UserId, exposure, app.FineractClientId), ct);
            return ApplicationResult<NampApplicationDto>.Failure(
                $"Core Banking System booking failed: {bookingResult.Error}");
        }

        var booking = bookingResult.Value;

        // A created-but-not-disbursed loan is not a deployment. Record the loan id so staff can see it on
        // the Loan Account tab, leave FineractDisbursedOn null (no money moved, so the retry stays open),
        // and don't confirm deployment. The loan isn't orphaned either way: it carries this application
        // number as its externalId, so the retry resumes it rather than creating a second loan.
        if (!booking.Disbursed)
        {
            _logger.LogError(
                "NAMP deployment: CBS loan {LoanId} for application {Id} was created but NOT disbursed (status {Status}) — deployment blocked.",
                booking.LoanId, app.Id, booking.Status);

            app.SetFineractLoanCreatedNotDisbursed(booking.LoanId);
            app.SetAuditInfo(request.UserId.ToString());
            await _uow.SaveChangesAsync(ct);
            if (origin is not null)
                await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(
                    booking, app.LoanAmount.Value, request.UserId, exposure, app.FineractClientId), ct);

            return ApplicationResult<NampApplicationDto>.Failure(
                $"Core Banking System created the loan (id {booking.LoanId}) but did not disburse it (status: {booking.Status}). " +
                "Deployment has not been confirmed. " + booking.NotDisbursedAdvice + " Retry from the Loan Account tab.");
        }

        app.SetFineractLoanResult(booking.LoanId, booking.LoanAccountNumber);
        _logger.LogInformation("NAMP deployment: Fineract loan booked — LoanId={LoanId}, Account={Account}, Resumed={Resumed}",
            booking.LoanId, booking.LoanAccountNumber, booking.Resumed);

        var result = app.ConfirmDeployment(request.UserId, request.GpsActivated, request.Note);
        if (result.IsFailure)
        {
            if (!claimStage)
                return ApplicationResult<NampApplicationDto>.Failure(result.Error);

            // The loan is booked and disbursed whatever happens to the deployment step, so keep its
            // record rather than drop it with the failed confirmation.
            _logger.LogError(
                "NAMP deployment: CBS loan {LoanId} for application {Id} is disbursed but deployment could not be confirmed: {Error}",
                booking.LoanId, app.Id, result.Error);
            app.SetAuditInfo(request.UserId.ToString());
            await _uow.SaveChangesAsync(ct);
            if (origin is not null)
                await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(
                    booking, app.LoanAmount.Value, request.UserId, exposure, app.FineractClientId), ct);
            return ApplicationResult<NampApplicationDto>.Failure(
                $"The Core Banking System booked and disbursed the loan (id {booking.LoanId}), and it is recorded on the application, " +
                $"but deployment could not be confirmed: {result.Error}");
        }

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        if (origin is not null)
            await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(
                booking, app.LoanAmount.Value, request.UserId, exposure, app.FineractClientId), ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Retry Fineract CBS Booking ────────────────────────────────────────────
// Used when the CBS booking was skipped (e.g. FineractClientId was not resolved at recall time)
// or stalled part-way — core banking created the loan but never disbursed it. Guards against
// double-disbursing: fails only if FineractDisbursedOn is already set. A loan that exists but was
// never disbursed is resumed by externalId inside BookApprovedLoanAsync, not booked again.

public record RetryNampFineractBookingCommand(Guid NampApplicationId, Guid UserId)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class RetryNampFineractBookingHandler
    : IRequestHandler<RetryNampFineractBookingCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly ILoanProductRepository _productRepo;
    private readonly IFineractDirectService _fineractService;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<RetryNampFineractBookingHandler> _logger;
    private readonly IFacilityBookingRecorder? _facilities;
    private readonly IFinancialSwitches? _switches;
    private readonly ProductCatalog.Versions.IProductVersionGate? _productGate;
    private readonly Servicing.Booking.IFacilityBookingGate? _bookingGate;

    public RetryNampFineractBookingHandler(
        INampApplicationRepository repo,
        INampStageAuthorizer auth,
        ILoanProductRepository productRepo,
        IFineractDirectService fineractService,
        IUnitOfWork uow,
        ILogger<RetryNampFineractBookingHandler> logger,
        IFacilityBookingRecorder? facilities = null,
        IFinancialSwitches? switches = null,
        ProductCatalog.Versions.IProductVersionGate? productGate = null,
        Servicing.Booking.IFacilityBookingGate? bookingGate = null)
    {
        _switches        = switches;
        _productGate     = productGate;
        _bookingGate     = bookingGate;
        _repo            = repo;
        _auth            = auth;
        _productRepo     = productRepo;
        _fineractService = fineractService;
        _uow             = uow;
        _logger          = logger;
        _facilities      = facilities;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        RetryNampFineractBookingCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Booking, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        // Guard: already disbursed — nothing to do. A loan that exists but was never disbursed is NOT
        // blocked here: that is exactly the case this retry has to finish.
        if (app.FineractDisbursedOn.HasValue)
            return ApplicationResult<NampApplicationDto>.Failure(
                "This loan has already been disbursed in the Core Banking System.");

        // The deploy path's stage check, made here too before anything goes to core banking (CRMSQA#7,
        // FIX-04): a retry must not book a loan for an application that was since cancelled or closed.
        if (await _switches.SwitchedOnAsync(FinancialSwitchNames.ClaimStageBeforeBooking, ct))
        {
            var ready = app.CheckReadyForCoreBankingRetry();
            if (ready.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(ready.Error);
        }

        // Re-try resolving FineractClientId if it was never set
        if (app.FineractClientId is null)
        {
            if (string.IsNullOrWhiteSpace(app.BoaAccountNumber))
                return ApplicationResult<NampApplicationDto>.Failure(
                    "Cannot resolve CBS client — BOA account number is missing on this application.");

            var boaResult = await _fineractService.GetNampBoaAccountAsync(app.BoaAccountNumber, ct);
            if (boaResult.IsFailure)
                return ApplicationResult<NampApplicationDto>.Failure(
                    $"Could not resolve CBS client for BOA account '{app.BoaAccountNumber}': {boaResult.Error}");

            app.SetFineractClientId(boaResult.Value.ClientId);
            _logger.LogInformation("RetryNampFineractBooking: resolved FineractClientId={ClientId} for application {Id}",
                boaResult.Value.ClientId, app.Id);
        }

        // Resolve product
        var fineractProductId = app.FineractProductId ?? 0;
        if (fineractProductId <= 0)
        {
            var product = await _productRepo.GetByIdAsync(app.LoanProductId, ct);
            fineractProductId = product?.FineractProductId ?? 0;
        }
        if (fineractProductId <= 0)
            return ApplicationResult<NampApplicationDto>.Failure(
                "No Fineract product ID is configured for this loan product.");

        if (app.LoanAmount is null or <= 0)
            return ApplicationResult<NampApplicationDto>.Failure("Loan amount is not set on this application.");
        if (app.ApprovedInterestRate is null)
            return ApplicationResult<NampApplicationDto>.Failure("Approved interest rate is not set.");
        if (app.RequestedTenorMonths is null or <= 0)
            return ApplicationResult<NampApplicationDto>.Failure("Loan tenor is not set.");

        // Product versions (CRMS-LR-002), only while ProductVersioningEnabled is on: the version in force today
        // must allow this booking and book the terms the offer was made on. A loan core banking already
        // created is being resumed, not booked, and is not asked again.
        var productGate = app.FineractLoanId is not null
            ? ProductCatalog.Versions.ProductGateResult.NotApplicable
            : await NampProductGate.CheckAsync(_productGate, app, app.RequestedTenorMonths.Value, "Booking", app.OfferProductVersionId, ct);
        if (!productGate.Allowed)
            return ApplicationResult<NampApplicationDto>.Failure(productGate.Refusal!);

        var bookingRequest = new FineractLoanBookingRequest(
            ClientId: app.FineractClientId!.Value,
            ProductId: fineractProductId,
            Principal: app.LoanAmount.Value,
            TenorMonths: app.RequestedTenorMonths.Value,
            InterestRatePerAnnum: app.ApprovedInterestRate.Value,
            ValueDate: DateTime.UtcNow,
            RepaymentAccountNumber: app.BoaAccountNumber,
            DisburseToSavings: false,
            CreateRepaymentStandingInstruction: true,
            ExternalId: app.ApplicationNumber
        );

        // CRMS-LR-003: readiness, the approved booking request and the booking role, when their switches are on;
        // and never a second loan for a facility linked to one core banking already held.
        if (_bookingGate is not null)
        {
            var cleared = await _bookingGate.CheckAsync(new Servicing.Booking.FacilityBookingGateRequest(
                FacilityTrack.Namp, app.Id, CreditFacility.SingleCycle, app.LoanAmount!.Value, request.UserId), ct);
            if (!cleared.Allowed)
                return ApplicationResult<NampApplicationDto>.Failure(cleared.Refusal!);
        }

        var origin = _facilities is null ? null
            : FacilityOrigins.ForNamp(app, null) with { CbsProductId = fineractProductId };
        if (origin is not null && productGate.Version is { } bookedVersion)
            origin = origin with { ProductVersionId = bookedVersion.Id, ProductVersionNumber = bookedVersion.VersionNumber };
        var exposure = origin is null ? null
            : await _facilities!.CheckExposureAsync(
                origin, new FacilityBorrowerIdentifiers(app.Bvn, app.Nin, [app.BoaAccountNumber]), request.UserId, ct);

        var bookingResult = FineractBookingResult.NotBookedAsFailure(await _fineractService.BookApprovedLoanAsync(bookingRequest, ct));
        if (bookingResult.IsFailure)
        {
            // The recorder's save also keeps a client id resolved above; that lookup was correct either way.
            if (origin is not null)
                await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromFailure(
                    bookingResult.Error, request.UserId, exposure, app.FineractClientId), ct);
            return ApplicationResult<NampApplicationDto>.Failure(
                $"CBS booking failed: {bookingResult.Error}");
        }

        var booking = bookingResult.Value;

        // Still not disbursed — keep the loan id visible, leave FineractDisbursedOn null so this retry
        // stays available, and say so plainly.
        if (!booking.Disbursed)
        {
            _logger.LogError(
                "RetryNampFineractBooking: CBS loan {LoanId} for application {Id} was created but NOT disbursed (status {Status}).",
                booking.LoanId, app.Id, booking.Status);

            app.SetFineractLoanCreatedNotDisbursed(booking.LoanId);
            app.SetAuditInfo(request.UserId.ToString());
            await _uow.SaveChangesAsync(ct);
            if (origin is not null)
                await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(
                    booking, app.LoanAmount.Value, request.UserId, exposure, app.FineractClientId), ct);

            return ApplicationResult<NampApplicationDto>.Failure(
                $"Core Banking System created the loan (id {booking.LoanId}) but did not disburse it (status: {booking.Status}). " +
                booking.NotDisbursedAdvice);
        }

        app.SetFineractLoanResult(booking.LoanId, booking.LoanAccountNumber);
        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        if (origin is not null)
            await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(
                booking, app.LoanAmount.Value, request.UserId, exposure, app.FineractClientId), ct);

        _logger.LogInformation("RetryNampFineractBooking: booked LoanId={LoanId}, Account={Account}, Resumed={Resumed} for application {Id}",
            booking.LoanId, booking.LoanAccountNumber, booking.Resumed, app.Id);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

// ── Stage 7: Mark as Closed ───────────────────────────────────────────────

public record MarkNampClosedCommand(Guid NampApplicationId, Guid UserId)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class MarkNampClosedHandler
    : IRequestHandler<MarkNampClosedCommand, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly INampStageAuthorizer _auth;
    private readonly IUnitOfWork _uow;

    public MarkNampClosedHandler(INampApplicationRepository repo, INampStageAuthorizer auth, IUnitOfWork uow)
    {
        _repo = repo;
        _auth = auth;
        _auth = auth;
        _auth = auth;
        _uow = uow;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        MarkNampClosedCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.NampApplicationId, ct);
        if (app is null) return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var authorised = await _auth.AuthoriseAsync(request.UserId, NampStageAction.Close, app, ct);
        if (authorised.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(authorised.Error);

        var result = app.Close(request.UserId);
        if (result.IsFailure) return ApplicationResult<NampApplicationDto>.Failure(result.Error);

        app.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<NampApplicationDto>.Success(GetNampApplicationByIdHandler.MapToDto(app));
    }
}

/// <summary>The product version check for a NAMP offer or booking (CRMS-LR-002). Without a gate (older
/// tests and tools) it answers "not applicable", the behaviour before product versions.</summary>
internal static class NampProductGate
{
    public static Task<ProductCatalog.Versions.ProductGateResult> CheckAsync(
        ProductCatalog.Versions.IProductVersionGate? gate, NampApplication app, int? tenorMonths, string purpose,
        Guid? offeredOnVersionId, CancellationToken ct)
    {
        if (gate is null || app.LoanProductId == Guid.Empty || app.LoanAmount is not { } amount)
            return Task.FromResult(ProductCatalog.Versions.ProductGateResult.NotApplicable);
        var borrower = app.ApplicantCategory == NampApplicantCategory.AgroServiceCompany
            ? FacilityBorrowerType.Corporate
            : FacilityBorrowerType.Individual;
        return gate.CheckAsync(new ProductCatalog.Versions.ProductGateRequest(
            app.LoanProductId, Domain.Aggregates.ProductCatalog.ProgrammeProductMapping.NampProgramme, borrower, amount, tenorMonths,
            Domain.Aggregates.Servicing.CreditFacility.BankDate(DateTime.UtcNow), purpose, OfferedOnVersionId: offeredOnVersionId), ct);
    }
}
