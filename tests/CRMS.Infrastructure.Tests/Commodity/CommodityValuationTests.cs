using CRMS.Application.Commodity;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Commodity;

/// <summary>
/// CRMS-LR-008 (CRMSQA#12) prices and valuation: two-person price versions, the value of each LR-007 allocation fixed
/// from the approved price for its route, the tonnes never valued twice, and the money side left to the per-loan
/// reservation and the posting orchestrator. Each test is named after the row it proves.
/// </summary>
public class CommodityValuationTests
{
    /// <summary>A grain offset reserved as the LR-007 intake reserves it, under GrainRepaymentPostingEnabled.</summary>
    private static ReservationRequest GrainOffset(string allocationId, decimal amount, EwrHarness h) =>
        new(ReservationChannel.Grain, allocationId, h.M.FacilityId, h.M.FacilityReference, EwrHarness.Fac, amount, "NGN", null, "e-WR evidence",
            AllowPartial: true, EnablingSwitch: FinancialSwitchNames.GrainRepaymentPostingEnabled);

    private static CommodityValuationItemInput Adj(decimal a, string code = "MOIST") => new(CommodityValuationItemKind.Adjustment, code, "Moisture above 13%", a);
    private static CommodityValuationItemInput Ded(decimal a, string code = "STORE") => new(CommodityValuationItemKind.Deduction, code, "Storage charge", a);

