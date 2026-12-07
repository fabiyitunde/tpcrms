using CRMS.Application.Commodity;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Commodity;

/// <summary>
/// CRMS-LR-008 (CRMSQA#12) WR-006 and Dec 1: warehouse receipts taken as loan security. A receipt is pledged by one IC
/// officer and approved by a second, released the same way, pledged once, and never both security and settlement grain.
/// Also the portal's eligibility read (EWR-023) and the exception register rule for the receipt exceptions.
/// </summary>
public class ReceiptPledgeTests
{
    private static async Task<(EwrHarness H, WarehouseReceiptDto R)> VerifiedAsync(string number)
    {
        var h = await EwrHarness.StartAsync();
        return (h, await h.VerifiedAsync(number));
    }

    [Fact]
    public async Task WR_006_a_receipt_is_pledged_by_one_IC_officer_and_approved_by_a_second_then_blocks_settlement()
    {
        var (h, r) = await VerifiedAsync("P-006");
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var p = await h.PledgeAsync(r.Id, 30m);
        Assert.True(p.IsSuccess, p.Error);
        Assert.Equal(nameof(ReceiptPledgeStatus.PendingApproval), p.Data!.Status);
        Assert.Equal(h.M.FacilityReference, p.Data.FacilityReference);

        // Pending already blocks: a pledge in waiting is not free grain.
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("P-006", CommodityRoute.LoanOffset, 1m))).IsSuccess);

        Assert.False((await h.DecidePledgeAsync(p.Data.Id, by: EwrHarness.IcMaker)).IsSuccess);
        Assert.False((await h.DecidePledgeAsync(p.Data.Id, by: ApprovalHarness.Admin)).IsSuccess);
        Assert.False((await h.DecidePledgeAsync(p.Data.Id, by: ApprovalHarness.FcChecker)).IsSuccess);
        var approved = await h.DecidePledgeAsync(p.Data.Id);
        Assert.True(approved.IsSuccess, approved.Error);
        Assert.Equal(nameof(ReceiptPledgeStatus.Active), approved.Data!.Status);

        var held = await h.ValueAsync(r.Id, h.Allocation("P-006", CommodityRoute.LoanOffset, 1m));
        Assert.False(held.IsSuccess);
        Assert.Contains("pledged as security", held.Error);
        var e = (await h.EligibilityAsync("P-006")).Data!;
        Assert.True(e.Pledged);
        Assert.False(e.Eligible);
        Assert.Contains(e.Reasons, x => x.Contains("pledged as security"));
        var history = await h.ReceiptAsync(r.Id);
        Assert.Contains(history.History, l => l.Action == ReceiptHistoryAction.PledgeRecorded);
    }

    [Fact]
    public async Task WR_006_a_receipt_is_pledged_once()
    {
        var (h, r) = await VerifiedAsync("P-ONCE");
        var p = (await h.PledgeAsync(r.Id, 30m)).Data!;
        await h.DecidePledgeAsync(p.Id);
        var second = await h.PledgeAsync(r.Id, 10m);
        Assert.False(second.IsSuccess);
        Assert.Contains("pledged once", second.Error);
        await using var db = h.Ctx();
        Assert.Single(db.WarehouseReceiptPledges.Where(x => x.LiveReceiptKey == "AFEX:P-ONCE"));
    }

    [Fact]
    public async Task WR_006_release_takes_two_officers_and_frees_the_receipt_for_settlement()
    {
        var (h, r) = await VerifiedAsync("P-REL");
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var p = (await h.PledgeAsync(r.Id, 30m)).Data!;
        await h.DecidePledgeAsync(p.Id);

        Assert.False((await h.RequestPledgeReleaseAsync(p.Id, by: ApprovalHarness.FcMaker)).IsSuccess);
        Assert.True((await h.RequestPledgeReleaseAsync(p.Id)).IsSuccess);
        // Still in force while the release waits.
        Assert.True((await h.EligibilityAsync("P-REL")).Data!.Pledged);
        Assert.False((await h.DecidePledgeReleaseAsync(p.Id, by: EwrHarness.IcMaker)).IsSuccess);
        var released = await h.DecidePledgeReleaseAsync(p.Id);
        Assert.True(released.IsSuccess, released.Error);
        Assert.Equal(nameof(ReceiptPledgeStatus.Released), released.Data!.Status);

        Assert.False((await h.EligibilityAsync("P-REL")).Data!.Pledged);
        Assert.True((await h.ValueAsync(r.Id, h.Allocation("P-REL", CommodityRoute.LoanOffset, 1m))).IsSuccess);
        // A released receipt may be pledged again later; the old pledge stays on record.
        await using var db = h.Ctx();
        Assert.Single(db.WarehouseReceiptPledges.Where(x => x.ReceiptId == r.Id));
    }

    [Fact]
    public async Task WR_006_a_rejected_pledge_frees_the_receipt()
    {
        var (h, r) = await VerifiedAsync("P-REJ");
        var p = (await h.PledgeAsync(r.Id, 30m)).Data!;
        Assert.True((await h.DecidePledgeAsync(p.Id, approve: false)).IsSuccess);
        Assert.False((await h.EligibilityAsync("P-REJ")).Data!.Pledged);
        Assert.True((await h.PledgeAsync(r.Id, 30m)).IsSuccess);
    }

    [Fact]
    public async Task WR_006_and_WR_008_a_receipt_is_used_once_as_security_or_for_settlement_never_both()
    {
        var (h, r) = await VerifiedAsync("P-USED");
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        // Grain already valued for settlement cannot be pledged.
        await h.ValueAsync(r.Id, h.Allocation("P-USED", CommodityRoute.OrdinarySale, 5m));
        var valued = await h.PledgeAsync(r.Id, 10m);
        Assert.False(valued.IsSuccess);
        Assert.Contains("used once", valued.Error);

        // Grain the LR-007 register holds claimed for a route cannot be pledged either.
        var h2 = await EwrHarness.StartAsync();
        var r2 = await h2.VerifiedAsync("P-CLAIMED");
        h2.Allocations.Claimed["AFEX:P-CLAIMED"] = 3m;
        var claimed = await h2.PledgeAsync(r2.Id, 10m);
        Assert.False(claimed.IsSuccess);
        Assert.Contains("already allocated for settlement", claimed.Error);

        // And without the LR-007 register connected, nobody can say, so no pledge is taken.
        h2.Allocations.Claimed.Clear();
        h2.Allocations.Wired = false;
        Assert.False((await h2.PledgeAsync(r2.Id, 10m)).IsSuccess);
    }

    [Fact]
    public async Task WR_006_only_a_freshly_verified_receipt_of_the_loans_own_FAC_can_be_pledged_up_to_its_accepted_tonnes()
    {
        var (h, r) = await VerifiedAsync("P-RULES");
        Assert.False((await h.PledgeAsync(r.Id, 30.001m)).IsSuccess);
        Assert.False((await h.PledgeAsync(r.Id, 10m, facilityId: h.M.P.OtherFacilityId)).IsSuccess);
        Assert.False((await h.PledgeAsync(r.Id, 10m, by: ApprovalHarness.FcMaker)).IsSuccess);
        h.Clock.Now = h.Clock.Now.AddHours(25);
        var stale = await h.PledgeAsync(r.Id, 10m);
        Assert.False(stale.IsSuccess);
        Assert.Contains("Verify it again", stale.Error);

        var h2 = await EwrHarness.StartAsync();
        var unverified = (await h2.RegisterAsync("P-UNVERIFIED")).Data!;
        Assert.False((await h2.PledgeAsync(unverified.Id, 1m)).IsSuccess);
    }

    [Fact]
    public async Task WR_006_a_pledge_the_exchange_reports_after_the_offset_was_reserved_stops_the_posting()
    {
        var (h, r) = await VerifiedAsync("P-EVID");
        await h.PriceAsync(CommodityRoute.LoanOffset, 40_000m);
        var v = await h.ApprovedValuationAsync(r.Id, h.Allocation("P-EVID", CommodityRoute.LoanOffset, 10m));
        CommodityEvidence ev;
        await using (var db = h.Ctx())
            ev = (await h.Evidence(db).CheckOffsetAsync(v.GrainAllocationId, h.M.FacilityId, "RHSHF", v.NetValue)).Evidence!;
        // A pledge cannot be raised on valued grain, so the exchange reports the receipt pledged instead.
        await h.NoticeAsync("P-EVID", "evt-p", 1, enc: ReceiptEncumbranceStatus.Pledged);
        await using (var db = h.Ctx())
            Assert.False((await h.Evidence(db).RecheckAsync(ev.VerificationId, ev.VerificationFingerprint, ev.ValuationId, ev.ValuationFingerprint)).IsSuccess);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.CommoditySettlementQuantityConflict);
    }

    [Fact]
    public async Task Pledges_switched_off_none_can_be_recorded_and_live_ones_stay_in_force()
    {
        var (h, r) = await VerifiedAsync("P-OFF");
        var p = (await h.PledgeAsync(r.Id, 30m)).Data!;
        await h.DecidePledgeAsync(p.Id);
        h.Switches.On.Remove(FinancialSwitchNames.WarehouseReceiptPledgesEnabled);
        Assert.Equal(CommodityGate.PledgesOff, (await h.PledgeAsync(r.Id, 1m)).Error);
        Assert.Equal(CommodityGate.PledgesOff, (await h.RequestPledgeReleaseAsync(p.Id)).Error);
        Assert.True((await h.EligibilityAsync("P-OFF")).Data!.Pledged);
    }

    // ── The portal's read (EWR-023) ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task EWR_023_another_FACs_receipt_and_an_unknown_receipt_are_answered_alike_as_not_found()
    {
        var (h, _) = await VerifiedAsync("P-023");
        var own = await h.EligibilityAsync("P-023", facId: "FAC-1");
        Assert.True(own.IsSuccess, own.Error);
        Assert.True(own.Data!.Eligible);
        Assert.Equal(h.Clock.Now.AddHours(24), own.Data.FreshUntil);

        var other = await h.EligibilityAsync("P-023", facId: "FAC-2");
        var unknown = await h.EligibilityAsync("P-NONE", facId: "FAC-1");
        var noFac = await h.EligibilityAsync("P-023", facId: null);
        Assert.Equal(GetReceiptEligibilityHandler.NotFound, other.Error);
        Assert.Equal(GetReceiptEligibilityHandler.NotFound, unknown.Error);
        Assert.False(noFac.IsSuccess);
        // Staff with a viewing role see any receipt; others none.
        Assert.True((await h.EligibilityAsync("P-023", staff: ApprovalHarness.Auditor)).IsSuccess);
        Assert.False((await h.EligibilityAsync("P-023", staff: ApprovalHarness.Outsider)).IsSuccess);
    }

    // ── The exception register ───────────────────────────────────────────────────────────────────

    public static IEnumerable<object[]> CommodityExceptionTypes() =>
        Enum.GetValues<ServicingExceptionType>().Where(ServicingReconciliationRules.IsCommodityCheck).Select(t => new object[] { t });

    [Fact]
    public void Every_section_15_exception_is_in_the_register_and_none_clears_itself()
    {
        var types = CommodityExceptionTypes().Select(o => (ServicingExceptionType)o[0]).ToList();
        // §15's eighteen controlled exceptions, plus a disputed or suspended receipt.
        Assert.Equal(19, types.Count);
        Assert.All(types, t => Assert.False(ServicingReconciliationRules.ClearsItself(t), $"{t} must not clear itself"));
        Assert.All(Enum.GetValues<ReceiptFindingType>(), f => Assert.True(ServicingReconciliationRules.IsCommodityCheck(CommodityExceptionWriter.TypeOf(f))));
    }

    [Fact]
    public async Task A_reconcile_pass_after_receipt_exceptions_are_raised_leaves_every_one_of_them_open()
    {
        var h = await EwrHarness.StartAsync();
        var types = CommodityExceptionTypes().Select(o => (ServicingExceptionType)o[0]).ToList();
        await using (var db = h.Ctx())
        {
            // Raised against the loan itself (the worst case for the nightly read-back) and against a receipt.
            foreach (var t in types)
            {
                db.ServicingReconciliationExceptions.Add(ServicingReconciliationException.Open(h.M.FacilityId, h.M.FacilityReference, t,
                    ServicingExceptionSeverity.Medium, "e", "a", "raised for the test", null, h.Clock.Now, "Internal Control", $"EWR:TEST:{t}"));
                db.ServicingReconciliationExceptions.Add(ServicingReconciliationException.Open(Guid.Empty, "AFEX:R1", t,
                    ServicingExceptionSeverity.Medium, "e", "a", "raised for the test", null, h.Clock.Now, "Internal Control", $"EWR:AFEX:R1:{t}"));
            }
            await db.SaveChangesAsync();
        }

        await h.M.ReconcileLoanAsync();
        await h.M.ReconcileLoanAsync();

        await using var check = h.Ctx();
        var mine = await check.ServicingReconciliationExceptions.AsNoTracking()
            .Where(x => x.SubjectKey != null && x.SubjectKey.StartsWith("EWR:")).ToListAsync();
        Assert.Equal(types.Count * 2, mine.Count);
        Assert.All(mine, x => Assert.Equal(ServicingExceptionStatus.Open, x.Status));
    }
}
