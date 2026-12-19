using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Tests.Aggregates.Servicing;

/// <summary>
/// CRMS-LR-020 activation control and CRMS-LR-018 §20: a financial switch starts off, changes only
/// through a request and a second person's approval, never by self-approval, and applies only to the
/// environment, programmes and products it was approved for (UAT-033/034/035, INT-018/025/026).
/// </summary>
public class FinancialSwitchTests
{
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();
    private static readonly string[] Admin = [Roles.SystemAdmin];
    private static readonly string[] Risk = [Roles.RiskManager];

    private static FinancialSwitch NewSwitch() =>
        FinancialSwitch.Register(FinancialSwitchNames.CashRepaymentPostingEnabled, "Cash posting", "Turn it off.");

    private static FinancialSwitch RequestedOn(string? programmes = null, string? products = null)
    {
        var sw = NewSwitch();
        Assert.True(sw.RequestChange(true, "UAT", programmes, products, "BOA-REL-001", "Pilot", Maker, "Maker", Admin).IsSuccess);
        return sw;
    }

    [Fact]
    public void Registered_switch_is_off_everywhere_and_has_a_history_row()
    {
        var sw = NewSwitch();
        Assert.False(sw.IsOn);
        Assert.False(sw.AppliesTo("UAT", "RHSHF", null));
        Assert.Single(sw.Changes);
        Assert.Equal(FinancialSwitchChangeAction.Registered, sw.Changes.Single().Action);
    }

    [Fact]
    public void Request_alone_changes_nothing()
    {
        var sw = RequestedOn();
        Assert.False(sw.IsOn);
        Assert.True(sw.HasPendingChange);
        Assert.False(sw.AppliesTo("UAT", null, null));
    }

    [Fact]
    public void Second_person_with_checker_role_turns_it_on_and_both_steps_are_recorded()
    {
        var sw = RequestedOn();
        var result = sw.Approve(Checker, "Checker", Risk);

        Assert.True(result.IsSuccess);
        Assert.True(sw.IsOn);
        Assert.Equal("UAT", sw.Environment);
        Assert.Equal("BOA-REL-001", sw.ApprovalReference);
        Assert.Equal(Checker, sw.ActivatedByUserId);
        Assert.NotNull(sw.ActivatedAt);
        Assert.False(sw.HasPendingChange);
        Assert.Equal(
            [FinancialSwitchChangeAction.Registered, FinancialSwitchChangeAction.Requested, FinancialSwitchChangeAction.Approved],
            sw.Changes.Select(c => c.Action));
        Assert.Equal(Maker, sw.Changes.Last().RequestedByUserId);
    }

    [Fact]
    public void Requester_cannot_approve_their_own_request_even_as_admin()
    {
        var sw = RequestedOn();
        var result = sw.Approve(Maker, "Maker", Admin);
        Assert.True(result.IsFailure);
        Assert.False(sw.IsOn);
        Assert.True(sw.HasPendingChange);
    }

    [Theory]
    [InlineData(Roles.CreditOfficer)]
    [InlineData(Roles.LoanOfficer)]
    [InlineData(Roles.Auditor)]
    public void Approver_without_a_checker_role_is_refused(string role)
    {
        var sw = RequestedOn();
        Assert.True(sw.Approve(Checker, "Someone", [role]).IsFailure);
        Assert.False(sw.IsOn);
    }

    [Fact]
    public void Request_needs_a_checker_role_a_reason_and_to_turn_on_an_approval_reference()
    {
        var sw = NewSwitch();
        Assert.True(sw.RequestChange(true, "UAT", null, null, "REF", "Why", Maker, "M", [Roles.CreditOfficer]).IsFailure);
        Assert.True(sw.RequestChange(true, "UAT", null, null, "REF", " ", Maker, "M", Admin).IsFailure);
        Assert.True(sw.RequestChange(true, "UAT", null, null, null, "Why", Maker, "M", Admin).IsFailure);
        Assert.False(sw.HasPendingChange);
    }

