using CRMS.Infrastructure.ExternalServices.FineractDirect;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing.Schedules;

/// <summary>
/// CRMS-LR-004 golden masters on the sandbox's own calculator (calculateLoanSchedule computes and stores
/// nothing). Never in the default test filter. Each case needs a sandbox product set up with the case's
/// settings (day count, rounding, method), named in appsettings.test.json or the environment as
/// FineractDirect:GoldenMaster:&lt;case id&gt; = product id, plus FineractDirect:TestClientId. A case without a
/// product is skipped and listed. Each answer is compared line by line with the expected figures the
/// simulator test pins (themselves checked against the independent reference), and every difference is
/// printed for the reconciliation table in docs/loan-repayment/lr-004-schedules.md.
/// <para>
/// AM-002K (the PM's example to the kobo) needs a product with no instalment rounding, which the sandbox does
/// not have yet: BOA's core banking team is asked to set one up (see the doc note).
/// </para>
/// </summary>
public class AmortisationGoldenMasterLiveIntegrationTests
{
    private readonly ITestOutputHelper _output;
    private readonly IConfiguration _config;

    public AmortisationGoldenMasterLiveIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        _config = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.test.json", optional: true)
            .AddEnvironmentVariables()
            .Build();
    }

    [SkippableFact]
    public async Task GoldenMaster_LiveIntegration_every_configured_case_matches_the_reference()
    {
        var section = _config.GetSection("FineractDirect");
        Skip.If(string.IsNullOrWhiteSpace(section["BaseUrl"]), "FineractDirect:BaseUrl not configured");
        long.TryParse(section["TestClientId"], out var clientId);
        Skip.If(clientId <= 0, "FineractDirect:TestClientId not configured");

        var settings = new FineractDirectSettings
        {
            BaseUrl = section["BaseUrl"]!,
            Username = section["Username"] ?? "",
            Password = section["Password"] ?? "",
            TenantId = section["TenantId"] ?? "bankofagriculture",
            TimeoutSeconds = 60,
        };
        var http = new HttpClient(new FineractDirectAuthHandler(Options.Create(settings), new Mock<ILogger<FineractDirectAuthHandler>>().Object)
        {
            InnerHandler = new HttpClientHandler(),
        })
        { BaseAddress = new Uri(settings.BaseUrl.TrimEnd('/') + "/") };

        var ran = 0;
        var failures = new List<string>();
        foreach (var c in GoldenMasterCatalogue.Cases)
        {
            if (!int.TryParse(section[$"GoldenMaster:{c.Id}"], out var productId))
            {
                _output.WriteLine($"{c.Id}: skipped, no sandbox product configured (FineractDirect:GoldenMaster:{c.Id}).");
                continue;
            }
            var body = new Dictionary<string, object>(c.Request) { ["productId"] = productId, ["clientId"] = clientId };
            var (live, error) = await GoldenMasterCatalogue.CalculateAsync(http, body);
            if (live is null)
            {
                failures.Add($"{c.Id}: refused by the sandbox: {error}");
                continue;
            }

            var sim = new CoreBankingSimulator { Calendar = c.Calendar ?? SimCalendar.AllDays };
            sim.AddLoanProduct(c.Product);
            var (expected, _) = await GoldenMasterCatalogue.CalculateAsync(sim.CreateHttpClient(), c.Request);
            ran++;
            _output.WriteLine($"{c.Id} {c.Scenario}: total interest live {live.TotalInterest:N2}, expected {expected!.TotalInterest:N2}");
            foreach (var (e, l) in expected.Rows.Zip(live.Rows))
            {
                var diff = l.Total - e.Total;
                _output.WriteLine($"  #{e.Period} due {l.Due:yyyy-MM-dd} principal {l.Principal:N2} interest {l.Interest:N2} total {l.Total:N2} " +
                                  $"(expected {e.Total:N2}, difference {diff:N2})");
                if (l.Due != e.Due || l.Principal != e.Principal || l.Interest != e.Interest)
                    failures.Add($"{c.Id} line {e.Period}: live {l.Due:yyyy-MM-dd} {l.Principal:N2}/{l.Interest:N2}, expected {e.Due:yyyy-MM-dd} {e.Principal:N2}/{e.Interest:N2}");
            }
            if (expected.Rows.Count != live.Rows.Count)
                failures.Add($"{c.Id}: {live.Rows.Count} lines live, {expected.Rows.Count} expected");
        }

        _output.WriteLine($"{ran} case(s) run on the sandbox.");
        Skip.If(ran == 0, "No golden-master product is configured on the sandbox yet.");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
