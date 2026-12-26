using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// The MCC credit paper for one review cycle of an RH-SHF case. The Credit Officer prepares it at
/// appraisal, starting from a draft the CRMS prefills, and edits any of it. It is frozen when the case
/// leaves appraisal, and the frozen paper is what Legal, Risk, the committee and the Final Approver read.
/// <para>
/// Its own aggregate and table, not a child of <see cref="RhshfCreditProfile"/>: the profile already
/// loads 13 collections, the paper is one large document read on its own, and a separate root needs no
/// place in the DbContext's Modified-to-Added block.
/// </para>
/// </summary>
public class RhshfCreditPaper : AggregateRoot
{
    public Guid RhshfCreditProfileId { get; private set; }
    public int CycleNumber { get; private set; }
    /// <summary>1 for the case's first paper; each later cycle's paper is the next number.</summary>
    public int Version { get; private set; }
    public RhshfCreditPaperStatus Status { get; private set; }
    public string ContentJson { get; private set; } = string.Empty;

    /// <summary>Goes up on every save. A save must name the revision it was made from, so an editor
    /// open in two windows cannot overwrite the other without noticing.</summary>
    public int Revision { get; private set; }

    public Guid PreparedByUserId { get; private set; }
    public Guid LastEditedByUserId { get; private set; }
    public DateTime LastEditedAt { get; private set; }
    public Guid? FrozenByUserId { get; private set; }
    public DateTime? FrozenAt { get; private set; }

    protected RhshfCreditPaper() { }

    public static Result<RhshfCreditPaper> Start(
        Guid rhshfCreditProfileId, int cycleNumber, int version, Guid preparedByUserId, RhshfCreditPaperContent content)
    {
        if (preparedByUserId == Guid.Empty)
            return Result.Failure<RhshfCreditPaper>("The preparing officer is required.");
        if (version < 1)
            return Result.Failure<RhshfCreditPaper>("The version must be 1 or more.");
        if (Validate(content) is { } problem)
            return Result.Failure<RhshfCreditPaper>(problem);

        var now = DateTime.UtcNow;
        return Result.Success(new RhshfCreditPaper
        {
            RhshfCreditProfileId = rhshfCreditProfileId,
            CycleNumber = cycleNumber,
            Version = version,
            Status = RhshfCreditPaperStatus.Draft,
            ContentJson = content.ToJson(),
            Revision = 1,
            PreparedByUserId = preparedByUserId,
            LastEditedByUserId = preparedByUserId,
            LastEditedAt = now,
        });
    }

    public RhshfCreditPaperContent Content() => RhshfCreditPaperContent.FromJson(ContentJson);

