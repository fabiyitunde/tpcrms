using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Cash;

/// <summary>
/// An account BOA collects loan repayments into (channel A), or a virtual account under one that names a single
/// facility (channel B) (CRMS-LR-010 §3, §5, CS-VERIFY). A statement is only imported for an Active collection
/// account, and a virtual account only matches while Active. Proposed by one person and approved by a different
/// one; nothing about it is edited afterwards: a change is a retirement and a new proposal.
/// </summary>
public class CashCollectionAccount : AggregateRoot
{
    public const int MaxAccountLength = 34;

    public CashCollectionAccountKind Kind { get; private set; }
    public string BankCode { get; private set; } = string.Empty;
    public string AccountNumber { get; private set; } = string.Empty;
    public string AccountName { get; private set; } = string.Empty;
    public string Currency { get; private set; } = "NGN";
    /// <summary>The programme the account collects for (canonical code); null for any.</summary>
    public string? Programme { get; private set; }
    /// <summary>A virtual account's parent collection account number.</summary>
    public string? ParentAccountNumber { get; private set; }
    /// <summary>A virtual account's facility.</summary>
    public Guid? FacilityId { get; private set; }
    public string? FacilityReference { get; private set; }
    public CashCollectionAccountStatus Status { get; private set; }
    /// <summary>"bank|account" while PendingApproval or Active, null otherwise: the unique index keeps one live row per account.</summary>
    public string? LiveKey { get; private set; }
    public string Description { get; private set; } = string.Empty;

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public string? DecidedByName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }
    public int RowVersion { get; private set; }

    private CashCollectionAccount() { }

    public static string KeyOf(string bankCode, string accountNumber) => $"{Norm(bankCode)}|{Norm(accountNumber)}";

    public static Result<CashCollectionAccount> Propose(CashCollectionAccountKind kind, string bankCode, string accountNumber, string accountName,
        string currency, string? programme, string? parentAccountNumber, Guid? facilityId, string? facilityReference, string description,
        Guid userId, string userName, DateTime at)
    {
        if (userId == Guid.Empty) return Result.Failure<CashCollectionAccount>("Sign in again to propose an account.");
        if (string.IsNullOrWhiteSpace(bankCode) || string.IsNullOrWhiteSpace(accountNumber))
            return Result.Failure<CashCollectionAccount>("Give the bank code and the account number.");
        if (Norm(accountNumber).Length > MaxAccountLength)
            return Result.Failure<CashCollectionAccount>("The account number is too long.");
        if (string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3)
            return Result.Failure<CashCollectionAccount>("Give the account's three-letter currency.");
        if (kind == CashCollectionAccountKind.VirtualAccount && (facilityId is null || facilityId == Guid.Empty || string.IsNullOrWhiteSpace(parentAccountNumber)))
            return Result.Failure<CashCollectionAccount>("A virtual account names the facility it is for and the collection account it sits under.");
        if (kind == CashCollectionAccountKind.CollectionAccount && facilityId is not null)
            return Result.Failure<CashCollectionAccount>("A collection account is for many loans; only a virtual account names one facility.");
        if (string.IsNullOrWhiteSpace(description))
            return Result.Failure<CashCollectionAccount>("Say what the account is for; the note is kept with it.");

        var a = new CashCollectionAccount
        {
            Kind = kind,
            BankCode = Norm(bankCode),
            AccountNumber = Norm(accountNumber),
            AccountName = Cut(accountName?.Trim() ?? "", 200),
            Currency = currency.Trim().ToUpperInvariant(),
            Programme = string.IsNullOrWhiteSpace(programme) ? null : programme.Trim().ToUpperInvariant(),
            ParentAccountNumber = string.IsNullOrWhiteSpace(parentAccountNumber) ? null : Norm(parentAccountNumber),
            FacilityId = facilityId,
            FacilityReference = facilityReference?.Trim(),
            Status = CashCollectionAccountStatus.PendingApproval,
            Description = Cut(description.Trim(), 500),
            RequestedByUserId = userId,
            RequestedByName = Cut(userName, 200),
            RequestedAt = at,
            RowVersion = 1,
        };
        a.LiveKey = KeyOf(a.BankCode, a.AccountNumber);
        return Result.Success(a);
    }

    /// <summary>The second person. Never the one who proposed it.</summary>
    public Result Decide(bool approve, Guid userId, string userName, string? note, DateTime at)
    {
        if (Status != CashCollectionAccountStatus.PendingApproval)
            return Result.Failure("This account is not waiting for a decision.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again to decide.");
        if (userId == RequestedByUserId)
            return Result.Failure("You proposed this account, so a different person must approve or reject it.");
        if (!approve && string.IsNullOrWhiteSpace(note))
            return Result.Failure("Give the reason for rejecting it.");
        Status = approve ? CashCollectionAccountStatus.Active : CashCollectionAccountStatus.Rejected;
        if (!approve) LiveKey = null;
        DecidedByUserId = userId;
        DecidedByName = Cut(userName, 200);
        DecidedAt = at;
        DecisionNote = string.IsNullOrWhiteSpace(note) ? null : Cut(note.Trim(), 500);
        RowVersion++;
        return Result.Success();
    }

    public Result Retire(Guid userId, string userName, string reason, DateTime at)
    {
        if (Status != CashCollectionAccountStatus.Active) return Result.Failure("Only an active account can be retired.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason; it is kept with the account.");
        Status = CashCollectionAccountStatus.Retired;
        LiveKey = null;
        DecisionNote = Cut($"Retired by {userName}: {reason.Trim()}", 500);
        DecidedAt = at;
        RowVersion++;
        return Result.Success();
    }

    public bool IsActive => Status == CashCollectionAccountStatus.Active;

    public static string Norm(string value) => new string((value ?? "").Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}
