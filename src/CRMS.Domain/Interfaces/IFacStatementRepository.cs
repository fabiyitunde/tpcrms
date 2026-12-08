using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

/// <summary>FAC statements and schedule documents, and the log of every access to them (CRMS-LR-016).</summary>
public interface IFacStatementRepository
{
    Task<FacStatement?> GetByReferenceAsync(string reference, CancellationToken ct = default);
    Task<FacStatement?> FindByPortalRequestAsync(string portalRequestId, CancellationToken ct = default);
    /// <summary>The facility's documents, newest first.</summary>
    Task<IReadOnlyList<FacStatement>> GetForFacilityAsync(Guid facilityId, int take, CancellationToken ct = default);
    Task AddAsync(FacStatement statement, CancellationToken ct = default);

    Task AddAccessAsync(FacDocumentAccess access, CancellationToken ct = default);
    /// <summary>The access log of one facility, newest first.</summary>
    Task<IReadOnlyList<FacDocumentAccess>> GetAccessForFacilityAsync(Guid facilityId, int take, CancellationToken ct = default);

    /// <summary>Every facility on a track whose legal borrower is this party (a FAC's facilities, all seasons and cycles).</summary>
    Task<IReadOnlyList<CreditFacility>> GetFacilitiesOfBorrowerAsync(FacilityTrack track, string borrowerPartyId, CancellationToken ct = default);

    /// <summary>Saves; false when a unique index refused it (the same portal request landed twice at once).</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);

    /// <summary>Stops tracking rows whose save failed, so the scope can save the access log on its own.</summary>
    void Forget(FacStatement statement);
}
