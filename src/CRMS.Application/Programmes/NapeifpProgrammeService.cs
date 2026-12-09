using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Programmes;

/// <summary>
/// NAPEIFP's own records around the shared engine (CRMS-LR-019 slice B): staff intake of ESPs, farmers and applications (decision N1, no
/// portal), the energy assets each ESP finances (NAP-004) with their farmer beneficiary and lease-to-own arrangement (NAP-003) and their
/// verified installation evidence (NAP-009), the REA subsidy on its own ledger (NAP-008, NAP-SUBSIDY), the attribution of virtual-account
/// collections to the ESP's facility, asset and beneficiary (NAP-010, ADP-014), the programme's reconciliation and the lease-to-own report the
/// portfolio reads (LR-017 P-ATTR).
/// <para>
/// Nothing here posts money except through the shared services: the credit decision, booking and repayments are the CPF-shared
/// <see cref="ProgrammeFinancingService"/>, <see cref="ProgrammeFacilityBooking"/> and cash routes; a subsidy reaches the loan only by a
/// four-stage LR-012 approval and an FT-008 posting the LR-013 orchestrator makes and core banking confirms, and only where the product
/// policy carries the approved treatment rule. Every step is maker-checker by different people (by user id), with no administrator bypass.
/// Everything needs NapeifpRepaymentAdapterEnabled on for NAPEIFP (off by default).
/// </para>
/// </summary>
public class NapeifpProgrammeService
{
    public static readonly string[] IntakeRoles = [Roles.CreditOfficer, Roles.RiskManager];
    public static readonly string[] EvidenceRoles = [Roles.CreditOfficer, Roles.RiskManager];
    public static readonly string[] SubsidyMakerRoles = [Roles.FinancialControlMaker, Roles.CreditOfficer];
    public static readonly string[] SubsidyCheckerRoles = [Roles.FinancialControlChecker, Roles.RiskManager];
    public static readonly string[] ReceiptMakerRoles = [Roles.FinancialControlMaker];
    public static readonly string[] ReceiptCheckerRoles = [Roles.FinancialControlChecker];
    public const string Programme = SwitchProgrammes.Napeifp;

    private readonly IProgrammeRepository _repo;
    private readonly IProgrammeAdapterRegistry _registry;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ICashRepaymentRepository _cash;
    private readonly IFinancialPostingRepository _postings;
    private readonly ILoanServicingRepository _servicing;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalRouting _routing;
    private readonly SubmitApprovalRequestHandler _submit;
    private readonly DecideApprovalHandler _decide;
    private readonly FinancialPostingOrchestrator _orchestrator;
    private readonly IServicingPolicy _policy;
    private readonly ProgrammeFinancingService _financing;
    private readonly ProgrammePortalEvents _events;
    private readonly ProgrammeExceptions _exceptions;
    private readonly ILogger<NapeifpProgrammeService> _logger;
    private readonly TimeProvider _clock;

