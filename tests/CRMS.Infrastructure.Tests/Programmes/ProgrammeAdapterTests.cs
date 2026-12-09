using CRMS.Application.Programmes;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Programmes;
using Microsoft.EntityFrameworkCore;
using static CRMS.Infrastructure.Tests.Programmes.CpfHarness;

namespace CRMS.Infrastructure.Tests.Programmes;

/// <summary>
/// CRMS-LR-019 slice A, Cooperative Production Financing, and the adapter contract it shares with NAPEIFP (ADP-001 to ADP-030 where they
/// are CPF's or shared, CPF-001 to CPF-010, A19-*). End to end over the in-memory database, the real approval engine and LR-003 booking,
/// and the CRMS's own FineractDirectService against the core banking simulator.
/// </summary>
public class ProgrammeAdapterTests
{
    private static async Task<(CpfHarness H, Guid App)> ReceivedAsync(string name, string model = "Cooperative")
    {
        var h = new CpfHarness(name);
        var app = await h.ReceivedAsync(model);
        return (h, app);
    }

    [Fact]
    public async Task CPF_005_ADP_003_an_approved_cooperative_facility_is_booked_once_through_LR_003_and_core_banking()
    {
        var (h, app) = await ReceivedAsync(nameof(CPF_005_ADP_003_an_approved_cooperative_facility_is_booked_once_through_LR_003_and_core_banking));
        var approved = await h.ApprovedAsync(app);

        var mapping = Assert.Single(await h.MappingsAsync(app));
        Assert.Equal(FacilityBorrowerType.Cooperative, mapping.LegalBorrowerType);
        Assert.Equal(3_000_000m, mapping.Amount);
        Assert.Equal(approved.Reference, mapping.FacilityReference);

        await h.BookingApprovedAsync(mapping.Id);
        var booked = await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));

        Assert.True(booked.IsSuccess, booked.Error);
        var facility = Assert.Single(await h.FacilitiesAsync());
        Assert.Equal(CreditFacilityStatus.Active, facility.Status);
        Assert.Equal("CPF-ONION-2027", facility.Programme);
        Assert.Equal(CoopId, facility.BorrowerPartyId);
        Assert.Equal(FacilityBorrowerType.Cooperative, facility.BorrowerType);
        var loan = Assert.Single(h.Sim.LoansOfClient(h.CoopClient.Id));
        Assert.Equal(facility.FacilityReference, loan.ExternalId);
        Assert.Equal(1, h.LoanCreates);
        Assert.Equal(ProgrammeFacilityMappingStatus.Booked, Assert.Single(await h.MappingsAsync(app)).Status);
    }
}
