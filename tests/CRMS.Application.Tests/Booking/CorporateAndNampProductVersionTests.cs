using CRMS.Application.LoanApplication.Commands;
using CRMS.Application.Namp.Commands;
using CRMS.Application.ProductCatalog.Versions;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Application.Tests.Booking;

/// <summary>CRMS-LR-002 (CRMSQA#6) on the corporate and NAMP bookings: the product version check runs before
/// anything goes to core banking, with the borrower type and programme each track books under.</summary>
public partial class CorporateAndNampBookingOrderTests
{
    private sealed class AnsweringGate(ProductGateResult answer) : IProductVersionGate
    {
        public List<ProductGateRequest> Requests { get; } = [];
        public Task<ProductGateResult> CheckAsync(ProductGateRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(answer);
        }
    }

    [Fact]
    public async Task LR002_A_corporate_booking_the_product_version_refuses_sends_nothing_to_core_banking()
    {
        var app = CorporateAtDisbursement();
        var fineract = new FakeFineract();
        var gate = new AnsweringGate(ProductGateResult.Refuse("Product CORP-TERM has no approved version in force on 10 Jan 2027."));
        var handler = new CompleteCorporateDisbursementHandler(
            new FakeLoanApps(app), new FakeProducts(CorporateProduct), fineract, new CountingUnitOfWork(),
            NullLogger<CompleteCorporateDisbursementHandler>.Instance, Switches(), productGate: gate);

        var result = await handler.Handle(new(app.Id, Officer));

        Assert.False(result.IsSuccess);
        Assert.Contains("no approved version in force", result.Error);
        Assert.Null(fineract.LastBookingRequest);
        var asked = Assert.Single(gate.Requests);
        Assert.Equal("CORPORATE", asked.ProgrammeCode);
        Assert.Equal(FacilityBorrowerType.Corporate, asked.BorrowerType);
        Assert.Equal(CorporateProduct.Id, asked.ProductId);
    }

    [Fact]
    public async Task LR002_CP_21_A_corporate_booking_with_versioning_off_books_as_before()
    {
        var app = CorporateAtDisbursement();
        var fineract = new FakeFineract();
        var handler = new CompleteCorporateDisbursementHandler(
            new FakeLoanApps(app), new FakeProducts(CorporateProduct), fineract, new CountingUnitOfWork(),
            NullLogger<CompleteCorporateDisbursementHandler>.Instance, Switches(), productGate: new AnsweringGate(ProductGateResult.NotApplicable));

        var result = await handler.Handle(new(app.Id, Officer));

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(fineract.LastBookingRequest);
    }

    [Fact]
    public async Task LR002_A_NAMP_deployment_the_product_version_refuses_sends_nothing_to_core_banking()
    {
        var app = NampAtDeployment();
        var fineract = new FakeFineract();
        var gate = new AnsweringGate(ProductGateResult.Refuse("Programme NAMP is not approved to use product NAMP-LEASE."));
        var handler = new ConfirmNampDeploymentHandler(
            new FakeNampApps(app), new AllowAll(), new FakeProducts(null), fineract, new CountingUnitOfWork(),
            NullLogger<ConfirmNampDeploymentHandler>.Instance, Switches(), productGate: gate);

        var result = await handler.Handle(new ConfirmNampDeploymentCommand(app.Id, Officer, GpsActivated: true, Note: null));

        Assert.False(result.IsSuccess);
        Assert.Contains("is not approved to use product", result.Error);
        Assert.Null(fineract.LastBookingRequest);
        var asked = Assert.Single(gate.Requests);
        Assert.Equal("NAMP", asked.ProgrammeCode);
        Assert.Equal(FacilityBorrowerType.Individual, asked.BorrowerType);
        Assert.Equal(36, asked.TenorMonths);
        Assert.Equal(app.LoanProductId, asked.ProductId);
    }
}
