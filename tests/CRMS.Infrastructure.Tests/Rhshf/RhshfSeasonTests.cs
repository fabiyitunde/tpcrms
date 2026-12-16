using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CRMS.Infrastructure.Tests.Rhshf;

/// <summary>
/// The season, read from the portal's session code, decides the loan's tenor and grace period
/// (December 2026: dry 6 months with 4 months' grace, wet 9 with 6). Recorded on arrival, read for
/// cases received before, and settable by hand where the code names neither.
/// </summary>
public class RhshfSeasonTests
{
    private static SubmitConsolidatedEopRequest WithSession(string code, string name = "Season", Guid? facId = null) =>
        RhshfEopAmendmentTests.Request(4_000m, revision: 1, facId: facId) with { Session = new RhshfSessionDto(code, name) };

    [Theory]
    [InlineData("2026-DRY-S5", RhshfSeason.Dry)]
    [InlineData("2027-wet-s1", RhshfSeason.Wet)]
    [InlineData("2026-DRY", RhshfSeason.Dry)]
    [InlineData("DRYWET-2026", RhshfSeason.Unknown)]   // a word that only contains the letters is not a season
    [InlineData("2026-DRY-WET", RhshfSeason.Unknown)]  // both named: not guessed
    [InlineData("2026-S5", RhshfSeason.Unknown)]
    [InlineData("", RhshfSeason.Unknown)]
    public void The_season_is_read_from_whole_words_in_the_session_code(string code, RhshfSeason expected)
        => Assert.Equal(expected, RhshfSeasonReader.FromSessionCode(code));

    [Fact]
    public async Task A_submission_records_its_season_and_it_survives_a_reload()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var created = await handler.Handle(new SubmitConsolidatedEopCommand(WithSession("2027-WET-S1", "FYP-YOKRI"), "{}"));
        Assert.True(created.IsSuccess, created.Error);

        db.ChangeTracker.Clear();
        var profile = (await new RhshfCreditProfileRepository(db).GetByReferenceAsync(created.Data!.Reference))!;
        Assert.Equal(RhshfSeason.Wet, profile.Season);
        Assert.False(profile.SeasonSetManually);
    }

    [Fact]
    public async Task Startup_reads_the_season_of_older_cases_but_never_overwrites_one_set_by_hand()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var reference = (await handler.Handle(new SubmitConsolidatedEopCommand(WithSession("2026-DRY-S5"), "{}"))).Data!.Reference;

        async Task<RhshfSeason> AfterStartup(bool setByHand)
        {
            // As a row from before the column existed: Unknown.
            var row = await db.RhshfCreditProfiles.SingleAsync();
            db.Entry(row).Property(x => x.Season).CurrentValue = RhshfSeason.Unknown;
            db.Entry(row).Property(x => x.SeasonSetManually).CurrentValue = setByHand;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            await RhshfWorkflowSeeder.SeedAsync(db, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            await RhshfWorkflowSeeder.SeedAsync(db, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

            db.ChangeTracker.Clear();
            return (await new RhshfCreditProfileRepository(db).GetByReferenceAsync(reference))!.Season;
        }

        Assert.Equal(RhshfSeason.Dry, await AfterStartup(setByHand: false));
        Assert.Equal(RhshfSeason.Unknown, await AfterStartup(setByHand: true));
    }

    [Fact]
    public async Task An_officer_sets_a_season_the_code_did_not_name_and_the_trail_says_how_it_was_confirmed()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var reference = (await handler.Handle(new SubmitConsolidatedEopCommand(WithSession("2026-S5"), "{}"))).Data!.Reference;
        var setter = new SetRhshfSeasonHandler(new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db), db);

        var refused = await setter.Handle(new SetRhshfSeasonCommand(reference, Guid.NewGuid(), RhshfSeason.Wet, " "));
        var set = await setter.Handle(new SetRhshfSeasonCommand(reference, Guid.NewGuid(), RhshfSeason.Wet, "Portal team confirmed S5 is wet."));

        Assert.False(refused.IsSuccess);
        Assert.True(set.IsSuccess, set.Error);
        db.ChangeTracker.Clear();
        var profile = (await new RhshfCreditProfileRepository(db).GetByReferenceAsync(reference))!;
        Assert.Equal((RhshfSeason.Wet, true), (profile.Season, profile.SeasonSetManually));
        Assert.Contains(profile.StatusHistory, h => h.Action.StartsWith("Season set to wet season by hand")
            && h.Note == "Portal team confirmed S5 is wet.");
    }

    [Fact]
    public async Task The_season_cannot_change_under_an_open_offer()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var reference = (await handler.Handle(new SubmitConsolidatedEopCommand(WithSession("2026-S5"), "{}"))).Data!.Reference;
        var profile = (await new RhshfCreditProfileRepository(db).GetByReferenceAsync(reference))!;
        await new RhshfOfferRepository(db).AddAsync(RhshfOffer.Create(profile.Id, profile.CurrentCycleNumber, "offer.pdf").Value);
        await db.SaveChangesAsync();

        var result = await new SetRhshfSeasonHandler(new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db), db)
            .Handle(new SetRhshfSeasonCommand(reference, Guid.NewGuid(), RhshfSeason.Dry, "Confirmed."));

        Assert.False(result.IsSuccess);
        Assert.Contains("offer", result.Error);
    }

    [Fact]
    public void Each_season_has_the_banks_terms_until_an_administrator_changes_them()
    {
        var product = LoanProduct.Create("RHSHF", "RH-SHF", "d", LoanProductType.Rhshf,
            CRMS.Domain.ValueObjects.Money.Create(1), CRMS.Domain.ValueObjects.Money.Create(10), 1, 12, 9m).Value;

        Assert.Equal(new RhshfRepaymentPlan(RhshfSeason.Dry, 6, 4), product.RhshfRepaymentPlanFor(RhshfSeason.Dry));
        Assert.Equal(new RhshfRepaymentPlan(RhshfSeason.Wet, 9, 6), product.RhshfRepaymentPlanFor(RhshfSeason.Wet));
        Assert.Null(product.RhshfRepaymentPlanFor(RhshfSeason.Unknown));

        Assert.True(product.SetRhshfSeasonTerms(null, null, 12, 8).IsSuccess);
        Assert.Equal(new RhshfRepaymentPlan(RhshfSeason.Wet, 12, 8), product.RhshfRepaymentPlanFor(RhshfSeason.Wet));
        // Grace as long as the tenor would leave nothing to repay in.
        Assert.True(product.SetRhshfSeasonTerms(6, 6, null, null).IsFailure);
    }

    [Theory]
    [InlineData(6, 4, "6 months: no repayment for the first 4 months, then 2 monthly instalments (months 5 and 6)")]
    [InlineData(9, 6, "9 months: no repayment for the first 6 months, then 3 monthly instalments (months 7 to 9)")]
    [InlineData(9, 8, "9 months, repaid in one payment at the end of month 9")]
    public void The_terms_read_the_same_everywhere(int tenor, int grace, string expected)
        => Assert.Equal(expected, new RhshfRepaymentPlan(RhshfSeason.Dry, tenor, grace).Describe());

    [Fact]
    public void An_offer_from_before_the_season_set_the_terms_is_booked_as_it_said_in_one_payment()
    {
        var offer = RhshfOffer.Create(Guid.NewGuid(), 1, "offer.pdf").Value;
        offer.RecordTerms(9, 9m, 600_000m);

        Assert.Equal(new RhshfRepaymentPlan(RhshfSeason.Dry, 9, 8), offer.RepaymentPlan(RhshfSeason.Dry));
    }
}
