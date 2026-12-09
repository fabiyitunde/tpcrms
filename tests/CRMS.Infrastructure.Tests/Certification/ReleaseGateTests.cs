using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Certification;

/// <summary>
/// The release gates G1 to G8 as records (CRMS-LR-020 §3 to §10, GATE-G1 to GATE-G8): opened with the issue's criteria,
/// assessed on evidence, and signed by two or more people through the LR-012 approval engine; G8 last, with BOA's six
/// stakeholders recorded. Part of the FinancialActivationGate suite.
/// </summary>
public class ReleaseGateTests
{
    [Fact]
    public async Task GATE_G1_to_G8_are_opened_once_per_programme_and_environment_with_the_issues_criteria()
    {
        var h = await CertificationHarness.StartAsync();
        await h.OpenAsync();
        await h.OpenAsync(); // opening again adds nothing

        await using var db = h.Ctx();
        var gates = await db.ReleaseGates.Include(g => g.Criteria).AsNoTracking().ToListAsync();
        Assert.Equal(8, gates.Count);
        Assert.All(gates, g => Assert.Equal(ReleaseGateStatus.Open, g.Status));
        foreach (var def in ReleaseGateCatalogue.All)
        {
            var g = Assert.Single(gates, x => x.Code == def.Code);
            Assert.Equal(def.Criteria.Select(c => c.Key), g.Criteria.OrderBy(c => c.Order).Select(c => c.Key));
            Assert.Equal($"GATE-{def.Code}-RHSHF-UAT", g.Reference);
        }
        // G2 carries every calculation case and invariant the issue lists; G3 every concurrency case.
        Assert.Equal(21, ReleaseGateCatalogue.Of(ReleaseGateCode.G2).Criteria.Count);
        Assert.Equal(19, ReleaseGateCatalogue.Of(ReleaseGateCode.G3).Criteria.Count);
    }

    [Fact]
    public async Task GATE_a_criterion_is_met_only_on_evidence_and_not_applicable_only_with_a_reason()
    {
        var h = await CertificationHarness.StartAsync();
        await h.OpenAsync();
        var g = await h.GateAsync(ReleaseGateCode.G1);
        await using var db = h.Ctx();
        var svc = h.Gates(db);

        var noEvidence = await svc.AssessAsync(g.Id, "G1-01", ReleaseCriterionStatus.Met, null, null, CertificationHarness.Maker, "Remi Risk");
        Assert.False(noEvidence.IsSuccess);
        Assert.Contains("evidence", noEvidence.Error);
        var noReason = await svc.AssessAsync(g.Id, "G1-02", ReleaseCriterionStatus.NotApplicable, null, " ", CertificationHarness.Maker, "Remi Risk");
        Assert.False(noReason.IsSuccess);
        var outsider = await svc.AssessAsync(g.Id, "G1-01", ReleaseCriterionStatus.Met, "EV-1", null, ApprovalHarness.Outsider, "Someone");
        Assert.False(outsider.IsSuccess);

        Assert.True((await svc.AssessAsync(g.Id, "G1-01", ReleaseCriterionStatus.Met, "EV-2, EV-1;EV-2", null, CertificationHarness.Maker, "Remi Risk")).IsSuccess);
        var c = (await h.GateAsync(ReleaseGateCode.G1)).Criteria.Single(x => x.Key == "G1-01");
        Assert.Equal("EV-1, EV-2", c.EvidenceReferences);
    }

