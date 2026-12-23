using CRMS.Application.Common;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Interfaces;
using S = CRMS.Domain.Aggregates.Rhshf.RhshfCreditPaperSections;

namespace CRMS.Application.Rhshf.Services;

/// <summary>Everything the printed credit paper needs: the paper as saved, and the sign-off block
/// filled from the people recorded on the case.</summary>
public sealed record RhshfCreditPaperPrint(
    string BankName,
    string Reference,
    string CompanyName,
    int Version,
    int CycleNumber,
    RhshfCreditPaperStatus Status,
    DateTime? FrozenAt,
    RhshfCreditPaperContent Content,
    RhshfCreditPaperSignOff SignOff,
    string GeneratedBy,
    DateTime GeneratedAt);

/// <param name="Name">Null for a stage the case has not reached, which prints as a blank line.</param>
public sealed record RhshfSignOffLine(string Role, string? Name, DateTime? At, string? Detail);

public sealed record RhshfSignOffVote(string Name, string Vote, DateTime At, string? Comment);

/// <param name="ShowMinister">Whether to print the Hon. Minister's signature line: the loan is at or
/// above the admin's threshold, which is 0 (always) until BOA gives one.</param>
public sealed record RhshfCreditPaperSignOff(
    IReadOnlyList<RhshfSignOffLine> Lines,
    string? CommitteeTier,
    IReadOnlyList<RhshfSignOffVote> Votes,
    bool ShowMinister);

/// <summary>Builds the sign-off block for one cycle's paper from what the case has recorded. Pure.</summary>
public static class RhshfCreditPaperSignOffBuilder
{
    public static RhshfCreditPaperSignOff Build(
        int cycle,
        string preparedByName,
        RhshfCreditPaperContent content,
        RhshfCaseWorkspaceDto workspace,
        IReadOnlyList<RhshfLegalClearanceDto> legal,
        RhshfCommitteeReviewDto? committee,
        decimal ministerThreshold)
    {
        var appraisal = workspace.Appraisals.Where(a => a.CycleNumber == cycle).MaxBy(a => a.AppraisedAt);
        var clearance = legal.Where(l => l.CycleNumber == cycle).MaxBy(l => l.ClearedAt);
        var risk = workspace.RiskReviews.Where(r => r.CycleNumber == cycle).MaxBy(r => r.ReviewedAt);
        var ratification = workspace.Ratifications.Where(r => r.CycleNumber == cycle).MaxBy(r => r.RatifiedAt);
        var review = committee?.CycleNumber == cycle ? committee : null;
        var tier = string.IsNullOrWhiteSpace(workspace.CommitteeTier) ? review?.Tier.ToString() : workspace.CommitteeTier;

        // There is no CRMS role for the supervisor: the officer types the name on the cover.
        var supervisor = FactValue(content, S.Cover, "Supervised by");

        var lines = new List<RhshfSignOffLine>
        {
            new("Prepared by (Credit Officer)", appraisal?.CreditOfficerName ?? preparedByName, appraisal?.AppraisedAt, null),
            new("Supervised by", supervisor, null, null),
            new("Legal clearance (Legal Officer)", clearance?.LegalOfficerName, clearance?.ClearedAt, clearance?.Outcome.ToString()),
            new("Reviewed by (Risk Officer)", risk?.RiskOfficerName, risk?.ReviewedAt, risk?.Outcome.ToString()),
            new($"Committee decision{(tier is null ? "" : $" ({tier})")}",
                review?.FinalDecision?.ToString(), review?.FinalDecision is null ? null : review.Votes.Select(v => (DateTime?)v.VotedAt).Max(), null),
            new("Ratified by (Final Approver)", ratification?.FinalApproverName, ratification?.RatifiedAt,
                ratification is null ? null
                : ratification.ApprovedAmount is { } approved ? $"{ratification.Outcome}, {workspace.Currency} {approved:N2}"
                : ratification.Outcome.ToString()),
        };

        var votes = review?.Votes.OrderBy(v => v.VotedAt)
            .Select(v => new RhshfSignOffVote(v.UserName, v.Vote.ToString(), v.VotedAt, v.Comment)).ToList() ?? [];

        var amount = ratification?.ApprovedAmount ?? workspace.ApprovedAmount ?? workspace.AmountUnderReview;
        return new RhshfCreditPaperSignOff(lines, tier, votes, amount >= ministerThreshold);
    }

