using CRMS.Application.Approvals;
using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Posting;

/// <summary>
/// CRMS-LR-013 (CRMSQA#17 follow-up): the posting account mapping a facility's posting uses, and the approval route
/// it needs, are found the way its switches are: the facility's specific programme code if configured (an RH-SHF
/// facility with ProgrammeCode RH-SHF-DRY-2026), then its canonical code (RHSHF), then all programmes.
/// </summary>
public class ProgrammeMappingTests
{
    private static async Task MapAsync(PostingHarness h, FinancialTransactionType type, string? programme, string description)
    {
        await using var db = h.Ctx();
        var proposed = await new ProposePostingAccountMappingHandler(new FinancialPostingRepository(db), h.Approvals.RoleRepo(), h.Clock)
            .Handle(new ProposePostingAccountMappingCommand(type, programme, "NGN", SimPaymentType.Cash.Id, null, null, null, description,
                PostingHarness.FcMaker, ApprovalHarness.Name(PostingHarness.FcMaker)));
        Assert.True(proposed.IsSuccess, proposed.Error);
        var decided = await h.DecideMappingAsync(proposed.Data!.Id, true, PostingHarness.FcChecker);
        Assert.True(decided.IsSuccess, decided.Error);
    }

    private static async Task<string?> MappingUsedAsync(PostingHarness h, Guid facilityId)
    {
        await using var db = h.Ctx();
        var facility = await db.CreditFacilities.AsNoTracking().SingleAsync(f => f.Id == facilityId);
        var mapping = await new FinancialPostingRepository(db).GetActiveMappingAsync(FinancialTransactionType.CashRepayment,
            ApprovalProgrammes.Of(facility));
        return mapping?.Description;
    }

    [Fact]
    public async Task An_RH_SHF_facility_uses_its_specific_programme_mapping_first()
    {
        var h = await PostingHarness.StartAsync(mappings: false);
        await MapAsync(h, FinancialTransactionType.CashRepayment, null, "All programmes");
        await MapAsync(h, FinancialTransactionType.CashRepayment, "RHSHF", "RH-SHF family");
        await MapAsync(h, FinancialTransactionType.CashRepayment, "RH-SHF-DRY-2026", "Dry season 2026");

        await using (var db = h.Ctx())
            Assert.Equal("RH-SHF-DRY-2026", (await db.CreditFacilities.SingleAsync(f => f.Id == h.FacilityId)).Programme);
        Assert.Equal("Dry season 2026", await MappingUsedAsync(h, h.FacilityId));
        Assert.Equal("All programmes", await MappingUsedAsync(h, h.OtherFacilityId));
    }

    [Fact]
    public async Task An_RH_SHF_facility_falls_back_to_the_canonical_programme_mapping_then_to_all_programmes()
    {
        var h = await PostingHarness.StartAsync(mappings: false);
        await MapAsync(h, FinancialTransactionType.CashRepayment, null, "All programmes");
        Assert.Equal("All programmes", await MappingUsedAsync(h, h.FacilityId));

        // Keyed as an administrator may spell it: the family's code, however written.
        await MapAsync(h, FinancialTransactionType.CashRepayment, "rh-shf", "RH-SHF family");
        Assert.Equal("RH-SHF family", await MappingUsedAsync(h, h.FacilityId));
        Assert.Equal("All programmes", await MappingUsedAsync(h, h.OtherFacilityId));
    }

    [Fact]
    public async Task Another_dry_season_mapping_is_never_used_for_this_one()
    {
        var h = await PostingHarness.StartAsync(mappings: false);
        await MapAsync(h, FinancialTransactionType.CashRepayment, null, "All programmes");
        await MapAsync(h, FinancialTransactionType.CashRepayment, "RH-SHF-DRY-2025", "Dry season 2025");

        Assert.Equal("All programmes", await MappingUsedAsync(h, h.FacilityId));
    }

    [Fact]
    public async Task An_RH_SHF_facility_is_routed_by_the_canonical_programme_rule_when_it_has_no_rule_of_its_own()
    {
        var h = new ApprovalHarness();
        await h.SeedAsync();
        var rules = Domain.Aggregates.Approvals.ApprovalMatrixVersion.StartingRules()
            .Where(r => r.Action != Domain.Aggregates.Approvals.ApprovalActionType.GrainOffset).ToList();
        rules.Add(new(Domain.Aggregates.Approvals.ApprovalActionType.GrainOffset, null, 0m, null,
            [Domain.Aggregates.Approvals.ApprovalStage.FinancialControlMaker, Domain.Aggregates.Approvals.ApprovalStage.FinancialControlChecker]));
        rules.Add(new(Domain.Aggregates.Approvals.ApprovalActionType.GrainOffset, SwitchProgrammes.Rhshf, 0m, null, ApprovalRoles.AllStages));
        await using (var db = h.Ctx())
        {
            var proposed = await new ProposeApprovalMatrixHandler(h.Repo(db), h.RoleRepo(), h.Clock)
                .Handle(new ProposeApprovalMatrixCommand(rules, h.Clock.Now, "RH-SHF rule", ApprovalHarness.Admin, "Ade"));
            Assert.True(proposed.IsSuccess, proposed.Error);
            var version = (await h.Repo(db).GetMatrixVersionAsync(proposed.Data))!;
            Assert.True((await new ApproveApprovalMatrixHandler(h.Repo(db), h.RoleRepo())
                .Handle(new ApproveApprovalMatrixCommand(proposed.Data, version.Revision, ApprovalHarness.RiskManager, "Remi"))).IsSuccess);
        }

        await using var read = h.Ctx();
        var facility = await read.CreditFacilities.AsNoTracking().SingleAsync(f => f.Id == h.RhshfFacilityId);
        Assert.Equal(ApprovalHarness.RhshfProgramme, ApprovalProgrammes.Of(facility));
        var route = await h.Routing(read).RouteAsync(Domain.Aggregates.Approvals.ApprovalActionType.GrainOffset, ApprovalProgrammes.Of(facility), 100_000m);
        Assert.True(route.IsSuccess, route.Error);
        Assert.Equal(4, route.Value.Stages.Count);
        var namp = await h.Routing(read).RouteAsync(Domain.Aggregates.Approvals.ApprovalActionType.GrainOffset, "NAMP", 100_000m);
        Assert.Equal(2, namp.Value.Stages.Count);
    }
}
