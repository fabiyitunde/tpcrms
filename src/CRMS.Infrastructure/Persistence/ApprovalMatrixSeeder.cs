using CRMS.Domain.Aggregates.Approvals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Persistence;

/// <summary>
/// Puts in version 1 of the approval matrix (the starting matrix proposed on CRMSQA#16) when an
/// environment has no matrix at all. Once any version exists it touches nothing: every later version
/// is proposed by one person and approved by another on Admin > Approval Matrix. Safe on every start.
/// </summary>
public static class ApprovalMatrixSeeder
{
    public static async Task SeedAsync(CRMSDbContext context, ILogger logger, CancellationToken ct = default)
    {
        if (await context.ApprovalMatrixVersions.AnyAsync(ct))
        {
            await AddMissingActionsAsync(context, logger, ct);
            return;
        }

        var v1 = ApprovalMatrixVersion.SeedStarting(DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc));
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

    /// <summary>
    /// Add-missing, never all-or-nothing: an environment seeded before an action existed (the booking
    /// actions of CRMS-LR-003) gets that action's starting rule as a new system version, with every rule
    /// already approved unchanged. A version waiting for approval is left alone; its proposer's version
    /// must then name the new action itself. Runs only while the version in force lacks an action.
    /// </summary>
    private static async Task AddMissingActionsAsync(CRMSDbContext context, ILogger logger, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var active = await context.ApprovalMatrixVersions
            .Where(v => v.Status == ApprovalMatrixStatus.Active && v.EffectiveFrom <= now)
            .OrderByDescending(v => v.Version).FirstOrDefaultAsync(ct);
        if (active is null || active.MissingStartingRules().Count == 0)
            return;
        // An approved version still waiting for its effective date would be shadowed by a higher number.
        if (await context.ApprovalMatrixVersions.AnyAsync(v => v.Status == ApprovalMatrixStatus.Active && v.EffectiveFrom > now, ct))
        {
            logger.LogWarning("Approval matrix: new actions have no rule, but an approved version takes effect later; nothing added.");
            return;
        }

        var next = (await context.ApprovalMatrixVersions.MaxAsync(v => v.Version, ct)) + 1;
        var added = ApprovalMatrixVersion.SeedMissingActions(active, next, DateTime.SpecifyKind(now.Date, DateTimeKind.Utc));
        if (active.Supersede(next).IsFailure)
            return;
        context.ApprovalMatrixVersions.Add(added);
        try
        {
            await context.SaveChangesAsync(ct);
            logger.LogInformation("Approval matrix v{Version}: starting rules added for new actions; v{Previous} superseded.", next, active.Version);
        }
        catch (DbUpdateException ex)
        {
            // The other host added it first (unique version number, concurrency token on the old version).
            context.Entry(added).State = EntityState.Detached;
            await context.Entry(active).ReloadAsync(ct);
            logger.LogInformation("Approval matrix v{Version} was not added ({Error}); it is taken to be there already.",
                next, ex.InnerException?.Message ?? ex.Message);
        }
    }
}
