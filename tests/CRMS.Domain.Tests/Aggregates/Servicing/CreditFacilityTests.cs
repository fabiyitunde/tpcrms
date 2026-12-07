using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Servicing;

/// <summary>
/// The facility's response to each booking outcome (CRMS-LR-003 FR-002, FR-011): one record, never
/// moved back once live, never handed a second loan, and the booked news raised exactly once.
/// </summary>
public class CreditFacilityTests
{
    private static readonly Guid Officer = Guid.NewGuid();

    private static CreditFacilityOrigin Origin(decimal amount = 51_500_000m, string account = "0123456789") => new(
        FacilityTrack.Rhshf, Guid.NewGuid(), 1, "RHSHF-2026-0001-C1", "RHSHF-2026-0001", "Alliedsoft Limited",
        Guid.NewGuid().ToString(), FacilityBorrowerType.Fac, "RH-SHF-DRY-2026", "2026-DRY", Guid.NewGuid(), 1,
        Guid.NewGuid(), 77, "RHSHF-DRY", "NGN", amount, amount, account);

    private static CreditFacility NewFacility() => CreditFacility.Create(Origin()).Value;

    private static FacilityBookingAttemptDetails Disbursed(long loanId = 9001) => new(
        FacilityBookingOutcome.Disbursed, Officer, null, CbsLoanId: loanId, CbsLoanAccountNumber: "LN-009001",
        CbsClientId: 555, CoreBankingApproved: true, Principal: 51_500_000m);

    [Fact]
    public void Create_StartsRequested_MasksTheAccount_KeepsMeasuresApart()
    {
        var facility = NewFacility();

        Assert.Equal(CreditFacilityStatus.BookingRequested, facility.Status);
        Assert.Equal("******6789", facility.RepaymentAccountNumberMasked);
        Assert.Equal("0123456789", facility.RepaymentAccountRef);
        Assert.Equal(51_500_000m, facility.ApprovedAmount);
        Assert.Equal(51_500_000m, facility.FacilityLimit);
        Assert.Null(facility.BookedPrincipal);
        Assert.Null(facility.DrawnPrincipal);
        Assert.Equal(1, facility.Version);
    }

    [Theory]
    [InlineData("", 1, 100)]
    [InlineData("REF-C1", 0, 100)]
    [InlineData("REF-C1", 1, 0)]
    public void Create_RefusesIncompleteOrigin(string reference, int cycle, decimal amount)
    {
        var origin = Origin(amount) with { FacilityReference = reference, Cycle = cycle };

        Assert.True(CreditFacility.Create(origin).IsFailure);
    }

    [Fact]
    public void Disbursed_MakesItActive_RecordsLoanAndDates_RaisesBookedOnce()
    {
        var facility = NewFacility();

        var becameLive = facility.RecordAttempt(Disbursed());

        Assert.True(becameLive);
        Assert.Equal(CreditFacilityStatus.Active, facility.Status);
        Assert.Equal(9001, facility.CbsLoanId);
        Assert.Equal("LN-009001", facility.CbsLoanAccountNumber);
        Assert.Equal(555, facility.CbsClientId);
        Assert.Equal(51_500_000m, facility.BookedPrincipal);
        Assert.Equal(51_500_000m, facility.DrawnPrincipal);
        Assert.NotNull(facility.BookingDate);
        Assert.NotNull(facility.DisbursementDate);
        Assert.Single(facility.DomainEvents.OfType<CreditFacilityBookedEvent>());
    }

    [Fact]
    public void RepeatedDisbursedAttempt_AddsHistoryOnly_NoSecondBookedEvent()
    {
        var facility = NewFacility();
        facility.RecordAttempt(Disbursed());
        var version = facility.Version;

        var becameLive = facility.RecordAttempt(Disbursed() with { Resumed = true });

        Assert.False(becameLive);
        Assert.Equal(CreditFacilityStatus.Active, facility.Status);
        Assert.Equal(2, facility.Attempts.Count);
        Assert.Equal([1, 2], facility.Attempts.Select(a => a.AttemptNumber));
        Assert.True(facility.Attempts[1].Resumed);
        Assert.Single(facility.DomainEvents.OfType<CreditFacilityBookedEvent>());
        Assert.True(facility.Version > version);
    }

    [Fact]
    public void Unconfirmed_GoesToPendingReconciliation_ThenResumesToActive()
    {
        var facility = NewFacility();

        facility.RecordAttempt(new FacilityBookingAttemptDetails(
            FacilityBookingOutcome.OutcomeUnconfirmed, Officer, null, CbsLoanId: 9001));
        Assert.Equal(CreditFacilityStatus.PendingReconciliation, facility.Status);
        Assert.Null(facility.DrawnPrincipal);

        facility.RecordAttempt(Disbursed() with { Resumed = true });
        Assert.Equal(CreditFacilityStatus.Active, facility.Status);
        Assert.Equal(9001, facility.CbsLoanId);
    }