    [Fact]
    public async Task GATE_G1_is_signed_by_the_IC_and_FC_checkers_through_the_approval_engine_and_the_approval_is_used_once()
    {
        var h = await CertificationHarness.StartAsync();
        await h.OpenAsync();
        var g = await h.SignAsync(ReleaseGateCode.G1);

        Assert.Equal(ReleaseGateStatus.Signed, g.Status);
        Assert.Equal(g.SubmittedFingerprint, g.SignedFingerprint);
        Assert.Contains("IC checker: Ifa IC Checker", g.SignedBy);
        Assert.Contains("FC checker: Funmi FC Checker", g.SignedBy);
        var approval = await h.Approvals.ReadAsync(g.ApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.ReleaseGateSignOff, approval.ActionType);
        Assert.Equal([ApprovalStage.InternalControlChecker, ApprovalStage.FinancialControlChecker], approval.RequiredStages);
        Assert.Equal(0m, approval.Amount);
        Assert.Equal(g.Id, approval.FacilityId);
        Assert.Equal(g.ApprovalKey, approval.ExecutionClaimKey);
        Assert.Contains(g.Events, e => e.Action == "Signed");
    }

    [Fact]
    public async Task GATE_the_person_who_put_it_forward_an_administrator_or_one_person_twice_cannot_sign_it()
    {
        var h = await CertificationHarness.StartAsync();
        h.Approvals.Roles[CertificationHarness.Maker] = [Domain.Constants.Roles.RiskManager, Domain.Constants.Roles.InternalControlChecker];
        await h.OpenAsync();
        await h.AssessAllMetAsync(ReleaseGateCode.G1);
        var g = await h.GateAsync(ReleaseGateCode.G1);
        Assert.True((await h.PutForwardAsync(g.Id)).IsSuccess);
        var requestId = (await h.GateAsync(ReleaseGateCode.G1)).ApprovalRequestId!.Value;

        var self = await h.Approvals.DecideAsync(requestId, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Approve, CertificationHarness.Maker);
        Assert.False(self.IsSuccess);
        var admin = await h.Approvals.DecideAsync(requestId, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Approve, ApprovalHarness.Admin);
        Assert.False(admin.IsSuccess);

        Assert.True((await h.Approvals.DecideAsync(requestId, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Approve, ApprovalHarness.IcChecker)).IsSuccess);
        h.Approvals.Roles[ApprovalHarness.IcChecker] = [Domain.Constants.Roles.InternalControlChecker, Domain.Constants.Roles.FinancialControlChecker];
        var twice = await h.Approvals.DecideAsync(requestId, ApprovalStage.FinancialControlChecker, ApprovalDecisionOutcome.Approve, ApprovalHarness.IcChecker);
        Assert.False(twice.IsSuccess);

        var early = await h.RecordSignOffAsync(g.Id);
        Assert.False(early.IsSuccess);
        Assert.Equal(ReleaseGateStatus.AwaitingSignOff, (await h.GateAsync(ReleaseGateCode.G1)).Status);
    }

    [Fact]
    public async Task GATE_changed_after_it_was_put_forward_goes_back_to_open_and_the_old_sign_off_is_never_recorded()
    {
        var h = await CertificationHarness.StartAsync();
        await h.OpenAsync();
        await h.AssessAllMetAsync(ReleaseGateCode.G2);
        var g = await h.GateAsync(ReleaseGateCode.G2);
        Assert.True((await h.PutForwardAsync(g.Id)).IsSuccess);
        var requestId = (await h.GateAsync(ReleaseGateCode.G2)).ApprovalRequestId!.Value;

        await using (var db = h.Ctx())
            Assert.True((await h.Gates(db).AssessAsync(g.Id, "G2-01", ReleaseCriterionStatus.Met, "EV-OTHER", null, CertificationHarness.Maker, "Remi Risk")).IsSuccess);
        Assert.Equal(ReleaseGateStatus.Open, (await h.GateAsync(ReleaseGateCode.G2)).Status);
        await h.Approvals.ApproveAllAsync(requestId);

        var recorded = await h.RecordSignOffAsync(g.Id);
        Assert.False(recorded.IsSuccess);
        Assert.NotEqual(ReleaseGateStatus.Signed, (await h.GateAsync(ReleaseGateCode.G2)).Status);

        // Put forward afresh: a new attempt, a new approval request on the new content.
        Assert.True((await h.PutForwardAsync(g.Id)).IsSuccess);
        var again = await h.GateAsync(ReleaseGateCode.G2);
        Assert.Equal(2, again.SignOffAttempt);
        Assert.NotEqual(requestId, again.ApprovalRequestId);
    }

