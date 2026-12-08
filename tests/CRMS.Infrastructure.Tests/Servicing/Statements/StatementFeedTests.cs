using System.Diagnostics;
using ClosedXML.Excel;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Statements;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Tests.Servicing.Schedules;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Servicing.Statements;

/// <summary>
/// CRMS-LR-016 (CRMSQA#20): what the CRMS supplies for the FAC loan dashboard, schedules and statements. Each test is
/// named after the issue's test ID (FAC-001 to FAC-030) or the register row it proves. Every figure comes from the CRMS's
/// mirror of the core banking simulator; nothing reaches the sandbox, and the clock is fixed.
/// </summary>
public class StatementFeedTests
{
    private static readonly DateOnly Disbursed = ServicingReadBackHarness.Disbursed;


    private static async Task<StatementFeedHarness> RepaidAsync(string name, params (decimal Amount, DateOnly On)[] repayments)
    {
        var s = new StatementFeedHarness(name);
        foreach (var (amount, on) in repayments) s.H.Repay(amount, on, SimPaymentType.Cash);
        await s.H.ReadAsync();
        s.Align();
        return s;
    }

    private static Task<PortalServicingResult<FacStatementDto>> IssueAsync(StatementFeedHarness s, string requestId, DateOnly from, DateOnly to, int? cycle = null)
    {
        s.Align();
        return s.Docs().PortalIssueStatementAsync(s.CaseRef, s.Statement(requestId, from, to, cycle: cycle));
    }

    // ── Portfolio and register (Journey A, MOD-1, MOD-2) ─────────────────────────────────────────────

    [Fact]
    public async Task FAC_001_and_DOD_01_One_facility_gives_a_portfolio_of_one_with_core_bankings_figures()
    {
        var s = await RepaidAsync(nameof(FAC_001_and_DOD_01_One_facility_gives_a_portfolio_of_one_with_core_bankings_figures), (1_000_000m, new(2026, 10, 1)));

        var p = (await s.Feed().PortfolioAsync(new FacPortfolioQuery(s.FacId))).Data!;

        Assert.True(p.HasBookedFacility);
        var row = Assert.Single(p.Facilities);
        Assert.Equal(s.H.Facility.FacilityReference, row.FacilityReference);
        var ngn = Assert.Single(p.Totals);
        Assert.Equal(1, ngn.Facilities);
        Assert.True(ngn.Complete);
        Assert.Equal(s.H.Loan.TotalOutstanding, ngn.TotalOutstandingObligation);
        Assert.Equal(1_000_000m, ngn.ConfirmedRepayments);
    }

    [Fact]
    public async Task FAC_002_FAC_024_and_FAC_R004_Several_facilities_across_seasons_stay_separate()
    {
        var s = await RepaidAsync(nameof(FAC_002_FAC_024_and_FAC_R004_Several_facilities_across_seasons_stay_separate), (1_000_000m, new(2026, 10, 1)));
        var second = await s.SecondFacilityAsync("2027 Dry");

        var feed = s.Feed();
        var p = (await feed.PortfolioAsync(new FacPortfolioQuery(s.FacId))).Data!;
        var onlySecond = (await feed.PortfolioAsync(new FacPortfolioQuery(s.FacId, Season: "2027 Dry"))).Data!;
        var first = (await feed.SummaryAsync(s.Ask(cycle: s.H.Facility.Cycle))).Data!;
        var other = (await feed.SummaryAsync(s.Ask(cycle: 2))).Data!;

        Assert.Equal(2, p.TotalFacilities);
        Assert.Equal(2, p.Totals.Single().Facilities);
        Assert.Equal(second.FacilityReference, Assert.Single(onlySecond.Facilities).FacilityReference);
        Assert.NotEqual(first.FacilityReference, other.FacilityReference);
        Assert.Equal(1_000_000m, first.Balance.ConfirmedRepayments);
        Assert.Equal(0m, other.Balance.ConfirmedRepayments); // the other season's repayment is not this one's
        Assert.Equal(10_000_000m, other.Balance.DrawnPrincipal);
    }

    [Fact]
    public async Task FAC_003_and_FAC_R005_A_FAC_with_no_booked_loan_gets_no_synthetic_facility()
    {
        var s = new StatementFeedHarness(nameof(FAC_003_and_FAC_R005_A_FAC_with_no_booked_loan_gets_no_synthetic_facility));

        var p = (await s.Feed().PortfolioAsync(new FacPortfolioQuery(Guid.NewGuid().ToString()))).Data!;

        Assert.False(p.HasBookedFacility);
        Assert.Empty(p.Facilities);
        Assert.Empty(p.Totals);
        Assert.Equal(FacLoanFeedService.NoBookedLoan, p.Message);
    }

    [Fact]
    public async Task FAC_004_and_DOD_02_An_approved_offer_not_yet_booked_is_never_listed_or_served_as_a_loan()
    {
        var s = new StatementFeedHarness(nameof(FAC_004_and_DOD_02_An_approved_offer_not_yet_booked_is_never_listed_or_served_as_a_loan));
        // The same FAC's next cycle: offer approved, facility record made, nothing booked in core banking.
        var pending = CreditFacility.Create(FacilityOrigins.ForRhshf(s.H.Profile, 3, 5_000_000m, null, null)).Value;
        s.H.Db.CreditFacilities.Add(pending);
        await s.H.Db.SaveChangesAsync();

        var p = (await s.Feed().PortfolioAsync(new FacPortfolioQuery(s.FacId))).Data!;
        var summary = await s.Feed().SummaryAsync(s.Ask(cycle: 3));

        Assert.DoesNotContain(p.Facilities, f => f.FacilityReference == pending.FacilityReference);
        Assert.Equal(PortalServicingRefusal.NotFound, summary.Refusal);
    }

    // ── Balance (Journey D, FAC-005 to FAC-007, DISP, FAC-R006) ──────────────────────────────────────

    [Fact]
    public async Task FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms()
    {
        var s = await RepaidAsync(nameof(FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms), (1_000_000m, new(2026, 10, 1)));

        var summary = (await s.Feed().SummaryAsync(s.Ask())).Data!;
        var b = summary.Balance;
        var p = s.H.Projections().Last();

        Assert.True(b.Available);
        Assert.Equal("CLEAN", b.ReconciliationStatus);
        Assert.Equal(p.AsOf, b.AsOf);
        Assert.Equal(p.OutstandingPrincipal, b.OutstandingPrincipal);
        Assert.Equal(p.TotalOutstanding, b.TotalOutstandingObligation);
        Assert.Equal(p.PostedUnpaidInterest, b.PostedUnpaidInterest);
        Assert.Equal(p.DueNow, b.AmountCurrentlyDue);
        Assert.Equal(p.Overdue, b.AmountOverdue);
        Assert.Equal(p.OverpaidCredit, b.UnappliedFunds);
        Assert.Equal(s.H.Facility.FacilityLimit, b.FacilityLimit);
        Assert.NotNull(summary.Terms);
        Assert.Equal(3, summary.Terms!.TenorInstalments);
        Assert.Equal(12m, summary.Terms.AnnualInterestRate);
        Assert.Equal(s.H.Facility.BookingDate, summary.BookingDate);
        Assert.StartsWith("*", summary.LoanAccountMasked);
        Assert.True(summary.Authoritative);
    }

