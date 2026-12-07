using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Domain.Interfaces;

/// <summary>
/// The per-loan repayment reservations every channel shares (CRMS-LR-011), their running total per loan, the
/// excess-value cases and their audit. Every guard here is the database's: one reservation per channel and source key,
/// one excess case per source, and the per-loan total held by a concurrency token and a check constraint.
/// </summary>
public interface IRepaymentReservationRepository
{
    Task<RepaymentReservation?> GetReservationAsync(Guid id, CancellationToken ct = default);
    Task<RepaymentReservation?> FindReservationAsync(ReservationChannel channel, string sourceKey, CancellationToken ct = default);
    Task<RepaymentReservation?> FindReservationByPostingAsync(Guid instructionId, CancellationToken ct = default);
    /// <summary>The reservation a collection-account bank statement line backs, if any (one at most: unique).</summary>
    Task<RepaymentReservation?> FindReservationByStatementLineAsync(Guid statementLineId, CancellationToken ct = default);
    /// <summary>Every reservation on the loan, oldest first (in the order they were accepted).</summary>
    Task<IReadOnlyList<RepaymentReservation>> GetReservationsAsync(Guid facilityId, CancellationToken ct = default);
    Task AddReservationAsync(RepaymentReservation reservation, CancellationToken ct = default);

    /// <summary>The loan's running total, created in a save of its own the first time so reservations race only on its token.</summary>
    Task<FacilityReservationLedger> GetOrCreateReservationLedgerAsync(Guid facilityId, CancellationToken ct = default);

    /// <summary>The loans with an active reservation or an excess case still open: what the coordination pass works.</summary>
    Task<IReadOnlyList<Guid>> GetFacilityIdsToCoordinateAsync(int take, CancellationToken ct = default);

    Task<ExcessValueCase?> GetExcessCaseAsync(Guid id, CancellationToken ct = default);
    Task<ExcessValueCase?> FindExcessCaseAsync(string dedupKey, CancellationToken ct = default);
    Task<IReadOnlyList<ExcessValueCase>> GetExcessCasesAsync(Guid facilityId, CancellationToken ct = default);
    Task AddExcessCaseAsync(ExcessValueCase excessCase, CancellationToken ct = default);

    Task AddAuditAsync(MixedRepaymentAudit entry, CancellationToken ct = default);
    Task<IReadOnlyList<MixedRepaymentAudit>> GetAuditAsync(Guid facilityId, CancellationToken ct = default);

    /// <summary>Saves; false when a unique index or a concurrency token lost a race (the loser writes nothing).</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
