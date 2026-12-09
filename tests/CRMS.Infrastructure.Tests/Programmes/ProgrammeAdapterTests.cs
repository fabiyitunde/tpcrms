using CRMS.Application.Programmes;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Programmes;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using static CRMS.Infrastructure.Tests.Programmes.CpfHarness;

namespace CRMS.Infrastructure.Tests.Programmes;

/// <summary>
/// CRMS-LR-019 slice A, Cooperative Production Financing, and the adapter contract it shares with NAPEIFP (ADP-001 to ADP-030 where they
/// are CPF's or shared, CPF-001 to CPF-010, A19-*). End to end over the in-memory database, the real approval engine and LR-003 booking,
/// and the CRMS's own FineractDirectService against the core banking simulator.
/// </summary>
public class ProgrammeAdapterTests
{
    private static async Task<(CpfHarness H, Guid App)> ReceivedAsync(string name, string model = "Cooperative")
    {
        var h = new CpfHarness(name);
        var app = await h.ReceivedAsync(model);
        return (h, app);
    }

    private static async Task<(CpfHarness H, Guid App, ProgrammeFacilityMapping Mapping)> BookedAsync(string name)
    {
        var (h, app) = await ReceivedAsync(name);
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));
        await h.BookingApprovedAsync(mapping.Id);
        var booked = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(booked.IsSuccess, booked.Error);
        return (h, app, (await h.MappingsAsync(app)).Single());
    }

    // ── The contract ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A19_IFACE_DOD_02_one_contract_describes_CPF_NAPEIFP_and_RHSHF_and_routes_only_the_programmes_through_it()
    {
        var h = new CpfHarness(nameof(A19_IFACE_DOD_02_one_contract_describes_CPF_NAPEIFP_and_RHSHF_and_routes_only_the_programmes_through_it));
        await h.SeedAsync();
        await h.Read(db =>
        {
            var registry = h.Registry(db);
            var cpf = Assert.IsType<CpfFinancingAdapter>(registry.ForTrack(FacilityTrack.Cpf));
            // Every part of the contract the issue names: borrower, policy, mapping, repayment contract, validation.
            Assert.IsAssignableFrom<IProgrammeBorrowerResolver>(cpf);
            Assert.IsAssignableFrom<IProgrammeProductPolicyProvider>(cpf);
            Assert.IsAssignableFrom<IProgrammeFacilityMapper>(cpf);
            Assert.IsAssignableFrom<IProgrammeRepaymentContractMapper>(cpf);
            Assert.IsAssignableFrom<IProgrammeIntegrationValidator>(cpf);
            Assert.Equal((SwitchProgrammes.Cpf, FacilityTrack.Cpf, FinancialSwitchNames.CpfRepaymentAdapterEnabled, true),
                (cpf.Identity.ProgrammeCode, cpf.Identity.Track, cpf.Identity.SwitchName, cpf.Identity.RoutesThroughAdapter));
            Assert.Same(cpf, registry.ForProgramme("CPF-ONION-2027"));
            // RH-SHF is described by the contract and never routed through it: its own paths are untouched.
            var rhshf = Assert.IsType<RhshfFinancingAdapter>(registry.ForProgramme("RH-SHF-DRY-2026"));
            Assert.False(rhshf.Identity.RoutesThroughAdapter);
            Assert.Null(registry.ForTrack(FacilityTrack.Rhshf));
            Assert.Null(registry.ForTrack(FacilityTrack.Corporate));
            Assert.Null(registry.ForTrack(FacilityTrack.Namp));
            // NAPEIFP (slice B) plugs into the same contract on its own track; NAMP is not reused for it.
            var nap = Assert.IsType<NapeifpFinancingAdapter>(registry.ForProgramme("NAPEIFP-SOLAR-2027"));
            Assert.Same(nap, registry.ForTrack(FacilityTrack.Napeifp));
            Assert.IsAssignableFrom<IProgrammeFinancingAdapter>(nap);
            Assert.Equal((SwitchProgrammes.Napeifp, FacilityTrack.Napeifp, FinancialSwitchNames.NapeifpRepaymentAdapterEnabled, true),
                (nap.Identity.ProgrammeCode, nap.Identity.Track, nap.Identity.SwitchName, nap.Identity.RoutesThroughAdapter));
            Assert.NotSame(nap, registry.ForTrack(FacilityTrack.Namp));
            return Task.FromResult(0);
        });
    }

    // ── Participants (CPF-001, CPF-002, A19-COOP, A19-NOLOAN) ────────────────────────────────

    [Fact]
    public async Task ADP_001_CPF_001_A19_COOP_A19_CANON_a_cooperative_is_mapped_to_its_registration_record_once_and_names_are_never_keys()
    {
        var h = new CpfHarness(nameof(ADP_001_CPF_001_A19_COOP_A19_CANON_a_cooperative_is_mapped_to_its_registration_record_once_and_names_are_never_keys));
        await h.SeedAsync();

        var created = await h.Run(s => s.ReceiveParticipantAsync(Cooperative()));
        var again = await h.Run(s => s.ReceiveParticipantAsync(Cooperative()));
        var sameVersionChanged = await h.Run(s => s.ReceiveParticipantAsync(Cooperative() with { Name = "Kano Onion Growers Coop (renamed)" }));
        var newVersion = await h.Run(s => s.ReceiveParticipantAsync(Cooperative(2) with { Name = "Kano Onion Growers Coop (renamed)" }));
        var otherIdSameRecord = await h.Run(s => s.ReceiveParticipantAsync(Cooperative(id: "COOP-9999", registration: "rc 778-899")));
        var sameNameOtherRecord = await h.Run(s => s.ReceiveParticipantAsync(Cooperative(id: "COOP-8888", registration: "RC-111222")));

        Assert.Equal("Created", created.Data!.Outcome);
        Assert.True(again.Data!.Duplicate);
        Assert.Equal(created.Data.Id, again.Data.Id);
        Assert.False(sameVersionChanged.IsSuccess);
        Assert.Contains("Send a new version", sameVersionChanged.Error);
        Assert.Equal("Updated", newVersion.Data!.Outcome);
        Assert.False(otherIdSameRecord.IsSuccess);
        Assert.Contains("already mapped", otherIdSameRecord.Error);
        Assert.True(sameNameOtherRecord.IsSuccess, sameNameOtherRecord.Error);
        var coops = await h.Read(db => db.ProgrammeParticipants.Where(p => p.ParticipantType == ProgrammeParticipantType.Cooperative).ToListAsync());
        Assert.Equal(2, coops.Count);
        var coop = coops.Single(p => p.SourceParticipantId == CoopId);
        Assert.Equal(("CPF", "RC778899", "CAC", 2), (coop.ProgrammeCode, coop.RegistrationNumber, coop.RegistrationAuthority, coop.SourceVersion));
    }

    [Fact]
    public async Task ADP_002_A19_NOLOAN_CPF_002_a_member_without_an_authorised_facility_has_no_loan()
    {
        var (h, app, _) = await BookedAsync(nameof(ADP_002_A19_NOLOAN_CPF_002_a_member_without_an_authorised_facility_has_no_loan));
        var notEligible = await h.Run(s => s.ReceiveParticipantAsync(Member("MBR-3", "0200000013", "NOT_ELIGIBLE") with { EligibilityReason = "No farm plot" }));
        Assert.True(notEligible.IsSuccess, notEligible.Error);

        // Members kept with their eligibility (CPF-002), and never a borrower: the only facility and loan are the cooperative's.
        var members = await h.Read(db => db.ProgrammeParticipants.Where(p => p.ParticipantType == ProgrammeParticipantType.CooperativeMember).ToListAsync());
        Assert.Equal(3, members.Count);
        Assert.Equal(ProgrammeEligibilityStatus.NotEligible, members.Single(m => m.SourceParticipantId == "MBR-3").Eligibility);
        var facility = Assert.Single(await h.FacilitiesAsync());
        Assert.Equal(FacilityBorrowerType.Cooperative, facility.BorrowerType);
        Assert.Empty(h.Sim.LoansOfClient(h.Member1Client.Id));
        Assert.Empty(h.Sim.LoansOfClient(h.Member2Client.Id));
        Assert.DoesNotContain(await h.MappingsAsync(app), m => m.LegalBorrowerType == FacilityBorrowerType.CooperativeMember);
        var adapter = await h.Read(db => Task.FromResult(h.Registry(db).ForTrack(FacilityTrack.Cpf)!));
        Assert.True(adapter.LegalBorrowerType(members[0], ProgrammeBorrowerModel.Cooperative).IsFailure);
    }

    // ── The approved structure (CPF-003, CPF-008, DOD-03) ────────────────────────────────────

    [Fact]
    public async Task ADP_003_CPF_008_DOD_03_the_member_structure_books_each_members_own_loan_linked_to_the_cooperatives_line()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_003_CPF_008_DOD_03_the_member_structure_books_each_members_own_loan_linked_to_the_cooperatives_line), "Member");
        await h.ApprovedAsync(app, "Member");

        var mappings = await h.MappingsAsync(app);
        var line = Assert.Single(mappings, m => m.IsUmbrella);
        Assert.Equal((ProgrammeFacilityMappingStatus.Umbrella, FacilityBorrowerType.Cooperative, 3_000_000m), (line.Status, line.LegalBorrowerType, line.Amount));
        var members = mappings.Where(m => !m.IsUmbrella).ToList();
        Assert.Equal(2, members.Count);
        Assert.All(members, m => Assert.Equal((FacilityBorrowerType.CooperativeMember, line.Id, 1_500_000m), (m.LegalBorrowerType, m.ParentMappingId!.Value, m.Amount)));

        // The cooperative's line is never booked itself.
        var lineBooking = await h.Book(b => b.RaiseBookingRequestAsync(line.Id, Officer, Name(Officer)));
        Assert.False(lineBooking.IsSuccess);

        var first = members.Single(m => m.ParticipantSourceId == Member1);
        await h.BookingApprovedAsync(first.Id);
        var booked = await h.Book(b => b.BookAsync(first.Id, Officer, Name(Officer)));
        Assert.True(booked.IsSuccess, booked.Error);
        var facility = Assert.Single(await h.FacilitiesAsync());
        Assert.Equal((FacilityBorrowerType.CooperativeMember, Member1, 1_500_000m), (facility.BorrowerType, facility.BorrowerPartyId, facility.ApprovedAmount));
        Assert.Single(h.Sim.LoansOfClient(h.Member1Client.Id));
        Assert.Empty(h.Sim.LoansOfClient(h.CoopClient.Id));
    }

    [Fact]
    public async Task ADP_003_CPF_003_under_both_structures_the_cooperative_borrows_only_what_is_not_allocated_to_members()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_003_CPF_003_under_both_structures_the_cooperative_borrows_only_what_is_not_allocated_to_members), "Both");
        await h.ApprovedAsync(app, "Both");

        var mappings = await h.MappingsAsync(app);
        Assert.Single(mappings, m => m.IsUmbrella);
        var own = Assert.Single(mappings, m => !m.IsUmbrella && m.LegalBorrowerType == FacilityBorrowerType.Cooperative);
        Assert.Equal(1_000_000m, own.Amount);
        Assert.Equal(2, mappings.Count(m => m.LegalBorrowerType == FacilityBorrowerType.CooperativeMember));
        Assert.Equal(3_000_000m, mappings.Where(m => !m.IsUmbrella).Sum(m => m.Amount));
    }

    // ── The credit decision (CPF-004, ADP-022, DOD-10) ───────────────────────────────────────

    [Fact]
    public async Task CPF_004_the_credit_decision_goes_through_the_approval_engine_and_reuses_a_named_assessment_only_for_the_same_company()
    {
        var (h, app) = await ReceivedAsync(nameof(CPF_004_the_credit_decision_goes_through_the_approval_engine_and_reuses_a_named_assessment_only_for_the_same_company));
        var proposal = await h.ProposalAsync("Cooperative");
        var credit = FacilityTestCases.CorporateDisbursed(null, "", 5_000_000m);
        FacilityTestCases.Set(credit, "RegistrationNumber", "RC-000001");
        var unknown = Guid.NewGuid();
        await h.Read(async db => { db.LoanApplications.Add(credit); await db.SaveChangesAsync(); return 0; });

        var missing = await h.Run(s => s.RaiseCreditApprovalAsync(app, proposal with { CreditApplicationId = unknown }, Credit, Name(Credit)));
        var otherCompany = await h.Run(s => s.RaiseCreditApprovalAsync(app, proposal with { CreditApplicationId = credit.Id }, Credit, Name(Credit)));
        Assert.Contains("does not exist", missing.Error);
        Assert.Contains("different company", otherCompany.Error);

        await h.Read(async db =>
        {
            var c = await db.LoanApplications.SingleAsync(x => x.Id == credit.Id);
            FacilityTestCases.Set(c, "RegistrationNumber", CoopRegistration);
            await db.SaveChangesAsync();
            return 0;
        });
        var raised = await h.Run(s => s.RaiseCreditApprovalAsync(app, proposal with { CreditApplicationId = credit.Id }, Credit, Name(Credit)));
        Assert.True(raised.IsSuccess, raised.Error);
        Assert.Equal(("CreditPendingApproval", credit.Id), (raised.Data!.Status, raised.Data.CreditApplicationId!.Value));
        var approval = await h.Read(db => new Infrastructure.Persistence.Repositories.ApprovalRepository(db).ReadRequestAsync(raised.Data.CreditApprovalRequestId!.Value));
        Assert.Equal((ApprovalActionType.ProgrammeCreditApproval, app, "CPF-ONION-2027"), (approval!.ActionType, approval.FacilityId, approval.Programme));
        Assert.Equal([ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker], approval.RequiredStages);
    }

    [Fact]
    public async Task CPF_003_C19_1_the_banks_legal_borrower_setting_and_the_policy_must_agree_before_any_decision()
    {
        var (h, app) = await ReceivedAsync(nameof(CPF_003_C19_1_the_banks_legal_borrower_setting_and_the_policy_must_agree_before_any_decision));
        h.CpfBorrowerSetting = "Member";

        var raised = await h.Run(s => s.RaiseCreditApprovalAsync(app, h.ProposalAsync("Cooperative").Result, Credit, Name(Credit)));

        Assert.False(raised.IsSuccess);
        Assert.Contains("must agree", raised.Error);
    }

    [Fact]
    public async Task ADP_022_DOD_10_no_maker_approves_their_own_decision_and_no_administrator_bypasses()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_022_DOD_10_no_maker_approves_their_own_decision_and_no_administrator_bypasses));
        var raised = await h.Run(async s => await s.RaiseCreditApprovalAsync(app, await h.ProposalAsync("Cooperative"), Credit, Name(Credit)));
        Assert.True(raised.IsSuccess, raised.Error);

        Assert.False((await h.Run(s => s.DecideCreditAsync(app, true, null, Credit, Name(Credit)))).IsSuccess);
        Assert.False((await h.Run(s => s.DecideCreditAsync(app, true, null, Admin, Name(Admin)))).IsSuccess);
        Assert.True((await h.Run(s => s.DecideCreditAsync(app, true, "ok", FcMaker, Name(FcMaker)))).IsSuccess);
        h.Roles[FcMaker] = [Domain.Constants.Roles.FinancialControlMaker, Domain.Constants.Roles.FinancialControlChecker];
        Assert.False((await h.Run(s => s.DecideCreditAsync(app, true, null, FcMaker, Name(FcMaker)))).IsSuccess);
        Assert.Equal("CreditPendingApproval", (await h.Run(s => s.ApplicationAsync(app))).Data!.Status);
        Assert.True((await h.Run(s => s.DecideCreditAsync(app, true, "ok", FcChecker, Name(FcChecker)))).IsSuccess);

        // The booking maker cannot approve their own booking, nor can an administrator.
        var mapping = Assert.Single(await h.MappingsAsync(app));
        var booking = await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(booking.IsSuccess, booking.Error);
        Assert.False((await h.Book(b => b.DecideBookingRequestAsync(mapping.Id, booking.Data!.BookingRequestId!.Value, true, null, Officer, Name(Officer)))).IsSuccess);
        Assert.False((await h.Book(b => b.DecideBookingRequestAsync(mapping.Id, booking.Data!.BookingRequestId!.Value, true, null, Admin, Name(Admin)))).IsSuccess);
        Assert.False((await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Admin, Name(Admin), "BOOK-ADMIN"))).IsSuccess);

        // A participant's verification and a policy need two people too.
        var coop = await h.ParticipantIdAsync(ProgrammeParticipantType.CooperativeMember, Member1);
        Assert.True((await h.Run(s => s.RecordVerificationAsync(coop, "Checked.", Credit, Name(Credit)))).IsSuccess);
        Assert.False((await h.Run(s => s.ConfirmVerificationAsync(coop, true, null, Credit, Name(Credit)))).IsSuccess);
        var policy = await h.Run(s => s.ProposePolicyAsync(h.OnionPolicy() with { PolicyCode = "CPF-ONION-B" }, Risk, Name(Risk)));
        Assert.False((await h.Run(s => s.DecidePolicyAsync(policy.Data!.Id, true, null, Risk, Name(Risk)))).IsSuccess);
    }

    // ── Intake guards (ADP-015 to ADP-021) ───────────────────────────────────────────────────

    [Fact]
    public async Task ADP_015_a_duplicate_application_is_the_same_application_and_changes_nothing()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_015_a_duplicate_application_is_the_same_application_and_changes_nothing));

        var again = await h.Run(s => s.ReceiveApplicationAsync(AppMessage()));
        var newer = await h.Run(s => s.ReceiveApplicationAsync(AppMessage(version: 2, amount: 2_500_000m)));
        var older = await h.Run(s => s.ReceiveApplicationAsync(AppMessage()));

        Assert.Equal((app, true, "Duplicate"), (again.Data!.Id, again.Data.Duplicate, again.Data.Outcome));
        Assert.Equal(("Stale", true), (older.Data!.Outcome, older.Data.Duplicate));
        Assert.Equal((app, "Updated"), (newer.Data!.Id, newer.Data.Outcome));
        Assert.Equal(1, await h.Read(db => db.ProgrammeFinancingApplications.CountAsync()));
        Assert.Equal(2_500_000m, (await h.Run(s => s.ApplicationAsync(app))).Data!.RequestedAmount);
    }

    [Fact]
    public async Task ADP_016_A19_EXC_a_duplicate_mapping_is_prevented_and_raised_for_a_person()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_016_A19_EXC_a_duplicate_mapping_is_prevented_and_raised_for_a_person));

        // Approving and following the decision twice maps each borrower once.
        await h.ApprovedAsync(app);
        await h.Run(s => s.SyncCreditDecisionAsync(app, FcChecker, Name(FcChecker)));
        var mapping = Assert.Single(await h.MappingsAsync(app));

        // The same application and version with other content: refused, and kept in the one exception register.
        var changed = await h.Run(s => s.ReceiveApplicationAsync(AppMessage(amount: 9_000_000m)));
        Assert.False(changed.IsSuccess);
        var x = Assert.Single(await h.Read(db => db.ServicingReconciliationExceptions.Where(e => e.FacilityId == app).ToListAsync()));
        Assert.Equal((ServicingExceptionType.ProgrammeDuplicateMapping, ServicingExceptionStatus.Open), (x.ExceptionType, x.Status));
        Assert.False(ServicingReconciliationRules.ClearsItself(x.ExceptionType));
        // A second identical attempt does not open a second exception.
        await h.Run(s => s.ReceiveApplicationAsync(AppMessage(amount: 9_000_000m)));
        Assert.Single(await h.Read(db => db.ServicingReconciliationExceptions.Where(e => e.FacilityId == app).ToListAsync()));
        Assert.Single(await h.MappingsAsync(app));

        // While a person has not resolved it, nothing on the application is booked.
        var held = await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        Assert.False(held.IsSuccess);
        Assert.Contains("ProgrammeDuplicateMapping", held.Error);
    }

    [Fact]
    public async Task ADP_017_the_wrong_borrower_type_is_rejected()
    {
        var (h, _) = await ReceivedAsync(nameof(ADP_017_the_wrong_borrower_type_is_rejected));

        var byMember = await h.Run(s => s.ReceiveApplicationAsync(AppMessage(id: "CPF-APP-0002", participantType: "COOPERATIVE_MEMBER")));
        var byFac = await h.Run(s => s.ReceiveApplicationAsync(AppMessage(id: "CPF-APP-0003", participantType: "FAC")));
        var esp = await h.Run(s => s.ReceiveParticipantAsync(Cooperative(id: "ESP-1", registration: "ACC-1") with { ParticipantType = "ESP" }));

        Assert.Contains("made by a Cooperative", byMember.Error);
        Assert.Contains("made by a Cooperative", byFac.Error);
        Assert.Contains("cooperatives and their members only", esp.Error);
        Assert.Equal(1, await h.Read(db => db.ProgrammeFinancingApplications.CountAsync()));
    }

    [Fact]
    public async Task ADP_018_a_message_for_another_programme_is_rejected()
    {
        var (h, _) = await ReceivedAsync(nameof(ADP_018_a_message_for_another_programme_is_rejected));

        var rhshf = await h.Run(s => s.ReceiveApplicationAsync(AppMessage(id: "CPF-APP-0002", programme: "RH-SHF-DRY-2026")));
        var napeifp = await h.Run(s => s.ReceiveParticipantAsync(Cooperative(id: "COOP-2", registration: "RC-2") with { Programme = "NAPEIFP" }));

        Assert.False(rhshf.IsSuccess);
        Assert.False(napeifp.IsSuccess);
        Assert.Equal(1, await h.Read(db => db.ProgrammeFinancingApplications.CountAsync()));
        var adapter = await h.Read(db => Task.FromResult(h.Registry(db).ForTrack(FacilityTrack.Cpf)!));
        Assert.True(adapter.ValidateProgramme("RH-SHF-DRY-2026").IsFailure);
        Assert.True(adapter.ValidateProgramme("CPF-ONION-2027").IsSuccess);
    }

    [Fact]
    public async Task ADP_019_ADP_020_a_missing_or_unapproved_policy_blocks_the_application()
    {
        var h = new CpfHarness(nameof(ADP_019_ADP_020_a_missing_or_unapproved_policy_blocks_the_application));
        await h.SeedAsync();
        Assert.True((await h.Run(s => s.ReceiveParticipantAsync(Cooperative()))).IsSuccess);
        Assert.True((await h.Run(s => s.ReceiveParticipantAsync(Member(Member1, Member1Account)))).IsSuccess);
        Assert.True((await h.Run(s => s.ReceiveParticipantAsync(Member(Member2, Member2Account)))).IsSuccess);

        var missing = await h.Run(s => s.ReceiveApplicationAsync(AppMessage(policy: "CPF-NONE")));
        var proposed = await h.Run(s => s.ProposePolicyAsync(h.OnionPolicy(), Risk, Name(Risk)));
        var unapproved = await h.Run(s => s.ReceiveApplicationAsync(AppMessage()));
        await h.Run(s => s.DecidePolicyAsync(proposed.Data!.Id, false, "Not yet signed off.", Risk2, Name(Risk2)));
        var rejected = await h.Run(s => s.ReceiveApplicationAsync(AppMessage()));

        Assert.Contains("no product policy", missing.Error);
        Assert.Contains("waiting for its second-person approval", unapproved.Error);
        Assert.Contains("no approved version", rejected.Error);
        Assert.Equal(0, await h.Read(db => db.ProgrammeFinancingApplications.CountAsync()));
        Assert.Equal(3, await h.Read(db => db.ProgrammeIntegrationAudits.CountAsync(a => a.Status == ProgrammeAuditStatus.Rejected)));
    }

    [Fact]
    public async Task ADP_021_A19_CHAN_grain_is_blocked_unless_a_policy_enables_it_explicitly()
    {
        var h = new CpfHarness(nameof(ADP_021_A19_CHAN_grain_is_blocked_unless_a_policy_enables_it_explicitly));
        await h.SeedAsync();

        var sneaked = await h.Run(s => s.ProposePolicyAsync(h.OnionPolicy() with { RepaymentChannels = ["CASH_OWN_ACCOUNT", "GRAIN_OFFSET"] }, Risk, Name(Risk)));
        Assert.Contains("enabled explicitly", sneaked.Error);
        var policy = await h.ApprovedPolicyAsync();
        await h.Read(async db =>
        {
            var p = (await db.ProgrammeProductPolicies.SingleAsync(x => x.Id == policy.Id))!;
            var adapter = h.Registry(db).ForTrack(FacilityTrack.Cpf)!;
            Assert.True(adapter.ValidateChannel(p, ProgrammeChannels.GrainOffset).IsFailure);
            Assert.True(adapter.ValidateChannel(p, ProgrammeChannels.VirtualAccount).IsFailure);
            Assert.True(adapter.ValidateChannel(p, ProgrammeChannels.CashOwnAccount).IsSuccess);
            Assert.True(adapter.ValidateChannel(p, ProgrammeChannels.CashCollectionAccount).IsSuccess);
            return 0;
        });

        // Posting: a grain offset on a CPF loan is refused by the shared posting checks.
        var p = await Posting.PostingHarness.StartAsync(track: FacilityTrack.Cpf);
        var approval = await p.ApprovedAsync(ApprovalActionType.GrainOffset, 100_000m, "ALLOC-CPF-1");
        var submitted = await p.SubmitAsync(p.Draft(Domain.Aggregates.Posting.FinancialTransactionType.GrainOffset, 100_000m, approval, "ALLOC-CPF-1"));
        Assert.True(submitted.IsFailure);
        Assert.Contains("Grain repayment is not enabled for CPF", submitted.Error);
    }

    // ── Guarantees (CPF-009, ADP-007) ────────────────────────────────────────────────────────

    [Fact]
    public async Task ADP_007_CPF_009_a_guarantee_reference_is_evidence_and_never_a_loan()
    {
        var (h, app, _) = await BookedAsync(nameof(ADP_007_CPF_009_a_guarantee_reference_is_evidence_and_never_a_loan));
        var described = (await h.Run(s => s.ApplicationAsync(app))).Data!;

        var g = Assert.Single(described.Guarantees);
        Assert.Equal(("CooperativeGuarantee", "GUAR-001"), (g.Kind, g.Reference));
        Assert.Single(await h.FacilitiesAsync());
        Assert.Single(h.Sim.LoansOfClient(h.CoopClient.Id));
        Assert.Single(described.Mappings);

        // A policy that needs guarantee evidence refuses an application without it.
        var without = await h.Run(s => s.ReceiveApplicationAsync(AppMessage(id: "CPF-APP-0009", guarantees: [])));
        Assert.Contains("guarantee references", without.Error);
    }

    // ── Policy (A19-POLICY, DOD-05, CPF-CFG) ─────────────────────────────────────────────────

    [Fact]
    public async Task A19_POLICY_DOD_05_CPF_CFG_policies_are_versioned_approved_effective_dated_hold_no_rate_and_are_immutable_once_used()
    {
        var (h, app, mapping) = await BookedAsync(nameof(A19_POLICY_DOD_05_CPF_CFG_policies_are_versioned_approved_effective_dated_hold_no_rate_and_are_immutable_once_used));
        var v1 = (await h.Read(db => db.ProgrammeProductPolicies.SingleAsync()))!;
        Assert.NotNull(v1.FirstUsedAt);
        Assert.Equal(("Onion", "Dry season", "2027-DRY", 6, 4, 4), (v1.Commodity, v1.FarmingCycle, v1.Season, v1.TenorMonths, v1.PrincipalGraceMonths, v1.InterestGraceMonths));
        Assert.Equal((ProgrammeRepaymentFrequency.Monthly, 4, 6, ProgrammePrincipalAllocation.Balloon, ProgrammeBorrowerModel.Cooperative),
            (v1.RepaymentFrequency, v1.HarvestWindowFromMonth!.Value, v1.HarvestWindowToMonth!.Value, v1.PrincipalAllocation, v1.BorrowerModel));
        Assert.Equal(["CASH_OWN_ACCOUNT", "CASH_COLLECTION_ACCOUNT"], v1.Channels);
        Assert.True(v1.GuaranteeReferencesRequired);
        // No hardcoded rate: the policy has nowhere to hold one; the rate is core banking's product's.
        Assert.DoesNotContain(typeof(ProgrammeProductPolicy).GetProperties(), p => p.Name.Contains("Rate", StringComparison.OrdinalIgnoreCase));
        // Nothing on a policy can be edited: a change is a new version, approved by a second person.
        Assert.DoesNotContain(typeof(ProgrammeProductPolicy).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly), m => m.Name.StartsWith("Update") || m.Name.StartsWith("Edit") || m.Name.StartsWith("Set"));

        h.Clock.Now = h.Clock.Now.AddDays(1);
        var v2 = await h.Run(s => s.ProposePolicyAsync(h.OnionPolicy() with { EffectiveFrom = CreditFacility.BankDate(h.Clock.Now), Reason = "Season two" }, Risk, Name(Risk)));
        Assert.True(v2.IsSuccess, v2.Error);
        var blocked = await h.Run(s => s.ProposePolicyAsync(h.OnionPolicy() with { EffectiveFrom = CreditFacility.BankDate(h.Clock.Now) }, Risk2, Name(Risk2)));
        Assert.Contains("already waiting", blocked.Error);
        Assert.True((await h.Run(s => s.DecidePolicyAsync(v2.Data!.Id, true, null, Risk2, Name(Risk2)))).IsSuccess);

        var versions = await h.Read(db => db.ProgrammeProductPolicies.OrderBy(p => p.VersionNumber).ToListAsync());
        Assert.Equal((ProgrammePolicyStatus.Superseded, ProgrammePolicyStatus.Active), (versions[0].Status, versions[1].Status));
        Assert.Equal(CreditFacility.BankDate(h.Clock.Now).AddDays(-1), versions[0].EffectiveTo);
        // The facility stays on the version it was booked on.
        Assert.Equal((v1.Id, 1), (mapping.PolicyId, mapping.PolicyVersion));
    }

    // ── Schedules (CPF-006, CPF-007, CPF-ONION, ADP-004, ADP-005, DOD-06) ────────────────────

    [Fact]
    public async Task ADP_004_ADP_005_CPF_006_CPF_007_CPF_ONION_DOD_06_the_onion_pilot_is_core_banking_product_configuration_previewed_as_indicative()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_004_ADP_005_CPF_006_CPF_007_CPF_ONION_DOD_06_the_onion_pilot_is_core_banking_product_configuration_previewed_as_indicative));
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));

        var preview = await h.Run(s => s.PreviewScheduleAsync(mapping.Id));

        Assert.True(preview.IsSuccess, preview.Error);
        var p = preview.Data!;
        Assert.True(p.Indicative);
        Assert.True(p.FromCoreBanking);
        Assert.StartsWith("Indicative", p.Label);
        Assert.True(p.ShapeMatchesPolicy, string.Join(" ", p.ShapeProblems));
        Assert.Equal(6, p.Lines.Count);
        // Four months' grace on principal and interest; the principal falls due after the harvest, all of it by month six.
        Assert.All(p.Lines.Take(4), l => Assert.Equal((0m, 0m), (l.Principal, l.Interest)));
        Assert.Equal(3_000_000m, p.Lines.Skip(4).Sum(l => l.Principal));
        Assert.True(p.Lines.Max(l => l.DueDate) <= CreditFacility.BankDate(h.Clock.Now).AddMonths(6));

        // A product configured without the grace is reported against the policy, never corrected by the CRMS.
        var flat = p.Lines.Select((l, i) => l with { Principal = 500_000m, Interest = 10_000m }).ToList();
        var policy = await h.Read(db => db.ProgrammeProductPolicies.SingleAsync());
        var problems = ProgrammeScheduleShape.Check(policy, CreditFacility.BankDate(h.Clock.Now), flat, 3_000_000m);
        Assert.Contains(problems, x => x.Contains("principal grace"));
        Assert.Contains(problems, x => x.Contains("interest grace"));
        Assert.Contains(problems, x => x.Contains("harvest window"));

        // A core banking product whose tenor differs from the approved policy is never booked on.
        h.Sim.AddLoanProduct(new Infrastructure.ExternalServices.FineractDirect.Simulator.SimLoanProduct(OnionProductId, "CPF Onions Pilot", "CPFON", 18m, 9, 1,
            false, false, "NGN") { GraceOnPrincipal = 4, GraceOnInterestPayment = 4 });
        await h.BookingApprovedAsync(mapping.Id);
        var booked = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        Assert.False(booked.IsSuccess);
        Assert.Contains("runs 9 months", booked.Error);
        Assert.Equal(0, h.LoanCreates);
    }

    // ── Booking (CPF-005, ADP-023, ADP-028, SLICE-A) ─────────────────────────────────────────

    [Fact]
    public async Task CPF_005_ADP_003_an_approved_cooperative_facility_is_booked_once_through_LR_003_and_core_banking()
    {
        var (h, app) = await ReceivedAsync(nameof(CPF_005_ADP_003_an_approved_cooperative_facility_is_booked_once_through_LR_003_and_core_banking));
        var approved = await h.ApprovedAsync(app);

        var mapping = Assert.Single(await h.MappingsAsync(app));
        Assert.Equal(FacilityBorrowerType.Cooperative, mapping.LegalBorrowerType);
        Assert.Equal(3_000_000m, mapping.Amount);
        Assert.Equal(approved.Reference, mapping.FacilityReference);
        // Nothing books before a second person approved the booking request.
        var early = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        Assert.Contains("Raise the booking request first", early.Error);
        var raised = await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        var unapproved = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        Assert.Contains("independent approval", unapproved.Error);
        Assert.True((await h.Book(b => b.DecideBookingRequestAsync(mapping.Id, raised.Data!.BookingRequestId!.Value, true, null, Gm, Name(Gm)))).IsSuccess);

        var booked = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        var again = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));

        Assert.True(booked.IsSuccess, booked.Error);
        Assert.True(again.IsSuccess, again.Error);
        var facility = Assert.Single(await h.FacilitiesAsync());
        Assert.Equal(CreditFacilityStatus.Active, facility.Status);
        Assert.Equal(("CPF-ONION-2027", CoopId, FacilityBorrowerType.Cooperative), (facility.Programme, facility.BorrowerPartyId, facility.BorrowerType));
        var loan = Assert.Single(h.Sim.LoansOfClient(h.CoopClient.Id));
        Assert.Equal(facility.FacilityReference, loan.ExternalId);
        Assert.Equal(1, h.LoanCreates);
        var mapped = Assert.Single(await h.MappingsAsync(app));
        Assert.Equal((ProgrammeFacilityMappingStatus.Booked, facility.Id, facility.CbsLoanId), (mapped.Status, mapped.FacilityId!.Value, mapped.CbsLoanId));
    }

    [Fact]
    public async Task ADP_023_ADP_028_a_core_banking_timeout_is_resolved_by_reading_back_after_a_restart_and_never_books_twice()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_023_ADP_028_a_core_banking_timeout_is_resolved_by_reading_back_after_a_restart_and_never_books_twice));
        h.On(FinancialSwitchNames.FacilityBookingReconciliation);
        h.Switches.On[FinancialSwitchNames.FacilityBookingReconciliation] = null;
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));
        await h.BookingApprovedAsync(mapping.Id);
        h.Sim.TimeoutAfterCommit("disburse");
        for (var i = 0; i < 10; i++)
            h.Sim.RejectNext("read", System.Net.HttpStatusCode.ServiceUnavailable, "Core banking is unavailable.");

        await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        h.Sim.ClearFaults();

        var pending = Assert.Single(await h.FacilitiesAsync());
        Assert.Equal(CreditFacilityStatus.PendingReconciliation, pending.Status);
        Assert.NotEqual(ProgrammeFacilityMappingStatus.Booked, Assert.Single(await h.MappingsAsync(app)).Status);

        // A restart: every service built afresh on new contexts. The read-back finds the same loan; nothing is booked again.
        var read = await h.Book(b => b.ReadBackAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(read.IsSuccess, read.Error);
        var retried = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(retried.IsSuccess, retried.Error);
        Assert.Equal(1, h.LoanCreates);
        Assert.Single(h.Sim.LoansOfClient(h.CoopClient.Id));
        Assert.Equal(CreditFacilityStatus.Active, Assert.Single(await h.FacilitiesAsync()).Status);
        Assert.Equal(ProgrammeFacilityMappingStatus.Booked, Assert.Single(await h.MappingsAsync(app)).Status);
    }

    [Fact]
    public async Task SLICE_A_with_its_switches_off_CPF_takes_nothing_in_and_books_nothing()
    {
        var (h, app) = await ReceivedAsync(nameof(SLICE_A_with_its_switches_off_CPF_takes_nothing_in_and_books_nothing));
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));

        h.Off(FinancialSwitchNames.FacilityBookingMakerChecker);
        var noMakerChecker = await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        Assert.Equal(ProgrammeFacilityBooking.MakerCheckerRequired, noMakerChecker.Error);

        h.Off(FinancialSwitchNames.CpfRepaymentAdapterEnabled);
        Assert.Equal(ProgrammeFinancingService.NotEnabled, (await h.Run(s => s.ReceiveParticipantAsync(Cooperative(3)))).Error);
        Assert.Equal(ProgrammeFinancingService.NotEnabled, (await h.Run(s => s.ReceiveApplicationAsync(AppMessage(id: "CPF-APP-0010")))).Error);
        Assert.Equal(ProgrammeFinancingService.NotEnabled, (await h.Run(s => s.PreviewScheduleAsync(mapping.Id))).Error);
        Assert.Equal(0, h.LoanCreates);
        // A switch scoped to another programme does not turn CPF on.
        h.Switches.On[FinancialSwitchNames.CpfRepaymentAdapterEnabled] = [SwitchProgrammes.Rhshf];
        Assert.Equal(ProgrammeFinancingService.NotEnabled, (await h.Run(s => s.ReceiveParticipantAsync(Cooperative(3)))).Error);
    }

    // ── Isolation (ADP-025, DOD-11, A19-SEC) ─────────────────────────────────────────────────

    [Fact]
    public async Task ADP_025_DOD_11_A19_SEC_one_programme_or_participant_never_reads_or_uses_another()
    {
        var (h, app, mapping) = await BookedAsync(nameof(ADP_025_DOD_11_A19_SEC_one_programme_or_participant_never_reads_or_uses_another));

        var own = await h.Run(s => s.ApplicationForSourceAsync("CPF-ONION-2027", "CPF-APP-0001", CoopId));
        var other = await h.Run(s => s.ApplicationForSourceAsync("CPF-ONION-2027", "CPF-APP-0001", "COOP-8888"));
        var fromRhshf = await h.Run(s => s.ApplicationForSourceAsync("RH-SHF-DRY-2026", "CPF-APP-0001", CoopId));
        Assert.True(own.IsSuccess, own.Error);
        Assert.Equal(ProgrammeFinancingService.NotFound, other.Error);
        Assert.False(fromRhshf.IsSuccess);

        // A CPF approval cannot be used for another loan.
        var approvalId = (await h.Run(s => s.ApplicationAsync(app))).Data!.CreditApprovalRequestId!.Value;
        var elsewhere = await h.Read(async db =>
        {
            var approval = await new Infrastructure.Persistence.Repositories.ApprovalRepository(db).ReadRequestAsync(approvalId);
            return await h.ApprovalGate(db).VerifyAsync(approvalId, approval!.Version, 3_000_000m, Guid.NewGuid(), ApprovalActionType.ProgrammeCreditApproval);
        });
        Assert.False(elsewhere.IsEligible);
        // Switches, approvals and collection accounts for one programme never cover another.
        Assert.True(SwitchProgrammes.Covers("CPF", "CPF-ONION-2027"));
        Assert.False(SwitchProgrammes.Covers(SwitchProgrammes.Rhshf, "CPF-ONION-2027"));
        Assert.False(SwitchProgrammes.Covers(SwitchProgrammes.Cpf, "RH-SHF-DRY-2026"));
        Assert.False(SwitchProgrammes.Covers(SwitchProgrammes.Napeifp, "CPF-ONION-2027"));
        Assert.Equal(SwitchProgrammes.Cpf, SwitchProgrammes.Of((await h.FacilitiesAsync()).Single()));
    }

    // ── Reconciliation (CPF-010) ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task CPF_010_financing_disbursement_and_core_banking_are_reconciled_to_the_mapping_and_differences_wait_for_a_person()
    {
        var (h, app, mapping) = await BookedAsync(nameof(CPF_010_financing_disbursement_and_core_banking_are_reconciled_to_the_mapping_and_differences_wait_for_a_person));

        var clean = await h.Run(s => s.ReconcileAsync(app, FcMaker, Name(FcMaker)));
        Assert.True(clean.IsSuccess, clean.Error);
        Assert.Empty(clean.Data!.Findings);

        h.Sim.FindLoan(mapping.CbsLoanId!.Value)!.ApprovedPrincipal = 3_500_000m;
        var differs = await h.Run(s => s.ReconcileAsync(app, FcMaker, Name(FcMaker)));

        Assert.Equal(1, differs.Data!.ExceptionsOpened);
        var x = Assert.Single(await h.Read(db => db.ServicingReconciliationExceptions.Where(e => e.FacilityId == mapping.FacilityId).ToListAsync()));
        Assert.Equal((ServicingExceptionType.ProgrammeCbsMismatch, ServicingExceptionStatus.Open), (x.ExceptionType, x.Status));
        // The loan itself is untouched: nothing is adjusted to make them agree.
        Assert.Equal(3_500_000m, h.Sim.FindLoan(mapping.CbsLoanId!.Value)!.ApprovedPrincipal);
        Assert.Equal(0, (await h.Run(s => s.ReconcileAsync(app, FcMaker, Name(FcMaker)))).Data!.ExceptionsOpened);
    }

    // ── Audit (ADP-030, A19-TBL) ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task ADP_030_the_whole_history_of_an_application_can_be_read_back_with_who_when_and_its_correlation()
    {
        var (h, app, _) = await BookedAsync(nameof(ADP_030_the_whole_history_of_an_application_can_be_read_back_with_who_when_and_its_correlation));
        await h.Run(s => s.ReceiveApplicationAsync(AppMessage(amount: 9_000_000m)));

        var trail = (await h.Run(s => s.AuditTrailAsync(app))).Data!;

        var actions = trail.Select(t => t.Action).ToList();
        string[] expected = ["ReceiveApplication", "RaiseCreditApproval", "CreditApproved", "RaiseBookingRequest", "ApproveBookingRequest", "Book", "Booked"];
        Assert.Equal(expected, actions.Where(expected.Contains).Distinct().ToList());
        Assert.Contains(trail, t => t.Action == "RaiseCreditApproval" && t.Actor == Name(Credit));
        Assert.Contains(trail, t => t.Action == "ApproveBookingRequest" && t.Actor == Name(Gm));
        Assert.Contains(trail, t => t.Status == "Rejected" && t.Action == "ReceiveApplication");
        Assert.All(trail.Where(t => t.Action is "ReceiveApplication" or "RaiseCreditApproval" or "Book"), t => Assert.Equal("corr-cpf-1", t.CorrelationId));
        Assert.True(trail.Zip(trail.Skip(1)).All(p => p.First.OccurredAt <= p.Second.OccurredAt));
    }

    [Fact]
    public async Task A19_TBL_DOD_04_the_tables_hold_one_row_per_source_and_mapping_by_unique_index()
    {
        var h = new CpfHarness(nameof(A19_TBL_DOD_04_the_tables_hold_one_row_per_source_and_mapping_by_unique_index));
        await h.Read(db =>
        {
            bool Unique<T>(params string[] columns) => db.Model.FindEntityType(typeof(T))!.GetIndexes()
                .Any(i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(columns));
            Assert.True(Unique<ProgrammeParticipant>(nameof(ProgrammeParticipant.ProgrammeCode), nameof(ProgrammeParticipant.ParticipantType), nameof(ProgrammeParticipant.SourceParticipantId)));
            Assert.True(Unique<ProgrammeParticipant>(nameof(ProgrammeParticipant.ProgrammeCode), nameof(ProgrammeParticipant.ParticipantType), nameof(ProgrammeParticipant.RegistrationNumber)));
            Assert.True(Unique<ProgrammeFinancingApplication>(nameof(ProgrammeFinancingApplication.ProgrammeCode), nameof(ProgrammeFinancingApplication.SourceApplicationId)));
            Assert.True(Unique<ProgrammeFacilityMapping>(nameof(ProgrammeFacilityMapping.ApplicationId), nameof(ProgrammeFacilityMapping.ParticipantId), nameof(ProgrammeFacilityMapping.IsUmbrella)));
            Assert.True(Unique<ProgrammeFacilityMapping>(nameof(ProgrammeFacilityMapping.FacilityReference)));
            Assert.True(Unique<ProgrammeFacilityMapping>(nameof(ProgrammeFacilityMapping.FacilityId)));
            Assert.True(Unique<ProgrammeProductPolicy>(nameof(ProgrammeProductPolicy.ProgrammeCode), nameof(ProgrammeProductPolicy.PolicyCode), nameof(ProgrammeProductPolicy.ActiveMarker)));
            Assert.True(Unique<ProgrammeRepaymentAttribution>(nameof(ProgrammeRepaymentAttribution.SourceKind), nameof(ProgrammeRepaymentAttribution.SourceKey)));
            // The one facility: a programme facility is the shared CreditFacility, unique on (track, source, cycle).
            Assert.True(Unique<CreditFacility>(nameof(CreditFacility.Track), nameof(CreditFacility.SourceId), nameof(CreditFacility.Cycle)));
            // Enums by name (decimal(18,2) on every amount is in the configuration and checked on the migration).
            Assert.Equal(typeof(string), db.Model.FindEntityType(typeof(ProgrammeFacilityMapping))!.FindProperty(nameof(ProgrammeFacilityMapping.Status))!
                .GetTypeMapping().Converter!.ProviderClrType);
            return Task.FromResult(0);
        });
    }

    [Fact]
    public async Task PORT_020_P_ATTR_a_CPF_facility_is_reported_under_CPF_with_its_cooperatives_place_crop_and_legal_borrower()
    {
        var (h, _, _) = await BookedAsync(nameof(PORT_020_P_ATTR_a_CPF_facility_is_reported_under_CPF_with_its_cooperatives_place_crop_and_legal_borrower));
        var facility = Assert.Single(await h.FacilitiesAsync());

        var source = await h.Read(db => new Infrastructure.Persistence.Repositories.Servicing.PortfolioRepository(db).GetSourceAttributesAsync([facility]));

        var s = source[facility.Id];
        Assert.Equal(("Kano", "Bichi", "Onion", "2027-DRY"), (s.State, s.Lga, s.Commodity, s.Season));
        Assert.Equal(SwitchProgrammes.Cpf, SwitchProgrammes.Of(facility));
        Assert.Equal("Cooperative (CPF legal borrower)", CRMS.Application.Portfolio.PortfolioSnapshotService.LegalBorrowerBasis(facility.BorrowerType));
    }
}
