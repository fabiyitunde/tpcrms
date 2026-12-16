using CRMS.Application.ProductCatalog.Versions;
using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Application.Tests.Rhshf;

/// <summary>
/// CRMS-LR-002 (CRMSQA#6) on the RH-SHF booking: the product version check, the version recorded on the
/// facility, the resumed loan, and the regression check that nothing changes while the switch is off
/// (CP-20, CP-21, CP-22, AC-12).
/// </summary>
public partial class BookRhshfDisbursementHandlerTests
{
    private sealed class RecordingGate(ProductGateResult answer) : IProductVersionGate
    {
        public List<ProductGateRequest> Requests { get; } = [];
        public Task<ProductGateResult> CheckAsync(ProductGateRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(answer);
        }
    }

    /// <summary>Fails the test if the product configuration is read at all.</summary>
    private sealed class UntouchedConfiguration : IProductConfigurationRepository
    {
        private static T No<T>() => throw new InvalidOperationException("Product configuration was read while versioning is off.");
        public Task<LoanProductVersion?> GetVersionAsync(Guid id, CancellationToken ct = default) => No<Task<LoanProductVersion?>>();
        public Task<List<LoanProductVersion>> GetVersionsAsync(Guid productId, CancellationToken ct = default) => No<Task<List<LoanProductVersion>>>();
        public Task<List<LoanProductVersion>> GetApprovedVersionsAsync(CancellationToken ct = default) => No<Task<List<LoanProductVersion>>>();
        public Task<LoanProductVersion?> GetActiveVersionAsync(Guid productId, CancellationToken ct = default) => No<Task<LoanProductVersion?>>();
        public Task<int> GetMaxVersionNumberAsync(Guid productId, CancellationToken ct = default) => No<Task<int>>();
        public Task<bool> AnyVersionAsync(Guid productId, CancellationToken ct = default) => No<Task<bool>>();
        public Task AddVersionAsync(LoanProductVersion version, CancellationToken ct = default) => No<Task>();
        public Task<ProgrammeProductMapping?> GetMappingAsync(Guid id, CancellationToken ct = default) => No<Task<ProgrammeProductMapping?>>();
        public Task<List<ProgrammeProductMapping>> GetMappingsAsync(string? programmeCode = null, CancellationToken ct = default) => No<Task<List<ProgrammeProductMapping>>>();
        public Task AddMappingAsync(ProgrammeProductMapping mapping, CancellationToken ct = default) => No<Task>();
        public Task AddChangeAsync(ProductConfigurationChange change, CancellationToken ct = default) => No<Task>();
        public Task<List<ProductConfigurationChange>> GetChangesAsync(Guid? productId, int take, CancellationToken ct = default) => No<Task<List<ProductConfigurationChange>>>();
        public Task<ProductTermsException?> FindOpenExceptionAsync(Guid versionId, string actualFingerprint, CancellationToken ct = default) => No<Task<ProductTermsException?>>();
        public Task<List<ProductTermsException>> GetOpenExceptionsAsync(Guid? productId, CancellationToken ct = default) => No<Task<List<ProductTermsException>>>();
        public Task AddExceptionAsync(ProductTermsException exception, CancellationToken ct = default) => No<Task>();
        public Task<bool> TrySaveAsync(CancellationToken ct = default) => No<Task<bool>>();
    }

    private static LoanProductVersion ApprovedVersion(LoanProduct product)
    {
        var today = CreditFacility.BankDate(DateTime.UtcNow);
        var v = LoanProductVersion.Draft(product, 3, 2,
            new ProductVersionTerms(ProductCategory.InputFinancing, [FacilityBorrowerType.Fac], [RepaymentChannel.StandingInstruction],
                "NGN", 1_000_000m, 100_000_000m, 3, 9, 0, today, null, "CC/1"),
            ProductTermsSnapshot.From(MakeFineractProduct(77, 9.5m, 1)), DateTime.UtcNow, "Paper", Guid.NewGuid(), "Maker",
            [Roles.SystemAdmin], today).Value;
        v.Submit(v.MakerUserId);
        Assert.True(v.Approve(Guid.NewGuid(), "Checker", [Roles.RiskManager], today).IsSuccess);
        return v;
    }

    private static BookRhshfDisbursementHandler GatedHandler(RhshfCreditProfile profile, LoanProduct product, FakeFineractDirectService fineract,
        RhshfOffer? offer, IFacilityBookingRecorder? recorder, IProductVersionGate? gate) => new(
        new FakeProfileRepository(profile), new FakeLoanProductRepository(product), fineract, new FakeUnitOfWork(),
        new FakeOfferRepository(offer), new FakeBookingLookup(), Switches(), recorder, gate);