    [Fact]
    public void Only_one_request_may_be_open()
    {
        var sw = RequestedOn();
        Assert.True(sw.RequestChange(true, "UAT", "CPF", null, "REF", "Again", Checker, "C", Risk).IsFailure);
    }

    [Fact]
    public void Approval_of_a_request_that_changed_since_it_was_shown_is_refused()
    {
        var sw = RequestedOn();
        var shown = sw.Revision;
        Assert.True(sw.Withdraw(Maker, "Maker").IsSuccess);
        Assert.True(sw.RequestChange(true, "UAT", "CPF", null, "REF-2", "Different", Maker, "Maker", Admin).IsSuccess);

        Assert.True(sw.Approve(Checker, "Checker", Risk, expectedRevision: shown).IsFailure);
        Assert.True(sw.Approve(Checker, "Checker", Risk, expectedRevision: sw.Revision).IsSuccess);
    }

    [Fact]
    public void Scoped_pilot_applies_only_to_its_programme_and_never_to_an_unnamed_one()
    {
        var sw = RequestedOn(programmes: "rhshf");
        sw.Approve(Checker, "Checker", Risk);

        Assert.Equal("RHSHF", sw.ProgrammeScope);
        Assert.True(sw.AppliesTo("UAT", "RHSHF", null));
        Assert.True(sw.AppliesTo("uat", "rhshf", "7"));
        Assert.False(sw.AppliesTo("UAT", "CPF", null));
        Assert.False(sw.AppliesTo("UAT", null, null));
    }

    [Fact]
    public void A_programme_scope_matches_by_the_canonical_switch_code_however_the_case_spells_it()
    {
        var sw = RequestedOn(programmes: "RH-SHF-DRY-2026, namp");
        sw.Approve(Checker, "Checker", Risk);

        Assert.Equal("NAMP,RHSHF", sw.ProgrammeScope);
        Assert.True(sw.AppliesTo("UAT", "RH-SHF-DRY-2026", null));
        Assert.True(sw.AppliesTo("UAT", "RHSHF", null));
        Assert.True(sw.AppliesTo("UAT", "rh-shf-wet-2027", null));
        Assert.True(sw.AppliesTo("UAT", "NAMP", null));
        Assert.False(sw.AppliesTo("UAT", "CORPORATE", null));
        Assert.Equal("RHSHF", SwitchProgrammes.Of(CRMS.Domain.Enums.FacilityTrack.Rhshf, "RH-SHF-DRY-2026"));
        Assert.Equal("CORPORATE", SwitchProgrammes.Of(CRMS.Domain.Enums.FacilityTrack.Corporate, null));
        Assert.Equal("CPF", SwitchProgrammes.Canonical("cpf"));
    }

    [Fact]
    public void Product_scope_limits_within_the_programme()
    {
        var sw = RequestedOn(programmes: "RHSHF", products: "12, 7,12");
        sw.Approve(Checker, "Checker", Risk);

        Assert.Equal("12,7", sw.ProductScope);
        Assert.True(sw.AppliesTo("UAT", "RHSHF", "7"));
        Assert.False(sw.AppliesTo("UAT", "RHSHF", "8"));
        Assert.False(sw.AppliesTo("UAT", "RHSHF", null));
    }

    [Fact]
    public void Switch_approved_for_one_environment_is_off_in_another()
    {
        var sw = RequestedOn();
        sw.Approve(Checker, "Checker", Risk);
        Assert.True(sw.AppliesTo("UAT", null, null));
        Assert.False(sw.AppliesTo("Production", null, null));
    }

