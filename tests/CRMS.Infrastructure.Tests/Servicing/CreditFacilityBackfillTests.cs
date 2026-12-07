using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// The startup back-fill (CRMS-LR-003): a facility for every loan already disbursed on each track,
/// from the CRMS's own records, added only where missing, and never written over.
/// </summary>
public class CreditFacilityBackfillTests
{
    private static async Task<CRMSDbContext> SeededAsync(string name)
    {
        var db = FacilityTestCases.NewDb(name);
        var rhshf = FacilityTestCases.RhshfDisbursed(9001, "LN-009001");
        db.RhshfCreditProfiles.Add(rhshf);
        db.RhshfOffers.Add(FacilityTestCases.AcceptedOffer(rhshf));
        db.NampApplications.Add(FacilityTestCases.NampDisbursed("NAMP-2026-0001", 9002, "LN-009002"));
        db.LoanApplications.Add(FacilityTestCases.CorporateDisbursed(9003, "LN-009003"));
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task CreatesOneFacilityPerDisbursedLoan_OnEveryTrack_WithoutCoreBanking()
    {
        var db = await SeededAsync(nameof(CreatesOneFacilityPerDisbursedLoan_OnEveryTrack_WithoutCoreBanking));
        var profile = await db.RhshfCreditProfiles.SingleAsync();

        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);

        var facilities = await db.CreditFacilities.Include(f => f.Attempts).ToListAsync();
        Assert.Equal(3, facilities.Count);
        Assert.All(facilities, f =>
        {
            Assert.Equal(CreditFacilityStatus.Active, f.Status);
            Assert.NotNull(f.DisbursementDate);
            Assert.Equal(FacilityBookingOutcome.BackFilled, Assert.Single(f.Attempts).Outcome);
            // History, not news: nothing is queued for the portal.
            Assert.Empty(f.DomainEvents);
        });

        var rh = facilities.Single(f => f.Track == FacilityTrack.Rhshf);
        Assert.Equal(FacilityOrigins.RhshfReference(profile.Reference, profile.CurrentCycleNumber), rh.FacilityReference);
        Assert.Equal(9001, rh.CbsLoanId);
        Assert.Equal("LN-009001", rh.CbsLoanAccountNumber);
        Assert.Equal(FacilityTestCases.RhshfAmount, rh.DrawnPrincipal);
        Assert.Equal("RH-SHF-DRY-2026", rh.Programme);
        Assert.Equal("2026-DRY", rh.Season);
        Assert.NotNull(rh.OfferId);
        Assert.Equal("******6789", rh.RepaymentAccountNumberMasked);

        var namp = facilities.Single(f => f.Track == FacilityTrack.Namp);
        Assert.Equal("NAMP-2026-0001", namp.FacilityReference);
        Assert.Equal(FacilityBorrowerType.Individual, namp.BorrowerType);
        Assert.Equal(4_000_000m, namp.ApprovedAmount);

        var corporate = facilities.Single(f => f.Track == FacilityTrack.Corporate);
        Assert.Equal(9003, corporate.CbsLoanId);
        Assert.Equal(new DateOnly(2026, 10, 1), corporate.DisbursementDate);
        Assert.Equal(FacilityBorrowerType.Corporate, corporate.BorrowerType);
    }

