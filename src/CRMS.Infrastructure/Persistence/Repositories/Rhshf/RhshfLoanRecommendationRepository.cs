using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Rhshf;

public class RhshfLoanRecommendationRepository : IRhshfLoanRecommendationRepository
{
    private readonly CRMSDbContext _context;

    public RhshfLoanRecommendationRepository(CRMSDbContext context)
    {
        _context = context;
    }

    public async Task<RhshfLoanRecommendation?> GetLatestAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default)
        => await _context.RhshfLoanRecommendations
            .Where(r => r.RhshfCreditProfileId == rhshfCreditProfileId && r.CycleNumber == cycleNumber)
            .OrderByDescending(r => r.Version)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<RhshfLoanRecommendation>> GetHistoryAsync(Guid rhshfCreditProfileId, CancellationToken ct = default)
        => await _context.RhshfLoanRecommendations
            .Where(r => r.RhshfCreditProfileId == rhshfCreditProfileId)
            .OrderByDescending(r => r.CycleNumber).ThenByDescending(r => r.Version)
            .ToListAsync(ct);

    public async Task AddAsync(RhshfLoanRecommendation recommendation, CancellationToken ct = default)
        => await _context.RhshfLoanRecommendations.AddAsync(recommendation, ct);
}
