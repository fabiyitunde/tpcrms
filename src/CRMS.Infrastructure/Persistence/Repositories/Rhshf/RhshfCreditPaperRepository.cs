using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Rhshf;

public class RhshfCreditPaperRepository : IRhshfCreditPaperRepository
{
    private readonly CRMSDbContext _context;

    public RhshfCreditPaperRepository(CRMSDbContext context)
    {
        _context = context;
    }

    public async Task<RhshfCreditPaper?> GetByProfileAndCycleAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default)
        => await _context.RhshfCreditPapers
            .FirstOrDefaultAsync(x => x.RhshfCreditProfileId == rhshfCreditProfileId && x.CycleNumber == cycleNumber, ct);

    public async Task<IReadOnlyList<RhshfCreditPaper>> GetByProfileAsync(Guid rhshfCreditProfileId, CancellationToken ct = default)
        => await _context.RhshfCreditPapers
            .Where(x => x.RhshfCreditProfileId == rhshfCreditProfileId)
            .OrderBy(x => x.Version)
            .ToListAsync(ct);

    public async Task AddAsync(RhshfCreditPaper paper, CancellationToken ct = default)
        => await _context.RhshfCreditPapers.AddAsync(paper, ct);
}