    [Fact]
    public async Task RunningAgain_AddsNothing_AndLeavesWhatIsThereAlone()
    {
        var db = await SeededAsync(nameof(RunningAgain_AddsNothing_AndLeavesWhatIsThereAlone));
        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);
        var before = await db.CreditFacilities.AsNoTracking().Select(f => new { f.Id, f.Version }).OrderBy(f => f.Id).ToListAsync();

        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);

        var after = await db.CreditFacilities.AsNoTracking().Select(f => new { f.Id, f.Version }).OrderBy(f => f.Id).ToListAsync();
        Assert.Equal(before, after);
        Assert.Equal(3, await db.FacilityBookingAttempts.CountAsync());
    }

    [Fact]
    public async Task AFacilityTheBookingPathAlreadyRecorded_IsNotTouched()
    {
        var db = await SeededAsync(nameof(AFacilityTheBookingPathAlreadyRecorded_IsNotTouched));
        var namp = await db.NampApplications.SingleAsync();
        var existing = CreditFacility.Create(FacilityOrigins.ForNamp(namp, null)).Value;
        existing.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: 9002));
        db.CreditFacilities.Add(existing);
        await db.SaveChangesAsync();

        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);

        var stored = await db.CreditFacilities.Include(f => f.Attempts).SingleAsync(f => f.Track == FacilityTrack.Namp);
        Assert.Equal(FacilityBookingOutcome.Disbursed, Assert.Single(stored.Attempts).Outcome);
        Assert.Equal(3, await db.CreditFacilities.CountAsync());
    }

    [Fact]
    public async Task AFacilityLeftHoldingNoLoan_IsCompletedFromTheDisbursedCase_OnlyWhereEmpty_AndOnce()
    {
        var db = await SeededAsync(nameof(AFacilityLeftHoldingNoLoan_IsCompletedFromTheDisbursedCase_OnlyWhereEmpty_AndOnce));
        var namp = await db.NampApplications.SingleAsync();
        var failed = CreditFacility.Create(FacilityOrigins.ForNamp(namp, null)).Value;
        failed.RecordAttempt(FacilityBookingAttemptFactory.FromFailure("Core Banking unavailable", Guid.NewGuid(), null));
        db.CreditFacilities.Add(failed);
        await db.SaveChangesAsync();
        Assert.Equal(CreditFacilityStatus.BookingFailed, failed.Status);
        var approved = failed.ApprovedAmount;

        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);
        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);

        var stored = await db.CreditFacilities.Include(f => f.Attempts).AsNoTracking().SingleAsync(f => f.Track == FacilityTrack.Namp);
        Assert.Equal(failed.Id, stored.Id);
        Assert.Equal(CreditFacilityStatus.Active, stored.Status);
        Assert.Equal(9002, stored.CbsLoanId);
        Assert.Equal("LN-009002", stored.CbsLoanAccountNumber);
        Assert.NotNull(stored.DisbursementDate);
        Assert.NotNull(stored.BookingDate);
        Assert.Equal(approved, stored.ApprovedAmount);
        Assert.Equal([FacilityBookingOutcome.Failed, FacilityBookingOutcome.BackFilled],
            stored.Attempts.OrderBy(a => a.AttemptNumber).Select(a => a.Outcome));
        Assert.Equal(3, await db.CreditFacilities.CountAsync());
    }

    [Fact]
    public async Task ACaseCurrencyThatIsNotAThreeLetterCode_IsRecordedAsNaira_AndTheRestStillBackFill()
    {
        var db = FacilityTestCases.NewDb(nameof(ACaseCurrencyThatIsNotAThreeLetterCode_IsRecordedAsNaira_AndTheRestStillBackFill));
        var rhshf = FacilityTestCases.RhshfDisbursed(9001, "LN-009001");
        FacilityTestCases.Set(rhshf, nameof(rhshf.Currency), "Naira");
        db.RhshfCreditProfiles.Add(rhshf);
        db.NampApplications.Add(FacilityTestCases.NampDisbursed("NAMP-2026-0001", 9002, "LN-009002"));
        await db.SaveChangesAsync();

        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);

        var facilities = await db.CreditFacilities.ToListAsync();
        Assert.Equal(2, facilities.Count);
        Assert.Equal(CreditFacility.DefaultCurrency, facilities.Single(f => f.Track == FacilityTrack.Rhshf).Currency);
    }

    [Fact]
    public async Task ALoanIdAlreadyHeldElsewhere_IsSkipped_NotGuessedAt()
    {
        var db = FacilityTestCases.NewDb(nameof(ALoanIdAlreadyHeldElsewhere_IsSkipped_NotGuessedAt));
        db.NampApplications.Add(FacilityTestCases.NampDisbursed("NAMP-2026-0001", 9002, "LN-009002"));
        // A second case claiming the same core banking loan: bad data, and not the back-fill's to settle.
        db.LoanApplications.Add(FacilityTestCases.CorporateDisbursed(9002, "LN-009002"));
        await db.SaveChangesAsync();

        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);

        var facility = await db.CreditFacilities.SingleAsync();
        Assert.Equal(9002, facility.CbsLoanId);
    }

    [Fact]
    public async Task AClosedCase_IsRecordedAsSettled()
    {
        var db = FacilityTestCases.NewDb(nameof(AClosedCase_IsRecordedAsSettled));
        var app = FacilityTestCases.CorporateDisbursed(9003, "LN-009003");
        FacilityTestCases.Set(app, nameof(app.Status), LoanApplicationStatus.Closed);
        db.LoanApplications.Add(app);
        await db.SaveChangesAsync();

        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);

        Assert.Equal(CreditFacilityStatus.Settled, (await db.CreditFacilities.SingleAsync()).Status);
    }

    [Fact]
    public async Task ALoanCreatedButNeverDisbursed_IsLeftForItsNextBooking()
    {
        var db = FacilityTestCases.NewDb(nameof(ALoanCreatedButNeverDisbursed_IsLeftForItsNextBooking));
        var profile = FacilityTestCases.RhshfAtDisbursement();
        profile.RecordDisbursementAttempt(Guid.NewGuid(), FacilityTestCases.RhshfAmount, RhshfDisbursementStatus.Failed, 9001, null, "not disbursed");
        db.RhshfCreditProfiles.Add(profile);
        await db.SaveChangesAsync();

        await CreditFacilityBackfill.RunAsync(db, NullLogger.Instance);

        Assert.Empty(await db.CreditFacilities.ToListAsync());
    }
}