    [Fact]
    public void Turning_off_also_takes_two_people_and_clears_the_scope()
    {
        var sw = RequestedOn(programmes: "RHSHF");
        sw.Approve(Checker, "Checker", Risk);

        Assert.True(sw.RequestChange(false, "UAT", null, null, null, "Incident 42", Checker, "Checker", Risk).IsSuccess);
        Assert.True(sw.IsOn);
        Assert.True(sw.Approve(Checker, "Checker", Risk).IsFailure);
        Assert.True(sw.Approve(Maker, "Maker", Admin).IsSuccess);

        Assert.False(sw.IsOn);
        Assert.Null(sw.ProgrammeScope);
        Assert.Equal(Maker, sw.DeactivatedByUserId);
        Assert.False(sw.AppliesTo("UAT", "RHSHF", null));
    }

    [Fact]
    public void Reject_and_withdraw_leave_the_state_and_add_history()
    {
        var sw = RequestedOn();
        Assert.True(sw.Withdraw(Checker, "Checker").IsFailure);
        Assert.True(sw.Reject(Maker, "Maker", Admin, "No").IsFailure);
        Assert.True(sw.Reject(Checker, "Checker", Risk, "Not yet").IsSuccess);
        Assert.False(sw.IsOn);
        Assert.False(sw.HasPendingChange);
        Assert.Equal(FinancialSwitchChangeAction.Rejected, sw.Changes.Last().Action);

        sw.RequestChange(true, "UAT", null, null, "REF", "Again", Maker, "Maker", Admin);
        Assert.True(sw.Withdraw(Maker, "Maker").IsSuccess);
        Assert.Equal(FinancialSwitchChangeAction.Withdrawn, sw.Changes.Last().Action);
    }

    [Fact]
    public void Every_change_moves_the_revision_and_history_rows_carry_it()
    {
        var sw = RequestedOn();
        sw.Approve(Checker, "Checker", Risk);
        Assert.Equal(3, sw.Revision);
        Assert.Equal([1, 2, 3], sw.Changes.Select(c => c.Revision));
    }

