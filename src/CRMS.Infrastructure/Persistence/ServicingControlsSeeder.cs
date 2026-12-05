using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Persistence;

/// <summary>
/// Registers the loan repayment module's financial switches and servicing policy defaults. Adds what
/// is missing and touches nothing that exists: a switch is registered off and only ever changed by two
/// people afterwards, and a policy key starts at version 1 with the agreed default. Safe to run on
/// every start-up, in every environment.
/// </summary>
public static class ServicingControlsSeeder
{
    public static async Task SeedAsync(CRMSDbContext context, ILogger logger, CancellationToken ct = default)
    {
        var existingSwitches = await context.FinancialSwitches.Select(s => s.Name).ToListAsync(ct);
        var missingSwitches = FinancialSwitchNames.All.Where(d => !existingSwitches.Contains(d.Name)).ToList();
        foreach (var def in missingSwitches)
        {
            var sw = FinancialSwitch.Register(def.Name, def.Description, def.DeactivationProcedure);
            sw.SetAuditInfo("System Seeder", isNew: true);
            context.FinancialSwitches.Add(sw);
        }

        var existingKeys = await context.ServicingPolicyVersions.Select(v => v.Key).Distinct().ToListAsync(ct);
        var missingKeys = ServicingPolicyKeys.All.Where(d => !existingKeys.Contains(d.Key)).ToList();
        // Effective from the start of today, so the defaults are in force the moment they are added.
        var effectiveFrom = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);
        foreach (var def in missingKeys)
            context.ServicingPolicyVersions.Add(ServicingPolicyVersion.SeedDefault(def.Key, def.DefaultJson, effectiveFrom));

        if (missingSwitches.Count == 0 && missingKeys.Count == 0)
            return;

        await context.SaveChangesAsync(ct);
        if (missingSwitches.Count > 0)
            logger.LogInformation("Registered financial switch(es), all off: {Names}.", string.Join(", ", missingSwitches.Select(d => d.Name)));
        if (missingKeys.Count > 0)
            logger.LogInformation("Seeded servicing policy default(s): {Keys}.", string.Join(", ", missingKeys.Select(d => d.Key)));
    }
}
