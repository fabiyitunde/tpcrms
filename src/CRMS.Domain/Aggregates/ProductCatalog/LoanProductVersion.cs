using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.ProductCatalog;

/// <summary>
/// What a maker proposes for a product version (CRMS-LR-002 FR-001). The CRMS keeps the parts core
/// banking has no place for (category, borrower types, limits it lends within, permitted repayment
/// channels, grace and the policy references); the interest, schedule and charges stay in core banking
/// and are captured in <see cref="ProductTermsSnapshot"/>.
/// </summary>
public sealed record ProductVersionTerms(
    ProductCategory Category,
    IReadOnlyCollection<FacilityBorrowerType> EligibleBorrowerTypes,
    IReadOnlyCollection<RepaymentChannel> RepaymentChannels,
    string Currency,
    decimal MinAmount,
    decimal MaxAmount,
    int MinTenorMonths,
    int MaxTenorMonths,
    int GraceMonths,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string ApprovalReference,
    string? InterestPolicy = null,
    string? RepaymentPolicy = null,
    string? GracePolicy = null,
    string? FeePolicy = null,
    string? CollateralPolicy = null,
    string? DisbursementPolicy = null);

/// <summary>
/// One version of a loan product's terms (CRMS-LR-002). Its own aggregate, keyed by the product, so the
/// existing <see cref="LoanProduct"/> stays the product register (code, name, segment, checklists) and
/// gains a history without being rebuilt (AP-01).
/// <para>
/// A maker drafts a version and a different person approves it (no one approves their own change,
/// whatever their role: there is no administrator bypass). An approved version is never edited: a
/// change is a new version, and the version it replaces is closed the day before the new one starts.
/// The version in force on a date is the approved one whose effective range covers it, so terms can be
/// approved ahead of the day they start, and a loan made on a date is always judged by that date's terms.
/// </para>
/// <para>
/// The database holds what it can: one version number per product, one Active version per product, and
/// one open change per product (<see cref="ActiveMarker"/>, <see cref="OpenMarker"/>), with
/// <see cref="Revision"/> as the concurrency token so two approvals cannot both land.
/// </para>
/// </summary>
public class LoanProductVersion : AggregateRoot
{
    public const int MaxPolicyLength = 1000;

    public Guid LoanProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    public int VersionNumber { get; private set; }
    /// <summary>The version that was Active when this one was drafted (null for the first). Approval is
    /// refused if another version was approved in between: the checker would be judging a stale change.</summary>
    public int? BasedOnVersionNumber { get; private set; }

    public DateOnly EffectiveFrom { get; private set; }
    /// <summary>The last day the version is in force; null while open-ended.</summary>
    public DateOnly? EffectiveTo { get; private set; }
    public ProductVersionStatus Status { get; private set; }

    /// <summary>1 while Active, otherwise null: a unique index on (product, marker) lets the database
    /// refuse a second Active version, while any number of other rows hold null.</summary>
    public byte? ActiveMarker { get; private set; }
    /// <summary>1 while Draft or PendingApproval, otherwise null: one open change per product.</summary>
    public byte? OpenMarker { get; private set; }

    public ProductCategory Category { get; private set; }
    /// <summary>Comma-separated <see cref="FacilityBorrowerType"/> names.</summary>
    public string EligibleBorrowerTypes { get; private set; } = string.Empty;
    /// <summary>Comma-separated <see cref="RepaymentChannel"/> names.</summary>
    public string RepaymentChannels { get; private set; } = string.Empty;
    public string Currency { get; private set; } = "NGN";
    public decimal MinAmount { get; private set; }
    public decimal MaxAmount { get; private set; }
    public int MinTenorMonths { get; private set; }
    public int MaxTenorMonths { get; private set; }
    public int GraceMonths { get; private set; }