    [Fact]
    public async Task LR002_A_booking_the_product_version_refuses_sends_nothing_to_core_banking()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = BookingFineract(9.5m);
        var gate = new RecordingGate(ProductGateResult.Refuse("Product RHSHF-DRY was retired from 01 Jan 2027."));

        var result = await GatedHandler(profile, MakeRhshfProduct(77), fineract, null, null, gate)
            .Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Contains("was retired", result.Error);
        Assert.Null(fineract.LastBookingRequest);
        Assert.Empty(profile.Disbursements);
        var asked = Assert.Single(gate.Requests);
        Assert.Equal(FacilityBorrowerType.Fac, asked.BorrowerType);
        Assert.Equal("RH-SHF-DRY-2026", asked.ProgrammeCode);
        Assert.Equal(TotalEopValue, asked.Amount);
        Assert.Equal(6, asked.TenorMonths); // the dry season's tenor, not the product's repayment interval
    }

    [Fact]
    public async Task LR002_CP_07_The_facility_records_the_version_in_force_and_the_offers_version_is_checked()
    {
        var (profile, offer) = MakeCaseAtDisbursement();
        var product = MakeRhshfProduct(77);
        var version = ApprovedVersion(product);
        var offeredOn = Guid.NewGuid();
        offer.RecordProductVersion(offeredOn, 2);
        var fineract = BookingFineract(9.5m);
        var recorder = new FakeFacilityRecorder(fineract);
        var gate = new RecordingGate(ProductGateResult.Allow(version));

        var result = await GatedHandler(profile, product, fineract, offer, recorder, gate)
            .Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(offeredOn, Assert.Single(gate.Requests).OfferedOnVersionId);
        var (origin, _) = Assert.Single(recorder.Recorded);
        Assert.Equal(version.Id, origin.ProductVersionId);
        Assert.Equal(3, origin.ProductVersionNumber);
    }

    [Fact]
    public async Task LR002_A_retry_resuming_a_loan_core_banking_created_is_not_checked_again()
    {
        var profile = MakeProfileAtDisbursement();
        var product = MakeRhshfProduct(77);
        var fineract = BookingFineract(9.5m);
        fineract.BookingResult = new FineractBookingResult(9001, "", true, true, false, "Approved");
        var gate = new RecordingGate(ProductGateResult.Allow(ApprovedVersion(product)));
        await GatedHandler(profile, product, fineract, null, null, gate).Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));
        Assert.Single(gate.Requests);

        // The product is retired meanwhile; the resumed loan already exists in core banking and is finished.
        var refusing = new RecordingGate(ProductGateResult.Refuse("retired"));
        fineract.BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active");
        var retry = await GatedHandler(profile, product, fineract, null, null, refusing)
            .Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.True(retry.IsSuccess, retry.Error);
        Assert.Empty(refusing.Requests);
    }

    [Fact]
    public async Task CP_20_CP_22_AC_12_With_versioning_off_the_booking_is_exactly_as_before()
    {
        async Task<(FineractLoanBookingRequest Request, CreditFacilityOrigin Origin, RhshfCreditProfile Profile)> Book(
            Func<LoanProduct, IProductVersionGate?> gate)
        {
            var profile = MakeProfileAtDisbursement();
            var product = MakeRhshfProduct(77);
            var fineract = BookingFineract(9.5m);
            var recorder = new FakeFacilityRecorder(fineract);
            var result = await GatedHandler(profile, product, fineract, null, recorder, gate(product))
                .Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));
            Assert.True(result.IsSuccess, result.Error);
            return (fineract.LastBookingRequest!, recorder.Recorded.Single().Origin, profile);
        }

        var before = await Book(_ => null);
        // The real check, on the same product, with the switch off: it must read nothing and change nothing.
        var after = await Book(product => new ProductVersionGate(new FakeLoanProductRepository(product), new UntouchedConfiguration(),
            BookingFineract(9.5m), new Common.TestFinancialSwitches(), NullLogger<ProductVersionGate>.Instance));

        object Shape(FineractLoanBookingRequest r) => new
        {
            r.ClientId, r.ProductId, r.Principal, r.TenorMonths, r.InterestRatePerAnnum, r.RepaymentAccountNumber, r.DisburseToSavings,
            Excluded = string.Join(",", r.ExcludedChargeIds ?? []),
        };
        Assert.Equal(Shape(before.Request), Shape(after.Request));
        Assert.Null(after.Origin.ProductVersionId);
        Assert.Null(after.Origin.ProductVersionNumber);
        CreditFacilityOrigin Neutral(CreditFacilityOrigin o) =>
            o with { SourceId = Guid.Empty, FacilityReference = "", SourceReference = "", BorrowerPartyId = null, ProductId = null };
        Assert.Equal(Neutral(before.Origin), Neutral(after.Origin));
        Assert.Equal(before.Profile.InternalStage, after.Profile.InternalStage);
        Assert.Equal(before.Profile.Status, after.Profile.Status);
    }
}
