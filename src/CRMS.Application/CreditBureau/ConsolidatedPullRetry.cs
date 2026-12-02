using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.CreditBureau;

/// <summary>
/// The one retry rule for SmartComply's consolidated credit calls. SmartComply answers 503
/// bureau_unavailable (or lookup_in_progress, a timeout, a dropped connection) when a bureau link is
/// slow, and on 2026-12-02 one call in two did so before the next attempt succeeded. None of those
/// answers is billed, so trying once more costs nothing, and an officer would otherwise see a failed
/// check on a healthy day and have to run it again by hand. Anything SmartComply answers with a
/// report, a not-found, a rejected key or a wallet shortfall is final and never retried.
/// </summary>
public static class ConsolidatedPullRetry
{
    /// <summary>The answer that stands, and what each earlier attempt said.</summary>
    public sealed record Outcome(SmartComplyCreditPull Final, IReadOnlyList<string> EarlierErrors)
    {
        public int Attempts => EarlierErrors.Count + 1;
    }

    public static async Task<Outcome> RunAsync(
        Func<CancellationToken, Task<SmartComplyCreditPull>> pull, ICreditBureauOptions options, ILogger logger, string what, CancellationToken ct)
    {
        var maxAttempts = 1 + Math.Clamp(options.ConsolidatedRetryAttempts, 0, 5);
        var delay = TimeSpan.FromSeconds(Math.Clamp(options.ConsolidatedRetryDelaySeconds, 0, 60));
        var earlier = new List<string>();
        for (var attempt = 1; ; attempt++)
        {
            var result = await pull(ct);
            if (!result.Retryable || attempt >= maxAttempts)
                return new Outcome(result, earlier);

            earlier.Add(result.ErrorMessage ?? result.ErrorCode ?? $"HTTP {result.HttpStatus}");
            logger.LogWarning("SmartComply {What}: attempt {Attempt} of {Max} answered {Code} after {Ms} ms; trying again in {Delay}s",
                what, attempt, maxAttempts, result.ErrorCode, result.DurationMs, delay.TotalSeconds);
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, ct);
        }
    }
}