    [Theory]
    [InlineData(true, CreditFacilityStatus.Booked)]
    [InlineData(false, CreditFacilityStatus.BookingPending)]
    public void CreatedNotDisbursed_IsBookedOnlyOnceCoreBankingApproved(bool approved, CreditFacilityStatus expected)
    {
        var facility = NewFacility();

        facility.RecordAttempt(new FacilityBookingAttemptDetails(
            FacilityBookingOutcome.CreatedNotDisbursed, Officer, null, CbsLoanId: 9001, CoreBankingApproved: approved));

        Assert.Equal(expected, facility.Status);
        Assert.NotNull(facility.BookedPrincipal);
        Assert.Null(facility.DrawnPrincipal);
        Assert.Null(facility.DisbursementDate);
    }

    [Fact]
    public void Failure_WithNoLoan_IsBookingFailed_ButAfterALoanExistsLeavesStatusAlone()
    {
        var fresh = NewFacility();
        fresh.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Failed, Officer, null, ErrorText: "Refused"));
        Assert.Equal(CreditFacilityStatus.BookingFailed, fresh.Status);

        var held = NewFacility();
        held.RecordAttempt(new FacilityBookingAttemptDetails(
            FacilityBookingOutcome.CreatedNotDisbursed, Officer, null, CbsLoanId: 9001, CoreBankingApproved: true));
        held.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Failed, Officer, null, ErrorText: "Timeout"));
        Assert.Equal(CreditFacilityStatus.Booked, held.Status);
        Assert.Equal("Timeout", held.Attempts[^1].ErrorText);
    }

    [Fact]
    public void ADifferentLoanId_IsNotTaken_AndSendsToReconciliation()
    {
        var facility = NewFacility();
        facility.RecordAttempt(new FacilityBookingAttemptDetails(
            FacilityBookingOutcome.CreatedNotDisbursed, Officer, null, CbsLoanId: 9001, CoreBankingApproved: true));

        var becameLive = facility.RecordAttempt(Disbursed(loanId: 9002));

        Assert.False(becameLive);
        Assert.Equal(9001, facility.CbsLoanId);
        Assert.Equal(CreditFacilityStatus.PendingReconciliation, facility.Status);
        Assert.Contains("9002", facility.Attempts[^1].ErrorText);
        Assert.Empty(facility.DomainEvents);
    }

    [Fact]
    public void ALiveFacility_IsNotMovedBack()
    {
        var facility = NewFacility();
        facility.RecordAttempt(Disbursed());

        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.OutcomeUnconfirmed, Officer, null, CbsLoanId: 9001));
        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Failed, Officer, null, ErrorText: "x"));

        Assert.Equal(CreditFacilityStatus.Active, facility.Status);
    }

    [Fact]
    public void BackFilled_IsActiveWithTheRecordedDate_AndRaisesNothing()
    {
        var facility = NewFacility();
        var disbursedAt = new DateTime(2026, 11, 20, 23, 30, 0, DateTimeKind.Utc);

        facility.RecordAttempt(new FacilityBookingAttemptDetails(
            FacilityBookingOutcome.BackFilled, null, "Startup back-fill", CbsLoanId: 9001, Principal: 51_500_000m,
            AttemptedAt: disbursedAt, DisbursedOn: CreditFacility.BankDate(disbursedAt)));

        Assert.Equal(CreditFacilityStatus.Active, facility.Status);
        // 23:30 UTC is already the next day in Lagos.
        Assert.Equal(new DateOnly(2026, 11, 21), facility.DisbursementDate);
        Assert.Equal(facility.DisbursementDate, facility.BookingDate);
        Assert.Empty(facility.DomainEvents);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("1234", "1234")]
    [InlineData("0123456789", "******6789")]
    public void Mask_ShowsOnlyTheLastFour(string? account, string? expected) =>
        Assert.Equal(expected, CreditFacility.Mask(account));

    [Theory]
    [InlineData("NGN", "NGN", true)]
    [InlineData(" ngn ", "NGN", true)]
    [InlineData("usd", "USD", true)]
    [InlineData("NGN - Naira", "NGN", true)]
    [InlineData("Naira", "NGN", false)]
    [InlineData("N", "NGN", false)]
    [InlineData("", "NGN", false)]
    [InlineData(null, "NGN", false)]
    public void Currency_IsAThreeLetterCode_OrNaira(string? given, string code, bool valid) =>
        Assert.Equal((code, valid), CreditFacility.NormaliseCurrency(given));
}
