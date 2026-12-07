using CRMS.Application.ProductCatalog.Versions;
using CRMS.Application.Rhshf.Commands;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;

namespace CRMS.Application.Tests.Rhshf;

/// <summary>CRMS-LR-002 (CRMSQA#6): an RH-SHF offer is made on the product version in force, and records it.</summary>
public partial class RatifyRhshfCaseHandlerTests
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

    private static LoanProductVersion OfferVersion()
    {
        var today = CreditFacility.BankDate(DateTime.UtcNow);
        var product = LoanProduct.Create("RHSHF-DRY", "RH-SHF", "d", LoanProductType.Rhshf, Money.Create(100_000), Money.Create(100_000_000), 3, 9, 9.5m, 77).Value;
        var cbs = new FineractLoanProduct(77, "RHSHF", "RHSHF", null, "NGN", "N", 100_000, 1_000_000, 100_000_000, 9.5m, null, null, 9.5m,
            "Per year", 1, null, null, 9, "Months", "Equal installments", "Declining Balance", 1, null, null, true);
        var v = LoanProductVersion.Draft(product, 4, 3,
            new ProductVersionTerms(ProductCategory.InputFinancing, [FacilityBorrowerType.Fac], [RepaymentChannel.StandingInstruction],
                "NGN", 1_000_000m, 100_000_000m, 3, 9, 0, today, null, "CC/1"),
            ProductTermsSnapshot.From(cbs), DateTime.UtcNow, "Paper", Guid.NewGuid(), "Maker", [Roles.SystemAdmin], today).Value;
        v.Submit(v.MakerUserId);
        v.Approve(Guid.NewGuid(), "Checker", [Roles.RiskManager], today);
        return v;
    }

    [Fact]
    public async Task LR002_The_offer_records_the_product_version_it_was_made_on()
    {
        var profile = MakeProfileAtRatification();
        var offerRepo = new FakeOfferRepository();
        var version = OfferVersion();
        var gate = new AnsweringGate(ProductGateResult.Allow(version));
        var handler = new RatifyRhshfCaseHandler(
            new FakeProfileRepository(profile), new FakeCommitteeRepository(), new SharedFakeLegalClearanceRepository(), offerRepo,
            new FakeOfferDocumentGenerator(), Builder(), new FakeFileStorage(), new FakeUnitOfWork(), productGate: gate);

        var result = await handler.Handle(new RatifyRhshfCaseCommand(
            profile.Reference, Guid.NewGuid(), RhshfRatificationOutcome.Ratified, TotalEopValue, null, null, OverrideOfferGaps: true, OverrideReason: "Legacy case"));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(version.Id, offerRepo.Added!.ProductVersionId);
        Assert.Equal(4, offerRepo.Added.ProductVersionNumber);
        var asked = Assert.Single(gate.Requests);
        Assert.Equal(LoanProductType.Rhshf, asked.Segment);
        Assert.Equal(FacilityBorrowerType.Fac, asked.BorrowerType);
        Assert.Equal(TotalEopValue, asked.Amount);
        Assert.Equal("Offer", asked.Purpose);
    }

    [Fact]
    public async Task LR002_No_offer_is_made_when_the_product_version_refuses_it_and_the_case_is_left_as_it_was()
    {
        var profile = MakeProfileAtRatification();
        var stage = profile.InternalStage;
        var offerRepo = new FakeOfferRepository();
        var handler = new RatifyRhshfCaseHandler(
            new FakeProfileRepository(profile), new FakeCommitteeRepository(), new SharedFakeLegalClearanceRepository(), offerRepo,
            new FakeOfferDocumentGenerator(), Builder(), new FakeFileStorage(), new FakeUnitOfWork(),
            productGate: new AnsweringGate(ProductGateResult.Refuse("Programme RH-SHF-DRY-2026 is not approved to use product RHSHF-DRY.")));

        var result = await handler.Handle(new RatifyRhshfCaseCommand(
            profile.Reference, Guid.NewGuid(), RhshfRatificationOutcome.Ratified, TotalEopValue, null, null, OverrideOfferGaps: true, OverrideReason: "Legacy case"));

        Assert.False(result.IsSuccess);
        Assert.Contains("is not approved to use product", result.Error);
        Assert.Null(offerRepo.Added);
        Assert.Equal(stage, profile.InternalStage);
    }

    [Fact]
    public async Task LR002_A_return_or_decline_is_never_held_up_by_the_product_check()
    {
        var profile = MakeProfileAtRatification();
        var gate = new AnsweringGate(ProductGateResult.Refuse("retired"));
        var handler = new RatifyRhshfCaseHandler(
            new FakeProfileRepository(profile), new FakeCommitteeRepository(), new SharedFakeLegalClearanceRepository(), new FakeOfferRepository(),
            new FakeOfferDocumentGenerator(), Builder(), new FakeFileStorage(), new FakeUnitOfWork(), productGate: gate);

        await handler.Handle(new RatifyRhshfCaseCommand(profile.Reference, Guid.NewGuid(), RhshfRatificationOutcome.Declined, null, "No", null));

        Assert.Empty(gate.Requests);
    }
}
