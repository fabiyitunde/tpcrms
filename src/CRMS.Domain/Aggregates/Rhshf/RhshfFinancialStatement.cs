using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// One financial year of a FAC's financial statements on a RH-SHF case — captured for the Financial
/// Analysis tab (3-year history, per the bank's requirement). Stored flat (one row per year), mirroring
/// NampFinancialStatement rather than Corporate's separate BalanceSheet/IncomeStatement/CashFlow
/// entities: those are keyed to the shared FinancialStatements table and can't be reused here. Ratio
/// analysis reuses the shared FinancialRatios math, computed in memory from these fields at read time —
/// so the numbers match Corporate without duplicating the ratio engine.
///
/// All line items are nullable: a FAC may file a partial statement, and the analysis layer treats a
/// missing value as absent rather than zero. Carries Corporate's verify lifecycle (Draft → review →
/// Verified/Rejected) so an officer can sign off on what was entered before it feeds a decision.
/// </summary>
public class RhshfFinancialStatement : Entity
{
    public Guid RhshfCreditProfileId { get; private set; }
    public int FinancialYear { get; private set; }
    public string? YearEndDate { get; private set; }
    public RhshfFinancialYearType YearType { get; private set; }
    public RhshfFinancialInputMethod InputMethod { get; private set; }
    public RhshfFinancialStatementStatus Status { get; private set; }
    public string Currency { get; private set; } = "NGN";

    // ── Income statement ─────────────────────────────────────────────────────
    public decimal? Revenue { get; private set; }
    public decimal? OtherOperatingIncome { get; private set; }
    public decimal? CostOfSales { get; private set; }
    public decimal? SellingExpenses { get; private set; }
    public decimal? AdministrativeExpenses { get; private set; }
    public decimal? DepreciationAmortization { get; private set; }
    public decimal? OtherOperatingExpenses { get; private set; }
    public decimal? InterestIncome { get; private set; }
    public decimal? InterestExpense { get; private set; }
    public decimal? OtherFinanceCosts { get; private set; }
    public decimal? IncomeTaxExpense { get; private set; }
    public decimal? DividendsDeclared { get; private set; }

    // ── Balance sheet — assets ───────────────────────────────────────────────
    public decimal? CashAndCashEquivalents { get; private set; }
    public decimal? TradeReceivables { get; private set; }
    public decimal? Inventory { get; private set; }
    public decimal? PrepaidExpenses { get; private set; }
    public decimal? OtherCurrentAssets { get; private set; }
    public decimal? PropertyPlantEquipment { get; private set; }
    public decimal? IntangibleAssets { get; private set; }
    public decimal? LongTermInvestments { get; private set; }
    public decimal? DeferredTaxAssets { get; private set; }
    public decimal? OtherNonCurrentAssets { get; private set; }

    // ── Balance sheet — liabilities ──────────────────────────────────────────
    public decimal? TradePayables { get; private set; }
    public decimal? ShortTermBorrowings { get; private set; }
    public decimal? CurrentPortionLongTermDebt { get; private set; }
    public decimal? AccruedExpenses { get; private set; }
    public decimal? TaxPayable { get; private set; }
    public decimal? OtherCurrentLiabilities { get; private set; }
    public decimal? LongTermDebt { get; private set; }
    public decimal? DeferredTaxLiabilities { get; private set; }
    public decimal? Provisions { get; private set; }
    public decimal? OtherNonCurrentLiabilities { get; private set; }

    // ── Balance sheet — equity ───────────────────────────────────────────────
    public decimal? ShareCapital { get; private set; }
    public decimal? SharePremium { get; private set; }
    public decimal? RetainedEarnings { get; private set; }
    public decimal? OtherReserves { get; private set; }

