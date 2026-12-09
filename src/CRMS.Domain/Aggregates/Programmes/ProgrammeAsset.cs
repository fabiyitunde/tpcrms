using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Programmes;

/// <summary>What a staff member records about one energy asset an ESP finances (NAP-004).</summary>
public sealed record ProgrammeAssetDetails(
    ProgrammeAssetType AssetType,
    string? OtherDescription,
    string SerialNumber,
    string? Manufacturer,
    string? Model,
    decimal GrossCost,
    string Currency,
    string? DeploymentState,
    string? DeploymentLga,
    string? DeploymentLocation,
    string? GpsCoordinates);

/// <summary>
/// One energy asset financed through an Energy Service Provider under NAPEIFP (CRMS-LR-019 slice B, NAP-004, ADP-010, ADP-011): a solar
/// irrigation kit, an electric cargo tricycle or another approved asset, by its type and serial number (unique per programme and type: the
/// database refuses the same unit twice, so one unit is never financed or subsidised twice), with where it is deployed, which farmer
/// beneficiary uses it under a lease-to-own arrangement with the ESP (NAP-003), the verified installation evidence (NAP-009) and the virtual
/// account its collections arrive on (NAP-010, ADP-014).
/// <para>
/// An asset is never a loan and its beneficiary is never a BOA borrower (ADP-009): the ESP's facility, booked through the shared LR-003
/// booking, is the only BOA liability. Installation evidence is referenced, never stored here: one person records it and a different
/// person verifies it.
/// </para>
/// </summary>
public class ProgrammeAsset : AggregateRoot
{
    public string ProgrammeCode { get; private set; } = string.Empty;
    public Guid ApplicationId { get; private set; }
    public string ApplicationReference { get; private set; } = string.Empty;
    /// <summary>The ESP that finances, owns until transfer, installs and services the asset (the legal borrower, NAP-002).</summary>
    public Guid EspParticipantId { get; private set; }
    public ProgrammeAssetType AssetType { get; private set; }
    public string? OtherDescription { get; private set; }
    /// <summary>Normalised (upper case, letters and digits). Unique per programme and asset type.</summary>
    public string SerialNumber { get; private set; } = string.Empty;
    public string? Manufacturer { get; private set; }
    public string? Model { get; private set; }
    /// <summary>The gross asset or project cost before any subsidy (NAP-SUBSIDY "gross asset/project cost").</summary>
    public decimal GrossCost { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public string? DeploymentState { get; private set; }
    public string? DeploymentLga { get; private set; }
    public string? DeploymentLocation { get; private set; }
    public string? GpsCoordinates { get; private set; }

    /// <summary>The farmer beneficiary (a participant of type Farmer under this ESP). Never a borrower.</summary>
    public Guid? BeneficiaryParticipantId { get; private set; }
    public string? BeneficiarySourceId { get; private set; }
    public ProgrammeLeaseStatus LeaseStatus { get; private set; }
    public int? LeaseTermMonths { get; private set; }
    public DateOnly? LeaseStartDate { get; private set; }
    /// <summary>What the farmer pays the ESP per instalment under the lease. The farmer's obligation is to the ESP, not to BOA.</summary>
    public decimal? LeaseInstalment { get; private set; }
    public DateOnly? OwnershipTransferredOn { get; private set; }

    /// <summary>The virtual account (normalised) collections for this asset arrive on. Unique while set.</summary>
    public string? VirtualAccountNumber { get; private set; }

    public ProgrammeAssetStatus Status { get; private set; }
    public string? InstallationReference { get; private set; }
    public DateOnly? InstalledOn { get; private set; }
    public string? InstallationEvidenceHash { get; private set; }
    public string? InstallationNote { get; private set; }
    public Guid? InstallationRecordedByUserId { get; private set; }
    public string? InstallationRecordedBy { get; private set; }
    public DateTime? InstallationRecordedAt { get; private set; }
    public Guid? InstallationVerifiedByUserId { get; private set; }
    public string? InstallationVerifiedBy { get; private set; }
    public DateTime? InstallationVerifiedAt { get; private set; }

    public Guid RecordedByUserId { get; private set; }
    public string RecordedBy { get; private set; } = string.Empty;
    public DateTime RecordedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    /// <summary>Concurrency token, raised on every change.</summary>
    public int Version { get; private set; }

    private ProgrammeAsset() { }

    public bool InstallationVerified => Status == ProgrammeAssetStatus.Installed;

    /// <summary>The asset's own reference, never a name: its type and serial.</summary>
    public string Reference => $"{AssetType}:{SerialNumber}";

    public static string? NormaliseSerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return null;
        var compact = new string(serial.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return compact.Length == 0 ? null : compact;
    }

    public static Result<ProgrammeAsset> Record(ProgrammeFinancingApplication application, ProgrammeParticipant esp, ProgrammeAssetDetails d,
        Guid userId, string userName, DateTime nowUtc)
    {
        if (application.AdapterType != ProgrammeAdapterType.Napeifp)
            return Result.Failure<ProgrammeAsset>("Energy assets are recorded on NAPEIFP applications only.");
        if (esp.ParticipantType != ProgrammeParticipantType.Esp || esp.Id != application.ApplicantParticipantId)
            return Result.Failure<ProgrammeAsset>("An asset is recorded under the ESP that applied for its financing.");
        if (application.Status is ProgrammeApplicationStatus.Declined or ProgrammeApplicationStatus.Withdrawn)
            return Result.Failure<ProgrammeAsset>($"Application {application.Reference} is {application.Status}; no asset can be added to it.");
        if (userId == Guid.Empty)
            return Result.Failure<ProgrammeAsset>("Sign in again.");
        var serial = NormaliseSerial(d.SerialNumber);
        if (serial is null || serial.Length > 80)
            return Result.Failure<ProgrammeAsset>("The asset's serial number is required (up to 80 letters and digits).");
        if (d.AssetType == ProgrammeAssetType.Other && string.IsNullOrWhiteSpace(d.OtherDescription))
            return Result.Failure<ProgrammeAsset>("Describe the other approved energy asset.");
        if (d.GrossCost <= 0)
            return Result.Failure<ProgrammeAsset>("The gross asset cost must be above zero.");
        if (CreditFacility.NormaliseCurrency(d.Currency) is not { Valid: true } currency)
            return Result.Failure<ProgrammeAsset>("The currency must be a three-letter code.");
        if (currency.Code != application.Currency)
            return Result.Failure<ProgrammeAsset>($"The application is in {application.Currency}; the asset cost must be too.");
        var a = new ProgrammeAsset
        {
            ProgrammeCode = SwitchProgrammes.Canonical(application.ProgrammeCode)!,
            ApplicationId = application.Id,
            ApplicationReference = application.Reference,
            EspParticipantId = esp.Id,
            AssetType = d.AssetType,
            OtherDescription = Blank(d.OtherDescription),
            SerialNumber = serial,
            Manufacturer = Blank(d.Manufacturer),
            Model = Blank(d.Model),
            GrossCost = d.GrossCost,
            Currency = currency.Code,
            DeploymentState = Blank(d.DeploymentState),
            DeploymentLga = Blank(d.DeploymentLga),
            DeploymentLocation = Blank(d.DeploymentLocation),
            GpsCoordinates = Blank(d.GpsCoordinates),
            LeaseStatus = ProgrammeLeaseStatus.None,
            Status = ProgrammeAssetStatus.Recorded,
            RecordedByUserId = userId,
            RecordedBy = userName,
            RecordedAt = nowUtc,
            UpdatedAt = nowUtc,
            Version = 1,
        };
        a.SetAuditInfo(userName, isNew: true);
        return Result.Success(a);
    }

    /// <summary>
    /// The farmer beneficiary and the lease-to-own arrangement with the ESP (NAP-003). The farmer must be the ESP's own farmer and recorded
    /// as eligible; eligibility stays the programme's record and the farmer never becomes a borrower (ADP-009). A lease ends only by
    /// transfer or termination, after which another farmer may be named.
    /// </summary>
    public Result AssignBeneficiary(ProgrammeParticipant farmer, int? leaseTermMonths, DateOnly? leaseStart, decimal? leaseInstalment, DateTime nowUtc)
    {
        if (farmer.ParticipantType != ProgrammeParticipantType.Farmer || farmer.ParentParticipantId != EspParticipantId)
            return Result.Failure("Only a farmer recorded under this asset's ESP can be its beneficiary.");
        if (farmer.Eligibility != ProgrammeEligibilityStatus.Eligible)
            return Result.Failure($"Farmer {farmer.SourceParticipantId} is not recorded as eligible. Farmer eligibility is checked on its own, apart from the ESP's credit.");
        if (Status == ProgrammeAssetStatus.Retired)
            return Result.Failure("The asset is retired.");
        if (LeaseStatus == ProgrammeLeaseStatus.Active && BeneficiaryParticipantId != farmer.Id)
            return Result.Failure("The asset is leased to another farmer. End that lease first.");
        if (leaseTermMonths is < 1 or > 240)
            return Result.Failure("The lease term must be between 1 and 240 months.");
        if (leaseInstalment is < 0)
            return Result.Failure("The lease instalment cannot be negative.");
        BeneficiaryParticipantId = farmer.Id;
        BeneficiarySourceId = farmer.SourceParticipantId;
        LeaseTermMonths = leaseTermMonths;
        LeaseStartDate = leaseStart;
        LeaseInstalment = leaseInstalment;
        LeaseStatus = leaseTermMonths is null ? ProgrammeLeaseStatus.None : ProgrammeLeaseStatus.Active;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>The lease ends: ownership passes to the farmer, or the lease is terminated. Nothing about BOA's loan changes.</summary>
    public Result EndLease(bool transferred, DateOnly on, DateTime nowUtc)
    {
        if (LeaseStatus != ProgrammeLeaseStatus.Active)
            return Result.Failure("The asset has no active lease.");
        LeaseStatus = transferred ? ProgrammeLeaseStatus.OwnershipTransferred : ProgrammeLeaseStatus.Terminated;
        OwnershipTransferredOn = transferred ? on : null;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>The virtual account collections for this asset arrive on (NAP-010). It must be an approved, active virtual account of the
    /// shared cash route that collects for NAPEIFP and names this asset's ESP facility (ADP-014).</summary>
    public Result LinkVirtualAccount(CashCollectionAccount account, Guid espFacilityId, DateTime nowUtc)
    {
        if (account.Kind != CashCollectionAccountKind.VirtualAccount || !account.IsActive)
            return Result.Failure("Only an approved, active virtual account can be linked.");
        if (account.FacilityId != espFacilityId)
            return Result.Failure("The virtual account names a different facility from this asset's ESP facility.");
        if (account.Programme is { } p && SwitchProgrammes.Canonical(p) != SwitchProgrammes.Napeifp)
            return Result.Failure($"The virtual account collects for {p}, not NAPEIFP.");
        if (VirtualAccountNumber is { } held && held != account.AccountNumber)
            return Result.Failure($"The asset already has virtual account {CashStatementLine.Mask(held)}.");
        VirtualAccountNumber = account.AccountNumber;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>One person records the verified deployment and installation record (NAP-009): its reference, date and evidence fingerprint.</summary>
    public Result RecordInstallation(string reference, DateOnly installedOn, string? evidenceHash, string note, Guid userId, string userName, DateOnly today,
        DateTime nowUtc)
    {
        if (Status is not (ProgrammeAssetStatus.Recorded or ProgrammeAssetStatus.InstallationRejected))
            return Result.Failure($"The asset is {Status}; its installation is already recorded.");
        if (string.IsNullOrWhiteSpace(reference) || reference.Trim().Length > 100)
            return Result.Failure("Give the installation record's reference (up to 100 characters).");
        if (installedOn > today)
            return Result.Failure("An installation cannot be dated in the future.");
        if (string.IsNullOrWhiteSpace(note))
            return Result.Failure("Say what the installation record shows.");
        if (userId == Guid.Empty)
            return Result.Failure("Sign in again.");
        InstallationReference = reference.Trim();
        InstalledOn = installedOn;
        InstallationEvidenceHash = Blank(evidenceHash);
        InstallationNote = note.Trim();
        InstallationRecordedByUserId = userId;
        InstallationRecordedBy = userName;
        InstallationRecordedAt = nowUtc;
        InstallationVerifiedByUserId = null;
        InstallationVerifiedBy = null;
        InstallationVerifiedAt = null;
        Status = ProgrammeAssetStatus.InstallationRecorded;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>A different person verifies (or rejects) the installation record.</summary>
    public Result VerifyInstallation(bool confirm, string? reason, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status != ProgrammeAssetStatus.InstallationRecorded)
            return Result.Failure("There is no recorded installation waiting for verification.");
        if (userId == Guid.Empty)
            return Result.Failure("Sign in again.");
        if (userId == InstallationRecordedByUserId)
            return Result.Failure("You recorded this installation, so a second person must verify it.");
        if (!confirm && string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the installation record.");
        Status = confirm ? ProgrammeAssetStatus.Installed : ProgrammeAssetStatus.InstallationRejected;
        InstallationVerifiedByUserId = userId;
        InstallationVerifiedBy = userName;
        InstallationVerifiedAt = nowUtc;
        if (!confirm)
            InstallationNote = $"{InstallationNote} Rejected: {reason!.Trim()}";
        Touch(nowUtc);
        return Result.Success();
    }

    private void Touch(DateTime nowUtc)
    {
        UpdatedAt = nowUtc;
        Version++;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// One change of who an energy asset's collections are attributed to (CRMS-LR-019 NAP-003, NAP-010): from <see cref="EffectiveFrom"/>,
/// the farmer named (a lease or an assignment), or nobody (<see cref="ParticipantId"/> null: the lease ended by transfer or termination).
/// A receipt is attributed by the row in force on its value date, never by whoever holds the asset when the run happens, so March's money
/// stays March's farmer's after April's assignment. Rows are only ever added, through their own set (never a child collection).
/// </summary>
public class ProgrammeAssetBeneficiaryPeriod : Entity
{
    public Guid AssetId { get; private set; }
    public Guid? ParticipantId { get; private set; }
    public string? ParticipantSourceId { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }
    /// <summary>Assigned, OwnershipTransferred or LeaseTerminated.</summary>
    public string Change { get; private set; } = string.Empty;
    public DateTime RecordedAt { get; private set; }

    private ProgrammeAssetBeneficiaryPeriod() { }

    public static ProgrammeAssetBeneficiaryPeriod Assigned(ProgrammeAsset asset, ProgrammeParticipant farmer, DateOnly from, string actor, DateTime nowUtc) =>
        Make(asset, farmer.Id, farmer.SourceParticipantId, from, "Assigned", actor, nowUtc);

    public static ProgrammeAssetBeneficiaryPeriod Ended(ProgrammeAsset asset, bool transferred, DateOnly on, string actor, DateTime nowUtc) =>
        Make(asset, null, null, on, transferred ? "OwnershipTransferred" : "LeaseTerminated", actor, nowUtc);

    private static ProgrammeAssetBeneficiaryPeriod Make(ProgrammeAsset asset, Guid? participantId, string? sourceId, DateOnly from, string change,
        string actor, DateTime nowUtc)
    {
        var p = new ProgrammeAssetBeneficiaryPeriod
        {
            AssetId = asset.Id,
            ParticipantId = participantId,
            ParticipantSourceId = sourceId,
            EffectiveFrom = from,
            Change = change,
            RecordedAt = nowUtc,
        };
        p.SetAuditInfo(actor, isNew: true);
        return p;
    }

    /// <summary>
    /// Who the asset's collections on <paramref name="valueDate"/> belong to, from its history: the latest change on or before that date
    /// (a later-recorded change on the same day wins). <c>Known</c> is false when no change was in force that day: the asset was never
    /// leased, or the day is before its first lease, so it was still the ESP's own. A <c>Known</c> answer with no participant means a lease
    /// had ended and nobody held it that day: the receipt is left for staff to attribute, never given to the last farmer.
    /// </summary>
    public static (bool Known, Guid? ParticipantId) On(IReadOnlyList<ProgrammeAssetBeneficiaryPeriod> history, DateOnly valueDate)
    {
        var row = history.Where(h => h.EffectiveFrom <= valueDate).OrderBy(h => h.EffectiveFrom).ThenBy(h => h.RecordedAt).LastOrDefault();
        return row is null ? (false, null) : (true, row.ParticipantId);
    }
}
