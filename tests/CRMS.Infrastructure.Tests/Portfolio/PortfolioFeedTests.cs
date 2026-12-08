using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using static CRMS.Infrastructure.Tests.Portfolio.PortfolioHarness;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>CRMS-LR-017 P-FEED: the portal's attribute feed, keyed by the CRMS facility id, applied once per message id, never older over newer,
/// and used for the geography, season and commodity the dashboard filters on.</summary>
public class PortfolioFeedTests
{
    private static PortfolioAttributeMessage Message(string id, long sequence, Guid? facilityId, string? state = "Kano", string? reference = null) =>
        new(id, sequence, facilityId, reference, "FAC-1", "RH-SHF", "2026-DRY", state, "Bichi", ["Rice", "Maize"], ["EOP-1", "EOP-2"], 6_000_000m, 4_000_000m,
            "NGN", Now.AddHours(-2));

    [Fact]
    public async Task P_FEED_a_message_is_applied_once_by_its_id_and_a_repeat_gets_the_first_answer()
    {
        var h = new PortfolioHarness(nameof(P_FEED_a_message_is_applied_once_by_its_id_and_a_repeat_gets_the_first_answer));
        var f = h.Facility("F-1", 5_000_000m, 5_000_000m);

        var first = await h.Ok(h.Feed.ReceiveAsync(Message("m-1", 1, f.Id), "sha-a"));
        var again = await h.Ok(h.Feed.ReceiveAsync(Message("m-1", 1, f.Id, state: "Lagos"), "sha-b"));

        Assert.False(first.Duplicate);
        Assert.Equal("Applied", first.Outcome);
        Assert.True(again.Duplicate);
        Assert.Equal("Applied", again.Outcome);
        var row = Assert.Single(h.Db.PortfolioFacilityAttributes);
        Assert.Equal("Kano", row.State);
        Assert.Equal("sha-a", row.BodySha256);
        Assert.Equal(2_000_000m, row.UnassignedEopValue);
    }

    [Fact]
    public async Task P_FEED_an_older_message_is_kept_but_never_applied_over_a_newer_one()
    {
        var h = new PortfolioHarness(nameof(P_FEED_an_older_message_is_kept_but_never_applied_over_a_newer_one));
        var f = h.Facility("F-2", 5_000_000m, 5_000_000m);
        await h.Ok(h.Feed.ReceiveAsync(Message("m-2", 5, f.Id, state: "Kaduna"), "a"));
        var old = await h.Ok(h.Feed.ReceiveAsync(Message("m-1", 4, f.Id, state: "Kano"), "b"));

        Assert.Equal("OutOfOrder", old.Outcome);
        var current = await h.Repo.GetCurrentAttributesAsync([f.Id]);
        Assert.Equal("Kaduna", current[f.Id].State);
    }

    [Fact]
    public async Task P_FEED_an_unknown_facility_is_kept_and_answered_as_unknown_and_a_facility_can_be_named_by_reference()
    {
        var h = new PortfolioHarness(nameof(P_FEED_an_unknown_facility_is_kept_and_answered_as_unknown_and_a_facility_can_be_named_by_reference));
        var f = h.Facility("F-3", 5_000_000m, 5_000_000m);

        var unknown = await h.Ok(h.Feed.ReceiveAsync(Message("m-9", 1, Guid.NewGuid()), "x"));
        var byReference = await h.Ok(h.Feed.ReceiveAsync(Message("m-10", 1, null, reference: "F-3"), "y"));

        Assert.Equal("UnknownFacility", unknown.Outcome);
        Assert.Equal("Applied", byReference.Outcome);
        Assert.Equal(f.Id, h.Db.PortfolioFacilityAttributes.Single(a => a.MessageId == "m-10").FacilityId);
        Assert.False((await h.Feed.ReceiveAsync(Message("m-11", 1, null, reference: null), "z")).IsSuccess);
    }

    [Fact]
    public async Task P_FEED_is_refused_while_the_switch_is_off_and_its_state_drives_geography_when_the_setting_says_so()
    {
        var h = new PortfolioHarness(nameof(P_FEED_is_refused_while_the_switch_is_off_and_its_state_drives_geography_when_the_setting_says_so));
        var f = h.Facility("F-4", 5_000_000m, 5_000_000m);
        h.Balance(f, 5_000_000m);
        h.Switches.On.Clear();
        Assert.Equal(PortfolioAccessService.NotEnabled, (await h.Feed.ReceiveAsync(Message("m-1", 1, f.Id), "a")).Error);
        h.Switches.On.Add(CRMS.Domain.Aggregates.Servicing.FinancialSwitchNames.PortfolioFinancialReportingEnabled);

        await h.Ok(h.Feed.ReceiveAsync(Message("m-1", 1, f.Id, state: "Jigawa"), "a"));
        await PortfolioArrearsTests.SetPolicyAsync(h, CRMS.Domain.Aggregates.Servicing.ServicingPolicyKeys.PortfolioGeographyBasis, "\"PortalFeedState\"");
        var s = await h.SnapshotAsync();
        var row = h.Row(s.Id, f);

        Assert.Equal("Jigawa", row.State);
        Assert.Equal("Bichi", row.Lga);
        Assert.Equal("Rice,Maize", row.Commodity);
        var byCommodity = await h.Ok(h.Queries.GetRecoveryAsync(Risk, "Risk", "commodity", PortfolioFilterInput.None));
        Assert.Contains(byCommodity.ByDimension, g => g.Key == "Rice,Maize");
    }
}
