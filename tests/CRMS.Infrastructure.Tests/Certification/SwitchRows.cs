using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Certification;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Certification;

/// <summary>
/// The switch registry's rows as the activation phases read them (CRMS-LR-020 §11), written through the switch's own maker and
/// checker steps (a risk manager asks, a system administrator approves) for harnesses that do not go through the release handlers.
/// </summary>
internal static class SwitchRows
{
    public const string Environment = "UAT";
    private static readonly Guid MakerId = Guid.NewGuid();
    private static readonly Guid CheckerId = Guid.NewGuid();

    /// <summary>Each switch on, in the phase given (General when not named), for the programmes given (every programme when null).</summary>
    public static async Task SetAsync(Func<CRMSDbContext> ctx, IReadOnlyDictionary<string, ActivationSettings?> switches, string? programmes = null)
    {
        await using var db = ctx();
        foreach (var (name, activation) in switches)
        {
            var sw = await db.FinancialSwitches.Include(s => s.Changes).FirstOrDefaultAsync(s => s.Name == name);
            if (sw is null)
            {
                sw = FinancialSwitch.Register(name, name, "Turn it off.");
                db.FinancialSwitches.Add(sw);
            }
            var asked = sw.RequestChange(true, Environment, programmes, null, "BOA-TEST", "Test", MakerId, "Risk Maker", [Roles.RiskManager],
                activation ?? new ActivationSettings(ActivationPhase.General));
            if (asked.IsFailure) throw new InvalidOperationException(asked.Error);
            var approved = sw.Approve(CheckerId, "Admin Checker", [Roles.SystemAdmin]);
            if (approved.IsFailure) throw new InvalidOperationException(approved.Error);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>The switches a posting of this type needs: <paramref name="shadow"/> in shadow, the rest generally on.</summary>
    public static Task ShadowAsync(Func<CRMSDbContext> ctx, IEnumerable<string> needed, string shadow, string? programmes = null) =>
        SetAsync(ctx, needed.Distinct().ToDictionary(n => n, n => n == shadow ? new ActivationSettings(ActivationPhase.Shadow) : (ActivationSettings?)null),
            programmes);

    /// <summary>The activation phases as the host wires them, over the given context.</summary>
    public static ActivationScope Scope(CRMSDbContext db, TimeProvider clock) =>
        new(new FinancialSwitchRepository(db), new ServicingEnvironment(Environment), new FinancialPostingRepository(db), new ReleaseCertificationRepository(db),
            new PortfolioRepository(db), NullLogger<ActivationScope>.Instance, clock);
}
