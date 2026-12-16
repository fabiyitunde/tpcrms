using CRMS.Application.Common;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Application.Rhshf.Services;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Final Approver's ratification (design doc §3.6, Phase 6). On Ratified, generates the offer
/// document and creates the RhshfOffer for this cycle in the same transaction — external status
/// stays UnderReview throughout (design doc §6 #9). The Ratified outcome raises the offer-ready
/// event, which sends the portal its callback after commit.
/// </summary>
public record RatifyRhshfCaseCommand(
    string Reference, Guid FinalApproverId, RhshfRatificationOutcome Outcome, decimal? ApprovedAmount,
    string? Notes, RhshfProfilingStage? ReturnToStage,
    bool OverrideOfferGaps = false, string? OverrideReason = null,
    /// <summary>The reason picked for a return or a decline (CRMSQA#1); OTHER when none is given.</summary>
    string? ReasonCode = null) : IRequest<ApplicationResult>;

public class RatifyRhshfCaseHandler : IRequestHandler<RatifyRhshfCaseCommand, ApplicationResult>
{
    private const string BankName = "Bank of Agriculture";
    private const string OfferContainerName = "rhshf-offers";

    /// <summary>Seven days, per the approved template. Shorter than the thirty the old letter
    /// stated — a deliberate change, taken from the document the bank approved.</summary>
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfCommitteeReviewRepository _committeeRepo;
    private readonly IRhshfLegalClearanceRepository _legalRepo;
    private readonly IRhshfOfferRepository _offerRepo;
    private readonly IRhshfOfferDocumentGenerator _offerDocumentGenerator;
    private readonly RhshfOfferDocumentDataBuilder _documentDataBuilder;
    private readonly IFileStorageService _fileStorage;
    private readonly IUnitOfWork _uow;
    private readonly IRhshfReasonCodeRepository? _reasonCodes;
    private readonly IRhshfCollateralRepository? _collateral;
    private readonly ProductCatalog.Versions.IProductVersionGate? _productGate;
    private readonly IFinancialSwitches? _switches;

