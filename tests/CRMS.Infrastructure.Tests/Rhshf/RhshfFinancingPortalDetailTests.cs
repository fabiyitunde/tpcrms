using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CRMS.Infrastructure.Tests.Rhshf;

/// <summary>
/// The portal's farmer counts and each line's read-only detail (line id, provider status, catalogue
/// and registration references), which the CRMS used to accept and throw away: stored on arrival,
/// back-filled onto cases received before, and handed to the EOP tab and the Loan Pack.
/// </summary>
public class RhshfFinancingPortalDetailTests
{
    private static readonly Guid LineId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    /// <summary>The amendment tests' one-EOP request, with the fields this change keeps.</summary>
    private static SubmitConsolidatedEopRequest WithPortalDetail(SubmitConsolidatedEopRequest request)
    {
        var line = request.Financing!.InputLines!.Single() with
        {
            SupplierCatalogueReference = "SP-5B000000",
            ProviderStatus = "UNASSIGNED",
            ServiceInputReference = "SI-01",
            ServiceProvider = new RhshfServiceProviderDto(
                LegalName: "Synthetic Agro Advisory Ltd", RegistrationReference: "RC-SYN-073",
                RateId: "rate-a1", AssignmentStatus: "Unassigned"),
        };
        return request with
        {
            FinancedFarmerCount = 30,
            FinancedFarmerCountBasis = "aggregate-sum",
            DistinctFinancedFarmerCount = 28,
            Financing = request.Financing with { InputLines = [line] },
        };
    }

    [Fact]
    public async Task A_submission_keeps_the_farmer_counts_and_line_detail_and_the_EOP_tab_gets_them()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var created = await handler.Handle(new SubmitConsolidatedEopCommand(
            WithPortalDetail(RhshfEopAmendmentTests.Request(4_000m, revision: 1)), "{}"));
        Assert.True(created.IsSuccess, created.Error);

        db.ChangeTracker.Clear();
        var profile = (await new RhshfCreditProfileRepository(db).GetByReferenceAsync(created.Data!.Reference))!;
        Assert.Equal((30, "aggregate-sum", 28),
            (profile.PortalFinancedFarmerCount, profile.PortalFinancedFarmerCountBasis, profile.PortalDistinctFinancedFarmerCount));
        var line = Assert.Single(profile.FinancingLines);
        Assert.Equal(LineId, line.LineId);
        Assert.Equal(("SP-5B000000", "UNASSIGNED", "SI-01"), (line.SupplierCatalogueReference, line.ProviderStatus, line.ServiceInputReference));
        Assert.Equal(("RC-SYN-073", "rate-a1", "Unassigned"), (line.ProviderRegistrationReference, line.ProviderRateId, line.ProviderAssignmentStatus));

