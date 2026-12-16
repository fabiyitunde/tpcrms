namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// One financial year of a FAC's audited accounts as the bank analyses it: the headline figures, and
/// everything worked out from them. The definitions are the bank's (December 2026) and RH-SHF's own,
/// kept apart from the corporate ratio engine:
/// <list type="bullet">
/// <item>Total debt is what the FAC must repay with interest: bank loans and overdrafts, leases, and
/// loans from directors. A director's loan is the company's debt — it sits on the company's balance
/// sheet — unless the director has signed a letter subordinating it to the bank, when it is treated
/// as equity instead.</item>
/// <item>Gearing is total debt ÷ total equity (net worth).</item>
/// <item>Net margin is profit after tax ÷ turnover.</item>
/// </list>
/// A figure that cannot be worked out — an input missing, or a denominator of zero or less — is null,
/// never zero, so a gap is not read as a result.
/// </summary>
public sealed record RhshfAccountsYear(
    int FinancialYear,
    string? YearEndDate,
    decimal? Turnover,
    decimal? ProfitBeforeTax,
    decimal? ProfitAfterTax,
    decimal? CurrentAssets,
    decimal? Inventory,
    decimal? NonCurrentAssets,
    decimal? CurrentLiabilities,
    decimal? NonCurrentLiabilities,
    decimal? BankBorrowings,
    decimal? LeaseLiabilities,
    decimal? DirectorsLoans,
    bool DirectorsLoansSubordinated,
    decimal? PaidUpCapital,
    decimal? EquityPerAccounts,
    decimal? FinanceCost)
{
    /// <summary>How far assets may miss liabilities plus equity before the year is flagged.</summary>
    public const decimal BalanceTolerance = 1_000m;

    public decimal? Tax => ProfitBeforeTax - ProfitAfterTax;
    public decimal? TotalAssets => CurrentAssets + NonCurrentAssets;

    /// <summary>As the accounts state them, directors' loans included.</summary>
    public decimal? TotalLiabilities => CurrentLiabilities + NonCurrentLiabilities;

    private decimal SubordinatedLoans => DirectorsLoansSubordinated ? DirectorsLoans ?? 0m : 0m;

    /// <summary>Total assets less total liabilities, with a subordinated directors' loan counted as
    /// equity rather than as a liability.</summary>
    public decimal? NetWorth => TotalAssets - TotalLiabilities + SubordinatedLoans;

    /// <summary>Liabilities as the bank counts them: a subordinated directors' loan taken out.</summary>
    public decimal? AdjustedLiabilities => TotalLiabilities - SubordinatedLoans;

    public decimal? TotalDebt =>
        BankBorrowings is null && LeaseLiabilities is null && DirectorsLoans is null
            ? null
            : (BankBorrowings ?? 0m) + (LeaseLiabilities ?? 0m) + (DirectorsLoansSubordinated ? 0m : DirectorsLoans ?? 0m);

    public decimal? CurrentRatio => Divide(CurrentAssets, CurrentLiabilities);
    public decimal? QuickRatio => Divide(CurrentAssets - (Inventory ?? 0m), CurrentLiabilities);
    public decimal? NetMarginPercent => Divide(ProfitAfterTax * 100m, Turnover);
    public decimal? Gearing => Divide(TotalDebt, NetWorth);

    /// <summary>Profit before interest and tax ÷ finance cost. Null without a finance cost.</summary>
    public decimal? InterestCover => Divide(ProfitBeforeTax + FinanceCost, FinanceCost);

    /// <summary>Assets less liabilities, less the equity the accounts state. Null unless the equity
    /// was entered.</summary>
    public decimal? BalanceDifference => TotalAssets - TotalLiabilities - EquityPerAccounts;

    public bool IsOutOfBalance => BalanceDifference is { } d && Math.Abs(d) > BalanceTolerance;

    /// <summary>The year as it would stand with <paramref name="loan"/> drawn: liabilities and debt
    /// rise by the loan; net worth does not move, since the loan adds to assets as much as to
    /// liabilities.</summary>
    public RhshfProForma ProForma(decimal loan) => new(
        loan,
        AdjustedLiabilities + loan,
        NetWorth,
        (TotalDebt ?? 0m) + loan,
        Divide((TotalDebt ?? 0m) + loan, NetWorth));

    /// <summary>A qualified, adverse or disclaimed opinion: the auditor would not vouch for the
    /// accounts as they stand. An emphasis of matter leaves the opinion unmodified.</summary>
    public static bool IsModifiedOpinion(string? opinion) =>
        opinion is not null
        && (opinion.StartsWith("Qualified", StringComparison.OrdinalIgnoreCase)
            || opinion.StartsWith("Adverse", StringComparison.OrdinalIgnoreCase)
            || opinion.StartsWith("Disclaimer", StringComparison.OrdinalIgnoreCase));

    private static decimal? Divide(decimal? numerator, decimal? denominator) =>
        numerator is { } n && denominator is { } d && d > 0m ? Math.Round(n / d, 4) : null;
}

/// <summary>The latest year with the requested loan added.</summary>
public sealed record RhshfProForma(decimal Loan, decimal? TotalLiabilities, decimal? NetWorth, decimal TotalDebt, decimal? Gearing);

/// <summary>The four pass marks the bank set (December 2026), shown as flags beside each year. A flag
/// never declines a case on its own.</summary>
public sealed record RhshfAccountsPassMarks(
    decimal MinCurrentRatio, decimal MinQuickRatio, decimal MinNetMarginPercent, decimal MaxGearing)
{
    public bool? CurrentRatioPasses(RhshfAccountsYear y) => y.CurrentRatio is { } v ? v >= MinCurrentRatio : null;
    public bool? QuickRatioPasses(RhshfAccountsYear y) => y.QuickRatio is { } v ? v >= MinQuickRatio : null;
    public bool? NetMarginPasses(RhshfAccountsYear y) => y.NetMarginPercent is { } v ? v > MinNetMarginPercent : null;

    /// <summary>A FAC with no net worth fails: its debt is not covered by any equity at all.</summary>
    public bool? GearingPasses(RhshfAccountsYear y) =>
        y.NetWorth is <= 0m ? false : y.Gearing is { } v ? v <= MaxGearing : null;

    public bool? ProFormaGearingPasses(RhshfProForma p) =>
        p.NetWorth is <= 0m ? false : p.Gearing is { } v ? v <= MaxGearing : null;
}