    [Fact]
    public async Task GATE_a_rejected_sign_off_returns_the_gate_to_open()
    {
        var h = await CertificationHarness.StartAsync();
        await h.OpenAsync();
        await h.AssessAllMetAsync(ReleaseGateCode.G7);
        var g = await h.GateAsync(ReleaseGateCode.G7);
        Assert.True((await h.PutForwardAsync(g.Id)).IsSuccess);
        var requestId = (await h.GateAsync(ReleaseGateCode.G7)).ApprovalRequestId!.Value;
        Assert.True((await h.Approvals.DecideAsync(requestId, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Reject, ApprovalHarness.IcChecker,
            comment: "Runbooks not tried")).IsSuccess);

        var r = await h.RecordSignOffAsync(g.Id);
        Assert.False(r.IsSuccess);
        Assert.Equal(ReleaseGateStatus.Open, (await h.GateAsync(ReleaseGateCode.G7)).Status);
    }

    [Fact]
    public async Task GATE_G8_comes_last_needs_the_six_BOA_stakeholders_and_is_signed_by_all_four_stages()
    {
        var h = await CertificationHarness.StartAsync();
        await h.OpenAsync();
        var g8 = await h.GateAsync(ReleaseGateCode.G8);
        foreach (var c in g8.Criteria)
        {
            await using var db = h.Ctx();
            await h.Gates(db).AssessAsync(g8.Id, c.Key, ReleaseCriterionStatus.Met, "EV-1", null, CertificationHarness.Maker, "Remi Risk");
        }
        var noSignatories = await h.PutForwardAsync(g8.Id);
        Assert.False(noSignatories.IsSuccess);

        await h.AssessAllMetAsync(ReleaseGateCode.G8);
        var earlyG8 = await h.PutForwardAsync(g8.Id);
        Assert.False(earlyG8.IsSuccess);
        Assert.Contains("G1", earlyG8.Error);

        foreach (var code in Enum.GetValues<ReleaseGateCode>().Where(c => c != ReleaseGateCode.G8))
            await h.SignAsync(code);
        var signed = await h.SignAsync(ReleaseGateCode.G8);

        Assert.Equal(ReleaseGateStatus.Signed, signed.Status);
        Assert.Equal(6, signed.CurrentSignatories().Count);
        var approval = await h.Approvals.ReadAsync(signed.ApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.ProductionActivationSignOff, approval.ActionType);
        Assert.Equal(ApprovalRoles.AllStages, approval.RequiredStages);
    }

    [Fact]
    public async Task GATE_a_signed_gate_is_changed_only_after_its_sign_off_is_revoked_with_a_reason()
    {
        var h = await CertificationHarness.StartAsync();
        await h.OpenAsync();
        var g = await h.SignAsync(ReleaseGateCode.G4);
        await using var db = h.Ctx();
        var svc = h.Gates(db);

        Assert.False((await svc.AssessAsync(g.Id, "G4-01", ReleaseCriterionStatus.NotMet, null, "Found a gap", CertificationHarness.Maker, "Remi Risk")).IsSuccess);
        Assert.False((await svc.RevokeAsync(g.Id, "", CertificationHarness.Maker, "Remi Risk")).IsSuccess);
        Assert.False((await svc.RevokeAsync(g.Id, "Gap", ApprovalHarness.FcMaker, "Femi")).IsSuccess);
        Assert.True((await svc.RevokeAsync(g.Id, "Missing GL found on TEST", CertificationHarness.Maker, "Remi Risk")).IsSuccess);
        var after = await h.GateAsync(ReleaseGateCode.G4);
        Assert.Equal(ReleaseGateStatus.Open, after.Status);
        Assert.Null(after.SignedFingerprint);
        Assert.Contains(after.Events, e => e.Action == "Revoked");
    }
}
