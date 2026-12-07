using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.ProductCatalog;

/// <summary>
/// A programme's permission to lend on a product for a period (CRMS-LR-002 AP-03, FR-001 "supported
/// programmes"). One product can serve several programmes, and a programme several products, each by
/// its own mapping. A mapping is proposed by one person and approved by another; ending it is the same.
/// <para>
/// Programmes are codes, not a fixed list, so CPF, NAPEIFP or a later programme needs a mapping, not a
/// code change. RH-SHF uses the programme code the portal sends on the case; NAMP is "NAMP"; corporate
/// lending is "CORPORATE".
/// </para>
/// </summary>
public class ProgrammeProductMapping : AggregateRoot
{
    public const string CorporateProgramme = "CORPORATE";
    public const string NampProgramme = "NAMP";

    public string ProgrammeCode { get; private set; } = string.Empty;
    public Guid LoanProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    public DateOnly EffectiveFrom { get; private set; }
    public DateOnly? EffectiveTo { get; private set; }
    public ProgrammeProductMappingStatus Status { get; private set; }
    /// <summary>1 while a proposal or an end request is open, otherwise null: one open change per
    /// programme and product (unique index).</summary>
    public byte? OpenMarker { get; private set; }
    public string ApprovalReference { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;

    public Guid MakerUserId { get; private set; }
    public string MakerName { get; private set; } = string.Empty;
    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? RejectionReason { get; private set; }

    public DateOnly? PendingEndDate { get; private set; }
    public string? PendingEndReason { get; private set; }
    public Guid? EndRequestedByUserId { get; private set; }
    public string? EndRequestedByName { get; private set; }
    public Guid? EndedByUserId { get; private set; }
    public string? EndedByName { get; private set; }
    public DateTime? EndedAt { get; private set; }

    public int Revision { get; private set; }

    private ProgrammeProductMapping() { }

    public static string NormaliseProgramme(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

    public bool CoversDate(DateOnly date) =>
        Status is ProgrammeProductMappingStatus.Active or ProgrammeProductMappingStatus.Ended
        && EffectiveFrom <= date && (EffectiveTo is null || date <= EffectiveTo.Value);

    public bool Overlaps(DateOnly from, DateOnly? to) =>
        from <= (EffectiveTo ?? DateOnly.MaxValue) && (to ?? DateOnly.MaxValue) >= EffectiveFrom;

    public static Result<ProgrammeProductMapping> Propose(
        string programmeCode, LoanProduct product, DateOnly from, DateOnly? to, string approvalReference, string reason,
        Guid makerUserId, string makerName, IEnumerable<string> makerRoles, DateOnly today)
    {
        var code = NormaliseProgramme(programmeCode);
        if (code.Length == 0 || code.Length > 50)
            return Result.Failure<ProgrammeProductMapping>("Give the programme code (up to 50 characters).");
        if (product is null)
            return Result.Failure<ProgrammeProductMapping>("The product is required.");
        if (makerUserId == Guid.Empty)
            return Result.Failure<ProgrammeProductMapping>("Sign in again to propose a mapping.");
        if (!FinancialControlRoles.CanControl(makerRoles))
            return Result.Failure<ProgrammeProductMapping>("Only a system administrator or a risk manager can propose a programme mapping.");
        if (string.IsNullOrWhiteSpace(approvalReference))
            return Result.Failure<ProgrammeProductMapping>("Give the approval reference for the mapping.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ProgrammeProductMapping>("Give the reason for the mapping.");
        if (from < today)
            return Result.Failure<ProgrammeProductMapping>("A mapping cannot start on a date that has passed.");
        if (to is { } end && end < from)
            return Result.Failure<ProgrammeProductMapping>("The end date cannot be before the start date.");

        var m = new ProgrammeProductMapping
        {
            ProgrammeCode = code,
            LoanProductId = product.Id,
            ProductCode = product.Code,
            EffectiveFrom = from,
            EffectiveTo = to,
            Status = ProgrammeProductMappingStatus.PendingApproval,
            OpenMarker = 1,
            ApprovalReference = approvalReference.Trim(),
            Reason = reason.Trim(),
            MakerUserId = makerUserId,
            MakerName = makerName,
            Revision = 1,
        };
        m.SetAuditInfo(makerName, isNew: true);
        return Result.Success(m);
    }

    /// <summary>Approves whichever change is open: the proposal, or a request to end the mapping.</summary>
    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> roles, DateOnly today, int? expectedRevision = null)
    {
        if (expectedRevision is { } expected && expected != Revision)
            return Result.Failure("The mapping has changed since you opened it. Reload and check it again before approving.");
        if (!FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can approve a programme mapping.");

        if (Status == ProgrammeProductMappingStatus.PendingApproval)
        {
            if (checkerUserId == MakerUserId)
                return Result.Failure("The person who proposed a mapping cannot approve it. A second person must approve it.");
            if (EffectiveFrom < today)
                return Result.Failure("The mapping's start date has passed. Reject it and propose it again from today or later.");
            Status = ProgrammeProductMappingStatus.Active;
            CheckerUserId = checkerUserId;
            CheckerName = checkerName;
            DecidedAt = DateTime.UtcNow;
            OpenMarker = null;
            Revision++;
            return Result.Success();
        }

        if (Status == ProgrammeProductMappingStatus.Active && PendingEndDate is { } endDate)
        {
            if (checkerUserId == EndRequestedByUserId)
                return Result.Failure("The person who asked to end a mapping cannot approve it. A second person must approve it.");
            if (endDate < today.AddDays(-1))
                return Result.Failure("The requested end date has passed. Reject this request and ask again.");
            EffectiveTo = EffectiveTo is { } current && current < endDate ? current : endDate;
            Status = ProgrammeProductMappingStatus.Ended;
            EndedByUserId = checkerUserId;
            EndedByName = checkerName;
            EndedAt = DateTime.UtcNow;
            PendingEndDate = null;
            OpenMarker = null;
            Revision++;
            return Result.Success();
        }

        return Result.Failure("There is nothing on this mapping waiting for approval.");
    }

    public Result Reject(Guid userId, string userName, IEnumerable<string> roles, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the change.");
        if (Status == ProgrammeProductMappingStatus.PendingApproval)
        {
            if (userId != MakerUserId && !FinancialControlRoles.CanControl(roles))
                return Result.Failure("Only a system administrator or a risk manager can reject a programme mapping.");
            Status = ProgrammeProductMappingStatus.Rejected;
            CheckerUserId = userId;
            CheckerName = userName;
            DecidedAt = DateTime.UtcNow;
            RejectionReason = reason.Trim();
            OpenMarker = null;
            Revision++;
            return Result.Success();
        }
        if (PendingEndDate is not null)
        {
            if (userId != EndRequestedByUserId && !FinancialControlRoles.CanControl(roles))
                return Result.Failure("Only a system administrator or a risk manager can reject the end of a mapping.");
            PendingEndDate = null;
            PendingEndReason = null;
            EndRequestedByUserId = null;
            EndRequestedByName = null;
            OpenMarker = null;
            Revision++;
            return Result.Success();
        }
        return Result.Failure("There is nothing on this mapping waiting for approval.");
    }

    /// <summary>Asks for the mapping to allow nothing after <paramref name="lastDay"/>.</summary>
    public Result RequestEnd(DateOnly lastDay, string reason, Guid userId, string userName, IEnumerable<string> roles, DateOnly today)
    {
        if (Status != ProgrammeProductMappingStatus.Active)
            return Result.Failure("Only an active mapping can be ended.");
        if (PendingEndDate is not null)
            return Result.Failure("A request to end this mapping is already waiting for approval.");
        if (!FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can ask to end a programme mapping.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for ending the mapping.");
        if (lastDay < today.AddDays(-1))
            return Result.Failure("A mapping cannot be ended before yesterday: loans may already have been made on it.");
        if (lastDay < EffectiveFrom.AddDays(-1))
            return Result.Failure("The end date is before the mapping starts.");

        PendingEndDate = lastDay;
        PendingEndReason = reason.Trim();
        EndRequestedByUserId = userId;
        EndRequestedByName = userName;
        OpenMarker = 1;
        Revision++;
        return Result.Success();
    }
}

/// <summary>
/// One line of the product configuration history (CRMS-LR-002 CP-23): who did what to which version or
/// mapping, and when. Only ever added; the table has no update path.
/// </summary>
public class ProductConfigurationChange : Entity
{
    public Guid? LoanProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    public string SubjectType { get; private set; } = string.Empty;
    public Guid SubjectId { get; private set; }
    public int? VersionNumber { get; private set; }
    public string? ProgrammeCode { get; private set; }
    public ProductConfigurationChangeAction Action { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    public DateTime OccurredAt { get; private set; }
    public string? Detail { get; private set; }

    public const int MaxDetailLength = 4000;

    private ProductConfigurationChange() { }

    public static ProductConfigurationChange Of(LoanProductVersion v, ProductConfigurationChangeAction action,
        Guid? actorUserId, string actorName, string? detail = null) =>
        Create(v.LoanProductId, v.ProductCode, "Version", v.Id, v.VersionNumber, null, action, actorUserId, actorName, detail);

    public static ProductConfigurationChange Of(ProgrammeProductMapping m, ProductConfigurationChangeAction action,
        Guid? actorUserId, string actorName, string? detail = null) =>
        Create(m.LoanProductId, m.ProductCode, "Mapping", m.Id, null, m.ProgrammeCode, action, actorUserId, actorName, detail);

    public static ProductConfigurationChange Create(Guid? productId, string productCode, string subjectType, Guid subjectId,
        int? versionNumber, string? programmeCode, ProductConfigurationChangeAction action, Guid? actorUserId, string actorName,
        string? detail)
    {
        var text = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim();
        if (text is { Length: > MaxDetailLength }) text = text[..MaxDetailLength];
        var c = new ProductConfigurationChange
        {
            LoanProductId = productId,
            ProductCode = productCode,
            SubjectType = subjectType,
            SubjectId = subjectId,
            VersionNumber = versionNumber,
            ProgrammeCode = programmeCode,
            Action = action,
            ActorUserId = actorUserId,
            ActorName = string.IsNullOrWhiteSpace(actorName) ? "System" : actorName,
            OccurredAt = DateTime.UtcNow,
            Detail = text,
        };
        c.SetAuditInfo(c.ActorName, isNew: true);
        return c;
    }
}

/// <summary>
/// Core banking's product no longer carries the terms of the version in force (CRMS-LR-002: a difference
/// is an exception, never silently accepted). Opened by the check on the admin page and by any offer or
/// booking refused for it; cleared, never deleted, when core banking matches again or a version carrying
/// core banking's terms is approved. One row per version and per set of core banking terms seen.
/// </summary>
public class ProductTermsException : AggregateRoot
{
    public Guid LoanProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    public Guid LoanProductVersionId { get; private set; }
    public int VersionNumber { get; private set; }
    public int CbsProductId { get; private set; }
    public string ExpectedFingerprint { get; private set; } = string.Empty;
    public string ActualFingerprint { get; private set; } = string.Empty;
    public string ActualTermsJson { get; private set; } = string.Empty;
    public string Differences { get; private set; } = string.Empty;
    public string DetectedDuring { get; private set; } = string.Empty;
    public ProductTermsExceptionStatus Status { get; private set; }
    /// <summary>1 while Open, null once cleared: one open exception per version and set of core banking terms.</summary>
    public byte? OpenMarker { get; private set; }
    public DateTime FirstSeenAt { get; private set; }
    public DateTime LastSeenAt { get; private set; }
    public int Occurrences { get; private set; }
    public DateTime? ClearedAt { get; private set; }
    public int Revision { get; private set; }

    private ProductTermsException() { }

    public static ProductTermsException Open(LoanProductVersion version, ProductTermsSnapshot actual, IReadOnlyList<string> differences,
        string detectedDuring)
    {
        var json = actual.ToJson();
        var e = new ProductTermsException
        {
            LoanProductId = version.LoanProductId,
            ProductCode = version.ProductCode,
            LoanProductVersionId = version.Id,
            VersionNumber = version.VersionNumber,
            CbsProductId = actual.CbsProductId,
            ExpectedFingerprint = version.CbsTermsFingerprint,
            ActualFingerprint = ProductTermsSnapshot.FingerprintOf(json),
            ActualTermsJson = json,
            Differences = Trim(string.Join("\n", differences), 4000),
            DetectedDuring = Trim(detectedDuring, 100),
            Status = ProductTermsExceptionStatus.Open,
            OpenMarker = 1,
            FirstSeenAt = DateTime.UtcNow,
            LastSeenAt = DateTime.UtcNow,
            Occurrences = 1,
            Revision = 1,
        };
        e.SetAuditInfo("System", isNew: true);
        return e;
    }

    public void SeenAgain()
    {
        LastSeenAt = DateTime.UtcNow;
        Occurrences++;
        Revision++;
    }

    public void Clear()
    {
        if (Status != ProductTermsExceptionStatus.Open) return;
        Status = ProductTermsExceptionStatus.Cleared;
        OpenMarker = null;
        ClearedAt = DateTime.UtcNow;
        Revision++;
    }

    private static string Trim(string s, int max) => s.Length > max ? s[..max] : s;
}
