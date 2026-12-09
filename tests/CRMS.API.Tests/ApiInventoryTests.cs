using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CRMS.API.Controllers;
using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CRMS.API.Tests;

/// <summary>
/// CRMS-LR-018 §17 (L18-API, INT-022, INT-023, DOD-10): the API contract inventory, generated from the controllers themselves, and
/// the contract tests that keep the CRMSQA #1 to #4 endpoints backward compatible.
/// <para>
/// The inventory in docs/loan-repayment/lr-018-integration.md is this class's output: a controller or action added, removed, or given
/// other roles or another way of signing in, fails <see cref="L18_API_the_inventory_in_the_document_is_the_one_the_code_gives"/> until
/// the document is regenerated (set LR018_WRITE=1 and run this class), so the document cannot drift from the code.
/// </para>
/// <para>
/// The frozen contracts (tests/CRMS.API.Tests/Contracts/lr018-frozen-contracts.json) are the #1 to #4 operations' fields as they were
/// when CRMS-LR-018 was built. A field may be added; a field, an operation or a way of signing in may not be removed or changed
/// without a new versioned route (the deprecation policy in the document).
/// </para>
/// </summary>
public class ApiInventoryTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private JsonElement _doc;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(CustomerCheckController).Assembly);
        builder.Services.AddCrmsOpenApi();
        _app = builder.Build();
        _app.MapOpenApi();
        await _app.StartAsync();
        _doc = JsonDocument.Parse(await _app.GetTestClient().GetStringAsync("/openapi/v1.json")).RootElement;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CRMS.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not find the repository root (CRMS.slnx).");
    }

    private static bool Write => Environment.GetEnvironmentVariable("LR018_WRITE") == "1";

    // ── The inventory ─────────────────────────────────────────────────────────────────────────────

    public sealed record InventoryRow(string Method, string Route, string Controller, string Action, string Audience, string Auth,
        string Version, string Request, string Response, string Issue);

    /// <summary>The routes CRMSQA #1 to #4 own, and which issue: they are the contract LR-018 keeps backward compatible.</summary>
    public static readonly IReadOnlyDictionary<string, string> LegacyContract = new Dictionary<string, string>
    {
        ["POST v1/credit-profiles"] = "#1 #2 #3",
        ["POST v1/credit-profiles/{reference}/token"] = "#1 #3",
        ["GET v1/credit-profiles/{reference}/status"] = "#1 #3",
        ["POST api/v1/party-exposure/lookup"] = "#4",
        ["POST api/v1/party-exposure/lookup-batch"] = "#4",
        ["GET api/v1/party-exposure/lookup-batch/{batchId:guid}"] = "#4",
        ["POST api/v1/customer-credit-check"] = "#4 (uses)",
        ["GET api/v1/customer-credit-check/{jobId}"] = "#4 (uses)",
        ["POST api/v1/customer-credit-check/history"] = "#4 (uses)",
    };

    private static string TypeName(Type? t)
    {
        if (t is null) return "";
        if (t.IsGenericType)
            return $"{t.Name[..t.Name.IndexOf('`')]}<{string.Join(", ", t.GetGenericArguments().Select(TypeName))}>";
        return t.Name;
    }

    public static List<InventoryRow> Inventory()
    {
        var rows = new List<InventoryRow>();
        var controllers = typeof(CustomerCheckController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && t.GetCustomAttribute<ApiControllerAttribute>() is not null);
        foreach (var c in controllers)
        {
            var name = c.Name.Replace("Controller", "");
            var prefix = (c.GetCustomAttribute<RouteAttribute>()?.Template ?? "").Replace("[controller]", name);
            var audience = CrmsOpenApi.Tags.TryGetValue(name, out var tag) ? tag.Group : "(untagged)";
            foreach (var m in c.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                foreach (var http in m.GetCustomAttributes<HttpMethodAttribute>())
                {
                    var template = http.Template is null ? prefix : http.Template.StartsWith("~/") ? http.Template[2..] : http.Template.StartsWith('/') ? http.Template.TrimStart('/')
                        : string.IsNullOrEmpty(prefix) ? http.Template : $"{prefix}/{http.Template}";
                    template = template.Replace("[action]", m.Name).Replace("[controller]", name);
                    foreach (var verb in http.HttpMethods)
                    {
                        var key = $"{verb} {template}";
                        rows.Add(new InventoryRow(verb, template, name, m.Name, audience, Auth(c, m), Version(template),
                            Request(m), Response(m), LegacyContract.TryGetValue(key, out var issue) ? issue : ""));
                    }
                }
            }
        }
        return rows.OrderBy(r => r.Audience, StringComparer.Ordinal).ThenBy(r => r.Route, StringComparer.Ordinal)
            .ThenBy(r => r.Method, StringComparer.Ordinal).ToList();
    }

    private static string Auth(Type c, MethodInfo m)
    {
        var parts = new List<string>();
        var anonymous = m.GetCustomAttribute<AllowAnonymousAttribute>() is not null || c.GetCustomAttribute<AllowAnonymousAttribute>() is not null;
        var apiKey = m.GetCustomAttribute<ApiKeyAuthAttribute>() ?? c.GetCustomAttribute<ApiKeyAuthAttribute>();
        var authorize = c.GetCustomAttributes<AuthorizeAttribute>().Concat(m.GetCustomAttributes<AuthorizeAttribute>()).ToList();
        if (apiKey is not null) parts.Add("X-Api-Key");
        else if (anonymous) parts.Add("none");
        else if (authorize.Count > 0)
        {
            var roles = authorize.Where(a => !string.IsNullOrWhiteSpace(a.Roles)).Select(a => a.Roles!.Replace(" ", "")).ToList();
            var policies = authorize.Where(a => !string.IsNullOrWhiteSpace(a.Policy)).Select(a => "policy " + a.Policy).ToList();
            parts.Add("Bearer" + (roles.Count > 0 ? $" ({string.Join("; ", roles)})" : "") + (policies.Count > 0 ? $" [{string.Join(", ", policies)}]" : ""));
        }
        else parts.Add("none");
        var guard = m.GetCustomAttribute<PortalInboundGuardAttribute>() ?? c.GetCustomAttribute<PortalInboundGuardAttribute>();
        if (guard is not null) parts.Add($"PortalInboundGuard({guard.Group})");
        if ((m.GetCustomAttribute<DevelopmentOnlyAttribute>() ?? c.GetCustomAttribute<DevelopmentOnlyAttribute>()) is not null) parts.Add("Development only");
        return string.Join(" + ", parts);
    }

    private static string Version(string route)
    {
        var seg = route.Split('/').FirstOrDefault(s => s.Length > 1 && s[0] == 'v' && s[1..].All(char.IsDigit));
        return seg ?? "unversioned";
    }

    private static string Request(MethodInfo m)
    {
        var doc = m.GetCustomAttribute<RequestBodyDocAttribute>();
        if (doc is not null) return TypeName(doc.Type);
        var body = m.GetParameters().FirstOrDefault(p => p.GetCustomAttribute<FromBodyAttribute>() is not null);
        return body is null ? "" : TypeName(body.ParameterType);
    }

    private static string Response(MethodInfo m) =>
        TypeName(m.GetCustomAttributes<ProducesResponseTypeAttribute>().FirstOrDefault(p => p.StatusCode is >= 200 and < 300)?.Type);

    public static string InventoryMarkdown()
    {
        var sb = new StringBuilder();
        var rows = Inventory();
        sb.AppendLine($"{rows.Count} operations in {rows.Select(r => r.Controller).Distinct().Count()} controllers.");
        sb.AppendLine();
        foreach (var group in rows.GroupBy(r => r.Audience))
        {
            sb.AppendLine($"#### {group.Key}");
            sb.AppendLine();
            sb.AppendLine("| Method | Route | Controller.Action | Auth | Version | Request | Response | #1-#4 |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var r in group)
                sb.AppendLine($"| {r.Method} | `{r.Route}` | {r.Controller}.{r.Action} | {Esc(r.Auth)} | {r.Version} | {Esc(r.Request)} | {Esc(r.Response)} | {r.Issue} |");
            sb.AppendLine();
        }
        return sb.ToString().Replace("\r\n", "\n").TrimEnd() + "\n";
    }

    private static string Esc(string s) => s.Replace("|", "\\|").Replace("<", "&lt;").Replace(">", "&gt;");

    private const string Start = "<!-- api-inventory:start (generated by tests/CRMS.API.Tests/ApiInventoryTests.cs; do not edit by hand) -->";
    private const string End = "<!-- api-inventory:end -->";

    [Fact]
    public void L18_API_the_inventory_in_the_document_is_the_one_the_code_gives()
    {
        var path = Path.Combine(RepoRoot(), "docs", "loan-repayment", "lr-018-integration.md");
        var doc = File.ReadAllText(path).Replace("\r\n", "\n");
        var s = doc.IndexOf(Start, StringComparison.Ordinal);
        var e = doc.IndexOf(End, StringComparison.Ordinal);
        Assert.True(s >= 0 && e > s, "The document has lost its inventory markers.");
        var generated = InventoryMarkdown();
        var current = doc[(s + Start.Length)..e].Trim('\n') + "\n";
        if (Write && current != generated)
        {
            File.WriteAllText(path, doc[..(s + Start.Length)] + "\n" + generated + doc[e..]);
            return;
        }
        Assert.True(current == generated, "The API inventory in docs/loan-repayment/lr-018-integration.md is out of date. Run this test with LR018_WRITE=1.");
    }

    [Fact]
    public void L18_API_every_operation_is_inventoried_with_an_audience_a_way_of_signing_in_and_a_version()
    {
        var rows = Inventory();
        Assert.NotEmpty(rows);
        Assert.All(rows, r =>
        {
            Assert.NotEqual("(untagged)", r.Audience);
            Assert.False(string.IsNullOrWhiteSpace(r.Auth));
            Assert.False(string.IsNullOrWhiteSpace(r.Version));
        });
        // Every route in the OpenAPI document is in the inventory, and the other way round.
        var documented = _doc.GetProperty("paths").EnumerateObject()
            .SelectMany(p => p.Value.EnumerateObject().Where(o => o.Name is "get" or "post" or "put" or "patch" or "delete")
                .Select(o => $"{o.Name.ToUpperInvariant()} {Normalise(p.Name)}")).ToHashSet();
        var inventoried = rows.Select(r => $"{r.Method} {Normalise("/" + r.Route)}").ToHashSet();
        Assert.Empty(documented.Except(inventoried));
        Assert.Empty(inventoried.Except(documented));
    }

    /// <summary>"/api/v1/x/{id:guid}" and "/api/v1/X/{id}" compare equal.</summary>
    private static string Normalise(string route) =>
        System.Text.RegularExpressions.Regex.Replace(route, @"\{(\w+)(:[^}]+)?\??\}", "{$1}").ToLowerInvariant();

    [Fact]
    public void INT_022_the_1_to_4_routes_are_all_still_served_by_the_partner_key_on_version_1()
    {
        var rows = Inventory();
        foreach (var (key, _) in LegacyContract)
        {
            var row = Assert.Single(rows, r => $"{r.Method} {r.Route}" == key);
            Assert.StartsWith("X-Api-Key", row.Auth);
            Assert.Equal("v1", row.Version);
        }
        Assert.Contains("PortalInboundGuard(submissions)", Assert.Single(rows, r => r.Route == "v1/credit-profiles").Auth);
    }

    // ── The frozen #1 to #4 contracts (INT-022, INT-023) ──────────────────────────────────────────

    private static string ContractsPath() => Path.Combine(RepoRoot(), "tests", "CRMS.API.Tests", "Contracts", "lr018-frozen-contracts.json");

    private JsonElement Schema(JsonElement s)
    {
        if (s.TryGetProperty("$ref", out var r))
            return _doc.GetProperty("components").GetProperty("schemas").GetProperty(r.GetString()!.Split('/')[^1]);
        return s;
    }

    private void Fields(JsonElement schema, string prefix, SortedSet<string> into, int depth)
    {
        if (depth > 5) return;
        schema = Schema(schema);
        if (schema.TryGetProperty("items", out var items)) { Fields(items, prefix + "[]", into, depth + 1); return; }
        foreach (var combine in new[] { "allOf", "oneOf", "anyOf" })
            if (schema.TryGetProperty(combine, out var parts))
                foreach (var p in parts.EnumerateArray()) Fields(p, prefix, into, depth + 1);
        if (!schema.TryGetProperty("properties", out var props)) return;
        foreach (var p in props.EnumerateObject())
        {
            var path = prefix.Length == 0 ? p.Name : $"{prefix}.{p.Name}";
            into.Add(path);
            Fields(p.Value, path, into, depth + 1);
        }
    }

    private JsonObject Snapshot()
    {
        var result = new JsonObject();
        foreach (var path in _doc.GetProperty("paths").EnumerateObject())
        foreach (var op in path.Value.EnumerateObject().Where(o => o.Name is "get" or "post"))
        {
            var key = $"{op.Name.ToUpperInvariant()} {path.Name.TrimStart('/')}";
            var legacy = LegacyContract.Keys.FirstOrDefault(k => Normalise("/" + k.Split(' ', 2)[1]) == Normalise(path.Name)
                                                                && k.StartsWith(op.Name.ToUpperInvariant() + " "));
            if (legacy is null) continue;
            var security = op.Value.TryGetProperty("security", out var sec)
                ? sec.EnumerateArray().SelectMany(x => x.EnumerateObject().Select(y => y.Name)).OrderBy(x => x).ToList()
                : [];
            var request = new SortedSet<string>(StringComparer.Ordinal);
            if (op.Value.TryGetProperty("requestBody", out var rb) && rb.TryGetProperty("content", out var rc))
                foreach (var ct in rc.EnumerateObject())
                    if (ct.Value.TryGetProperty("schema", out var s)) Fields(s, "", request, 0);
            var response = new SortedSet<string>(StringComparer.Ordinal);
            if (op.Value.GetProperty("responses").TryGetProperty("200", out var ok) && ok.TryGetProperty("content", out var oc))
                foreach (var ct in oc.EnumerateObject())
                    if (ct.Value.TryGetProperty("schema", out var s)) Fields(s, "", response, 0);
            result[legacy] = new JsonObject
            {
                ["security"] = new JsonArray(security.Select(x => (JsonNode)x).ToArray()),
                ["request"] = new JsonArray(request.Select(x => (JsonNode)x).ToArray()),
                ["response"] = new JsonArray(response.Select(x => (JsonNode)x).ToArray()),
            };
        }
        return result;
    }

    [Fact]
    public void INT_022_and_INT_023_and_DOD_10_no_field_operation_or_way_of_signing_in_of_the_1_to_4_contracts_was_removed_or_changed()
    {
        var now = Snapshot();
        var path = ContractsPath();
        if (Write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, now.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        var frozen = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(LegacyContract.Count, frozen.Count);
        var problems = new List<string>();
        foreach (var (op, was) in frozen)
        {
            if (now[op] is not JsonObject current) { problems.Add($"{op}: operation removed"); continue; }
            if (current["security"]!.ToJsonString() != was!["security"]!.ToJsonString()) problems.Add($"{op}: signing in changed");
            foreach (var part in new[] { "request", "response" })
            {
                var have = current[part]!.AsArray().Select(x => (string)x!).ToHashSet();
                foreach (var field in was[part]!.AsArray().Select(x => (string)x!))
                    if (!have.Contains(field)) problems.Add($"{op}: {part} field {field} removed");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