    public NapeifpProgrammeService(IProgrammeRepository repo, IProgrammeAdapterRegistry registry, IFinancialSwitches switches, IRoleRepository roles,
        ICreditFacilityRepository facilities, ICashRepaymentRepository cash, IFinancialPostingRepository postings, ILoanServicingRepository servicing,
        IApprovalRepository approvals, IApprovalRouting routing, SubmitApprovalRequestHandler submit, DecideApprovalHandler decide,
        FinancialPostingOrchestrator orchestrator, IServicingPolicy policy, ProgrammeFinancingService financing, ProgrammePortalEvents events,
        ProgrammeExceptions exceptions, ILogger<NapeifpProgrammeService> logger, TimeProvider? clock = null)
    {
        _repo = repo;
        _registry = registry;
        _switches = switches;
        _roles = roles;
        _facilities = facilities;
        _cash = cash;
        _postings = postings;
        _servicing = servicing;
        _approvals = approvals;
        _routing = routing;
        _submit = submit;
        _decide = decide;
        _orchestrator = orchestrator;
        _policy = policy;
        _financing = financing;
        _events = events;
        _exceptions = exceptions;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;
    private DateOnly Today => CreditFacility.BankDate(Now);
    private static ApplicationResult<T> Fail<T>(string e) => ApplicationResult<T>.Failure(e);

    private async Task<string?> OffAsync(CancellationToken ct)
    {
        if (_registry.ForProgramme(Programme) is not { Identity.RoutesThroughAdapter: true })
            return "NAPEIFP has no programme adapter.";
        return await _switches.IsOnAsync(FinancialSwitchNames.NapeifpRepaymentAdapterEnabled, Programme, null, ct) ? null : ProgrammeFinancingService.NotEnabled;
    }

    private async Task<bool> HoldsAsync(Guid userId, IEnumerable<string> roles, CancellationToken ct) => await BookingRoles.HoldsAsync(_roles, userId, roles, ct);

    private static string Roles_(IEnumerable<string> roles) => string.Join(" or ", roles.Select(r => r switch
    {
        Roles.CreditOfficer => "a credit officer",
        Roles.RiskManager => "a risk manager",
        Roles.FinancialControlMaker => "a Financial Control maker",
        Roles.FinancialControlChecker => "a Financial Control checker",
        _ => r,
    }));

    private Task AuditAsync(string reference, string entity, Guid? entityId, Guid? applicationId, string action, Guid? userId, string actor, string? correlation,
        string? detail, CancellationToken ct, ProgrammeAuditStatus status = ProgrammeAuditStatus.Recorded) =>
        _repo.AddAuditAsync(ProgrammeIntegrationAudit.Record(Programme, reference, entity, entityId, applicationId, action, status, userId, actor, Now,
            correlation, detail), ct);

    // ── Staff intake (N1) ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A staff member records an ESP from its accreditation record (NAP-001), through the shared intake: one ESP per accreditation number,
    /// keyed on the ESP's id; a later record of the same ESP is its next version. Recording an ESP creates no loan (A19-NOLOAN).
    /// </summary>
    public async Task<ApplicationResult<ProgrammeIntakeResultDto>> RecordEspAsync(NapeifpEspRequest r, Guid userId, string userName, CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<ProgrammeIntakeResultDto>(off);
        if (!await HoldsAsync(userId, IntakeRoles, ct)) return Fail<ProgrammeIntakeResultDto>($"Only {Roles_(IntakeRoles)} can record an ESP.");
        var existing = await _repo.GetParticipantBySourceAsync(Programme, ProgrammeParticipantType.Esp, r.EspId ?? "", ct);
        var result = await _financing.ReceiveParticipantAsync(new ProgrammeParticipantMessage(Programme, "ESP", r.EspId ?? "", (existing?.SourceVersion ?? 0) + 1,
            r.Name, null, r.AccreditationNumber, r.AccreditationAuthority ?? "REA", r.State, r.Lga, r.BoaAccountNumber, r.CallbackUrl, r.SourceReference,
            "ELIGIBLE", null), ct);
        await StaffAuditAsync(result, $"participant:{r.EspId}", "Participant", "RecordEsp", userId, userName, ct);
        return result;
    }

    /// <summary>A staff member records a farmer beneficiary under its ESP, with the eligibility the programme recorded (NAP-003, ADP-009).</summary>
    public async Task<ApplicationResult<ProgrammeIntakeResultDto>> RecordFarmerAsync(NapeifpFarmerRequest r, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<ProgrammeIntakeResultDto>(off);
        if (!await HoldsAsync(userId, IntakeRoles, ct)) return Fail<ProgrammeIntakeResultDto>($"Only {Roles_(IntakeRoles)} can record a farmer.");
        var existing = await _repo.GetParticipantBySourceAsync(Programme, ProgrammeParticipantType.Farmer, r.FarmerId ?? "", ct);
        var result = await _financing.ReceiveParticipantAsync(new ProgrammeParticipantMessage(Programme, "FARMER", r.FarmerId ?? "",
            (existing?.SourceVersion ?? 0) + 1, r.Name, null, null, null, r.State, r.Lga, null, null, r.SourceReference, r.Eligibility, r.EligibilityReason,
            r.EspId), ct);
        await StaffAuditAsync(result, $"participant:{r.FarmerId}", "Participant", "RecordFarmer", userId, userName, ct);
        return result;
    }

    /// <summary>A staff member records the ESP's financing application under an approved NAPEIFP policy (ADP-015: the same id and version is the
    /// same application). The farmers it lists are beneficiaries and never borrowers.</summary>
    public async Task<ApplicationResult<ProgrammeIntakeResultDto>> RecordApplicationAsync(NapeifpApplicationRequest r, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<ProgrammeIntakeResultDto>(off);
        if (!await HoldsAsync(userId, IntakeRoles, ct)) return Fail<ProgrammeIntakeResultDto>($"Only {Roles_(IntakeRoles)} can record an ESP's application.");
        var result = await _financing.ReceiveApplicationAsync(new ProgrammeApplicationMessage(r.Programme, "ESP", r.EspId, r.ApplicationId, r.Version, r.PolicyCode,
            r.RequestedAmount, r.Currency, r.Season, r.AssetClass, (r.FarmerIds ?? []).Select(f => new ProgrammeApplicationMemberMessage(f, 0m)).ToList(),
            r.Guarantees, r.CorrelationId), ct);
        await StaffAuditAsync(result, $"application:{r.ApplicationId}", "Application", "RecordApplication", userId, userName, ct);
        return result;
    }

    private async Task StaffAuditAsync(ApplicationResult<ProgrammeIntakeResultDto> result, string source, string entity, string action, Guid userId, string userName,
        CancellationToken ct)
    {
        await _repo.AddAuditAsync(ProgrammeIntegrationAudit.Record(Programme, source, entity, result.IsSuccess ? result.Data!.Id : null,
            entity == "Application" && result.IsSuccess ? result.Data!.Id : null, action,
            result.IsSuccess ? ProgrammeAuditStatus.Recorded : ProgrammeAuditStatus.Rejected, userId, userName, Now, null,
            result.IsSuccess ? $"{result.Data!.Outcome} by {userName} from the programme's records." : result.Error), ct);
        await _repo.TrySaveAsync(ct);
    }

    // ── Energy assets (NAP-004), beneficiaries (NAP-003), virtual accounts (NAP-010), installation evidence (NAP-009) ─────────

    /// <summary>Records one energy asset the ESP finances, by type and serial number. One unit is recorded once in the programme: the same
    /// serial again is refused (and the database's unique index settles a race).</summary>
    public async Task<ApplicationResult<NapeifpAssetDto>> RecordAssetAsync(Guid applicationId, NapeifpAssetRequest r, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<NapeifpAssetDto>(off);
        if (!await HoldsAsync(userId, IntakeRoles, ct)) return Fail<NapeifpAssetDto>($"Only {Roles_(IntakeRoles)} can record an energy asset.");
        var a = await _repo.GetApplicationAsync(applicationId, ct);
        if (a is null || a.AdapterType != ProgrammeAdapterType.Napeifp) return Fail<NapeifpAssetDto>("NAPEIFP application not found.");
        var esp = await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct);
        if (esp is null) return Fail<NapeifpAssetDto>("The application's ESP is not recorded.");
        if (!Enum.TryParse<ProgrammeAssetType>((r.AssetType ?? "").Replace("_", "").Replace(" ", ""), true, out var type))
            return Fail<NapeifpAssetDto>("The asset type is a solar irrigation kit, an electric cargo tricycle or another approved energy asset.");
        if (await _repo.GetAssetBySerialAsync(Programme, type, r.SerialNumber ?? "", ct) is { } same)
            return Fail<NapeifpAssetDto>($"{type} {same.SerialNumber} is already recorded on application {same.ApplicationReference}. A unit is financed once.");
        var made = ProgrammeAsset.Record(a, esp, new ProgrammeAssetDetails(type, r.OtherDescription, r.SerialNumber ?? "", r.Manufacturer, r.Model, r.GrossCost,
            r.Currency ?? a.Currency, r.DeploymentState, r.DeploymentLga, r.DeploymentLocation, r.GpsCoordinates), userId, userName, Now);
        if (made.IsFailure) return Fail<NapeifpAssetDto>(made.Error);
        await _repo.AddAssetAsync(made.Value, ct);
        await AuditAsync(a.Reference, "Asset", made.Value.Id, a.Id, "RecordAsset", userId, userName, a.CorrelationId,
            $"{made.Value.Reference}, gross cost {made.Value.Currency} {made.Value.GrossCost:N2}, at {made.Value.DeploymentLocation ?? made.Value.DeploymentLga ?? "an unstated place"}.", ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<NapeifpAssetDto>($"{type} {made.Value.SerialNumber} was recorded by someone else a moment ago. A unit is financed once.");
        return ApplicationResult<NapeifpAssetDto>.Success(NapeifpAssetDto.From(made.Value));
    }

    public async Task<ApplicationResult<NapeifpAssetDto>> AssignBeneficiaryAsync(Guid assetId, NapeifpBeneficiaryRequest r, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var (asset, error) = await AssetForAsync(assetId, IntakeRoles, "name an asset's beneficiary", userId, ct);
        if (asset is null) return Fail<NapeifpAssetDto>(error!);
        var farmer = await _repo.GetParticipantAsync(r.FarmerParticipantId, ct);
        if (farmer is null) return Fail<NapeifpAssetDto>("Farmer not found.");
        var done = asset.AssignBeneficiary(farmer, r.LeaseTermMonths, r.LeaseStartDate, r.LeaseInstalment, Now);
        if (done.IsFailure) return Fail<NapeifpAssetDto>(done.Error);
        await _repo.AddBeneficiaryPeriodAsync(ProgrammeAssetBeneficiaryPeriod.Assigned(asset, farmer, r.LeaseStartDate ?? Today, userName, Now), ct);
        await AuditAsync(asset.ApplicationReference, "Asset", asset.Id, asset.ApplicationId, "AssignBeneficiary", userId, userName, null,
            $"{asset.Reference} to farmer {farmer.SourceParticipantId}; lease {asset.LeaseStatus} ({asset.LeaseTermMonths?.ToString() ?? "no"} months). " +
            "The farmer owes the ESP, never BOA.", ct);
        return await SaveAssetAsync(asset, ct);
    }

    public async Task<ApplicationResult<NapeifpAssetDto>> EndLeaseAsync(Guid assetId, bool transferred, DateOnly on, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var (asset, error) = await AssetForAsync(assetId, IntakeRoles, "end a lease", userId, ct);
        if (asset is null) return Fail<NapeifpAssetDto>(error!);
        var done = asset.EndLease(transferred, on, Now);
        if (done.IsFailure) return Fail<NapeifpAssetDto>(done.Error);
        // The beneficiary's period closes: collections dated from today on belong to nobody until another farmer is named.
        await _repo.AddBeneficiaryPeriodAsync(ProgrammeAssetBeneficiaryPeriod.Ended(asset, transferred, on, userName, Now), ct);
        await AuditAsync(asset.ApplicationReference, "Asset", asset.Id, asset.ApplicationId, transferred ? "OwnershipTransferred" : "LeaseTerminated", userId,
            userName, null, $"{asset.Reference} on {on:dd MMM yyyy}.", ct);
        return await SaveAssetAsync(asset, ct);
    }

    /// <summary>
    /// Links the approved virtual account (a shared cash route virtual account for NAPEIFP naming the ESP's facility) the asset's collections
    /// arrive on (NAP-010, ADP-014). One asset per virtual account.
    /// </summary>
    public async Task<ApplicationResult<NapeifpAssetDto>> LinkVirtualAccountAsync(Guid assetId, string bankCode, string virtualAccountNumber, Guid userId,
        string userName, CancellationToken ct = default)
    {
        var (asset, error) = await AssetForAsync(assetId, IntakeRoles, "link a virtual account", userId, ct);
        if (asset is null) return Fail<NapeifpAssetDto>(error!);
        var account = await _cash.FindLiveAccountAsync(bankCode ?? "", virtualAccountNumber ?? "", ct);
        if (account is null) return Fail<NapeifpAssetDto>("No approved virtual account has that number. Finance proposes and approves it first (Cash > Collection accounts).");
        var mapping = (await _repo.GetMappingsForApplicationAsync(asset.ApplicationId, ct)).FirstOrDefault(m => !m.IsUmbrella && m.FacilityId is not null);
        if (mapping?.FacilityId is not { } facilityId) return Fail<NapeifpAssetDto>("The ESP's facility is not recorded yet; a virtual account names a booked facility.");
        if (await _repo.GetAssetByVirtualAccountAsync(account.AccountNumber, ct) is { } other && other.Id != asset.Id)
            return Fail<NapeifpAssetDto>($"That virtual account is already linked to asset {other.Reference}.");
        var done = asset.LinkVirtualAccount(account, facilityId, Now);
        if (done.IsFailure) return Fail<NapeifpAssetDto>(done.Error);
        await AuditAsync(asset.ApplicationReference, "Asset", asset.Id, asset.ApplicationId, "LinkVirtualAccount", userId, userName, mapping.CorrelationId,
            $"{asset.Reference} collects on virtual account {CashStatementLine.Mask(account.AccountNumber)} of {mapping.FacilityReference}.", ct);
        return await SaveAssetAsync(asset, ct, "That virtual account was linked to another asset a moment ago.");
    }

    public async Task<ApplicationResult<NapeifpAssetDto>> RecordInstallationAsync(Guid assetId, string reference, DateOnly installedOn, string? evidenceHash,
        string note, Guid userId, string userName, CancellationToken ct = default)
    {
        var (asset, error) = await AssetForAsync(assetId, EvidenceRoles, "record installation evidence", userId, ct);
        if (asset is null) return Fail<NapeifpAssetDto>(error!);
        var done = asset.RecordInstallation(reference, installedOn, evidenceHash, note, userId, userName, Today, Now);
        if (done.IsFailure) return Fail<NapeifpAssetDto>(done.Error);
        await AuditAsync(asset.ApplicationReference, "Asset", asset.Id, asset.ApplicationId, "RecordInstallation", userId, userName, null,
            $"{asset.Reference}: installation record {asset.InstallationReference} of {installedOn:dd MMM yyyy}. {note}", ct);
        return await SaveAssetAsync(asset, ct);
    }

    public async Task<ApplicationResult<NapeifpAssetDto>> VerifyInstallationAsync(Guid assetId, bool confirm, string? reason, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var (asset, error) = await AssetForAsync(assetId, EvidenceRoles, "verify installation evidence", userId, ct);
        if (asset is null) return Fail<NapeifpAssetDto>(error!);
        var done = asset.VerifyInstallation(confirm, reason, userId, userName, Now);
        if (done.IsFailure) return Fail<NapeifpAssetDto>(done.Error);
        await AuditAsync(asset.ApplicationReference, "Asset", asset.Id, asset.ApplicationId, confirm ? "VerifyInstallation" : "RejectInstallation", userId,
            userName, null, reason, ct);
        return await SaveAssetAsync(asset, ct);
    }

    private async Task<(ProgrammeAsset? Asset, string? Error)> AssetForAsync(Guid assetId, string[] roles, string what, Guid userId, CancellationToken ct)
    {
        if (await OffAsync(ct) is { } off) return (null, off);
        if (!await HoldsAsync(userId, roles, ct)) return (null, $"Only {Roles_(roles)} can {what}.");
        var asset = await _repo.GetAssetAsync(assetId, ct);
        return asset is null ? (null, "Asset not found.") : (asset, null);
    }

    private async Task<ApplicationResult<NapeifpAssetDto>> SaveAssetAsync(ProgrammeAsset asset, CancellationToken ct, string? conflict = null) =>
        await _repo.TrySaveAsync(ct)
            ? ApplicationResult<NapeifpAssetDto>.Success(NapeifpAssetDto.From(asset))
            : Fail<NapeifpAssetDto>(conflict ?? "Someone else changed this asset a moment ago. Reload it.");

    // ── The REA subsidy (NAP-008, NAP-SUBSIDY, ADP-012, ADP-013) ─────────────────────────────────────────────────

    /// <summary>
    /// Records REA's approved entitlement for one asset within the policy's cap (ADP-012). No money and no principal reduction: the
    /// entitlement is only the first row of the subsidy's own ledger. A different person approves it.
    /// </summary>
    public async Task<ApplicationResult<NapeifpSubsidyDto>> RecordEntitlementAsync(Guid assetId, decimal entitlementPercent, string conditions,
        string reaApprovalReference, Guid userId, string userName, CancellationToken ct = default)
    {
        var (asset, error) = await AssetForAsync(assetId, SubsidyMakerRoles, "record a subsidy entitlement", userId, ct);
        if (asset is null) return Fail<NapeifpSubsidyDto>(error!);
        if (await _repo.GetSubsidyForAssetAsync(asset.Id, ct) is not null)
            return Fail<NapeifpSubsidyDto>($"Asset {asset.Reference} already has its subsidy record. One asset is subsidised once.");
        var a = await _repo.GetApplicationAsync(asset.ApplicationId, ct);
        var policy = a is null ? null : await _repo.GetPolicyAsync(a.PolicyId, ct);
        if (policy?.SubsidyMaxPercent is not { } cap)
            return Fail<NapeifpSubsidyDto>($"Policy {policy?.PolicyCode} carries no subsidy rule. A subsidy needs an approved policy version with its cap.");
        var made = ProgrammeSubsidy.RecordEntitlement(asset, cap, entitlementPercent, conditions, reaApprovalReference, userId, userName, Now);
        if (made.IsFailure) return Fail<NapeifpSubsidyDto>(made.Error);
        var (s, entry) = made.Value;
        await _repo.AddSubsidyAsync(s, ct);
        await _repo.AddSubsidyEntryAsync(entry, ct);
        await AuditAsync(asset.ApplicationReference, "Subsidy", s.Id, s.ApplicationId, "RecordEntitlement", userId, userName, a!.CorrelationId, entry.Note, ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<NapeifpSubsidyDto>($"Asset {asset.Reference}'s subsidy was recorded by someone else a moment ago.");
        return await DescribeSubsidyAsync(s, ct);
    }

    public Task<ApplicationResult<NapeifpSubsidyDto>> DecideEntitlementAsync(Guid subsidyId, bool approve, string? reason, Guid userId, string userName,
        CancellationToken ct = default) =>
        StepAsync(subsidyId, SubsidyCheckerRoles, "approve a subsidy entitlement", userId, userName,
            (s, _) => Task.FromResult(s.DecideEntitlement(approve, reason, userId, userName, Now)), approve ? "ApproveEntitlement" : "RejectEntitlement", ct);

    public Task<ApplicationResult<NapeifpSubsidyDto>> RecordKpiAsync(Guid subsidyId, string reference, DateOnly completedOn, string note, Guid userId,
        string userName, CancellationToken ct = default) =>
        StepAsync(subsidyId, SubsidyMakerRoles, "record a KPI completion", userId, userName,
            (s, _) => Task.FromResult(s.RecordKpi(reference, completedOn, note, userId, userName, Today, Now)), "RecordKpi", ct);

    public Task<ApplicationResult<NapeifpSubsidyDto>> VerifyKpiAsync(Guid subsidyId, bool confirm, string? reason, Guid userId, string userName,
        CancellationToken ct = default) =>
        StepAsync(subsidyId, SubsidyCheckerRoles, "verify a KPI completion", userId, userName,
            (s, _) => Task.FromResult(s.VerifyKpi(confirm, reason, userId, userName, Now)), confirm ? "VerifyKpi" : "RejectKpi", ct);

    /// <summary>
    /// Lodges the claim with REA: only with the KPI verified by two people and the asset's installation verified by two people (NAP-009).
    /// Missing installation evidence or an unverified KPI is refused and raised in the register on the asset or subsidy (never on the facility,
    /// so it holds nothing else). Still no money.
    /// </summary>
    public Task<ApplicationResult<NapeifpSubsidyDto>> ClaimAsync(Guid subsidyId, string reference, decimal amount, DateOnly claimedOn, Guid userId,
        string userName, CancellationToken ct = default) =>
        StepAsync(subsidyId, SubsidyMakerRoles, "lodge a subsidy claim", userId, userName, async (s, ct2) =>
        {
            var asset = await _repo.GetAssetAsync(s.AssetId, ct2);
            if (asset is null || !asset.InstallationVerified)
            {
                await _exceptions.OpenAsync(s.AssetId, s.AssetReference, ServicingExceptionType.ProgrammeMissingInstallationEvidence, ServicingExceptionSeverity.Medium,
                    "Installation evidence verified by two people", asset?.Status.ToString() ?? "No asset",
                    $"Subsidy claim {reference} for {s.AssetReference} refused: the asset's installation evidence is not verified.",
                    $"NAP:INST:{s.AssetId:N}", Now, ct2);
                await _repo.TrySaveAsync(ct2);
                return Domain.Common.Result.Failure<ProgrammeSubsidyEntry>(
                    $"Asset {s.AssetReference} has no verified installation evidence, so nothing can be claimed for it (NAP-009).");
            }
            if (!s.KpiVerified)
            {
                await _exceptions.OpenAsync(s.Id, s.AssetReference, ServicingExceptionType.ProgrammeUnverifiedSubsidy, ServicingExceptionSeverity.Medium,
                    "KPI completion verified by two people", s.Status.ToString(), $"Subsidy claim {reference} for {s.AssetReference} refused: the KPI completion is not verified.",
                    $"NAP:KPI:{s.Id:N}", Now, ct2);
                await _repo.TrySaveAsync(ct2);
            }
            return s.Claim(reference, amount, claimedOn, userId, userName, Now);
        }, "Claim", ct);

    /// <summary>Records money REA paid, by the bank's reference. Not cash until a second person confirms it; one bank reference counts once.</summary>
    public Task<ApplicationResult<NapeifpSubsidyDto>> RecordReceiptAsync(Guid subsidyId, decimal amount, string bankReference, DateOnly receivedOn, Guid userId,
        string userName, CancellationToken ct = default) =>
        StepAsync(subsidyId, ReceiptMakerRoles, "record a subsidy receipt", userId, userName, async (s, ct2) =>
            await _repo.SubsidyReceiptKeyExistsAsync($"{s.ProgrammeCode}:{(bankReference ?? "").Trim()}", ct2)
                ? Domain.Common.Result.Failure<ProgrammeSubsidyEntry>($"REA payment {bankReference} is already confirmed on a subsidy. One payment counts once.")
                : s.RecordReceipt(amount, bankReference ?? "", receivedOn, userId, userName, Today, Now), "RecordReceipt", ct);

    /// <summary>A different person confirms (or rejects) the receipt. Confirmed, the money is held on the subsidy ledger, apart from the
    /// loan: the core banking balance does not change (NAP-008).</summary>
    public Task<ApplicationResult<NapeifpSubsidyDto>> ConfirmReceiptAsync(Guid subsidyId, bool confirm, string? reason, Guid userId, string userName,
        CancellationToken ct = default) =>
        StepAsync(subsidyId, ReceiptCheckerRoles, "confirm a subsidy receipt", userId, userName, async (s, ct2) =>
            confirm && s.PendingReceiptReference is { } r && await _repo.SubsidyReceiptKeyExistsAsync($"{s.ProgrammeCode}:{r}", ct2)
                ? Domain.Common.Result.Failure<ProgrammeSubsidyEntry>($"REA payment {r} is already confirmed on a subsidy. Reject this receipt.")
                : s.ConfirmReceipt(confirm, reason, userId, userName, Now), confirm ? "ConfirmReceipt" : "RejectReceipt", ct);

    /// <summary>
    /// Asks for part of the confirmed receipts to be applied to the ESP loan's principal (ADP-013, DOD-08): only where the policy carries the
    /// approved treatment rule, for no more than is held separately. Raised as a ProgrammeSubsidyTreatment approval (four stages by default,
    /// the requester deciding none); nothing reaches core banking until it is approved and <see cref="SyncTreatmentAsync"/> hands it to the
    /// posting orchestrator.
    /// </summary>
    public async Task<ApplicationResult<NapeifpSubsidyDto>> RequestTreatmentAsync(Guid subsidyId, decimal amount, string note, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<NapeifpSubsidyDto>(off);
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, Programme, ct)) return Fail<NapeifpSubsidyDto>(ApprovalHandlerSteps.EngineOff);
        if (!await HoldsAsync(userId, ReceiptMakerRoles, ct)) return Fail<NapeifpSubsidyDto>("Only a Financial Control maker can ask for a subsidy treatment.");
        if (string.IsNullOrWhiteSpace(note)) return Fail<NapeifpSubsidyDto>("Say why the subsidy is applied to the loan.");
        var s = await _repo.GetSubsidyAsync(subsidyId, ct);
        if (s is null) return Fail<NapeifpSubsidyDto>("Subsidy not found.");
        var a = await _repo.GetApplicationAsync(s.ApplicationId, ct);
        var policy = a is null ? null : await _repo.GetPolicyAsync(a.PolicyId, ct);
        if (a is null || policy is null) return Fail<NapeifpSubsidyDto>("The subsidy's application or policy is missing.");
        var mapping = (await _repo.GetMappingsForApplicationAsync(a.Id, ct)).FirstOrDefault(m => !m.IsUmbrella && m.FacilityId is not null);
        var facility = mapping?.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
        if (facility is null || !facility.IsLive || facility.CbsLoanId is null)
            return Fail<NapeifpSubsidyDto>("The ESP's loan is not booked and disbursed, so nothing can be applied to it.");
        // Checked here first, so no approval is raised for something the subsidy itself would refuse.
        if (policy.SubsidyTreatment != ProgrammeSubsidyTreatment.ApplyConfirmedReceiptToPrincipal)
            return Fail<NapeifpSubsidyDto>(
                $"Policy {policy.PolicyCode} v{policy.VersionNumber} holds the REA subsidy apart from the loan. No principal is reduced without an approved accounting and financing rule.");
        if (amount <= 0 || amount > s.HeldSeparately || s.TreatmentPendingAmount > 0)
            return Fail<NapeifpSubsidyDto>(s.TreatmentPendingAmount > 0
                ? $"Treatment {s.TreatmentApprovalReference} is still in progress."
                : $"Only confirmed receipts not yet applied can be applied: at most {s.Currency} {s.HeldSeparately:N2}.");
        // An earlier treatment posting recorded as rejected or not posted can still land (a late read-back, or its retry under the
        // same reference). Until it is settled, a new treatment could apply the same money twice.
        var earlier = await TreatmentPostingsAsync(s, facility.Id, ct);
        if (earlier.FirstOrDefault(CouldStillConfirm) is { } open)
            return Fail<NapeifpSubsidyDto>(
                $"Treatment posting {open.Reference} is {open.Status} and could still reach core banking, by a late read-back or its retry under the same reference. " +
                "Retry or settle that posting; a new treatment would apply the same money twice.");
        if (await UnappliedConfirmationsAsync(s, earlier, ct) is { Count: > 0 } late)
            return Fail<NapeifpSubsidyDto>($"Treatment posting {late[0].Reference} was confirmed by core banking after it was recorded as not posted. " +
                                           "Follow the treatment first so the ledger counts it.");
        // A subsidy or loan with an open difference that holds money is held (MC-024): checked here, before an approval is raised.
        var holds = (await _servicing.GetExceptionsAsync(s.Id, ct)).Concat(await _servicing.GetExceptionsAsync(facility.Id, ct))
            .Where(x => x.Status == ServicingExceptionStatus.Open && ServicingReconciliationRules.HoldsMoney(x.ExceptionType)
                        && !ServicingExceptionScopes.QuantityScoped(x.ExceptionType))
            .ToList();
        if (holds.Count > 0)
            return Fail<NapeifpSubsidyDto>($"{(holds[0].FacilityId == s.Id ? $"Subsidy {s.AssetReference}" : facility.FacilityReference)} has an open difference " +
                                           $"({holds[0].ExceptionType}: {holds[0].Detail}). It is resolved in the register before any subsidy is applied to the loan.");

        var source = $"SUBSIDY:{s.Id:N}:{s.EntryCount + 1}";
        var route = await _routing.RouteAsync(ApprovalActionType.ProgrammeSubsidyTreatment, ApprovalRoles.NormaliseProgramme(facility.Programme) ?? Programme,
            amount, ct);
        if (route.IsFailure) return Fail<NapeifpSubsidyDto>(route.Error);
        var draft = new ApprovalRequestDraft(ApprovalActionType.ProgrammeSubsidyTreatment, ApprovalRoles.NormaliseProgramme(facility.Programme) ?? Programme,
            facility.Id, facility.FacilityReference, facility.BorrowerPartyId, facility.BorrowerPartyName, facility.Currency, amount, source, null,
            s.AssetReference,
            $"Apply {s.Currency} {amount:N2} of the confirmed REA subsidy for {s.AssetReference} to {facility.FacilityReference}'s principal, under policy " +
            $"{policy.PolicyCode} v{policy.VersionNumber}'s approved rule. Entitled {s.EntitlementAmount:N2}, claimed {s.ClaimedAmount:N2}, received and confirmed " +
            $"{s.ReceivedAmount:N2}, applied before {s.AppliedToPrincipal:N2}. {note.Trim()}",
            a.CorrelationId, $"PST-{s.Id:N}-{s.EntryCount + 1}", userId, userName);
        var created = ApprovalRequest.Create(draft, route.Value, Now);
        if (created.IsFailure) return Fail<NapeifpSubsidyDto>(created.Error);
        await _approvals.AddRequestAsync(created.Value, ct);
        if (!await _approvals.TrySaveAsync(ct))
            return Fail<NapeifpSubsidyDto>("The approval request could not be saved (it may have been raised a moment ago). Reload the subsidy.");
        var submitted = await _submit.Handle(new SubmitApprovalRequestCommand(created.Value.Id, userId, userName), ct);
        if (!submitted.IsSuccess) return Fail<NapeifpSubsidyDto>(submitted.Error ?? "The approval request could not be submitted.");

        var fresh = await _repo.GetSubsidyAsync(subsidyId, ct) ?? s;
        var entry = fresh.RequestTreatment(policy.SubsidyTreatment, amount, facility.Id, created.Value.Id, created.Value.Reference, userId, userName, Now);
        if (entry.IsFailure) return Fail<NapeifpSubsidyDto>(entry.Error);
        await _repo.AddSubsidyEntryAsync(entry.Value, ct);
        await AuditAsync(a.Reference, "Subsidy", s.Id, a.Id, "RequestTreatment", userId, userName, a.CorrelationId, entry.Value.Note, ct);
        if (!await _repo.TrySaveAsync(ct)) return Fail<NapeifpSubsidyDto>("Someone else changed this subsidy a moment ago. Reload it.");
        return await DescribeSubsidyAsync(fresh, ct);
    }

