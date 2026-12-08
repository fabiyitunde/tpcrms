using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Persistence;

/// <summary>
/// Registers the loan repayment module's financial switches and servicing policy defaults. Adds what
/// is missing and touches nothing that exists: a switch is registered off and only ever changed by two
/// people afterwards, and a policy key starts at version 1 with the agreed default. Safe to run on
/// every start-up, in every environment.
/// <para>
/// The intranet and the API start together and both run this. When the other one registers a row
/// between this one's read and its save, the unique name (or key and version) refuses the second
/// insert; that row is then left to the one already saved and the rest are still added.
/// </para>
/// </summary>
public static class ServicingControlsSeeder
{
    public static async Task SeedAsync(CRMSDbContext context, ILogger logger, CancellationToken ct = default, TimeProvider? clock = null)
    {
        var existingSwitches = await context.FinancialSwitches.Select(s => s.Name).ToListAsync(ct);
        var missingSwitches = FinancialSwitchNames.All.Where(d => !existingSwitches.Contains(d.Name)).ToList();
        var added = new List<object>();
        foreach (var def in missingSwitches)
        {
            var sw = FinancialSwitch.Register(def.Name, def.Description, def.DeactivationProcedure);
            sw.SetAuditInfo("System Seeder", isNew: true);
            context.FinancialSwitches.Add(sw);
            added.Add(sw);
        }

        var existingKeys = await context.ServicingPolicyVersions.Select(v => v.Key).Distinct().ToListAsync(ct);
        var missingKeys = ServicingPolicyKeys.All.Where(d => !existingKeys.Contains(d.Key)).ToList();
        // Effective from the start of today, so the defaults are in force the moment they are added.
        // The clock is only passed by tests, so a seeded default is in force on the test's own date.
        var effectiveFrom = DateTime.SpecifyKind((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime.Date, DateTimeKind.Utc);
        foreach (var def in missingKeys)
        {
            var policy = ServicingPolicyVersion.SeedDefault(def.Key, def.DefaultJson, effectiveFrom);
            context.ServicingPolicyVersions.Add(policy);
            added.Add(policy);
        }

        if (added.Count == 0)
            return;

        var saved = await SaveEachToleratingDuplicatesAsync(context, added, logger, ct);
        var switchesAdded = missingSwitches.Where(d => saved.OfType<FinancialSwitch>().Any(s => s.Name == d.Name)).ToList();
        var keysAdded = missingKeys.Where(d => saved.OfType<ServicingPolicyVersion>().Any(v => v.Key == d.Key)).ToList();
        if (switchesAdded.Count > 0)
            logger.LogInformation("Registered financial switch(es), all off: {Names}.", string.Join(", ", switchesAdded.Select(d => d.Name)));
        if (keysAdded.Count > 0)
            logger.LogInformation("Seeded servicing policy default(s): {Keys}.", string.Join(", ", keysAdded.Select(d => d.Key)));
    }

    /// <summary>Saves the new rows together; when that is refused (another server added one of them a
    /// moment ago), saves them one at a time and drops each one refused. Returns the rows saved.</summary>
    private static async Task<List<object>> SaveEachToleratingDuplicatesAsync(
        CRMSDbContext context, List<object> added, ILogger logger, CancellationToken ct)
    {
        try
        {
            await context.SaveChangesAsync(ct);
            return added;
        }
        catch (DbUpdateException ex)
        {
            logger.LogWarning("Servicing controls: saving the new switches and policy defaults together was refused ({Error}); " +
                              "another server may have added some of them. Saving them one at a time.", ex.InnerException?.Message ?? ex.Message);
        }

        foreach (var row in added)
            context.Entry(row).State = EntityState.Detached;

        var saved = new List<object>();
        foreach (var row in added)
        {
            context.Add(row);
            try
            {
                await context.SaveChangesAsync(ct);
                saved.Add(row);
            }
            catch (DbUpdateException ex)
            {
                context.Entry(row).State = EntityState.Detached;
                logger.LogInformation("Servicing controls: {Row} was not added ({Error}); it is taken to be there already.",
                    Describe(row), ex.InnerException?.Message ?? ex.Message);
            }
        }
        return saved;
    }

    private static string Describe(object row) => row switch
    {
        FinancialSwitch s => $"financial switch {s.Name}",
        ServicingPolicyVersion v => $"servicing policy {v.Key}",
        _ => row.GetType().Name,
    };
}
