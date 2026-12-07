using CRMS.Infrastructure.Tests.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using System.Net;
using System.Text;
using CRMS.Application.Common;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// The CRMS's own schedule, used only when core banking cannot answer, charges each instalment the
/// interest of its whole repayment period (CRMSQA#8). It used to charge one month's interest whatever
/// the interval, so a quarterly loan showed about a third of its interest. The fix sits behind
/// the PerPeriodEstimateRate financial switch, off by default.
/// </summary>
public class EstimateScheduleTests
{
    private static ScheduleCalculationRequest Request(
        int repayments, int every, int frequencyType = 2, int interestType = 0, int amortization = 1,
        decimal rate = 12m, int rateFrequency = 3) =>
        new(ProductId: 0, Principal: 1_200_000m, NumberOfRepayments: repayments, RepaymentEvery: every,
            RepaymentFrequencyType: frequencyType, InterestRatePerPeriod: rate, InterestRateFrequencyType: rateFrequency,
            AmortizationType: amortization, InterestType: interestType, InterestCalculationPeriodType: 1,
            ExpectedDisbursementDate: new DateTime(2027, 1, 15));

    private static MockFineractDirectService Estimate(bool perPeriod) =>
        new(NullLogger.Instance, perPeriod);

    [Fact]
    public async Task Quarterly_FlatInterest_ChargesAFullYearOfInterest()
    {
        var schedule = (await Estimate(perPeriod: true).CalculateRepaymentScheduleAsync(
            Request(repayments: 4, every: 3, interestType: 1, amortization: 0))).Value;

        // ₦1.2m at 12% flat for a year is ₦144,000, whatever the repayment interval.
        Assert.Equal(144_000m, schedule.TotalInterest);
        Assert.All(schedule.Installments, i => Assert.Equal(36_000m, i.InterestDue));
    }

    [Fact]
    public async Task Quarterly_DecliningBalance_FirstQuarterIsThreeMonthsInterest()
    {
        var schedule = (await Estimate(perPeriod: true).CalculateRepaymentScheduleAsync(
            Request(repayments: 4, every: 3))).Value;

        // 3% of ₦1.2m for the first quarter, not the 1% a month the old reading charged.
        Assert.Equal(36_000m, schedule.Installments[0].InterestDue);
        Assert.Equal(new DateTime(2027, 4, 15), schedule.Installments[0].DueDate);
        Assert.Equal(new DateTime(2028, 1, 15), schedule.Installments[^1].DueDate);
        Assert.Equal(0m, schedule.Installments[^1].OutstandingBalance);
        Assert.Equal(1_200_000m, schedule.Installments.Sum(i => i.PrincipalDue));
    }

    [Fact]
    public async Task Quarterly_WithTheSwitchOff_KeepsTheOldFigures()
    {
        var schedule = (await Estimate(perPeriod: false).CalculateRepaymentScheduleAsync(
            Request(repayments: 4, every: 3, interestType: 1, amortization: 0))).Value;

        Assert.Equal(48_000m, schedule.TotalInterest);
    }

    [Fact]
    public async Task Monthly_IsTheSameEitherWay()
    {
        var on = (await Estimate(true).CalculateRepaymentScheduleAsync(Request(repayments: 12, every: 1))).Value;
        var off = (await Estimate(false).CalculateRepaymentScheduleAsync(Request(repayments: 12, every: 1))).Value;

        Assert.Equal(off.TotalInterest, on.TotalInterest);
        Assert.Equal(12_000m, on.Installments[0].InterestDue);
    }

    [Theory]
    [InlineData(2, 3, 3, 12, 0.03)]       // months, every 3, per year
    [InlineData(2, 1, 2, 1, 0.01)]        // months, every 1, quoted per month
    [InlineData(2, 3, 2, 1, 0.03)]        // months, every 3, quoted per month
    [InlineData(1, 2, 3, 36.5, 0.014)]    // weeks, every 2: 14 days of 36.5% a year
    [InlineData(0, 10, 3, 36.5, 0.01)]    // days, every 10
    public void PeriodicRate_ScalesTheRateToTheRepaymentPeriod(
        int frequencyType, int every, int rateFrequency, double rate, double expected)
    {
        var request = Request(repayments: 4, every: every, frequencyType: frequencyType, rate: (decimal)rate, rateFrequency: rateFrequency);

        Assert.Equal((decimal)expected, Math.Round(MockFineractDirectService.PeriodicRate(request, perPeriod: true), 6));
    }

    [Fact]
    public async Task Weekly_StepsInWeeks()
    {
        var schedule = (await Estimate(true).CalculateRepaymentScheduleAsync(
            Request(repayments: 4, every: 2, frequencyType: 1))).Value;

        Assert.Equal(new DateTime(2027, 1, 29), schedule.Installments[0].DueDate);
        Assert.Equal(new DateTime(2027, 3, 12), schedule.Installments[^1].DueDate);
    }

    [Fact]
    public async Task CoreBankingFallback_UsesTheSwitch()
    {
        // The real client's own estimate (no product id), with the switch read from the registry.
        var client = new HttpClient(new NoCalls()) { BaseAddress = new Uri("https://core-banking.test/core_banking/api/") };
        var service = new FineractDirectService(client, NullLogger<FineractDirectService>.Instance,
            new TestSwitches(FinancialSwitchNames.PerPeriodEstimateRate));

        var schedule = (await service.CalculateRepaymentScheduleAsync(
            Request(repayments: 4, every: 3, interestType: 1, amortization: 0))).Value;

        Assert.False(schedule.FromCoreBanking);
        Assert.Equal(144_000m, schedule.TotalInterest);
    }

    [Fact]
    public void Switches_AreRegistered_UnderEstimateCorrections()
    {
        // Each is a financial switch now, registered off and turned on by two people (CRMSQA#8).
        foreach (var name in new[]
                 {
                     FinancialSwitchNames.PerPeriodEstimateRate, FinancialSwitchNames.CoreBankingScheduleDownload,
                     FinancialSwitchNames.StoredKfsDownload, FinancialSwitchNames.NampPortalInstalmentAsLetter,
                     FinancialSwitchNames.NampRequireInterestRate, FinancialSwitchNames.ProductMethodWording,
                 })
            Assert.Equal(FinancialSwitchNames.Groups.EstimateCorrections, FinancialSwitchNames.Find(name)!.Group);
    }

    private sealed class NoCalls : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
    }
}