    // ── Cash flow ────────────────────────────────────────────────────────────
    public decimal? CfProfitBeforeTax { get; private set; }
    public decimal? CfDepreciationAmortization { get; private set; }
    public decimal? CfInterestExpenseAddBack { get; private set; }
    public decimal? CfChangesInWorkingCapital { get; private set; }
    public decimal? CfTaxPaid { get; private set; }
    public decimal? CfOtherOperatingAdjustments { get; private set; }
    public decimal? CfPurchaseOfPpe { get; private set; }
    public decimal? CfSaleOfPpe { get; private set; }
    public decimal? CfPurchaseOfInvestments { get; private set; }
    public decimal? CfSaleOfInvestments { get; private set; }
    public decimal? CfInterestReceived { get; private set; }
    public decimal? CfDividendsReceived { get; private set; }
    public decimal? CfOtherInvestingActivities { get; private set; }
    public decimal? CfProceedsFromBorrowings { get; private set; }
    public decimal? CfRepaymentOfBorrowings { get; private set; }
    public decimal? CfInterestPaid { get; private set; }
    public decimal? CfDividendsPaid { get; private set; }
    public decimal? CfProceedsFromShareIssue { get; private set; }
    public decimal? CfOtherFinancingActivities { get; private set; }
    public decimal? CfOpeningCashBalance { get; private set; }

    // ── Auditor ──────────────────────────────────────────────────────────────
    public string? AuditorName { get; private set; }
    public string? AuditorFirm { get; private set; }
    public string? AuditDate { get; private set; }
    public string? AuditOpinion { get; private set; }

    /// <summary>The auditor's registration with the Financial Reporting Council of Nigeria.</summary>
    public string? AuditorFrcNumber { get; private set; }
    /// <summary>The officer confirmed the auditor's signature and stamp are on the accounts.</summary>
    public bool AuditorSignatureSeen { get; private set; }

    // ── Headline figures keyed in from the audited accounts PDF ─────────────
    // Audited accounts only (InputMethod AuditedAccounts). Turnover, inventory, paid-up capital and
    // finance cost reuse Revenue, Inventory, ShareCapital and InterestExpense, so the appraisal's peak
    // turnover and anything else reading those keeps working on these years.
    public decimal? ProfitBeforeTax { get; private set; }
    public decimal? ProfitAfterTax { get; private set; }
    public decimal? TotalCurrentAssets { get; private set; }
    public decimal? TotalNonCurrentAssets { get; private set; }
    public decimal? TotalCurrentLiabilities { get; private set; }
    public decimal? TotalNonCurrentLiabilities { get; private set; }
    public decimal? BankBorrowings { get; private set; }
    public decimal? LeaseLiabilities { get; private set; }
    public decimal? DirectorsLoans { get; private set; }
    /// <summary>The director has signed a letter subordinating the loan to the bank, so it counts as
    /// equity, not debt.</summary>
    public bool DirectorsLoansSubordinated { get; private set; }
    /// <summary>Total equity as the accounts state it — only to check the balance sheet balances.</summary>
    public decimal? EquityPerAccounts { get; private set; }

    /// <summary>The FAC's audited accounts PDF these figures were taken from.</summary>
    public Guid? SourceDocumentId { get; private set; }

    public bool IsAuditedAccounts => InputMethod == RhshfFinancialInputMethod.AuditedAccounts;

    // ── Source document + review workflow ────────────────────────────────────
    public string? OriginalFileName { get; private set; }
    public string? FilePath { get; private set; }
    public Guid SubmittedByUserId { get; private set; }
    public DateTime SubmittedAt { get; private set; }
    public Guid? VerifiedByUserId { get; private set; }
    public DateTime? VerifiedAt { get; private set; }
    public string? VerificationNotes { get; private set; }
    public string? RejectionReason { get; private set; }

    protected RhshfFinancialStatement() { }

