using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Programmes;

/// <summary>The repayment channels a programme product policy may allow (A19-CHAN). Codes, so a later channel needs no schema change.</summary>
public static class ProgrammeChannels
{
    /// <summary>Cash paid into the borrower's own BOA account and collected by core banking's standing instruction or a teller.</summary>
    public const string CashOwnAccount = "CASH_OWN_ACCOUNT";
    /// <summary>Cash paid into a BOA collection account and matched through the shared collection-account route (CRMS-LR-010).</summary>
    public const string CashCollectionAccount = "CASH_COLLECTION_ACCOUNT";
    /// <summary>A bank transfer from the borrower's own bank (NAPEIFP ESP repayment).</summary>
    public const string BankTransfer = "BANK_TRANSFER";
    /// <summary>A virtual account attributed to one facility (NAPEIFP).</summary>
    public const string VirtualAccount = "VIRTUAL_ACCOUNT";
    /// <summary>A GMP debt offset. Never on unless the policy enables grain explicitly, with the GMP controls (ADP-021).</summary>
    public const string GrainOffset = "GRAIN_OFFSET";

    public static readonly IReadOnlyList<string> All = [CashOwnAccount, CashCollectionAccount, BankTransfer, VirtualAccount, GrainOffset];

    public static IReadOnlyList<string> Parse(string? csv) =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToUpperInvariant()).Distinct().ToList();

    /// <summary>The channel a cash receipt arrived by, as the policy names it.</summary>
    public static bool IsCash(string channel) => channel is CashOwnAccount or CashCollectionAccount;
}

/// <summary>What a maker proposes as one version of a programme product policy.</summary>
public sealed record ProgrammePolicyTerms(
    string ProgrammeCode,
    ProgrammeAdapterType AdapterType,
    string PolicyCode,
    string Name,
    Guid LoanProductId,
    string ProductCode,
    int CbsProductId,
    Guid? ProductVersionId,
    ProgrammeBorrowerModel BorrowerModel,
    string? Commodity,
    string? FarmingCycle,
    string? Season,
    int TenorMonths,
    int PrincipalGraceMonths,
    int InterestGraceMonths,
    ProgrammeRepaymentFrequency RepaymentFrequency,
    int? HarvestWindowFromMonth,
    int? HarvestWindowToMonth,
    ProgrammePrincipalAllocation PrincipalAllocation,
    string? ApprovedCharges,
    IReadOnlyList<string> RepaymentChannels,
    bool GrainEnabled,
    bool GuaranteeReferencesRequired,
    decimal? MaxMemberSubLimit,
    string? SubsidyPolicy,
    string ApprovalAuthority,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string ApprovalReference,
    string Reason,
    decimal? SubsidyMaxPercent = null,
    ProgrammeSubsidyTreatment SubsidyTreatment = ProgrammeSubsidyTreatment.HoldSeparately);

