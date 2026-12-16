using CRMS.Application.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Queries;

public record GetRhshfOfferQuery(string Reference) : IRequest<ApplicationResult<RhshfOfferDto>>;

public record RhshfOfferDocumentDto(Guid Id, string FileName, long SizeBytes, DateTime UploadedAt, RhshfOfferDocumentKind Kind);

/// <summary>Used by both the staff-side workspace (Phase 6) and the FAC-facing offer-acceptance
/// page (Phase 7) — same underlying data, two different audiences.</summary>
public record RhshfOfferDto(
    int CycleNumber,
    DateTime GeneratedAt,
    string OfferDocumentPath,
    string? KfsDocumentPath,
    RhshfOfferStatus Status,
    /// <summary>The ratified amount this offer was issued for. Today the domain forces it equal to
    /// TotalEopValue (no partial approval), but the offer must carry its own figure rather than
    /// having the UI substitute the case total — otherwise enabling partial approval would silently
    /// make every historical offer display the wrong number.</summary>
    decimal? ApprovedAmount,
    string Currency,
    /// <summary>Repayment terms pulled from the cycle's financial appraisal — the same figures the KFS
    /// prints. Nullable because legacy/SQL-advanced cases may have reached the offer stage without a
    /// saved appraisal; the FAC page only shows a term when its value is present.</summary>
    decimal? InterestRatePercent,
    int? CycleMonths,
    decimal? AmountDueAtHarvest,
    DateTime? FacRespondedAt,
    string? FacResponseNotes,
    List<RhshfOfferDocumentDto> SignedDocuments,

    /// <summary>Core banking charges left off this letter because the EOP already finances them.
    /// Null when there were none. The letter is right either way; the product still needs fixing.</summary>
    string? SuppressedProductFees = null)
{
    /// <summary>Which offer row this is. A corrected offer is issued against the one the officer was
    /// looking at, so a stale page cannot replace an offer that has already been replaced.</summary>
    public Guid Id { get; init; }

    /// <summary>The version printed on the letter.</summary>
    public int Version { get; init; }

    /// <summary>How the letter says the loan is repaid, which is how it is booked. Null when the offer
    /// recorded no tenor.</summary>
    public string? RepaymentTerms { get; init; }
}

public class GetRhshfOfferHandler : IRequestHandler<GetRhshfOfferQuery, ApplicationResult<RhshfOfferDto>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfOfferRepository _offerRepo;

    public GetRhshfOfferHandler(IRhshfCreditProfileRepository repo, IRhshfOfferRepository offerRepo)
    {
        _repo = repo;
        _offerRepo = offerRepo;
    }

    public async Task<ApplicationResult<RhshfOfferDto>> Handle(GetRhshfOfferQuery request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<RhshfOfferDto>.Failure("Case not found.");

        var offer = await _offerRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        if (offer is null)
            return ApplicationResult<RhshfOfferDto>.Failure("No offer has been generated for this case's current cycle.");

        var appraisal = profile.GetCurrentCycleFinancialAppraisal();

        return ApplicationResult<RhshfOfferDto>.Success(new RhshfOfferDto(
            offer.CycleNumber, offer.GeneratedAt, offer.OfferDocumentPath, offer.KfsDocumentPath, offer.Status,
            profile.ApprovedAmount, profile.Currency,
            // The terms this offer's letter printed; the appraisal only for offers issued before
            // offers recorded their own.
            offer.InterestRatePercent ?? appraisal?.InterestRatePercent,
            offer.TenorMonths ?? appraisal?.CycleMonths,
            offer.EstimatedInterest is { } interest && profile.ApprovedAmount is { } approved
                ? approved + interest
                : appraisal?.AmountDueAtHarvest,
            offer.FacRespondedAt, offer.FacResponseNotes,
            offer.Documents.Select(d => new RhshfOfferDocumentDto(d.Id, d.FileName, d.SizeBytes, d.UploadedAt, d.Kind)).ToList(),
            offer.SuppressedProductFees)
        {
            Id = offer.Id,
            Version = Math.Max(profile.OfferVersion, 1),
            RepaymentTerms = offer.RepaymentPlan(profile.Season)?.Describe(),
        });
    }
}