    public static Result<RhshfFinancialStatement> Create(
        Guid rhshfCreditProfileId, int financialYear, string? yearEndDate,
        RhshfFinancialYearType yearType, RhshfFinancialInputMethod inputMethod, Guid submittedByUserId,
        string currency = "NGN", string? originalFileName = null, string? filePath = null)
    {
        if (rhshfCreditProfileId == Guid.Empty)
            return Result.Failure<RhshfFinancialStatement>("Credit profile is required.");
        if (financialYear < 2000 || financialYear > DateTime.UtcNow.Year + 1)
            return Result.Failure<RhshfFinancialStatement>("Invalid financial year.");

        return Result.Success(new RhshfFinancialStatement
        {
            RhshfCreditProfileId = rhshfCreditProfileId,
            FinancialYear = financialYear,
            YearEndDate = yearEndDate,
            YearType = yearType,
            InputMethod = inputMethod,
            Status = RhshfFinancialStatementStatus.Draft,
            Currency = string.IsNullOrWhiteSpace(currency) ? "NGN" : currency,
            OriginalFileName = originalFileName,
            FilePath = filePath,
            SubmittedByUserId = submittedByUserId,
            SubmittedAt = DateTime.UtcNow,
        });
    }

    /// <summary>Replaces all captured line items. Allowed only while Draft — a verified year is locked.</summary>
    public Result SetFigures(RhshfFinancialStatementFigures f)
    {
        if (Status is RhshfFinancialStatementStatus.Verified)
            return Result.Failure("A verified statement cannot be edited. Revert it to draft first.");

        Revenue = f.Revenue; OtherOperatingIncome = f.OtherOperatingIncome; CostOfSales = f.CostOfSales;
        SellingExpenses = f.SellingExpenses; AdministrativeExpenses = f.AdministrativeExpenses;
        DepreciationAmortization = f.DepreciationAmortization; OtherOperatingExpenses = f.OtherOperatingExpenses;
        InterestIncome = f.InterestIncome; InterestExpense = f.InterestExpense; OtherFinanceCosts = f.OtherFinanceCosts;
        IncomeTaxExpense = f.IncomeTaxExpense; DividendsDeclared = f.DividendsDeclared;

        CashAndCashEquivalents = f.CashAndCashEquivalents; TradeReceivables = f.TradeReceivables; Inventory = f.Inventory;
        PrepaidExpenses = f.PrepaidExpenses; OtherCurrentAssets = f.OtherCurrentAssets;
        PropertyPlantEquipment = f.PropertyPlantEquipment; IntangibleAssets = f.IntangibleAssets;
        LongTermInvestments = f.LongTermInvestments; DeferredTaxAssets = f.DeferredTaxAssets;
        OtherNonCurrentAssets = f.OtherNonCurrentAssets;

        TradePayables = f.TradePayables; ShortTermBorrowings = f.ShortTermBorrowings;
        CurrentPortionLongTermDebt = f.CurrentPortionLongTermDebt; AccruedExpenses = f.AccruedExpenses;
        TaxPayable = f.TaxPayable; OtherCurrentLiabilities = f.OtherCurrentLiabilities;
        LongTermDebt = f.LongTermDebt; DeferredTaxLiabilities = f.DeferredTaxLiabilities;
        Provisions = f.Provisions; OtherNonCurrentLiabilities = f.OtherNonCurrentLiabilities;

        ShareCapital = f.ShareCapital; SharePremium = f.SharePremium; RetainedEarnings = f.RetainedEarnings;
        OtherReserves = f.OtherReserves;

        CfProfitBeforeTax = f.CfProfitBeforeTax; CfDepreciationAmortization = f.CfDepreciationAmortization;
        CfInterestExpenseAddBack = f.CfInterestExpenseAddBack; CfChangesInWorkingCapital = f.CfChangesInWorkingCapital;
        CfTaxPaid = f.CfTaxPaid; CfOtherOperatingAdjustments = f.CfOtherOperatingAdjustments;
        CfPurchaseOfPpe = f.CfPurchaseOfPpe; CfSaleOfPpe = f.CfSaleOfPpe;
        CfPurchaseOfInvestments = f.CfPurchaseOfInvestments; CfSaleOfInvestments = f.CfSaleOfInvestments;
        CfInterestReceived = f.CfInterestReceived; CfDividendsReceived = f.CfDividendsReceived;
        CfOtherInvestingActivities = f.CfOtherInvestingActivities;
        CfProceedsFromBorrowings = f.CfProceedsFromBorrowings; CfRepaymentOfBorrowings = f.CfRepaymentOfBorrowings;
        CfInterestPaid = f.CfInterestPaid; CfDividendsPaid = f.CfDividendsPaid;
        CfProceedsFromShareIssue = f.CfProceedsFromShareIssue; CfOtherFinancingActivities = f.CfOtherFinancingActivities;
        CfOpeningCashBalance = f.CfOpeningCashBalance;

        AuditorName = f.AuditorName; AuditorFirm = f.AuditorFirm; AuditDate = f.AuditDate; AuditOpinion = f.AuditOpinion;
        return Result.Success();
    }