    /// <summary>The text beside a label in one of a section's item/details tables, or null when blank.</summary>
    public static string? FactValue(RhshfCreditPaperContent content, string sectionKey, string label)
    {
        var row = content.Section(sectionKey)?.Tables.SelectMany(t => t.Rows)
            .FirstOrDefault(r => r.Cells.Count > 1 && string.Equals(r.Cells[0].Text?.Trim(), label, StringComparison.OrdinalIgnoreCase));
        var text = row?.Cells[1].Text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

/// <summary>
/// Loads a credit paper and the sign-off it prints with. Sequential: the handlers share one scoped
/// DbContext.
/// </summary>
public class RhshfCreditPaperPrintLoader
{
    private readonly IRhshfCreditProfileRepository _profiles;
    private readonly IRhshfCreditPaperRepository _papers;
    private readonly IRhshfAppraisalThresholdsRepository _thresholds;
    private readonly IUserNameResolver _names;
    private readonly GetRhshfCaseWorkspaceHandler _workspace;
    private readonly GetRhshfLegalClearanceHistoryHandler _legal;
    private readonly GetRhshfCommitteeReviewHandler _committee;

    public RhshfCreditPaperPrintLoader(
        IRhshfCreditProfileRepository profiles, IRhshfCreditPaperRepository papers,
        IRhshfAppraisalThresholdsRepository thresholds, IUserNameResolver names,
        GetRhshfCaseWorkspaceHandler workspace, GetRhshfLegalClearanceHistoryHandler legal,
        GetRhshfCommitteeReviewHandler committee)
    {
        _profiles = profiles;
        _papers = papers;
        _thresholds = thresholds;
        _names = names;
        _workspace = workspace;
        _legal = legal;
        _committee = committee;
    }

    /// <param name="paperId">The paper to print. Null prints the current cycle's paper.</param>
    /// <param name="frozenOnly">Only a frozen paper, the latest one (the Loan Pack's choice).</param>
    public async Task<RhshfCreditPaperPrint?> LoadAsync(
        string reference, Guid? paperId, bool frozenOnly, string generatedBy, string bankName, CancellationToken ct = default)
    {
        var profile = await _profiles.GetByReferenceAsync(reference, ct);
        if (profile is null) return null;

        var all = await _papers.GetByProfileAsync(profile.Id, ct);
        var paper = paperId is { } id ? all.FirstOrDefault(p => p.Id == id)
            : frozenOnly ? all.Where(p => p.Status == RhshfCreditPaperStatus.Frozen).MaxBy(p => p.CycleNumber)
            : all.FirstOrDefault(p => p.CycleNumber == profile.CurrentCycleNumber);
        if (paper is null) return null;

        var workspace = (await _workspace.Handle(new GetRhshfCaseWorkspaceQuery(reference), ct)).Data;
        if (workspace is null) return null;
        var legal = (await _legal.Handle(new GetRhshfLegalClearanceHistoryQuery(reference), ct)).Data ?? [];
        var committee = (await _committee.Handle(new GetRhshfCommitteeReviewQuery(reference), ct)).Data;
        var threshold = (await _thresholds.GetActiveAsync(ct))?.MinisterApprovalThresholdOrDefault ?? 0m;
        var preparedBy = (await _names.ResolveManyAsync([paper.PreparedByUserId], ct))
            .GetValueOrDefault(paper.PreparedByUserId) ?? "—";

        var content = paper.Content();
        return new RhshfCreditPaperPrint(
            bankName, reference, workspace.CompanyName, paper.Version, paper.CycleNumber, paper.Status, paper.FrozenAt,
            content,
            RhshfCreditPaperSignOffBuilder.Build(paper.CycleNumber, preparedBy, content, workspace, legal, committee, threshold),
            generatedBy, DateTime.UtcNow);
    }
}
