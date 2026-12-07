using System.Net;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 FR-007, BK-10, BK-11, BK-12, BI-06, AC-08, AC-09 (BD-09): a booking whose answer core banking never
/// gave is pending reconciliation, never a failure and never a reason to book again. It is settled by reading the
/// loan back by its reference, or by continuing the same approved instruction. Against the core banking simulator.
/// </summary>
public class BookingPendingReconciliationSimTests
{
    /// <summary>Approves a booking, then books while core banking commits the disbursement, loses the answer and
    /// cannot be read back: the outcome is unknown.</summary>
    private static async Task<(BookingHarness H, Guid RequestId)> PendingAsync(string name)
    {
        var h = new BookingHarness(name);
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker, FinancialSwitchNames.FacilityBookingReconciliation);
        var approved = await h.ApprovedRequestAsync();
        h.Sim.TimeoutAfterCommit("disburse");
        for (var i = 0; i < 10; i++)
            h.Sim.RejectNext("read", HttpStatusCode.ServiceUnavailable, "Core banking is unavailable.");

        var booked = await h.BookAsync();

        Assert.False(booked.IsSuccess);
        h.Sim.ClearFaults();
        return (h, approved.Id);
    }

    [Fact]
    public async Task BK_10_FR_007_A_core_banking_timeout_leaves_the_booking_pending_reconciliation_with_no_blind_retry()
    {
        var (h, requestId) = await PendingAsync(nameof(BK_10_FR_007_A_core_banking_timeout_leaves_the_booking_pending_reconciliation_with_no_blind_retry));

        var facility = (await h.FacilityAsync())!;
        var request = (await h.RequestAsync(requestId))!;
        Assert.Equal(CreditFacilityStatus.PendingReconciliation, facility.Status);
        Assert.Equal(FacilityBookingRequestStatus.PendingReconciliation, request.Status);
        Assert.True(request.MayBook);
        Assert.Equal(1, h.LoanCreates);
        // The money moved in core banking, but the CRMS does not claim it until it reads it back.
        Assert.Null(facility.DrawnPrincipal);
        Assert.DoesNotContain((await h.ProfileAsync()).Disbursements, d => d.Status == RhshfDisbursementStatus.Booked);
    }

    [Fact]
    public async Task BK_11_AC_08_A_late_confirmation_resolves_the_existing_booking_by_reading_it_back()
    {
        var (h, requestId) = await PendingAsync(nameof(BK_11_AC_08_A_late_confirmation_resolves_the_existing_booking_by_reading_it_back));
        var facility = (await h.FacilityAsync())!;
        var postsBefore = h.Sim.Calls.Count(c => c.Method == "POST");

        var resolved = await h.ResolveAsync(facility.Id);

        Assert.True(resolved.IsSuccess, resolved.Error);
        Assert.Equal("Disbursed", resolved.Data!.Outcome);
        Assert.Equal(postsBefore, h.Sim.Calls.Count(c => c.Method == "POST"));
        var after = (await h.FacilityAsync())!;
        Assert.Equal(CreditFacilityStatus.Active, after.Status);
        Assert.Equal(Servicing.FacilityTestCases.RhshfAmount, after.DrawnPrincipal);
        Assert.Equal(FacilityBookingRequestStatus.Booked, (await h.RequestAsync(requestId))!.Status);
        Assert.Equal(1, h.LoanCreates);
    }

    [Fact]
    public async Task BI_06_AC_09_A_retry_continues_the_same_approved_instruction_and_never_books_a_second_loan()
    {
        var (h, requestId) = await PendingAsync(nameof(BI_06_AC_09_A_retry_continues_the_same_approved_instruction_and_never_books_a_second_loan));

        var retried = await h.BookAsync();

        Assert.True(retried.IsSuccess, retried.Error);
        Assert.Equal(1, h.LoanCreates);
        Assert.Single(h.Sim.LoansOfClient(h.Client.Id));
        var request = (await h.RequestAsync(requestId))!;
        Assert.Equal(FacilityBookingRequestStatus.Booked, request.Status);
        // No second approval was asked for: the same instruction, the same claim.
        var approval = (await h.ApprovalAsync(request.ApprovalRequestId!.Value))!;
        Assert.Equal(request.InstructionReference, approval.ExecutionClaimKey);
        Assert.Equal(CreditFacilityStatus.Active, (await h.FacilityAsync())!.Status);
    }

    [Fact]
    public async Task MC_024_A_retry_of_the_same_instruction_is_held_while_the_loan_has_an_open_reconciliation_difference()
    {
        var (h, _) = await PendingAsync(nameof(MC_024_A_retry_of_the_same_instruction_is_held_while_the_loan_has_an_open_reconciliation_difference));
        await using (var db = h.Ctx())
        {
            var f = await db.CreditFacilities.SingleAsync();
            db.ServicingReconciliationExceptions.Add(ServicingReconciliationException.Open(f.Id, f.FacilityReference,
                ServicingExceptionType.DrawnPrincipalMismatch, ServicingExceptionSeverity.High, "0", "1000", "Core banking shows money the CRMS does not.",
                null, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        var postsBefore = h.Sim.Calls.Count(c => c.Method == "POST");

        var retried = await h.BookAsync();

        Assert.False(retried.IsSuccess);
        Assert.Contains("held", retried.Error);
        Assert.Equal(postsBefore, h.Sim.Calls.Count(c => c.Method == "POST"));
    }

    [Fact]
    public async Task BK_12_BK_22_A_repeated_confirmation_changes_nothing()
    {
        var (h, requestId) = await PendingAsync(nameof(BK_12_BK_22_A_repeated_confirmation_changes_nothing));
        var facility = (await h.FacilityAsync())!;
        await h.ResolveAsync(facility.Id);
        var once = (await h.FacilityAsync())!;
        var events = (await h.RequestAsync(requestId))!.Events.Count;

        // Confirmed again by reading back: nothing moves at all.
        var again = await h.ResolveAsync(facility.Id);
        var twice = (await h.FacilityAsync())!;
        Assert.Equal("AlreadyBooked", again.Data!.Outcome);
        Assert.Equal(once.Version, twice.Version);
        Assert.Equal(once.Attempts.Count, twice.Attempts.Count);

        // Pressing Book on the case twice more records the same loan there once; principal never moves.
        Assert.True((await h.BookAsync()).IsSuccess);
        Assert.True((await h.BookAsync()).IsSuccess);
        var after = (await h.FacilityAsync())!;
        Assert.Equal(once.DrawnPrincipal, after.DrawnPrincipal);
        Assert.Equal(once.BookedPrincipal, after.BookedPrincipal);
        Assert.Equal(once.CbsLoanId, after.CbsLoanId);
        Assert.Single((await h.ProfileAsync()).Disbursements, d => d.Status == RhshfDisbursementStatus.Booked);
        Assert.Equal(events, (await h.RequestAsync(requestId))!.Events.Count);
        Assert.Equal(1, h.LoanCreates);
    }

    [Fact]
    public async Task FR_007_When_core_banking_cannot_be_asked_nothing_is_changed()
    {
        var (h, requestId) = await PendingAsync(nameof(FR_007_When_core_banking_cannot_be_asked_nothing_is_changed));
        var facility = (await h.FacilityAsync())!;
        h.Sim.RejectNext("lookup", HttpStatusCode.ServiceUnavailable, "Core banking is unavailable.");

        var resolved = await h.ResolveAsync(facility.Id);

        Assert.False(resolved.IsSuccess);
        Assert.Contains("Do not book again", resolved.Error);
        Assert.Equal(CreditFacilityStatus.PendingReconciliation, (await h.FacilityAsync())!.Status);
        Assert.Equal(FacilityBookingRequestStatus.PendingReconciliation, (await h.RequestAsync(requestId))!.Status);
    }

    [Fact]
    public async Task FR_007_No_loan_under_the_reference_is_safe_to_send_again_under_the_same_instruction()
    {
        var h = new BookingHarness(nameof(FR_007_No_loan_under_the_reference_is_safe_to_send_again_under_the_same_instruction));
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker, FinancialSwitchNames.FacilityBookingReconciliation);
        var approved = await h.ApprovedRequestAsync();
        // The answer was lost before core banking created anything: recorded as unconfirmed, no loan behind it.
        await using (var db = h.Ctx())
        {
            var f = (await new Persistence.Repositories.Servicing.CreditFacilityRepository(db).GetByIdAsync(approved.FacilityId))!;
            f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.OutcomeUnconfirmed, BookingHarness.Officer, null));
            await db.SaveChangesAsync();
        }

        var resolved = await h.ResolveAsync(approved.FacilityId);
        var booked = await h.BookAsync();

        Assert.Equal("NoLoan", resolved.Data!.Outcome);
        Assert.Contains("same instruction", resolved.Data.NextAction);
        Assert.True(booked.IsSuccess, booked.Error);
        Assert.Equal(1, h.LoanCreates);
        Assert.Equal(CreditFacilityStatus.Active, (await h.FacilityAsync())!.Status);
    }

    [Fact]
    public async Task BD_09_An_unclear_booking_can_be_owned_by_a_named_officer_and_is_still_never_booked_again()
    {
        var (h, requestId) = await PendingAsync(nameof(BD_09_An_unclear_booking_can_be_owned_by_a_named_officer_and_is_still_never_booked_again));

        await using var db = h.Ctx();
        var investigate = await new Application.Servicing.Booking.InvestigateFacilityBookingHandler(
                new Persistence.Repositories.Servicing.FacilityBookingRequestRepository(db), h.Switches)
            .Handle(new Application.Servicing.Booking.InvestigateFacilityBookingCommand(requestId, BookingHarness.FcMaker, "Femi FC Maker",
                "Core banking support ticket 4411.", BookingHarness.Officer, "Dayo Disbursement"));

        Assert.True(investigate.IsSuccess, investigate.Error);
        Assert.Equal(FacilityBookingRequestStatus.UnderInvestigation, investigate.Data!.Status);
        Assert.Equal("Femi FC Maker", investigate.Data.InvestigationOwnerName);
        var facility = (await h.FacilityAsync())!;
        var resolved = await h.ResolveAsync(facility.Id);
        Assert.Equal("Disbursed", resolved.Data!.Outcome);
        Assert.Equal(FacilityBookingRequestStatus.Booked, (await h.RequestAsync(requestId))!.Status);
        Assert.Equal(1, h.LoanCreates);
    }
}
