using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Constants;

namespace CRMS.Application.Cash;

/// <summary>Settings of the cash repayment work (section <c>CashRepayments</c>). None of them turns anything on.</summary>
public sealed class CashRepaymentSettings
{
    public const string SectionName = "CashRepayments";

    /// <summary>Bank days a bank-confirmed receipt may wait for its loan posting before it is an exception.</summary>
    public int BankCreditPostingGraceDays { get; set; } = 3;
    /// <summary>Hours core banking may hold a posting before the CRMS record of the loan must show it.</summary>
    public int RecordGraceHours { get; set; } = 24;
    /// <summary>The largest statement file accepted.</summary>
    public long MaxStatementBytes { get; set; } = 10 * 1024 * 1024;
    /// <summary>How often the worker raises approved receipts as postings.</summary>
    public int WorkerIntervalSeconds { get; set; } = 60;
    /// <summary>How often the worker reconciles the collection accounts.</summary>
    public int ReconciliationIntervalMinutes { get; set; } = 60;
}

/// <summary>
/// Who may do what with cash repayments (CRMS-LR-010 §17, CS-SEC). Read from the database at the moment of the action.
/// A system administrator role gives nothing here: there is no Super Administrator bypass of any of it, and the two
/// people every money step needs are counted by user id.
/// </summary>
public static class CashPermissions
{
    public static readonly string[] View =
    [
        Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.InternalControlMaker, Roles.InternalControlChecker,
        Roles.GMFinance, Roles.RiskManager, Roles.Auditor, Roles.DisbursementOfficer,
    ];
    /// <summary>Import a bank statement.</summary>
    public static readonly string[] Import = [Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.GMFinance, Roles.DisbursementOfficer];
    /// <summary>Raise a request: put a matched receipt forward, ask for a manual match, a suspense allocation, a release or a reversal.
    /// The approval engine then needs two (or four) other people.</summary>
    public static readonly string[] Request = [Roles.FinancialControlMaker, Roles.GMFinance, Roles.DisbursementOfficer];
    /// <summary>Confirm a release of suspense money to BOA operations (the second person).</summary>
    public static readonly string[] ConfirmRelease = [Roles.FinancialControlChecker, Roles.GMFinance];
    public static readonly string[] Reconcile =
    [
        Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.InternalControlMaker, Roles.InternalControlChecker, Roles.GMFinance,
    ];
    public static readonly string[] ProposeAccount = [Roles.FinancialControlMaker, Roles.GMFinance];
    public static readonly string[] ApproveAccount = [Roles.FinancialControlChecker, Roles.GMFinance];
    public static readonly string[] ViewAudit = [.. View];

    public static bool Has(IEnumerable<string> roles, string[] allowed) => roles.Any(r => allowed.Contains(r, StringComparer.Ordinal));
}

// ── DTOs ─────────────────────────────────────────────────────────────────────────────────────────

public sealed record CashCollectionAccountDto(Guid Id, string Kind, string BankCode, string AccountNumber, string AccountName, string Currency,
    string? Programme, string? ParentAccountNumber, Guid? FacilityId, string? FacilityReference, string Status, string Description,
    string RequestedByName, DateTime RequestedAt, string? DecidedByName, DateTime? DecidedAt, string? DecisionNote, int RowVersion)
{
    public static CashCollectionAccountDto From(CashCollectionAccount a) => new(a.Id, a.Kind.ToString(), a.BankCode, a.AccountNumber, a.AccountName,
        a.Currency, a.Programme, a.ParentAccountNumber, a.FacilityId, a.FacilityReference, a.Status.ToString(), a.Description, a.RequestedByName,
        a.RequestedAt, a.DecidedByName, a.DecidedAt, a.DecisionNote, a.RowVersion);
}

public sealed record CashStatementImportDto(Guid Id, string Reference, Guid CollectionAccountId, string BankCode, string AccountNumber, string Format,
    string FileName, string FileSha256, long FileSizeBytes, string Currency, string? StatementNumber, DateOnly? PeriodFrom, DateOnly? PeriodTo,
    decimal? OpeningBalance, decimal? ClosingBalance, int LinesRead, int LinesAdded, int LinesAlreadyHeld, decimal CreditsTotal, decimal DebitsTotal,
    string ImportedByName, DateTime ImportedAt, bool AlreadyImported = false)
{
    public static CashStatementImportDto From(CashStatementImport i, bool already = false) => new(i.Id, i.Reference, i.CollectionAccountId, i.BankCode,
        i.AccountNumber, i.Format.ToString(), i.FileName, i.FileSha256, i.FileSizeBytes, i.Currency, i.StatementNumber, i.PeriodFrom, i.PeriodTo,
        i.OpeningBalance, i.ClosingBalance, i.LinesRead, i.LinesAdded, i.LinesAlreadyHeld, i.CreditsTotal, i.DebitsTotal, i.ImportedByName, i.ImportedAt,
        already);
}

