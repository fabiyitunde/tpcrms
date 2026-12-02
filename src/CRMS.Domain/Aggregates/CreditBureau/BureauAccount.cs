using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.CreditBureau;

public class BureauAccount : Entity
{
    public Guid BureauReportId { get; private set; }
    public string AccountNumber { get; private set; } = string.Empty;
    public string? CreditorName { get; private set; }
    public string? AccountType { get; private set; }
    public AccountStatus Status { get; private set; }
    public DelinquencyLevel DelinquencyLevel { get; private set; }
    public decimal CreditLimit { get; private set; }
    public decimal Balance { get; private set; }
    public decimal? MinimumPayment { get; private set; }
    public DateTime? DateOpened { get; private set; }
    public DateTime? DateClosed { get; private set; }
    public DateTime? LastPaymentDate { get; private set; }
    public decimal? LastPaymentAmount { get; private set; }
    public string? PaymentProfile { get; private set; }
    public LegalStatus LegalStatus { get; private set; }
    public DateTime? LegalStatusDate { get; private set; }
    public string? Currency { get; private set; }
    public DateTime LastUpdated { get; private set; }

    /// <summary>The bureau section this row came from, on reports made through the consolidated
    /// SmartComply call. Null on older reports, whose rows came from one bureau only.</summary>
    public Guid? BureauReportSectionId { get; private set; }
    public CreditBureauProvider? Bureau { get; private set; }
    /// <summary>Days overdue as the bureau states it, when it does; the level above is derived from it.</summary>
    public int? DaysOverdue { get; private set; }

    private BureauAccount() { }

    /// <summary>One loan row from a consolidated bureau section, in the loan's own currency.</summary>
    public static BureauAccount FromLoan(Guid bureauReportId, BureauReportSection section, Domain.Interfaces.SmartComplyBureauLoan loan)
    {
        var closed = loan.Status?.Contains("close", StringComparison.OrdinalIgnoreCase) == true
                     || loan.Status?.Equals("c", StringComparison.OrdinalIgnoreCase) == true;
        var writtenOff = loan.WrittenOff is { Amount: > 0 }
                         || loan.PerformanceStatus?.Contains("written", StringComparison.OrdinalIgnoreCase) == true;
        var nonPerforming = loan.DaysOverdue > 0 || loan.Overdue is { Amount: > 0 }
                            || loan.PerformanceStatus?.Contains("non", StringComparison.OrdinalIgnoreCase) == true
                            || loan.PerformanceStatus?.Contains("default", StringComparison.OrdinalIgnoreCase) == true;
        var profile = loan.PaymentProfile
                      ?? (loan.PaymentHistory.Count == 0 ? null : string.Concat(loan.PaymentHistory.OrderBy(p => p.Position).Select(p => p.Code is { Length: 1 } c ? c : "?")));
        return new BureauAccount
        {
            BureauReportId = bureauReportId,
            BureauReportSectionId = section.Id,
            Bureau = section.Bureau,
            AccountNumber = Clip(string.IsNullOrWhiteSpace(loan.AccountNumber) ? "UNKNOWN" : loan.AccountNumber, 50),
            CreditorName = Clip(loan.Lender, 200),
            AccountType = Clip(loan.Type, 50),
            Status = writtenOff ? AccountStatus.WrittenOff : closed ? AccountStatus.Closed : nonPerforming ? AccountStatus.NonPerforming
                : loan.PerformanceStatus is null && loan.Status is null ? AccountStatus.Unknown : AccountStatus.Performing,
            DelinquencyLevel = LevelFor(loan.DaysOverdue ?? 0),
            CreditLimit = loan.Amount?.Amount ?? 0,
            Balance = loan.Outstanding?.Amount ?? 0,
            MinimumPayment = loan.Instalment?.Amount,
            DateOpened = Day(loan.DisbursedDate),
            DateClosed = closed ? Day(loan.MaturityDate) : null,
            LastPaymentDate = Day(loan.LastPaymentDate),
            LastPaymentAmount = null,
            PaymentProfile = Clip(profile, 100),
            LegalStatus = LegalStatus.None,
            LegalStatusDate = null,
            Currency = Clip(loan.Amount?.Currency ?? loan.Outstanding?.Currency ?? "NGN", 3),
            DaysOverdue = loan.DaysOverdue,
            LastUpdated = Day(loan.LastUpdated) ?? Day(loan.ReportedDate) ?? DateTime.UtcNow,
        };
    }

    private static DelinquencyLevel LevelFor(int days) => days switch
    {
        <= 0 => DelinquencyLevel.Current,
        <= 30 => DelinquencyLevel.Days1To30,
        <= 60 => DelinquencyLevel.Days31To60,
        <= 90 => DelinquencyLevel.Days61To90,
        <= 120 => DelinquencyLevel.Days91To120,
        <= 150 => DelinquencyLevel.Days121To150,
        <= 180 => DelinquencyLevel.Days151To180,
        <= 360 => DelinquencyLevel.Days181To360,
        _ => DelinquencyLevel.Over360Days
    };

    private static DateTime? Day(DateOnly? day) => day?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private static string? Clip(string? text, int max) => text is null ? null : text.Length <= max ? text : text[..max];

    public static BureauAccount Create(
        Guid bureauReportId,
        string accountNumber,
        string? creditorName,
        string? accountType,
        AccountStatus status,
        DelinquencyLevel delinquencyLevel,
        decimal creditLimit,
        decimal balance,
        decimal? minimumPayment,
        DateTime? dateOpened,
        DateTime? dateClosed,
        DateTime? lastPaymentDate,
        decimal? lastPaymentAmount,
        string? paymentProfile,
        LegalStatus legalStatus,
        DateTime? legalStatusDate,
        string? currency,
        DateTime lastUpdated)
    {
        return new BureauAccount
        {
            BureauReportId = bureauReportId,
            AccountNumber = accountNumber,
            CreditorName = creditorName,
            AccountType = accountType,
            Status = status,
            DelinquencyLevel = delinquencyLevel,
            CreditLimit = creditLimit,
            Balance = balance,
            MinimumPayment = minimumPayment,
            DateOpened = dateOpened,
            DateClosed = dateClosed,
            LastPaymentDate = lastPaymentDate,
            LastPaymentAmount = lastPaymentAmount,
            PaymentProfile = paymentProfile,
            LegalStatus = legalStatus,
            LegalStatusDate = legalStatusDate,
            Currency = currency,
            LastUpdated = lastUpdated
        };
    }

    public int GetDelinquencyDays()
    {
        return DelinquencyLevel switch
        {
            DelinquencyLevel.Current => 0,
            DelinquencyLevel.Days1To30 => 30,
            DelinquencyLevel.Days31To60 => 60,
            DelinquencyLevel.Days61To90 => 90,
            DelinquencyLevel.Days91To120 => 120,
            DelinquencyLevel.Days121To150 => 150,
            DelinquencyLevel.Days151To180 => 180,
            DelinquencyLevel.Days181To360 => 360,
            DelinquencyLevel.Over360Days => 999,
            _ => 0
        };
    }
}