    [Fact]
    public async Task FAC_006_and_DOD_11_A_balance_older_than_the_freshness_limit_is_not_available_with_a_warning_and_no_figures()
    {
        var s = await RepaidAsync(nameof(FAC_006_and_DOD_11_A_balance_older_than_the_freshness_limit_is_not_available_with_a_warning_and_no_figures), (1_000_000m, new(2026, 10, 1)));
        s.Clock.Now = s.H.Projections().Last().AsOf.AddHours(25);

        var b = (await s.Feed().SummaryAsync(s.Ask())).Data!.Balance;

        Assert.False(b.Available);
        Assert.True(b.IsStale);
        Assert.Equal("STALE", b.ReconciliationStatus);
        Assert.StartsWith(FacLoanFeedService.BalanceUnavailable, b.Message);
        Assert.Contains("24 hours", b.Message);
        Assert.Null(b.OutstandingPrincipal);
        Assert.Null(b.TotalOutstandingObligation);
        Assert.Equal(s.H.Projections().Last().AsOf, b.LastAvailableAsOf);
    }

    [Fact]
    public async Task FAC_007_and_DISP_Core_banking_down_gives_no_figures_never_zero_and_no_statement()
    {
        var s = await RepaidAsync(nameof(FAC_007_and_DISP_Core_banking_down_gives_no_figures_never_zero_and_no_statement));
        var never = new StatementFeedHarness("never-read");
        s.H.Cbs.Down = true;
        await s.H.ReadAsync();

        var down = (await s.Feed().SummaryAsync(s.Ask())).Data!;
        var unread = (await never.Feed().SummaryAsync(never.Ask())).Data!;
        var portfolio = (await s.Feed().PortfolioAsync(new FacPortfolioQuery(s.FacId))).Data!;
        var statement = (await IssueAsync(never, "r-1", Disbursed, never.AsOfDay)).Data!;

        foreach (var b in new[] { down.Balance, unread.Balance })
        {
            Assert.False(b.Available);
            Assert.Equal("UNAVAILABLE", b.ReconciliationStatus);
            Assert.Equal(FacLoanFeedService.BalanceUnavailable, b.Message);
            Assert.Null(b.OutstandingPrincipal);
            Assert.Null(b.DrawnPrincipal);
            Assert.Null(b.AmountOverdue);
        }
        var totals = Assert.Single(portfolio.Totals);
        Assert.False(totals.Complete);
        Assert.Equal(1, totals.FacilitiesWithoutCurrentBalance);
        Assert.Equal(FacStatementBuilder.Withheld, statement.Outcome);
        Assert.Equal(FacStatementBuilder.WithheldNotAvailable, statement.WithheldCode);
        Assert.Null(statement.Opening);
        Assert.Null(statement.Closing);
    }

    // ── Schedule (Journey C, FAC-008, FAC-009) ───────────────────────────────────────────────────────

    [Fact]
    public async Task FAC_008_J_C_and_DOD_04_The_schedule_document_is_the_active_version_with_opening_and_closing_principal()
    {
        var sh = new ScheduleHarness(nameof(FAC_008_J_C_and_DOD_04_The_schedule_document_is_the_active_version_with_opening_and_closing_principal));
        await sh.ReadAsync();
        var s = new StatementFeedHarness("schedule", h: sh.H);

        var doc = (await s.Docs().PortalIssueScheduleAsync(s.CaseRef, new FacScheduleDocumentRequest(s.FacId, "sched-1"))).Data!;
        var active = sh.Versions.GetActiveAsync(sh.H.Facility.Id).Result!;

        Assert.True(doc.Available);
        Assert.Equal("BOOKED", doc.Basis);
        Assert.Equal(active.Id, doc.ScheduleId);
        Assert.Equal(active.VersionNumber, doc.ScheduleVersion);
        Assert.Equal(active.Lines.Count, doc.Lines.Count);
        var first = doc.Lines[0];
        Assert.Equal(first.OpeningPrincipal - first.PrincipalDue, first.ClosingPrincipal);
        Assert.Equal(doc.Lines.Sum(l => l.TotalDue), doc.TotalDue);
        Assert.Equal(0m, doc.Lines[^1].ClosingPrincipal);
        Assert.StartsWith("SCH-", doc.Reference);
    }

    [Fact]
    public async Task FAC_009_and_FAC_R008_A_superseded_schedule_is_never_the_document_and_a_held_one_is_indicative_for_staff_only()
    {
        var sh = new ScheduleHarness(nameof(FAC_009_and_FAC_R008_A_superseded_schedule_is_never_the_document_and_a_held_one_is_indicative_for_staff_only));
        await sh.ReadAsync();
        var last = sh.Active().Lines.OrderBy(l => l.Period).Last().DueDate;
        var asked = await sh.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(last, ExtraTerms: 1));
        await sh.ApproveAsync(asked.Data!.Id);
        var s = new StatementFeedHarness("schedule-2", h: sh.H);

        var doc = (await s.Docs().PortalIssueScheduleAsync(s.CaseRef, new FacScheduleDocumentRequest(s.FacId, "sched-2"))).Data!;