    /// <summary>Saves the headline figures and auditor details keyed in from the audited accounts.
    /// Allowed only while Draft, like every other edit.</summary>
    public Result SetAuditedAccounts(RhshfAuditedAccountsFigures f)
    {
        if (!IsAuditedAccounts)
            return Result.Failure("Only a year entered from the audited accounts takes these figures.");
        if (Status is RhshfFinancialStatementStatus.Verified)
            return Result.Failure("A verified statement cannot be edited. Revert it to draft first.");
        if (f.DirectorsLoansSubordinated && f.DirectorsLoans is not > 0m)
            return Result.Failure("Enter the directors' loan before marking it subordinated.");

        Revenue = f.Turnover;
        ProfitBeforeTax = f.ProfitBeforeTax;
        ProfitAfterTax = f.ProfitAfterTax;
        TotalCurrentAssets = f.CurrentAssets;
        Inventory = f.Inventory;
        TotalNonCurrentAssets = f.NonCurrentAssets;
        TotalCurrentLiabilities = f.CurrentLiabilities;
        TotalNonCurrentLiabilities = f.NonCurrentLiabilities;
        BankBorrowings = f.BankBorrowings;
        LeaseLiabilities = f.LeaseLiabilities;
        DirectorsLoans = f.DirectorsLoans;
        DirectorsLoansSubordinated = f.DirectorsLoansSubordinated;
        ShareCapital = f.PaidUpCapital;
        EquityPerAccounts = f.EquityPerAccounts;
        InterestExpense = f.FinanceCost;
        SourceDocumentId = f.SourceDocumentId;

        AuditorFirm = f.AuditorFirm?.Trim();
        AuditorName = f.AuditorPartner?.Trim();
        AuditorFrcNumber = f.AuditorFrcNumber?.Trim();
        AuditDate = f.AuditDate?.Trim();
        AuditOpinion = f.AuditOpinion?.Trim();
        AuditorSignatureSeen = f.AuditorSignatureSeen;
        return Result.Success();
    }

    /// <summary>
    /// The year in the bank's terms. A year keyed in from the audited accounts reads its headline
    /// figures; a year from the old Excel template or the full manual form has them worked out from
    /// its line items, so the two sit in the same table.
    /// </summary>
    public RhshfAccountsYear AccountsYear()
    {
        if (IsAuditedAccounts)
            return new(FinancialYear, YearEndDate, Revenue, ProfitBeforeTax, ProfitAfterTax,
                TotalCurrentAssets, Inventory, TotalNonCurrentAssets, TotalCurrentLiabilities, TotalNonCurrentLiabilities,
                BankBorrowings, LeaseLiabilities, DirectorsLoans, DirectorsLoansSubordinated,
                ShareCapital, EquityPerAccounts, InterestExpense);

        var pbt = Sum(Revenue, OtherOperatingIncome, InterestIncome)
                  - Sum(CostOfSales, SellingExpenses, AdministrativeExpenses, DepreciationAmortization,
                      OtherOperatingExpenses, InterestExpense, OtherFinanceCosts);
        return new(FinancialYear, YearEndDate, Revenue,
            Revenue is null ? null : pbt,
            Revenue is null ? null : pbt - (IncomeTaxExpense ?? 0m),
            Sum(CashAndCashEquivalents, TradeReceivables, Inventory, PrepaidExpenses, OtherCurrentAssets),
            Inventory,
            Sum(PropertyPlantEquipment, IntangibleAssets, LongTermInvestments, DeferredTaxAssets, OtherNonCurrentAssets),
            Sum(TradePayables, ShortTermBorrowings, CurrentPortionLongTermDebt, AccruedExpenses, TaxPayable, OtherCurrentLiabilities),
            Sum(LongTermDebt, DeferredTaxLiabilities, Provisions, OtherNonCurrentLiabilities),
            Sum(ShortTermBorrowings, CurrentPortionLongTermDebt, LongTermDebt),
            null, null, false,
            ShareCapital,
            Sum(ShareCapital, SharePremium, RetainedEarnings, OtherReserves),
            Sum(InterestExpense, OtherFinanceCosts));
    }

