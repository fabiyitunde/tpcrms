using CRMS.Application.Programmes;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// NAPEIFP energy financing (CRMS-LR-019 slice B): ESPs, farmer beneficiaries, applications, energy assets, installation evidence, the REA
/// subsidy and virtual-account attribution. The shared calls (policies, credit decision, booking, schedule, reconciliation) are the programme
/// methods every programme uses. Each call runs in its own scope, one after another, never together; the services decide who may do what.
/// </summary>
public partial class ApplicationService
{
    private static NapeifpProgrammeService Napeifp(IServiceProvider sp) => sp.GetRequiredService<NapeifpProgrammeService>();

    public Task<ApiResponse<ProgrammeIntakeResultDto>> RecordNapeifpEspAsync(NapeifpEspRequest request) =>
        ProgrammeAsync("Recording the ESP", (sp, id, name) => Napeifp(sp).RecordEspAsync(request, id, name));

    public Task<ApiResponse<ProgrammeIntakeResultDto>> RecordNapeifpFarmerAsync(NapeifpFarmerRequest request) =>
        ProgrammeAsync("Recording the farmer", (sp, id, name) => Napeifp(sp).RecordFarmerAsync(request, id, name));

    public Task<ApiResponse<ProgrammeIntakeResultDto>> RecordNapeifpApplicationAsync(NapeifpApplicationRequest request) =>
        ProgrammeAsync("Recording the application", (sp, id, name) => Napeifp(sp).RecordApplicationAsync(request, id, name));

    public Task<ApiResponse<IReadOnlyList<NapeifpAssetDto>>> GetNapeifpAssetsAsync(Guid applicationId) =>
        ProgrammeAsync("Loading the assets", (sp, _, _) => Napeifp(sp).AssetsAsync(applicationId));

    public Task<ApiResponse<IReadOnlyList<NapeifpSubsidyDto>>> GetNapeifpSubsidiesAsync(Guid applicationId) =>
        ProgrammeAsync("Loading the subsidies", (sp, _, _) => Napeifp(sp).SubsidiesAsync(applicationId));

    public Task<ApiResponse<IReadOnlyList<ProgrammeExceptionDto>>> GetNapeifpAssetExceptionsAsync(Guid applicationId) =>
        ProgrammeAsync("Loading the asset exceptions", (sp, _, _) => Napeifp(sp).AssetExceptionsAsync(applicationId));

    public Task<ApiResponse<NapeifpAssetDto>> RecordNapeifpAssetAsync(Guid applicationId, NapeifpAssetRequest request) =>
        ProgrammeAsync("Recording the asset", (sp, id, name) => Napeifp(sp).RecordAssetAsync(applicationId, request, id, name));

    public Task<ApiResponse<NapeifpAssetDto>> AssignNapeifpBeneficiaryAsync(Guid assetId, NapeifpBeneficiaryRequest request) =>
        ProgrammeAsync("Naming the beneficiary", (sp, id, name) => Napeifp(sp).AssignBeneficiaryAsync(assetId, request, id, name));

    public Task<ApiResponse<NapeifpAssetDto>> EndNapeifpLeaseAsync(Guid assetId, bool transferred, DateOnly on) =>
        ProgrammeAsync("Ending the lease", (sp, id, name) => Napeifp(sp).EndLeaseAsync(assetId, transferred, on, id, name));

    public Task<ApiResponse<NapeifpAssetDto>> LinkNapeifpVirtualAccountAsync(Guid assetId, string bankCode, string virtualAccount) =>
        ProgrammeAsync("Linking the virtual account", (sp, id, name) => Napeifp(sp).LinkVirtualAccountAsync(assetId, bankCode, virtualAccount, id, name));

    public Task<ApiResponse<NapeifpAssetDto>> RecordNapeifpInstallationAsync(Guid assetId, string reference, DateOnly installedOn, string? evidenceHash, string note) =>
        ProgrammeAsync("Recording the installation", (sp, id, name) => Napeifp(sp).RecordInstallationAsync(assetId, reference, installedOn, evidenceHash, note, id, name));