/// <summary>
/// One version of a programme product policy (CRMS-LR-019 A19-POLICY, CPF-CFG, A19-TBL ProgrammeProductAdapterConfiguration and
/// ProgrammeRepaymentPolicy): which core banking product a programme lends on, for which borrower structure, over what tenor and grace,
/// with which harvest window, principal allocation and repayment channels. Versioned, approved by a second person, effective-dated,
/// audited and never edited: a change is a new version, and a version a facility has used can only be superseded or retired.
/// <para>
/// No interest rate is held here (no hardcoded rates): the rate, interest method and the schedule itself are core banking's product's,
/// read at booking. The tenor and grace are what the CRMS checks core banking's schedule against, so the onion pilot (6 months, 4 months'
/// grace, harvest around month 4, settlement by month 6, cash) is configuration and a core banking product, never code (CPF-ONION).
/// </para>
/// </summary>
public class ProgrammeProductPolicy : AggregateRoot
{
    public string ProgrammeCode { get; private set; } = string.Empty;
    public ProgrammeAdapterType AdapterType { get; private set; }
    public string PolicyCode { get; private set; } = string.Empty;
    public int VersionNumber { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public Guid LoanProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    public int CbsProductId { get; private set; }
    public Guid? ProductVersionId { get; private set; }
    public ProgrammeBorrowerModel BorrowerModel { get; private set; }
    public string? Commodity { get; private set; }
    public string? FarmingCycle { get; private set; }
    public string? Season { get; private set; }
    public int TenorMonths { get; private set; }
    public int PrincipalGraceMonths { get; private set; }
    public int InterestGraceMonths { get; private set; }
    public ProgrammeRepaymentFrequency RepaymentFrequency { get; private set; }
    public int? HarvestWindowFromMonth { get; private set; }
    public int? HarvestWindowToMonth { get; private set; }
    public ProgrammePrincipalAllocation PrincipalAllocation { get; private set; }
    public string? ApprovedCharges { get; private set; }
    /// <summary>Comma-separated <see cref="ProgrammeChannels"/> codes.</summary>
    public string RepaymentChannels { get; private set; } = string.Empty;
    public bool GrainEnabled { get; private set; }
    public bool GuaranteeReferencesRequired { get; private set; }
    public decimal? MaxMemberSubLimit { get; private set; }
    public string? SubsidyPolicy { get; private set; }
    /// <summary>NAPEIFP (NAP-SUBSIDY): the most REA may subsidise, as a percentage of the gross asset cost (the framework contemplates up to
    /// 60). Null: the policy has no subsidy rule and no entitlement can be recorded under it.</summary>
    public decimal? SubsidyMaxPercent { get; private set; }
    /// <summary>NAPEIFP (NAP-008, DOD-08): the approved accounting and financing rule for a confirmed subsidy receipt. Held separately unless
    /// BOA approved applying it to principal.</summary>
    public ProgrammeSubsidyTreatment SubsidyTreatment { get; private set; }
    public string ApprovalAuthority { get; private set; } = string.Empty;
    public DateOnly EffectiveFrom { get; private set; }
    public DateOnly? EffectiveTo { get; private set; }
    public ProgrammePolicyStatus Status { get; private set; }
    /// <summary>1 while this is the version in force for its programme and policy code, else null (unique index).</summary>
    public byte? ActiveMarker { get; private set; }
    public string ApprovalReference { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public Guid MakerUserId { get; private set; }
    public string MakerName { get; private set; } = string.Empty;
    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? RejectionReason { get; private set; }
    /// <summary>When a facility was first booked on this version. From then on it is never edited (it never is) and never deleted.</summary>
    public DateTime? FirstUsedAt { get; private set; }
    public int Revision { get; private set; }

    private ProgrammeProductPolicy() { }

    public IReadOnlyList<string> Channels => ProgrammeChannels.Parse(RepaymentChannels);
    public bool IsInForce(DateOnly on) => Status == ProgrammePolicyStatus.Active && EffectiveFrom <= on && (EffectiveTo is null || on <= EffectiveTo);
    public bool AllowsChannel(string channel)
    {
        var code = channel.Trim().ToUpperInvariant();
        if (code == ProgrammeChannels.GrainOffset && !GrainEnabled)
            return false;
        return Channels.Contains(code);
    }

    public static Result<ProgrammeProductPolicy> Propose(ProgrammePolicyTerms t, int versionNumber, Guid makerUserId, string makerName,
        IEnumerable<string> makerRoles, DateOnly today)
    {
        if (!FinancialControlRoles.CanControl(makerRoles))
            return Result.Failure<ProgrammeProductPolicy>("Only a system administrator or a risk manager can propose a programme product policy.");
        if (makerUserId == Guid.Empty)
            return Result.Failure<ProgrammeProductPolicy>("Sign in again.");
        var programme = SwitchProgrammes.Specific(t.ProgrammeCode);
        if (programme is null || programme.Length > 50)
            return Result.Failure<ProgrammeProductPolicy>("Give the programme code (up to 50 characters).");
        var code = (t.PolicyCode ?? "").Trim().ToUpperInvariant();
        if (code.Length is 0 or > 50)
            return Result.Failure<ProgrammeProductPolicy>("Give the policy code (up to 50 characters).");
        if (string.IsNullOrWhiteSpace(t.Name))
            return Result.Failure<ProgrammeProductPolicy>("Give the policy a name.");
        if (t.LoanProductId == Guid.Empty || string.IsNullOrWhiteSpace(t.ProductCode))
            return Result.Failure<ProgrammeProductPolicy>("Choose the loan product.");
        if (t.CbsProductId <= 0)
            return Result.Failure<ProgrammeProductPolicy>("The loan product is not linked to a core banking product.");
        if (t.TenorMonths is < 1 or > 120)
            return Result.Failure<ProgrammeProductPolicy>("The tenor must be between 1 and 120 months.");
        if (t.PrincipalGraceMonths < 0 || t.InterestGraceMonths < 0 || t.PrincipalGraceMonths >= t.TenorMonths || t.InterestGraceMonths >= t.TenorMonths)
            return Result.Failure<ProgrammeProductPolicy>("Grace on principal and on interest must each be shorter than the tenor.");
        if (t.InterestGraceMonths > t.PrincipalGraceMonths)
            return Result.Failure<ProgrammeProductPolicy>("Interest grace cannot outlast principal grace.");
        if (t.HarvestWindowFromMonth is { } hf && (hf < 1 || hf > t.TenorMonths))
            return Result.Failure<ProgrammeProductPolicy>("The harvest window must fall within the tenor.");
        if (t.HarvestWindowToMonth is { } ht && (ht < (t.HarvestWindowFromMonth ?? 1) || ht > t.TenorMonths))
            return Result.Failure<ProgrammeProductPolicy>("The harvest window must end within the tenor and not before it starts.");
        var channels = t.RepaymentChannels.Select(c => c.Trim().ToUpperInvariant()).Where(c => c.Length > 0).Distinct().ToList();
        if (channels.Count == 0)
            return Result.Failure<ProgrammeProductPolicy>("Name at least one repayment channel.");
        if (channels.FirstOrDefault(c => !ProgrammeChannels.All.Contains(c)) is { } unknown)
            return Result.Failure<ProgrammeProductPolicy>($"{unknown} is not a repayment channel the CRMS knows.");
        if (channels.Contains(ProgrammeChannels.GrainOffset) != t.GrainEnabled)
            return Result.Failure<ProgrammeProductPolicy>("Grain repayment is offered only when grain is enabled explicitly, and enabled only with the grain channel.");
        if (t.MaxMemberSubLimit is <= 0)
            return Result.Failure<ProgrammeProductPolicy>("A member sub-limit cap must be above zero.");
        if (t.SubsidyMaxPercent is { } cap && (cap <= 0 || cap > 100))
            return Result.Failure<ProgrammeProductPolicy>("The subsidy cap must be above 0% and at most 100% of the gross asset cost.");
        if (t.SubsidyTreatment == ProgrammeSubsidyTreatment.ApplyConfirmedReceiptToPrincipal && t.SubsidyMaxPercent is null)
            return Result.Failure<ProgrammeProductPolicy>("A subsidy treatment rule needs the subsidy cap it applies to.");
        if (t.BorrowerModel == ProgrammeBorrowerModel.Esp != (t.AdapterType == ProgrammeAdapterType.Napeifp))
            return Result.Failure<ProgrammeProductPolicy>("A NAPEIFP policy lends to the ESP (borrower structure Esp), and only NAPEIFP does.");
        if (string.IsNullOrWhiteSpace(t.ApprovalAuthority))
            return Result.Failure<ProgrammeProductPolicy>("Name the approval authority for the policy.");
        if (string.IsNullOrWhiteSpace(t.ApprovalReference) || string.IsNullOrWhiteSpace(t.Reason))
            return Result.Failure<ProgrammeProductPolicy>("Give the approval reference and the reason.");
        if (t.EffectiveFrom < today)
            return Result.Failure<ProgrammeProductPolicy>("A policy cannot take effect on a date that has passed.");
        if (t.EffectiveTo is { } end && end < t.EffectiveFrom)
            return Result.Failure<ProgrammeProductPolicy>("The end date cannot be before the start date.");

        var p = new ProgrammeProductPolicy
        {
            ProgrammeCode = programme,
            AdapterType = t.AdapterType,
            PolicyCode = code,
            VersionNumber = versionNumber,
            Name = t.Name.Trim(),
            LoanProductId = t.LoanProductId,
            ProductCode = t.ProductCode.Trim(),
            CbsProductId = t.CbsProductId,
            ProductVersionId = t.ProductVersionId,
            BorrowerModel = t.BorrowerModel,
            Commodity = Blank(t.Commodity),
            FarmingCycle = Blank(t.FarmingCycle),
            Season = Blank(t.Season),
            TenorMonths = t.TenorMonths,
            PrincipalGraceMonths = t.PrincipalGraceMonths,
            InterestGraceMonths = t.InterestGraceMonths,
            RepaymentFrequency = t.RepaymentFrequency,
            HarvestWindowFromMonth = t.HarvestWindowFromMonth,
            HarvestWindowToMonth = t.HarvestWindowToMonth,
            PrincipalAllocation = t.PrincipalAllocation,
            ApprovedCharges = Blank(t.ApprovedCharges),
            RepaymentChannels = string.Join(",", channels),
            GrainEnabled = t.GrainEnabled,
            GuaranteeReferencesRequired = t.GuaranteeReferencesRequired,
            MaxMemberSubLimit = t.MaxMemberSubLimit,
            SubsidyPolicy = Blank(t.SubsidyPolicy),
            SubsidyMaxPercent = t.SubsidyMaxPercent,
            SubsidyTreatment = t.SubsidyTreatment,
            ApprovalAuthority = t.ApprovalAuthority.Trim(),
            EffectiveFrom = t.EffectiveFrom,
            EffectiveTo = t.EffectiveTo,
            Status = ProgrammePolicyStatus.PendingApproval,
            ApprovalReference = t.ApprovalReference.Trim(),
            Reason = t.Reason.Trim(),
            MakerUserId = makerUserId,
            MakerName = makerName,
            Revision = 1,
        };
        p.SetAuditInfo(makerName, isNew: true);
        return Result.Success(p);
    }

    /// <summary>A different person approves the version; it is in force from its start date. The version it replaces is superseded by the
    /// caller (<see cref="Supersede"/>) in the same save.</summary>
    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> roles, DateOnly today, DateTime nowUtc, int? expectedRevision = null)
    {
        if (expectedRevision is { } e && e != Revision)
            return Result.Failure("The policy changed since you opened it. Reload it before approving.");
        if (Status != ProgrammePolicyStatus.PendingApproval)
            return Result.Failure($"This version is {Status}; there is nothing to approve.");
        if (!FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can approve a programme product policy.");
        if (checkerUserId == Guid.Empty)
            return Result.Failure("Sign in again.");
        if (checkerUserId == MakerUserId)
            return Result.Failure("The person who proposed a policy cannot approve it. A second person must approve it.");
        if (EffectiveFrom < today)
            return Result.Failure("The policy's start date has passed. Reject it and propose it again.");
        Status = ProgrammePolicyStatus.Active;
        ActiveMarker = 1;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = nowUtc;
        Revision++;
        return Result.Success();
    }

    public Result Reject(Guid checkerUserId, string checkerName, string reason, IEnumerable<string> roles, DateTime nowUtc)
    {
        if (Status != ProgrammePolicyStatus.PendingApproval)
            return Result.Failure($"This version is {Status}; there is nothing to reject.");
        if (!FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can reject a programme product policy.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the policy.");
        Status = ProgrammePolicyStatus.Rejected;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = nowUtc;
        RejectionReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    /// <summary>A newer version took over from <paramref name="from"/>: this one ends the day before and is never used again.</summary>
    public void Supersede(DateOnly from)
    {
        if (Status != ProgrammePolicyStatus.Active)
            return;
        Status = ProgrammePolicyStatus.Superseded;
        ActiveMarker = null;
        EffectiveTo = from.AddDays(-1) < EffectiveFrom ? EffectiveFrom : from.AddDays(-1);
        Revision++;
    }

    /// <summary>A facility was booked on this version: from now on it is immutable evidence of what that facility was approved on.</summary>
    public void MarkUsed(DateTime nowUtc)
    {
        if (FirstUsedAt is not null) return;
        FirstUsedAt = nowUtc;
        Revision++;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
