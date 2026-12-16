using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CRMS.Infrastructure.Tests.Rhshf;

/// <summary>
/// Audited accounts moved from the filled-in Excel template to the auditor's PDF (December 2026). A
/// new environment starts on PDF; an existing one still on the old seeded rule is moved at startup;
/// a rule an administrator chose is left as it is.
/// </summary>
public class RhshfAuditedAccountsRuleTests
{
    private static CRMSDbContext Db() => new(new DbContextOptionsBuilder<CRMSDbContext>()
        .UseInMemoryDatabase("RhshfAuditedAccountsRule_" + Guid.NewGuid()).Options);

    private static async Task<(string? Formats, bool Template)> AccountsRuleAfterStartup(CRMSDbContext db)
    {
        await RhshfWorkflowSeeder.SeedAsync(db, NullLogger.Instance);
        db.ChangeTracker.Clear();
        var r = await db.RhshfDocumentRequirements.SingleAsync(x => x.Category == RhshfDocumentCategory.AuditedFinancials);
        return (r.AllowedFormats, r.MustMatchFinancialTemplate);
    }

    private static async Task SetAccountsRule(CRMSDbContext db, RhshfDocumentFormat[] formats, bool template)
    {
        var r = await db.RhshfDocumentRequirements.SingleAsync(x => x.Category == RhshfDocumentCategory.AuditedFinancials);
        r.SetFormatRules(formats, template);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task A_new_environment_asks_for_the_audited_accounts_as_a_PDF()
        => Assert.Equal(("Pdf", false), await AccountsRuleAfterStartup(Db()));

    [Fact]
    public async Task A_slot_still_on_the_old_template_rule_is_moved_to_PDF()
    {
        var db = Db();
        await RhshfWorkflowSeeder.SeedAsync(db, NullLogger.Instance);
        await SetAccountsRule(db, [RhshfDocumentFormat.Spreadsheet], template: true);

        Assert.Equal(("Pdf", false), await AccountsRuleAfterStartup(db));
    }

    [Fact]
    public async Task A_rule_an_administrator_chose_is_left_alone()
    {
        var db = Db();
        await RhshfWorkflowSeeder.SeedAsync(db, NullLogger.Instance);
        await SetAccountsRule(db, [RhshfDocumentFormat.Pdf, RhshfDocumentFormat.Spreadsheet], template: false);

        Assert.Equal(("Pdf,Spreadsheet", false), await AccountsRuleAfterStartup(db));
    }
}
