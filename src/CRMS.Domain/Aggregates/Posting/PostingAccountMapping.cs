using CRMS.Domain.Common;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Aggregates.Posting;

/// <summary>
/// The approved accounting configuration of one transaction type (CRMS-LR-013 §8, FT-CFG): which core banking
/// payment type (or charge) the CRMS posts it with, and which GL accounts core banking's accounting rules are
/// expected to hit, for the GL check. Never a chart-of-accounts number in code: each value is set here by Finance.
/// <para>
/// Versioned and two-person: one person proposes a version, a different person approves it, and the approval
/// supersedes the version in force for the same type and programme. No role, SystemAdmin included, approves its
/// own proposal. An instruction records the version it was approved under.
/// </para>
/// </summary>
public class PostingAccountMapping : AggregateRoot
{
    /// <summary>The programme key of a mapping that applies to every programme.</summary>
    public const string AllProgrammes = "*";

    public static readonly string[] Makers = [Roles.FinancialControlMaker, Roles.GMFinance];
    public static readonly string[] Checkers = [Roles.FinancialControlChecker, Roles.GMFinance];

    public FinancialTransactionType TransactionType { get; private set; }
    /// <summary>A programme's own mapping, or <see cref="AllProgrammes"/>.</summary>
    public string Programme { get; private set; } = AllProgrammes;
    public int Version { get; private set; }
    public string Currency { get; private set; } = "NGN";
    /// <summary>Core banking's payment type id (cash, GMP offset, transfer ...), sent with the posting.</summary>
    public long? CbsPaymentTypeId { get; private set; }
    /// <summary>Core banking's charge id, for FT-006.</summary>
    public long? CbsChargeId { get; private set; }
    /// <summary>The GL account core banking's rule should debit, by core banking's GL account id; null when not checked.</summary>
    public long? DebitGlAccountId { get; private set; }
    /// <summary>The GL accounts core banking's rule may credit, comma-separated ids; empty when not checked.</summary>
    public string CreditGlAccountIds { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;

    public PostingAccountMappingStatus Status { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public string? DecidedByName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }
    public int? SupersededByVersion { get; private set; }
    public int RowVersion { get; private set; }

    private PostingAccountMapping() { }

    public IReadOnlyList<long> CreditAccounts =>
        CreditGlAccountIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => long.TryParse(s, out var v) ? v : 0).Where(v => v > 0).ToList();

    public static string ProgrammeKey(string? programme) =>
        string.IsNullOrWhiteSpace(programme) ? AllProgrammes : programme.Trim().ToUpperInvariant();

    public static Result<PostingAccountMapping> Propose(FinancialTransactionType type, string? programme, int version, string currency,
        long? paymentTypeId, long? chargeId, long? debitGlAccountId, IEnumerable<long>? creditGlAccountIds, string description,
        Guid makerUserId, string makerName, IEnumerable<string> makerRoles, DateTime nowUtc)
    {
        var rule = FinancialTransactionTypes.Of(type);
        if (rule.IsConsumed)
            return Result.Failure<PostingAccountMapping>($"{rule.Code} is posted by core banking itself; the CRMS sends nothing for it to map.");
        if (makerUserId == Guid.Empty)
            return Result.Failure<PostingAccountMapping>("Sign in again to propose a mapping.");
        if (!makerRoles.Any(r => Makers.Contains(r, StringComparer.Ordinal)))
            return Result.Failure<PostingAccountMapping>("Only a Financial Control maker or GM Finance can propose an account mapping.");
        if (version < 1)
            return Result.Failure<PostingAccountMapping>("The version number must be 1 or more.");
        if (string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3)
            return Result.Failure<PostingAccountMapping>("A mapping names its three-letter currency.");
        if (rule.NeedsPaymentType && paymentTypeId is not > 0)
            return Result.Failure<PostingAccountMapping>($"{rule.Code} is posted with a core banking payment type; give its id.");
        if (rule.Operation == CoreBankingPostingOperation.AddCharge && chargeId is not > 0)
            return Result.Failure<PostingAccountMapping>("A charge is posted as one of core banking's charges; give its charge id.");
        if (string.IsNullOrWhiteSpace(description))
            return Result.Failure<PostingAccountMapping>("Describe the accounting treatment (what is debited and credited).");

        var credits = (creditGlAccountIds ?? []).Where(c => c > 0).Distinct().ToList();
        var m = new PostingAccountMapping
        {
            TransactionType = type,
            Programme = ProgrammeKey(programme),
            Version = version,
            Currency = currency.Trim().ToUpperInvariant(),
            CbsPaymentTypeId = paymentTypeId,
            CbsChargeId = chargeId,
            DebitGlAccountId = debitGlAccountId is > 0 ? debitGlAccountId : null,
            CreditGlAccountIds = string.Join(",", credits),
            Description = description.Trim(),
            Status = PostingAccountMappingStatus.PendingApproval,
            RequestedByUserId = makerUserId,
            RequestedByName = makerName,
            RequestedAt = nowUtc,
            RowVersion = 1,
        };
        m.SetAuditInfo(makerName, isNew: true);
        return Result.Success(m);
    }