    /// <summary>Null only when every part is missing, so a statement that left a section blank
    /// shows a gap rather than a zero.</summary>
    private static decimal? Sum(params decimal?[] parts) =>
        parts.All(p => p is null) ? null : parts.Sum(p => p ?? 0m);

    /// <summary>
    /// What still stops an audited year being verified: the figures the analysis needs, and the
    /// evidence that a licensed auditor signed the accounts. Empty when it can be verified.
    /// </summary>
    public IReadOnlyList<string> AuditedAccountsGaps()
    {
        if (!IsAuditedAccounts)
            return [];
        var gaps = new List<string>();
        if (SourceDocumentId is null) gaps.Add("the audited accounts PDF the figures came from");
        if (Revenue is null) gaps.Add("turnover");
        if (ProfitAfterTax is null) gaps.Add("profit after tax");
        if (TotalCurrentAssets is null || TotalNonCurrentAssets is null) gaps.Add("total assets");
        if (TotalCurrentLiabilities is null || TotalNonCurrentLiabilities is null) gaps.Add("total liabilities");
        if (string.IsNullOrWhiteSpace(AuditorFirm)) gaps.Add("the audit firm");
        if (string.IsNullOrWhiteSpace(AuditorFrcNumber)) gaps.Add("the auditor's FRC number");
        if (string.IsNullOrWhiteSpace(AuditOpinion)) gaps.Add("the audit opinion");
        if (!AuditorSignatureSeen) gaps.Add("confirmation that the auditor's signature and stamp are on the accounts");
        return gaps;
    }

    public Result SetYearMeta(int financialYear, string? yearEndDate, RhshfFinancialYearType yearType, string currency)
    {
        if (Status is RhshfFinancialStatementStatus.Verified)
            return Result.Failure("A verified statement cannot be edited. Revert it to draft first.");
        if (financialYear < 2000 || financialYear > DateTime.UtcNow.Year + 1)
            return Result.Failure("Invalid financial year.");

        FinancialYear = financialYear;
        YearEndDate = yearEndDate;
        YearType = yearType;
        Currency = string.IsNullOrWhiteSpace(currency) ? Currency : currency;
        return Result.Success();
    }

    public Result Submit()
    {
        if (Status != RhshfFinancialStatementStatus.Draft)
            return Result.Failure("Only a draft statement can be submitted for review.");
        if (Revenue is null)
            return Result.Failure("Revenue is required before submitting a statement.");
        Status = RhshfFinancialStatementStatus.PendingReview;
        return Result.Success();
    }

    public Result Verify(Guid verifiedByUserId, string? notes)
    {
        if (Status is not (RhshfFinancialStatementStatus.PendingReview or RhshfFinancialStatementStatus.Draft))
            return Result.Failure("Only a draft or pending statement can be verified.");
        if (AuditedAccountsGaps() is { Count: > 0 } gaps)
            return Result.Failure($"Before verifying {FinancialYear}, enter {string.Join(", ", gaps)}.");
        Status = RhshfFinancialStatementStatus.Verified;
        VerifiedByUserId = verifiedByUserId;
        VerifiedAt = DateTime.UtcNow;
        VerificationNotes = notes;
        RejectionReason = null;
        return Result.Success();
    }