/// <summary>A receipt as staff see it. The payer's account is masked to its last four digits.</summary>
public sealed record CashLineDto(Guid Id, Guid ImportId, string BankCode, string AccountNumber, int Sequence, string LineReference, DateOnly ValueDate,
    DateOnly? PostingDate, decimal Amount, string Direction, string Currency, string? PayerAccountMasked, string? PayerName, string? VirtualAccountNumber,
    string? PaymentReference, string? Narration, string Channel, string Status, string Stage, Guid? FacilityId, string? FacilityReference,
    string? MatchMethod, string? MatchDetail, decimal? AppliedAmount, decimal? UnappliedAmount, Guid? ApprovalRequestId, string? ApprovalReference,
    Guid? PostingInstructionId, string? PostingReference, string? PostingStatus, Guid? SuspenseItemId, Guid? ExcessSuspenseItemId,
    Guid? RelatedLineId, Guid? PaymentNoticeId, Guid? ReversalApprovalRequestId, Guid? ReversalInstructionId, string ReconciliationState,
    string? ReconciliationDetail, DateTime ReceivedAt, int Revision)
{
    public static CashLineDto From(CashStatementLine l, PostingStatus? posting) => new(l.Id, l.ImportId, l.BankCode, l.AccountNumber, l.Sequence,
        l.LineReference, l.ValueDate, l.PostingDate, l.Amount, l.Direction.ToString(), l.Currency, l.PayerAccountMasked, l.PayerName,
        l.VirtualAccountNumber, l.PaymentReference, l.Narration, l.Channel.ToString(), l.Status.ToString(), CashPaymentStages.Of(l, posting).ToString(),
        l.FacilityId, l.FacilityReference, l.MatchMethod?.ToString(), l.MatchDetail, l.AppliedAmount, l.UnappliedAmount, l.ApprovalRequestId,
        l.ApprovalReference, l.PostingInstructionId, l.PostingReference, posting?.ToString(), l.SuspenseItemId, l.ExcessSuspenseItemId, l.RelatedLineId,
        l.PaymentNoticeId, l.ReversalApprovalRequestId, l.ReversalInstructionId, l.ReconciliationState.ToString(), l.ReconciliationDetail, l.ReceivedAt,
        l.Revision);
}

public sealed record CashSuspenseActionDto(int Sequence, string Action, decimal? Amount, Guid? FacilityId, string? Reference, string Actor, string? Note, DateTime At);

public sealed record CashSuspenseItemDto(Guid Id, string Reference, Guid LineId, string BankCode, string CollectionAccountNumber, string BankReference,
    DateOnly ValueDate, decimal Amount, string Currency, string Reason, string ReasonDetail, string Owner, Guid? FacilityId, string? FacilityReference,
    string Status, decimal AllocatedAmount, decimal ReleasedAmount, decimal PendingAmount, decimal Remaining, bool NeedsIdentification,
    string? PendingApprovalReference, string? PendingFacilityReference, string? ReleaseRequestedBy, string? ReleaseNote, string? ResolutionReference,
    string? ResolutionDecision, DateTime ReceivedAt, DateTime? ResolvedAt, int Revision, string? SuggestedFacilityReference,
    IReadOnlyList<CashSuspenseActionDto> Actions)
{
    public static CashSuspenseItemDto From(CashSuspenseItem s, string? suggestedFacility = null) => new(s.Id, s.Reference, s.LineId, s.BankCode,
        s.CollectionAccountNumber, s.BankReference, s.ValueDate, s.Amount, s.Currency, s.Reason.ToString(), s.ReasonDetail, s.Owner, s.FacilityId,
        s.FacilityReference, s.Status.ToString(), s.AllocatedAmount, s.ReleasedAmount, s.PendingAmount, s.Remaining, s.NeedsIdentification,
        s.PendingApprovalReference, s.PendingFacilityReference, s.ReleaseRequestedBy, s.ReleaseNote, s.ResolutionReference, s.ResolutionDecision,
        s.ReceivedAt, s.ResolvedAt, s.Revision, suggestedFacility,
        s.Actions.OrderBy(a => a.Sequence).Select(a => new CashSuspenseActionDto(a.Sequence, a.Action.ToString(), a.Amount, a.FacilityId, a.Reference,
            a.Actor, a.Note, a.At)).ToList());
}

public sealed record CashAuditDto(string EntityType, Guid EntityId, string Action, string? OldValue, string? NewValue, string Actor, DateTime At, string CorrelationId);

public sealed record CashReconciliationRunDto(Guid Id, string? AccountNumber, DateOnly? PeriodFrom, DateOnly? PeriodTo, string Status, int ReceiptsChecked,
    int Reconciled, int Pending, int Exceptions, decimal TotalBankCredits, decimal TotalLoanPostings, decimal TotalUnapplied, decimal Difference,
    DateTime StartedAt, DateTime? CompletedAt, string StartedBy, string? Error)
{
    public static CashReconciliationRunDto From(CashReconciliationRun r) => new(r.Id, r.AccountNumber, r.PeriodFrom, r.PeriodTo, r.Status.ToString(),
        r.ReceiptsChecked, r.Reconciled, r.Pending, r.Exceptions, r.TotalBankCredits, r.TotalLoanPostings, r.TotalUnapplied, r.Difference, r.StartedAt,
        r.CompletedAt, r.StartedBy, r.Error);
}

/// <summary>One receipt with everything around it: its stage, its suspense items and its audit trail.</summary>
public sealed record CashLineDetailDto(CashLineDto Line, IReadOnlyList<CashSuspenseItemDto> Suspense, IReadOnlyList<CashAuditDto> Audit);

/// <summary>The staff match queue: receipts matched and waiting on two people or their posting, and suspense money waiting to be identified.</summary>
public sealed record CashMatchQueueDto(IReadOnlyList<CashLineDto> Matched, IReadOnlyList<CashSuspenseItemDto> ToIdentify);

public static class CashSources
{
    public const string LinePrefix = "CASH-LINE-";
    public const string ReversalPrefix = "CASH-REV-";

    public static string OfLine(Guid lineId) => $"{LinePrefix}{lineId:N}";
    public static string ReversalOf(Guid lineId) => $"{ReversalPrefix}{lineId:N}";
    public static bool IsCash(string? source) => source is not null && source.StartsWith("CASH-", StringComparison.Ordinal);
}