    /// <summary>A decider records their stage of the treatment approval through the engine (which refuses the requester, anyone without the
    /// stage's role and an administrator without it); then the subsidy follows the approval.</summary>
    public async Task<ApplicationResult<NapeifpSubsidyDto>> DecideTreatmentAsync(Guid subsidyId, bool approve, string? reason, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<NapeifpSubsidyDto>(off);
        var s = await _repo.GetSubsidyAsync(subsidyId, ct);
        if (s?.TreatmentApprovalRequestId is not { } approvalId) return Fail<NapeifpSubsidyDto>("There is no treatment approval to decide.");
        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        if (approval?.CurrentStage is not { } stage) return Fail<NapeifpSubsidyDto>("The treatment approval is not waiting for anyone.");
        var outcome = approve
            ? ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Recommend : ApprovalDecisionOutcome.Approve
            : ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Return : ApprovalDecisionOutcome.Reject;
        var decided = await _decide.Handle(new DecideApprovalCommand(approvalId, stage, outcome, approval.Version, reason, userId, userName), ct);
        if (!decided.IsSuccess) return Fail<NapeifpSubsidyDto>(decided.Error ?? "The decision could not be recorded.");
        return await SyncTreatmentAsync(subsidyId, userId, userName, ct);
    }

    /// <summary>
    /// The subsidy follows its treatment, however it was decided (here or on My Approvals): approved, it goes to the posting orchestrator once
    /// as an FT-008 under the approval (the orchestrator's gate re-checks and claims the approval); confirmed by core banking, the amount is
    /// applied; refused, rejected or never posted, it is held separately again. Running it again changes nothing.
    /// </summary>
    public async Task<ApplicationResult<NapeifpSubsidyDto>> SyncTreatmentAsync(Guid subsidyId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<NapeifpSubsidyDto>(off);
        var s = await _repo.GetSubsidyAsync(subsidyId, ct);
        if (s is null) return Fail<NapeifpSubsidyDto>("Subsidy not found.");
        if (s.TreatmentPendingAmount <= 0 || s.TreatmentApprovalRequestId is not { } approvalId)
            return await FollowEarlierTreatmentsAsync(s, userId, userName, ct);
        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        var a = await _repo.GetApplicationAsync(s.ApplicationId, ct);
        ProgrammeSubsidyEntry? entry = null;
        if (approval is null || approval.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Returned or ApprovalRequestStatus.Cancelled)
        {
            var failed = s.TreatmentFailed($"The treatment approval was {approval?.Status.ToString() ?? "not found"}; the amount is held apart from the loan again.", Now);
            if (failed.IsFailure) return Fail<NapeifpSubsidyDto>(failed.Error);
            entry = failed.Value;
        }
        else if (approval.Status == ApprovalRequestStatus.Approved)
        {
            var instruction = s.TreatmentInstructionId is { } iid ? await _postings.GetAsync(iid, ct) : await _postings.FindByApprovalAsync(approvalId, ct);
            if (instruction is null)
            {
                var facility = await _facilities.GetByIdAsync(s.TreatmentFacilityId!.Value, ct);
                if (facility is null) return Fail<NapeifpSubsidyDto>("The ESP's facility was not found.");
                var submitted = await _orchestrator.SubmitAsync(new PostingInstructionDraft(FinancialTransactionType.FinancialAdjustment, PostingSourceSystem.Crms,
                    approval.SourceTransactionId!, facility.Id, facility.FacilityReference, facility.Programme ?? Programme, facility.BorrowerPartyId,
                    s.TreatmentPendingAmount, facility.Currency, Today, approval.Id, approval.Version,
                    Narrative: $"REA subsidy for {s.AssetReference} applied to principal under the approved rule"), userId, userName, a?.CorrelationId, ct);
                if (submitted.IsFailure)
                {
                    await AuditAsync(a?.Reference ?? s.AssetReference, "Subsidy", s.Id, s.ApplicationId, "TreatmentNotRaised", userId, userName, a?.CorrelationId,
                        submitted.Error, ct);
                    await _repo.TrySaveAsync(ct);
                    return Fail<NapeifpSubsidyDto>($"The posting could not be raised: {submitted.Error}");
                }
                instruction = submitted.Value;
                var fresh = await _repo.GetSubsidyAsync(subsidyId, ct) ?? s;
                fresh.AttachTreatmentInstruction(instruction.Id, Now);
                s = fresh;
                await AuditAsync(a?.Reference ?? s.AssetReference, "Subsidy", s.Id, s.ApplicationId, "TreatmentPostingRaised", userId, userName, a?.CorrelationId,
                    $"Posting {instruction.Reference} (FT-008) raised for {s.Currency} {instruction.Amount:N2}.", ct);
                if (!await _repo.TrySaveAsync(ct)) return Fail<NapeifpSubsidyDto>("Someone else changed this subsidy a moment ago. Reload it.");
                // Sent now if it can be; otherwise the orchestrator's worker sends it. Never sent twice.
                var sent = await _orchestrator.SendAsync(instruction.Id, ct);
                if (sent.IsSuccess) instruction = sent.Value;
                s = await _repo.GetSubsidyAsync(subsidyId, ct) ?? s;
            }
            if (instruction.Status is PostingStatus.Sent or PostingStatus.Unknown)
            {
                // The outcome only ever comes from reading core banking back (LR-013 Stage F); never a second send.
                var resolved = await _orchestrator.ResolveAsync(instruction.Id, ct);
                if (resolved.IsSuccess) instruction = resolved.Value;
                s = await _repo.GetSubsidyAsync(subsidyId, ct) ?? s;
            }
            if (instruction.Status == PostingStatus.Confirmed)
            {
                var applied = s.TreatmentApplied(instruction.Reference, Now);
                if (applied.IsSuccess) entry = applied.Value;
            }
            else if (instruction.Status is PostingStatus.Rejected or PostingStatus.Failed)
            {
                // Held apart again, but the posting is still followed: if core banking later shows it (or its retry lands), following the
                // treatment applies it then, and no new treatment can be asked for until it is settled.
                var failed = s.TreatmentFailed($"Posting {instruction.Reference} was {instruction.Status}; the amount is held apart from the loan again. " +
                                               "If core banking later shows the posting, or its retry lands, it is applied then.", Now);
                if (failed.IsSuccess) entry = failed.Value;
            }
        }
        if (entry is not null)
        {
            await _repo.AddSubsidyEntryAsync(entry, ct);
            await AuditAsync(a?.Reference ?? s.AssetReference, "Subsidy", s.Id, s.ApplicationId, entry.EntryType.ToString(), userId, userName, a?.CorrelationId,
                entry.Note, ct);
            if (entry.EntryType == ProgrammeSubsidyEntryType.TreatmentApplied && a is not null
                && await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct) is { } esp)
                await _events.SubsidyAsync(a, esp, s, entry, Now, ct);
            if (!await _repo.TrySaveAsync(ct)) return Fail<NapeifpSubsidyDto>("Someone else changed this subsidy a moment ago. Reload it.");
        }
        return await DescribeSubsidyAsync(s, ct);
    }

    /// <summary>
    /// Whether a treatment posting could still land in core banking. A confirmed or reversed one is settled. So is one stopped before it
    /// was ever sent whose approval was refused: it cannot be retried and nothing reached core banking. Every other one (rejected, failed,
    /// or in flight) can still be confirmed by a read-back or by its controlled retry under the same reference.
    /// </summary>
    public static bool CouldStillConfirm(FinancialPostingInstruction i) =>
        i.Status is not (PostingStatus.Confirmed or PostingStatus.Reversed)
        && !(i.Status == PostingStatus.Failed && i.AttemptCount == 0 && i.ApprovalStatus != PostingApprovalStatus.Verified);

    private async Task<IReadOnlyList<FinancialPostingInstruction>> TreatmentPostingsAsync(ProgrammeSubsidy s, Guid facilityId, CancellationToken ct)
    {
        var prefix = ProgrammeSubsidy.TreatmentSourcePrefix(s.Id);
        return (await _postings.GetForFacilityAsync(facilityId, ct))
            .Where(i => i.TransactionType == FinancialTransactionType.FinancialAdjustment && i.SourceTransactionId.StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>Confirmed treatment postings of the subsidy its ledger has not counted (other than the one in flight).</summary>
    private async Task<List<FinancialPostingInstruction>> UnappliedConfirmationsAsync(ProgrammeSubsidy s, IReadOnlyList<FinancialPostingInstruction> postings,
        CancellationToken ct)
    {
        var counted = (await _repo.GetSubsidyEntriesAsync([s.Id], ct))
            .Where(e => e.SubsidyId == s.Id && e.EntryType == ProgrammeSubsidyEntryType.TreatmentApplied && e.Reference is not null)
            .Select(e => e.Reference!)
            .ToHashSet(StringComparer.Ordinal);
        return postings.Where(i => i.Status == PostingStatus.Confirmed && i.Id != s.TreatmentInstructionId && !counted.Contains(i.Reference)).ToList();
    }

    /// <summary>
    /// With no treatment in flight: earlier treatment postings recorded as rejected or not posted are followed until settled. One still awaiting
    /// core banking is read back (never resent); one core banking turns out to hold is applied to the ledger from what is held separately.
    /// </summary>
    private async Task<ApplicationResult<NapeifpSubsidyDto>> FollowEarlierTreatmentsAsync(ProgrammeSubsidy s, Guid userId, string userName, CancellationToken ct)
    {
        if (s.TreatmentFacilityId is not { } facilityId) return await DescribeSubsidyAsync(s, ct);
        var postings = await TreatmentPostingsAsync(s, facilityId, ct);
        var awaiting = postings.Where(i => i.IsAwaitingReadBack).ToList();
        foreach (var waiting in awaiting)
            await _orchestrator.ResolveAsync(waiting.Id, ct);
        if (awaiting.Count > 0)
        {
            postings = await TreatmentPostingsAsync(s, facilityId, ct);
            s = await _repo.GetSubsidyAsync(s.Id, ct) ?? s;
        }
        var late = await UnappliedConfirmationsAsync(s, postings, ct);
        if (late.Count == 0) return await DescribeSubsidyAsync(s, ct);
        var a = await _repo.GetApplicationAsync(s.ApplicationId, ct);
        foreach (var posting in late)
        {
            var applied = s.LateTreatmentApplied(posting.Reference, posting.Amount, Now);
            if (applied.IsFailure)
            {
                await _exceptions.OpenAsync(s.Id, s.AssetReference, ServicingExceptionType.ProgrammeUnverifiedSubsidy, ServicingExceptionSeverity.High,
                    "Each confirmed subsidy posting within what was held separately", $"{posting.Reference} {posting.Amount:N2}", applied.Error,
                    $"NAP:SUBLATE:{posting.Id:N}", Now, ct);
                continue;
            }
            await _repo.AddSubsidyEntryAsync(applied.Value, ct);
            await AuditAsync(a?.Reference ?? s.AssetReference, "Subsidy", s.Id, s.ApplicationId, "TreatmentAppliedLate", userId, userName, a?.CorrelationId,
                applied.Value.Note, ct);
            if (a is not null && await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct) is { } esp)
                await _events.SubsidyAsync(a, esp, s, applied.Value, Now, ct);
        }
        if (!await _repo.TrySaveAsync(ct)) return Fail<NapeifpSubsidyDto>("Someone else changed this subsidy a moment ago. Reload it.");
        return await DescribeSubsidyAsync(s, ct);
    }

    private async Task<ApplicationResult<NapeifpSubsidyDto>> StepAsync(Guid subsidyId, string[] roles, string what, Guid userId, string userName,
        Func<ProgrammeSubsidy, CancellationToken, Task<Domain.Common.Result<ProgrammeSubsidyEntry>>> step, string action, CancellationToken ct)
    {
        if (await OffAsync(ct) is { } off) return Fail<NapeifpSubsidyDto>(off);
        if (!await HoldsAsync(userId, roles, ct)) return Fail<NapeifpSubsidyDto>($"Only {Roles_(roles)} can {what}.");
        var s = await _repo.GetSubsidyAsync(subsidyId, ct);
        if (s is null) return Fail<NapeifpSubsidyDto>("Subsidy not found.");
        var done = await step(s, ct);
        if (done.IsFailure) return Fail<NapeifpSubsidyDto>(done.Error);
        await _repo.AddSubsidyEntryAsync(done.Value, ct);
        var a = await _repo.GetApplicationAsync(s.ApplicationId, ct);
        await AuditAsync(a?.Reference ?? s.AssetReference, "Subsidy", s.Id, s.ApplicationId, action, userId, userName, a?.CorrelationId, done.Value.Note, ct);
        if (done.Value.EntryType == ProgrammeSubsidyEntryType.ReceiptConfirmed && a is not null
            && await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct) is { } esp)
            await _events.SubsidyAsync(a, esp, s, done.Value, Now, ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<NapeifpSubsidyDto>(done.Value.EntryType == ProgrammeSubsidyEntryType.ReceiptConfirmed
                ? "That REA payment was confirmed on a subsidy a moment ago, or someone else changed this subsidy. Reload it."
                : "Someone else changed this subsidy a moment ago. Reload it.");
        return await DescribeSubsidyAsync(s, ct);
    }

    private async Task<ApplicationResult<NapeifpSubsidyDto>> DescribeSubsidyAsync(ProgrammeSubsidy s, CancellationToken ct) =>
        ApplicationResult<NapeifpSubsidyDto>.Success(NapeifpSubsidyDto.From(s, await _repo.GetSubsidyEntriesAsync([s.Id], ct)));

    // ── Virtual-account collections (NAP-010, ADP-014) ─────────────────────────────────────────

    /// <summary>
    /// Attributes the collections the shared cash route matched to the ESP's facility by a virtual account (the route matches by the virtual
    /// account's facility, so the money already went to the right ESP loan, once): each receipt to the asset whose virtual account it came
    /// in on, and to that asset's farmer beneficiary (or the ESP when the asset has none). Moves no money; once per receipt (unique). A
    /// receipt whose virtual account belongs to another ESP's asset is raised in the register, never attributed.
    /// </summary>
    public async Task<ApplicationResult<NapeifpAttributionRunDto>> AttributeVirtualAccountCollectionsAsync(Guid facilityId, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<NapeifpAttributionRunDto>(off);
        if (!await HoldsAsync(userId, ProgrammeFinancingService.AttributionRoles, ct))
            return Fail<NapeifpAttributionRunDto>("Only a Financial Control or Internal Control maker, or a credit officer, can attribute collections.");
        var facility = await _facilities.GetByIdAsync(facilityId, ct);
        var mapping = facility is null ? null : await _repo.GetMappingByFacilityAsync(facility.Id, ct);
        if (facility is null || mapping is null || mapping.AdapterType != ProgrammeAdapterType.Napeifp)
            return Fail<NapeifpAttributionRunDto>("That is not a NAPEIFP ESP facility.");
        var esp = await _repo.GetParticipantAsync(mapping.ParticipantId, ct);
        int attributed = 0, already = 0, noAsset = 0, mismatched = 0, noBeneficiary = 0;
        var findings = new List<string>();
        var lines = (await _cash.GetLinesOfFacilityAsync(facility.Id, ct))
            .Where(l => l.Direction == CashLineDirection.Credit && !string.IsNullOrWhiteSpace(l.VirtualAccountNumber)
                        && l.Status is not (CashLineStatus.Returned or CashLineStatus.Suspense or CashLineStatus.NotARepayment or CashLineStatus.ReturnOfCredit))
            .ToList();
        foreach (var line in lines)
        {
            var key = line.Id.ToString();
            if (await _repo.GetAttributionAsync(ProgrammeRepaymentAttribution.CashLine, key, ct) is not null)
            {
                already++;
                continue;
            }
            var asset = await _repo.GetAssetByVirtualAccountAsync(line.VirtualAccountNumber!, ct);
            if (asset is null)
            {
                noAsset++;
                findings.Add($"Receipt {line.LineReference}: virtual account {CashStatementLine.Mask(line.VirtualAccountNumber)} is not linked to an asset; attribute it by hand.");
                continue;
            }
            if (asset.ApplicationId != mapping.ApplicationId || asset.EspParticipantId != mapping.ParticipantId)
            {
                mismatched++;
                findings.Add($"Receipt {line.LineReference} was matched to {facility.FacilityReference}, but its virtual account belongs to asset {asset.Reference} of another ESP facility.");
                await _exceptions.OpenAsync(facility.Id, facility.FacilityReference, ServicingExceptionType.ProgrammeFacilityMismatch, ServicingExceptionSeverity.High,
                    $"Asset {asset.Reference}'s ESP facility", facility.FacilityReference,
                    $"Collection {line.LineReference} on virtual account {CashStatementLine.Mask(line.VirtualAccountNumber)} reached {facility.FacilityReference}, but the account is asset {asset.Reference}'s, financed on application {asset.ApplicationReference}.",
                    $"NAP:VA:{line.Id:N}", Now, ct);
                continue;
            }
            // Attributed to whoever held the asset on the day the money arrived (its value date), from the asset's dated history, never to
            // whoever holds it when this runs. A day nobody held it (a lease ended, no one named yet) is left for staff to attribute by hand.
            var history = await _repo.GetBeneficiaryHistoryAsync(asset.Id, ct);
            var (known, holder) = ProgrammeAssetBeneficiaryPeriod.On(history, line.ValueDate);
            // No change in force that day: before the first lease the asset was the ESP's own (an asset with no history at all keeps the
            // beneficiary it was given before the history existed).
            Guid? payerId = known ? holder : history.Count == 0 ? asset.BeneficiaryParticipantId : null;
            if (known && holder is null)
            {
                noBeneficiary++;
                findings.Add($"Receipt {line.LineReference} of {line.ValueDate:dd MMM yyyy}: asset {asset.Reference} had no beneficiary that day; attribute it by hand.");
                continue;
            }
            var payer = payerId is { } b ? await _repo.GetParticipantAsync(b, ct) : esp;
            if (payer is null) continue;
            var made = ProgrammeRepaymentAttribution.Attribute(mapping, facility, payer, ProgrammeRepaymentAttribution.CashLine, key, line.AppliedAmount ?? line.Amount,
                facility.Currency, ProgrammeAttributionMethod.VirtualAccount, $"Virtual account {CashStatementLine.Mask(line.VirtualAccountNumber)} of {asset.Reference}.",
                userId, userName, Now, asset, payerId);
            if (made.IsFailure)
            {
                findings.Add($"Receipt {line.LineReference}: {made.Error}");
                continue;
            }
            await _repo.AddAttributionAsync(made.Value, ct);
            attributed++;
        }
        await AuditAsync(facility.FacilityReference, "Attribution", facility.Id, mapping.ApplicationId, "AttributeVirtualAccountCollections", userId, userName,
            mapping.CorrelationId, $"{attributed} attributed, {already} already, {noAsset} without an asset, {mismatched} mismatched, {noBeneficiary} on a day with no beneficiary.", ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<NapeifpAttributionRunDto>("Those collections were attributed by someone else a moment ago. Run it again.");
        return ApplicationResult<NapeifpAttributionRunDto>.Success(new(facility.Id, facility.FacilityReference, attributed, already, noAsset, mismatched, findings,
            noBeneficiary));
    }

    // ── Reconciliation ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// NAPEIFP's reconciliation of one application: the shared check of each mapping against its facility and core banking's loan (CPF-010's,
    /// including that core banking's principal is the approved amount, so no subsidy was netted into it); each subsidy's own ledger; every
    /// subsidy posting against what the ledger says was applied (never more, never one the ledger does not know); and every financed asset's
    /// installation evidence once the policy's days after disbursement have passed. Differences go to the one register and wait for a person.
    /// </summary>
    public async Task<ApplicationResult<NapeifpReconciliationDto>> ReconcileAsync(Guid applicationId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (await OffAsync(ct) is { } off) return Fail<NapeifpReconciliationDto>(off);
        var a = await _repo.GetApplicationAsync(applicationId, ct);
        if (a is null || a.AdapterType != ProgrammeAdapterType.Napeifp) return Fail<NapeifpReconciliationDto>("NAPEIFP application not found.");
        var shared = await _financing.ReconcileAsync(applicationId, userId, userName, ct);
        var findings = new List<string>(shared.IsSuccess ? shared.Data!.Findings : [$"The facility check could not run: {shared.Error}"]);
        var opened = shared.IsSuccess ? shared.Data!.ExceptionsOpened : 0;

        var mapping = (await _repo.GetMappingsForApplicationAsync(a.Id, ct)).FirstOrDefault(m => !m.IsUmbrella && m.FacilityId is not null);
        var facility = mapping?.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
        var postings = facility is null ? [] : (await _postings.GetForFacilityAsync(facility.Id, ct))
            .Where(i => i.TransactionType == FinancialTransactionType.FinancialAdjustment && i.SourceTransactionId.StartsWith("SUBSIDY:", StringComparison.Ordinal))
            .ToList();
        var subsidies = await _repo.GetSubsidiesForApplicationAsync(a.Id, ct);
        var entries = await _repo.GetSubsidyEntriesAsync(subsidies.Select(s => s.Id), ct);
        foreach (var s in subsidies)
        {
            var problems = s.Reconcile(entries).ToList();
            var confirmed = postings.Where(i => i.SourceTransactionId.StartsWith($"SUBSIDY:{s.Id:N}:", StringComparison.Ordinal)
                                                && i.Status == PostingStatus.Confirmed).Sum(i => i.Amount);
            if (confirmed != s.AppliedToPrincipal)
                problems.Add($"Core banking holds {s.Currency} {confirmed:N2} of confirmed subsidy postings; the subsidy ledger says {s.AppliedToPrincipal:N2} was applied.");
            if (problems.Count == 0) continue;
            findings.Add($"Subsidy {s.AssetReference}: {string.Join(" ", problems)}");
            if (await _exceptions.OpenAsync(s.Id, s.AssetReference, ServicingExceptionType.ProgrammeUnverifiedSubsidy, ServicingExceptionSeverity.High,
                    "The subsidy ledger, its approvals and its postings agree", string.Join(" ", problems),
                    $"REA subsidy for {s.AssetReference} does not reconcile: {string.Join(" ", problems)}", $"NAP:SUB:{s.Id:N}", Now, ct) is not null)
                opened++;
        }
        var known = subsidies.Select(s => $"SUBSIDY:{s.Id:N}:").ToList();
        foreach (var stray in postings.Where(i => !known.Any(k => i.SourceTransactionId.StartsWith(k, StringComparison.Ordinal))))
        {
            findings.Add($"Posting {stray.Reference} names a subsidy this application does not hold.");
            if (await _exceptions.OpenAsync(facility!.Id, facility.FacilityReference, ServicingExceptionType.ProgrammeCbsMismatch, ServicingExceptionSeverity.High,
                    "Only subsidy postings the ledger holds", stray.SourceTransactionId, $"Posting {stray.Reference} on {facility.FacilityReference} names an unknown subsidy.",
                    $"NAP:SUBPOST:{stray.Id:N}", Now, ct) is not null)
                opened++;
        }

        if (facility?.DisbursementDate is { } disbursed)
        {
            var days = await _policy.GetAsync<int>(ServicingPolicyKeys.NapeifpInstallationEvidenceDays, ct);
            if (Today > disbursed.AddDays(days))
                foreach (var asset in (await _repo.GetAssetsForApplicationAsync(a.Id, ct)).Where(x => x.Status is not (ProgrammeAssetStatus.Installed or ProgrammeAssetStatus.Retired)))
                {
                    findings.Add($"Asset {asset.Reference} has no verified installation evidence {days} days after disbursement.");
                    if (await _exceptions.OpenAsync(asset.Id, asset.Reference, ServicingExceptionType.ProgrammeMissingInstallationEvidence, ServicingExceptionSeverity.Medium,
                            $"Verified installation evidence within {days} days of {disbursed:dd MMM yyyy}", asset.Status.ToString(),
                            $"Asset {asset.Reference} financed on {facility.FacilityReference} has no verified installation record.", $"NAP:INST:{asset.Id:N}", Now, ct) is not null)
                        opened++;
                }
        }
        await AuditAsync(a.Reference, "Application", a.Id, a.Id, "ReconcileNapeifp", userId, userName, a.CorrelationId,
            findings.Count == 0 ? "Facility, core banking, subsidies and installation evidence agree." : string.Join(" ", findings), ct);
        await _repo.TrySaveAsync(ct);
        return ApplicationResult<NapeifpReconciliationDto>.Success(new(a.Id, a.Reference, opened, findings));
    }

    // ── Reads ────────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<IReadOnlyList<NapeifpAssetDto>>> AssetsAsync(Guid applicationId, CancellationToken ct = default) =>
        ApplicationResult<IReadOnlyList<NapeifpAssetDto>>.Success((await _repo.GetAssetsForApplicationAsync(applicationId, ct)).Select(NapeifpAssetDto.From).ToList());

    public async Task<ApplicationResult<IReadOnlyList<NapeifpSubsidyDto>>> SubsidiesAsync(Guid applicationId, CancellationToken ct = default)
    {
        var subsidies = await _repo.GetSubsidiesForApplicationAsync(applicationId, ct);
        var entries = await _repo.GetSubsidyEntriesAsync(subsidies.Select(s => s.Id), ct);
        return ApplicationResult<IReadOnlyList<NapeifpSubsidyDto>>.Success(subsidies.Select(s => NapeifpSubsidyDto.From(s, entries)).ToList());
    }

    /// <summary>The open exceptions held on the application's assets and subsidies (they hold nothing else).</summary>
    public async Task<ApplicationResult<IReadOnlyList<ProgrammeExceptionDto>>> AssetExceptionsAsync(Guid applicationId, CancellationToken ct = default)
    {
        var list = new List<ProgrammeExceptionDto>();
        var subjects = (await _repo.GetAssetsForApplicationAsync(applicationId, ct)).Select(x => x.Id)
            .Concat((await _repo.GetSubsidiesForApplicationAsync(applicationId, ct)).Select(s => s.Id));
        foreach (var id in subjects)
            list.AddRange((await _servicing.GetExceptionsAsync(id, ct)).Where(x => x.Status == ServicingExceptionStatus.Open)
                .Select(x => new ProgrammeExceptionDto(x.Id, x.DisplayReference, x.ExceptionType.ToString(), x.Severity.ToString(), x.Status.ToString(), x.Detail,
                    x.FirstSeenAt, x.FacilityReference)));
        return ApplicationResult<IReadOnlyList<ProgrammeExceptionDto>>.Success(list);
    }

    /// <summary>
    /// The lease-to-own report (NAP-003; the LR-017 P-ATTR hook): every financed asset with its ESP, the ESP's facility, the farmer
    /// beneficiary, the lease and the subsidy, and per ESP its facility and asset counts. Farmers' lease obligations are to their ESP and are
    /// never BOA exposure: BOA's exposure is the ESP's facility, attributed to the ESP by the portfolio (PORT-019).
    /// </summary>
    public async Task<ApplicationResult<NapeifpLeaseToOwnReportDto>> LeaseToOwnReportAsync(CancellationToken ct = default)
    {
        var assets = await _repo.GetAssetsAsync(Programme, ct);
        var participants = (await _repo.GetParticipantsByIdsAsync(assets.Select(a => a.EspParticipantId)
            .Concat(assets.Where(a => a.BeneficiaryParticipantId is not null).Select(a => a.BeneficiaryParticipantId!.Value)), ct)).ToDictionary(p => p.Id);
        var lines = new List<NapeifpLeaseToOwnLineDto>();
        var mappingsByApp = new Dictionary<Guid, IReadOnlyList<ProgrammeFacilityMapping>>();
        var subsidyByAsset = new Dictionary<Guid, ProgrammeSubsidy>();
        foreach (var appId in assets.Select(a => a.ApplicationId).Distinct())
        {
            mappingsByApp[appId] = await _repo.GetMappingsForApplicationAsync(appId, ct);
            foreach (var s in await _repo.GetSubsidiesForApplicationAsync(appId, ct))
                subsidyByAsset[s.AssetId] = s;
        }
        foreach (var a in assets)
        {
            var esp = participants.GetValueOrDefault(a.EspParticipantId);
            var farmer = a.BeneficiaryParticipantId is { } b ? participants.GetValueOrDefault(b) : null;
            var mapping = mappingsByApp[a.ApplicationId].FirstOrDefault(m => !m.IsUmbrella);
            var s = subsidyByAsset.GetValueOrDefault(a.Id);
            lines.Add(new(a.Id, a.Reference, a.AssetType.ToString(), esp?.SourceParticipantId ?? "", esp?.Name, mapping?.FacilityReference, farmer?.SourceParticipantId,
                farmer?.Name, a.LeaseStatus.ToString(), a.LeaseTermMonths, a.LeaseStartDate, a.LeaseInstalment, a.OwnershipTransferredOn, a.InstallationVerified,
                a.GrossCost, a.Currency, s?.Status.ToString(), s is { Status: not ProgrammeSubsidyStatus.Rejected } ? s.EntitlementAmount : 0m, s?.ReceivedAmount ?? 0m,
                s?.HeldSeparately ?? 0m, s?.AppliedToPrincipal ?? 0m));
        }
        var esps = new List<NapeifpEspPortfolioDto>();
        foreach (var group in assets.GroupBy(a => a.EspParticipantId))
        {
            var esp = participants.GetValueOrDefault(group.Key);
            var mappings = group.Select(a => a.ApplicationId).Distinct().SelectMany(id => mappingsByApp[id]).Where(m => !m.IsUmbrella).ToList();
            decimal? outstanding = null;
            foreach (var m in mappings.Where(m => m.FacilityId is not null))
                if (await _servicing.GetLatestAvailableProjectionAsync(m.FacilityId!.Value, ct) is { } p)
                    outstanding = (outstanding ?? 0m) + p.TotalOutstanding;
            var mine = lines.Where(l => group.Any(a => a.Id == l.AssetId)).ToList();
            esps.Add(new(group.Key, esp?.SourceParticipantId ?? "", esp?.Name ?? "", mappings.Select(m => m.FacilityReference).ToList(), mappings.Sum(m => m.Amount),
                outstanding, group.Count(), group.Count(a => a.AssetType == ProgrammeAssetType.SolarIrrigationKit),
                group.Count(a => a.AssetType == ProgrammeAssetType.ElectricCargoTricycle), group.Count(a => a.AssetType == ProgrammeAssetType.Other),
                group.Count(a => a.InstallationVerified), group.Count(a => a.LeaseStatus == ProgrammeLeaseStatus.Active),
                group.Count(a => a.LeaseStatus == ProgrammeLeaseStatus.OwnershipTransferred), group.Sum(a => a.GrossCost), mine.Sum(l => l.SubsidyEntitled),
                mine.Sum(l => l.SubsidyReceived), mine.Sum(l => l.SubsidyAppliedToPrincipal)));
        }
        return ApplicationResult<NapeifpLeaseToOwnReportDto>.Success(new(Now, esps, lines,
            "Farmers' lease-to-own instalments are owed to their ESP, not to BOA, and are not BOA exposure. BOA's exposure is each ESP's facility, " +
            "shown in the portfolio under NAPEIFP and attributed to the ESP. Outstanding is core banking's last balance, or not available."));
    }
}
