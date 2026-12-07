using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class CashRepaymentRepository : ICashRepaymentRepository
{
    private readonly CRMSDbContext _db;

    public CashRepaymentRepository(CRMSDbContext db) => _db = db;

    private static readonly CreditFacilityStatus[] Live =
        [CreditFacilityStatus.Active, CreditFacilityStatus.Overpaid, CreditFacilityStatus.Settled, CreditFacilityStatus.Booked];

    public Task<CashCollectionAccount?> GetAccountAsync(Guid id, CancellationToken ct = default) =>
        _db.CashCollectionAccounts.FirstOrDefaultAsync(a => a.Id == id, ct);

    public Task<CashCollectionAccount?> FindLiveAccountAsync(string bankCode, string accountNumber, CancellationToken ct = default)
    {
        var key = CashCollectionAccount.KeyOf(bankCode, accountNumber);
        return _db.CashCollectionAccounts.FirstOrDefaultAsync(a => a.LiveKey == key, ct);
    }

    public async Task<IReadOnlyList<CashCollectionAccount>> GetAccountsAsync(CancellationToken ct = default) =>
        await _db.CashCollectionAccounts.OrderBy(a => a.Kind).ThenBy(a => a.AccountNumber).ThenByDescending(a => a.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<CashCollectionAccount>> GetActiveVirtualAccountsAsync(string virtualAccountNumber, CancellationToken ct = default)
    {
        var number = CashCollectionAccount.Norm(virtualAccountNumber);
        return await _db.CashCollectionAccounts
            .Where(a => a.Kind == CashCollectionAccountKind.VirtualAccount && a.Status == CashCollectionAccountStatus.Active && a.AccountNumber == number)
            .ToListAsync(ct);
    }

    public async Task AddAccountAsync(CashCollectionAccount account, CancellationToken ct = default) =>
        await _db.CashCollectionAccounts.AddAsync(account, ct);

    public Task<CashStatementImport?> FindImportByFingerprintAsync(string sha256, CancellationToken ct = default) =>
        _db.CashStatementImports.FirstOrDefaultAsync(i => i.FileSha256 == sha256, ct);

    public Task<CashStatementImport?> GetImportAsync(Guid id, CancellationToken ct = default) =>
        _db.CashStatementImports.FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<IReadOnlyList<CashStatementImport>> GetImportsAsync(int take, CancellationToken ct = default) =>
        await _db.CashStatementImports.OrderByDescending(i => i.ImportedAt).Take(take).ToListAsync(ct);

    public async Task AddImportAsync(CashStatementImport import, CancellationToken ct = default) =>
        await _db.CashStatementImports.AddAsync(import, ct);

    public Task<CashStatementLine?> FindLineAsync(string bankCode, string accountNumber, string lineReference, DateOnly valueDate, decimal amount,
        CancellationToken ct = default)
    {
        var reference = lineReference.Trim();
        var rounded = decimal.Round(amount, 2);
        return _db.CashStatementLines.FirstOrDefaultAsync(l => l.BankCode == bankCode && l.AccountNumber == accountNumber
            && l.LineReference == reference && l.ValueDate == valueDate && l.Amount == rounded, ct);
    }

    public async Task<IReadOnlyList<CashStatementLine>> FindCreditsByReferenceAsync(string bankCode, string accountNumber, string lineReference,
        CancellationToken ct = default)
    {
        var reference = lineReference.Trim();
        return await _db.CashStatementLines.Where(l => l.BankCode == bankCode && l.AccountNumber == accountNumber
                && l.LineReference == reference && l.Direction == CashLineDirection.Credit)
            .ToListAsync(ct);
    }

    public Task<CashStatementLine?> GetLineAsync(Guid id, CancellationToken ct = default) =>
        _db.CashStatementLines.FirstOrDefaultAsync(l => l.Id == id, ct);

    public Task<CashStatementLine?> GetLineByPostingInstructionAsync(Guid instructionId, CancellationToken ct = default) =>
        _db.CashStatementLines.FirstOrDefaultAsync(l => l.PostingInstructionId == instructionId, ct);

    public async Task<IReadOnlyList<CashStatementLine>> GetLinesOfImportAsync(Guid importId, CancellationToken ct = default) =>
        await _db.CashStatementLines.Where(l => l.ImportId == importId).OrderBy(l => l.Sequence).ToListAsync(ct);

    public async Task<IReadOnlyList<CashStatementLine>> GetLinesByStatusAsync(IReadOnlyCollection<CashLineStatus> statuses, int take,
        CancellationToken ct = default) =>
        await _db.CashStatementLines.Where(l => statuses.Contains(l.Status)).OrderBy(l => l.ReceivedAt).ThenBy(l => l.Sequence).Take(take).ToListAsync(ct);

    public async Task<IReadOnlyList<CashStatementLine>> GetLinesOfFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await _db.CashStatementLines.Where(l => l.FacilityId == facilityId).OrderBy(l => l.ValueDate).ThenBy(l => l.ReceivedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<CashStatementLine>> GetCreditsAsync(Guid? collectionAccountId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var q = _db.CashStatementLines.Where(l => l.Direction == CashLineDirection.Credit);
        if (collectionAccountId is { } id) q = q.Where(l => l.CollectionAccountId == id);
        if (from is { } f) q = q.Where(l => l.ValueDate >= f);
        if (to is { } t) q = q.Where(l => l.ValueDate <= t);
        return await q.OrderBy(l => l.ValueDate).ThenBy(l => l.Sequence).ToListAsync(ct);
    }

    public async Task AddLineAsync(CashStatementLine line, CancellationToken ct = default) =>
        await _db.CashStatementLines.AddAsync(line, ct);

    public Task<CashSuspenseItem?> GetSuspenseAsync(Guid id, CancellationToken ct = default) =>
        _db.CashSuspenseItems.Include(s => s.Actions).FirstOrDefaultAsync(s => s.Id == id, ct);

    public Task<CashSuspenseItem?> GetSuspenseByApprovalAsync(Guid approvalRequestId, CancellationToken ct = default) =>
        _db.CashSuspenseItems.Include(s => s.Actions).FirstOrDefaultAsync(s => s.PendingApprovalRequestId == approvalRequestId, ct);

    public async Task<IReadOnlyList<CashSuspenseItem>> GetSuspenseItemsAsync(bool openOnly, int take, CancellationToken ct = default)
    {
        var q = _db.CashSuspenseItems.AsQueryable();
        if (openOnly) q = q.Where(s => s.Status != CashSuspenseStatus.Resolved);
        return await q.OrderBy(s => s.ReceivedAt).Take(take).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<CashSuspenseItem>> GetSuspenseOfLineAsync(Guid lineId, CancellationToken ct = default) =>
        await _db.CashSuspenseItems.Include(s => s.Actions).Where(s => s.LineId == lineId).ToListAsync(ct);

    public async Task AddSuspenseAsync(CashSuspenseItem item, CancellationToken ct = default) =>
        await _db.CashSuspenseItems.AddAsync(item, ct);

    public Task<CashPaymentNotice?> FindNoticeAsync(string portalNoticeId, CancellationToken ct = default)
    {
        var id = portalNoticeId.Trim();
        return _db.CashPaymentNotices.FirstOrDefaultAsync(n => n.PortalNoticeId == id, ct);
    }

    public async Task<IReadOnlyList<CashPaymentNotice>> GetOpenNoticesAsync(CancellationToken ct = default) =>
        await _db.CashPaymentNotices.Where(n => n.Status == CashPaymentNoticeStatus.Received).OrderBy(n => n.ReceivedAt).Take(1000).ToListAsync(ct);

    public async Task<IReadOnlyList<CashPaymentNotice>> GetNoticesOfFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await _db.CashPaymentNotices.Where(n => n.FacilityId == facilityId).OrderBy(n => n.ReceivedAt).ToListAsync(ct);

    public async Task AddNoticeAsync(CashPaymentNotice notice, CancellationToken ct = default) =>
        await _db.CashPaymentNotices.AddAsync(notice, ct);

    public async Task<IReadOnlyList<CreditFacility>> FindFacilitiesByReferenceAsync(string reference, CancellationToken ct = default)
    {
        var r = reference.Trim();
        if (r.Length == 0) return [];
        return await _db.CreditFacilities
            .Where(f => Live.Contains(f.Status) && (f.FacilityReference == r || f.CbsLoanAccountNumber == r || f.SourceReference == r))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<CreditFacility>> FindFacilitiesByRepaymentAccountAsync(string accountNumber, CancellationToken ct = default)
    {
        var a = accountNumber.Trim();
        if (a.Length == 0) return [];
        return await _db.CreditFacilities.Where(f => Live.Contains(f.Status) && f.RepaymentAccountRef == a).ToListAsync(ct);
    }

    public async Task AddAuditAsync(CashAuditEntry entry, CancellationToken ct = default) =>
        await _db.CashAuditEntries.AddAsync(entry, ct);

    public async Task<IReadOnlyList<CashAuditEntry>> GetAuditAsync(Guid entityId, CancellationToken ct = default) =>
        await _db.CashAuditEntries.Where(a => a.EntityId == entityId).OrderBy(a => a.At).ToListAsync(ct);

    public async Task AddRunAsync(CashReconciliationRun run, CancellationToken ct = default) =>
        await _db.CashReconciliationRuns.AddAsync(run, ct);

    public async Task<IReadOnlyList<CashReconciliationRun>> GetRunsAsync(int take, CancellationToken ct = default) =>
        await _db.CashReconciliationRuns.OrderByDescending(r => r.StartedAt).Take(take).ToListAsync(ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique index or a concurrency token lost a race; the loser writes nothing.
            _db.ChangeTracker.Clear();
            return false;
        }
    }
}