    public Task<ApiResponse<NapeifpAssetDto>> VerifyNapeifpInstallationAsync(Guid assetId, bool confirm, string? reason) =>
        ProgrammeAsync("Verifying the installation", (sp, id, name) => Napeifp(sp).VerifyInstallationAsync(assetId, confirm, reason, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> RecordNapeifpEntitlementAsync(Guid assetId, decimal percent, string conditions, string reaReference) =>
        ProgrammeAsync("Recording the entitlement", (sp, id, name) => Napeifp(sp).RecordEntitlementAsync(assetId, percent, conditions, reaReference, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> DecideNapeifpEntitlementAsync(Guid subsidyId, bool approve, string? reason) =>
        ProgrammeAsync("Deciding the entitlement", (sp, id, name) => Napeifp(sp).DecideEntitlementAsync(subsidyId, approve, reason, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> RecordNapeifpKpiAsync(Guid subsidyId, string reference, DateOnly completedOn, string note) =>
        ProgrammeAsync("Recording the KPI completion", (sp, id, name) => Napeifp(sp).RecordKpiAsync(subsidyId, reference, completedOn, note, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> VerifyNapeifpKpiAsync(Guid subsidyId, bool confirm, string? reason) =>
        ProgrammeAsync("Verifying the KPI completion", (sp, id, name) => Napeifp(sp).VerifyKpiAsync(subsidyId, confirm, reason, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> ClaimNapeifpSubsidyAsync(Guid subsidyId, string reference, decimal amount, DateOnly claimedOn) =>
        ProgrammeAsync("Lodging the claim", (sp, id, name) => Napeifp(sp).ClaimAsync(subsidyId, reference, amount, claimedOn, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> RecordNapeifpReceiptAsync(Guid subsidyId, decimal amount, string bankReference, DateOnly receivedOn) =>
        ProgrammeAsync("Recording the receipt", (sp, id, name) => Napeifp(sp).RecordReceiptAsync(subsidyId, amount, bankReference, receivedOn, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> ConfirmNapeifpReceiptAsync(Guid subsidyId, bool confirm, string? reason) =>
        ProgrammeAsync("Confirming the receipt", (sp, id, name) => Napeifp(sp).ConfirmReceiptAsync(subsidyId, confirm, reason, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> RequestNapeifpTreatmentAsync(Guid subsidyId, decimal amount, string note) =>
        ProgrammeAsync("Asking for the treatment", (sp, id, name) => Napeifp(sp).RequestTreatmentAsync(subsidyId, amount, note, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> DecideNapeifpTreatmentAsync(Guid subsidyId, bool approve, string? reason) =>
        ProgrammeAsync("Deciding the treatment", (sp, id, name) => Napeifp(sp).DecideTreatmentAsync(subsidyId, approve, reason, id, name));

    public Task<ApiResponse<NapeifpSubsidyDto>> SyncNapeifpTreatmentAsync(Guid subsidyId) =>
        ProgrammeAsync("Following the treatment", (sp, id, name) => Napeifp(sp).SyncTreatmentAsync(subsidyId, id, name));

    public Task<ApiResponse<NapeifpAttributionRunDto>> AttributeNapeifpVirtualAccountsAsync(Guid facilityId) =>
        ProgrammeAsync("Attributing the collections", (sp, id, name) => Napeifp(sp).AttributeVirtualAccountCollectionsAsync(facilityId, id, name));

    public Task<ApiResponse<ProgrammeAttributionDto>> AttributeNapeifpRepaymentAsync(Guid facilityId, string sourceKind, string sourceKey, Guid payerId,
        Guid? assetId, string? note) =>
        ProgrammeAsync("Attributing the repayment", (sp, id, name) =>
            Programmes(sp).AttributeRepaymentAsync(facilityId, sourceKind, sourceKey, payerId, note, id, name, default, assetId));

    public Task<ApiResponse<NapeifpReconciliationDto>> ReconcileNapeifpApplicationAsync(Guid applicationId) =>
        ProgrammeAsync("Reconciling the application", (sp, id, name) => Napeifp(sp).ReconcileAsync(applicationId, id, name));

    public Task<ApiResponse<NapeifpLeaseToOwnReportDto>> GetNapeifpLeaseToOwnReportAsync() =>
        ProgrammeAsync("Loading the lease-to-own report", (sp, _, _) => Napeifp(sp).LeaseToOwnReportAsync());
}
