using System.Text.Json;
using CRMS.Application.Programmes;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Programmes;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Cash;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static CRMS.Infrastructure.Tests.Programmes.NapeifpHarness;

namespace CRMS.Infrastructure.Tests.Programmes;

/// <summary>
/// CRMS-LR-019 slice B, NAPEIFP energy financing through ESPs, named after the issue's IDs: the ESP mapped to its accreditation record and the
/// only legal borrower (NAP-001, NAP-002, ADP-008), farmers kept as beneficiaries with eligibility and lease-to-own and never borrowers
/// (NAP-003, ADP-009), solar kits and e-tricycles by serial (NAP-004, ADP-010, ADP-011), the ESP's own credit decision (NAP-005), the shared
/// booking (NAP-006), core banking's schedule (NAP-007), the REA subsidy on its own ledger (NAP-008, NAP-SUBSIDY, ADP-012, ADP-013), verified
/// installation evidence (NAP-009) and bank and virtual-account collections attributed to the ESP's facility, asset and farmer (NAP-010,
/// ADP-014).
/// </summary>
public class NapeifpAdapterTests
{
    private static async Task<(NapeifpHarness H, Guid App)> ReceivedAsync(string name, string treatment = "HoldSeparately")
    {
        var h = new NapeifpHarness(name);
        return (h, await h.ReceivedAsync(treatment));
    }

    // ── The ESP (NAP-001, NAP-002, ADP-008) ───────────────────────────────────────────────────

