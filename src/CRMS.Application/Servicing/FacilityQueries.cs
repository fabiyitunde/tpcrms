using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

public record CreditFacilityDto(
    Guid FacilityId,
    string FacilityReference,
    FacilityTrack Track,
    Guid SourceId,
    int Cycle,
    string SourceReference,
    string BorrowerPartyName,
    string? BorrowerPartyId,
    FacilityBorrowerType BorrowerType,
    string? Programme,
    string? Season,
    Guid? OfferId,
    int? OfferVersion,
    Guid? ProductId,
    int? CbsProductId,
    string? ProductCode,
    string Currency,
    decimal ApprovedAmount,
    decimal FacilityLimit,
    decimal? BookedPrincipal,
    decimal? DrawnPrincipal,
    long? CbsLoanId,
    string? CbsLoanAccountNumber,
    long? CbsClientId,
    string? RepaymentAccountNumberMasked,
    string? RepaymentAccountRef,
    DateOnly? BookingDate,
    DateOnly? DisbursementDate,
    CreditFacilityStatus Status,
    int Version,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<FacilityBookingAttemptDto> Attempts,
    /// <summary>A historical loan (CRMS-LR-015): UnderCertification until IC and FC certify its opening balance, then Certified.
    /// Null on a loan the CRMS booked.</summary>
    FacilityOpeningBalanceStatus? OpeningBalanceStatus = null,
    DateTime? OpeningBalanceCertifiedAt = null,
    DateOnly? OpeningBalanceCutoverDate = null)
{
    public static CreditFacilityDto From(CreditFacility f) => new(
        f.Id, f.FacilityReference, f.Track, f.SourceId, f.Cycle, f.SourceReference, f.BorrowerPartyName,
        f.BorrowerPartyId, f.BorrowerType, f.Programme, f.Season, f.OfferId, f.OfferVersion, f.ProductId,
        f.CbsProductId, f.ProductCode, f.Currency, f.ApprovedAmount, f.FacilityLimit, f.BookedPrincipal,
        f.DrawnPrincipal, f.CbsLoanId, f.CbsLoanAccountNumber, f.CbsClientId, f.RepaymentAccountNumberMasked,
        f.RepaymentAccountRef, f.BookingDate, f.DisbursementDate, f.Status, f.Version, f.CreatedAt, f.UpdatedAt,
        f.Attempts.OrderBy(a => a.AttemptNumber).Select(a => new FacilityBookingAttemptDto(
            a.AttemptNumber, a.AttemptedAt, a.AttemptedByUserId, a.AttemptedBy, a.Outcome, a.CbsLoanId,
            a.CbsLoanAccountNumber, a.Resumed, a.ErrorText, a.ExposureMatchStatus, a.ExposureOtherBorrowerFacilities,
            a.ExposureOtherRelationships, a.ExposureActiveDirectOutstanding, a.ExposureActiveContingent,
            a.ExposureError)).ToList(),
        f.OpeningBalanceStatus, f.OpeningBalanceCertifiedAt, f.OpeningBalanceCutoverDate);
}

public record FacilityBookingAttemptDto(
    int AttemptNumber,
    DateTime AttemptedAt,
    Guid? AttemptedByUserId,
    string? AttemptedBy,
    FacilityBookingOutcome Outcome,
    long? CbsLoanId,
    string? CbsLoanAccountNumber,
    bool Resumed,
    string? ErrorText,
    string? ExposureMatchStatus,
    int? ExposureOtherBorrowerFacilities,
    int? ExposureOtherRelationships,
    decimal? ExposureActiveDirectOutstanding,
    decimal? ExposureActiveContingent,
    string? ExposureError);

/// <summary>
/// A case's facility, for staff. Without a cycle, the latest one the case has. Succeeds with null when
/// none is recorded yet: a case that has not been booked has no facility, and that is not an error.
/// </summary>
public record GetFacilityByTrackSourceQuery(FacilityTrack Track, Guid SourceId, int? Cycle = null)
    : IRequest<ApplicationResult<CreditFacilityDto?>>;

public class GetFacilityByTrackSourceHandler : IRequestHandler<GetFacilityByTrackSourceQuery, ApplicationResult<CreditFacilityDto?>>
{
    private readonly ICreditFacilityRepository _facilities;

    public GetFacilityByTrackSourceHandler(ICreditFacilityRepository facilities) => _facilities = facilities;

    public async Task<ApplicationResult<CreditFacilityDto?>> Handle(GetFacilityByTrackSourceQuery request, CancellationToken ct = default)
    {
        var facility = request.Cycle is { } cycle
            ? await _facilities.GetBySourceAsync(request.Track, request.SourceId, cycle, ct)
            : (await _facilities.GetAllBySourceAsync(request.Track, request.SourceId, ct)).FirstOrDefault();
        return ApplicationResult<CreditFacilityDto?>.Success(facility is null ? null : CreditFacilityDto.From(facility));
    }
}
