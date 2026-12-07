using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Cash;

/// <summary>
/// The cash repayment audit trail (CRMS-LR-010 §14 CashRepaymentAudit): one row per thing a person or the CRMS did to
/// a collection account, a statement import, a receipt, a suspense item or a payment notice. Append-only, added
/// through its own set; never edited or deleted.
/// </summary>
public class CashAuditEntry : AggregateRoot
{
    public string EntityType { get; private set; } = string.Empty;
    public Guid EntityId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string? OldValue { get; private set; }
    public string? NewValue { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public DateTime At { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;

    private CashAuditEntry() { }

    public static CashAuditEntry Of(string entityType, Guid entityId, string action, string? oldValue, string? newValue, Guid? actorUserId,
        string actor, DateTime at, string? correlationId) => new()
    {
        EntityType = Cut(entityType, 40),
        EntityId = entityId,
        Action = Cut(action, 60),
        OldValue = oldValue is null ? null : Cut(oldValue, 1000),
        NewValue = newValue is null ? null : Cut(newValue, 1000),
        ActorUserId = actorUserId,
        Actor = Cut(actor, 200),
        At = at,
        CorrelationId = Cut(correlationId ?? "", 64),
    };

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>
/// One run of the collection-account reconciliation (§11 BankReconciliationRun): every receipt of one account over a
/// period compared three ways (bank credit, core banking posting, CRMS record). The per-receipt result stays on the
/// receipt; differences are exceptions in the one servicing exception register.
/// </summary>
public class CashReconciliationRun : AggregateRoot
{
    public Guid? CollectionAccountId { get; private set; }
    public string? AccountNumber { get; private set; }
    public DateOnly? PeriodFrom { get; private set; }
    public DateOnly? PeriodTo { get; private set; }
    public CashReconciliationRunStatus Status { get; private set; }
    public int ReceiptsChecked { get; private set; }
    public int Reconciled { get; private set; }
    public int Pending { get; private set; }
    public int Exceptions { get; private set; }
    public decimal TotalBankCredits { get; private set; }
    public decimal TotalLoanPostings { get; private set; }
    public decimal TotalUnapplied { get; private set; }
    /// <summary>Bank credits less what reached loans less what is held unapplied: zero when every naira is accounted for.</summary>
    public decimal Difference { get; private set; }
    public DateTime StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public string StartedBy { get; private set; } = string.Empty;
    public string? Error { get; private set; }

    private CashReconciliationRun() { }

    public static CashReconciliationRun Start(Guid? accountId, string? accountNumber, DateOnly? from, DateOnly? to, string startedBy, DateTime at) => new()
    {
        CollectionAccountId = accountId,
        AccountNumber = accountNumber,
        PeriodFrom = from,
        PeriodTo = to,
        Status = CashReconciliationRunStatus.Running,
        StartedAt = at,
        StartedBy = startedBy.Length > 200 ? startedBy[..200] : startedBy,
    };

    public void Complete(int checkedCount, int reconciled, int pending, int exceptions, decimal credits, decimal postings, decimal unapplied, DateTime at)
    {
        ReceiptsChecked = checkedCount;
        Reconciled = reconciled;
        Pending = pending;
        Exceptions = exceptions;
        TotalBankCredits = credits;
        TotalLoanPostings = postings;
        TotalUnapplied = unapplied;
        Difference = credits - postings - unapplied;
        Status = CashReconciliationRunStatus.Completed;
        CompletedAt = at;
    }

    public void Fail(string error, DateTime at)
    {
        Error = error.Length > 2000 ? error[..2000] : error;
        Status = CashReconciliationRunStatus.Failed;
        CompletedAt = at;
    }
}
