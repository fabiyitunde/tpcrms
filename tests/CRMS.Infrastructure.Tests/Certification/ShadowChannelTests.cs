using CRMS.Application.Grain;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Grain;
using CRMS.Infrastructure.Tests.Mixed;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Certification;

/// <summary>
/// CRMS-LR-020 §11 phase 1 for the channels whose own switch gates their whole flow: with GrainRepaymentPostingEnabled or
/// MixedRepaymentEnabled in shadow, an approved grain offset or mixed component still reaches the posting orchestrator, which
/// records what it would post (a ShadowPostingRecord) and sends nothing. As with cash in shadow, the item waits approved: no
/// instruction, no core banking call, no claim on the approval, no reservation or tonnes consumed and no portal event.
/// </summary>
public class ShadowChannelTests
{
    [Fact]
    public async Task PHASES_in_shadow_an_approved_grain_offset_is_recorded_by_the_orchestrator_and_nothing_moves()
    {
        var h = await GrainHarness.StartAsync();
        h.M.Activation = db => SwitchRows.Scope(db, h.Clock);
        await SwitchRows.ShadowAsync(h.Ctx, FinancialTransactionTypes.SwitchesFor(FinancialTransactionType.GrainOffset, null),
            FinancialSwitchNames.GrainRepaymentPostingEnabled);
        h.Switches.On.Remove(FinancialSwitchNames.GrainRepaymentPostingEnabled);
        h.Switches.Shadow.Add(FinancialSwitchNames.GrainRepaymentPostingEnabled);
        var owed = h.Owed;
        var eventsBefore = (await h.PortalEventsAsync()).Count;

        var answer = await h.AnswerAsync(h.Message("GR-SHADOW", quantityMt: 5m));
        Assert.Equal("RESERVED", answer.Status);
        var a = await h.AllocationAsync("GR-SHADOW");
        var sent = await h.SendForApprovalAsync(a.Id);
        Assert.True(sent.Ok, sent.Message);
        a = await h.AllocationAsync("GR-SHADOW");
        await h.Approvals.ApproveAllAsync(a.ApprovalRequestId!.Value);
        var tonnesBefore = (await h.LedgerAsync("GMP-B1"))!.OffsetMt;
        await h.TurnAsync();
        await h.TurnAsync();

        // Recorded once as what the CRMS would post.
        await using var db = h.Ctx();
        var record = Assert.Single(await db.ShadowPostingRecords.AsNoTracking().ToListAsync());
        Assert.Equal(("FT-003", "GR-SHADOW", 500_000m), (record.TypeCode, record.SourceTransactionId, record.Amount));
        Assert.Contains(FinancialSwitchNames.GrainRepaymentPostingEnabled, record.ShadowSwitches);
        // Nothing real happened.
        a = await h.AllocationAsync("GR-SHADOW");
        Assert.False(a.HasPosting);
        Assert.DoesNotContain(a.Status, new[] { GrainAllocationStatus.Posted, GrainAllocationStatus.Reconciled });
        Assert.Equal(0, await db.FinancialPostingInstructions.CountAsync(i => i.SourceTransactionId == "GR-SHADOW"));
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(owed, h.Owed);
        Assert.Null((await db.ApprovalRequests.AsNoTracking().SingleAsync(r => r.Id == a.ApprovalRequestId)).ExecutionClaimKey);
        var reservation = Assert.Single(await h.ReservationsAsync());
        Assert.Equal((RepaymentReservationStatus.Active, (Guid?)null), (reservation.Status, reservation.PostingInstructionId));
        Assert.Equal(tonnesBefore, (await h.LedgerAsync("GMP-B1"))!.OffsetMt);
        Assert.Equal(eventsBefore, (await h.PortalEventsAsync()).Count);
    }

    [Fact]
    public async Task PHASES_in_shadow_a_mixed_repayment_component_is_recorded_by_the_orchestrator_and_nothing_moves()
    {
        var h = await MixedHarness.StartAsync();
        h.Activation = db => SwitchRows.Scope(db, h.Clock);
        await SwitchRows.ShadowAsync(h.Ctx, FinancialTransactionTypes.SwitchesFor(FinancialTransactionType.MixedRepayment, PostingComponent.Cash),
            FinancialSwitchNames.MixedRepaymentEnabled);
        h.Switches.On.Remove(FinancialSwitchNames.MixedRepaymentEnabled);
        h.Switches.Shadow.Add(FinancialSwitchNames.MixedRepaymentEnabled);
        var owed = h.Owed;
        var eventsBefore = (await h.PortalEventsAsync()).Count;

        var reserved = await h.ReserveAsync(ReservationChannel.Cash, "MX-SHADOW", 100_000m);
        Assert.Equal(ReservationDecision.Reserved, reserved.Decision);
        var posted = await h.PostAsync(reserved.Reservation!);
        Assert.False(posted.IsSuccess);
        Assert.Contains("Shadow mode", posted.Error);
        var again = await h.PostAsync(reserved.Reservation!);
        Assert.False(again.IsSuccess);

        await using var db = h.Ctx();
        var record = Assert.Single(await db.ShadowPostingRecords.AsNoTracking().ToListAsync());
        Assert.Equal(("FT-004", "MX-SHADOW", 100_000m), (record.TypeCode, record.SourceTransactionId, record.Amount));
        Assert.Contains(FinancialSwitchNames.MixedRepaymentEnabled, record.ShadowSwitches);
        Assert.Equal(0, await db.FinancialPostingInstructions.CountAsync(i => i.SourceTransactionId == "MX-SHADOW"));
        Assert.Empty(h.P.CbsRepayments());
        Assert.Equal(owed, h.Owed);
        var r = Assert.Single(await h.ReservationsAsync());
        Assert.Equal((RepaymentReservationStatus.Active, (Guid?)null), (r.Status, r.PostingInstructionId));
        Assert.Equal(eventsBefore, (await h.PortalEventsAsync()).Count);
    }
}
