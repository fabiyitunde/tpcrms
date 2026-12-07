using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Servicing;

/// <summary>
/// ScheduleVersion and ScheduleAmendmentRequest on their own (CRMS-LR-004 BR-007, LIFE, GOV, AM-017):
/// versions are never edited, only the active one is superseded, a held one can be adopted only when it
/// adds up, and an amendment is decided by a different person with a checker role, never an administrator
/// as such.
/// </summary>
public class ScheduleVersionDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();

    private static List<ScheduleLineValues> Lines(decimal principal = 300_000m) =>
    [
        new(1, new DateOnly(2026, 6, 1), new DateOnly(2026, 7, 1), principal, principal / 3, 3_000m, 0m, 0m, principal / 3 + 3_000m, principal * 2 / 3),
        new(2, new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 1), principal * 2 / 3, principal / 3, 2_000m, 0m, 0m, principal / 3 + 2_000m, principal / 3),
        new(3, new DateOnly(2026, 8, 1), new DateOnly(2026, 9, 1), principal / 3, principal / 3, 1_000m, 0m, 0m, principal / 3 + 1_000m, 0m),
    ];

    private static CreditFacility Facility()
    {
        var f = CreditFacility.Create(new CreditFacilityOrigin(FacilityTrack.Rhshf, Guid.NewGuid(), 1, "RHSHF-2026-0001-C1", "RHSHF-2026-0001",
            "Alliedsoft Limited", "FAC-1", FacilityBorrowerType.Fac, "RH-SHF-DRY-2026", "2026-DRY", null, null, null, 77, "RHSHF",
            "NGN", 300_000m, 300_000m, "0123456789")).Value;
        f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Maker, null, CbsLoanId: 9001, Principal: 300_000m));
        return f;
    }

    private static ScheduleCapture Capture(CreditFacility f, List<ScheduleLineValues>? lines = null) => new(
        f.Id, f.FacilityReference, f.Track, f.Programme, f.ProductCode, f.ProductId, f.CbsProductId, f.CbsLoanId!.Value,
        f.BorrowerPartyName, f.BorrowerPartyId, "NGN", 300_000m, 77, "productId=77", "{\"productId\":\"77\"}",
        lines ?? Lines(), Now, ScheduleVersionSource.Booking, "Booked", "corr");

    [Fact]
    public void LIFE_A_schedule_that_passes_is_recorded_active_and_raises_its_activation()
    {
        var v = ScheduleVersion.Record(Capture(Facility()), 1, null, null, Now).Value;
        Assert.Equal(ScheduleVersionStatus.Active, v.Status);
        Assert.Equal(v.FacilityId, v.ActiveFacilityKey);
        Assert.Single(v.DomainEvents.OfType<ScheduleVersionActivatedEvent>());
        Assert.Equal(300_000m, v.TotalPrincipal);
        Assert.Equal(6_000m, v.TotalInterest);
    }

    [Fact]
    public void LIFE_A_schedule_that_does_not_add_up_is_held_whatever_the_caller_asks()
    {
        var bad = Lines();
        bad[2] = bad[2] with { ClosingPrincipal = 1m };
        var v = ScheduleVersion.Record(Capture(Facility(), bad), 1, null, null, Now).Value;
        Assert.Equal(ScheduleVersionStatus.Held, v.Status);
        Assert.False(v.InvariantsPassed);
        Assert.Null(v.ActiveFacilityKey);
        Assert.True(v.Adopt(Guid.NewGuid(), null, Now).IsFailure);
    }

    [Fact]
    public void BR_007_Superseding_changes_only_the_status_never_the_lines_or_fingerprint()
    {
        var v1 = ScheduleVersion.Record(Capture(Facility()), 1, null, null, Now).Value;
        var lines = v1.Lines.Select(l => l.Values).ToList();
        var fingerprint = v1.Fingerprint;

        Assert.True(v1.Supersede(Guid.NewGuid(), Now).IsSuccess);

        Assert.Equal(ScheduleVersionStatus.Superseded, v1.Status);
        Assert.Null(v1.ActiveFacilityKey);
        Assert.Equal(lines, v1.Lines.Select(l => l.Values).ToList());
        Assert.Equal(fingerprint, v1.Fingerprint);
        Assert.True(v1.FingerprintHolds("productId=77"));
        Assert.True(v1.Supersede(Guid.NewGuid(), Now).IsFailure); // once superseded, history only
        Assert.All(typeof(ScheduleVersionLine).GetProperties(), p => Assert.False(p.SetMethod?.IsPublic ?? false));
    }

    [Fact]
    public void AM_017_A_negative_rate_amendment_is_refused()
    {
        var f = Facility();
        var active = ScheduleVersion.Record(Capture(f), 1, null, null, Now).Value;
        var r = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.RateChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 8, 1), NewInterestRate: -1m), "Lower rate", "REF", Maker, "Maker", [Roles.CreditOfficer], Now);
        Assert.True(r.IsFailure);
        Assert.Contains("negative", r.Error);
    }

    [Fact]
    public void GOV_A_request_needs_a_reason_an_approval_reference_and_a_real_instalment()
    {
        var f = Facility();
        var active = ScheduleVersion.Record(Capture(f), 1, null, null, Now).Value;
        var noReason = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 1), ExtraTerms: 1), " ", "REF", Maker, "Maker", [Roles.CreditOfficer], Now);
        var noReference = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 1), ExtraTerms: 1), "Why", "", Maker, "Maker", [Roles.CreditOfficer], Now);
        var noInstalment = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 2), ExtraTerms: 1), "Why", "REF", Maker, "Maker", [Roles.CreditOfficer], Now);
        var admin = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 1), ExtraTerms: 1), "Why", "REF", Maker, "Maker", [Roles.SystemAdmin], Now);
        Assert.All([noReason, noReference, noInstalment, admin], r => Assert.True(r.IsFailure));
    }

    [Fact]
    public void GOV_Maker_checker_by_user_id_with_no_administrator_bypass()
    {
        var f = Facility();
        var active = ScheduleVersion.Record(Capture(f), 1, null, null, Now).Value;
        var r = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 1), ExtraTerms: 1), "Why", "REF", Maker, "Maker", [Roles.RiskManager], Now).Value;

        Assert.True(r.Approve(Maker, "Maker", [Roles.RiskManager], active, null, Now).IsFailure);          // same person
        Assert.True(r.Approve(Checker, "Admin", [Roles.SystemAdmin], active, null, Now).IsFailure);        // admin, no checker role
        Assert.True(r.Approve(Checker, "Officer", [Roles.CreditOfficer], active, null, Now).IsFailure);    // maker role only
        Assert.True(r.Approve(Checker, "Finance", [Roles.GMFinance], active, null, Now, expectedRowVersion: 99).IsFailure); // stale page
        Assert.Equal(ScheduleAmendmentStatus.PendingApproval, r.Status);

        Assert.True(r.Approve(Checker, "Finance", [Roles.GMFinance], active, "ok", Now).IsSuccess);
        Assert.Equal(Checker, r.DecidedByUserId);
        Assert.True(r.Approve(Guid.NewGuid(), "Second", [Roles.RiskManager], active, null, Now).IsFailure); // decided once
        Assert.True(r.Reject(Guid.NewGuid(), "Second", [Roles.RiskManager], "late", Now).IsFailure);
    }

    [Fact]
    public void GOV_An_approval_against_a_schedule_that_has_since_changed_is_refused()
    {
        var f = Facility();
        var v1 = ScheduleVersion.Record(Capture(f), 1, null, null, Now).Value;
        var r = ScheduleAmendmentRequest.Request(f, v1, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 1), ExtraTerms: 1), "Why", "REF", Maker, "Maker", [Roles.CreditOfficer], Now).Value;
        var v2 = ScheduleVersion.Record(Capture(f), 2, v1.Id, null, Now).Value;

        Assert.True(r.Approve(Checker, "Risk", [Roles.RiskManager], v2, null, Now).IsFailure);
    }

    [Fact]
    public void GOV_Every_step_is_appended_and_numbered()
    {
        var f = Facility();
        var active = ScheduleVersion.Record(Capture(f), 1, null, null, Now).Value;
        var r = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 1), ExtraTerms: 1), "Why", "REF", Maker, "Maker", [Roles.CreditOfficer], Now).Value;
        r.Approve(Checker, "Risk", [Roles.RiskManager], active, null, Now);
        r.RecordSent(Now);
        r.RecordCreatedInCoreBanking(44, Now);
        r.RecordApprovedInCoreBanking(Now);
        r.RecordApplied(Guid.NewGuid(), Now);

        Assert.Equal([1, 2, 3, 4, 5, 6], r.Steps.Select(s => s.Sequence));
        Assert.Equal(ScheduleAmendmentStatus.Applied, r.Status);
        Assert.Equal(44, r.CbsRescheduleRequestId);
        Assert.StartsWith($"CRMS {r.Reference}", r.CoreBankingComment);
    }

    [Fact]
    public void A_refusal_before_core_banking_held_the_request_fails_it_after_it_is_retried()
    {
        var f = Facility();
        var active = ScheduleVersion.Record(Capture(f), 1, null, null, Now).Value;
        var r = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 1), ExtraTerms: 1), "Why", "REF", Maker, "Maker", [Roles.CreditOfficer], Now).Value;
        r.Approve(Checker, "Risk", [Roles.RiskManager], active, null, Now);
        r.RecordFailed("refused", Now);
        Assert.Equal(ScheduleAmendmentStatus.Failed, r.Status);
        Assert.False(r.AwaitsReadBack);

        var r2 = ScheduleAmendmentRequest.Request(f, active, ScheduleAmendmentKind.TenorChange,
            new ScheduleAmendmentTerms(new DateOnly(2026, 9, 1), ExtraTerms: 1), "Why", "REF", Maker, "Maker", [Roles.CreditOfficer], Now).Value;
        r2.Approve(Checker, "Risk", [Roles.RiskManager], active, null, Now);
        r2.RecordCreatedInCoreBanking(7, Now);
        r2.RecordFailed("approve refused", Now);
        Assert.Equal(ScheduleAmendmentStatus.CreatedInCoreBanking, r2.Status); // core banking holds it: retry approves it, never recreates
    }
}
