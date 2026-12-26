using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Domain.Interfaces;

public interface IRhshfCreditPaperRepository
{
    Task<RhshfCreditPaper?> GetByProfileAndCycleAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default);
    /// <summary>Every paper on the case, oldest first.</summary>
    Task<IReadOnlyList<RhshfCreditPaper>> GetByProfileAsync(Guid rhshfCreditProfileId, CancellationToken ct = default);
    Task AddAsync(RhshfCreditPaper paper, CancellationToken ct = default);
}
