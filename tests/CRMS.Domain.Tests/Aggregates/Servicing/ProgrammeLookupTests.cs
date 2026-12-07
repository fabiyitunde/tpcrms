using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Tests.Aggregates.Servicing;

/// <summary>
/// CRMS-LR-013 (CRMSQA#17 follow-up): posting account mappings, approval matrix rules and acting-assignment scopes
/// are matched to a facility's programme the one way the switches are: its specific programme code if one is
/// configured (RH-SHF-DRY-2026), then its canonical code (RHSHF), then all programmes.
/// </summary>
public class ProgrammeLookupTests
{
    private const string DryProgramme = "RH-SHF-DRY-2026";

    [Fact]
    public void The_lookup_chain_is_the_specific_code_then_the_canonical_code()
    {
        Assert.Equal([DryProgramme, SwitchProgrammes.Rhshf], SwitchProgrammes.LookupChain(DryProgramme));
        Assert.Equal([DryProgramme, SwitchProgrammes.Rhshf], SwitchProgrammes.LookupChain("  rh-shf-dry-2026 "));
        // A mere spelling of a generic programme is that programme, not a specific one.
        Assert.Equal([SwitchProgrammes.Rhshf], SwitchProgrammes.LookupChain("RH-SHF"));
        Assert.Equal([SwitchProgrammes.Namp], SwitchProgrammes.LookupChain("namp"));
        Assert.Equal([SwitchProgrammes.Corporate], SwitchProgrammes.LookupChain("Corporate"));
        Assert.Empty(SwitchProgrammes.LookupChain(null));
        Assert.Empty(SwitchProgrammes.LookupChain("  "));
    }

    [Fact]
    public void A_setting_for_the_family_covers_a_specific_programme_but_another_specific_programme_does_not()
    {
        Assert.True(SwitchProgrammes.Covers(DryProgramme, DryProgramme));
        Assert.True(SwitchProgrammes.Covers("RHSHF", DryProgramme));
        Assert.True(SwitchProgrammes.Covers("rh-shf", DryProgramme));
        Assert.False(SwitchProgrammes.Covers("RH-SHF-DRY-2025", DryProgramme));
        Assert.False(SwitchProgrammes.Covers("NAMP", DryProgramme));
        // The family's code does not stand for one specific programme of it.
        Assert.False(SwitchProgrammes.Covers(DryProgramme, "RHSHF"));
        Assert.Equal(0, SwitchProgrammes.Rank(DryProgramme, SwitchProgrammes.LookupChain(DryProgramme)));
        Assert.Equal(1, SwitchProgrammes.Rank("RHSHF", SwitchProgrammes.LookupChain(DryProgramme)));
        Assert.Null(SwitchProgrammes.Rank(null, SwitchProgrammes.LookupChain(DryProgramme)));
    }

    [Fact]
    public void A_posting_account_mapping_is_keyed_as_the_chain_looks_it_up()
    {
        Assert.Equal(DryProgramme, PostingAccountMapping.ProgrammeKey(" rh-shf-dry-2026"));
        Assert.Equal(SwitchProgrammes.Rhshf, PostingAccountMapping.ProgrammeKey("RH-SHF"));
        Assert.Equal(PostingAccountMapping.AllProgrammes, PostingAccountMapping.ProgrammeKey(null));
    }

    private static ApprovalMatrixVersion Matrix(params ApprovalMatrixRule[] extra)
    {
        var rules = ApprovalMatrixVersion.StartingRules().Where(r => r.Action != ApprovalActionType.GrainOffset).ToList();
        rules.Add(new ApprovalMatrixRule(ApprovalActionType.GrainOffset, null, 0m, null,
            [ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker]));
        rules.AddRange(extra);
        var v = ApprovalMatrixVersion.Propose(2, rules, DateTime.UtcNow, "Programme rules", Guid.NewGuid(), "Ade", [Roles.SystemAdmin]);
        Assert.True(v.IsSuccess, v.Error);
        return v.Value;
    }

    private static readonly ApprovalMatrixRule FamilyRule = new(ApprovalActionType.GrainOffset, "RHSHF", 0m, null,
        [ApprovalStage.InternalControlMaker, ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker]);

    private static readonly ApprovalMatrixRule DryRule = new(ApprovalActionType.GrainOffset, DryProgramme, 0m, null, ApprovalRoles.AllStages);

    [Fact]
    public void The_approval_matrix_uses_the_specific_programme_rule_first()
    {
        var m = Matrix(FamilyRule, DryRule);

        Assert.Equal(4, m.Find(ApprovalActionType.GrainOffset, DryProgramme, 100m)!.Stages.Count);
        Assert.Equal(3, m.Find(ApprovalActionType.GrainOffset, "RH-SHF-DRY-2025", 100m)!.Stages.Count);
        Assert.Equal(3, m.Find(ApprovalActionType.GrainOffset, "RHSHF", 100m)!.Stages.Count);
        Assert.Equal(2, m.Find(ApprovalActionType.GrainOffset, "NAMP", 100m)!.Stages.Count);
    }

    [Fact]
    public void The_approval_matrix_falls_back_to_the_canonical_programme_then_to_all_programmes()
    {
        Assert.Equal(3, Matrix(FamilyRule).Find(ApprovalActionType.GrainOffset, DryProgramme, 100m)!.Stages.Count);
        Assert.Equal(2, Matrix().Find(ApprovalActionType.GrainOffset, DryProgramme, 100m)!.Stages.Count);
    }

    private static ApprovalDelegation Delegation(string? scope)
    {
        var away = Guid.NewGuid();
        var d = ApprovalDelegation.Request(away, "Funmi", [Roles.FinancialControlChecker], Guid.NewGuid(), "Gbenga",
            Roles.FinancialControlChecker, scope, DateTime.UtcNow, DateTime.UtcNow.AddDays(5), "Annual leave",
            Guid.NewGuid(), "Ade", [Roles.SystemAdmin], DateTime.UtcNow);
        Assert.True(d.IsSuccess, d.Error);
        return d.Value;
    }

    [Fact]
    public void An_acting_assignment_for_the_family_covers_the_specific_programme()
    {
        Assert.True(Delegation("RHSHF").CoversProgramme(DryProgramme));
        Assert.True(Delegation("RH-SHF").CoversProgramme(DryProgramme));
        Assert.True(Delegation(DryProgramme).CoversProgramme(DryProgramme));
        Assert.True(Delegation(null).CoversProgramme(DryProgramme));
        Assert.False(Delegation("RH-SHF-DRY-2025").CoversProgramme(DryProgramme));
        Assert.False(Delegation("NAMP").CoversProgramme(DryProgramme));
    }
}