    [Fact]
    public void All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure()
    {
        // The twelve repayment-module and servicing switches, the eleven booking, estimate and core
        // banking fact corrections that were configuration flags before (CRMSQA#6-#9), the Farmer 360
        // check at booking, the money approval engine (CRMSQA#16), product versions (CRMSQA#6, LR-002),
        // the two schedule switches (CRMSQA#8), the seven portal-contract and webhook-security switches (CRMSQA#10)
        // the six loan-booking switches (CRMSQA#7, CRMS-LR-003), the two posting switches (CRMSQA#17), the three
        // warehouse receipt and commodity valuation switches (CRMSQA#12), the three cash repayment switches (CRMSQA#14)
        // the FAC dashboard and statements switch (CRMSQA#20) and the RH-SHF loan recommendations switch (CRMSQA#25).
        Assert.Equal(52, FinancialSwitchNames.All.Count);
        Assert.Equal(52, FinancialSwitchNames.All.Select(d => d.Name).Distinct().Count());
        Assert.All(FinancialSwitchNames.All, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Label));
            Assert.False(string.IsNullOrWhiteSpace(d.Description));
            Assert.False(string.IsNullOrWhiteSpace(d.DeactivationProcedure));
        });
    }

    [Theory]
    [InlineData(FinancialSwitchNames.RhshfBookOnAcceptedOfferTerms, FinancialSwitchNames.Groups.BookingCorrections)]
    [InlineData(FinancialSwitchNames.CorporateConditionsPrecedentGate, FinancialSwitchNames.Groups.BookingCorrections)]
    [InlineData(FinancialSwitchNames.ClaimStageBeforeBooking, FinancialSwitchNames.Groups.BookingCorrections)]
    [InlineData(FinancialSwitchNames.PerPeriodEstimateRate, FinancialSwitchNames.Groups.EstimateCorrections)]
    [InlineData(FinancialSwitchNames.CoreBankingScheduleDownload, FinancialSwitchNames.Groups.EstimateCorrections)]
    [InlineData(FinancialSwitchNames.StoredKfsDownload, FinancialSwitchNames.Groups.EstimateCorrections)]
    [InlineData(FinancialSwitchNames.NampPortalInstalmentAsLetter, FinancialSwitchNames.Groups.EstimateCorrections)]
    [InlineData(FinancialSwitchNames.NampRequireInterestRate, FinancialSwitchNames.Groups.EstimateCorrections)]
    [InlineData(FinancialSwitchNames.ProductMethodWording, FinancialSwitchNames.Groups.EstimateCorrections)]
    [InlineData(FinancialSwitchNames.ExposureOverdueFromCoreBanking, FinancialSwitchNames.Groups.CoreBankingFacts)]
    [InlineData(FinancialSwitchNames.RhshfCoreBankingDisbursementDate, FinancialSwitchNames.Groups.CoreBankingFacts)]
    [InlineData(FinancialSwitchNames.ServicingPortalEventsEnabled, FinancialSwitchNames.Groups.Servicing)]
    [InlineData(FinancialSwitchNames.ServicingReadBackEnabled, FinancialSwitchNames.Groups.Servicing)]
    [InlineData(FinancialSwitchNames.ServicingReconciliationEnabled, FinancialSwitchNames.Groups.Servicing)]
    public void Each_former_flag_is_a_switch_under_its_heading(string name, string group)
    {
        Assert.Equal(group, FinancialSwitchNames.Find(name)?.Group);
    }

    [Fact]
    public void The_former_flags_and_the_exposure_check_are_environment_wide_and_the_rest_may_be_scoped()
    {
        // These are read with no programme or product, so a scope would show On and read Off.
        string[] wide =
        [
            FinancialSwitchNames.RhshfBookOnAcceptedOfferTerms, FinancialSwitchNames.CorporateConditionsPrecedentGate,
            FinancialSwitchNames.ClaimStageBeforeBooking, FinancialSwitchNames.FacilityExposureCheckAtBooking,
            FinancialSwitchNames.PerPeriodEstimateRate, FinancialSwitchNames.CoreBankingScheduleDownload,
            FinancialSwitchNames.StoredKfsDownload, FinancialSwitchNames.NampPortalInstalmentAsLetter,
            FinancialSwitchNames.NampRequireInterestRate, FinancialSwitchNames.ProductMethodWording,
            FinancialSwitchNames.ExposureOverdueFromCoreBanking, FinancialSwitchNames.RhshfCoreBankingDisbursementDate,
            FinancialSwitchNames.IndicativePreviewMarking,
            FinancialSwitchNames.PortalInboundRequestSigning, FinancialSwitchNames.PortalInboundLimits,
            FinancialSwitchNames.WebhookSigningKeyRotation, FinancialSwitchNames.WebhookV1SignatureRetired,
            FinancialSwitchNames.RhshfOfferBelowEop, FinancialSwitchNames.RhshfLoanRecommendations, FinancialSwitchNames.FacilityBookingReconciliation, FinancialSwitchNames.FacilityBookingReadinessGate,
            FinancialSwitchNames.CashCollectionAccountRoute,
            // CRMS-LR-017: the portfolio is read whole, and the portal feed before any facility is checked.
            FinancialSwitchNames.PortfolioFinancialReportingEnabled,
        ];
        Assert.Equal(wide.OrderBy(n => n), FinancialSwitchNames.All.Where(d => d.EnvironmentWide).Select(d => d.Name).OrderBy(n => n));
        Assert.Equal(FinancialSwitchNames.Groups.BookingCorrections, FinancialSwitchNames.Find(FinancialSwitchNames.FacilityExposureCheckAtBooking)?.Group);
        // Schedule versions are read per programme and product, so they may be piloted on one.
        Assert.False(FinancialSwitchNames.Find(FinancialSwitchNames.ScheduleVersionsEnabled)!.EnvironmentWide);
        Assert.Equal(FinancialSwitchNames.Groups.Schedules, FinancialSwitchNames.Find(FinancialSwitchNames.ScheduleVersionsEnabled)?.Group);
    }
}
