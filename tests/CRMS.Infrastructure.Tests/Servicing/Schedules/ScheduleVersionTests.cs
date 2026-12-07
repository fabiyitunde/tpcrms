using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Servicing.Schedules;

/// <summary>
/// CRMS-LR-004 schedule versions end to end: core banking (the simulator) computes and holds the schedule,
/// the CRMS records each version, approves changes by two people, has core banking reschedule, reads the new
/// schedule back and serves versions to the portal. Named after the issue's rule and test IDs.
/// </summary>
public class ScheduleVersionTests
{
    private static ScheduleAmendmentTerms RateFrom(DateOnly from, decimal rate) => new(from, NewInterestRate: rate);

    [Fact]
    public async Task SCOPE_8_BR_001_A_booked_loans_schedule_is_recorded_as_version_1_and_made_active()
    {
        var s = new ScheduleHarness(nameof(SCOPE_8_BR_001_A_booked_loans_schedule_is_recorded_as_version_1_and_made_active));

        await s.ReadAsync();

        var v = s.Active();
        Assert.Equal(1, v.VersionNumber);
        Assert.Equal(ScheduleVersionSource.ReadBack, v.Source);
        Assert.Equal(3, v.Lines.Count);
        Assert.True(v.InvariantsPassed);
        Assert.Equal(s.H.Facility.Id, v.FacilityId);
        Assert.Equal(s.H.Loan.Id, v.CbsLoanId);
        Assert.StartsWith("core-banking:product-77", v.EngineVersion);
    }

    [Fact]
    public async Task SCOPE_4_Every_line_carries_opening_and_closing_principal()
    {
        var s = new ScheduleHarness(nameof(SCOPE_4_Every_line_carries_opening_and_closing_principal));
        await s.ReadAsync();

        var lines = s.Active().Lines.OrderBy(l => l.Period).ToList();
        Assert.Equal(ServicingReadBackHarness.Principal, lines[0].OpeningPrincipal);
        for (var i = 0; i < lines.Count; i++)
        {
            Assert.Equal(lines[i].OpeningPrincipal - lines[i].PrincipalDue, lines[i].ClosingPrincipal);
            if (i > 0) Assert.Equal(lines[i - 1].ClosingPrincipal, lines[i].OpeningPrincipal);
        }
        Assert.Equal(0m, lines[^1].ClosingPrincipal);

        // And the portal is served them.
        var resolver = new PortalFacilityResolver(new CreditFacilityRepository(s.H.Db), s.Switches);
        var portal = await new GetPortalScheduleHandler(resolver, s.H.Repo, null, s.Versions, s.Switches)
            .Handle(new GetPortalScheduleQuery(new PortalServicingRequest(s.H.Profile.Reference, s.H.Profile.FacId.ToString())));
        Assert.True(portal.Data!.Available);
        Assert.Equal(1, portal.Data.ScheduleVersion);
        Assert.Equal(s.Active().Fingerprint, portal.Data.ScheduleHash);
        Assert.All(portal.Data.Periods, r => Assert.Equal(r.OpeningPrincipal - r.PrincipalDue, r.ClosingPrincipal));
    }

    [Fact]
    public async Task BR_002_The_borrower_on_a_version_is_the_facility_records()
    {
        var s = new ScheduleHarness(nameof(BR_002_The_borrower_on_a_version_is_the_facility_records));
        await s.ReadAsync();
        var v = s.Active();
        Assert.Equal(s.H.Facility.BorrowerPartyName, v.BorrowerPartyName);
        Assert.Equal(s.H.Facility.BorrowerPartyId, v.BorrowerPartyId);
    }

    [Fact]
    public async Task BR_003_The_principal_basis_is_core_bankings_booked_principal_not_the_EOP()
    {
        var s = new ScheduleHarness(nameof(BR_003_The_principal_basis_is_core_bankings_booked_principal_not_the_EOP));
        await s.ReadAsync();
        var v = s.Active();
        Assert.Equal(s.H.Loan.Principal, v.PrincipalBasis);
        Assert.Equal(v.PrincipalBasis, v.Lines.Sum(l => l.PrincipalDue));
        Assert.Equal(s.H.Facility.ApprovedAmount, v.PrincipalBasis); // here the same; the basis is read, never assumed
    }

