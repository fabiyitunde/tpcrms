using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Rhshf;

public class RhshfDisbursementLookup : IRhshfDisbursementLookup
{
    private readonly CRMSDbContext _context;

    public RhshfDisbursementLookup(CRMSDbContext context)
    {
        _context = context;
    }

    // No tracking, so the answer is the database's and not a copy this context loaded earlier.
    public async Task<RhshfDisbursement?> FindBookedAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default)
        => await _context.RhshfDisbursements
            .AsNoTracking()
            .Where(x => x.RhshfCreditProfileId == rhshfCreditProfileId
                && x.CycleNumber == cycleNumber
                && x.Status == RhshfDisbursementStatus.Booked)
            .OrderBy(x => x.BookedAt)
            .FirstOrDefaultAsync(ct);
}
