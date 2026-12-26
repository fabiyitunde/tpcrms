using CRMS.Application.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Queries;

public record GetRhshfCollateralQuery(string Reference) : IRequest<ApplicationResult<List<RhshfCollateralDto>>>;

public record RhshfCollateralDocumentDto(Guid Id, string FileName, long SizeBytes, DateTime UploadedAt);

public record RhshfCollateralDto(
    Guid Id, RhshfCollateralType Type, string? ReferenceNumber, DateTime? IssuedDate, DateTime? ExpiryDate,
    Guid RecordedBy, string RecordedByName, DateTime RecordedAt, string? Notes,
    string? GuarantorBankName, decimal? GuaranteeAmount, bool? IsUnconditional,
    decimal? CrgCoveragePercentage,
    string? PropertyDescription, decimal? PropertyValue, string? TitleReferenceNumber,
    string? RegistrationAuthority, RhshfCollateralPerfectionStatus? PerfectionStatus,
    Guid? PerfectedByUserId, string? PerfectedByName, DateTime? PerfectedAt, string? PerfectionNote,
    List<RhshfCollateralDocumentDto> Documents,
    RhshfCollateralValuationDto? Valuation = null);

/// <summary>A mortgaged property's valuation, as recorded from the valuer's report. Null until one is.</summary>
public record RhshfCollateralValuationDto(
    decimal OpenMarketValue, decimal ForcedSaleValue, decimal AcceptedPercentOfForcedSale, decimal AcceptedValue,
    string RegisteredOwnerName, string? RegisteredOwnerRelationship, string? ValuerName, DateTime? ValuationDate,
    string RecordedByName, DateTime RecordedAt);

public class GetRhshfCollateralHandler : IRequestHandler<GetRhshfCollateralQuery, ApplicationResult<List<RhshfCollateralDto>>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfCollateralRepository _collateralRepo;
    private readonly IUserNameResolver _names;

    public GetRhshfCollateralHandler(
        IRhshfCreditProfileRepository repo, IRhshfCollateralRepository collateralRepo, IUserNameResolver names)
    {
        _repo = repo;
        _collateralRepo = collateralRepo;
        _names = names;
    }

    public async Task<ApplicationResult<List<RhshfCollateralDto>>> Handle(GetRhshfCollateralQuery request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<List<RhshfCollateralDto>>.Failure("Case not found.");

        var records = await _collateralRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        var names = await _names.ResolveManyAsync(
            records.Select(c => c.RecordedBy)
                .Concat(records.Where(c => c.PerfectedByUserId.HasValue).Select(c => c.PerfectedByUserId!.Value))
                .Concat(records.Where(c => c.ValuationRecordedByUserId.HasValue).Select(c => c.ValuationRecordedByUserId!.Value)), ct);
        var dto = records.Select(c => new RhshfCollateralDto(
            c.Id, c.Type, c.ReferenceNumber, c.IssuedDate, c.ExpiryDate,
            c.RecordedBy, names.TryGetValue(c.RecordedBy, out var n) ? n : "—", c.RecordedAt, c.Notes,
            c.GuarantorBankName, c.GuaranteeAmount, c.IsUnconditional,
            c.CrgCoveragePercentage,
            c.PropertyDescription, c.PropertyValue, c.TitleReferenceNumber, c.RegistrationAuthority, c.PerfectionStatus,
            c.PerfectedByUserId,
            c.PerfectedByUserId.HasValue && names.TryGetValue(c.PerfectedByUserId.Value, out var pn) ? pn : null,
            c.PerfectedAt, c.PerfectionNote,
            c.Documents.Select(d => new RhshfCollateralDocumentDto(d.Id, d.FileName, d.SizeBytes, d.UploadedAt)).ToList(),
            Valuation(c, names)))
            .ToList();

        return ApplicationResult<List<RhshfCollateralDto>>.Success(dto);
    }

    private static RhshfCollateralValuationDto? Valuation(
        CRMS.Domain.Aggregates.Rhshf.RhshfCollateral c, IReadOnlyDictionary<Guid, string> names) =>
        c is { OpenMarketValue: { } omv, ForcedSaleValue: { } fsv, AcceptedPercentOfForcedSale: { } pct,
               AcceptedValue: { } accepted, RegisteredOwnerName: { } owner,
               ValuationRecordedByUserId: { } by, ValuationRecordedAt: { } at }
            ? new RhshfCollateralValuationDto(
                omv, fsv, pct, accepted, owner, c.RegisteredOwnerRelationship, c.ValuerName, c.ValuationDate,
                names.TryGetValue(by, out var name) ? name : "—", at)
            : null;
}
