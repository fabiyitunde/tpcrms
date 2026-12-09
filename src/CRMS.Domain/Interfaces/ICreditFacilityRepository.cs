using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

public interface ICreditFacilityRepository
{
    Task<CreditFacility?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<CreditFacility?> GetBySourceAsync(FacilityTrack track, Guid sourceId, int cycle, CancellationToken ct = default);
    Task<CreditFacility?> GetByReferenceAsync(string facilityReference, CancellationToken ct = default);
    Task<CreditFacility?> GetByCbsLoanIdAsync(long cbsLoanId, CancellationToken ct = default);
    /// <summary>Facilities with something waiting on core banking: a booking pending there, or a drawdown sent and not
    /// settled (unclear, or held for core banking's own approval). Oldest first.</summary>
    Task<IReadOnlyList<Guid>> GetIdsWaitingOnCoreBankingApprovalAsync(CancellationToken ct = default);
    /// <summary>Every facility a case has, one per cycle, newest cycle first.</summary>
    Task<IReadOnlyList<CreditFacility>> GetAllBySourceAsync(FacilityTrack track, Guid sourceId, CancellationToken ct = default);
    /// <summary>Every facility booked from the case with this reference (RH-SHF case reference, or
    /// application number), newest cycle first.</summary>
    Task<IReadOnlyList<CreditFacility>> GetAllBySourceReferenceAsync(FacilityTrack track, string sourceReference, CancellationToken ct = default);
    /// <summary>How many facilities of one track core banking booked on the bank day (a CPF or NAPEIFP adapter pilot's daily limit).</summary>
    Task<int> CountBookedOnAsync(FacilityTrack track, DateOnly bankDay, CancellationToken ct = default);
    Task AddAsync(CreditFacility facility, CancellationToken ct = default);

    /// <summary>Stops tracking a facility whose save failed, so the next save in the same scope (a
    /// Blazor circuit keeps one for its lifetime) does not retry it and fail again.</summary>
    void Forget(CreditFacility facility);
}