        Assert.Equal(2, doc.ScheduleVersion);
        Assert.Equal(sh.Active().Lines.Count, doc.Lines.Count);
        Assert.Equal("BOOKED", doc.Basis);
        // No version in force and one held back: staff see it marked Indicative / Not booked; the portal sees none.
        var held = sh.Active();
        typeof(ScheduleVersion).GetProperty(nameof(ScheduleVersion.Status))!.SetValue(held, ScheduleVersionStatus.Held);
        typeof(ScheduleVersion).GetProperty(nameof(ScheduleVersion.ActiveFacilityKey))?.SetValue(held, null);
        foreach (var v in sh.H.Db.ScheduleVersions.Where(v => v.Status == ScheduleVersionStatus.Superseded).ToList())
            typeof(ScheduleVersion).GetProperty(nameof(ScheduleVersion.Status))!.SetValue(v, ScheduleVersionStatus.Held);
        await sh.H.Db.SaveChangesAsync();
        var staff = await s.Feed().ScheduleOfAsync(sh.H.Facility, staff: true, new FacDocumentBranding("Loan Statement", ""), s.Clock.Now);
        var portal = await s.Feed().ScheduleOfAsync(sh.H.Facility, staff: false, new FacDocumentBranding("Loan Statement", ""), s.Clock.Now);
        Assert.Equal("INDICATIVE", staff.Basis);
        Assert.StartsWith("Indicative / Not booked", staff.BasisLabel);
        Assert.Equal("BOOKED", portal.Basis); // falls back to core banking's schedule as last read, never the held version
        Assert.Null(portal.ScheduleId);
    }

    // ── Repayments on the statement (Journey E, FAC-010 to FAC-014, FAC-026) ─────────────────────────

    [Fact]
    public async Task FAC_010_A_confirmed_cash_repayment_is_one_line_with_its_split_channel_and_posting_reference()
    {
        var s = await RepaidAsync(nameof(FAC_010_A_confirmed_cash_repayment_is_one_line_with_its_split_channel_and_posting_reference), (1_000_000m, new(2026, 10, 1)));
        await s.H.ReadAsync();

        var st = (await IssueAsync(s, "r-10", Disbursed, s.AsOfDay)).Data!;

        var repayment = Assert.Single(st.Lines, l => l.Category == "CASH_REPAYMENT");
        Assert.Equal(1_000_000m, repayment.Amount);
        Assert.Equal("CREDIT", repayment.Effect);
        Assert.Equal(-1_000_000m, repayment.PrincipalMovement + repayment.InterestMovement + repayment.FeeMovement + repayment.PenaltyMovement);
        Assert.Equal("CASH", repayment.Source);
        Assert.NotNull(repayment.Channel);
        Assert.StartsWith("CBS ", repayment.PostingReference);
        Assert.Equal("NONE", repayment.ReversalStatus);
    }

    [Fact]
    public async Task FAC_011_OB_5_and_DOD_05_A_confirmed_grain_repayment_is_one_line_with_batch_commodity_tonnes_and_valuation()
    {
        var s = new StatementFeedHarness(nameof(FAC_011_OB_5_and_DOD_05_A_confirmed_grain_repayment_is_one_line_with_batch_commodity_tonnes_and_valuation));
        var tx = s.H.Repay(750_000m, new DateOnly(2026, 10, 1), SimPaymentType.GmpOffset);
        await s.H.ReadAsync();
        s.PostedGrain(tx.Id, 750_000m);

        var st = (await IssueAsync(s, "r-11", Disbursed, s.AsOfDay)).Data!;
        var pending = (await s.Feed().PendingAsync(s.Ask())).Data!;

        var grain = Assert.Single(st.Lines, l => l.Category == "GRAIN_REPAYMENT");
        Assert.Equal("GRAIN", grain.Source);
        Assert.Equal("GMP-2026-0042", grain.Grain!.BatchReference);
        Assert.Equal("Maize", grain.Grain.Commodity);
        Assert.Equal(2.5m, grain.Grain.QuantityMt);
        Assert.Equal("VAL-2026-11-v3", grain.Grain.ValuationReference);
        Assert.Contains("GMP batch GMP-2026-0042", grain.Description);
        Assert.DoesNotContain(pending.Items, i => i.Kind == "GRAIN"); // posted and mirrored: a repayment, not pending
    }

    [Fact]
    public async Task FAC_012_A_mixed_repayment_shows_its_cash_and_grain_parts_under_one_group()
    {
        var s = new StatementFeedHarness(nameof(FAC_012_A_mixed_repayment_shows_its_cash_and_grain_parts_under_one_group));
        var cash = s.H.Repay(400_000m, new DateOnly(2026, 10, 1), SimPaymentType.Cash);
        var grain = s.H.Repay(600_000m, new DateOnly(2026, 10, 1), SimPaymentType.GmpOffset);
        await s.H.ReadAsync();
        foreach (var (tx, channel, amount) in new[] { (cash, ReservationChannel.Cash, 400_000m), (grain, ReservationChannel.Grain, 600_000m) })
        {
            var r = RepaymentReservation.Make(s.H.Facility.Id, channel, $"src-{tx.Id}", amount, "NGN", "FirstToReserve", 1, "FullOutstanding",
                50_000_000m, 0m, StatementFeedHarness.ReadAt, groupReference: "MIX-2026-0001");
            r.RecordConfirmation(tx.Id.ToString(), null);
            r.Consume("posted", StatementFeedHarness.ReadAt);
            s.H.Db.RepaymentReservations.Add(r);
        }
        await s.H.Db.SaveChangesAsync();
        s.PostedGrain(grain.Id, 600_000m);

        var st = (await IssueAsync(s, "r-12", Disbursed, s.AsOfDay)).Data!;

        var parts = st.Lines.Where(l => l.MixedGroup == "MIX-2026-0001").ToList();
        Assert.Equal(2, parts.Count);
        Assert.Equal(["CASH", "GRAIN"], parts.Select(p => p.Source).OrderBy(x => x));
        Assert.Equal(1_000_000m, parts.Sum(p => p.Amount)); // the combined repayment, each part once
        Assert.Equal(FacStatementBuilder.Issued, st.Outcome);
    }

    [Fact]
    public async Task FAC_013_FAC_R007_MOD_7_and_DOD_06_Pending_and_held_items_are_listed_apart_and_change_no_figure()
    {
        var s = await RepaidAsync(nameof(FAC_013_FAC_R007_MOD_7_and_DOD_06_Pending_and_held_items_are_listed_apart_and_change_no_figure), (1_000_000m, new(2026, 10, 1)));
        var before = (await IssueAsync(s, "r-13a", Disbursed, s.AsOfDay)).Data!;
        s.HeldGrain(300_000m);
        s.H.Db.CashPaymentNotices.Add(CashPaymentNotice.Record("N-1", s.H.Facility.Id, s.H.Facility.FacilityReference, s.CaseRef, s.FacId, 250_000m, "NGN",
            new DateOnly(2026, 12, 4), "BANKREF1", null, null, null, StatementFeedHarness.ReadAt, "c").Value);
        s.H.Db.ServicingDebitFailures.Add(ServicingDebitFailure.Record(s.H.Facility.Id, s.H.Loan.Id, 1, "hist-1", new DateOnly(2026, 11, 1), 18_000_000m,
            "0123456789", "Insufficient funds", StatementFeedHarness.ReadAt, null));
        await s.H.Db.SaveChangesAsync();

        var pending = (await s.Feed().PendingAsync(s.Ask())).Data!;
        var after = (await IssueAsync(s, "r-13b", Disbursed, s.AsOfDay)).Data!;

        Assert.Equal(["DEBIT_FAILED", "GRAIN", "PAYMENT_NOTICE"], pending.Items.Select(i => i.Kind).OrderBy(k => k));
        Assert.Equal("HELD", pending.Items.Single(i => i.Kind == "GRAIN").Status);
        Assert.Equal(before.Closing, after.Closing);
        Assert.Equal(before.ContentHash, after.ContentHash);
        Assert.Equal(3, after.Pending.Count);
        Assert.Contains("listed separately", after.Notes);
        Assert.All(pending.Items, i => Assert.DoesNotContain("Insufficient", i.Description)); // core banking's own words stay internal
    }

    [Fact]
    public async Task FAC_014_and_J_E_A_reversed_repayment_keeps_its_line_marked_with_a_linked_reversal_line_and_the_statement_adds_up()
    {
        var s = new StatementFeedHarness(nameof(FAC_014_and_J_E_A_reversed_repayment_keeps_its_line_marked_with_a_linked_reversal_line_and_the_statement_adds_up));
        s.H.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        var undone = s.H.Repay(300_000m, new DateOnly(2026, 10, 2));
        await s.H.ReadAsync();
        s.H.Sim.Undo(s.H.Loan.Id, undone.Id);
        await s.H.ReadAsync();

        var st = (await IssueAsync(s, "r-14", Disbursed, s.AsOfDay)).Data!;

        Assert.Equal(FacStatementBuilder.Issued, st.Outcome);
        var original = st.Lines.Single(l => l.CbsTransactionId == undone.Id && l.Category == "CASH_REPAYMENT");
        var reversal = st.Lines.Single(l => l.CbsTransactionId == undone.Id && l.Category == "REVERSAL");
        Assert.Equal("REVERSED", original.ReversalStatus);
        Assert.Equal("REVERSAL", reversal.ReversalStatus);
        Assert.Equal(undone.Id, reversal.ReversesCbsTransactionId);
        Assert.Equal("DEBIT", reversal.Effect);
        Assert.Equal(-original.PrincipalMovement, reversal.PrincipalMovement);
        Assert.Equal(s.H.Projections().Last().OutstandingPrincipal, st.Closing!.Principal);
    }

    [Fact]
    public async Task FAC_026_A_transaction_read_again_and_again_is_still_one_line_with_the_same_fingerprint()
    {
        var s = await RepaidAsync(nameof(FAC_026_A_transaction_read_again_and_again_is_still_one_line_with_the_same_fingerprint), (1_000_000m, new(2026, 10, 1)));
        var once = (await IssueAsync(s, "r-26a", Disbursed, s.AsOfDay)).Data!;
        await s.H.ReadAsync();
        await s.H.ReadAsync();

        var thrice = (await IssueAsync(s, "r-26b", Disbursed, s.AsOfDay)).Data!;

        Assert.Equal(once.Lines.Count, thrice.Lines.Count);
        Assert.Single(thrice.Lines, l => l.Category == "CASH_REPAYMENT");
        Assert.Equal(once.ContentHash, thrice.ContentHash);
    }

    // ── Historical opening balances (FAC-015, FAC-016, FAC-R009, OB-4, DOD-08) ───────────────────────

    [Fact]
    public async Task FAC_015_OB_4_and_DOD_08_A_certified_opening_balance_is_shown_and_must_agree_with_core_bankings_transactions()
    {
        var s = await RepaidAsync(nameof(FAC_015_OB_4_and_DOD_08_A_certified_opening_balance_is_shown_and_must_agree_with_core_bankings_transactions), (1_000_000m, new(2026, 10, 1)));
        var principalAfterFirst = s.H.Events().Single(e => e.CbsTypeId == 2).OutstandingAfter!.Value;
        var openingDay = new DateOnly(2026, 10, 2);
        s.Certifications.Views[s.H.Facility.Id] = new(OpeningBalanceCertificationState.Certified, openingDay, principalAfterFirst, 0m, 0m, 0m,
            new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc), "HIST-CERT-7");

        var summary = (await s.Feed().SummaryAsync(s.Ask())).Data!;
        var good = (await IssueAsync(s, "r-15a", openingDay, s.AsOfDay)).Data!;
        var tooEarly = await IssueAsync(s, "r-15b", Disbursed, s.AsOfDay);
        s.Certifications.Views[s.H.Facility.Id] = s.Certifications.Views[s.H.Facility.Id] with { Principal = principalAfterFirst + 1m };
        var disagrees = (await IssueAsync(s, "r-15c", openingDay, s.AsOfDay)).Data!;

        Assert.Equal("CERTIFIED", summary.OpeningBalance.Status);
        Assert.True(summary.OpeningBalance.Authoritative);
        Assert.Equal(principalAfterFirst, summary.OpeningBalance.Principal);
        Assert.Equal(FacStatementBuilder.Issued, good.Outcome);
        Assert.Equal("CERTIFIED_OPENING", good.OpeningBasis);
        Assert.Equal(principalAfterFirst, good.Opening!.Principal);
        Assert.Equal(PortalServicingRefusal.Invalid, tooEarly.Refusal);
        Assert.Equal(FacStatementBuilder.Withheld, disagrees.Outcome);
        Assert.Equal(FacStatementBuilder.WithheldNotReconciled, disagrees.WithheldCode);
    }

    [Fact]
    public async Task FAC_016_and_FAC_R009_An_opening_balance_under_certification_is_never_a_figure_and_withholds_every_statement()
    {
        var s = await RepaidAsync(nameof(FAC_016_and_FAC_R009_An_opening_balance_under_certification_is_never_a_figure_and_withholds_every_statement), (1_000_000m, new(2026, 10, 1)));
        s.Certifications.Views[s.H.Facility.Id] = new(OpeningBalanceCertificationState.UnderCertification, new DateOnly(2026, 10, 2), null, null, null, null, null, "HIST-9");

        var summary = (await s.Feed().SummaryAsync(s.Ask())).Data!;
        var st = (await IssueAsync(s, "r-16", new DateOnly(2026, 10, 2), s.AsOfDay)).Data!;
        var file = await s.Docs().RenderAsync((await s.Statements.GetByReferenceAsync(st.Reference!))!, s.H.Facility, FacDocumentFormat.Pdf, s.PortalActor);

        Assert.Equal("UNDER_CERTIFICATION", summary.OpeningBalance.Status);
        Assert.False(summary.OpeningBalance.Authoritative);
        Assert.Null(summary.OpeningBalance.Principal);
        Assert.False(summary.Authoritative);
        Assert.Equal(FacStatementBuilder.Withheld, st.Outcome);
        Assert.Equal(FacStatementBuilder.WithheldUnderCertification, st.WithheldCode);
        Assert.Null(st.Opening);
        Assert.Empty(st.Lines);
        Assert.Equal(PortalServicingRefusal.Invalid, file.Refusal); // a withheld statement has no file
    }

    // ── Documents (FAC-017, FAC-018, EXPORT) ─────────────────────────────────────────────────────────

    [Fact]
    public async Task FAC_017_and_MOD_6_The_PDF_statement_is_rendered_from_the_issued_figures_and_logged()
    {
        var s = await RepaidAsync(nameof(FAC_017_and_MOD_6_The_PDF_statement_is_rendered_from_the_issued_figures_and_logged), (1_000_000m, new(2026, 10, 1)));
        var st = (await IssueAsync(s, "r-17", Disbursed, s.AsOfDay)).Data!;
        var record = (await s.Statements.GetByReferenceAsync(st.Reference!))!;

        var pdf = (await s.Docs().RenderAsync(record, s.H.Facility, FacDocumentFormat.Pdf, s.PortalActor)).Data!;

        Assert.Equal("application/pdf", pdf.ContentType);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf.Content, 0, 4));
        Assert.Equal($"{st.Reference}.pdf", pdf.FileName);
        var log = await s.H.Db.FacDocumentAccessLog.Where(a => a.Action == FacStatementService.ActionDownload).SingleAsync();
        Assert.Equal(FacDocumentFormat.Pdf, log.Format);
        Assert.Equal(pdf.Content.LongLength, log.ByteCount);
        Assert.Equal(record.ProjectionVersion, log.ProjectionVersion);
    }

    [Fact]
    public async Task FAC_018_EXPORT_The_Excel_statement_carries_the_same_figures_as_numbers_with_masked_identifiers()
    {
        var s = await RepaidAsync(nameof(FAC_018_EXPORT_The_Excel_statement_carries_the_same_figures_as_numbers_with_masked_identifiers), (1_000_000m, new(2026, 10, 1)));
        var st = (await IssueAsync(s, "r-18", Disbursed, s.AsOfDay)).Data!;
        var record = (await s.Statements.GetByReferenceAsync(st.Reference!))!;

        var xlsx = (await s.Docs().RenderAsync(record, s.H.Facility, FacDocumentFormat.Excel, s.PortalActor)).Data!;

        using var wb = new XLWorkbook(new MemoryStream(xlsx.Content));
        var ws = wb.Worksheet("Statement");
        var cells = ws.CellsUsed().ToList();
        var balances = cells.Where(c => c.Address.ColumnNumber == 12 && c.DataType == XLDataType.Number).Select(c => c.GetValue<decimal>()).ToList();
        Assert.Equal(st.Lines.Select(l => l.RunningBalance), balances);
        Assert.DoesNotContain(cells, c => c.GetString().Contains(s.H.Loan.AccountNo));
        Assert.DoesNotContain(cells, c => c.GetString().Contains(s.FacId));
        Assert.Contains(cells, c => c.GetString() == st.Header.LoanAccountMasked);
        Assert.DoesNotContain(cells, c => c.HasFormula);
    }

    [Fact]
    public void EXPORT_Every_text_that_a_spreadsheet_could_read_as_a_formula_is_neutralised()
    {
        foreach (var bad in new[] { "=HYPERLINK(\"http://x\")", "+1+1", "-2+3", "@SUM(A1)", "\tcmd", "\rcmd" })
        {
            Assert.True(FacExportSafety.LooksLikeFormula(bad));
            Assert.StartsWith("'", FacExportSafety.ExcelText(bad));
        }
        Assert.Equal("Alliedsoft Limited", FacExportSafety.ExcelText("Alliedsoft Limited"));
        Assert.Equal("******6789", FacExportSafety.Mask("0123456789"));
    }

    [Fact]
    public async Task EXPORT_A_borrower_name_written_as_a_formula_reaches_the_spreadsheet_as_text()
    {
        var s = await RepaidAsync(nameof(EXPORT_A_borrower_name_written_as_a_formula_reaches_the_spreadsheet_as_text), (1_000_000m, new(2026, 10, 1)));
        typeof(CreditFacility).GetProperty(nameof(CreditFacility.BorrowerPartyName))!.SetValue(s.H.Facility, "=HYPERLINK(\"http://evil\",\"x\")");
        await s.H.Db.SaveChangesAsync();
        var st = (await IssueAsync(s, "r-ex", Disbursed, s.AsOfDay)).Data!;

        var xlsx = (await s.Docs().RenderAsync((await s.Statements.GetByReferenceAsync(st.Reference!))!, s.H.Facility, FacDocumentFormat.Excel, s.PortalActor)).Data!;

        using var wb = new XLWorkbook(new MemoryStream(xlsx.Content));
        var borrower = wb.Worksheet("Statement").CellsUsed().Single(c => c.GetString().Contains("HYPERLINK"));
        Assert.False(borrower.HasFormula);
        // Shown as text, never evaluated: either the apostrophe is kept, or Excel's own quote-prefix flag carries it.
        Assert.True(borrower.GetString().StartsWith("'") || borrower.Style.IncludeQuotePrefix, borrower.GetString());
    }

    // ── Reconciliation (FAC-019, FAC-027, RECON16, FAC-R010, DOD-07) ─────────────────────────────────

    [Fact]
    public async Task FAC_019_RECON16_FAC_R010_and_DOD_07_Opening_plus_movements_equals_closing_and_the_closing_agrees_with_core_banking()
    {
        var s = await RepaidAsync(nameof(FAC_019_RECON16_FAC_R010_and_DOD_07_Opening_plus_movements_equals_closing_and_the_closing_agrees_with_core_banking),
            (1_000_000m, new(2026, 10, 1)), (2_000_000m, new(2026, 10, 20)), (500_000m, new(2026, 11, 3)));

        var first = (await IssueAsync(s, "r-19a", Disbursed, new DateOnly(2026, 10, 14))).Data!;
        var second = (await IssueAsync(s, "r-19b", new DateOnly(2026, 10, 15), s.AsOfDay)).Data!;

        foreach (var st in new[] { first, second })
        {
            Assert.Equal(FacStatementBuilder.Issued, st.Outcome);
            Assert.All(st.Checks.Where(c => c.Blocking), c => Assert.True(c.Passed, c.Name));
            Assert.Equal(st.Closing!.Total, st.Opening!.Total + st.Lines.Sum(l => l.PrincipalMovement + l.InterestMovement + l.FeeMovement + l.PenaltyMovement));
            Assert.Equal(st.Closing.Total, st.Lines.Count == 0 ? st.Opening.Total : st.Lines[^1].RunningBalance);
        }
        Assert.Equal(first.Closing, second.Opening); // consecutive periods join up
        Assert.Contains(second.Checks, c => c.Name == FacStatementBuilder.CheckPrincipal && c.Passed);
        Assert.Equal(s.H.Projections().Last().OutstandingPrincipal, second.Closing!.Principal);

        // A row the CRMS holds that core banking does not: the closing no longer agrees, so no statement is issued.
        s.H.Db.LoanFinancialEvents.Add(LoanFinancialEvent.FromCoreBanking(s.H.Facility.Id, 999_999, 2, "repayment", LoanFinancialEventType.Repayment,
            100m, 100m, 0, 0, 0, 0, null, "NGN", new DateOnly(2026, 11, 4), null, null, null, null, RepaymentChannel.Teller, false, StatementFeedHarness.ReadAt, "t"));
        await s.H.Db.SaveChangesAsync();
        var off = (await IssueAsync(s, "r-19c", Disbursed, s.AsOfDay)).Data!;
        Assert.Equal(FacStatementBuilder.Withheld, off.Outcome);
        Assert.Equal(FacStatementBuilder.WithheldNotReconciled, off.WithheldCode);
        Assert.Equal(FacStatementBuilder.UnavailableMessage, off.WithheldReason);
        Assert.Null(off.Closing);
        Assert.Contains(off.Checks, c => c.Name == FacStatementBuilder.CheckPrincipal && !c.Passed && c.Detail is null); // no figures to the portal
        Assert.Equal(FacStatementOutcome.Withheld, (await s.Statements.GetByReferenceAsync(off.Reference!))!.Outcome);
    }

    [Fact]
    public async Task FAC_019_A_statement_cannot_run_past_the_day_core_banking_was_last_read()
    {
        var s = await RepaidAsync(nameof(FAC_019_A_statement_cannot_run_past_the_day_core_banking_was_last_read));

        var r = await IssueAsync(s, "r-19d", Disbursed, s.AsOfDay.AddDays(1));
        var backwards = await IssueAsync(s, "r-19e", s.AsOfDay, Disbursed);

        Assert.Equal(PortalServicingRefusal.Invalid, r.Refusal);
        Assert.Contains(s.AsOfDay.ToString("yyyy-MM-dd"), r.Message);
        Assert.Equal(PortalServicingRefusal.Invalid, backwards.Refusal);
    }

    [Fact]
    public async Task FAC_027_and_MOD_7_A_mismatch_is_shown_withholds_the_statement_and_is_listed_without_internal_detail()
    {
        var s = new StatementFeedHarness(nameof(FAC_027_and_MOD_7_A_mismatch_is_shown_withholds_the_statement_and_is_listed_without_internal_detail),
            recordedDrawn: 40_000_000m);
        await s.H.ReadAsync();

        var summary = (await s.Feed().SummaryAsync(s.Ask())).Data!;
        var st = (await IssueAsync(s, "r-27", Disbursed, s.AsOfDay)).Data!;
        var pending = (await s.Feed().PendingAsync(s.Ask())).Data!;

        Assert.Equal("MISMATCH", summary.Balance.ReconciliationStatus);
        Assert.False(summary.Authoritative);
        Assert.Equal(FacStatementBuilder.Withheld, st.Outcome);
        Assert.Equal(FacStatementBuilder.WithheldMismatch, st.WithheldCode);
        var items = pending.Items.Where(i => i.Kind == "RECONCILIATION").ToList();
        Assert.NotEmpty(items);
        var item = items[0];
        Assert.Equal("UNDER_REVIEW", item.Status);
        Assert.Null(item.Amount);
        Assert.DoesNotContain("40,000,000", item.Description);
    }

    // ── Access (FAC-020 to FAC-022, FAC-028, FAC-030, SEC16) ─────────────────────────────────────────

    [Fact]
    public async Task FAC_020_FAC_021_DOD_09_and_SEC16_Another_FACs_or_a_made_up_statement_is_not_found_and_the_refusal_is_logged()
    {
        var s = await RepaidAsync(nameof(FAC_020_FAC_021_DOD_09_and_SEC16_Another_FACs_or_a_made_up_statement_is_not_found_and_the_refusal_is_logged), (1_000_000m, new(2026, 10, 1)));
        var st = (await IssueAsync(s, "r-20", Disbursed, s.AsOfDay)).Data!;
        var intruder = Guid.NewGuid().ToString();
        var docs = s.Docs();

        var otherFac = await docs.PortalFindAsync(s.CaseRef, intruder, null, st.Reference!, FacDocumentFormat.Pdf, FacStatementService.ActionDownload, "x");
        var madeUp = await docs.PortalFindAsync(s.CaseRef, s.FacId, null, "STM-20261205-FFFFFFFFFF", FacDocumentFormat.Pdf, FacStatementService.ActionDownload, "x");
        var otherIssue = await docs.PortalIssueStatementAsync(s.CaseRef, s.Statement("r-20b", Disbursed, s.AsOfDay, intruder));
        var otherSummary = await s.Feed().SummaryAsync(s.Ask(intruder));
        var otherPortfolio = (await s.Feed().PortfolioAsync(new FacPortfolioQuery(intruder))).Data!;

        Assert.Equal(PortalServicingRefusal.NotFound, otherFac.Refusal);
        Assert.Equal(PortalServicingRefusal.NotFound, madeUp.Refusal);
        Assert.Equal(PortalServicingRefusal.NotFound, otherIssue.Refusal);
        Assert.Equal(PortalServicingRefusal.NotFound, otherSummary.Refusal);
        Assert.False(otherPortfolio.HasBookedFacility);
        var denied = await s.H.Db.FacDocumentAccessLog.Where(a => a.Outcome == FacDocumentAccessOutcome.Denied).ToListAsync();
        Assert.Equal(3, denied.Count);
        Assert.Contains(denied, d => d.FacId == intruder && d.Action == FacStatementService.ActionDownload);
    }

    [Fact]
    public async Task FAC_022_An_export_the_caller_may_not_have_is_refused_and_logged()
    {
        var s = await RepaidAsync(nameof(FAC_022_An_export_the_caller_may_not_have_is_refused_and_logged), (1_000_000m, new(2026, 10, 1)));
        var other = await s.SecondFacilityAsync("2027 Dry");
        var st = (await IssueAsync(s, "r-22", Disbursed, s.AsOfDay, cycle: s.H.Facility.Cycle)).Data!;

        // The FAC's own statement asked for through its other facility: not that facility's, so not found.
        var crossed = await s.Docs().PortalFindAsync(s.CaseRef, s.FacId, other.Cycle, st.Reference!, FacDocumentFormat.Excel, FacStatementService.ActionDownload, "x");
        var json = await s.Docs().RenderAsync((await s.Statements.GetByReferenceAsync(st.Reference!))!, s.H.Facility, FacDocumentFormat.Json, s.PortalActor);
        var unknownForStaff = await s.Staff().FileAsync("STM-NOPE", FacDocumentFormat.Pdf, Guid.NewGuid());

        Assert.Equal(PortalServicingRefusal.NotFound, crossed.Refusal);
        Assert.Equal(PortalServicingRefusal.Invalid, json.Refusal);
        Assert.Equal(PortalServicingRefusal.NotFound, unknownForStaff.Refusal);
        Assert.Equal(2, await s.H.Db.FacDocumentAccessLog.CountAsync(a => a.Outcome == FacDocumentAccessOutcome.Denied));
    }

    [Fact]
    public async Task FAC_028_and_FAC_R001_Producing_statements_and_documents_writes_no_financial_figure()
    {
        var s = await RepaidAsync(nameof(FAC_028_and_FAC_R001_Producing_statements_and_documents_writes_no_financial_figure), (1_000_000m, new(2026, 10, 1)));
        var events = await s.H.Db.LoanFinancialEvents.CountAsync();
        var projections = await s.H.Db.LoanBalanceProjections.CountAsync();
        var facilityVersion = s.H.Facility.Version;
        var portalEvents = await s.H.Db.ServicingPortalEvents.CountAsync();

        var st = (await IssueAsync(s, "r-28", Disbursed, s.AsOfDay)).Data!;
        await s.Docs().RenderAsync((await s.Statements.GetByReferenceAsync(st.Reference!))!, s.H.Facility, FacDocumentFormat.Pdf, s.PortalActor);
        await s.Docs().PortalIssueScheduleAsync(s.CaseRef, new FacScheduleDocumentRequest(s.FacId, "sched-28"));
        await s.Feed().PortfolioAsync(new FacPortfolioQuery(s.FacId));

        Assert.Equal(events, await s.H.Db.LoanFinancialEvents.CountAsync());
        Assert.Equal(projections, await s.H.Db.LoanBalanceProjections.CountAsync());
        Assert.Equal(facilityVersion, s.H.Facility.Version);
        Assert.Equal(portalEvents, await s.H.Db.ServicingPortalEvents.CountAsync());
    }

    [Fact]
    public async Task FAC_030_Every_issue_replay_download_and_refusal_is_in_the_access_log_with_who_what_and_which_snapshot()
    {
        var s = await RepaidAsync(nameof(FAC_030_Every_issue_replay_download_and_refusal_is_in_the_access_log_with_who_what_and_which_snapshot), (1_000_000m, new(2026, 10, 1)));
        var st = (await IssueAsync(s, "r-30", Disbursed, s.AsOfDay)).Data!;
        var record = (await s.Statements.GetByReferenceAsync(st.Reference!))!;
        s.Clock.Now = s.Clock.Now.AddSeconds(1);
        await s.Docs().ReplayStatementAsync(record, s.H.Facility, s.PortalActor);
        s.Clock.Now = s.Clock.Now.AddSeconds(1);
        await s.Docs().RenderAsync(record, s.H.Facility, FacDocumentFormat.Excel, s.PortalActor);
        s.Clock.Now = s.Clock.Now.AddSeconds(1);
        await s.Docs().PortalFindAsync(s.CaseRef, "intruder", null, st.Reference!, FacDocumentFormat.Pdf, FacStatementService.ActionDownload, "who");

        var log = await s.H.Db.FacDocumentAccessLog.OrderBy(a => a.At).ToListAsync();

        Assert.Equal([FacStatementService.ActionIssue, FacStatementService.ActionReplay, FacStatementService.ActionDownload, FacStatementService.ActionDownload],
            log.Select(a => a.Action));
        Assert.All(log.Take(3), a =>
        {
            Assert.Equal("fac-user-7", a.ActorId);
            Assert.Equal(s.FacId, a.FacId);
            Assert.Equal(st.Reference, a.StatementReference);
            Assert.Equal(record.ProjectionVersion, a.ProjectionVersion);
            Assert.Equal(FacDocumentAccessOutcome.Served, a.Outcome);
        });
        Assert.Equal(FacDocumentAccessOutcome.Denied, log[3].Outcome);
        Assert.Equal("fac-user-7", record.RequestedById);
        Assert.Equal(Disbursed, record.PeriodFrom);
        Assert.Equal(s.AsOfDay, record.PeriodTo);
        Assert.Equal(st.ContentHash, record.ContentHash);
        var panel = (await s.Staff().GetPanelAsync(s.H.Facility.Id))!;
        Assert.True(panel.Enabled);
        Assert.Equal(3, panel.Access.Count); // the intruder named no facility of this FAC, so its refusal is logged against none
        Assert.Single(panel.Documents);
    }

    // ── Large statements and replay (FAC-023, FAC-029) ───────────────────────────────────────────────

    [Fact]
    public async Task FAC_023_A_statement_longer_than_the_limit_is_refused_and_a_long_one_is_produced_in_bounded_time()
    {
        var s = new StatementFeedHarness(nameof(FAC_023_A_statement_longer_than_the_limit_is_refused_and_a_long_one_is_produced_in_bounded_time));
        for (var day = 0; day < 90; day++)
            for (var k = 0; k < 3; k++)
                s.H.Repay(1_000m, new DateOnly(2026, 9, 2).AddDays(day));
        await s.H.ReadAsync();
        s.Policy.Values[ServicingPolicyKeys.StatementMaxLines] = 100;

        var refused = await IssueAsync(s, "r-23a", Disbursed, s.AsOfDay);
        s.Policy.Values.Remove(ServicingPolicyKeys.StatementMaxLines);
        var watch = Stopwatch.StartNew();
        var st = (await IssueAsync(s, "r-23b", Disbursed, s.AsOfDay)).Data!;
        var record = (await s.Statements.GetByReferenceAsync(st.Reference!))!;
        var pdf = (await s.Docs().RenderAsync(record, s.H.Facility, FacDocumentFormat.Pdf, s.PortalActor)).Data!;
        var xlsx = (await s.Docs().RenderAsync(record, s.H.Facility, FacDocumentFormat.Excel, s.PortalActor)).Data!;
        watch.Stop();

        Assert.Equal(PortalServicingRefusal.Invalid, refused.Refusal);
        Assert.Contains("Choose a shorter period", refused.Message);
        Assert.True(st.Lines.Count > 270);
        Assert.Equal(FacStatementBuilder.Issued, st.Outcome);
        Assert.True(pdf.Content.Length > 0 && xlsx.Content.Length > 0);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task FAC_029_A_statement_read_again_after_the_loan_moved_on_gives_the_same_figures_and_fingerprint()
    {
        var s = await RepaidAsync(nameof(FAC_029_A_statement_read_again_after_the_loan_moved_on_gives_the_same_figures_and_fingerprint), (1_000_000m, new(2026, 10, 1)));
        var issued = (await IssueAsync(s, "r-29", Disbursed, new DateOnly(2026, 11, 30))).Data!;
        // The loan moves on: a later read finds a backdated repayment inside the statement's period.
        var later = s.Clock.Now.AddDays(1);
        s.H.Sim.UtcNow = () => later;
        s.Clock.Now = later.AddHours(1);
        s.H.Repay(2_000_000m, new DateOnly(2026, 11, 10));
        await s.H.ReadAsync();

        var record = (await s.Statements.GetByReferenceAsync(issued.Reference!))!;
        var replay = await s.Docs().ReplayStatementAsync(record, s.H.Facility, s.PortalActor);
        var again = (await IssueAsync(s, "r-29", Disbursed, new DateOnly(2026, 11, 30))).Data!; // the portal resends its request
        var fresh = (await IssueAsync(s, "r-29-new", Disbursed, new DateOnly(2026, 11, 30))).Data!;

        Assert.Equal(issued.ContentHash, replay.ContentHash);
        Assert.Equal(issued.Closing, replay.Closing);
        Assert.Equal(issued.Lines.Count, replay.Lines.Count);
        Assert.Contains(replay.Checks, c => c.Name == "REPLAY_MATCHES_ISSUED" && c.Passed);
        Assert.Equal(issued.Reference, again.Reference);
        Assert.Equal(issued.ContentHash, again.ContentHash);
        Assert.NotEqual(issued.ContentHash, fresh.ContentHash); // a new statement sees the new repayment
        Assert.Equal(issued.Lines.Count + 1, fresh.Lines.Count);
    }

    [Fact]
    public async Task FAC_029_The_same_portal_request_id_for_another_period_is_refused()
    {
        var s = await RepaidAsync(nameof(FAC_029_The_same_portal_request_id_for_another_period_is_refused));
        await IssueAsync(s, "r-dup", Disbursed, s.AsOfDay);

        var other = await IssueAsync(s, "r-dup", Disbursed, new DateOnly(2026, 11, 1));

        Assert.Equal(PortalServicingRefusal.Conflict, other.Refusal);
        Assert.Equal(1, await s.H.Db.FacStatements.CountAsync());
    }

    // ── Multi-currency and the switch (FAC-025, switch OFF) ──────────────────────────────────────────

    [Fact]
    public async Task FAC_025_and_MOD_1_Totals_are_per_currency_and_never_added_across_currencies()
    {
        var s = await RepaidAsync(nameof(FAC_025_and_MOD_1_Totals_are_per_currency_and_never_added_across_currencies), (1_000_000m, new(2026, 10, 1)));
        await s.SecondFacilityAsync("2027 Dry", currency: "USD", principal: 20_000m);

        var p = (await s.Feed().PortfolioAsync(new FacPortfolioQuery(s.FacId))).Data!;

        Assert.Equal(["NGN", "USD"], p.Totals.Select(t => t.Currency));
        Assert.All(p.Totals, t => Assert.Equal(1, t.Facilities));
        Assert.Equal(20_000m, p.Totals.Single(t => t.Currency == "USD").ApprovedLimits);
        Assert.Equal(s.H.Facility.FacilityLimit, p.Totals.Single(t => t.Currency == "NGN").ApprovedLimits);
        var usdOnly = (await s.Feed().PortfolioAsync(new FacPortfolioQuery(s.FacId, Currency: "USD"))).Data!;
        Assert.Equal("USD", Assert.Single(usdOnly.Facilities).Currency);
    }

    [Fact]
    public async Task With_the_switch_off_the_dashboard_answers_not_enabled_and_the_staff_panel_is_hidden()
    {
        var s = await RepaidAsync(nameof(With_the_switch_off_the_dashboard_answers_not_enabled_and_the_staff_panel_is_hidden));
        s.H.Switches.On.Remove(FinancialSwitchNames.FacLoanStatementsEnabled);

        var portfolio = await s.Feed().PortfolioAsync(new FacPortfolioQuery(s.FacId));
        var summary = await s.Feed().SummaryAsync(s.Ask());
        var statement = await IssueAsync(s, "r-off", Disbursed, s.AsOfDay);
        var panel = (await s.Staff().GetPanelAsync(s.H.Facility.Id))!;
        var staffIssue = await s.Staff().IssueStatementAsync(s.H.Facility.Id, Disbursed, s.AsOfDay, Guid.NewGuid(), "Officer");

        Assert.Equal(PortalServicingRefusal.NotEnabled, portfolio.Refusal);
        Assert.Equal(PortalServicingRefusal.NotEnabled, summary.Refusal);
        Assert.Equal(PortalServicingRefusal.NotEnabled, statement.Refusal);
        Assert.False(panel.Enabled);
        Assert.Equal(PortalServicingRefusal.NotEnabled, staffIssue.Refusal);
        Assert.Equal(0, await s.H.Db.FacStatements.CountAsync());
    }

    [Fact]
    public async Task Staff_see_the_same_statement_with_the_reasons_behind_each_check()
    {
        var s = await RepaidAsync(nameof(Staff_see_the_same_statement_with_the_reasons_behind_each_check), (1_000_000m, new(2026, 10, 1)));

        var portal = (await IssueAsync(s, "r-st", Disbursed, s.AsOfDay)).Data!;
        var staff = (await s.Staff().IssueStatementAsync(s.H.Facility.Id, Disbursed, s.AsOfDay, Guid.NewGuid(), "Officer")).Data!;
        var file = await s.Staff().FileAsync(staff.Reference!, FacDocumentFormat.Pdf, Guid.NewGuid());

        Assert.Equal(portal.ContentHash, staff.ContentHash);
        Assert.All(portal.Checks, c => Assert.Null(c.Detail));
        Assert.All(staff.Checks, c => Assert.NotNull(c.Detail));
        Assert.NotNull(file.Data);
        Assert.Equal(FacStatementAudience.Staff, (await s.Statements.GetByReferenceAsync(staff.Reference!))!.Audience);
    }
}