    public Result Reject(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("A rejection reason is required.");
        if (Status == RhshfFinancialStatementStatus.Verified)
            return Result.Failure("A verified statement cannot be rejected. Revert it to draft first.");
        Status = RhshfFinancialStatementStatus.Rejected;
        RejectionReason = reason;
        return Result.Success();
    }

    public Result RevertToDraft()
    {
        Status = RhshfFinancialStatementStatus.Draft;
        VerifiedByUserId = null;
        VerifiedAt = null;
        RejectionReason = null;
        return Result.Success();
    }
}

/// <summary>What a Credit Officer keys in from one year of the FAC's audited accounts PDF.</summary>
public record RhshfAuditedAccountsFigures(
    Guid? SourceDocumentId,
    decimal? Turnover, decimal? ProfitBeforeTax, decimal? ProfitAfterTax, decimal? FinanceCost,
    decimal? CurrentAssets, decimal? Inventory, decimal? NonCurrentAssets,
    decimal? CurrentLiabilities, decimal? NonCurrentLiabilities,
    decimal? BankBorrowings, decimal? LeaseLiabilities, decimal? DirectorsLoans, bool DirectorsLoansSubordinated,
    decimal? PaidUpCapital, decimal? EquityPerAccounts,
    string? AuditorFirm, string? AuditorPartner, string? AuditorFrcNumber, string? AuditDate, string? AuditOpinion,
    bool AuditorSignatureSeen);

/// <summary>Carrier for the full set of line items — keeps Create/SetFigures from needing a 70-argument
/// signature. All nullable; absent means not reported.</summary>
public record RhshfFinancialStatementFigures(
    decimal? Revenue, decimal? OtherOperatingIncome, decimal? CostOfSales, decimal? SellingExpenses,
    decimal? AdministrativeExpenses, decimal? DepreciationAmortization, decimal? OtherOperatingExpenses,
    decimal? InterestIncome, decimal? InterestExpense, decimal? OtherFinanceCosts, decimal? IncomeTaxExpense,
    decimal? DividendsDeclared,
    decimal? CashAndCashEquivalents, decimal? TradeReceivables, decimal? Inventory, decimal? PrepaidExpenses,
    decimal? OtherCurrentAssets, decimal? PropertyPlantEquipment, decimal? IntangibleAssets,
    decimal? LongTermInvestments, decimal? DeferredTaxAssets, decimal? OtherNonCurrentAssets,
    decimal? TradePayables, decimal? ShortTermBorrowings, decimal? CurrentPortionLongTermDebt,
    decimal? AccruedExpenses, decimal? TaxPayable, decimal? OtherCurrentLiabilities, decimal? LongTermDebt,
    decimal? DeferredTaxLiabilities, decimal? Provisions, decimal? OtherNonCurrentLiabilities,
    decimal? ShareCapital, decimal? SharePremium, decimal? RetainedEarnings, decimal? OtherReserves,
    decimal? CfProfitBeforeTax, decimal? CfDepreciationAmortization, decimal? CfInterestExpenseAddBack,
    decimal? CfChangesInWorkingCapital, decimal? CfTaxPaid, decimal? CfOtherOperatingAdjustments,
    decimal? CfPurchaseOfPpe, decimal? CfSaleOfPpe, decimal? CfPurchaseOfInvestments, decimal? CfSaleOfInvestments,
    decimal? CfInterestReceived, decimal? CfDividendsReceived, decimal? CfOtherInvestingActivities,
    decimal? CfProceedsFromBorrowings, decimal? CfRepaymentOfBorrowings, decimal? CfInterestPaid,
    decimal? CfDividendsPaid, decimal? CfProceedsFromShareIssue, decimal? CfOtherFinancingActivities,
    decimal? CfOpeningCashBalance,
    string? AuditorName, string? AuditorFirm, string? AuditDate, string? AuditOpinion);