    [Fact]
    public async Task ADP_008_NAP_001_NAP_002_BK_18_CP_10_INT_011_DOD_03_the_ESP_is_mapped_to_its_accreditation_record_and_is_the_only_legal_borrower()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_008_NAP_001_NAP_002_BK_18_CP_10_INT_011_DOD_03_the_ESP_is_mapped_to_its_accreditation_record_and_is_the_only_legal_borrower));

        // NAP-001: one ESP per accreditation record, however its number is written or whatever id it is recorded under.
        var esp = Assert.Single((await h.Run(s => s.ParticipantsAsync(Programme, "ESP", null))).Data!);
        Assert.Equal(("REAESP2026014", "Verified", "REA"), (esp.RegistrationNumber, esp.VerificationStatus, esp.RegistrationAuthority));
        var again = await h.Nap(s => s.RecordEspAsync(Esp(id: "ESP-0099", accreditation: "rea-esp-2026-014"), Credit, Name(Credit)));
        Assert.False(again.IsSuccess);
        Assert.Contains("already mapped to ESP ESP-0001", again.Error);
        var noAccreditation = await h.Nap(s => s.RecordEspAsync(Esp(id: "ESP-0100", accreditation: " "), Credit, Name(Credit)));
        Assert.Contains("accreditation", noAccreditation.Error);

        // NAP-002: the one mapping is the ESP's, for the whole approved amount; the farmers on the application get none.
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));
        Assert.Equal((FacilityBorrowerType.Esp, EspId, 20_000_000m, false), (mapping.LegalBorrowerType, mapping.ParticipantSourceId, mapping.Amount, mapping.IsUmbrella));

        await h.AssetAsync(app, Solar());
        var raised = await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(raised.IsSuccess, raised.Error);
        Assert.True((await h.Book(b => b.DecideBookingRequestAsync(mapping.Id, raised.Data!.BookingRequestId!.Value, true, null, Gm, Name(Gm)))).IsSuccess);
        Assert.True((await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)))).IsSuccess);

        // BK-18, CP-10: the facility is the one shared record on the NAPEIFP track, booked for the ESP's core banking client.
        var facility = Assert.Single(await h.FacilitiesAsync());
        Assert.Equal((FacilityTrack.Napeifp, FacilityBorrowerType.Esp, EspId, "NAPEIFP-SOLAR-2027", CreditFacilityStatus.Active),
            (facility.Track, facility.BorrowerType, facility.BorrowerPartyId, facility.Programme, facility.Status));
        Assert.Equal(h.EspClient.Id, h.Sim.FindLoan(facility.CbsLoanId!.Value)!.ClientId);
        Assert.Equal(1, h.LoanCreates);
        Assert.Equal(ProgrammeFacilityMappingStatus.Booked, Assert.Single(await h.MappingsAsync(app)).Status);
        Assert.Equal(SwitchProgrammes.Napeifp, SwitchProgrammes.Of(facility));
    }

    [Fact]
    public async Task ADP_022_the_ESPs_verification_needs_a_second_person()
    {
        var h = new NapeifpHarness(nameof(ADP_022_the_ESPs_verification_needs_a_second_person));
        await h.SeedAsync();
        Assert.True((await h.Nap(s => s.RecordEspAsync(Esp(), Credit, Name(Credit)))).IsSuccess);
        var id = await h.ParticipantIdAsync(ProgrammeParticipantType.Esp, EspId);
        Assert.True((await h.Run(s => s.RecordVerificationAsync(id, "Checked the REA register.", Credit, Name(Credit)))).IsSuccess);
        var self = await h.Run(s => s.ConfirmVerificationAsync(id, true, null, Credit, Name(Credit)));
        Assert.Contains("second person", self.Error);
        var admin = await h.Run(s => s.ConfirmVerificationAsync(id, true, null, Admin, Name(Admin)));
        Assert.False(admin.IsSuccess);
        // Only a credit officer or risk manager may record an ESP; an administrator or a disbursement officer may not.
        Assert.False((await h.Nap(s => s.RecordEspAsync(Esp(id: "ESP-7", accreditation: "REA-7"), Admin, Name(Admin)))).IsSuccess);
        Assert.False((await h.Nap(s => s.RecordEspAsync(Esp(id: "ESP-8", accreditation: "REA-8"), Officer, Name(Officer)))).IsSuccess);
    }

    // ── Farmers (NAP-003, ADP-009, A19-NOLOAN) ────────────────────────────────────────────────

    [Fact]
    public async Task PHASES_the_NAPEIFP_adapter_switchs_pilot_scope_and_shadow_govern_booking_and_its_postings()
    {
        var (h, app) = await ReceivedAsync(nameof(PHASES_the_NAPEIFP_adapter_switchs_pilot_scope_and_shadow_govern_booking_and_its_postings),
            "ApplyConfirmedReceiptToPrincipal");
        await h.ApprovedAsync(app);
        var asset = await h.AssetAsync(app, Solar());
        var mapping = Assert.Single(await h.MappingsAsync(app));
        var raised = await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True((await h.Book(b => b.DecideBookingRequestAsync(mapping.Id, raised.Data!.BookingRequestId!.Value, true, null, Gm, Name(Gm)))).IsSuccess);
        const string adapter = FinancialSwitchNames.NapeifpRepaymentAdapterEnabled;
        Task PhaseAsync(ActivationSettings settings) =>
            Certification.SwitchRows.SetAsync(h.Ctx, new Dictionary<string, ActivationSettings?> { [adapter] = settings });

        // A pilot books only the facilities on its list.
        await PhaseAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "SOME-OTHER-FACILITY"));
        var outside = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        Assert.Contains("pilot's facility list", outside.Error);
        // ... and within its limit for one posting.
        await PhaseAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: mapping.FacilityReference, MaxAmountPerPosting: 1_000_000m));
        Assert.Contains("pilot's limit", (await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)))).Error);
        // ... and its daily limit (none booked yet today, so a limit of one allows this one).
        await PhaseAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: mapping.FacilityReference, MaxPostingsPerDay: 1));
        // In shadow the adapter switch reads off: nothing is booked.
        await PhaseAsync(new ActivationSettings(ActivationPhase.Shadow));
        h.Off(adapter);
        Assert.False((await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)))).IsSuccess);
        Assert.Equal(0, h.LoanCreates);

        // Inside the pilot it books.
        h.On(adapter);
        await PhaseAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: mapping.FacilityReference, MaxAmountPerPosting: 20_000_000m,
            MaxPostingsPerDay: 1));
        var booked = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(booked.IsSuccess, booked.Error);
        Assert.Equal(1, h.LoanCreates);
        var facility = Assert.Single(await h.FacilitiesAsync());

        // The facility's postings follow the adapter pilot too: an FT-008 above its per-posting limit is never raised.
        h.On(FinancialSwitchNames.PostingOrchestratorEnabled, FinancialSwitchNames.LoanRepaymentEngineEnabled, FinancialSwitchNames.ApprovalEngineEnabled,
            adapter, FinancialSwitchNames.FacilityBookingMakerChecker);
        await Certification.SwitchRows.SetAsync(h.Ctx, FinancialTransactionTypes.SwitchesFor(FinancialTransactionType.FinancialAdjustment, null)
            .ToDictionary(n => n, _ => (ActivationSettings?)null));
        await PhaseAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: facility.FacilityReference, MaxAmountPerPosting: 500_000m));
        await h.MapAdjustmentAsync();
        var s = await ReceivedSubsidyAsync(h, asset.Id);
        Assert.True((await h.Nap(x => x.RequestTreatmentAsync(s.Id, 1_000_000m, "apply", FcMaker, Name(FcMaker)))).IsSuccess);
        foreach (var who in new[] { IcMaker, IcChecker, FcMaker2 })
            Assert.True((await h.Nap(x => x.DecideTreatmentAsync(s.Id, true, "checked", who, Name(who)))).IsSuccess);
        var held = await h.Nap(x => x.DecideTreatmentAsync(s.Id, true, "approved", FcChecker, Name(FcChecker)));
        Assert.Contains("pilot's limit", held.Error);
        Assert.Empty(await h.Read(db => db.FinancialPostingInstructions.AsNoTracking().Where(i => i.FacilityId == facility.Id).ToListAsync()));
        Assert.DoesNotContain(h.Sim.TransactionsOf(facility.CbsLoanId!.Value), t => t.Type == SimTransactionType.GoodwillCredit);
    }

    [Fact]
    public async Task ADP_009_NAP_003_A19_NOLOAN_XP_NAP_AC_04_AC_13_H_PROG_a_farmer_keeps_eligibility_and_lease_to_own_and_never_gets_a_BOA_loan()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_009_NAP_003_A19_NOLOAN_XP_NAP_AC_04_AC_13_H_PROG_a_farmer_keeps_eligibility_and_lease_to_own_and_never_gets_a_BOA_loan));
        var espId = await h.ParticipantIdAsync(ProgrammeParticipantType.Esp, EspId);
        var farmers = (await h.Run(s => s.ParticipantsAsync(Programme, "FARMER", null))).Data!;
        Assert.Equal(2, farmers.Count);
        Assert.All(farmers, f => Assert.Equal((espId, "Eligible", "Unverified"), (f.ParentParticipantId!.Value, f.Eligibility, f.VerificationStatus)));

        // A farmer is never verified to a core banking client, never a legal borrower and never an applicant.
        var farmer1 = await h.ParticipantIdAsync(ProgrammeParticipantType.Farmer, Farmer1);
        Assert.Contains("never a BOA borrower", (await h.Run(s => s.RecordVerificationAsync(farmer1, "x", Credit, Name(Credit)))).Error);
        await h.Read(async db =>
        {
            var adapter = Assert.IsType<NapeifpFinancingAdapter>(h.Registry(db).ForProgramme(Programme));
            var farmer = (await new ProgrammeRepository(db).GetParticipantAsync(farmer1))!;
            Assert.Contains("never a BOA borrower", adapter.LegalBorrowerType(farmer, ProgrammeBorrowerModel.Esp).Error);
            return 0;
        });
        var asFarmer = await h.Run(s => s.ReceiveApplicationAsync(new ProgrammeApplicationMessage("NAPEIFP-SOLAR-2027", "FARMER", Farmer1, "NAP-APP-F", 1,
            PolicyCode, 500_000m)));
        Assert.Contains("not participant type FARMER", asFarmer.Error);
        // A farmer is recorded only under an ESP the CRMS holds.
        Assert.Contains("not known", (await h.Nap(s => s.RecordFarmerAsync(Farmer("NAP-FARMER-9", esp: "ESP-NONE"), Credit, Name(Credit)))).Error);

        // Approved and booked: one facility, the ESP's; the farmers listed on the application are beneficiaries with no facility.
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));
        Assert.Equal(espId, mapping.ParticipantId);
        var described = (await h.Run(s => s.ApplicationAsync(app))).Data!;
        Assert.All(described.Allocations, a => Assert.Null(a.SubLimit));

        // Lease-to-own (NAP-003): an eligible farmer leases the asset from the ESP; an ineligible one cannot be its beneficiary.
        Assert.True((await h.Nap(s => s.RecordFarmerAsync(Farmer("NAP-FARMER-3", "NOT_ELIGIBLE"), Credit, Name(Credit)))).IsSuccess);
        var ineligible = await h.ParticipantIdAsync(ProgrammeParticipantType.Farmer, "NAP-FARMER-3");
        var asset = await h.AssetAsync(app, Solar());
        var refused = await h.Nap(s => s.AssignBeneficiaryAsync(asset.Id, new(ineligible, 24, new DateOnly(2027, 1, 1), 150_000m), Credit, Name(Credit)));
        Assert.Contains("not recorded as eligible", refused.Error);
        var leased = await h.Nap(s => s.AssignBeneficiaryAsync(asset.Id, new(farmer1, 24, new DateOnly(2027, 1, 1), 150_000m), Credit, Name(Credit)));
        Assert.True(leased.IsSuccess, leased.Error);
        Assert.Equal(("Active", Farmer1, 24), (leased.Data!.LeaseStatus, leased.Data.BeneficiaryId, leased.Data.LeaseTermMonths));

        // No facility was ever made for a farmer, and none could be.
        Assert.Empty(await h.FacilitiesAsync());
        Assert.DoesNotContain(await h.MappingsAsync(app), m => m.ParticipantId == farmer1);
        var report = (await h.Nap(s => s.LeaseToOwnReportAsync())).Data!;
        var line = Assert.Single(report.Lines);
        Assert.Equal((Farmer1, "Active", EspId), (line.FarmerId, line.LeaseStatus, line.EspId));
        Assert.Contains("not BOA exposure", report.Note);

        // Ownership passes to the farmer at the end of the lease; BOA's loan is untouched by it.
        var transferred = await h.Nap(s => s.EndLeaseAsync(asset.Id, true, new DateOnly(2027, 1, 1), Credit, Name(Credit)));
        Assert.Equal("OwnershipTransferred", transferred.Data!.LeaseStatus);
    }

    // ── Energy assets (NAP-004, ADP-010, ADP-011) ─────────────────────────────────────────────

    [Fact]
    public async Task ADP_010_NAP_004_a_solar_irrigation_kit_is_recorded_by_its_serial_and_deployment_and_one_unit_is_financed_once()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_010_NAP_004_a_solar_irrigation_kit_is_recorded_by_its_serial_and_deployment_and_one_unit_is_financed_once));
        var kit = await h.AssetAsync(app, Solar(serial: "sk-2027 / 0001"));

        Assert.Equal(("SolarIrrigationKit", "SK20270001", "SolarIrrigationKit:SK20270001"), (kit.AssetType, kit.SerialNumber, kit.Reference));
        Assert.Equal(("Kebbi", "Argungu", "Lambu irrigation cluster, plot 12", "12.745,4.525"),
            (kit.DeploymentState!, kit.DeploymentLga!, kit.DeploymentLocation!, kit.GpsCoordinates!));
        Assert.Equal((4_000_000m, "NGN", "Recorded"), (kit.GrossCost, kit.Currency, kit.Status));

        // The same unit, however its serial is written, is never recorded (so never financed or subsidised) twice.
        var twice = await h.Nap(s => s.RecordAssetAsync(app, Solar(serial: "SK-2027-0001"), Credit, Name(Credit)));
        Assert.Contains("financed once", twice.Error);
        // Nothing but an ESP's credit officer or risk manager records an asset; a zero cost or a blank serial is refused.
        Assert.False((await h.Nap(s => s.RecordAssetAsync(app, Solar(serial: "SK-X"), Officer, Name(Officer)))).IsSuccess);
        Assert.Contains("serial", (await h.Nap(s => s.RecordAssetAsync(app, Solar(serial: " - "), Credit, Name(Credit)))).Error);
        Assert.Contains("above zero", (await h.Nap(s => s.RecordAssetAsync(app, Solar(serial: "SK-Y", cost: 0m), Credit, Name(Credit)))).Error);
        Assert.Single((await h.Nap(s => s.AssetsAsync(app))).Data!);
    }

    [Fact]
    public async Task ADP_011_NAP_004_an_electric_cargo_tricycle_and_another_approved_asset_are_recorded_as_their_own_types()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_011_NAP_004_an_electric_cargo_tricycle_and_another_approved_asset_are_recorded_as_their_own_types));
        var trike = await h.AssetAsync(app, Tricycle());
        Assert.Equal(("ElectricCargoTricycle", "ET20270001", "Argungu market depot"), (trike.AssetType, trike.SerialNumber, trike.DeploymentLocation!));

        var noDescription = await h.Nap(s => s.RecordAssetAsync(app, Tricycle("OT-1") with { AssetType = "Other" }, Credit, Name(Credit)));
        Assert.Contains("Describe", noDescription.Error);
        var cold = await h.AssetAsync(app, Tricycle("CR-1") with { AssetType = "Other", OtherDescription = "Solar cold room" });
        Assert.Equal(("Other", "Solar cold room"), (cold.AssetType, cold.OtherDescription!));
        Assert.Contains("solar irrigation kit", (await h.Nap(s => s.RecordAssetAsync(app, Tricycle("ZZ-1") with { AssetType = "Diesel pump" }, Credit, Name(Credit)))).Error);
        Assert.Equal(2, (await h.Nap(s => s.AssetsAsync(app))).Data!.Count);
    }

    // ── The ESP's credit (NAP-005) and booking (NAP-006) ─────────────────────────────────────

    [Fact]
    public async Task NAP_005_ADP_022_DOD_10_the_ESPs_credit_decision_is_the_ESPs_alone_and_never_decided_by_its_raiser()
    {
        var (h, app) = await ReceivedAsync(nameof(NAP_005_ADP_022_DOD_10_the_ESPs_credit_decision_is_the_ESPs_alone_and_never_decided_by_its_raiser));
        var farmer1 = await h.ParticipantIdAsync(ProgrammeParticipantType.Farmer, Farmer1);

        // Farmer eligibility never becomes part of the ESP's credit: farmers get no sub-limits.
        var withFarmers = await h.Run(s => s.RaiseCreditApprovalAsync(app, Proposal() with { SubLimits = [new(farmer1, 1_000_000m)] }, Credit, Name(Credit)));
        Assert.Contains("never sub-borrowers", withFarmers.Error);
        // A NAPEIFP policy lends to the ESP only; a cooperative structure is refused when it is proposed.
        Assert.Contains("ESP", (await h.Run(s => s.ProposePolicyAsync(h.SolarPolicy(borrower: "Cooperative") with { PolicyCode = "NAP-X" }, Risk, Name(Risk)))).Error);

        var raised = await h.Run(s => s.RaiseCreditApprovalAsync(app, Proposal(), Credit, Name(Credit)));
        Assert.True(raised.IsSuccess, raised.Error);
        // The officer who raised it, and an administrator, decide nothing.
        Assert.False((await h.Run(s => s.DecideCreditAsync(app, true, "mine", Credit, Name(Credit)))).IsSuccess);
        Assert.False((await h.Run(s => s.DecideCreditAsync(app, true, "admin", Admin, Name(Admin)))).IsSuccess);
        Assert.True((await h.Run(s => s.DecideCreditAsync(app, true, "ok", FcMaker, Name(FcMaker)))).IsSuccess);
        var approved = await h.Run(s => s.DecideCreditAsync(app, true, "ok", FcChecker, Name(FcChecker)));
        Assert.Equal(("Approved", "Esp", 20_000_000m), (approved.Data!.Status, approved.Data.BorrowerModel!, approved.Data.ApprovedAmount!.Value));
        var approval = await h.Read(db => db.ApprovalRequests.AsNoTracking().SingleAsync(r => r.ActionType == ApprovalActionType.ProgrammeCreditApproval));
        Assert.Equal((app, "NAPEIFP-SOLAR-2027"), (approval.FacilityId, approval.Programme));
    }

    [Fact]
    public async Task NAP_006_FR_009_ADP_023_ADP_028_the_ESP_facility_books_once_through_the_shared_booking_and_a_timeout_is_read_back()
    {
        var (h, app) = await ReceivedAsync(nameof(NAP_006_FR_009_ADP_023_ADP_028_the_ESP_facility_books_once_through_the_shared_booking_and_a_timeout_is_read_back));
        h.Switches.On[FinancialSwitchNames.FacilityBookingReconciliation] = null;
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));

        // Booking needs the two-person booking request switched on for NAPEIFP.
        h.Off(FinancialSwitchNames.FacilityBookingMakerChecker);
        Assert.Equal(ProgrammeFacilityBooking.MakerCheckerRequired, (await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)))).Error);
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);

        // NAP-004 as a booking condition: the financed assets must be recorded first.
        var noAssets = await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        Assert.False(noAssets.IsSuccess);
        await h.AssetAsync(app, Solar());
        var raised = await h.Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(raised.IsSuccess, raised.Error);
        // The booking maker cannot approve their own request.
        Assert.False((await h.Book(b => b.DecideBookingRequestAsync(mapping.Id, raised.Data!.BookingRequestId!.Value, true, null, Officer, Name(Officer)))).IsSuccess);
        Assert.True((await h.Book(b => b.DecideBookingRequestAsync(mapping.Id, raised.Data!.BookingRequestId!.Value, true, null, Gm, Name(Gm)))).IsSuccess);

        h.Sim.TimeoutAfterCommit("disburse");
        for (var i = 0; i < 10; i++)
            h.Sim.RejectNext("read", System.Net.HttpStatusCode.ServiceUnavailable, "Core banking is unavailable.");
        await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        h.Sim.ClearFaults();
        Assert.Equal(CreditFacilityStatus.PendingReconciliation, Assert.Single(await h.FacilitiesAsync()).Status);

        // A restart: the read-back finds the same loan; nothing is booked again.
        Assert.True((await h.Book(b => b.ReadBackAsync(mapping.Id, Officer, Name(Officer)))).IsSuccess);
        Assert.True((await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)))).IsSuccess);
        Assert.Equal(1, h.LoanCreates);
        Assert.Single(h.Sim.LoansOfClient(h.EspClient.Id));
        Assert.Equal(CreditFacilityStatus.Active, Assert.Single(await h.FacilitiesAsync()).Status);
        Assert.Equal(ProgrammeFacilityMappingStatus.Booked, Assert.Single(await h.MappingsAsync(app)).Status);
    }

    [Fact]
    public async Task NAP_007_the_ESPs_schedule_is_core_bankings_and_is_previewed_as_indicative()
    {
        var (h, app) = await ReceivedAsync(nameof(NAP_007_the_ESPs_schedule_is_core_bankings_and_is_previewed_as_indicative));
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));

        var preview = await h.Run(s => s.PreviewScheduleAsync(mapping.Id, new DateOnly(2027, 1, 5)));

        Assert.True(preview.IsSuccess, preview.Error);
        Assert.True(preview.Data!.Indicative);
        Assert.True(preview.Data.FromCoreBanking);
        Assert.Equal(12, preview.Data.Lines.Count);
        Assert.Equal(20_000_000m, preview.Data.Lines.Sum(l => l.Principal), 0);
        Assert.True(preview.Data.ShapeMatchesPolicy, string.Join(" ", preview.Data.ShapeProblems));
        Assert.Equal(SolarProductId, preview.Data.CbsProductId);
    }

    // ── The REA subsidy (NAP-008, NAP-SUBSIDY, ADP-012, ADP-013) ─────────────────────────────

    private static async Task<NapeifpSubsidyDto> EntitledAsync(NapeifpHarness h, Guid assetId)
    {
        var recorded = await h.Nap(s => s.RecordEntitlementAsync(assetId, 60m, "Kit installed and pumping 30 days; farmer trained.", "REA/SUB/2027/0007",
            FcMaker, Name(FcMaker)));
        Assert.True(recorded.IsSuccess, recorded.Error);
        var approved = await h.Nap(s => s.DecideEntitlementAsync(recorded.Data!.Id, true, null, FcChecker, Name(FcChecker)));
        Assert.True(approved.IsSuccess, approved.Error);
        return approved.Data!;
    }

    private static async Task InstalledAsync(NapeifpHarness h, Guid assetId)
    {
        Assert.True((await h.Nap(s => s.RecordInstallationAsync(assetId, "INST-77", new DateOnly(2026, 12, 6), "sha256:aa", "Commissioning report signed by the farmer.",
            Credit, Name(Credit)))).IsSuccess);
        Assert.True((await h.Nap(s => s.VerifyInstallationAsync(assetId, true, null, Risk, Name(Risk)))).IsSuccess);
    }

    /// <summary>Entitled, KPI verified, installed, claimed and a receipt confirmed by two people.</summary>
    private static async Task<NapeifpSubsidyDto> ReceivedSubsidyAsync(NapeifpHarness h, Guid assetId, decimal received = 1_200_000m)
    {
        var s = await EntitledAsync(h, assetId);
        Assert.True((await h.Nap(x => x.RecordKpiAsync(s.Id, "KPI-REP-1", new DateOnly(2026, 12, 5), "Thirty days' pumping logs.", Credit, Name(Credit)))).IsSuccess);
        Assert.True((await h.Nap(x => x.VerifyKpiAsync(s.Id, true, null, Risk, Name(Risk)))).IsSuccess);
        await InstalledAsync(h, assetId);
        var claimed = await h.Nap(x => x.ClaimAsync(s.Id, "REA-CLAIM-1", 2_000_000m, new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)));
        Assert.True(claimed.IsSuccess, claimed.Error);
        Assert.True((await h.Nap(x => x.RecordReceiptAsync(s.Id, received, "BOA-REA-CR-1", new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)))).IsSuccess);
        var confirmed = await h.Nap(x => x.ConfirmReceiptAsync(s.Id, true, null, FcChecker, Name(FcChecker)));
        Assert.True(confirmed.IsSuccess, confirmed.Error);
        return confirmed.Data!;
    }

    [Fact]
    public async Task ADP_012_NAP_008_an_approved_entitlement_is_not_cash_and_never_reduces_principal()
    {
        var h = new NapeifpHarness(nameof(ADP_012_NAP_008_an_approved_entitlement_is_not_cash_and_never_reduces_principal));
        var (app, _, facility, asset) = await h.BookedAsync();
        var outstanding = h.Sim.FindLoan(facility.CbsLoanId!.Value)!.TotalOutstanding;

        // The entitlement is capped by the policy (60% of the gross cost) and approved by a second person.
        Assert.Contains("at most the policy's 60%",
            (await h.Nap(s => s.RecordEntitlementAsync(asset.Id, 61m, "KPIs", "REA/SUB/1", FcMaker, Name(FcMaker)))).Error);
        var recorded = await h.Nap(s => s.RecordEntitlementAsync(asset.Id, 60m, "KPIs", "REA/SUB/1", Both, Name(Both)));
        Assert.Equal((2_400_000m, "EntitlementPending"), (recorded.Data!.EntitlementAmount, recorded.Data.Status));
        Assert.Contains("second person", (await h.Nap(s => s.DecideEntitlementAsync(recorded.Data.Id, true, null, Both, Name(Both)))).Error);
        Assert.Contains("one asset is subsidised once", (await h.Nap(s => s.RecordEntitlementAsync(asset.Id, 50m, "KPIs", "REA/SUB/2", FcMaker, Name(FcMaker)))).Error,
            StringComparison.OrdinalIgnoreCase);
        var entitled = await h.Nap(s => s.DecideEntitlementAsync(recorded.Data.Id, true, null, Risk, Name(Risk)));
        Assert.Equal(("Entitled", 0m, 0m, 0m), (entitled.Data!.Status, entitled.Data.ReceivedAmount, entitled.Data.HeldSeparately, entitled.Data.AppliedToPrincipal));

        // An approved entitlement is not cash: no receipt can be recorded and nothing can be applied until it is claimed and received.
        Assert.Contains("not cash", (await h.Nap(s => s.RecordReceiptAsync(recorded.Data.Id, 100m, "BANK-1", new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)))).Error);
        Assert.False((await h.Nap(s => s.RequestTreatmentAsync(recorded.Data.Id, 100m, "early", FcMaker, Name(FcMaker)))).IsSuccess);

        // Core banking's loan is exactly as booked, and the reconciliation finds nothing netted into it.
        Assert.Equal(outstanding, h.Sim.FindLoan(facility.CbsLoanId!.Value)!.TotalOutstanding);
        Assert.Empty(h.Sim.TransactionsOf(facility.CbsLoanId!.Value).Where(t => t.Type == SimTransactionType.GoodwillCredit));
        var recon = await h.Nap(s => s.ReconcileAsync(app, FcMaker, Name(FcMaker)));
        Assert.True(recon.IsSuccess, recon.Error);
        Assert.Empty(recon.Data!.Findings);
    }

    [Fact]
    public async Task NAP_SUBSIDY_NAP_009_each_subsidy_step_is_held_separately_on_its_own_ledger_and_a_claim_needs_verified_installation()
    {
        var h = new NapeifpHarness(nameof(NAP_SUBSIDY_NAP_009_each_subsidy_step_is_held_separately_on_its_own_ledger_and_a_claim_needs_verified_installation));
        var (app, _, facility, asset) = await h.BookedAsync();
        var outstanding = h.Sim.FindLoan(facility.CbsLoanId!.Value)!.TotalOutstanding;
        var s = await EntitledAsync(h, asset.Id);

        // The KPI completion: one person records it, a different one verifies it.
        Assert.True((await h.Nap(x => x.RecordKpiAsync(s.Id, "KPI-REP-1", new DateOnly(2026, 12, 5), "Pumping logs.", Both, Name(Both)))).IsSuccess);
        Assert.Contains("second person", (await h.Nap(x => x.VerifyKpiAsync(s.Id, true, null, Both, Name(Both)))).Error);
        Assert.True((await h.Nap(x => x.VerifyKpiAsync(s.Id, true, null, Risk, Name(Risk)))).IsSuccess);

        // NAP-009: nothing is claimed for an asset whose installation is not verified, and the gap is raised on the asset (it holds nothing else).
        var unverified = await h.Nap(x => x.ClaimAsync(s.Id, "REA-CLAIM-1", 2_000_000m, new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)));
        Assert.Contains("installation evidence", unverified.Error);
        var missing = Assert.Single(await h.ExceptionsAsync(asset.Id));
        Assert.Equal(ServicingExceptionType.ProgrammeMissingInstallationEvidence, missing.ExceptionType);
        Assert.Empty((await h.ExceptionsAsync(facility.Id)).Where(x => x.ExceptionType == ServicingExceptionType.ProgrammeMissingInstallationEvidence));
        Assert.True((await h.Nap(x => x.RecordInstallationAsync(asset.Id, "INST-77", new DateOnly(2026, 12, 6), "sha256:aa", "Commissioning report.", Credit,
            Name(Credit)))).IsSuccess);
        Assert.Contains("second person", (await h.Nap(x => x.VerifyInstallationAsync(asset.Id, true, null, Credit, Name(Credit)))).Error);
        Assert.True((await h.Nap(x => x.VerifyInstallationAsync(asset.Id, true, null, Risk, Name(Risk)))).IsSuccess);

        // The claim: within the entitlement, and still no money.
        Assert.Contains("at most the approved entitlement",
            (await h.Nap(x => x.ClaimAsync(s.Id, "REA-CLAIM-1", 2_400_000.01m, new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)))).Error);
        var claimed = await h.Nap(x => x.ClaimAsync(s.Id, "REA-CLAIM-1", 2_000_000m, new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)));
        Assert.Equal(("Claimed", 2_000_000m, 0m), (claimed.Data!.Status, claimed.Data.ClaimedAmount, claimed.Data.ReceivedAmount));

        // The receipt: recorded by Financial Control's maker, confirmed by its checker; never more than the claim.
        Assert.Contains("at most", (await h.Nap(x => x.RecordReceiptAsync(s.Id, 2_000_000.01m, "BOA-REA-CR-1", new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)))).Error);
        Assert.True((await h.Nap(x => x.RecordReceiptAsync(s.Id, 1_200_000m, "BOA-REA-CR-1", new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)))).IsSuccess);
        var pending = (await h.Nap(x => x.SubsidiesAsync(app))).Data!.Single();
        Assert.Equal((0m, 1_200_000m), (pending.ReceivedAmount, pending.PendingReceiptAmount!.Value));
        Assert.False((await h.Nap(x => x.ConfirmReceiptAsync(s.Id, true, null, FcMaker, Name(FcMaker)))).IsSuccess);
        var confirmed = await h.Nap(x => x.ConfirmReceiptAsync(s.Id, true, null, FcChecker, Name(FcChecker)));
        Assert.Equal(("Received", 1_200_000m, 1_200_000m, 0m), (confirmed.Data!.Status, confirmed.Data.ReceivedAmount, confirmed.Data.HeldSeparately,
            confirmed.Data.AppliedToPrincipal));
        // One REA payment counts once.
        Assert.Contains("counts once", (await h.Nap(x => x.RecordReceiptAsync(s.Id, 100m, "BOA-REA-CR-1", new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)))).Error);

        // Each step is its own ledger row, and the ledger reconciles.
        Assert.Equal(["EntitlementRecorded", "EntitlementApproved", "KpiRecorded", "KpiVerified", "Claimed", "ReceiptRecorded", "ReceiptConfirmed"],
            confirmed.Data.Ledger.Select(e => e.EntryType).ToArray());
        Assert.Empty(confirmed.Data.LedgerProblems);

        // The policy's rule here holds the subsidy apart from the loan: nothing reduces principal, and core banking is untouched (NAP-008).
        var treatment = await h.Nap(x => x.RequestTreatmentAsync(s.Id, 500_000m, "apply", FcMaker, Name(FcMaker)));
        Assert.Contains("No principal is reduced without an approved accounting and financing rule", treatment.Error);
        Assert.Equal(outstanding, h.Sim.FindLoan(facility.CbsLoanId!.Value)!.TotalOutstanding);
        Assert.Empty(await h.Read(db => db.ApprovalRequests.AsNoTracking().Where(r => r.ActionType == ApprovalActionType.ProgrammeSubsidyTreatment).ToListAsync()));
        var recon = await h.Nap(x => x.ReconcileAsync(app, FcMaker, Name(FcMaker)));
        Assert.Empty(recon.Data!.Findings);
    }

    [Fact]
    public async Task ADP_013_DOD_08_ADP_022_a_confirmed_receipt_reduces_principal_only_under_the_approved_rule_through_four_stages_and_one_posting()
    {
        var h = new NapeifpHarness(nameof(ADP_013_DOD_08_ADP_022_a_confirmed_receipt_reduces_principal_only_under_the_approved_rule_through_four_stages_and_one_posting));
        var (app, _, facility, asset) = await h.BookedAsync(treatment: "ApplyConfirmedReceiptToPrincipal");
        h.On(FinancialSwitchNames.PostingOrchestratorEnabled, FinancialSwitchNames.LoanRepaymentEngineEnabled, FinancialSwitchNames.ApprovalEngineEnabled,
            FinancialSwitchNames.NapeifpRepaymentAdapterEnabled, FinancialSwitchNames.FacilityBookingMakerChecker);
        await h.MapAdjustmentAsync();
        var s = await ReceivedSubsidyAsync(h, asset.Id);
        var loanId = facility.CbsLoanId!.Value;
        var before = h.Sim.FindLoan(loanId)!.TotalOutstanding;

        // Never more than was confirmed received; only Financial Control's maker asks.
        Assert.Contains("at most", (await h.Nap(x => x.RequestTreatmentAsync(s.Id, 1_200_000.01m, "too much", FcMaker, Name(FcMaker)))).Error);
        Assert.False((await h.Nap(x => x.RequestTreatmentAsync(s.Id, 1_000_000m, "credit officer", Credit, Name(Credit)))).IsSuccess);
        var asked = await h.Nap(x => x.RequestTreatmentAsync(s.Id, 1_000_000m, "REA paid; BOA's rule applies it to principal.", FcMaker, Name(FcMaker)));
        Assert.True(asked.IsSuccess, asked.Error);
        Assert.Equal((1_000_000m, 200_000m), (asked.Data!.TreatmentPendingAmount, asked.Data.HeldSeparately));
        var approval = await h.Read(db => db.ApprovalRequests.AsNoTracking().SingleAsync(r => r.ActionType == ApprovalActionType.ProgrammeSubsidyTreatment));
        Assert.Equal(4, ApprovalRoles.FromCsv(approval.RequiredStagesCsv).Count);
        Assert.Equal((facility.Id, 1_000_000m), (approval.FacilityId, approval.Amount));
        Assert.Equal(before, h.Sim.FindLoan(loanId)!.TotalOutstanding);

        // The requester decides no stage, nor does an administrator; four different people do.
        Assert.False((await h.Nap(x => x.DecideTreatmentAsync(s.Id, true, "mine", FcMaker, Name(FcMaker)))).IsSuccess);
        Assert.False((await h.Nap(x => x.DecideTreatmentAsync(s.Id, true, "admin", Admin, Name(Admin)))).IsSuccess);
        foreach (var who in new[] { IcMaker, IcChecker, FcMaker2 })
        {
            var step = await h.Nap(x => x.DecideTreatmentAsync(s.Id, true, "checked", who, Name(who)));
            Assert.True(step.IsSuccess, step.Error);
            Assert.Equal(before, h.Sim.FindLoan(loanId)!.TotalOutstanding);
        }
        var done = await h.Nap(x => x.DecideTreatmentAsync(s.Id, true, "approved", FcChecker, Name(FcChecker)));
        Assert.True(done.IsSuccess, done.Error);

        // One FT-008 posting, made by the orchestrator under the approval and confirmed by core banking.
        Assert.Equal((1_000_000m, 0m, 200_000m, "Received"), (done.Data!.AppliedToPrincipal, done.Data.TreatmentPendingAmount, done.Data.HeldSeparately, done.Data.Status));
        var credit = Assert.Single(h.Sim.TransactionsOf(loanId), t => t.Type == SimTransactionType.GoodwillCredit);
        Assert.Equal(1_000_000m, credit.Amount);
        Assert.Equal(before - 1_000_000m, h.Sim.FindLoan(loanId)!.TotalOutstanding);
        var posting = await h.Read(db => db.FinancialPostingInstructions.AsNoTracking().SingleAsync(i => i.FacilityId == facility.Id));
        Assert.Equal((FinancialTransactionType.FinancialAdjustment, PostingStatus.Confirmed, approval.Id), (posting.TransactionType, posting.Status, posting.ApprovalRequestId!.Value));

        // Following it again changes nothing and posts nothing twice; the ledger, the posting and core banking reconcile.
        var again = await h.Nap(x => x.SyncTreatmentAsync(s.Id, FcMaker, Name(FcMaker)));
        Assert.Equal(1_000_000m, again.Data!.AppliedToPrincipal);
        Assert.Single(h.Sim.TransactionsOf(loanId), t => t.Type == SimTransactionType.GoodwillCredit);
        Assert.Empty(again.Data.LedgerProblems);
        Assert.Equal("TreatmentApplied", again.Data.Ledger.Last().EntryType);
        var recon = await h.Nap(x => x.ReconcileAsync(app, FcMaker, Name(FcMaker)));
        Assert.Empty(recon.Data!.Findings);
    }

    [Fact]
    public async Task NAP_SUBSIDY_a_rejected_treatment_posting_that_later_lands_is_applied_once_and_never_netted_twice()
    {
        var h = new NapeifpHarness(nameof(NAP_SUBSIDY_a_rejected_treatment_posting_that_later_lands_is_applied_once_and_never_netted_twice));
        var (app, _, facility, asset) = await h.BookedAsync(treatment: "ApplyConfirmedReceiptToPrincipal");
        h.On(FinancialSwitchNames.PostingOrchestratorEnabled, FinancialSwitchNames.LoanRepaymentEngineEnabled, FinancialSwitchNames.ApprovalEngineEnabled,
            FinancialSwitchNames.NapeifpRepaymentAdapterEnabled, FinancialSwitchNames.FacilityBookingMakerChecker);
        await h.MapAdjustmentAsync();
        var s = await ReceivedSubsidyAsync(h, asset.Id);
        var loanId = facility.CbsLoanId!.Value;
        var before = h.Sim.FindLoan(loanId)!.TotalOutstanding;

        Assert.True((await h.Nap(x => x.RequestTreatmentAsync(s.Id, 1_000_000m, "REA paid; apply it.", FcMaker, Name(FcMaker)))).IsSuccess);
        foreach (var who in new[] { IcMaker, IcChecker, FcMaker2 })
            Assert.True((await h.Nap(x => x.DecideTreatmentAsync(s.Id, true, "checked", who, Name(who)))).IsSuccess);
        // Core banking refuses the FT-008: the amount is held apart again, but the posting is not forgotten.
        h.Sim.RejectNext("goodwillcredit", System.Net.HttpStatusCode.BadRequest, "The parameter `transactionAmount` is invalid.");
        var refused = await h.Nap(x => x.DecideTreatmentAsync(s.Id, true, "approved", FcChecker, Name(FcChecker)));
        Assert.True(refused.IsSuccess, refused.Error);
        Assert.Equal((0m, 0m, 1_200_000m), (refused.Data!.AppliedToPrincipal, refused.Data.TreatmentPendingAmount, refused.Data.HeldSeparately));
        var posting = await h.Read(db => db.FinancialPostingInstructions.AsNoTracking().SingleAsync(i => i.FacilityId == facility.Id));
        Assert.Equal(PostingStatus.Rejected, posting.Status);
        Assert.True(NapeifpProgrammeService.CouldStillConfirm(posting));
        Assert.Equal(before, h.Sim.FindLoan(loanId)!.TotalOutstanding);

        // A second treatment for the same money is refused while the first posting could still land.
        var second = await h.Nap(x => x.RequestTreatmentAsync(s.Id, 1_000_000m, "try again", FcMaker, Name(FcMaker)));
        Assert.Contains("could still reach core banking", second.Error);
        Assert.Single(await h.Read(db => db.ApprovalRequests.AsNoTracking().Where(r => r.ActionType == ApprovalActionType.ProgrammeSubsidyTreatment).ToListAsync()));

        // The controlled retry under the same reference lands: following the treatment applies it, once.
        Assert.True((await h.Read(db => h.Orchestrator(db).RetryAsync(posting.Id, "Funmi", "Core banking's parameter issue was fixed."))).IsSuccess);
        var sent = await h.Read(db => h.Orchestrator(db).SendAsync(posting.Id));
        Assert.True(sent.IsSuccess, sent.Error);
        await h.Read(db => h.Orchestrator(db).ResolveAsync(posting.Id));
        Assert.Equal(PostingStatus.Confirmed, (await h.Read(db => db.FinancialPostingInstructions.AsNoTracking().SingleAsync(i => i.Id == posting.Id))).Status);
        var late = await h.Nap(x => x.SyncTreatmentAsync(s.Id, FcMaker, Name(FcMaker)));
        Assert.True(late.IsSuccess, late.Error);
        Assert.Equal((1_000_000m, 0m, 200_000m), (late.Data!.AppliedToPrincipal, late.Data.TreatmentPendingAmount, late.Data.HeldSeparately));
        Assert.Empty(late.Data.LedgerProblems);
        Assert.Single(late.Data.Ledger, e => e.EntryType == "TreatmentApplied");
        Assert.Single(h.Sim.TransactionsOf(loanId), t => t.Type == SimTransactionType.GoodwillCredit);
        Assert.Equal(before - 1_000_000m, h.Sim.FindLoan(loanId)!.TotalOutstanding);
        // Following it again counts nothing twice; nor can the applied money be asked for again.
        Assert.Equal(1_000_000m, (await h.Nap(x => x.SyncTreatmentAsync(s.Id, FcMaker, Name(FcMaker)))).Data!.AppliedToPrincipal);
        Assert.Contains("at most", (await h.Nap(x => x.RequestTreatmentAsync(s.Id, 1_000_000m, "again", FcMaker, Name(FcMaker)))).Error);

        // A difference raised on the subsidy (not the loan) holds its treatment: refused up front, and the approval gate finds it too.
        await h.Read(async db =>
        {
            db.ServicingReconciliationExceptions.Add(ServicingReconciliationException.Open(s.Id, s.AssetReference, ServicingExceptionType.ProgrammeUnverifiedSubsidy,
                ServicingExceptionSeverity.High, "ledger agrees", "it does not", "REA subsidy does not reconcile.", null, h.Clock.Now,
                "Programme Operations", $"NAP:SUB:{s.Id:N}"));
            return await db.SaveChangesAsync();
        });
        var held = await h.Nap(x => x.RequestTreatmentAsync(s.Id, 100_000m, "the rest", FcMaker, Name(FcMaker)));
        Assert.Contains("open difference", held.Error);
        var approval = await h.Read(db => db.ApprovalRequests.AsNoTracking().SingleAsync(r => r.ActionType == ApprovalActionType.ProgrammeSubsidyTreatment));
        var gate = await h.Read(db => h.ApprovalGate(db).VerifyAsync(approval.Id, approval.Version, approval.Amount, facility.Id,
            ApprovalActionType.ProgrammeSubsidyTreatment, default, approval.ExecutionClaimKey));
        Assert.Equal(CRMS.Application.Approvals.ApprovalGateOutcome.ReconciliationHold, gate.Outcome);
    }

    [Fact]
    public async Task NAP_009_an_asset_without_verified_installation_after_the_policy_days_is_raised_on_the_asset_only()
    {
        var h = new NapeifpHarness(nameof(NAP_009_an_asset_without_verified_installation_after_the_policy_days_is_raised_on_the_asset_only));
        var (app, _, facility, asset) = await h.BookedAsync();

        Assert.Empty((await h.Nap(s => s.ReconcileAsync(app, FcMaker, Name(FcMaker)))).Data!.Findings);

        // Ninety days (the bank's NapeifpInstallationEvidenceDays default) after disbursement with no verified installation record.
        h.Clock.Now = h.Clock.Now.AddDays(91);
        var late = await h.Nap(s => s.ReconcileAsync(app, FcMaker, Name(FcMaker)));
        Assert.Contains(late.Data!.Findings, f => f.Contains("no verified installation evidence"));
        var x = Assert.Single(await h.ExceptionsAsync(asset.Id));
        Assert.Equal((ServicingExceptionType.ProgrammeMissingInstallationEvidence, ServicingExceptionStatus.Open), (x.ExceptionType, x.Status));
        // Held on the asset, it never holds the ESP's loan or its own cure: the installation can still be recorded and verified.
        Assert.Empty(await h.ExceptionsAsync(facility.Id));
        Assert.True((await h.Nap(s => s.RecordInstallationAsync(asset.Id, "INST-9", new DateOnly(2027, 1, 2), null, "Late commissioning.", Credit, Name(Credit)))).IsSuccess);
        Assert.True((await h.Nap(s => s.VerifyInstallationAsync(asset.Id, true, null, Risk, Name(Risk)))).IsSuccess);
        // Never cleared by a read: two people resolve it in the register.
        Assert.True(ServicingReconciliationRules.IsProgrammeCheck(ServicingExceptionType.ProgrammeMissingInstallationEvidence));
        Assert.True(ServicingReconciliationRules.IsProgrammeCheck(ServicingExceptionType.ProgrammeUnverifiedSubsidy));
    }

    // ── Collections (NAP-010, ADP-014, A19-CHAN) ────────────────────────────────────────────

    [Fact]
    public async Task ADP_014_NAP_010_CS_XPROG_a_virtual_account_collection_reaches_the_ESP_facility_and_is_attributed_to_its_asset_and_farmer()
    {
        var options = new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase($"NapVa_{Guid.NewGuid()}").Options;
        CRMSDbContext Make() => new(options);
        var h = new NapeifpHarness(nameof(ADP_014_NAP_010_CS_XPROG_a_virtual_account_collection_reaches_the_ESP_facility_and_is_attributed_to_its_asset_and_farmer), Make);
        var app = await h.ReceivedAsync();
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));

        // The ESP's loan as the shared cash route sees it: the facility sourced from the mapping, booked in core banking, on an approved
        // collection account of the shared route.
        var cash = await CashHarness.StartAsync(make: Make, track: FacilityTrack.Napeifp, sourceId: mapping.Id, facilityReference: mapping.FacilityReference);
        await h.Read(async db =>
        {
            var repo = new ProgrammeRepository(db);
            var m = (await repo.GetMappingAsync(mapping.Id))!;
            var f = (await new CreditFacilityRepository(db).GetByIdAsync(cash.FacilityId))!;
            Assert.True(m.LinkFacility(f, h.Clock.Now).IsSuccess);
            Assert.True(m.MarkBooked(f, h.Clock.Now));
            return await repo.TrySaveAsync();
        });

        // Finance's approved virtual account for NAPEIFP, naming the ESP's facility, linked to the kit the farmer leases.
        var proposed = await cash.ProposeAccountAsync(CashCollectionAccountKind.VirtualAccount, "9900777001", parent: CashHarness.CollectionAccount,
            facilityReference: mapping.FacilityReference, programme: "NAPEIFP");
        Assert.True(proposed.IsSuccess, proposed.Error);
        Assert.True((await cash.DecideAccountAsync(proposed.Data!.Id, true, ApprovalHarness.FcChecker)).IsSuccess);
        var asset = await h.AssetAsync(app, Solar());
        var farmer1 = await h.ParticipantIdAsync(ProgrammeParticipantType.Farmer, Farmer1);
        // The lease began before the receipt below (4 Dec): a collection is the farmer's only for days the farmer held the kit.
        Assert.True((await h.Nap(s => s.AssignBeneficiaryAsync(asset.Id, new(farmer1, 24, new DateOnly(2026, 12, 1), 150_000m), Credit, Name(Credit)))).IsSuccess);
        var linked = await h.Nap(s => s.LinkVirtualAccountAsync(asset.Id, CashHarness.Bank, "9900777001", Credit, Name(Credit)));
        Assert.True(linked.IsSuccess, linked.Error);
        var other = await h.AssetAsync(app, Tricycle());
        Assert.Contains("already linked", (await h.Nap(s => s.LinkVirtualAccountAsync(other.Id, CashHarness.Bank, "9900777001", Credit, Name(Credit)))).Error);

        // The farmer pays into the kit's virtual account; the shared route matches the bank line to the ESP's facility by that account.
        var imported = await cash.ImportAsync(CashHarness.Csv(CashHarness.Row("VA-NAP-1", 150_000m, va: "9900777001")));
        Assert.True(imported.IsSuccess, imported.Error);
        var line = await cash.LineAsync("VA-NAP-1");
        Assert.Equal((cash.FacilityId, (CashMatchMethod?)CashMatchMethod.VirtualAccount), (line.FacilityId!.Value, line.MatchMethod));

        // Attributed to the kit and its farmer on the ESP's facility, once; no money moved by it.
        var run = await h.Nap(s => s.AttributeVirtualAccountCollectionsAsync(cash.FacilityId, FcMaker, Name(FcMaker)));
        Assert.True(run.IsSuccess, run.Error);
        Assert.Equal((1, 0, 0, 0), (run.Data!.Attributed, run.Data.AlreadyAttributed, run.Data.NoAssetForAccount, run.Data.Mismatched));
        var attribution = Assert.Single((await h.Run(s => s.AttributionsAsync(cash.FacilityId))).Data!);
        Assert.Equal((Farmer1, 150_000m, "VirtualAccount", asset.Reference), (attribution.MemberId, attribution.Amount, attribution.Method, attribution.AssetReference!));
        var rerun = await h.Nap(s => s.AttributeVirtualAccountCollectionsAsync(cash.FacilityId, FcMaker, Name(FcMaker)));
        Assert.Equal((0, 1), (rerun.Data!.Attributed, rerun.Data.AlreadyAttributed));
        Assert.Single((await h.Run(s => s.AttributionsAsync(cash.FacilityId))).Data!);

        // CS-XPROG: an account collecting for NAPEIFP never pays another programme's loan, nor a CPF account a NAPEIFP one.
        Assert.False(SwitchProgrammes.Covers(SwitchProgrammes.Napeifp, "CPF-ONION-2027"));
        Assert.False(SwitchProgrammes.Covers(SwitchProgrammes.Cpf, "NAPEIFP-SOLAR-2027"));
        Assert.True(SwitchProgrammes.Covers(SwitchProgrammes.Napeifp, "NAPEIFP-SOLAR-2027"));
    }

    [Fact]
    public async Task NAP_010_NAP_003_a_collection_is_attributed_to_the_farmer_who_held_the_asset_on_its_value_date_and_a_day_with_nobody_is_left_for_staff()
    {
        var options = new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase($"NapVaDated_{Guid.NewGuid()}").Options;
        CRMSDbContext Make() => new(options);
        var h = new NapeifpHarness(nameof(NAP_010_NAP_003_a_collection_is_attributed_to_the_farmer_who_held_the_asset_on_its_value_date_and_a_day_with_nobody_is_left_for_staff), Make);
        var app = await h.ReceivedAsync();
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));
        var cash = await CashHarness.StartAsync(make: Make, track: FacilityTrack.Napeifp, sourceId: mapping.Id, facilityReference: mapping.FacilityReference);
        await h.Read(async db =>
        {
            var repo = new ProgrammeRepository(db);
            var m = (await repo.GetMappingAsync(mapping.Id))!;
            var f = (await new CreditFacilityRepository(db).GetByIdAsync(cash.FacilityId))!;
            Assert.True(m.LinkFacility(f, h.Clock.Now).IsSuccess);
            Assert.True(m.MarkBooked(f, h.Clock.Now));
            return await repo.TrySaveAsync();
        });
        var proposed = await cash.ProposeAccountAsync(CashCollectionAccountKind.VirtualAccount, "9900777002", parent: CashHarness.CollectionAccount,
            facilityReference: mapping.FacilityReference, programme: "NAPEIFP");
        Assert.True((await cash.DecideAccountAsync(proposed.Data!.Id, true, ApprovalHarness.FcChecker)).IsSuccess);
        var asset = await h.AssetAsync(app, Solar());
        var a = await h.ParticipantIdAsync(ProgrammeParticipantType.Farmer, Farmer1);
        var b = await h.ParticipantIdAsync(ProgrammeParticipantType.Farmer, Farmer2);

        // Farmer A leases the kit from March; the lease is terminated and farmer B takes it from April; B's lease is terminated at the end of June.
        Assert.True((await h.Nap(s => s.AssignBeneficiaryAsync(asset.Id, new(a, 24, new DateOnly(2026, 3, 1), 150_000m), Credit, Name(Credit)))).IsSuccess);
        Assert.True((await h.Nap(s => s.LinkVirtualAccountAsync(asset.Id, CashHarness.Bank, "9900777002", Credit, Name(Credit)))).IsSuccess);
        h.Clock.Now = h.Clock.Now.AddMinutes(1);
        Assert.True((await h.Nap(s => s.EndLeaseAsync(asset.Id, false, new DateOnly(2026, 4, 1), Credit, Name(Credit)))).IsSuccess);
        h.Clock.Now = h.Clock.Now.AddMinutes(1);
        Assert.True((await h.Nap(s => s.AssignBeneficiaryAsync(asset.Id, new(b, 24, new DateOnly(2026, 4, 1), 150_000m), Credit, Name(Credit)))).IsSuccess);
        h.Clock.Now = h.Clock.Now.AddMinutes(1);
        Assert.True((await h.Nap(s => s.EndLeaseAsync(asset.Id, false, new DateOnly(2026, 6, 30), Credit, Name(Credit)))).IsSuccess);

        // Receipts dated in March, in April and after B's lease ended, all attributed only now.
        var imported = await cash.ImportAsync(CashHarness.Csv(
            CashHarness.Row("VA-MAR", 100_000m, va: "9900777002", date: "2026-03-15"),
            CashHarness.Row("VA-APR", 120_000m, va: "9900777002", date: "2026-04-20"),
            CashHarness.Row("VA-JUL", 130_000m, va: "9900777002", date: "2026-07-10")));
        Assert.True(imported.IsSuccess, imported.Error);

        var run = await h.Nap(s => s.AttributeVirtualAccountCollectionsAsync(cash.FacilityId, FcMaker, Name(FcMaker)));
        Assert.True(run.IsSuccess, run.Error);
        Assert.Equal((2, 1), (run.Data!.Attributed, run.Data.NoBeneficiaryOnValueDate));
        Assert.Contains(run.Data.Findings, f => f.Contains("VA-JUL") && f.Contains("no beneficiary"));
        var byAmount = (await h.Run(s => s.AttributionsAsync(cash.FacilityId))).Data!.ToDictionary(x => x.Amount, x => x.MemberId);
        Assert.Equal(Farmer1, byAmount[100_000m]);
        Assert.Equal(Farmer2, byAmount[120_000m]);
        // Never to the last farmer: July's receipt waits for staff.
        Assert.False(byAmount.ContainsKey(130_000m));
    }

    [Fact]
    public async Task NAP_010_A19_CHAN_ADP_021_PROG_POST_NAPEIFP_collects_by_bank_transfer_or_virtual_account_and_never_by_grain()
    {
        var h = new NapeifpHarness(nameof(NAP_010_A19_CHAN_ADP_021_PROG_POST_NAPEIFP_collects_by_bank_transfer_or_virtual_account_and_never_by_grain));
        await h.SeedAsync();
        Assert.Contains("bank transfer or virtual account",
            (await h.Run(s => s.ProposePolicyAsync(h.SolarPolicy(channels: ["CASH_OWN_ACCOUNT"]), Risk, Name(Risk)))).Error);
        Assert.Contains("bank transfer or virtual account",
            (await h.Run(s => s.ProposePolicyAsync(h.SolarPolicy(channels: ["BANK_TRANSFER", "GRAIN_OFFSET"], grain: true), Risk, Name(Risk)))).Error);
        var policy = await h.ApprovedPolicyAsync();
        Assert.Equal(["BANK_TRANSFER", "VIRTUAL_ACCOUNT"], policy.RepaymentChannels);
        await h.Read(async db =>
        {
            var adapter = h.Registry(db).ForTrack(FacilityTrack.Napeifp)!;
            var p = (await new ProgrammeRepository(db).GetPolicyAsync(policy.Id))!;
            Assert.True(adapter.ValidateChannel(p, "virtual_account").IsSuccess);
            Assert.True(adapter.ValidateChannel(p, "BANK_TRANSFER").IsSuccess);
            Assert.Contains("not a NAPEIFP repayment route", adapter.ValidateChannel(p, ProgrammeChannels.GrainOffset).Error);
            Assert.False(adapter.ValidateChannel(p, ProgrammeChannels.CashCollectionAccount).IsSuccess);
            return 0;
        });

        // ADP-021: the posting orchestrator refuses grain on a NAPEIFP loan, whoever approved it.
        var p2 = await PostingHarness.StartAsync(track: FacilityTrack.Napeifp);
        var approval = await p2.ApprovedAsync(ApprovalActionType.GrainOffset, 100_000m, "GMP-NAP-1");
        var grain = await p2.SubmitAsync(p2.Draft(FinancialTransactionType.GrainOffset, 100_000m, approval, "GMP-NAP-1"));
        Assert.False(grain.IsSuccess);
        Assert.Contains("Grain repayment is not enabled for NAPEIFP facilities", grain.Error);
        // A bank transfer goes through the shared approval, posting and read-back once (PROG-POST: the posting carries NAPEIFP).
        var posted = await p2.PostAsync(FinancialTransactionType.CashRepayment, 250_000m, ApprovalActionType.ManualCollectionMatch, "BANK-NAP-1");
        Assert.Equal("NAPEIFP-SOLAR-2027", posted.Programme);
        Assert.Single(p2.Sim.TransactionsOf(p2.Loan.Id), t => t.Amount == 250_000m);
    }

    [Fact]
    public async Task NAP_010_CPF_010_a_bank_transfer_is_attributed_to_the_ESP_or_its_farmer_and_asset_once_and_moves_no_money()
    {
        var h = new NapeifpHarness(nameof(NAP_010_CPF_010_a_bank_transfer_is_attributed_to_the_ESP_or_its_farmer_and_asset_once_and_moves_no_money));
        var (app, _, facility, asset) = await h.BookedAsync();
        h.Switches.On[FinancialSwitchNames.ServicingReadBackEnabled] = null;
        var farmer1 = await h.ParticipantIdAsync(ProgrammeParticipantType.Farmer, Farmer1);
        Assert.True((await h.Nap(s => s.AssignBeneficiaryAsync(asset.Id, new(farmer1, 24, new DateOnly(2027, 1, 1), 150_000m), Credit, Name(Credit)))).IsSuccess);

        // The ESP repays by bank transfer into its own account; core banking collects it; the CRMS mirrors it.
        h.Sim.Repay(facility.CbsLoanId!.Value, h.Sim.Today, 300_000m, "NIP-77");
        await h.Read(async db =>
        {
            var sync = new LoanServicingSync(h.Cbs(), new LoanServicingRepository(db), h.Writer(db), h.Switches, db,
                new ServicingReadBackSettings { GrainOffsetPaymentTypeId = SimPaymentType.GmpOffset.Id }, NullLogger<LoanServicingSync>.Instance, () => h.Clock.Now);
            return await sync.SyncAsync((await new CreditFacilityRepository(db).GetByIdAsync(facility.Id))!, new ServicingSyncContext(null, "corr-sync", false));
        });
        var repayment = Assert.Single(await h.Read(db => db.LoanFinancialEvents.Where(e => e.FacilityId == facility.Id && e.Amount == 300_000m).ToListAsync()));
        var key = repayment.CbsTransactionId.ToString();
        var balance = h.Sim.FindLoan(facility.CbsLoanId!.Value)!.TotalOutstanding;
        var espId = await h.ParticipantIdAsync(ProgrammeParticipantType.Esp, EspId);
        var tricycle = await h.AssetAsync(app, Tricycle());

        // The asset must be that farmer's; then attributed once.
        Assert.Contains("not this farmer's", (await h.Run(s => s.AttributeRepaymentAsync(facility.Id, ProgrammeRepaymentAttribution.CbsTransaction, key, farmer1,
            "wrong asset", FcMaker, Name(FcMaker), default, tricycle.Id))).Error);
        var attributed = await h.Run(s => s.AttributeRepaymentAsync(facility.Id, ProgrammeRepaymentAttribution.CbsTransaction, key, farmer1,
            "Musa's lease instalment, paid on by the ESP", FcMaker, Name(FcMaker), default, asset.Id));
        Assert.True(attributed.IsSuccess, attributed.Error);
        Assert.Equal((Farmer1, asset.Reference), (attributed.Data!.MemberId, attributed.Data.AssetReference!));
        Assert.Contains("already attributed", (await h.Run(s => s.AttributeRepaymentAsync(facility.Id, ProgrammeRepaymentAttribution.CbsTransaction, key, espId,
            "ESP", FcMaker, Name(FcMaker)))).Error);
        Assert.Equal(balance, h.Sim.FindLoan(facility.CbsLoanId!.Value)!.TotalOutstanding);
    }

    // ── Isolation, activation, events, audit ──────────────────────────────────────────────

    [Fact]
    public async Task ADP_025_ADP_018_DOD_11_AC_11_NAPEIFP_and_CPF_never_cross()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_025_ADP_018_DOD_11_AC_11_NAPEIFP_and_CPF_never_cross));
        h.Switches.On[FinancialSwitchNames.CpfRepaymentAdapterEnabled] = [SwitchProgrammes.Cpf];
        await h.Read(async db =>
        {
            var registry = h.Registry(db);
            var nap = registry.ForProgramme(Programme)!;
            var cpf = registry.ForProgramme("CPF")!;
            Assert.False(nap.ValidateProgramme("CPF-ONION-2027").IsSuccess);
            Assert.False(cpf.ValidateProgramme("NAPEIFP").IsSuccess);
            var esp = (await new ProgrammeRepository(db).GetParticipantBySourceAsync(Programme, ProgrammeParticipantType.Esp, EspId))!;
            Assert.False(cpf.LegalBorrowerType(esp, ProgrammeBorrowerModel.Cooperative).IsSuccess);
            Assert.False(cpf.ValidateParticipantType(ProgrammeParticipantType.Esp, false).IsSuccess);
            Assert.False(nap.ValidateParticipantType(ProgrammeParticipantType.Cooperative, true).IsSuccess);
            // CPF's adapter never names a NAPEIFP application as its own, and its portal target is not CPF's.
            Assert.Null(await cpf.PortalTargetAsync(app));
            Assert.Equal(SwitchProgrammes.Napeifp, (await nap.PortalTargetAsync(app))!.Programme);
            Assert.Null(await new ProgrammeRepository(db).GetParticipantBySourceAsync("CPF", ProgrammeParticipantType.Esp, EspId));
            return 0;
        });
        // ADP-018: a NAPEIFP application is not found under CPF, and a CPF code is refused by NAPEIFP's intake.
        Assert.Equal(ProgrammeFinancingService.NotFound, (await h.Run(s => s.ApplicationForSourceAsync("CPF", "NAP-APP-0001", EspId))).Error);
        var wrong = await h.Nap(s => s.RecordApplicationAsync(AppRequest(id: "NAP-APP-CPF") with { Programme = "CPF-ONION-2027" }, Credit, Name(Credit)));
        Assert.False(wrong.IsSuccess);
    }

    [Fact]
    public async Task SLICE_B_with_its_switch_off_NAPEIFP_takes_nothing_in_and_CPFs_switch_never_turns_it_on()
    {
        var h = new NapeifpHarness(nameof(SLICE_B_with_its_switch_off_NAPEIFP_takes_nothing_in_and_CPFs_switch_never_turns_it_on));
        await h.SeedAsync();
        h.Off(FinancialSwitchNames.NapeifpRepaymentAdapterEnabled);
        h.Switches.On[FinancialSwitchNames.CpfRepaymentAdapterEnabled] = [SwitchProgrammes.Cpf];

        Assert.Equal(ProgrammeFinancingService.NotEnabled, (await h.Nap(s => s.RecordEspAsync(Esp(), Credit, Name(Credit)))).Error);
        Assert.Equal(ProgrammeFinancingService.NotEnabled, (await h.Run(s => s.ProposePolicyAsync(h.SolarPolicy(), Risk, Name(Risk)))).Error);
        Assert.Empty(await h.Read(db => db.ProgrammeParticipants.ToListAsync()));
        Assert.Empty(await h.Read(db => db.ProgrammeProductPolicies.ToListAsync()));

        // Seeded off: the switch is in the catalogue, off by default, scoped to the NAPEIFP programme when turned on.
        var seeded = await h.Read(db => db.FinancialSwitches.AsNoTracking().SingleAsync(s => s.Name == FinancialSwitchNames.NapeifpRepaymentAdapterEnabled));
        Assert.False(seeded.IsOn);
        h.On(FinancialSwitchNames.NapeifpRepaymentAdapterEnabled);
        Assert.True((await h.Nap(s => s.RecordEspAsync(Esp(), Credit, Name(Credit)))).IsSuccess);
    }

    [Fact]
    public async Task A19_EVT_NAPEIFP_updates_carry_programme_NAPEIFP_and_participant_type_ESP_once_each_and_only_while_the_switch_is_on()
    {
        var h = new NapeifpHarness(nameof(A19_EVT_NAPEIFP_updates_carry_programme_NAPEIFP_and_participant_type_ESP_once_each_and_only_while_the_switch_is_on));
        var app = await h.ReceivedAsync();
        Assert.Empty(await h.PortalEventsAsync());

        h.On(FinancialSwitchNames.ServicingPortalEventsEnabled);
        await h.ApprovedAsync(app);
        Assert.True((await h.Run(s => s.SyncCreditDecisionAsync(app, FcChecker, Name(FcChecker)))).IsSuccess);
        var events = await h.PortalEventsAsync();
        var decided = Assert.Single(events);
        var root = JsonDocument.Parse(decided.PayloadJson).RootElement;
        Assert.Equal(("PROGRAMME_CREDIT_DECIDED", 1), (root.GetProperty("eventType").GetString(), root.GetProperty("schemaVersion").GetInt32()));
        Assert.Equal(SwitchProgrammes.Napeifp, SwitchProgrammes.Canonical(root.GetProperty("programme").GetString()));
        Assert.Equal("ESP", root.GetProperty("participantType").GetString());
        Assert.Equal(EspId, root.GetProperty("programmeDetail").GetProperty("participantId").GetString());
        // Under N1 no ESP registered a callback: the update is stored and queued with no address, so nothing reaches the RH-SHF portal.
        Assert.Null((await h.Read(db => h.Registry(db).PortalTargetAsync(app)))!.CallbackUrl);
    }

    [Fact]
    public async Task A19_EVT_NAP_SUBSIDY_a_confirmed_subsidy_is_announced_once_as_PROGRAMME_SUBSIDY_CONFIRMED()
    {
        var h = new NapeifpHarness(nameof(A19_EVT_NAP_SUBSIDY_a_confirmed_subsidy_is_announced_once_as_PROGRAMME_SUBSIDY_CONFIRMED));
        var (_, _, _, asset) = await h.BookedAsync();
        h.On(FinancialSwitchNames.ServicingPortalEventsEnabled);
        await ReceivedSubsidyAsync(h, asset.Id);

        var subsidy = Assert.Single(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.ProgrammeSubsidy);
        var root = JsonDocument.Parse(subsidy.PayloadJson).RootElement;
        Assert.Equal(("PROGRAMME_SUBSIDY_CONFIRMED", "ESP"), (root.GetProperty("eventType").GetString(), root.GetProperty("participantType").GetString()));
        Assert.Contains("held apart from the loan NGN 1,200,000.00", root.GetProperty("programmeDetail").GetProperty("reason").GetString());
        Assert.Equal(ServicingPortalEventFamily.Programme, subsidy.Family);
    }

    [Fact]
    public async Task ADP_015_ADP_016_a_resent_application_and_a_rerun_decision_never_map_the_ESP_twice()
    {
        var (h, app) = await ReceivedAsync(nameof(ADP_015_ADP_016_a_resent_application_and_a_rerun_decision_never_map_the_ESP_twice));
        var again = await h.Nap(s => s.RecordApplicationAsync(AppRequest(), Credit, Name(Credit)));
        Assert.Equal(("Duplicate", app, true), (again.Data!.Outcome, again.Data.Id, again.Data.Duplicate));
        var changed = await h.Nap(s => s.RecordApplicationAsync(AppRequest(amount: 25_000_000m), Credit, Name(Credit)));
        Assert.False(changed.IsSuccess);
        var dup = Assert.Single(await h.ExceptionsAsync(app));
        Assert.Equal(ServicingExceptionType.ProgrammeDuplicateMapping, dup.ExceptionType);

        // Resolve the hold the way the register would (two people) and approve: one mapping, however often the decision is followed.
        await h.Read(async db =>
        {
            var x = await db.ServicingReconciliationExceptions.SingleAsync(e => e.Id == dup.Id);
            db.Entry(x).Property("Status").CurrentValue = ServicingExceptionStatus.Resolved;
            await db.SaveChangesAsync();
            return 0;
        });
        await h.ApprovedAsync(app);
        Assert.True((await h.Run(s => s.SyncCreditDecisionAsync(app, FcChecker, Name(FcChecker)))).IsSuccess);
        Assert.True((await h.Run(s => s.SyncCreditDecisionAsync(app, FcChecker, Name(FcChecker)))).IsSuccess);
        Assert.Single(await h.MappingsAsync(app));
        Assert.Single(await h.Read(db => db.ProgrammeFinancingApplications.ToListAsync()));
    }

    [Fact]
    public async Task ADP_030_the_NAPEIFP_audit_reconstructs_every_step_with_who_did_it()
    {
        var h = new NapeifpHarness(nameof(ADP_030_the_NAPEIFP_audit_reconstructs_every_step_with_who_did_it));
        var (app, _, _, asset) = await h.BookedAsync();
        await EntitledAsync(h, asset.Id);

        var trail = (await h.Run(s => s.AuditTrailAsync(app))).Data!;
        var actions = trail.Select(a => a.Action).ToList();
        foreach (var expected in new[] { "ReceiveApplication", "RecordApplication", "RaiseCreditApproval", "CreditApproved", "RecordAsset", "RaiseBookingRequest",
                     "Book", "Booked", "RecordEntitlement", "ApproveEntitlement" })
            Assert.Contains(expected, actions);
        Assert.Contains(trail, a => a.Action == "RecordApplication" && a.Actor == Name(Credit));
        Assert.Contains(trail, a => a.Action == "ApproveEntitlement" && a.Actor == Name(FcChecker));
        Assert.Equal(trail.OrderBy(a => a.OccurredAt).Select(a => a.Action), actions);
    }

    [Fact]
    public async Task DOD_07_PORT_019_P_ATTR_the_portfolio_attributes_the_ESP_facility_and_reads_the_lease_to_own_report()
    {
        var h = new NapeifpHarness(nameof(DOD_07_PORT_019_P_ATTR_the_portfolio_attributes_the_ESP_facility_and_reads_the_lease_to_own_report));
        var (app, mapping, facility, asset) = await h.BookedAsync();
        await h.AssetAsync(app, Tricycle());

        var attributes = await h.Read(db => new PortfolioRepository(db).GetSourceAttributesAsync([facility]));
        Assert.Equal(("Kebbi", "Argungu", "2027", "Solar irrigation kits"),
            (attributes[facility.Id].State!, attributes[facility.Id].Lga!, attributes[facility.Id].Season!, attributes[facility.Id].Commodity!));

        var report = (await h.Nap(s => s.LeaseToOwnReportAsync())).Data!;
        var esp = Assert.Single(report.Esps);
        Assert.Equal((EspId, 2, 1, 1, 0, 20_000_000m, 7_500_000m), (esp.EspId, esp.Assets, esp.SolarIrrigationKits, esp.ElectricCargoTricycles, esp.Installed,
            esp.ApprovedAmount, esp.GrossAssetCost));
        Assert.Equal([mapping.FacilityReference], esp.FacilityReferences);
        Assert.All(report.Lines, l => Assert.Equal(mapping.FacilityReference, l.FacilityReference));
        Assert.Contains(report.Lines, l => l.AssetId == asset.Id);
    }

    [Fact]
    public async Task ADP_026_DOD_12_NAPEIFP_wired_beside_CPF_leaves_RHSHF_unrouted_and_CPF_targets_unchanged()
    {
        var h = new NapeifpHarness(nameof(ADP_026_DOD_12_NAPEIFP_wired_beside_CPF_leaves_RHSHF_unrouted_and_CPF_targets_unchanged));
        await h.SeedAsync();
        await h.Read(db =>
        {
            var registry = h.Registry(db);
            Assert.Null(registry.ForTrack(FacilityTrack.Rhshf));
            Assert.Null(registry.ForTrack(FacilityTrack.Namp));
            Assert.Null(registry.ForTrack(FacilityTrack.Corporate));
            Assert.IsType<CpfFinancingAdapter>(registry.ForTrack(FacilityTrack.Cpf));
            Assert.IsType<NapeifpFinancingAdapter>(registry.ForTrack(FacilityTrack.Napeifp));
            // Only programme tracks reach a portal through the shared outbox; Corporate and NAMP never do.
            Assert.False(ServicingPortalTracks.Sends(FacilityTrack.Corporate));
            Assert.False(ServicingPortalTracks.Sends(FacilityTrack.Namp));
            return Task.FromResult(0);
        });
    }
}