    [Fact]
    public async Task EWR_014_and_VAL_001_with_no_approved_price_nothing_is_valued_and_the_gap_is_raised()
    {
        var h = await EwrHarness.StartAsync();
        var r = await h.VerifiedAsync("V-014");
        Assert.Null(r.OffsetValueAtVerification); // nothing is guessed at verification either
        var pending = await h.ProposePriceAsync(CommodityRoute.LoanOffset, 400_000m); // proposed, not approved: not a price
        Assert.True(pending.IsSuccess);

        var v = await h.ValueAsync(r.Id, h.Allocation("V-014", CommodityRoute.LoanOffset, 10m));
        Assert.False(v.IsSuccess);
        Assert.Contains("no approved price", v.Error);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.CommodityPriceMissing);
        await using var db = h.Ctx();
        Assert.Empty(db.CommodityValuations);
    }

    [Fact]
    public async Task EWR_015_an_expired_or_stale_price_version_is_refused()
    {
        var h = await EwrHarness.StartAsync();
        var r = await h.VerifiedAsync("V-015");
        // Ended yesterday.
        var ended = await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m, from: h.Today.AddDays(-5), priceDate: h.Today.AddDays(-5), to: h.Today.AddDays(-1));
        var v = await h.ValueAsync(r.Id, h.Allocation("V-015", CommodityRoute.LoanOffset, 10m), priceVersionId: ended.Id);
        Assert.False(v.IsSuccess);
        Assert.Contains("expired", v.Error);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.CommodityPriceStale);

        // In force, but quoted more than the policy's 7 days ago: stale.
        var h2 = await EwrHarness.StartAsync();
        var r2 = await h2.VerifiedAsync("V-015B");
        await h2.PriceAsync(CommodityRoute.LoanOffset, 400_000m, priceDate: h2.Today.AddDays(-8), from: h2.Today.AddDays(-8));
        var stale = await h2.ValueAsync(r2.Id, h2.Allocation("V-015B", CommodityRoute.LoanOffset, 10m));
        Assert.False(stale.IsSuccess);
        Assert.Contains("more than 7 days ago", stale.Error);
    }

    [Fact]
    public async Task EWR_015_and_VAL_003_a_new_version_supersedes_the_old_which_keeps_its_figures_and_can_no_longer_be_named()
    {
        var h = await EwrHarness.StartAsync();
        var v1 = await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m, from: h.Today.AddDays(-3), priceDate: h.Today.AddDays(-3));
        var v2 = await h.PriceAsync(CommodityRoute.LoanOffset, 410_000m, from: h.Today, priceDate: h.Today);
        await using (var db = h.Ctx())
        {
            var old = await db.CommodityPriceVersions.AsNoTracking().SingleAsync(p => p.Id == v1.Id);
            Assert.Equal(CommodityPriceStatus.Superseded, old.Status);
            Assert.Equal(400_000m, old.PricePerTonne);
            Assert.Equal(h.Today.AddDays(-1), old.EffectiveTo);
            Assert.Equal(2, old.SupersededByVersion);
            Assert.Equal(2, v2.Version);
        }
        var r = await h.VerifiedAsync("V-015C");
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("V-015C", CommodityRoute.LoanOffset, 1m), priceVersionId: v1.Id)).IsSuccess);
        var now = (await h.ValueAsync(r.Id, h.Allocation("V-015C", CommodityRoute.LoanOffset, 1m))).Data!;
        Assert.Equal((v2.Id, 2, 410_000m), (now.PriceVersionId, now.PriceVersion, now.PricePerTonne));
        Assert.Equal("BOA pricing committee", now.PriceSource);
        Assert.Equal(h.Today, now.PriceDate);
    }

    [Fact]
    public async Task VAL_003_and_EWR_022_a_price_needs_a_second_FC_officer_and_only_one_proposal_waits_at_a_time()
    {
        var h = await EwrHarness.StartAsync();
        Assert.False((await h.ProposePriceAsync(CommodityRoute.LoanOffset, 400_000m, by: ApprovalHarness.IcMaker)).IsSuccess);
        var p = (await h.ProposePriceAsync(CommodityRoute.LoanOffset, 400_000m)).Data!;
        Assert.Equal(nameof(CommodityPriceStatus.PendingApproval), p.Status);
        Assert.False((await h.ProposePriceAsync(CommodityRoute.LoanOffset, 405_000m)).IsSuccess);
        var self = await h.DecidePriceAsync(p.Id, by: EwrHarness.FcMaker);
        Assert.False(self.IsSuccess);
        Assert.Contains("cannot approve it", self.Error);
        Assert.False((await h.DecidePriceAsync(p.Id, by: ApprovalHarness.Admin)).IsSuccess);
        var ok = await h.DecidePriceAsync(p.Id);
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal("Funmi FC Checker", ok.Data!.CheckerName);
    }

    [Fact]
    public async Task EWR_016_and_VAL_002_different_sale_and_offset_prices_give_each_route_its_own_value()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var r = await h.VerifiedAsync("V-016");
        Assert.Equal(30m * 400_000m, r.OffsetValueAtVerification);
        Assert.Equal(30m * 420_000m, r.SaleValueAtVerification);

        var offset = (await h.ValueAsync(r.Id, h.Allocation("V-016", CommodityRoute.LoanOffset, 20m))).Data!;
        var sale = (await h.ValueAsync(r.Id, h.Allocation("V-016", CommodityRoute.OrdinarySale, 10m))).Data!;
        Assert.Equal(8_000_000m, offset.GrossValue);
        Assert.Equal(4_200_000m, sale.GrossValue);
        Assert.Equal(12_200_000m, offset.GrossValue + sale.GrossValue);
        Assert.Equal(nameof(CommodityRoute.LoanOffset), offset.Route);
        Assert.Equal(h.M.FacilityId, offset.FacilityId);
        Assert.Null(sale.FacilityId);
    }

    [Fact]
    public async Task EWR_017_and_QCONS_and_DOD_07_20_MT_offset_and_10_MT_cash_are_both_valued_against_30_MT()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var r = await h.VerifiedAsync("V-017");
        await h.ApprovedValuationAsync(r.Id, h.Allocation("V-017", CommodityRoute.LoanOffset, 20m));
        await h.ApprovedValuationAsync(r.Id, h.Allocation("V-017", CommodityRoute.OrdinarySale, 10m));

        var q = (await h.HistoryAsync(r.Id)).Data!.Quantities;
        Assert.Equal((30m, 10m, 20m, 0m), (q.Accepted, q.OrdinarySale, q.LoanOffset, q.Unallocated));
        Assert.Equal(q.Accepted, q.OrdinarySale + q.LoanOffset + q.Unallocated);
        Assert.True(q.Reconciles);
        var e = (await h.EligibilityAsync("V-017")).Data!;
        Assert.Equal(0m, e.AvailableTonnes);
        Assert.False(e.Eligible);
    }

    [Fact]
    public async Task EWR_018_and_QCONS_valuations_above_the_accepted_quantity_are_refused()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var r = await h.VerifiedAsync("V-018");
        await h.ValueAsync(r.Id, h.Allocation("V-018", CommodityRoute.LoanOffset, 20m));
        var over = await h.ValueAsync(r.Id, h.Allocation("V-018", CommodityRoute.OrdinarySale, 10.001m));
        Assert.False(over.IsSuccess);
        Assert.Contains("Only 10 MT", over.Error);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.CommoditySettlementQuantityConflict);
        Assert.Equal(20m, (await h.ReceiptAsync(r.Id)).ValuedTonnes);
    }

    [Fact]
    public async Task EWR_019_two_valuations_claiming_the_same_last_tonnes_at_once_cannot_both_save()
    {
        var h = await EwrHarness.StartAsync();
        var r = await h.VerifiedAsync("V-019");
        await using var db1 = h.Ctx();
        await using var db2 = h.Ctx();
        var repo1 = h.Repo(db1);
        var repo2 = h.Repo(db2);
        var r1 = (await repo1.GetReceiptAsync(r.Id))!;
        var r2 = (await repo2.GetReceiptAsync(r.Id))!;
        // Both read 30 MT free; each claims 20 MT.
        Assert.True(r1.ClaimForValuation(20m, Guid.NewGuid(), CommodityRoute.LoanOffset, EwrHarness.FcMaker, "A", h.Clock.Now, 24).IsSuccess);
        Assert.True(r2.ClaimForValuation(20m, Guid.NewGuid(), CommodityRoute.OrdinarySale, ApprovalHarness.FcChecker2, "B", h.Clock.Now, 24).IsSuccess);
        Assert.True(await repo1.TrySaveAsync());
        Assert.False(await repo2.TrySaveAsync()); // the receipt's revision moved on: the loser writes nothing
        Assert.Equal(20m, (await h.ReceiptAsync(r.Id)).ValuedTonnes);
    }

    [Fact]
    public async Task EWR_019_the_same_allocation_valued_twice_answers_with_the_first_valuation_and_claims_nothing_more()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("V-019B");
        var a = h.Allocation("V-019B", CommodityRoute.LoanOffset, 10m);
        var first = (await h.ValueAsync(r.Id, a)).Data!;
        var again = (await h.ValueAsync(r.Id, a)).Data!;
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(10m, (await h.ReceiptAsync(r.Id)).ValuedTonnes);
    }

    [Fact]
    public async Task EWR_020_an_offset_on_a_loan_that_is_not_the_FACs_open_loan_is_refused()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("V-020");
        var unknown = await h.ValueAsync(r.Id, h.Allocation("V-020", CommodityRoute.LoanOffset, 5m, facilityId: Guid.NewGuid()));
        Assert.False(unknown.IsSuccess);
        var otherLoan = await h.ValueAsync(r.Id, h.Allocation("V-020", CommodityRoute.LoanOffset, 5m, facilityId: h.M.P.OtherFacilityId));
        Assert.False(otherLoan.IsSuccess);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.CommodityWrongFacility);
        Assert.Equal(0m, (await h.ReceiptAsync(r.Id)).ValuedTonnes);
    }

    [Fact]
    public async Task EWR_021_an_offset_valued_above_the_debt_is_cut_to_what_the_loan_owes_and_the_excess_held_by_the_reservation()
    {
        var h = await EwrHarness.StartAsync();
        var owed = h.M.Owed;
        // A price that makes 30 MT worth a million more than the loan owes.
        var price = decimal.Ceiling((owed + 1_000_000m) / 30m * 100m) / 100m;
        await h.PriceAsync(CommodityRoute.LoanOffset, price);
        var r = await h.VerifiedAsync("V-021");
        var a = h.Allocation("V-021", CommodityRoute.LoanOffset, 30m, portalId: "PORTAL-V-021");
        var v = await h.ApprovedValuationAsync(r.Id, a);
        Assert.True(v.NetValue > owed); // valuing more than the debt is not itself refused: a valuation never reduces a loan

        // As the grain allocation intake (LR-007) does: the e-WR evidence first, then the one per-loan reservation.
        ReservationOutcome o;
        await using (var db = h.Ctx())
        {
            Assert.Equal(CommodityOffsetEvidence.EvidenceOutcome.Confirmed,
                (await h.Evidence(db).CheckOffsetAsync(a, h.M.FacilityId, "RHSHF", v.NetValue)).Outcome);
            o = await h.M.Reservations(db).ReserveAsync(GrainOffset("PORTAL-V-021", v.NetValue, h));
        }
        Assert.Equal(ReservationDecision.Partial, o.Decision);
        Assert.Equal(owed, o.ReservedAmount);
        Assert.Equal(v.NetValue - owed, o.ExcessAmount);
        var x = Assert.Single(await h.M.CasesAsync());
        Assert.Equal(ExcessCaseStatus.Held, x.Status);
        // Nothing was posted and the loan still owes the same: only a confirmed posting reduces it.
        Assert.Equal(owed, h.M.Owed);
        Assert.Equal(0, await h.PostingCountAsync());
    }

    [Fact]
    public async Task EWR_022_the_maker_of_a_valuation_cannot_approve_it_whatever_roles_they_hold()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("V-022");
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("V-022", CommodityRoute.LoanOffset, 1m), by: ApprovalHarness.IcMaker)).IsSuccess);
        var v = (await h.ValueAsync(r.Id, h.Allocation("V-022", CommodityRoute.LoanOffset, 5m))).Data!;
        var self = await h.DecideValuationAsync(v.Id, by: EwrHarness.FcMaker);
        Assert.False(self.IsSuccess);
        Assert.Contains("cannot approve it", self.Error);
        Assert.False((await h.DecideValuationAsync(v.Id, by: ApprovalHarness.Admin)).IsSuccess);
        Assert.False((await h.DecideValuationAsync(v.Id, by: ApprovalHarness.IcChecker)).IsSuccess);
        var ok = await h.DecideValuationAsync(v.Id);
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal(nameof(CommodityValuationStatus.Approved), ok.Data!.Status);
        Assert.Matches("^[0-9a-f]{64}$", ok.Data.Fingerprint);
    }

    [Fact]
    public async Task EWR_023_an_allocation_for_another_FAC_never_values_this_FACs_grain()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var r = await h.VerifiedAsync("V-023");
        var cross = await h.ValueAsync(r.Id, h.Allocation("V-023", CommodityRoute.OrdinarySale, 5m, fac: "FAC-2"));
        Assert.False(cross.IsSuccess);
        Assert.Contains("never values another", cross.Error);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptWrongOwner);
        // Nor an allocation that names another receipt.
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("OTHER-RECEIPT", CommodityRoute.OrdinarySale, 5m))).IsSuccess);
        // Nor an allocation on no settlement route.
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("V-023", null, 5m))).IsSuccess);
    }

    [Fact]
    public async Task VAL_004_quantities_are_whole_kilograms_and_never_floating_point()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var r = await h.VerifiedAsync("V-004");
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("V-004", CommodityRoute.OrdinarySale, 10.0005m))).IsSuccess);
        var exact = (await h.ValueAsync(r.Id, h.Allocation("V-004", CommodityRoute.OrdinarySale, 10.001m))).Data!;
        Assert.Equal(10.001m, exact.Tonnes);
        Assert.Equal(4_200_420.00m, exact.GrossValue); // 10.001 × 420,000 in decimal, to the kobo
    }

    [Fact]
    public async Task VAL_005_VAL_006_VAL_007_VAL_008_gross_less_itemised_adjustments_and_deductions_gives_net()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("V-005");
        var v = (await h.ValueAsync(r.Id, h.Allocation("V-005", CommodityRoute.LoanOffset, 20m), [Adj(50_000m), Ded(25_000.10m), Ded(1_000m, "LEVY")])).Data!;
        Assert.Equal(8_000_000m, v.GrossValue);
        Assert.Equal(50_000m, v.AdjustmentsTotal);
        Assert.Equal(26_000.10m, v.DeductionsTotal);
        Assert.Equal(8_000_000m - 50_000m - 26_000.10m, v.NetValue);
        Assert.Equal(3, v.Items.Count);
        Assert.Contains(v.Items, i => i.Kind == "Deduction" && i.Code == "LEVY" && i.Amount == 1_000m);

        // Not money to the kobo, no description, or more than the gross: refused.
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("V-005", CommodityRoute.LoanOffset, 1m), [Ded(10.005m)])).IsSuccess);
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("V-005", CommodityRoute.LoanOffset, 1m),
            [new CommodityValuationItemInput(CommodityValuationItemKind.Deduction, "X", " ", 5m)])).IsSuccess);
        Assert.False((await h.ValueAsync(r.Id, h.Allocation("V-005", CommodityRoute.LoanOffset, 1m), [Ded(400_000.01m)])).IsSuccess);
    }

    [Fact]
    public async Task VAL_009_prices_are_in_naira_to_the_kobo()
    {
        var h = await EwrHarness.StartAsync();
        Assert.False((await h.ProposePriceAsync(CommodityRoute.LoanOffset, 400_000m, currency: "USD")).IsSuccess);
        Assert.False((await h.ProposePriceAsync(CommodityRoute.LoanOffset, 400_000.001m)).IsSuccess);
        Assert.Equal("NGN", (await h.ProposePriceAsync(CommodityRoute.LoanOffset, 400_000.01m)).Data!.Currency);
    }

    [Fact]
    public async Task VAL_010_approving_a_valuation_moves_no_money_and_leaves_the_loan_as_core_banking_holds_it()
    {
        var h = await EwrHarness.StartAsync();
        var owed = h.M.Owed;
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("V-010");
        await h.ApprovedValuationAsync(r.Id, h.Allocation("V-010", CommodityRoute.LoanOffset, 5m));
        Assert.Equal(owed, h.M.Owed);
        Assert.Equal(0, await h.PostingCountAsync());
        Assert.Empty(await h.M.ReservationsAsync());
    }

    [Fact]
    public async Task VAL_003_the_value_is_fixed_when_raised_and_a_later_price_does_not_move_it()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("V-003F");
        var v = await h.ApprovedValuationAsync(r.Id, h.Allocation("V-003F", CommodityRoute.LoanOffset, 10m));
        await h.PriceAsync(CommodityRoute.LoanOffset, 450_000m, from: h.Today, priceDate: h.Today);
        await using var db = h.Ctx();
        var kept = await db.CommodityValuations.AsNoTracking().Include(x => x.Items).SingleAsync(x => x.Id == v.Id);
        Assert.Equal(4_000_000m, kept.NetValue);
        Assert.Equal(v.Fingerprint, kept.ComputeFingerprint());
        // The receipt's verification-time value is kept as it was too.
        Assert.Equal(30m * 400_000m, (await h.ReceiptAsync(r.Id)).OffsetValueAtVerification);
    }

    [Fact]
    public async Task DOD_07_a_released_valuation_returns_its_tonnes_and_a_settled_one_never_does()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var r = await h.VerifiedAsync("V-REL");
        var a = await h.ApprovedValuationAsync(r.Id, h.Allocation("V-REL", CommodityRoute.OrdinarySale, 10m));
        Assert.True((await h.RequestReleaseAsync(a.Id)).IsSuccess);
        Assert.False((await h.DecideReleaseAsync(a.Id, by: EwrHarness.FcMaker)).IsSuccess);
        Assert.True((await h.DecideReleaseAsync(a.Id)).IsSuccess);
        Assert.Equal(0m, (await h.ReceiptAsync(r.Id)).ValuedTonnes);

        var b = await h.ApprovedValuationAsync(r.Id, h.Allocation("V-REL", CommodityRoute.OrdinarySale, 10m));
        await using (var db = h.Ctx())
            Assert.True((await h.Evidence(db).MarkSettledAsync(b.GrainAllocationId, "GMP-CASH-77")).IsSuccess);
        var refused = await h.RequestReleaseAsync(b.Id);
        Assert.False(refused.IsSuccess);
        Assert.Contains("never released", refused.Error);
    }

    [Fact]
    public async Task An_unwired_LR_007_register_values_nothing()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var r = await h.VerifiedAsync("V-UNWIRED");
        var a = h.Allocation("V-UNWIRED", CommodityRoute.OrdinarySale, 1m);
        h.Allocations.Wired = false;
        var v = await h.ValueAsync(r.Id, a);
        Assert.False(v.IsSuccess);
        Assert.Contains("not connected", v.Error);
    }

    // ── The evidence a grain offset rests on (LR-007 intake, LR-009 posting) ───────────────────────

    [Fact]
    public async Task VAL_009_and_EWR_021_an_offset_for_another_amount_than_its_approved_valuation_is_refused_as_a_discrepancy()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 40_000m);
        var r = await h.VerifiedAsync("V-DISC");
        var a = h.Allocation("V-DISC", CommodityRoute.LoanOffset, 10m, portalId: "PORTAL-DISC");
        var v = await h.ApprovedValuationAsync(r.Id, a);
        CommodityOffsetEvidence.EvidenceAnswer e;
        await using (var db = h.Ctx())
            e = await h.Evidence(db).CheckOffsetAsync(a, h.M.FacilityId, "RHSHF", v.NetValue + 1m);
        Assert.Equal(CommodityOffsetEvidence.EvidenceOutcome.Refused, e.Outcome);
        Assert.Empty(await h.M.ReservationsAsync());
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.CommodityValuationDiscrepancy);
    }

    [Fact]
    public async Task WR_009_an_offset_with_no_CRMS_valuation_is_refused_and_one_with_an_approved_valuation_carries_its_evidence()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 40_000m);
        var r = await h.VerifiedAsync("V-HOOK");
        var a = h.Allocation("V-HOOK", CommodityRoute.LoanOffset, 10m, portalId: "PORTAL-HOOK");
        CommodityOffsetEvidence.EvidenceAnswer none, ok;
        await using (var db = h.Ctx())
            none = await h.Evidence(db).CheckOffsetAsync(a, h.M.FacilityId, "RHSHF", 400_000m);
        Assert.Equal(CommodityOffsetEvidence.EvidenceOutcome.Refused, none.Outcome);
        Assert.Contains("no CRMS valuation", none.Message);

        var v = await h.ApprovedValuationAsync(r.Id, a);
        await using (var db = h.Ctx())
            ok = await h.Evidence(db).CheckOffsetAsync(a, h.M.FacilityId, "RHSHF", v.NetValue);
        Assert.Equal(CommodityOffsetEvidence.EvidenceOutcome.Confirmed, ok.Outcome);
        Assert.Equal("AFEX:V-HOOK", ok.Evidence!.ReceiptKey);
        Assert.Equal(v.Id, ok.Evidence.ValuationId);

        // Valuation off for the programme: the e-WR side asks nothing and the offset works as before.
        var h2 = await EwrHarness.StartAsync();
        h2.Switches.On.Remove(Domain.Aggregates.Servicing.FinancialSwitchNames.CommodityValuationEnabled);
        await using var db2 = h2.Ctx();
        Assert.Equal(CommodityOffsetEvidence.EvidenceOutcome.NotRequired,
            (await h2.Evidence(db2).CheckOffsetAsync(Guid.NewGuid(), h2.M.FacilityId, "RHSHF", 100_000m)).Outcome);
    }

    [Fact]
    public async Task WR_009_the_evidence_is_checked_again_before_posting_and_any_change_since_stops_it()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 40_000m);
        var r = await h.VerifiedAsync("V-RECHECK");
        var v = await h.ApprovedValuationAsync(r.Id, h.Allocation("V-RECHECK", CommodityRoute.LoanOffset, 10m));
        CommodityEvidence ev;
        await using (var db = h.Ctx())
        {
            var answer = await h.Evidence(db).CheckOffsetAsync(v.GrainAllocationId, h.M.FacilityId, "RHSHF", v.NetValue);
            Assert.Equal(CommodityOffsetEvidence.EvidenceOutcome.Confirmed, answer.Outcome);
            ev = answer.Evidence!;
        }
        await using (var db = h.Ctx())
            Assert.True((await h.Evidence(db).RecheckAsync(ev.VerificationId, ev.VerificationFingerprint, ev.ValuationId, ev.ValuationFingerprint)).IsSuccess);

        // The receipt is verified again with new evidence: the fingerprint changes, the posting is stopped.
        await h.RecordAsync(r.Id, EwrHarness.Facts(), evidence: EwrHarness.Evidence("another scan"));
        await h.DecideManualAsync(r.Id);
        await using (var db = h.Ctx())
        {
            var stopped = await h.Evidence(db).RecheckAsync(ev.VerificationId, ev.VerificationFingerprint, ev.ValuationId, ev.ValuationFingerprint);
            Assert.False(stopped.IsSuccess);
            Assert.Contains("verification has changed", stopped.Error);
        }

        // A stale verification stops it too.
        h.Clock.Now = h.Clock.Now.AddHours(25);
        await using (var db = h.Ctx())
            Assert.False((await h.Evidence(db).CheckOffsetAsync(v.GrainAllocationId, h.M.FacilityId, "RHSHF", v.NetValue)).Evidence is not null);
    }
}