    public Result Save(Guid userId, RhshfCreditPaperContent content, int expectedRevision)
    {
        if (userId == Guid.Empty)
            return Result.Failure("The editing officer is required.");
        if (Status != RhshfCreditPaperStatus.Draft)
            return Result.Failure("This credit paper is frozen and can no longer be edited.");
        if (expectedRevision != Revision)
            return Result.Failure(
                "The credit paper was saved from another window since you opened it. Reload it to see those changes before saving.");
        if (Validate(content) is { } problem)
            return Result.Failure(problem);

        ContentJson = content.ToJson();
        Revision++;
        LastEditedByUserId = userId;
        LastEditedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Freezes the paper as the case leaves appraisal, whichever way it goes. From then on it is
    /// the record the later stages read; a new cycle starts a new paper rather than reopening this one.</summary>
    public Result Freeze(Guid userId)
    {
        if (userId == Guid.Empty)
            return Result.Failure("The officer freezing the paper is required.");
        if (Status != RhshfCreditPaperStatus.Draft)
            return Result.Failure("This credit paper is already frozen.");

        Status = RhshfCreditPaperStatus.Frozen;
        FrozenByUserId = userId;
        FrozenAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Why the case cannot proceed on this paper, or null when it can: every figure the CRMS
    /// filled must agree with the case as it now stands, or have been kept knowingly by the officer.</summary>
    /// <param name="paper">The current cycle's paper, if started.</param>
    /// <param name="fresh">The paper as the CRMS would fill it now. Null when the case could not be read.</param>
    /// <param name="termsError">Why core banking could not give the loan's terms, when it could not. As
    /// with the appraisal's own check, an outage does not stop the case: the terms the paper took from core
    /// banking when it was filled stand, and everything else is still checked. A paper filled during an
    /// outage has no terms to stand on, so it waits for core banking.</param>
    public static string? ProceedProblem(RhshfCreditPaper? paper, RhshfCreditPaperContent? fresh, string? termsError)
    {
        if (paper is null)
            return "Prepare the credit paper on the Credit Paper tab before proceeding.";
        if (paper.Status != RhshfCreditPaperStatus.Draft)
            return null;
        if (fresh is null)
            return "The case could not be read to check the credit paper against it. Try again.";

        var content = paper.Content();
        if (termsError is not null && !HasCoreBankingTerms(content))
            return $"The credit paper has no loan terms from core banking, and core banking cannot be reached ({termsError}). "
                + "Try again shortly, then refresh Facility Terms and Conditions on the Credit Paper tab.";

        var flags = RhshfCreditPaperComparer.Compare(content, fresh);
        if (termsError is not null)
            flags = flags.Where(f => !FromCoreBankingTerms(f)).ToList();
        if (flags.Count == 0)
            return null;

        var sections = flags.Select(f => f.SectionKey).Distinct().Select(RhshfCreditPaperSections.TitleOf).ToList();
        return $"The case has changed since the credit paper was filled: {flags.Count} item{(flags.Count == 1 ? "" : "s")} in "
            + $"{string.Join(", ", sections)}. On the Credit Paper tab, refresh each flagged section or keep the paper's values, "
            + "save, then proceed.";
    }

    // The cells the prefill fills from core banking's loan terms (RhshfCreditPaperPrefill); the repayment
    // schedule section is worked out from them entirely.
    private static readonly HashSet<string> CoreBankingTermKeys = ["terms/tenor", "terms/rate", "terms/fees", "terms/early"];

    private static bool FromCoreBankingTerms(RhshfPaperStaleFlag flag) =>
        flag.SectionKey == RhshfCreditPaperSections.Schedule
        || (flag.SourceKey is not null && CoreBankingTermKeys.Contains(flag.SourceKey))
        || (flag.SectionKey == RhshfCreditPaperSections.Terms && flag.Kind == RhshfPaperStaleKind.StarterText);

    // The rate is only filled when core banking gave the terms.
    private static bool HasCoreBankingTerms(RhshfCreditPaperContent content) =>
        content.Section(RhshfCreditPaperSections.Terms)?.Tables.SelectMany(t => t.Rows).SelectMany(r => r.Cells)
            .Any(c => c.SourceKey == "terms/rate" && !string.IsNullOrWhiteSpace(c.Prefilled)) == true;

    /// <summary>The CRMS's fixed sections must all stay, once each, in the catalogue's order; the officer
    /// may hide one, and add sections of their own.</summary>
    private static string? Validate(RhshfCreditPaperContent content)
    {
        if (content.SchemaVersion != RhshfCreditPaperContent.CurrentSchema)
            return $"Unknown credit paper format (version {content.SchemaVersion}).";

        var keys = content.Sections.Select(s => s.Key).ToList();
        if (keys.Any(string.IsNullOrWhiteSpace))
            return "Every section needs a key.";
        if (keys.Distinct().Count() != keys.Count)
            return "A section appears twice in the credit paper.";
        if (content.Sections.Any(s => string.IsNullOrWhiteSpace(s.Title)))
            return "Every section needs a title.";

        var fixedKeys = content.Sections.Where(s => !s.IsCustom).Select(s => s.Key).ToList();
        if (!fixedKeys.SequenceEqual(RhshfCreditPaperSections.All.Select(s => s.Key)))
            return "The credit paper's standard sections must all be present, in their standard order.";

        return null;
    }
}

public enum RhshfCreditPaperStatus
{
    Draft,
    Frozen,
}

/// <summary>The paper's standard sections, in order: the Tallstone layout with the bank calculator's
/// financial section (decided 2026-12-21).</summary>
public static class RhshfCreditPaperSections
{
    public sealed record Definition(string Key, string Title);

    public const string Cover = "cover";
    public const string Summary = "summary";
    public const string Company = "company";
    public const string Shareholding = "shareholding";
    public const string Management = "management";
    public const string Promoter = "promoter";
    public const string Bureau = "bureau";
    public const string Relationship = "relationship";
    public const string Terms = "terms";
    public const string Collateral = "collateral";
    public const string BankStatement = "bankstatement";
    public const string Accounts = "accounts";
    public const string AccountsComment = "accountscomment";
    public const string Project = "project";
    public const string Suppliers = "suppliers";
    public const string Jobs = "jobs";
    public const string Eop = "eop";
    public const string Revenue = "revenue";
    public const string Schedule = "schedule";
    public const string CashFlow = "cashflow";
    public const string ProfitAndLoss = "pnl";
    public const string Viability = "viability";
    public const string Sensitivity = "sensitivity";
    public const string Concerns = "concerns";
    public const string Risks = "risks";
    public const string Environment = "environment";
    public const string Justification = "justification";
    public const string Recommendation = "recommendation";
    public const string Conditions = "conditions";
    public const string SignOff = "signoff";

    public static readonly IReadOnlyList<Definition> All =
    [
        new(Cover, "Cover"),
        new(Summary, "Executive Summary"),
        new(Company, "Company Information"),
        new(Shareholding, "Shareholding Structure"),
        new(Management, "Management Profile"),
        new(Promoter, "Chief Promoter"),
        new(Bureau, "Credit Bureau Search"),
        new(Relationship, "Existing Relationship with BOA"),
        new(Terms, "Facility Terms and Conditions"),
        new(Collateral, "Collateral and Guarantees"),
        new(BankStatement, "Bank Statement Summary"),
        new(Accounts, "Audited Financial Statements"),
        new(AccountsComment, "Comments on Audited Financials"),
        new(Project, "The Project"),
        new(Suppliers, "Input Suppliers and Off-take"),
        new(Jobs, "Jobs Created"),
        new(Eop, "Economics of Production and Financing Plan"),
        new(Revenue, "Projected Revenue"),
        new(Schedule, "Repayment Schedule"),
        new(CashFlow, "Cash Flow Projection"),
        new(ProfitAndLoss, "Projected Profit and Loss"),
        new(Viability, "Viability and Risk Acceptance Criteria"),
        new(Sensitivity, "Sensitivity Analysis"),
        new(Concerns, "Key Credit Concerns"),
        new(Risks, "Risks and Mitigants"),
        new(Environment, "Environmental Impact"),
        new(Justification, "Benefits and Justification"),
        new(Recommendation, "Recommendation and Proposed Terms"),
        new(Conditions, "Conditions Precedent to Drawdown"),
        new(SignOff, "Sign-off and Approvals"),
    ];

    public static string TitleOf(string key) => All.FirstOrDefault(d => d.Key == key)?.Title ?? key;
}
