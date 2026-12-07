using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

/// <summary>Booking requests (CRMS-LR-003 FR-005, FR-006), each loaded with its history.</summary>
public interface IFacilityBookingRequestRepository
{
    Task<FacilityBookingRequest?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<FacilityBookingRequest?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default);
    Task<FacilityBookingRequest?> GetByApprovalRequestIdAsync(Guid approvalRequestId, CancellationToken ct = default);
    /// <summary>The facility's one open request, if any.</summary>
    Task<FacilityBookingRequest?> GetOpenForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>Every request for the facility, newest first.</summary>
    Task<IReadOnlyList<FacilityBookingRequest>> GetForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>Requests in any of these statuses, newest first, without their history.</summary>
    Task<IReadOnlyList<FacilityBookingRequest>> ListAsync(IReadOnlyCollection<FacilityBookingRequestStatus> statuses, int take, CancellationToken ct = default);
    Task AddAsync(FacilityBookingRequest request, CancellationToken ct = default);
    /// <summary>Saves; false when a unique index or a concurrency token refused it (another person got there
    /// first). What this side changed is then dropped so a later save does not retry it.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
