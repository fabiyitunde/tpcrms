using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Cash;

/// <summary>
/// One bank statement file imported for an approved collection account (channel F, CRMS-LR-010 §3). The file is
/// fingerprinted (SHA-256 of the bytes received) and the fingerprint is unique: the same file imported again is
/// the same import, never a second one. Its lines are their own rows (<see cref="CashStatementLine"/>), each unique
/// on bank, account, line reference, value date and amount, so a line that appears in two different files is
/// recorded once. Importing confirms nothing: no line reaches a loan without matching, two people and a posting.
/// </summary>
public class CashStatementImport : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    public Guid CollectionAccountId { get; private set; }
    public string BankCode { get; private set; } = string.Empty;
    public string AccountNumber { get; private set; } = string.Empty;
    public CashStatementFormat Format { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public string FileSha256 { get; private set; } = string.Empty;
    public long FileSizeBytes { get; private set; }
    public string? StoragePath { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public string? StatementNumber { get; private set; }
    public DateOnly? PeriodFrom { get; private set; }
    public DateOnly? PeriodTo { get; private set; }
    public decimal? OpeningBalance { get; private set; }
    public decimal? ClosingBalance { get; private set; }
    public int LinesRead { get; private set; }
    public int LinesAdded { get; private set; }
    /// <summary>Lines already held from an earlier file: recorded once, so not added again.</summary>
    public int LinesAlreadyHeld { get; private set; }
    public decimal CreditsTotal { get; private set; }
    public decimal DebitsTotal { get; private set; }
    public Guid ImportedByUserId { get; private set; }
    public string ImportedByName { get; private set; } = string.Empty;
    public DateTime ImportedAt { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;

    private CashStatementImport() { }

    public static CashStatementImport Start(CashCollectionAccount account, CashStatementFormat format, string fileName, string sha256,
        long size, string? storagePath, string currency, string? statementNumber, DateOnly? from, DateOnly? to, decimal? opening,
        decimal? closing, Guid userId, string userName, DateTime at, string correlationId) => new()
    {
        Reference = $"CSI-{at:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
        CollectionAccountId = account.Id,
        BankCode = account.BankCode,
        AccountNumber = account.AccountNumber,
        Format = format,
        FileName = Cut(Path.GetFileName(fileName ?? "statement"), 255),
        FileSha256 = sha256,
        FileSizeBytes = size,
        StoragePath = storagePath,
        Currency = currency.Trim().ToUpperInvariant(),
        StatementNumber = statementNumber is null ? null : Cut(statementNumber.Trim(), 40),
        PeriodFrom = from,
        PeriodTo = to,
        OpeningBalance = opening,
        ClosingBalance = closing,
        ImportedByUserId = userId,
        ImportedByName = Cut(userName, 200),
        ImportedAt = at,
        CorrelationId = Cut(correlationId, 64),
    };

    public void Count(int read, int added, int alreadyHeld, decimal credits, decimal debits)
    {
        LinesRead = read;
        LinesAdded = added;
        LinesAlreadyHeld = alreadyHeld;
        CreditsTotal = credits;
        DebitsTotal = debits;
    }

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}