        var view = GetRhshfCaseWorkspaceHandler.MapFinancing(profile)!;
        Assert.Equal((30, "aggregate-sum", 28),
            (view.PortalFinancedFarmerCount, view.PortalFinancedFarmerCountBasis, view.PortalDistinctFinancedFarmerCount));
        var shown = Assert.Single(view.LinesFor(RhshfEopAmendmentTests.Request(4_000m, 1).Financing!.Eops!.Single().EopId));
        Assert.Equal(LineId.ToString(), shown.LineId);
        Assert.True(shown.ProviderUnassigned);
        Assert.Equal("RC-SYN-073", shown.ProviderRegistrationReference);
        Assert.Equal(120_000m, view.LoanAmount);
        Assert.Equal(RhshfSnapshotHashCheck.Verified, Assert.Single(view.Eops).SnapshotHashCheck);
    }

    [Fact]
    public async Task A_case_received_before_is_back_filled_from_what_the_portal_sent_and_only_once()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var plain = RhshfEopAmendmentTests.Request(4_000m, revision: 1);
        var bare = plain with
        {
            Financing = plain.Financing! with { InputLines = [plain.Financing.InputLines!.Single() with { LineId = null }] },
        };
        var created = await handler.Handle(new SubmitConsolidatedEopCommand(bare, "{}"));
        Assert.True(created.IsSuccess, created.Error);

        var profile = await db.RhshfCreditProfiles.Include(p => p.FinancingLines).SingleAsync();
        Assert.True(Assert.Single(profile.FinancingLines).LacksReadOnlyDetail);
        Assert.Null(profile.PortalFinancedFarmerCount);

        var sent = WithPortalDetail(plain);
        var filled = profile.BackfillPortalDetail(SubmitConsolidatedEopHandler.MapFinancing(sent.Financing, sent.FarmerCounts)!);
        Assert.True(filled);
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var reloaded = await db.RhshfCreditProfiles.Include(p => p.FinancingLines).SingleAsync();
        Assert.Equal(28, reloaded.PortalDistinctFinancedFarmerCount);
        Assert.Equal(("UNASSIGNED", LineId), (reloaded.FinancingLines.Single().ProviderStatus, reloaded.FinancingLines.Single().LineId));

        // A second run changes nothing, even when what it reads differs: held values are never overwritten.
        var other = sent with
        {
            FinancedFarmerCount = 99,
            Financing = sent.Financing! with { InputLines = [sent.Financing.InputLines!.Single() with { ProviderStatus = "ASSIGNED" }] },
        };
        Assert.False(reloaded.BackfillPortalDetail(SubmitConsolidatedEopHandler.MapFinancing(other.Financing, other.FarmerCounts)!));
        Assert.Equal(("UNASSIGNED", 30), (reloaded.FinancingLines.Single().ProviderStatus, reloaded.PortalFinancedFarmerCount!.Value));
    }

    [Fact]
    public async Task A_stored_line_with_no_matching_sent_line_is_left_as_it_is()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var plain = RhshfEopAmendmentTests.Request(4_000m, revision: 1);
        var bare = plain with
        {
            Financing = plain.Financing! with { InputLines = [plain.Financing.InputLines!.Single() with { LineId = null }] },
        };
        Assert.True((await handler.Handle(new SubmitConsolidatedEopCommand(bare, "{}"))).IsSuccess);
        var profile = await db.RhshfCreditProfiles.Include(p => p.FinancingLines).SingleAsync();

        // Same line, different amount: a later version of it, not the line this case holds.
        var sent = WithPortalDetail(plain);
        var different = sent.Financing! with { InputLines = [sent.Financing.InputLines!.Single() with { Amount = 1m }] };
        var changed = profile.BackfillPortalDetail(
            SubmitConsolidatedEopHandler.MapFinancing(different, new RhshfPortalFarmerCounts(null, null, null))!);

        Assert.False(changed);
        Assert.True(Assert.Single(profile.FinancingLines).LacksReadOnlyDetail);
    }

    /// <summary>A case whose submission carried a breakdown the CRMS did not store, as on 14 Oct.</summary>
    private static async Task<string> CaseWithUnstoredBreakdownAsync(
        CRMS.Infrastructure.Persistence.CRMSDbContext db, SubmitConsolidatedEopHandler handler, SubmitConsolidatedEopRequest sent)
    {
        var raw = System.Text.Json.JsonSerializer.Serialize(sent, System.Text.Json.JsonSerializerOptions.Web);
        var created = await handler.Handle(new SubmitConsolidatedEopCommand(sent with { Financing = null }, raw));
        Assert.True(created.IsSuccess, created.Error);
        var profile = await db.RhshfCreditProfiles.SingleAsync(p => p.Reference == created.Data!.Reference);
        db.Entry(profile).Property(p => p.Status).CurrentValue = RhshfCaseStatus.UnderReview;
        db.Entry(profile).Property(p => p.CurrentCycleNumber).CurrentValue = 1;
        db.Entry(profile).Property(p => p.InternalStage).CurrentValue = RhshfInternalStage.Appraisal;
        await db.SaveChangesAsync();
        return profile.Reference;
    }

    [Fact]
    public async Task Startup_takes_a_breakdown_the_stored_submission_carried_and_only_once()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var reference = await CaseWithUnstoredBreakdownAsync(db, handler,
            WithPortalDetail(RhshfEopAmendmentTests.Request(4_000m, revision: 1)));

        await RhshfWorkflowSeeder.SeedAsync(db, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        await RhshfWorkflowSeeder.SeedAsync(db, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        db.ChangeTracker.Clear();
        var profile = (await new RhshfCreditProfileRepository(db).GetByReferenceAsync(reference))!;
        Assert.True(profile.HasItemisedFinancing);
        Assert.Equal(LineId, Assert.Single(profile.FinancingLines).LineId);
        Assert.Equal(120_000m, Assert.Single(profile.FinancingEops).ApprovedTotal);
        Assert.Equal(30, profile.PortalFinancedFarmerCount);
        Assert.Single(profile.StatusHistory, h => h.Action == "Itemised breakdown taken from the portal's stored submission");
        Assert.Equal((RhshfCaseStatus.UnderReview, RhshfInternalStage.Appraisal), (profile.Status, profile.InternalStage!.Value));
    }

    [Fact]
    public async Task Startup_leaves_the_case_alone_when_its_EOP_is_on_another_live_case()
    {
        var (db, handler) = RhshfEopAmendmentTests.MakeHarness();
        var sent = RhshfEopAmendmentTests.Request(4_000m, revision: 1);
        var reference = await CaseWithUnstoredBreakdownAsync(db, handler, sent);
        // A later case, holding the same EOP, stored its breakdown.
        var other = await handler.Handle(new SubmitConsolidatedEopCommand(
            RhshfEopAmendmentTests.Request(4_000m, revision: 1, facId: Guid.NewGuid()), "{}"));
        Assert.True(other.IsSuccess, other.Error);

        await RhshfWorkflowSeeder.SeedAsync(db, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        db.ChangeTracker.Clear();
        var profile = (await new RhshfCreditProfileRepository(db).GetByReferenceAsync(reference))!;
        Assert.False(profile.HasItemisedFinancing);
    }

    [Fact]
    public void The_workspace_flags_a_declared_farmer_count_that_differs_from_the_financed_one()
    {
        RhshfCaseWorkspaceDto Workspace(int? declared, int? financed) => new(
            "RHSHF-1", Guid.NewGuid(), RhshfCaseStatus.UnderReview, null, null, 1, "Farm Ltd", "RC1", null, "0011223344",
            "Kano", "Bunkure", 100m, "NGN", declared, [], RhshfBureauOutcome.NoRecord, null, null, null, null, null, null,
            [], [], [], [], null, null, null, null, null, null, DateTime.UtcNow, DateTime.UtcNow, FinancedFarmerCount: financed);

        Assert.True(Workspace(220, 30).FarmerCountsDiffer);
        Assert.False(Workspace(30, 30).FarmerCountsDiffer);
        Assert.False(Workspace(220, null).FarmerCountsDiffer);
    }
}
