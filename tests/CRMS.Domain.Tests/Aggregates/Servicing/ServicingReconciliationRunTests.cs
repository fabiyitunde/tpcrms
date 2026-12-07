using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Servicing;

/// <summary>When a reconciliation run counts as still going: the rule the server's launcher applies and
/// the Servicing Reconciliation page shares (CRMSQA#14).</summary>
public class ServicingReconciliationRunTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_running_run_started_within_the_stale_window_counts_as_running()
    {
        Assert.True(ServicingReconciliationRun.CountsAsRunning(ServicingReconciliationRunStatus.Running, Now.AddMinutes(-5), Now));
        Assert.True(ServicingReconciliationRun.CountsAsRunning(ServicingReconciliationRunStatus.Running, Now - ServicingReconciliationRun.StaleAfter, Now));
    }

    [Fact]
    public void A_running_row_older_than_the_stale_window_died_with_its_server_and_does_not_count()
    {
        Assert.False(ServicingReconciliationRun.CountsAsRunning(
            ServicingReconciliationRunStatus.Running, Now - ServicingReconciliationRun.StaleAfter - TimeSpan.FromMinutes(1), Now));
    }

    [Theory]
    [InlineData(ServicingReconciliationRunStatus.Completed)]
    [InlineData(ServicingReconciliationRunStatus.Failed)]
    public void A_finished_run_never_counts(ServicingReconciliationRunStatus status)
    {
        Assert.False(ServicingReconciliationRun.CountsAsRunning(status, Now.AddMinutes(-1), Now));
    }
}
