using CRMS.Domain.Aggregates.Approvals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Persistence;

/// <summary>
/// Puts in version 1 of the approval matrix (the starting matrix proposed on CRMSQA#16) when an
/// environment has no matrix at all. Once any version exists it writes nothing, ever: every later
/// version is proposed by one person and approved by another on Admin > Approval Matrix. An action
/// the CRMS gained after the version in force was approved (the booking actions of CRMS-LR-003) is
/// routed by its seeded default rule, read at the time (<see cref="ApprovalMatrixVersion.FindOrDefault"/>)
/// and shown on the page as a default not yet in an approved version, until an approved version names it.
/// Safe on every start. Version 1 is in force from the start of the day it is seeded; <paramref name="clock"/>
/// lets a test seed it on the test's own date rather than the machine's.
/// </summary>
public static class ApprovalMatrixSeeder
{
    public static async Task SeedAsync(CRMSDbContext context, ILogger logger, CancellationToken ct = default, TimeProvider? clock = null)
    {
        if (await context.ApprovalMatrixVersions.AnyAsync(ct))
            return;

        var v1 = ApprovalMatrixVersion.SeedStarting(DateTime.SpecifyKind((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime.Date, DateTimeKind.Utc));
        context.ApprovalMatrixVersions.Add(v1);
        try
        {
            await context.SaveChangesAsync(ct);
            logger.LogInformation("Seeded the starting approval matrix (v1).");
        }
        catch (DbUpdateException ex)
        {
            // The other host (intranet or API) put it in between this one's read and its save: the
            // unique version number refused the second.
            context.Entry(v1).State = EntityState.Detached;
            logger.LogInformation("Approval matrix v1 was not added ({Error}); it is taken to be there already.",
                ex.InnerException?.Message ?? ex.Message);
        }
    }
}
