using System.Diagnostics;
using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using static CRMS.Infrastructure.Tests.Portfolio.PortfolioHarness;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>
/// CRMS-LR-017 PORT-027 and P-PERF in process: a portfolio of 1,500 facilities is taken a page at a time and read back by paginated,
/// filtered queries, with the totals exact. The p95 targets on staging-sized data are measured on TEST (docs/loan-repayment), not here:
/// the in-memory database says nothing about MySQL's timings.
/// </summary>
public class PortfolioPerformanceTests
{
    [Fact]
    public async Task PORT_027_and_P_PERF_a_large_portfolio_is_taken_in_pages_and_read_back_paginated_with_exact_totals()
    {
        var h = new PortfolioHarness(nameof(PORT_027_and_P_PERF_a_large_portfolio_is_taken_in_pages_and_read_back_paginated_with_exact_totals));
        h.Snapshots.PageSize = 250;
        const int count = 1_500;
        var facilities = new List<CreditFacility>();
        for (var i = 0; i < count; i++)
        {
            var f = CreditFacility.Create(new CreditFacilityOrigin(FacilityTrack.Rhshf, Guid.NewGuid(), 1, $"P-{i:D5}", $"P-{i:D5}", $"FAC {i}", $"FAC-{i}",
                FacilityBorrowerType.Fac, "RH-SHF", i % 2 == 0 ? "2026-DRY" : "2026-WET", null, null, null, 77, "RHSHF", "NGN", 1_000_000m, 1_000_000m, null)).Value;
            f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, null, null, CbsLoanId: 100_000 + i, Principal: 1_000_000m,
                DisbursedOn: new DateOnly(2026, 9, 1)));
            facilities.Add(f);
        }
        h.Db.CreditFacilities.AddRange(facilities);
        h.Db.SaveChanges();
        foreach (var f in facilities)
            h.Db.LoanBalanceProjections.Add(LoanBalanceProjection.Available(f.Id, 1, Now.AddHours(-1), new LoanBalanceFigures("NGN", f.CbsLoanId, 300, "Active",
                1_000_000m, 1_000_000m, 900_000m, 0m, 0m, 0m, 900_000m, null, null, null, null, 0m, null, null, null, null, null, null), ServicingReconciliationStatus.Clean,
                0, 1, "perf"));
        h.Db.SaveChanges();

        var watch = Stopwatch.StartNew();
        var s = await h.SnapshotAsync();
        var build = watch.Elapsed;
        watch.Restart();
        var summary = await h.Ok(h.Queries.GetSummaryAsync(Exec, "MD", PortfolioFilterInput.None));
        var page = await h.Ok(h.Queries.GetFacilitiesAsync(Exec, "MD", new PortfolioFilterInput(Season: "2026-WET"), 3, 100, "reference"));
        var read = watch.Elapsed;

        Assert.Equal(count, s.Facilities);
        Assert.Equal(count * 900_000m, summary.ByCurrency.Single().OutstandingPrincipal);
        Assert.Equal(count / 2, page.Total);
        Assert.Equal(100, page.Rows.Count);
        Assert.Equal("P-00401", page.Rows[0].FacilityReference);
        Assert.True((await h.Ok(h.Queries.GetFacilitiesAsync(Exec, "MD", PortfolioFilterInput.None, 1, 10_000, null))).Rows.Count <= 500);   // pages are bounded
        Assert.True(build < TimeSpan.FromMinutes(2), $"Snapshot took {build}");
        Assert.True(read < TimeSpan.FromSeconds(30), $"Reads took {read}");
    }
}
