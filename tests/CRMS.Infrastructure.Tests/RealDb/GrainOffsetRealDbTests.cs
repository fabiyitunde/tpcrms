using CRMS.Application.Grain;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Tests.Grain;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// The GMP allocation guards against real MySQL (CRMS-LR-007 GMP-021, GMP-022, GMP-023, DOD-03, DOD-10, DOD-11): the unique
/// portal allocation id, the unique revision per allocation, the unique batch per receipt, the quantity check constraint
/// and the concurrency tokens behave as in production only on the real engine. Skipped unless CRMS_REALDB_TESTS=1 with
/// Docker running; the same guards are checked by hand on TEST (docs/loan-repayment/test-environment-checks.md, check GMP).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class GrainOffsetRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public GrainOffsetRealDbTests(MySqlRealDbFixture db) => _db = db;

    [SkippableFact]
    public async Task GMP_021_and_DOD_10_a_sale_and_an_offset_for_the_last_tonnes_sent_at_once_never_both_claim_them()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await GrainHarness.StartAsync(make: () => _db.CreateContext());
        await h.AnswerAsync(h.Message("GSA-RDB-0", "ORDINARY_SALE", quantityMt: 10m, batch: "GMP-RDB", ewr: "EWR-RDB"));

        await Task.WhenAll(
            h.SendAsync(h.Message("GSA-RDB-SALE", "ORDINARY_SALE", quantityMt: 20m, batch: "GMP-RDB", ewr: "EWR-RDB")),
            h.SendAsync(h.Message("GSA-RDB-OFF", quantityMt: 20m, batch: "GMP-RDB", ewr: "EWR-RDB")));

        await using var check = _db.CreateContext();
        var ledger = await check.GrainQuantityLedgers.SingleAsync(l => l.BatchReference == "GMP-RDB");
        Assert.True(ledger.CashMt + ledger.OffsetMt + ledger.HeldMt <= ledger.AcceptedMt);
        var claimed = await check.GrainAllocations.Where(a => a.BatchReference == "GMP-RDB" && a.Status != GrainAllocationStatus.Refused)
            .SumAsync(a => a.AppliedQuantityMt + a.HeldQuantityMt);
        Assert.Equal(ledger.ClaimedMt, claimed);
    }

    [SkippableFact]
    public async Task GMP_023_and_DOD_03_the_same_allocation_sent_by_two_hosts_at_once_is_one_allocation_one_message_one_reservation()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await GrainHarness.StartAsync(make: () => _db.CreateContext());
        var message = h.Message("GSA-RDB-TWICE", batch: "GMP-RDB2", ewr: "EWR-RDB2");

        await Task.WhenAll(h.SendAsync(message), h.SendAsync(message));

        await using var check = _db.CreateContext();
        var a = await check.GrainAllocations.SingleAsync(x => x.PortalAllocationId == "GSA-RDB-TWICE");
        Assert.Equal(1, await check.GrainAllocationMessages.CountAsync(m => m.GrainAllocationId == a.Id));
        Assert.Equal(1, await check.RepaymentReservations.CountAsync(r => r.SourceKey == "GSA-RDB-TWICE"));
        Assert.Equal(10m, (await check.GrainQuantityLedgers.SingleAsync(l => l.BatchReference == "GMP-RDB2")).OffsetMt);
    }

    [SkippableFact]
    public async Task GMP_022_and_DOD_11_a_reservation_saved_before_a_restart_is_applied_once_by_the_next_worker()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await GrainHarness.StartAsync(make: () => _db.CreateContext());
        var down = new Posting.ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { ReadsDown = true };
        await h.AnswerAsync(h.Message("GSA-RDB-RESTART", batch: "GMP-RDB3", ewr: "EWR-RDB3"), down);
        await using (var db = h.Ctx())
        {
            var o = await h.M.Reservations(db).ReserveAsync(new Application.Servicing.Mixed.ReservationRequest(ReservationChannel.Grain,
                "GSA-RDB-RESTART", h.FacilityId, null, GrainHarness.Fac, 1_000_000m, "NGN", "GMP-RDB3", "verified",
                EnablingSwitch: Domain.Aggregates.Servicing.FinancialSwitchNames.GrainRepaymentPostingEnabled));
            Assert.True(o.Accepted, o.Message);
        }

        await Task.WhenAll(h.WorkAsync(), h.WorkAsync());

        await using var check = _db.CreateContext();
        var a = await check.GrainAllocations.SingleAsync(x => x.PortalAllocationId == "GSA-RDB-RESTART");
        Assert.Equal(GrainAllocationStatus.Reserved, a.Status);
        Assert.Equal(1, await check.RepaymentReservations.CountAsync(r => r.SourceKey == "GSA-RDB-RESTART"));
        Assert.Equal(10m, (await check.GrainQuantityLedgers.SingleAsync(l => l.BatchReference == "GMP-RDB3")).OffsetMt);
    }

    [SkippableFact]
    public async Task DOD_11_the_quantity_check_constraint_refuses_more_claimed_than_accepted_even_from_a_writer_that_skipped_the_code()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await GrainHarness.StartAsync(make: () => _db.CreateContext());
        await h.AnswerAsync(h.Message("GSA-RDB-CK", "ORDINARY_SALE", quantityMt: 30m, batch: "GMP-RDB4", ewr: "EWR-RDB4"));

        await using var db = _db.CreateContext();
        var raw = "UPDATE `GrainQuantityLedgers` SET `OffsetMt` = 1 WHERE `BatchReference` = 'GMP-RDB4'";
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync(raw));
    }

    // ── CRMS-LR-009 (CRMSQA#13): grain repayment posting on the real engine ─────────────────────

    private static async Task<GrainAllocation> ApprovedAsync(GrainHarness h, string id, string batch)
    {
        Assert.Equal("RESERVED", (await h.AnswerAsync(h.Message(id, quantityMt: 5m, batch: batch, ewr: "EWR-" + batch))).Status);
        var a = await h.AllocationAsync(id);
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        await h.Approvals.ApproveAllAsync((await h.AllocationAsync(id)).ApprovalRequestId!.Value);
        return await h.AllocationAsync(id);
    }

    [SkippableFact]
    public async Task GR_013_and_GR_IDEM_and_DOD_11_and_DOD_12_two_workers_posting_one_approved_offset_at_once_give_one_posting_and_one_audit()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await GrainHarness.StartAsync(make: () => _db.CreateContext());
        await ApprovedAsync(h, "GR-RDB-13", "GMP-RDB13");

        await Task.WhenAll(h.WorkAsync(), h.WorkAsync());
        await h.TurnAsync();
        await h.TurnAsync();

        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.FinancialPostingInstructions.CountAsync(i => i.SourceTransactionId == "GR-RDB-13"));
        var a = await check.GrainAllocations.Include(x => x.AuditTrail).AsSplitQuery().SingleAsync(x => x.PortalAllocationId == "GR-RDB-13");
        Assert.Single(a.AuditTrail, x => x.Action == "PostingRaised");
        Assert.Single(h.CbsRepayments(), t => t.ExternalId == a.PostingExternalId);
    }

    [SkippableFact]
    public async Task GR_012_and_DOD_12_the_same_offset_sent_for_approval_by_two_people_at_once_is_one_approval()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await GrainHarness.StartAsync(make: () => _db.CreateContext());
        Assert.Equal("RESERVED", (await h.AnswerAsync(h.Message("GR-RDB-12", quantityMt: 5m, batch: "GMP-RDB12", ewr: "EWR-RDB12"))).Status);
        var a = await h.AllocationAsync("GR-RDB-12");

        await Task.WhenAll(h.SendForApprovalAsync(a.Id), h.SendForApprovalAsync(a.Id, Approvals.ApprovalHarness.FcMaker));

        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.ApprovalRequests.CountAsync(r => r.SourceTransactionId == "GR-RDB-12"));
    }

    [SkippableFact]
    public async Task GR_019_and_DOD_12_an_instruction_raised_before_a_restart_is_picked_up_never_raised_again()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await GrainHarness.StartAsync(make: () => _db.CreateContext());
        var a = await ApprovedAsync(h, "GR-RDB-19", "GMP-RDB19");
        await using (var db = _db.CreateContext())
        {
            var f = (await new Persistence.Repositories.Servicing.CreditFacilityRepository(db).GetByIdAsync(h.FacilityId))!;
            var r = (await h.Approvals.Repo(db).GetRequestAsync(a.ApprovalRequestId!.Value))!;
            Assert.True((await h.M.Orchestrator(db).SubmitAsync(GrainOffsetService.DraftFor(a, f, r, h.Clock.Now), Guid.Empty, GrainOffsetService.Actor)).IsSuccess);
        }

        await h.TurnAsync();
        await h.TurnAsync();

        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.FinancialPostingInstructions.CountAsync(i => i.IdempotencyKey == a.PostingExternalId));
        Assert.Single(h.CbsRepayments(), t => t.ExternalId == a.PostingExternalId);
    }
}