    [Fact]
    public async Task BR_010_Recording_a_schedule_writes_nothing_to_core_banking()
    {
        var s = new ScheduleHarness(nameof(BR_010_Recording_a_schedule_writes_nothing_to_core_banking));
        var before = s.H.Sim.Calls.Count;
        await s.ReadAsync();
        Assert.All(s.H.Sim.Calls.Skip(before), c => Assert.Equal("GET", c.Method));
    }

    [Fact]
    public async Task AM_022_Reading_the_same_schedule_again_records_nothing_new()
    {
        var s = new ScheduleHarness(nameof(AM_022_Reading_the_same_schedule_again_records_nothing_new));
        await s.ReadAsync();
        await s.ReadAsync();
        var capture = new CaptureScheduleVersionHandler(new CreditFacilityRepository(s.H.Db), s.H.Cbs, s.Recorder(), s.Versions, s.Switches);
        var again = await capture.Handle(new CaptureScheduleVersionCommand(s.H.Facility.Id, ScheduleHarness.Officer, "Officer"));

        Assert.True(again.IsSuccess);
        Assert.Single(s.AllVersions());
        Assert.Equal(1, again.Data!.VersionNumber);
    }

    [Fact]
    public async Task AM_022_A_payment_is_not_a_new_schedule_version()
    {
        var s = new ScheduleHarness(nameof(AM_022_A_payment_is_not_a_new_schedule_version));
        await s.ReadAsync();
        s.H.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await s.ReadAsync();
        Assert.Single(s.AllVersions());
    }

    [Fact]
    public async Task AM_026_Paying_ahead_leaves_core_bankings_schedule_and_its_version_unchanged()
    {
        // Core banking (interest recalculation off) applies a prepayment to the oldest instalments; it neither
        // shortens nor re-amortises the schedule. BOA's early-repayment rule (rule 4) is core banking product
        // configuration; until set, no version changes.
        var s = new ScheduleHarness(nameof(AM_026_Paying_ahead_leaves_core_bankings_schedule_and_its_version_unchanged));
        await s.ReadAsync();
        var before = s.Active().Fingerprint;
        s.H.Repay(40_000_000m, new DateOnly(2026, 10, 1));
        await s.ReadAsync();
        Assert.Single(s.AllVersions());
        Assert.Equal(before, s.Active().Fingerprint);
    }