    /// <summary>The second person's approval. The caller supersedes the version in force in the same save.</summary>
    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, DateTime nowUtc, int? expectedRowVersion = null)
    {
        if (Status != PostingAccountMappingStatus.PendingApproval)
            return Result.Failure("Only a mapping waiting for approval can be approved.");
        if (expectedRowVersion is { } expected && expected != RowVersion)
            return Result.Failure("The mapping changed since you opened it. Reload it before deciding.");
        if (checkerUserId == Guid.Empty)
            return Result.Failure("Sign in again to approve a mapping.");
        if (checkerUserId == RequestedByUserId)
            return Result.Failure("The person who proposed a mapping cannot approve it. A second person must.");
        if (!checkerRoles.Any(r => Checkers.Contains(r, StringComparer.Ordinal)))
            return Result.Failure("Only a Financial Control checker or GM Finance can approve an account mapping.");
        Status = PostingAccountMappingStatus.Active;
        DecidedByUserId = checkerUserId;
        DecidedByName = checkerName;
        DecidedAt = nowUtc;
        RowVersion++;
        return Result.Success();
    }

    public Result Reject(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, string note, DateTime nowUtc)
    {
        if (Status != PostingAccountMappingStatus.PendingApproval)
            return Result.Failure("Only a mapping waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(note))
            return Result.Failure("Give the reason for rejecting the mapping.");
        if (checkerUserId != RequestedByUserId && !checkerRoles.Any(r => Checkers.Contains(r, StringComparer.Ordinal)))
            return Result.Failure("Only a Financial Control checker or GM Finance can reject an account mapping.");
        Status = PostingAccountMappingStatus.Rejected;
        DecidedByUserId = checkerUserId;
        DecidedByName = checkerName;
        DecidedAt = nowUtc;
        DecisionNote = note.Trim();
        RowVersion++;
        return Result.Success();
    }

    public Result Supersede(int byVersion)
    {
        if (Status != PostingAccountMappingStatus.Active)
            return Result.Failure("Only the mapping in force can be superseded.");
        if (byVersion <= Version)
            return Result.Failure("A mapping is superseded only by a later version.");
        Status = PostingAccountMappingStatus.Superseded;
        SupersededByVersion = byVersion;
        RowVersion++;
        return Result.Success();
    }
}

/// <summary>
/// The posting lock of one loan: never two instructions in flight against the same facility, across both hosts
/// (CRMS-LR-013 §11, cross-instance protection). Taken by setting <see cref="HolderInstructionId"/> under the
/// concurrency token: of two workers taking it from the same state, only the first save lands.
/// </summary>
public class PostingFacilityLock
{
    public Guid FacilityId { get; private set; }
    public Guid? HolderInstructionId { get; private set; }
    public DateTime? AcquiredAt { get; private set; }
    public int Version { get; private set; }

    private PostingFacilityLock() { }

    public PostingFacilityLock(Guid facilityId)
    {
        FacilityId = facilityId;
        Version = 1;
    }

    public bool IsHeldByOther(Guid instructionId) => HolderInstructionId is { } holder && holder != instructionId;

    public bool TryTake(Guid instructionId, DateTime at)
    {
        if (IsHeldByOther(instructionId))
            return false;
        HolderInstructionId = instructionId;
        AcquiredAt = at;
        Version++;
        return true;
    }

    public void Release(Guid instructionId)
    {
        if (HolderInstructionId != instructionId)
            return;
        HolderInstructionId = null;
        AcquiredAt = null;
        Version++;
    }
}