    public string? InterestPolicy { get; private set; }
    public string? RepaymentPolicy { get; private set; }
    public string? GracePolicy { get; private set; }
    public string? FeePolicy { get; private set; }
    public string? CollateralPolicy { get; private set; }
    public string? DisbursementPolicy { get; private set; }
    /// <summary>The credit or product committee approval this version carries out (FR-001).</summary>
    public string ApprovalReference { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;

    public int CbsProductId { get; private set; }
    public string CbsTermsJson { get; private set; } = string.Empty;
    public string CbsTermsFingerprint { get; private set; } = string.Empty;
    public DateTime CbsTermsReadAt { get; private set; }

    public Guid MakerUserId { get; private set; }
    public string MakerName { get; private set; } = string.Empty;
    public DateTime? SubmittedAt { get; private set; }
    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? RejectionReason { get; private set; }
    public DateTime? SupersededAt { get; private set; }
    public int? SupersededByVersion { get; private set; }

    // Retirement: requested by one person, approved by another.
    public DateOnly? PendingRetireFrom { get; private set; }
    public string? PendingRetirementReason { get; private set; }
    public Guid? RetirementRequestedByUserId { get; private set; }
    public string? RetirementRequestedByName { get; private set; }
    public DateTime? RetirementRequestedAt { get; private set; }
    public DateOnly? RetiredFrom { get; private set; }
    public Guid? RetiredByUserId { get; private set; }
    public string? RetiredByName { get; private set; }
    public DateTime? RetiredAt { get; private set; }

    public int Revision { get; private set; }

    private LoanProductVersion() { }

    public IReadOnlyList<FacilityBorrowerType> BorrowerTypes => ParseList<FacilityBorrowerType>(EligibleBorrowerTypes);
    public IReadOnlyList<RepaymentChannel> Channels => ParseList<RepaymentChannel>(RepaymentChannels);
    public bool IsApproved => Status is ProductVersionStatus.Active or ProductVersionStatus.Superseded or ProductVersionStatus.Retired;
    public bool IsOpen => Status is ProductVersionStatus.Draft or ProductVersionStatus.PendingApproval;
    public bool HasPendingRetirement => PendingRetireFrom is not null;

    /// <summary>Whether this version governs <paramref name="date"/>. A retired version still covers the
    /// days before its retirement, for loans made then.</summary>
    public bool CoversDate(DateOnly date) =>
        IsApproved && EffectiveFrom <= date && (EffectiveTo is null || date <= EffectiveTo.Value);

    public static Result<LoanProductVersion> Draft(
        LoanProduct product, int versionNumber, int? basedOnVersionNumber, ProductVersionTerms terms,
        ProductTermsSnapshot coreBanking, DateTime readAt, string reason,
        Guid makerUserId, string makerName, IEnumerable<string> makerRoles, DateOnly today)
    {
        if (product is null)
            return Result.Failure<LoanProductVersion>("The product is required.");
        if (versionNumber < 1)
            return Result.Failure<LoanProductVersion>("The version number must be 1 or more.");
        if (makerUserId == Guid.Empty)
            return Result.Failure<LoanProductVersion>("Sign in again to propose a change.");
        if (!FinancialControlRoles.CanControl(makerRoles))
            return Result.Failure<LoanProductVersion>("Only a system administrator or a risk manager can propose a product version.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<LoanProductVersion>("Give the reason for the change; it is kept with the version.");

        var valid = ProductVersionRules.ValidateTerms(terms, coreBanking, today);
        if (valid.IsFailure)
            return Result.Failure<LoanProductVersion>(valid.Error);

        var json = coreBanking.ToJson();
        var v = new LoanProductVersion
        {
            LoanProductId = product.Id,
            ProductCode = product.Code,
            VersionNumber = versionNumber,
            BasedOnVersionNumber = basedOnVersionNumber,
            EffectiveFrom = terms.EffectiveFrom,
            EffectiveTo = terms.EffectiveTo,
            Status = ProductVersionStatus.Draft,
            OpenMarker = 1,
            Category = terms.Category,
            EligibleBorrowerTypes = JoinList(terms.EligibleBorrowerTypes),
            RepaymentChannels = JoinList(terms.RepaymentChannels),
            Currency = terms.Currency.Trim().ToUpperInvariant(),
            MinAmount = terms.MinAmount,
            MaxAmount = terms.MaxAmount,
            MinTenorMonths = terms.MinTenorMonths,
            MaxTenorMonths = terms.MaxTenorMonths,
            GraceMonths = terms.GraceMonths,
            InterestPolicy = Policy(terms.InterestPolicy),
            RepaymentPolicy = Policy(terms.RepaymentPolicy),
            GracePolicy = Policy(terms.GracePolicy),
            FeePolicy = Policy(terms.FeePolicy),
            CollateralPolicy = Policy(terms.CollateralPolicy),
            DisbursementPolicy = Policy(terms.DisbursementPolicy),
            ApprovalReference = terms.ApprovalReference.Trim(),
            Reason = reason.Trim(),
            CbsProductId = coreBanking.CbsProductId,
            CbsTermsJson = json,
            CbsTermsFingerprint = ProductTermsSnapshot.FingerprintOf(json),
            CbsTermsReadAt = DateTime.SpecifyKind(readAt, DateTimeKind.Utc),
            MakerUserId = makerUserId,
            MakerName = makerName,
            Revision = 1,
        };
        v.SetAuditInfo(makerName, isNew: true);
        return Result.Success(v);
    }

    public ProductVersionTerms Terms => new(
        Category, BorrowerTypes, Channels, Currency, MinAmount, MaxAmount, MinTenorMonths, MaxTenorMonths, GraceMonths,
        EffectiveFrom, EffectiveTo, ApprovalReference, InterestPolicy, RepaymentPolicy, GracePolicy, FeePolicy,
        CollateralPolicy, DisbursementPolicy);

    public ProductTermsSnapshot? CoreBankingTerms => ProductTermsSnapshot.FromJson(CbsTermsJson);

    public Result Submit(Guid userId)
    {
        if (Status != ProductVersionStatus.Draft)
            return Result.Failure("Only a draft can be sent for approval.");
        if (userId != MakerUserId)
            return Result.Failure("Only the person who wrote the draft can send it for approval.");
        Status = ProductVersionStatus.PendingApproval;
        SubmittedAt = DateTime.UtcNow;
        Revision++;
        return Result.Success();
    }

    /// <summary>
    /// The checker approves (CP-02 to CP-04, SEC-04, SEC-05, SEC-08). The caller supersedes the Active
    /// version in the same save, so the two land together or not at all.
    /// </summary>
    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, DateOnly today,
        int? expectedRevision = null)
    {
        if (Status == ProductVersionStatus.Draft)
            return Result.Failure("The draft has not been sent for approval yet.");
        if (Status != ProductVersionStatus.PendingApproval)
            return Result.Failure("Only a version waiting for approval can be approved.");
        if (expectedRevision is { } expected && expected != Revision)
            return Result.Failure("The version has changed since you opened it. Reload and check it again before approving.");
        if (checkerUserId == Guid.Empty)
            return Result.Failure("Sign in again to approve a change.");
        if (checkerUserId == MakerUserId)
            return Result.Failure("The person who proposed a product version cannot approve it. A second person must approve it.");
        if (!FinancialControlRoles.CanControl(checkerRoles))
            return Result.Failure("Only a system administrator or a risk manager can approve a product version.");
        if (EffectiveFrom < today)
            return Result.Failure(
                $"This version was to start on {EffectiveFrom:dd MMM yyyy}, which has passed. Approving it now would change the terms " +
                "of days already traded. Reject it and propose it again from today or later.");

        Status = ProductVersionStatus.Active;
        ActiveMarker = 1;
        OpenMarker = null;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = DateTime.UtcNow;
        Revision++;
        return Result.Success();
    }

    public Result Reject(Guid userId, string userName, IEnumerable<string> roles, string reason)
    {
        if (!IsOpen)
            return Result.Failure("Only a draft or a version waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the change.");
        // The maker may drop their own draft; anyone else needs a checker role.
        if (userId != MakerUserId && !FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can reject a product version.");

        Status = ProductVersionStatus.Rejected;
        OpenMarker = null;
        CheckerUserId = userId;
        CheckerName = userName;
        DecidedAt = DateTime.UtcNow;
        RejectionReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    /// <summary>Called on the Active version when a later one is approved: it stays in force until the
    /// day before the new one starts (the explicit policy for CP-05), and is never edited otherwise.</summary>
    public Result Supersede(int byVersion, DateOnly newEffectiveFrom)
    {
        if (Status != ProductVersionStatus.Active)
            return Result.Failure("Only the active version can be superseded.");
        if (byVersion <= VersionNumber)
            return Result.Failure("A version can only be superseded by a later one.");

        var lastDay = newEffectiveFrom.AddDays(-1);
        if (EffectiveTo is null || EffectiveTo.Value > lastDay)
            EffectiveTo = lastDay;
        Status = ProductVersionStatus.Superseded;
        ActiveMarker = null;
        SupersededAt = DateTime.UtcNow;
        SupersededByVersion = byVersion;
        Revision++;
        return Result.Success();
    }

    /// <summary>The maker asks for the product to take no new loans from <paramref name="retireFrom"/>.</summary>
    public Result RequestRetirement(DateOnly retireFrom, string reason, Guid userId, string userName, IEnumerable<string> roles, DateOnly today)
    {
        if (Status != ProductVersionStatus.Active)
            return Result.Failure("Only the active version of a product can be retired.");
        if (HasPendingRetirement)
            return Result.Failure("A retirement is already waiting for approval.");
        if (userId == Guid.Empty)
            return Result.Failure("Sign in again to request a retirement.");
        if (!FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can request a product retirement.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for retiring the product.");
        if (retireFrom < today)
            return Result.Failure("A product cannot be retired from a date that has passed.");
        if (retireFrom < EffectiveFrom)
            return Result.Failure("A product cannot be retired before its active version starts.");

        PendingRetireFrom = retireFrom;
        PendingRetirementReason = reason.Trim();
        RetirementRequestedByUserId = userId;
        RetirementRequestedByName = userName;
        RetirementRequestedAt = DateTime.UtcNow;
        Revision++;
        return Result.Success();
    }

    /// <summary>A different person approves the retirement (CP-16). Loans already booked are untouched:
    /// only offers and bookings dated on or after the retirement date are refused.</summary>
    public Result ApproveRetirement(Guid checkerUserId, string checkerName, IEnumerable<string> roles, DateOnly today, int? expectedRevision = null)
    {
        if (!HasPendingRetirement || Status != ProductVersionStatus.Active)
            return Result.Failure("There is no retirement waiting for approval.");
        if (expectedRevision is { } expected && expected != Revision)
            return Result.Failure("The version has changed since you opened it. Reload and check it again before approving.");
        if (checkerUserId == RetirementRequestedByUserId)
            return Result.Failure("The person who requested a retirement cannot approve it. A second person must approve it.");
        if (!FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can approve a product retirement.");
        if (PendingRetireFrom!.Value < today)
            return Result.Failure("The retirement date has passed. Reject this request and ask again from today or later.");

        RetiredFrom = PendingRetireFrom;
        var lastDay = RetiredFrom.Value.AddDays(-1);
        if (EffectiveTo is null || EffectiveTo.Value > lastDay)
            EffectiveTo = lastDay;
        Status = ProductVersionStatus.Retired;
        ActiveMarker = null;
        RetiredByUserId = checkerUserId;
        RetiredByName = checkerName;
        RetiredAt = DateTime.UtcNow;
        PendingRetireFrom = null;
        Revision++;
        return Result.Success();
    }

    public Result RejectRetirement(Guid userId, IEnumerable<string> roles, string reason)
    {
        if (!HasPendingRetirement)
            return Result.Failure("There is no retirement waiting for approval.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the retirement.");
        if (userId != RetirementRequestedByUserId && !FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can reject a product retirement.");

        PendingRetireFrom = null;
        PendingRetirementReason = null;
        RetirementRequestedByUserId = null;
        RetirementRequestedByName = null;
        RetirementRequestedAt = null;
        Revision++;
        return Result.Success();
    }

    private static string? Policy(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        return t.Length > MaxPolicyLength ? t[..MaxPolicyLength] : t;
    }

    private static string JoinList<T>(IEnumerable<T> values) where T : struct, Enum =>
        string.Join(",", values.Distinct().Select(v => v.ToString()));

    private static IReadOnlyList<T> ParseList<T>(string csv) where T : struct, Enum =>
        string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => Enum.TryParse<T>(s, out var v) ? (T?)v : null)
                .Where(v => v is not null).Select(v => v!.Value).ToList();
}