    [Fact]
    public async Task AM_025_A_partial_disbursement_is_scheduled_on_the_drawn_principal()
    {
        var sim = new CoreBankingSimulator { UtcNow = () => new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc) };
        sim.AddLoanProduct(77, "RH-SHF Inputs", 12m, defaultNumberOfRepayments: 3);
        var client = sim.AddClient("Alliedsoft Limited");
        var loan = sim.CreateLoan(client.Id, 77, 1_000_000m, 3, 1, 12m, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 1), null, null, false).Value!;
        sim.Approve(loan.Id, new DateOnly(2026, 9, 1), null);
        sim.Disburse(loan.Id, new DateOnly(2026, 9, 1), 600_000m, toSavings: false);
        var read = await sim.CreateFineractDirectService().GetLoanWithTransactionsAsync(loan.Id);

        var db = FacilityTestCases.NewDb(nameof(AM_025_A_partial_disbursement_is_scheduled_on_the_drawn_principal));
        var profile = FacilityTestCases.RhshfDisbursed(loan.Id, loan.AccountNo);
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, 1_000_000m, null, null)).Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, null, null, CbsLoanId: loan.Id, Principal: 600_000m));
        db.CreditFacilities.Add(facility);
        await db.SaveChangesAsync();
        var versions = new ScheduleVersionRepository(db);
        var repo = new LoanServicingRepository(db);
        var recorder = new ScheduleVersionRecorder(versions, repo, new ServicingPortalEventWriter(repo, new Persistence.Repositories.Rhshf.RhshfCallbackAttemptRepository(db)),
            new TestSwitches(), Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduleVersionRecorder>.Instance);

        var captured = await recorder.CaptureAsync(facility, read.Value, new ScheduleCaptureRequest(ScheduleVersionSource.Booking, "Booked", null, true));

        Assert.Equal(ScheduleCaptureOutcome.Activated, captured.Outcome);
        Assert.Equal(600_000m, captured.Version!.PrincipalBasis);
        Assert.Equal(600_000m, captured.Version.TotalPrincipal);
        Assert.Equal(6_000m, captured.Version.Lines.OrderBy(l => l.Period).First().InterestDue); // 1% of what was drawn
        Assert.Equal(1_000_000m, facility.ApprovedAmount); // the approval stays apart from what was drawn
    }

    [Fact]
    public async Task AM_018_A_schedule_with_no_product_behind_it_is_held_not_activated()
    {
        var s = new ScheduleHarness(nameof(AM_018_A_schedule_with_no_product_behind_it_is_held_not_activated));
        var read = (await s.H.Cbs.GetLoanWithTransactionsAsync(s.H.Loan.Id)).Value;
        var noProduct = read with { Terms = read.Terms! with { ProductId = null } };

        var captured = await s.Recorder().CaptureAsync(s.H.Facility, noProduct,
            new ScheduleCaptureRequest(ScheduleVersionSource.Booking, "Booked", null, RaiseExceptions: true));
        await s.H.Db.SaveChangesAsync();

        Assert.Equal(ScheduleCaptureOutcome.Held, captured.Outcome);
        Assert.Contains("AM-018", captured.Version!.HeldReason);
        Assert.Null(captured.Version.ActiveFacilityKey);
        Assert.Contains(s.H.Db.ServicingReconciliationExceptions, x => x.ExceptionType == ServicingExceptionType.ScheduleProductMismatch);
    }

    [Fact]
    public async Task AM_019_An_offer_never_booked_has_no_schedule_version()
    {
        var s = new ScheduleHarness(nameof(AM_019_An_offer_never_booked_has_no_schedule_version));
        var unbooked = CreditFacility.Create(FacilityOrigins.ForRhshf(FacilityTestCases.RhshfAtDisbursement(), 1, 1_000_000m, null, null)).Value;
        s.H.Db.CreditFacilities.Add(unbooked);
        await s.H.Db.SaveChangesAsync();

        var capture = await new CaptureScheduleVersionHandler(new CreditFacilityRepository(s.H.Db), s.H.Cbs, s.Recorder(), s.Versions, s.Switches)
            .Handle(new CaptureScheduleVersionCommand(unbooked.Id, ScheduleHarness.Officer, "Officer"));
        var active = await new GetActiveScheduleVersionHandler(s.Versions).Handle(new GetActiveScheduleVersionQuery(unbooked.Id));

        Assert.False(capture.IsSuccess);
        Assert.False(active.IsSuccess);
        Assert.Empty(s.H.Db.ScheduleVersions.Where(v => v.FacilityId == unbooked.Id));
    }

    [Fact]
    public async Task BR_001_A_loan_core_banking_created_but_never_confirmed_is_held()
    {
        var s = new ScheduleHarness(nameof(BR_001_A_loan_core_banking_created_but_never_confirmed_is_held));
        var pending = CreditFacility.Create(FacilityOrigins.ForRhshf(FacilityTestCases.RhshfAtDisbursement(), 1, ServicingReadBackHarness.Principal, null, null)).Value;
        pending.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.AwaitingCoreBankingApproval, null, null, CbsLoanId: s.H.Loan.Id + 1000));
        var read = (await s.H.Cbs.GetLoanWithTransactionsAsync(s.H.Loan.Id)).Value;

        var captured = await s.Recorder().CaptureAsync(pending, read, new ScheduleCaptureRequest(ScheduleVersionSource.Booking, "Booked", null, false));

        Assert.Equal(ScheduleCaptureOutcome.Held, captured.Outcome);
        Assert.Contains("BR-001", captured.Version!.HeldReason);
    }

    [Fact]
    public async Task AM_023_An_approved_rate_change_is_carried_out_by_core_banking_and_kept_as_a_new_version()
    {
        var s = new ScheduleHarness(nameof(AM_023_An_approved_rate_change_is_carried_out_by_core_banking_and_kept_as_a_new_version));
        await s.ReadAsync();
        var original = s.Active();
        var originalLines = original.Lines.Select(l => l.Values).OrderBy(l => l.Period).ToList();
        var from = originalLines[1].DueDate;

        var asked = await s.RequestAsync(ScheduleAmendmentKind.RateChange, RateFrom(from, 9m));
        Assert.True(asked.IsSuccess, asked.Error);
        var approved = await s.ApproveAsync(asked.Data!.Id);
        Assert.True(approved.IsSuccess, approved.Error);

        Assert.Equal(nameof(ScheduleAmendmentStatus.Applied), approved.Data!.Status);
        var versions = s.AllVersions();
        Assert.Equal(2, versions.Count);
        var old = versions[0];
        var @new = versions[1];
        Assert.Equal(ScheduleVersionStatus.Superseded, old.Status);
        Assert.Equal(@new.Id, old.SupersededByVersionId);
        Assert.Equal(originalLines, old.Lines.Select(l => l.Values).OrderBy(l => l.Period).ToList()); // never edited (BR-007)
        Assert.Equal(ScheduleVersionStatus.Active, @new.Status);
        Assert.Equal(ScheduleVersionSource.Reschedule, @new.Source);
        Assert.Equal(asked.Data.Id, @new.AmendmentRequestId);
        Assert.NotNull(@new.CbsRescheduleRequestId);
        // Core banking regenerated from the second instalment at 9%: 0.75% a month on what was left.
        var newLines = @new.Lines.OrderBy(l => l.Period).ToList();
        Assert.Equal(originalLines[0], newLines[0].Values);
        Assert.Equal(Math.Round(newLines[1].OpeningPrincipal * 0.0075m, 2, MidpointRounding.ToEven), newLines[1].InterestDue);
        Assert.Single(s.H.Sim.Reschedules);
        Assert.Equal(SimRescheduleStatus.Approved, s.H.Sim.Reschedules[0].Status);
        Assert.StartsWith($"CRMS {asked.Data.Reference}", s.H.Sim.Reschedules[0].Input.RescheduleReasonComment);
    }

    [Fact]
    public async Task AM_024_An_unapproved_or_rejected_change_leaves_the_active_schedule_and_core_banking_alone()
    {
        var s = new ScheduleHarness(nameof(AM_024_An_unapproved_or_rejected_change_leaves_the_active_schedule_and_core_banking_alone));
        await s.ReadAsync();
        var active = s.Active();
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(active.Lines.Max(l => l.DueDate), ExtraTerms: 2));
        Assert.True(asked.IsSuccess, asked.Error);

        await s.ReadAsync(); // pending: nothing sent
        Assert.Empty(s.H.Sim.Reschedules);

        var rejected = await s.RejectHandler().Handle(new RejectScheduleAmendmentCommand(asked.Data!.Id, ScheduleHarness.Finance, "Finance", "Not supported by the farm plan"));
        Assert.True(rejected.IsSuccess, rejected.Error);
        Assert.Equal(nameof(ScheduleAmendmentStatus.Rejected), rejected.Data!.Status);
        Assert.Empty(s.H.Sim.Reschedules);
        Assert.Equal(active.Id, s.Active().Id);
        Assert.Single(s.AllVersions());

        var again = await s.ApproveAsync(asked.Data.Id, ScheduleHarness.RiskManager);
        Assert.False(again.IsSuccess);
    }

    [Fact]
    public async Task GOV_The_person_who_asks_cannot_approve_and_an_administrator_has_no_bypass()
    {
        var s = new ScheduleHarness(nameof(GOV_The_person_who_asks_cannot_approve_and_an_administrator_has_no_bypass));
        await s.ReadAsync();
        var from = s.Active().Lines.OrderBy(l => l.Period).Last().DueDate;

        var asAdmin = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(from, ExtraTerms: 1), ScheduleHarness.Admin);
        Assert.False(asAdmin.IsSuccess);

        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(from, ExtraTerms: 1), ScheduleHarness.RiskManager);
        Assert.True(asked.IsSuccess, asked.Error);
        var self = await s.ApproveAsync(asked.Data!.Id, ScheduleHarness.RiskManager);
        var admin = await s.ApproveAsync(asked.Data.Id, ScheduleHarness.Admin);
        var officer = await s.ApproveAsync(asked.Data.Id, ScheduleHarness.Officer);
        Assert.False(self.IsSuccess);
        Assert.False(admin.IsSuccess);
        Assert.False(officer.IsSuccess);
        Assert.Empty(s.H.Sim.Reschedules);

        var finance = await s.ApproveAsync(asked.Data.Id, ScheduleHarness.Finance);
        Assert.True(finance.IsSuccess, finance.Error);
        var steps = s.H.Db.ScheduleAmendmentSteps.Where(x => x.ScheduleAmendmentRequestId == asked.Data.Id).OrderBy(x => x.Sequence).ToList();
        Assert.Equal(ScheduleAmendmentAction.Requested, steps[0].Action);
        Assert.Equal(ScheduleAmendmentAction.Approved, steps[1].Action);
        Assert.Equal(ScheduleHarness.Finance, steps[1].ActorUserId);
    }

    [Fact]
    public async Task GOV_A_schedule_changed_in_core_banking_without_approval_is_held_until_two_people_adopt_it()
    {
        var s = new ScheduleHarness(nameof(GOV_A_schedule_changed_in_core_banking_without_approval_is_held_until_two_people_adopt_it));
        await s.ReadAsync();
        var first = s.Active();

        // Someone reschedules the loan directly in core banking.
        var made = s.H.Sim.CreateReschedule(new SimRescheduleInput(s.H.Loan.Id, first.Lines.OrderBy(l => l.Period).Last().DueDate,
            new DateOnly(2026, 12, 1), 1, "done at the branch", ExtraTerms: 1));
        s.H.Sim.ApproveReschedule(made.Value!.Id, new DateOnly(2026, 12, 2));
        await s.ReadAsync();

        var held = s.AllVersions().Single(v => v.Status == ScheduleVersionStatus.Held);
        Assert.Equal(first.Id, s.Active().Id);
        Assert.Contains("no amendment approved in the CRMS", held.HeldReason);
        Assert.Contains(s.H.Db.ServicingReconciliationExceptions, x => x.ExceptionType == ServicingExceptionType.ScheduleChangedOutsideCrms
                                                                         && x.Status == ServicingExceptionStatus.Open);

        // A second read finds the same held schedule: still one held version, still one exception.
        await s.ReadAsync();
        Assert.Single(s.AllVersions(), v => v.Status == ScheduleVersionStatus.Held);
        Assert.Single(s.H.Db.ServicingReconciliationExceptions, x => x.ExceptionType == ServicingExceptionType.ScheduleChangedOutsideCrms);

        var asked = await s.RequestAsync(ScheduleAmendmentKind.AdoptCoreBankingSchedule, new ScheduleAmendmentTerms(null, HeldVersionId: held.Id));
        Assert.True(asked.IsSuccess, asked.Error);
        var adopted = await s.ApproveAsync(asked.Data!.Id);
        Assert.True(adopted.IsSuccess, adopted.Error);

        Assert.Equal(held.Id, s.Active().Id);
        Assert.Equal(ScheduleVersionSource.Adoption, s.Active().Source);
        Assert.Equal(ScheduleVersionStatus.Superseded, s.AllVersions().Single(v => v.Id == first.Id).Status);
        Assert.Equal(ServicingExceptionStatus.Cleared,
            s.H.Db.ServicingReconciliationExceptions.Single(x => x.ExceptionType == ServicingExceptionType.ScheduleChangedOutsideCrms).Status);
        Assert.Single(s.H.Sim.Reschedules); // adopting sends nothing to core banking
    }

    [Fact]
    public async Task AM_028_A_schedule_is_only_ever_read_or_adopted_with_its_own_facility()
    {
        var s = new ScheduleHarness(nameof(AM_028_A_schedule_is_only_ever_read_or_adopted_with_its_own_facility));
        await s.ReadAsync();
        var mine = s.Active();
        var other = CreditFacility.Create(FacilityOrigins.ForNamp(FacilityTestCases.NampDisbursed("NAMP-2026-0042", 555, "LN-555"), null)).Value;
        other.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, null, null, CbsLoanId: 555));
        s.H.Db.CreditFacilities.Add(other);
        await s.H.Db.SaveChangesAsync();

        var crossRead = await new GetScheduleVersionHandler(s.Versions).Handle(new GetScheduleVersionQuery(mine.Id, other.Id));
        var crossList = await new GetScheduleVersionsHandler(s.Versions).Handle(new GetScheduleVersionsQuery(other.Id));
        var crossAdopt = await s.RequestHandler().Handle(new RequestScheduleAmendmentCommand(other.Id, ScheduleAmendmentKind.AdoptCoreBankingSchedule,
            new ScheduleAmendmentTerms(null, HeldVersionId: mine.Id), "Adopt", "REF", ScheduleHarness.Officer, "Officer"));

        Assert.False(crossRead.IsSuccess);
        Assert.Empty(crossList.Data!);
        Assert.False(crossAdopt.IsSuccess);
    }

    [Fact]
    public async Task AM_027_Existing_repayment_postings_are_unchanged_by_a_schedule_change()
    {
        var s = new ScheduleHarness(nameof(AM_027_Existing_repayment_postings_are_unchanged_by_a_schedule_change));
        s.H.Repay(5_000_000m, new DateOnly(2026, 10, 1));
        await s.ReadAsync();
        var before = s.H.Events().Select(e => (e.CbsTransactionId, e.Revision, e.Amount, e.PrincipalPortion, e.InterestPortion)).ToList();

        var last = s.Active().Lines.OrderBy(l => l.Period).Last().DueDate;
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(last, ExtraTerms: 2));
        var approved = await s.ApproveAsync(asked.Data!.Id);
        Assert.True(approved.IsSuccess, approved.Error);
        await s.ReadAsync();

        var after = s.H.Events().Where(e => e.Revision == 0).Select(e => (e.CbsTransactionId, e.Revision, e.Amount, e.PrincipalPortion, e.InterestPortion)).ToList();
        Assert.Equal(before.Where(b => b.Revision == 0), after);
        Assert.Equal(2, s.AllVersions().Count);
    }

    [Fact]
    public async Task AM_029_When_core_banking_cannot_be_read_no_schedule_is_recorded_or_assumed()
    {
        var s = new ScheduleHarness(nameof(AM_029_When_core_banking_cannot_be_read_no_schedule_is_recorded_or_assumed));
        s.H.Cbs.Down = true;
        await s.ReadAsync();
        var capture = await new CaptureScheduleVersionHandler(new CreditFacilityRepository(s.H.Db), s.H.Cbs, s.Recorder(), s.Versions, s.Switches)
            .Handle(new CaptureScheduleVersionCommand(s.H.Facility.Id, ScheduleHarness.Officer, "Officer"));

        Assert.False(capture.IsSuccess);
        Assert.Empty(s.AllVersions());
    }

    [Fact]
    public async Task AM_030_A_recorded_schedule_is_reproduced_from_its_recorded_terms()
    {
        var s = new ScheduleHarness(nameof(AM_030_A_recorded_schedule_is_reproduced_from_its_recorded_terms));
        await s.ReadAsync();
        var v = s.Active();

        var replay = await new ReplayScheduleVersionHandler(s.Versions, s.H.Cbs).Handle(new ReplayScheduleVersionQuery(v.Id));

        Assert.True(replay.IsSuccess, replay.Error);
        Assert.True(replay.Data!.FingerprintHolds);
        Assert.True(replay.Data.Reproduced, string.Join(" ", replay.Data.Differences) + replay.Data.Note);
    }

    [Fact]
    public async Task AM_030_A_stored_line_altered_afterwards_fails_its_fingerprint()
    {
        var s = new ScheduleHarness(nameof(AM_030_A_stored_line_altered_afterwards_fails_its_fingerprint));
        await s.ReadAsync();
        var v = s.Active();
        var line = v.Lines.First();
        s.H.Db.Entry(line).Property(nameof(ScheduleVersionLine.InterestDue)).CurrentValue = line.InterestDue + 1m;

        Assert.False(v.FingerprintHolds(ScheduleCaptureBuilder.Canonical(ScheduleCaptureBuilder.ReadTerms(v.TermsJson))));
    }

    [Fact]
    public async Task OutcomeUnknown_A_lost_answer_is_looked_up_and_the_request_is_never_sent_twice()
    {
        var s = new ScheduleHarness(nameof(OutcomeUnknown_A_lost_answer_is_looked_up_and_the_request_is_never_sent_twice));
        await s.ReadAsync();
        var last = s.Active().Lines.OrderBy(l => l.Period).Last().DueDate;
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(last, ExtraTerms: 1));
        s.H.Sim.TimeoutAfterCommit("reschedule");

        var approved = await s.ApproveAsync(asked.Data!.Id);
        Assert.False(approved.IsSuccess);
        var held = await s.Versions.GetAmendmentAsync(asked.Data.Id);
        Assert.Equal(ScheduleAmendmentStatus.OutcomeUnknown, held!.Status);
        Assert.Single(s.H.Sim.Reschedules); // core banking does hold it

        var retried = await s.RetryHandler().Handle(new RetryScheduleAmendmentCommand(asked.Data.Id, ScheduleHarness.RiskManager, "Risk"));
        Assert.True(retried.IsSuccess, retried.Error);
        Assert.Single(s.H.Sim.Reschedules); // found, not resent
        Assert.Equal(nameof(ScheduleAmendmentStatus.Applied), retried.Data!.Status);
        Assert.Equal(2, s.AllVersions().Count);
    }

    [Fact]
    public async Task A_refusal_from_core_banking_changes_nothing()
    {
        var s = new ScheduleHarness(nameof(A_refusal_from_core_banking_changes_nothing));
        await s.ReadAsync();
        var last = s.Active().Lines.OrderBy(l => l.Period).Last().DueDate;
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(last, ExtraTerms: 1));
        s.H.Sim.RescheduleReasonIds.Clear(); // the bank has not set the reason code up

        var approved = await s.ApproveAsync(asked.Data!.Id);

        Assert.False(approved.IsSuccess);
        Assert.Contains("rescheduleReasonId", approved.Error);
        Assert.Equal(ScheduleAmendmentStatus.Failed, (await s.Versions.GetAmendmentAsync(asked.Data.Id))!.Status);
        Assert.Single(s.AllVersions());
    }

    [Fact]
    public async Task EVT_SCH_Activations_and_supersessions_are_told_to_the_portal_once()
    {
        var s = new ScheduleHarness(nameof(EVT_SCH_Activations_and_supersessions_are_told_to_the_portal_once));
        s.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        await s.ReadAsync();
        await s.ReadAsync();
        var last = s.Active().Lines.OrderBy(l => l.Period).Last().DueDate;
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(last, ExtraTerms: 1));
        await s.ApproveAsync(asked.Data!.Id);

        var schedule = s.H.PortalEvents().Where(e => e.Family == ServicingPortalEventFamily.Schedule).ToList();
        Assert.Equal([RhshfCallbackEventType.ScheduleActivated, RhshfCallbackEventType.ScheduleSuperseded, RhshfCallbackEventType.ScheduleActivated],
            schedule.Select(e => e.EventType));
        Assert.Equal([1, 2, 3], schedule.Select(e => e.FamilyVersion));
        Assert.Contains("\"openingPrincipal\"", schedule[0].PayloadJson);
        Assert.Contains("SCHEDULE_ACTIVATED", schedule[0].PayloadJson);
    }

    [Fact]
    public async Task FAC_009_History_serves_active_and_superseded_versions_never_held_ones()
    {
        var s = new ScheduleHarness(nameof(FAC_009_History_serves_active_and_superseded_versions_never_held_ones));
        await s.ReadAsync();
        var last = s.Active().Lines.OrderBy(l => l.Period).Last().DueDate;
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(last, ExtraTerms: 1));
        await s.ApproveAsync(asked.Data!.Id);

        var resolver = new PortalFacilityResolver(new CreditFacilityRepository(s.H.Db), s.Switches);
        var history = await new GetPortalScheduleHistoryHandler(resolver, s.H.Repo, s.Versions, s.Switches)
            .Handle(new GetPortalScheduleHistoryQuery(new PortalServicingRequest(s.H.Profile.Reference, s.H.Profile.FacId.ToString())));

        Assert.Equal([1, 2], history.Data!.Versions.Select(v => v.ScheduleVersion));
        Assert.Equal(["SUPERSEDED", "ACTIVE"], history.Data.Versions.Select(v => v.Status));
        Assert.Equal(["CORE_BANKING_READ", "RESCHEDULE"], history.Data.Versions.Select(v => v.Source));
    }

    [Fact]
    public async Task With_the_switch_off_nothing_is_recorded_and_the_portal_keeps_the_old_basis()
    {
        var s = new ScheduleHarness(nameof(With_the_switch_off_nothing_is_recorded_and_the_portal_keeps_the_old_basis));
        s.Switches.On.Remove(FinancialSwitchNames.ScheduleVersionsEnabled);
        await s.ReadAsync();

        Assert.Empty(s.AllVersions());
        var resolver = new PortalFacilityResolver(new CreditFacilityRepository(s.H.Db), s.Switches);
        var portal = await new GetPortalScheduleHandler(resolver, s.H.Repo, null, s.Versions, s.Switches)
            .Handle(new GetPortalScheduleQuery(new PortalServicingRequest(s.H.Profile.Reference, s.H.Profile.FacId.ToString())));
        Assert.True(portal.Data!.Available);
        Assert.All(portal.Data.Periods, r => Assert.Null(r.OpeningPrincipal));
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(new DateOnly(2026, 12, 1), ExtraTerms: 1));
        Assert.False(asked.IsSuccess);
    }

    [Fact]
    public async Task AM_021_DOD_09_Two_captures_leave_exactly_one_active_version()
    {
        // The real race (two servers at once) is held by the unique index on ActiveFacilityKey and checked on
        // TEST (docs/loan-repayment/test-environment-checks.md, check H); here, in sequence, the second capture
        // of a changed schedule supersedes the first in the same unit of work.
        var s = new ScheduleHarness(nameof(AM_021_DOD_09_Two_captures_leave_exactly_one_active_version));
        await s.ReadAsync();
        var last = s.Active().Lines.OrderBy(l => l.Period).Last().DueDate;
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(last, ExtraTerms: 1));
        await s.ApproveAsync(asked.Data!.Id);
        await s.ReadAsync();

        Assert.Single(s.AllVersions(), v => v.Status == ScheduleVersionStatus.Active);
        Assert.Single(s.AllVersions(), v => v.ActiveFacilityKey == s.H.Facility.Id);
    }

    [Fact]
    public async Task API_REQ_A_preview_is_marked_indicative_and_stores_nothing()
    {
        var s = new ScheduleHarness(nameof(API_REQ_A_preview_is_marked_indicative_and_stores_nothing));
        await s.ReadAsync();
        var before = s.AllVersions().Count;

        var preview = await new PreviewFacilityScheduleHandler(new CreditFacilityRepository(s.H.Db), s.Versions, s.H.Cbs)
            .Handle(new PreviewFacilityScheduleQuery(s.H.Facility.Id, NumberOfRepayments: 6));

        Assert.True(preview.IsSuccess, preview.Error);
        Assert.True(preview.Data!.Indicative);
        Assert.Equal("Indicative / Not booked", preview.Data.Label);
        Assert.Equal(before, s.AllVersions().Count);
        Assert.Equal(1, s.Active().VersionNumber);
    }
}
