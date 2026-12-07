using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Domain.Interfaces;

/// <summary>
/// The cash repayment records (CRMS-LR-010): collection and virtual accounts, statement imports and their lines,
/// suspense items, payment notices, the audit trail and reconciliation runs. The duplicate guards are the database's:
/// one live row per account, one import per file fingerprint, one line per bank identity, one notice per portal id.
/// </summary>
public interface ICashRepaymentRepository
{
    Task<CashCollectionAccount?> GetAccountAsync(Guid id, CancellationToken ct = default);
    Task<CashCollectionAccount?> FindLiveAccountAsync(string bankCode, string accountNumber, CancellationToken ct = default);
    Task<IReadOnlyList<CashCollectionAccount>> GetAccountsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CashCollectionAccount>> GetActiveVirtualAccountsAsync(string virtualAccountNumber, CancellationToken ct = default);
    Task AddAccountAsync(CashCollectionAccount account, CancellationToken ct = default);

    Task<CashStatementImport?> FindImportByFingerprintAsync(string sha256, CancellationToken ct = default);
    Task<CashStatementImport?> GetImportAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<CashStatementImport>> GetImportsAsync(int take, CancellationToken ct = default);
    Task AddImportAsync(CashStatementImport import, CancellationToken ct = default);

    Task<CashStatementLine?> FindLineAsync(string bankCode, string accountNumber, string lineReference, DateOnly valueDate, decimal amount,
        CancellationToken ct = default);
    Task<IReadOnlyList<CashStatementLine>> FindCreditsByReferenceAsync(string bankCode, string accountNumber, string lineReference,
        CancellationToken ct = default);
    Task<CashStatementLine?> GetLineAsync(Guid id, CancellationToken ct = default);
    Task<CashStatementLine?> GetLineByPostingInstructionAsync(Guid instructionId, CancellationToken ct = default);
    Task<IReadOnlyList<CashStatementLine>> GetLinesOfImportAsync(Guid importId, CancellationToken ct = default);
    Task<IReadOnlyList<CashStatementLine>> GetLinesByStatusAsync(IReadOnlyCollection<CashLineStatus> statuses, int take, CancellationToken ct = default);
    Task<IReadOnlyList<CashStatementLine>> GetLinesOfFacilityAsync(Guid facilityId, CancellationToken ct = default);
    Task<IReadOnlyList<CashStatementLine>> GetCreditsAsync(Guid? collectionAccountId, DateOnly? from, DateOnly? to, CancellationToken ct = default);
    Task AddLineAsync(CashStatementLine line, CancellationToken ct = default);

    Task<CashSuspenseItem?> GetSuspenseAsync(Guid id, CancellationToken ct = default);
    Task<CashSuspenseItem?> GetSuspenseByApprovalAsync(Guid approvalRequestId, CancellationToken ct = default);
    Task<IReadOnlyList<CashSuspenseItem>> GetSuspenseItemsAsync(bool openOnly, int take, CancellationToken ct = default);
    Task<IReadOnlyList<CashSuspenseItem>> GetSuspenseOfLineAsync(Guid lineId, CancellationToken ct = default);
    Task AddSuspenseAsync(CashSuspenseItem item, CancellationToken ct = default);

    Task<CashPaymentNotice?> FindNoticeAsync(string portalNoticeId, CancellationToken ct = default);
    Task<IReadOnlyList<CashPaymentNotice>> GetOpenNoticesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CashPaymentNotice>> GetNoticesOfFacilityAsync(Guid facilityId, CancellationToken ct = default);
    Task AddNoticeAsync(CashPaymentNotice notice, CancellationToken ct = default);

    /// <summary>Live facilities a structured payment reference names: the facility reference, the core banking loan
    /// account number, or the case reference (every live cycle of it).</summary>
    Task<IReadOnlyList<CreditFacility>> FindFacilitiesByReferenceAsync(string reference, CancellationToken ct = default);
    /// <summary>Live facilities repaid from this account (the borrower's own BOA account linked at booking).</summary>
    Task<IReadOnlyList<CreditFacility>> FindFacilitiesByRepaymentAccountAsync(string accountNumber, CancellationToken ct = default);

    Task AddAuditAsync(CashAuditEntry entry, CancellationToken ct = default);
    Task<IReadOnlyList<CashAuditEntry>> GetAuditAsync(Guid entityId, CancellationToken ct = default);

    Task AddRunAsync(CashReconciliationRun run, CancellationToken ct = default);
    Task<IReadOnlyList<CashReconciliationRun>> GetRunsAsync(int take, CancellationToken ct = default);

    /// <summary>Saves; false when a unique index or a concurrency token lost a race (nothing of this save is written).</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
