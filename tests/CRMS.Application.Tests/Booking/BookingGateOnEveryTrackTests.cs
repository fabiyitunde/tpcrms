using CRMS.Application.LoanApplication.Commands;
using CRMS.Application.Namp.Commands;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Application.Tests.Booking;

/// <summary>
/// CRMS-LR-003 BK-30, BI-08, AC-05, FR-001 on the corporate and NAMP tracks (the RH-SHF track is covered end to end
/// in CRMS.Infrastructure.Tests.Booking): every booking path asks the one booking gate before core banking, so a
/// refusal (no approved request, wrong role, not ready) sends nothing there, on the first booking and the retry.
/// </summary>
public partial class CorporateAndNampBookingOrderTests
{
    private sealed class RefusingGate : IFacilityBookingGate
    {
        public List<FacilityBookingGateRequest> Asked { get; } = [];
        public Task<FacilityBookingGateResult> CheckAsync(FacilityBookingGateRequest request, CancellationToken ct = default)
        {
            Asked.Add(request);
            return Task.FromResult(FacilityBookingGateResult.Refuse("Only a DisbursementOfficer can book a corporate loan. Nothing has been sent to Core Banking."));
        }
    }

    [Fact]
    public async Task BK_30_BI_08_A_corporate_booking_the_gate_refuses_sends_nothing_to_core_banking()
    {
        var app = CorporateAtDisbursement();
        var fineract = new FakeFineract();
        var gate = new RefusingGate();
        var handler = new CompleteCorporateDisbursementHandler(new FakeLoanApps(app), new FakeProducts(CorporateProduct), fineract,
            new CountingUnitOfWork(), NullLogger<CompleteCorporateDisbursementHandler>.Instance, Switches(), bookingGate: gate);

        var result = await handler.Handle(new(app.Id, Officer));

        Assert.False(result.IsSuccess);
        Assert.Contains("Nothing has been sent", result.Error);
        Assert.Null(fineract.LastBookingRequest);
        var asked = Assert.Single(gate.Asked);
        Assert.Equal(FacilityTrack.Corporate, asked.Track);
        Assert.Equal(app.ApprovedAmount!.Amount, asked.Principal);
        Assert.Equal(Officer, asked.UserId);
    }

    [Fact]
    public async Task BK_30_BI_08_A_NAMP_deployment_and_its_retry_the_gate_refuses_send_nothing_to_core_banking()
    {
        var app = NampAtDeployment();
        var fineract = new FakeFineract();
        var gate = new RefusingGate();
        var deploy = new ConfirmNampDeploymentHandler(new FakeNampApps(app), new AllowAll(), new FakeProducts(null), fineract,
            new CountingUnitOfWork(), NullLogger<ConfirmNampDeploymentHandler>.Instance, Switches(), bookingGate: gate);
        var retry = new RetryNampFineractBookingHandler(new FakeNampApps(app), new AllowAll(), new FakeProducts(null), fineract,
            new CountingUnitOfWork(), NullLogger<RetryNampFineractBookingHandler>.Instance, facilities: null, switches: Switches(), bookingGate: gate);

        var first = await deploy.Handle(new ConfirmNampDeploymentCommand(app.Id, Officer, GpsActivated: true, Note: null));
        var again = await retry.Handle(new RetryNampFineractBookingCommand(app.Id, Officer));

        Assert.False(first.IsSuccess);
        Assert.False(again.IsSuccess);
        Assert.Null(fineract.LastBookingRequest);
        Assert.Equal(2, gate.Asked.Count);
        Assert.All(gate.Asked, a => Assert.Equal(FacilityTrack.Namp, a.Track));
        Assert.All(gate.Asked, a => Assert.Equal(app.LoanAmount, a.Principal));
    }
}
