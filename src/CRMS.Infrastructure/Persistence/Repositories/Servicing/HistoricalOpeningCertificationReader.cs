using CRMS.Application.Portfolio;
using CRMS.Application.Servicing.Statements;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

/// <summary>
/// The one source of a historical facility's opening-balance standing (CRMS-LR-015), read by the FAC statements (LR-016) and by
/// portfolio reporting (LR-017). Both read what historical onboarding wrote: the facility's <see cref="CreditFacility.OpeningBalanceStatus"/>
/// and, once certified, the activated <see cref="OpeningBalanceCertification"/>'s figures. Nothing here builds or changes a
/// certification.
/// </summary>
public class HistoricalOpeningCertificationReader : IOpeningBalanceCertifications, IPortfolioOpeningCertification
{
    private readonly CRMSDbContext _db;

    public HistoricalOpeningCertificationReader(CRMSDbContext db) => _db = db;

    /// <summary>
    /// The statement view: null for a facility the CRMS booked itself; under certification with no figures; or certified with the
    /// activated certification's figures as at the cutover. Penalties are not certified apart: the certification's charges carry them.
    /// </summary>
    public async Task<OpeningBalanceCertificationView?> GetAsync(Guid facilityId, CancellationToken ct = default)
    {
        var f = await _db.CreditFacilities.AsNoTracking()
            .Where(x => x.Id == facilityId)
            .Select(x => new { x.OpeningBalanceStatus, x.OpeningBalanceCertificationId, x.OpeningBalanceCertifiedAt, x.OpeningBalanceCutoverDate })
            .FirstOrDefaultAsync(ct);
        if (f is null)
            return null;
        // A Wave B link recorded no status: it reads as under certification, as the portfolio view below and the facility itself
        // (CreditFacility.OpeningStanding) read it. Only a facility the CRMS booked has no opening to certify.
        if (f.OpeningBalanceStatus is null && !await LinkedAsync(facilityId, ct))
            return null;

        var cert = f.OpeningBalanceCertificationId is { } certId
            ? await _db.OpeningBalanceCertifications.AsNoTracking().FirstOrDefaultAsync(c => c.Id == certId, ct)
            : null;

        if (f.OpeningBalanceStatus == FacilityOpeningBalanceStatus.Certified && cert is not null)
            return new OpeningBalanceCertificationView(OpeningBalanceCertificationState.Certified,
                f.OpeningBalanceCutoverDate ?? cert.CutoverDate, cert.OpeningPrincipal, cert.PostedInterest, cert.Charges, 0m,
                f.OpeningBalanceCertifiedAt, cert.Reference);

        // Under certification, or marked certified without its certification row (never shown as final): no figure.
        var cutover = f.OpeningBalanceCutoverDate ?? cert?.CutoverDate ?? await LatestCutoverAsync(facilityId, ct);
        return new OpeningBalanceCertificationView(OpeningBalanceCertificationState.UnderCertification,
            cutover ?? DateOnly.MinValue, null, null, null, null, null, cert?.Reference);
    }

    /// <summary>
    /// The portfolio view. Certified counts from its opening; under certification is held out. A facility linked to an existing core
    /// banking loan before historical onboarding recorded a status (a Wave B link with no status) is also held out as uncertified,
    /// so reporting never counts an opening nobody certified.
    /// </summary>
    public async Task<Dictionary<Guid, PortfolioOpeningStatus>> GetAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default)
    {
        var statuses = await _db.CreditFacilities.AsNoTracking()
            .Where(x => facilityIds.Contains(x.Id))
            .Select(x => new { x.Id, x.OpeningBalanceStatus })
            .ToDictionaryAsync(x => x.Id, x => x.OpeningBalanceStatus, ct);
        var unknown = statuses.Where(s => s.Value is null).Select(s => s.Key).ToList();
        var linked = unknown.Count == 0
            ? new HashSet<Guid>()
            : (await _db.FacilityBookingAttempts.AsNoTracking()
                .Where(a => unknown.Contains(a.CreditFacilityId) && a.Outcome == FacilityBookingOutcome.Linked)
                .Select(a => a.CreditFacilityId).Distinct().ToListAsync(ct)).ToHashSet();

        return facilityIds.Distinct().ToDictionary(id => id, id => statuses.GetValueOrDefault(id) switch
        {
            FacilityOpeningBalanceStatus.Certified => PortfolioOpeningStatus.Certified,
            FacilityOpeningBalanceStatus.UnderCertification => PortfolioOpeningStatus.Uncertified,
            _ => linked.Contains(id) ? PortfolioOpeningStatus.Uncertified : PortfolioOpeningStatus.NotHistorical,
        });
    }

    private Task<bool> LinkedAsync(Guid facilityId, CancellationToken ct) =>
        _db.FacilityBookingAttempts.AsNoTracking().AnyAsync(a => a.CreditFacilityId == facilityId && a.Outcome == FacilityBookingOutcome.Linked, ct);

    private async Task<DateOnly?> LatestCutoverAsync(Guid facilityId, CancellationToken ct) =>
        await _db.OpeningBalanceCertifications.AsNoTracking()
            .Where(c => c.FacilityId == facilityId)
            .OrderByDescending(c => c.CertificationVersion)
            .Select(c => (DateOnly?)c.CutoverDate)
            .FirstOrDefaultAsync(ct);
}
