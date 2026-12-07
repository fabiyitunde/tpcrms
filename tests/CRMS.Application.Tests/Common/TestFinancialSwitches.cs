using CRMS.Application.Servicing;

namespace CRMS.Application.Tests.Common;

/// <summary>Financial switches for tests: on only when named, whatever the programme or product.</summary>
internal sealed class TestFinancialSwitches(params string[] on) : IFinancialSwitches
{
    public HashSet<string> On { get; } = [.. on];

    public Task<bool> IsOnAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default) =>
        Task.FromResult(On.Contains(name));
}
