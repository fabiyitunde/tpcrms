using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Domain.Interfaces;

public interface IRhshfLoanRecommendationRepository
{
    /// <summary>The cycle's latest recommendation — the one in force — or null if none was saved.</summary>
    Task<RhshfLoanRecommendation?> GetLatestAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default);

    /// <summary>Every recommendation on the case, newest first.</summary>
    Task<IReadOnlyList<RhshfLoanRecommendation>> GetHistoryAsync(Guid rhshfCreditProfileId, CancellationToken ct = default);

    Task AddAsync(RhshfLoanRecommendation recommendation, CancellationToken ct = default);
}
