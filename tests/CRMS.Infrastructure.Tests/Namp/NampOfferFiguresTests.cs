using CRMS.Infrastructure.Tests.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Application.Common;
using CRMS.Application.Namp.Services;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CRMS.Infrastructure.Tests.Namp;

/// <summary>
/// What the NAMP portal is shown while an offer is open (CRMSQA#8). The portal was sent the first
/// instalment while the offer letter printed the average, and 9% a year was assumed when no rate had
/// been read from core banking. Both behind switches, off by default.
/// </summary>
public class NampOfferFiguresTests
{
    private readonly Mock<IFineractDirectService> _fineract = new();
    private LoanSchedulePreviewRequest? _asked;

    public NampOfferFiguresTests()
    {
        // Equal principal: the instalments fall, so first and average differ.
        var schedule = new ProposedRepaymentSchedule(1_200_000m, 78_000m, 0m, 1_278_000m,
        [
            new(1, DateTime.Today, DateTime.Today.AddMonths(3), 300_000m, 36_000m, 0m, 336_000m, 900_000m),
            new(2, DateTime.Today, DateTime.Today.AddMonths(6), 300_000m, 27_000m, 0m, 327_000m, 600_000m),
            new(3, DateTime.Today, DateTime.Today.AddMonths(9), 300_000m, 9_000m, 0m, 309_000m, 300_000m),
            new(4, DateTime.Today, DateTime.Today.AddMonths(12), 300_000m, 6_000m, 0m, 306_000m, 0m)
        ], FromCoreBanking: true);
        _fineract.Setup(f => f.PreviewBookingScheduleAsync(It.IsAny<LoanSchedulePreviewRequest>(), It.IsAny<CancellationToken>()))
            .Callback<LoanSchedulePreviewRequest, CancellationToken>((r, _) => _asked = r)
            .ReturnsAsync(Result.Success(schedule));
    }

    private static NampApplication App(decimal? productRate)
    {
        var app = NampApplication.Create(
            applicationNumber: "NAMP-2026-ABCD1234",
            loanProductId: Guid.NewGuid(),
            applicationReference: "PORTAL-REF-1",
            applicantName: "Musa Danjuma",
            boaAccountNumber: "0123456789",
            applicantCategory: NampApplicantCategory.YouthAgripreneur,
            equipmentDescription: "Tractor",
            equipmentValue: 1_400_000m,
            branchId: Guid.NewGuid(),
            committeeTier: NampCommitteeTier.Branch,
            recalledByUserId: Guid.NewGuid()).Value;
        app.SetLoanAmounts(15m, 1_400_000m, 200_000m, 1_200_000m);
        app.SetResolvedTenor(12);
        app.SetFineractClientId(555);
        if (productRate is { } rate)
            app.SetFineractProductDetails(7, "NAMP Tractor", rate);
        else
            // A product id with no rate read: the case the 9% assumption covered.
            typeof(NampApplication).GetProperty(nameof(NampApplication.FineractProductId))!.SetValue(app, 7);
        return app;
    }

    private Task<NampOfferFigures> Build(NampApplication app, CRMS.Application.Servicing.IFinancialSwitches settings) =>
        NampOfferFigures.BuildAsync(app, _fineract.Object, settings, NullLogger.Instance, CancellationToken.None);

    [Fact]
    public async Task Instalment_IsTheLettersAverage_WithTheSwitchOn()
    {
        var figures = await Build(App(12m), new TestSwitches(FinancialSwitchNames.NampPortalInstalmentAsLetter));

        Assert.Equal(319_500m, figures.Instalment); // (336,000 + 327,000 + 309,000 + 306,000) / 4
        Assert.Equal(78_000m, figures.TotalInterest);
        Assert.Equal(1_278_000m, figures.TotalRepayable);
        Assert.True(figures.Available);
    }

    [Fact]
    public async Task BR_001_The_portal_is_told_offer_figures_are_indicative_with_the_switch_on()
    {
        var on = await Build(App(12m), new TestSwitches(FinancialSwitchNames.IndicativePreviewMarking));
        var off = await Build(App(12m), new TestSwitches());

        Assert.Equal("INDICATIVE_NOT_BOOKED", on.ScheduleBasis);
        Assert.Null(off.ScheduleBasis);
        Assert.Equal(off.Instalment, on.Instalment); // the figures themselves do not change
    }

    [Fact]
    public async Task Instalment_IsTheFirst_WithTheSwitchOff()
    {
        var figures = await Build(App(12m), new TestSwitches());

        Assert.Equal(336_000m, figures.Instalment);
    }

    [Fact]
    public void LetterInstalment_IsTheAverageToTheKobo()
    {
        var schedule = new ProposedRepaymentSchedule(0, 0, 0, 0,
        [
            new(1, default, default, 0, 0, 0, 100m, 0),
            new(2, default, default, 0, 0, 0, 100m, 0),
            new(3, default, default, 0, 0, 0, 100.01m, 0)
        ]);
        Assert.Equal(100.00m, NampOfferFigures.LetterInstalment(schedule));
        Assert.Equal(0m, NampOfferFigures.LetterInstalment(new ProposedRepaymentSchedule(0, 0, 0, 0, [])));
    }

    [Fact]
    public async Task UsesTheProductRate_AndTheBookingsTerms()
    {
        await Build(App(14m), new TestSwitches(FinancialSwitchNames.NampRequireInterestRate));

        Assert.Equal(14m, _asked!.InterestRatePerAnnum);
        Assert.Equal(7, _asked.ProductId);
        Assert.Equal(555, _asked.ClientId);
        Assert.Equal(1_200_000m, _asked.Principal);
        Assert.Equal(12, _asked.TenorMonths);
    }

    [Fact]
    public async Task MissingRate_WithTheSwitchOn_SendsNoFigures_AndAssumesNothing()
    {
        var figures = await Build(App(productRate: null), new TestSwitches(FinancialSwitchNames.NampRequireInterestRate));

        Assert.Null(figures.InterestRatePerAnnum);
        Assert.Null(figures.Instalment);
        Assert.Null(figures.TotalInterest);
        Assert.False(figures.Available);
        _fineract.Verify(f => f.PreviewBookingScheduleAsync(It.IsAny<LoanSchedulePreviewRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MissingRate_WithTheSwitchOff_StillAssumesNinePercent()
    {
        var figures = await Build(App(productRate: null), new TestSwitches());

        Assert.Equal(9m, figures.InterestRatePerAnnum);
        Assert.Equal(9m, _asked!.InterestRatePerAnnum);
    }
}