    public RatifyRhshfCaseHandler(
        IRhshfCreditProfileRepository repo,
        IRhshfCommitteeReviewRepository committeeRepo,
        IRhshfLegalClearanceRepository legalRepo,
        IRhshfOfferRepository offerRepo,
        IRhshfOfferDocumentGenerator offerDocumentGenerator,
        RhshfOfferDocumentDataBuilder documentDataBuilder,
        IFileStorageService fileStorage,
        IUnitOfWork uow,
        IRhshfReasonCodeRepository? reasonCodes = null,
        IRhshfCollateralRepository? collateral = null,
        ProductCatalog.Versions.IProductVersionGate? productGate = null,
        IFinancialSwitches? switches = null)
    {
        _collateral = collateral;
        _productGate = productGate;
        _switches = switches;
        _reasonCodes = reasonCodes;
        _repo = repo;
        _committeeRepo = committeeRepo;
        _legalRepo = legalRepo;
        _offerRepo = offerRepo;
        _offerDocumentGenerator = offerDocumentGenerator;
        _documentDataBuilder = documentDataBuilder;
        _fileStorage = fileStorage;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(RatifyRhshfCaseCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var cycleNumber = profile.CurrentCycleNumber;
        var excludedActorIds = profile.GetCurrentCycleAppraisalAndRiskActorIds().ToList();
        var committeeReview = await _committeeRepo.GetByProfileAndCycleAsync(profile.Id, cycleNumber, ct);
        if (committeeReview is not null)
        {
            excludedActorIds.AddRange(committeeReview.Votes
                .Where(v => v.Vote == RhshfCommitteeVoteChoice.Approve)
                .Select(v => v.UserId));
        }

        // The Legal Officer who cleared the security before circulation is part of the same chain.
        var clearances = await _legalRepo.GetByProfileAndCycleAsync(profile.Id, cycleNumber, ct);
        excludedActorIds.AddRange(clearances.Select(c => c.LegalOfficerId));

        // No offer the borrower cannot reconcile to their EOP (CRMSQA#2): refused while the letter would
        // lack the itemised breakdown or name no provider for a financed service. The portal can still
        // supply them — a repeat submission attaches a missing breakdown — and for a case it will not,
        // a Final Approver can override with a reason, which goes into the trail with the gaps.
        // The season sets the tenor the offer states, so there is no offer without one.
        if (request.Outcome == RhshfRatificationOutcome.Ratified && profile.Season == RhshfSeason.Unknown)
            return ApplicationResult.Failure(Services.RhshfProductTermsResolver.SeasonUnknown);

        var gaps = request.Outcome == RhshfRatificationOutcome.Ratified ? profile.OfferDataGaps() : [];
        if (gaps.Count > 0 && !request.OverrideOfferGaps)
            return ApplicationResult.Failure(
                "The offer letter would be incomplete: " + string.Join(" ", gaps) +
                " Ask the portal team to resend the submission with the missing details, or ratify with the override and give a reason.");
        if (gaps.Count > 0 && string.IsNullOrWhiteSpace(request.OverrideReason))
            return ApplicationResult.Failure("Give a reason for ratifying with the offer incomplete.");

        string? reasonCode = null;
        if (request.Outcome is RhshfRatificationOutcome.ReturnToFac or RhshfRatificationOutcome.Declined)
        {
            var reason = await RhshfReasonCodeRules.ResolveAsync(_reasonCodes, request.ReasonCode,
                request.Outcome == RhshfRatificationOutcome.Declined ? RhshfReasonCodeType.Decline : RhshfReasonCodeType.Correction, ct);
            if (reason.IsFailure)
                return ApplicationResult.Failure(reason.Error);
            reasonCode = reason.Value;
        }

        // Product versions (CRMS-LR-002), only while ProductVersioningEnabled is on: the offer is made on the
        // version in force today, or not at all. Asked before anything on the case changes, since a refusal
        // may record a product terms exception and that save must not carry a half-made ratification.
        ProductCatalog.Versions.ProductGateResult? productGate = null;
        if (_productGate is not null && request.Outcome == RhshfRatificationOutcome.Ratified && request.ApprovedAmount is { } offerAmount)
        {
            productGate = await _productGate.CheckAsync(new ProductCatalog.Versions.ProductGateRequest(
                null, profile.ProgrammeCode, FacilityBorrowerType.Fac, offerAmount, null,
                Domain.Aggregates.Servicing.CreditFacility.BankDate(DateTime.UtcNow), "Offer", Segment: LoanProductType.Rhshf), ct);
            if (!productGate.Allowed)
                return ApplicationResult.Failure(productGate.Refusal!);
        }

        // CRMS-LR-003 BK-01: with RhshfOfferBelowEop on, the offer may be approved below the EOP total.
        var belowEop = await _switches.SwitchedOnAsync(Domain.Aggregates.Servicing.FinancialSwitchNames.RhshfOfferBelowEop, ct);
        var result = profile.Ratify(request.FinalApproverId, request.Outcome, request.ApprovedAmount, request.Notes, request.ReturnToStage, excludedActorIds, reasonCode,
            offerMayBeBelowEop: belowEop);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        if (gaps.Count > 0)
            profile.RecordRatificationOverride(request.FinalApproverId, request.OverrideReason!);

        if (request.Outcome == RhshfRatificationOutcome.Ratified)
        {
            // One document now, not two. The Key Facts Statement is folded in as a panel, so the
            // FAC signs and returns a single file — and RhshfOffer.AttachKfs is deliberately NOT
            // called, which is what makes HasRequiredSignedDocuments ask for one signature instead
            // of two. Offers issued before this change keep their KFS and still require both.
            var build = await _documentDataBuilder.BuildAsync(profile, request.ApprovedAmount!.Value, ct);
            var pdfBytes = await _offerDocumentGenerator.GenerateAsync(build.Data, ct);

            var storagePath = await _fileStorage.UploadAsync(
                OfferContainerName, $"{profile.Reference}/offer-cycle{cycleNumber}.pdf", pdfBytes, "application/pdf", ct);

            var offerResult = RhshfOffer.Create(profile.Id, cycleNumber, storagePath);
            if (offerResult.IsFailure)
                return ApplicationResult.Failure(offerResult.Error);

            // Anything core banking would have deducted twice. Recorded on the offer so the case
            // shows it to whoever can get the product fixed.
            offerResult.Value.RecordSuppressedProductFees(build.SuppressedProductFees);
            RhshfOfferDocumentDataBuilder.RecordTerms(offerResult.Value, build.Data);
            if (productGate?.Version is { } productVersion)
                offerResult.Value.RecordProductVersion(productVersion.Id, productVersion.VersionNumber);

            await _offerRepo.AddAsync(offerResult.Value, ct);
        }

        // Back with the FAC: the next review starts with the security already declared.
        await RhshfCollateralCarryForward.CarryIntoNextCycleAsync(_collateral, profile, ct);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
