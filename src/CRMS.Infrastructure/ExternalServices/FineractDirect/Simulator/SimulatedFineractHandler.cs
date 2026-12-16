using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;

/// <summary>
/// Core banking's REST surface over a <see cref="CoreBankingSimulator"/>: the endpoints and JSON shapes
/// the CRMS calls, so <see cref="FineractDirectService"/> (and anything written later against the same
/// endpoints) runs against the simulator exactly as it runs against the sandbox. Plug it in as the
/// HttpClient's primary handler.
/// <para>
/// Endpoints: authentication; loanproducts[/{id}]; clients/{id}[/accounts]; tp/clients/find;
/// tp/savingsaccounts/byexternalId/{x}; loans (create, ?externalId=, ?command=calculateLoanSchedule);
/// loans/{id} (GET with associations=transactions,repaymentSchedule; approve, disburse,
/// disburseToSavings); loans/{id}/transactions?command=repayment; loans/{id}/transactions/{txId}
/// (GET; ?command=undo); journalentries; standinginstructionrunhistory; rescheduleloans (create, GET,
/// ?command=approve|reject).
/// </para>
/// </summary>
public sealed class SimulatedFineractHandler : HttpMessageHandler
{
    private readonly CoreBankingSimulator _sim;

    public SimulatedFineractHandler(CoreBankingSimulator simulator) => _sim = simulator;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        var idempotencyKey = request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.FirstOrDefault() : null;
        var path = RelativePath(request.RequestUri!);
        _sim.RecordCall(new SimulatedCall(request.Method.Method, path + request.RequestUri!.Query, body, idempotencyKey, _sim.UtcNow()));

        var query = ParseQuery(request.RequestUri!.Query);
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var json = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body) as JsonObject;

        var operation = OperationOf(request.Method, segments, query);
        if (operation is not null && _sim.TakeRejection(operation) is { } rejection)
            return Error(rejection.Status, "error.msg.simulated.rejection", rejection.Message);

        var response = Route(request.Method, segments, query, json, idempotencyKey);

        // Committed, then the answer is lost: the caller sees what a timed-out HttpClient sees.
        if (operation is not null && response.IsSuccessStatusCode && _sim.TakeTimeoutAfterCommit(operation))
            throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.",
                new TimeoutException("The operation was canceled."));

        return response;
    }

    private static string? OperationOf(HttpMethod method, string[] s, Dictionary<string, string> q)
    {
        var command = q.GetValueOrDefault("command");
        // Reschedule writes: "reschedule" (create), "reschedule-approve", "reschedule-reject".
        if (method == HttpMethod.Post && s.Length > 0 && s[0].Equals("rescheduleloans", StringComparison.OrdinalIgnoreCase))
            return s.Length == 1 ? "reschedule" : $"reschedule-{command?.ToLowerInvariant()}";
        // Reads that can be made to fail (RejectNext): "read" is GET loans/{id}, "lookup" is GET loans?externalId=.
        if (method == HttpMethod.Get && s.Length > 0 && s[0].Equals("loans", StringComparison.OrdinalIgnoreCase))
            return s.Length == 2 ? "read" : s.Length == 1 && q.ContainsKey("externalId") ? "lookup" : null;
        // "commandlog" is GET audits or makercheckers: core banking's command log.
        if (method == HttpMethod.Get && s.Length == 1 && (s[0].Equals("audits", StringComparison.OrdinalIgnoreCase)
                                                          || s[0].Equals("makercheckers", StringComparison.OrdinalIgnoreCase)))
            return "commandlog";
        if (method != HttpMethod.Post || s.Length == 0 || !s[0].Equals("loans", StringComparison.OrdinalIgnoreCase)) return null;
        if (s.Length == 1) return string.Equals(command, "calculateLoanSchedule", StringComparison.OrdinalIgnoreCase) ? null : "create";
        if (s.Length == 2) return command?.ToLowerInvariant() switch
        {
            "approve" => "approve",
            "disburse" or "disbursetosavings" => "disburse",
            _ => command,
        };
        if (s.Length == 3 && s[2].Equals("transactions", StringComparison.OrdinalIgnoreCase)) return command ?? "transaction";
        if (s.Length == 3 && s[2].Equals("charges", StringComparison.OrdinalIgnoreCase)) return "charge";
        // An adjust (a partial reversal, CRMS-LR-014) is POST loans/{id}/transactions/{txId} with no command.
        if (s.Length == 4) return command ?? "adjust";
        return null;
    }

    private HttpResponseMessage Route(HttpMethod method, string[] s, Dictionary<string, string> q, JsonObject? body, string? idempotencyKey)
    {
        if (s.Length == 0) return NotFound("No resource.");
        var root = s[0].ToLowerInvariant();

        if (root == "authentication")
            return Ok(new JsonObject { ["username"] = "simulator", ["userId"] = 1, ["base64EncodedAuthenticationKey"] = "c2ltdWxhdG9yOnNpbXVsYXRvcg==", ["authenticated"] = true });

        if (root == "loanproducts" && method == HttpMethod.Get)
        {
            if (s.Length == 1) return Ok(new JsonArray(_sim.Products.Select(p => (JsonNode)ProductJson(p)).ToArray()));
            return int.TryParse(s[1], out var pid) && _sim.FindProduct(pid) is { } product
                ? Ok(ProductJson(product))
                : NotFound($"Loan product with identifier {s[1]} does not exist", "error.msg.loanproduct.id.invalid");
        }

        if (root == "clients" && method == HttpMethod.Get && s.Length >= 2 && long.TryParse(s[1], out var clientId))
        {
            var client = _sim.FindClient(clientId);
            if (client is null) return NotFound($"Client with identifier {clientId} does not exist", "error.msg.client.id.invalid");
            if (s.Length == 2) return Ok(ClientJson(client));
            if (s.Length == 3 && s[2].Equals("accounts", StringComparison.OrdinalIgnoreCase)) return Ok(AccountsJson(client.Id));
        }

        if (root == "tp" && s.Length >= 2)
        {
            if (s[1].Equals("clients", StringComparison.OrdinalIgnoreCase) && s.Length == 3 && s[2].Equals("find", StringComparison.OrdinalIgnoreCase) && method == HttpMethod.Post)
                return Ok(FindClients(body));
            if (s[1].Equals("savingsaccounts", StringComparison.OrdinalIgnoreCase) && s.Length == 4
                && s[2].Equals("byexternalId", StringComparison.OrdinalIgnoreCase) && method == HttpMethod.Get)
            {
                var savings = _sim.FindSavingsByExternalId(Uri.UnescapeDataString(s[3]));
                return savings is null
                    ? NotFound($"Savings account with external id {s[3]} does not exist", "error.msg.savingsaccount.id.invalid")
                    : Ok(new JsonObject
                    {
                        ["id"] = savings.Id, ["accountNo"] = savings.AccountNo, ["externalId"] = savings.ExternalId,
                        ["clientId"] = savings.ClientId, ["clientName"] = _sim.FindClient(savings.ClientId)?.DisplayName,
                        ["status"] = new JsonObject { ["id"] = 300, ["value"] = "Active" },
                    });
            }
        }

        if (root == "loans") return RouteLoans(method, s, q, body, idempotencyKey);

        if (root == "rescheduleloans") return RouteReschedules(method, s, q, body);

        // Core banking's command log: /audits lists every processing result, /makercheckers only those still waiting.
        if ((root == "audits" || root == "makercheckers") && method == HttpMethod.Get && s.Length == 1)
        {
            long? resourceId = q.TryGetValue("resourceId", out var rid) && long.TryParse(rid, out var rv) ? rv : null;
            var includeJson = string.Equals(q.GetValueOrDefault("includeJson"), "true", StringComparison.OrdinalIgnoreCase);
            var log = _sim.CommandLog(q.GetValueOrDefault("entityName"), resourceId,
                root == "makercheckers" ? SimCommandStatus.AwaitingApproval : null, q.GetValueOrDefault("actionName"));
            return Ok(new JsonArray(log.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id,
                ["actionName"] = c.ActionName,
                ["entityName"] = c.EntityName,
                ["resourceId"] = c.ResourceId,
                ["maker"] = "maker",
                ["madeOnDate"] = new DateTimeOffset(DateTime.SpecifyKind(c.MadeOn, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                ["checker"] = c.CheckedOn is null ? null : "checker",
                ["checkedOnDate"] = c.CheckedOn is { } on ? new DateTimeOffset(DateTime.SpecifyKind(on, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : null,
                ["processingResult"] = c.Status switch
                {
                    SimCommandStatus.AwaitingApproval => "awaiting.approval",
                    SimCommandStatus.Rejected => "rejected",
                    _ => "processed",
                },
                ["commandAsJson"] = includeJson ? c.CommandJson : null,
                ["loanId"] = c.EntityName == "LOAN" ? c.ResourceId : null,
            }).ToArray()));
        }

        if (root == "journalentries" && method == HttpMethod.Get)
        {
            long? loanId = q.TryGetValue("loanId", out var l) && long.TryParse(l, out var lid) ? lid : null;
            int? glAccountId = q.TryGetValue("glAccountId", out var g) && int.TryParse(g, out var gid) ? gid : null;
            var entries = _sim.JournalEntries(loanId, q.GetValueOrDefault("transactionId"), glAccountId);
            return Ok(Page(entries.Select(JournalJson)));
        }

        if (root == "standinginstructionrunhistory" && method == HttpMethod.Get)
        {
            long? cid = q.TryGetValue("clientId", out var c) && long.TryParse(c, out var cv) ? cv : null;
            long? fromAccount = q.TryGetValue("fromAccountId", out var f) && long.TryParse(f, out var fv) ? fv : null;
            var runs = _sim.StandingInstructionRuns(cid, fromAccount,
                ParseDate(q.GetValueOrDefault("fromDate"), q.GetValueOrDefault("dateFormat")),
                ParseDate(q.GetValueOrDefault("toDate"), q.GetValueOrDefault("dateFormat")));
            return Ok(Page(runs.Select(RunJson)));
        }

        return NotFound($"Resource {string.Join('/', s)} is not simulated.");
    }

    private HttpResponseMessage RouteLoans(HttpMethod method, string[] s, Dictionary<string, string> q, JsonObject? body, string? idempotencyKey)
    {
        var command = q.GetValueOrDefault("command");

        if (s.Length == 1 && method == HttpMethod.Get)
        {
            var externalId = q.GetValueOrDefault("externalId");
            var loans = externalId is null ? [] : _sim.FindLoanByExternalId(externalId) is { } found ? [found] : new List<SimLoan>();
            return Ok(Page(loans.Select(l => LoanJson(l, withTransactions: false, withSchedule: false))));
        }

        if (s.Length == 1 && method == HttpMethod.Post)
        {
            if (body is null) return Error(HttpStatusCode.BadRequest, "validation.msg.validation.errors.exist", "The request body is empty.");
            var format = Str(body, "dateFormat");
            var productId = (int)Num(body, "productId");
            var principal = Num(body, "principal");
            var repayments = (int)Num(body, "numberOfRepayments");
            var every = Math.Max(1, (int)Num(body, "repaymentEvery"));
            var ratePerPeriod = Num(body, "interestRatePerPeriod");
            var annual = (int)Num(body, "interestRateFrequencyType") == 2 ? ratePerPeriod * 12m : ratePerPeriod;
            var expected = ParseDate(Str(body, "expectedDisbursementDate"), format) ?? _sim.Today;

            if (ratePerPeriod < 0)
                return Error(HttpStatusCode.BadRequest, "validation.msg.loan.interestRatePerPeriod.not.zero.or.greater",
                    "The parameter `interestRatePerPeriod` must be zero or greater.", "interestRatePerPeriod");

            if (string.Equals(command, "calculateLoanSchedule", StringComparison.OrdinalIgnoreCase))
            {
                var product = _sim.FindProduct(productId);
                if (product is null) return NotFound($"Loan product with identifier {productId} does not exist", "error.msg.loanproduct.id.invalid");
                var terms = TermsFromRequest(body, product, principal, Math.Max(1, repayments), every, annual, expected, format);
                var periods = SimScheduleEngine.Build(terms, _sim.Calendar);
                return Ok(ScheduleJson(principal, periods, includeTotals: true));
            }

            if (_sim.IsHeldForChecker("create"))
            {
                // A parked create has no loan yet: the command log holds it with no resource, under the loan's externalId.
                var snapshot = (JsonObject)body.DeepClone();
                var parked = _sim.Park("CREATE", "LOAN", null, body.ToJsonString(), () =>
                {
                    var made = _sim.CreateLoan((long)Num(snapshot, "clientId"), productId, principal, repayments, every, annual, expected,
                        ParseDate(Str(snapshot, "submittedOnDate"), format) ?? _sim.Today, Str(snapshot, "externalId"),
                        snapshot.TryGetPropertyValue("linkAccountId", out var l2) && l2 is not null ? (long)Num(snapshot, "linkAccountId") : null,
                        snapshot.TryGetPropertyValue("createStandingInstructionAtDisbursement", out var s2) && s2?.GetValue<bool>() == true,
                        _ => TermsFromRequest(snapshot, _sim.FindProduct(productId)!, principal, Math.Max(1, repayments), every, annual, expected, format));
                    return made.IsSuccess ? null : made.Message;
                });
                return Ok(new JsonObject { ["commandId"] = parked.Id, ["rollbackTransaction"] = false });
            }

            var created = _sim.CreateLoan(
                (long)Num(body, "clientId"), productId, principal, repayments, every, annual, expected,
                ParseDate(Str(body, "submittedOnDate"), format) ?? _sim.Today,
                Str(body, "externalId"),
                body.TryGetPropertyValue("linkAccountId", out var link) && link is not null ? (long)Num(body, "linkAccountId") : null,
                body.TryGetPropertyValue("createStandingInstructionAtDisbursement", out var si) && si?.GetValue<bool>() == true,
                _ => TermsFromRequest(body, _sim.FindProduct(productId)!, principal, Math.Max(1, repayments), every, annual, expected, format));
            if (created.IsSuccess) _sim.LogProcessed("CREATE", "LOAN", created.Value!.Id, body.ToJsonString());
            return created.IsSuccess
                ? Ok(new JsonObject { ["officeId"] = 1, ["clientId"] = created.Value!.ClientId, ["loanId"] = created.Value.Id, ["resourceId"] = created.Value.Id })
                : Fail(created);
        }

        if (!long.TryParse(s[1], out var loanId))
            return NotFound($"Loan with identifier {s[1]} does not exist", "error.msg.loan.id.invalid");

        if (s.Length == 2 && method == HttpMethod.Get)
        {
            var loan = _sim.FindLoan(loanId);
            if (loan is null) return NotFound($"Loan with identifier {loanId} does not exist", "error.msg.loan.id.invalid");
            var associations = q.GetValueOrDefault("associations") ?? "";
            var all = associations.Contains("all", StringComparison.OrdinalIgnoreCase);
            return Ok(LoanJson(loan,
                withTransactions: all || associations.Contains("transactions", StringComparison.OrdinalIgnoreCase),
                withSchedule: all || associations.Contains("repaymentSchedule", StringComparison.OrdinalIgnoreCase)));
        }

        if (s.Length == 2 && method == HttpMethod.Post)
        {
            var format = body is null ? null : Str(body, "dateFormat");
            switch (command?.ToLowerInvariant())
            {
                case "approve":
                {
                    if (_sim.IsHeldForChecker("approve"))
                    {
                        var approvedOn = ParseDate(Str(body, "approvedOnDate"), format) ?? _sim.Today;
                        decimal? approvedAmount = body?.ContainsKey("approvedLoanAmount") == true ? Num(body, "approvedLoanAmount") : null;
                        var parked = _sim.Park("APPROVE", "LOAN", loanId, body?.ToJsonString(),
                            () => _sim.Approve(loanId, approvedOn, approvedAmount) is { IsSuccess: false } failed ? failed.Message : null);
                        return Ok(new JsonObject { ["commandId"] = parked.Id, ["rollbackTransaction"] = false });
                    }
                    var r = _sim.Approve(loanId, ParseDate(Str(body, "approvedOnDate"), format) ?? _sim.Today,
                        body?.ContainsKey("approvedLoanAmount") == true ? Num(body, "approvedLoanAmount") : null);
                    if (r.IsSuccess) _sim.LogProcessed("APPROVE", "LOAN", loanId, body?.ToJsonString());
                    return r.IsSuccess ? Ok(CommandJson(r.Value!.ClientId, loanId, loanId)) : Fail(r);
                }
                case "disburse":
                case "disbursetosavings":
                {
                    if (_sim.IsHeldForChecker("disburse"))
                    {
                        // Core banking's maker-checker: parked for a second user, answered with only its commandId.
                        var on = ParseDate(Str(body, "actualDisbursementDate"), format) ?? _sim.Today;
                        decimal? amount = body?.ContainsKey("transactionAmount") == true ? Num(body, "transactionAmount") : null;
                        var toSavings = command.Equals("disburseToSavings", StringComparison.OrdinalIgnoreCase);
                        var externalId = Str(body, "externalId");
                        var parked = _sim.Park(toSavings ? "DISBURSETOSAVINGS" : "DISBURSE", "LOAN", loanId, body?.ToJsonString(),
                            () => _sim.Disburse(loanId, on, amount, toSavings, externalId) is { IsSuccess: false } failed ? failed.Message : null);
                        return Ok(new JsonObject { ["commandId"] = parked.Id, ["rollbackTransaction"] = false });
                    }
                    var r = _sim.Disburse(loanId, ParseDate(Str(body, "actualDisbursementDate"), format) ?? _sim.Today,
                        body?.ContainsKey("transactionAmount") == true ? Num(body, "transactionAmount") : null,
                        toSavings: command.Equals("disburseToSavings", StringComparison.OrdinalIgnoreCase), externalId: Str(body, "externalId"));
                    if (r.IsSuccess) _sim.LogProcessed(command.Equals("disburseToSavings", StringComparison.OrdinalIgnoreCase) ? "DISBURSETOSAVINGS" : "DISBURSE", "LOAN", loanId, body?.ToJsonString());
                    return r.IsSuccess ? Ok(CommandJson(_sim.FindLoan(loanId)!.ClientId, loanId, loanId)) : Fail(r);
                }
                default:
                    return Error(HttpStatusCode.BadRequest, "error.msg.command.unsupported", $"Command '{command}' is not simulated.");
            }
        }

        if (s.Length == 3 && s[2].Equals("charges", StringComparison.OrdinalIgnoreCase))
        {
            if (_sim.FindLoan(loanId) is not { } chargedLoan)
                return NotFound($"Loan with identifier {loanId} does not exist", "error.msg.loan.id.invalid");
            if (method == HttpMethod.Get)
                return Ok(new JsonArray(_sim.ChargesOf(loanId).Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = c.Id,
                    ["chargeId"] = c.ChargeId,
                    ["name"] = $"Charge {c.ChargeId}",
                    ["amount"] = c.Amount,
                    ["dueDate"] = DateJson(c.DueDate),
                    ["externalId"] = c.ExternalId,
                    ["currency"] = new JsonObject { ["code"] = "NGN" },
                }).ToArray()));
            if (method == HttpMethod.Post)
            {
                if (body is null) return Error(HttpStatusCode.BadRequest, "validation.msg.validation.errors.exist", "The request body is empty.");
                var due = ParseDate(Str(body, "dueDate"), Str(body, "dateFormat"));
                if (due is null)
                    return Error(HttpStatusCode.BadRequest, "validation.msg.validation.errors.exist", "The parameter `dueDate` is mandatory.", "dueDate");
                var r = _sim.AddCharge(loanId, (long)Num(body, "chargeId"), due.Value, Num(body, "amount"), Str(body, "externalId"));
                if (!r.IsSuccess) return Fail(r);
                return Ok(CommandJson(chargedLoan.ClientId, loanId, r.Value!.Id));
            }
        }

        if (s.Length >= 3 && s[2].Equals("transactions", StringComparison.OrdinalIgnoreCase))
        {
            if (s.Length == 3 && method == HttpMethod.Post)
            {
                var kind = command?.ToLowerInvariant();
                if (kind is not ("repayment" or "goodwillcredit" or "creditbalancerefund"))
                    return Error(HttpStatusCode.BadRequest, "error.msg.command.unsupported", $"Transaction command '{command}' is not simulated.");
                if (body is null) return Error(HttpStatusCode.BadRequest, "validation.msg.validation.errors.exist", "The request body is empty.");
                var date = ParseDate(Str(body, "transactionDate"), Str(body, "dateFormat"));
                if (date is null)
                    return Error(HttpStatusCode.BadRequest, "validation.msg.validation.errors.exist", "The parameter `transactionDate` is mandatory.", "transactionDate");
                var paymentTypeId = (long)Num(body, "paymentTypeId");
                var paymentType = paymentTypeId switch
                {
                    0 => null,
                    _ when paymentTypeId == SimPaymentType.Cash.Id => SimPaymentType.Cash,
                    _ when paymentTypeId == SimPaymentType.GmpOffset.Id => SimPaymentType.GmpOffset,
                    _ => new SimPaymentType(paymentTypeId, $"Payment type {paymentTypeId}", false),
                };
                var r = kind switch
                {
                    "goodwillcredit" => _sim.GoodwillCredit(loanId, date.Value, Num(body, "transactionAmount"), Str(body, "externalId"), idempotencyKey, paymentType),
                    "creditbalancerefund" => _sim.CreditBalanceRefund(loanId, date.Value, Num(body, "transactionAmount"), Str(body, "externalId"), idempotencyKey, paymentType),
                    _ => _sim.Repay(loanId, date.Value, Num(body, "transactionAmount"), Str(body, "externalId"), idempotencyKey, paymentType),
                };
                if (!r.IsSuccess) return Fail(r);
                var cmd = CommandJson(_sim.FindLoan(loanId)!.ClientId, loanId, r.Value!.Id);
                cmd["changes"] = new JsonObject
                {
                    ["transactionDate"] = Str(body, "transactionDate"),
                    ["transactionAmount"] = r.Value.Amount.ToString(CultureInfo.InvariantCulture),
                    ["externalId"] = r.Value.ExternalId,
                };
                return Ok(cmd);
            }

            if (s.Length == 4 && long.TryParse(s[3], out var txId))
            {
                if (method == HttpMethod.Get)
                {
                    // As core banking: the transaction is read by id; the loan in the path is not checked.
                    var tx = _sim.FindTransaction(txId);
                    return tx is null
                        ? NotFound($"Transaction with identifier {txId} does not exist for loan with identifier {loanId}.", "error.msg.loan.transaction.id.invalid")
                        : Ok(TransactionJson(tx));
                }
                if (method == HttpMethod.Post && string.Equals(command, "undo", StringComparison.OrdinalIgnoreCase))
                {
                    var r = _sim.Undo(loanId, txId);
                    if (!r.IsSuccess) return Fail(r);
                    var cmd = CommandJson(_sim.FindLoan(r.Value!.LoanId)!.ClientId, r.Value.LoanId, r.Value.Id);
                    cmd["changes"] = new JsonObject { ["transactionAmount"] = "0" };
                    return Ok(cmd);
                }
                if (method == HttpMethod.Post && command is null)
                {
                    // Adjust: the transaction is reversed and what is left posted in its place, answered with the original's id.
                    if (body is null) return Error(HttpStatusCode.BadRequest, "validation.msg.validation.errors.exist", "The request body is empty.");
                    var date = ParseDate(Str(body, "transactionDate"), Str(body, "dateFormat"));
                    if (date is null)
                        return Error(HttpStatusCode.BadRequest, "validation.msg.validation.errors.exist", "The parameter `transactionDate` is mandatory.", "transactionDate");
                    var ptId = (long)Num(body, "paymentTypeId");
                    var pt = ptId == 0 ? null : ptId == SimPaymentType.Cash.Id ? SimPaymentType.Cash : ptId == SimPaymentType.GmpOffset.Id ? SimPaymentType.GmpOffset
                        : new SimPaymentType(ptId, $"Payment type {ptId}", false);
                    var r = _sim.Adjust(loanId, txId, date.Value, Num(body, "transactionAmount"), Str(body, "externalId"), pt);
                    if (!r.IsSuccess) return Fail(r);
                    var cmd = CommandJson(_sim.FindLoan(r.Value!.LoanId)!.ClientId, r.Value.LoanId, txId);
                    cmd["changes"] = new JsonObject
                    {
                        ["transactionDate"] = Str(body, "transactionDate"),
                        ["transactionAmount"] = Num(body, "transactionAmount").ToString(CultureInfo.InvariantCulture),
                    };
                    return Ok(cmd);
                }
            }
        }

        return NotFound($"Resource loans/{string.Join('/', s.Skip(1))} is not simulated.");
    }

    /// <summary>
    /// The loan's terms as core banking takes them from a create or calculate request: the product's settings,
    /// overridden by what the request names (method, amortisation, interest period, grace, first repayment
    /// date, fixed principal share). Day count and instalment rounding stay the product's, as core banking
    /// does not take them from a loan request.
    /// </summary>
    private static SimScheduleTerms TermsFromRequest(JsonObject body, SimLoanProduct product, decimal principal, int repayments, int every,
        decimal annual, DateOnly expected, string? format)
    {
        var overrides = product.AllowsAttributeOverrides;
        var t = product.TermsFor(principal, repayments, overrides ? every : product.RepaymentEvery, annual, expected);
        if (body.ContainsKey("interestType")) t = t with { InterestMethod = (SimInterestMethod)(int)Num(body, "interestType") };
        if (body.ContainsKey("amortizationType")) t = t with { Amortisation = (SimAmortisation)(int)Num(body, "amortizationType") };
        if (body.ContainsKey("interestCalculationPeriodType")) t = t with { InterestPeriod = (SimInterestPeriod)(int)Num(body, "interestCalculationPeriodType") };
        if (body.ContainsKey("repaymentFrequencyType")) t = t with { Frequency = (SimFrequency)(int)Num(body, "repaymentFrequencyType") };
        if (overrides && body.ContainsKey("graceOnPrincipalPayment")) t = t with { GraceOnPrincipal = (int)Num(body, "graceOnPrincipalPayment") };
        if (overrides && body.ContainsKey("graceOnInterestPayment")) t = t with { GraceOnInterestPayment = (int)Num(body, "graceOnInterestPayment") };
        if (body.ContainsKey("graceOnInterestCharged")) t = t with { GraceOnInterestCharged = (int)Num(body, "graceOnInterestCharged") };
        if (body.ContainsKey("fixedPrincipalPercentagePerInstallment"))
            t = t with { FixedPrincipalPercentagePerInstallment = Num(body, "fixedPrincipalPercentagePerInstallment") };
        if (ParseDate(Str(body, "repaymentsStartingFromDate"), format) is { } first) t = t with { RepaymentsStartingFromDate = first };
        return t;
    }

    private HttpResponseMessage RouteReschedules(HttpMethod method, string[] s, Dictionary<string, string> q, JsonObject? body)
    {
        var command = q.GetValueOrDefault("command");
        if (s.Length == 1 && method == HttpMethod.Get)
            return Ok(new JsonArray(_sim.Reschedules
                .Where(r => command is null or "all" || (command == "pending" && r.Status == SimRescheduleStatus.Submitted)
                    || (command == "approve" && r.Status == SimRescheduleStatus.Approved) || (command == "reject" && r.Status == SimRescheduleStatus.Rejected))
                .Select(r => (JsonNode)RescheduleJson(r)).ToArray()));

        if (s.Length == 1 && method == HttpMethod.Post)
        {
            if (body is null) return Error(HttpStatusCode.BadRequest, "validation.msg.validation.errors.exist", "The request body is empty.");
            var format = Str(body, "dateFormat");
            int? Int(string name) => body.ContainsKey(name) && body[name] is not null ? (int)Num(body, name) : null;
            var created = _sim.CreateReschedule(new SimRescheduleInput(
                (long)Num(body, "loanId"),
                ParseDate(Str(body, "rescheduleFromDate"), format),
                ParseDate(Str(body, "submittedOnDate"), format),
                body.ContainsKey("rescheduleReasonId") ? (long)Num(body, "rescheduleReasonId") : null,
                Str(body, "rescheduleReasonComment"),
                Int("graceOnPrincipal"), Int("graceOnInterest"), Int("extraTerms"),
                body.ContainsKey("newInterestRate") && body["newInterestRate"] is not null ? Num(body, "newInterestRate") : null,
                ParseDate(Str(body, "adjustedDueDate"), format)));
            return created.IsSuccess
                ? Ok(new JsonObject { ["loanId"] = created.Value!.LoanId, ["resourceId"] = created.Value.Id })
                : Fail(created);
        }

        if (s.Length == 2 && long.TryParse(s[1], out var id))
        {
            if (method == HttpMethod.Get)
                return _sim.FindReschedule(id) is { } found
                    ? Ok(RescheduleJson(found))
                    : NotFound($"Loan reschedule request with identifier {id} does not exist", "error.msg.loan.reschedule.request.id.invalid");
            if (method == HttpMethod.Post)
            {
                var format = body is null ? null : Str(body, "dateFormat");
                SimResult<SimRescheduleRequest> r = command?.ToLowerInvariant() switch
                {
                    "approve" => _sim.ApproveReschedule(id, ParseDate(Str(body, "approvedOnDate"), format) ?? _sim.Today),
                    "reject" => _sim.RejectReschedule(id, ParseDate(Str(body, "rejectedOnDate"), format) ?? _sim.Today),
                    _ => SimResult<SimRescheduleRequest>.Validation("command", $"Command '{command}' is not recognised."),
                };
                return r.IsSuccess ? Ok(new JsonObject { ["loanId"] = r.Value!.LoanId, ["resourceId"] = r.Value.Id }) : Fail(r);
            }
        }
        return NotFound($"Resource rescheduleloans/{string.Join('/', s.Skip(1))} is not simulated.");
    }

    private static JsonObject RescheduleJson(SimRescheduleRequest r) => new()
    {
        ["id"] = r.Id,
        ["loanId"] = r.LoanId,
        ["statusEnum"] = new JsonObject
        {
            ["id"] = (int)r.Status,
            ["code"] = r.Status switch
            {
                SimRescheduleStatus.Approved => "loanStatusType.approved",
                SimRescheduleStatus.Rejected => "loanStatusType.rejected",
                _ => "loanStatusType.submitted.and.pending.approval",
            },
            ["value"] = r.Status.ToString(),
            ["pendingApproval"] = r.Status == SimRescheduleStatus.Submitted,
            ["approved"] = r.Status == SimRescheduleStatus.Approved,
            ["rejected"] = r.Status == SimRescheduleStatus.Rejected,
        },
        ["rescheduleFromDate"] = DateJson(r.Input.RescheduleFromDate),
        ["rescheduleReasonComment"] = r.Input.RescheduleReasonComment,
        ["timeline"] = new JsonObject
        {
            ["submittedOnDate"] = DateJson(r.Input.SubmittedOnDate),
            ["approvedOnDate"] = DateJson(r.ApprovedOn),
            ["rejectedOnDate"] = DateJson(r.RejectedOn),
        },
    };

    // ── JSON shapes ──────────────────────────────────────────────────────────────────────────────

    private static JsonObject ProductJson(SimLoanProduct p) => new()
    {
        ["id"] = p.Id,
        ["name"] = p.Name,
        ["shortName"] = p.ShortName,
        ["currency"] = new JsonObject { ["code"] = p.CurrencyCode, ["name"] = "Nigerian Naira", ["decimalPlaces"] = 2, ["displaySymbol"] = "₦" },
        ["principal"] = 0,
        ["minPrincipal"] = 0,
        ["maxPrincipal"] = 1_000_000_000,
        ["numberOfRepayments"] = p.DefaultNumberOfRepayments,
        ["repaymentEvery"] = p.RepaymentEvery,
        ["repaymentFrequencyType"] = new JsonObject { ["id"] = 2, ["code"] = "repaymentFrequency.periodFrequencyType.months", ["value"] = "Months" },
        ["interestRatePerPeriod"] = p.AnnualInterestRate,
        ["interestRateFrequencyType"] = new JsonObject { ["id"] = 3, ["code"] = "interestRateFrequency.periodFrequencyType.years", ["value"] = "Per year" },
        ["annualInterestRate"] = p.AnnualInterestRate,
        ["amortizationType"] = new JsonObject { ["id"] = p.EqualInstallments ? 1 : 0, ["value"] = p.EqualInstallments ? "Equal installments" : "Equal principal payments" },
        ["interestType"] = new JsonObject { ["id"] = p.Flat ? 1 : 0, ["value"] = p.Flat ? "Flat" : "Declining Balance" },
        ["interestCalculationPeriodType"] = new JsonObject { ["id"] = (int)p.InterestPeriod, ["value"] = p.InterestPeriod == SimInterestPeriod.Daily ? "Daily" : "Same as repayment period" },
        ["daysInYearType"] = new JsonObject { ["id"] = p.DaysInYear, ["value"] = p.DaysInYear == 1 ? "Actual" : $"{p.DaysInYear} Days" },
        ["daysInMonthType"] = new JsonObject { ["id"] = p.DaysInMonth, ["value"] = p.DaysInMonth == 1 ? "Actual" : "30 Days" },
        ["installmentAmountInMultiplesOf"] = p.InstallmentAmountInMultiplesOf,
        ["graceOnPrincipalPayment"] = p.GraceOnPrincipal,
        ["graceOnInterestPayment"] = p.GraceOnInterestPayment,
        ["graceOnInterestCharged"] = p.GraceOnInterestCharged,
        ["transactionProcessingStrategyId"] = 1,
        ["charges"] = new JsonArray(),
        ["allowAttributeOverrides"] = new JsonObject
        {
            ["repaymentEvery"] = p.AllowsAttributeOverrides,
            ["graceOnPrincipalAndInterestPayment"] = p.AllowsAttributeOverrides,
        },
    };

    private static JsonObject ClientJson(SimClient c) => new()
    {
        ["id"] = c.Id,
        ["accountNo"] = $"CL{c.Id:D9}",
        ["externalId"] = c.ExternalId,
        ["officeId"] = c.OfficeId,
        ["officeName"] = c.OfficeName,
        ["displayName"] = c.DisplayName,
        ["mobileNo"] = c.MobileNo,
        ["active"] = true,
        ["status"] = new JsonObject { ["id"] = 300, ["value"] = "Active" },
    };

    private JsonObject AccountsJson(long clientId) => new()
    {
        ["loanAccounts"] = new JsonArray(_sim.LoansOfClient(clientId).Select(l => (JsonNode)new JsonObject
        {
            ["id"] = l.Id,
            ["accountNo"] = l.AccountNo,
            ["externalId"] = l.ExternalId,
            ["productId"] = l.ProductId,
            ["productName"] = l.ProductName,
            ["status"] = StatusJson(l.Status),
            ["loanType"] = new JsonObject { ["id"] = 1, ["value"] = "Individual" },
            ["inArrears"] = InArrears(l),
        }).ToArray()),
        ["savingsAccounts"] = new JsonArray(_sim.SavingsOfClient(clientId).Select(sa => (JsonNode)SavingsJson(sa)).ToArray()),
    };

    private static JsonObject SavingsJson(SimSavingsAccount sa) => new()
    {
        ["id"] = sa.Id,
        ["accountNo"] = sa.AccountNo,
        ["externalId"] = sa.ExternalId,
        ["productName"] = "Savings",
        ["status"] = new JsonObject { ["id"] = 300, ["value"] = "Active", ["active"] = true },
        ["accountBalance"] = sa.Balance,
    };

    private JsonArray FindClients(JsonObject? body)
    {
        var externalId = body is null ? null : Str(body, "externalId");
        var mobile = body is null ? null : Str(body, "mobileNo");
        var nuban = body is null ? null : Str(body, "nuban");
        var matches = _sim.Clients.Where(c =>
            (externalId is not null && c.ExternalId == externalId)
            || (mobile is not null && c.MobileNo == mobile)
            || (nuban is not null && _sim.SavingsOfClient(c.Id).Any(sa => sa.ExternalId == nuban)));
        return new JsonArray(matches.Select(c =>
        {
            var json = ClientJson(c);
            json["savingsAccounts"] = new JsonArray(_sim.SavingsOfClient(c.Id).Select(sa => (JsonNode)SavingsJson(sa)).ToArray());
            return (JsonNode)json;
        }).ToArray());
    }

    private JsonObject LoanJson(SimLoan l, bool withTransactions, bool withSchedule)
    {
        var json = new JsonObject
        {
            ["id"] = l.Id,
            ["accountNo"] = l.AccountNo,
            ["externalId"] = l.ExternalId,
            ["clientId"] = l.ClientId,
            ["loanProductId"] = l.ProductId,
            ["loanProductName"] = l.ProductName,
            ["currency"] = new JsonObject { ["code"] = "NGN", ["decimalPlaces"] = 2 },
            ["status"] = StatusJson(l.Status),
            ["principal"] = l.Principal,
            ["approvedPrincipal"] = l.ApprovedPrincipal,
            ["annualInterestRate"] = l.AnnualInterestRate,
            ["numberOfRepayments"] = l.NumberOfRepayments,
            ["interestRatePerPeriod"] = l.AnnualInterestRate,
            ["interestRateFrequencyType"] = new JsonObject { ["id"] = 3, ["value"] = "Per year" },
            ["repaymentEvery"] = l.Terms.RepaymentEvery,
            ["repaymentFrequencyType"] = new JsonObject { ["id"] = (int)l.Terms.Frequency, ["value"] = l.Terms.Frequency.ToString() },
            ["termFrequency"] = l.Terms.LoanTermFrequency,
            ["interestType"] = new JsonObject { ["id"] = (int)l.Terms.InterestMethod, ["value"] = l.Terms.InterestMethod == SimInterestMethod.Flat ? "Flat" : "Declining Balance" },
            ["amortizationType"] = new JsonObject { ["id"] = (int)l.Terms.Amortisation, ["value"] = l.Terms.Amortisation == SimAmortisation.EqualInstallments ? "Equal installments" : "Equal principal payments" },
            ["interestCalculationPeriodType"] = new JsonObject { ["id"] = (int)l.Terms.InterestPeriod, ["value"] = l.Terms.InterestPeriod == SimInterestPeriod.Daily ? "Daily" : "Same as repayment period" },
            ["daysInYearType"] = new JsonObject { ["id"] = l.Terms.DaysInYear, ["value"] = l.Terms.DaysInYear == 1 ? "Actual" : $"{l.Terms.DaysInYear} Days" },
            ["daysInMonthType"] = new JsonObject { ["id"] = l.Terms.DaysInMonth, ["value"] = l.Terms.DaysInMonth == 1 ? "Actual" : "30 Days" },
            ["graceOnPrincipalPayment"] = l.Terms.GraceOnPrincipal,
            ["graceOnInterestPayment"] = l.Terms.GraceOnInterestPayment,
            ["graceOnInterestCharged"] = l.Terms.GraceOnInterestCharged,
            ["fixedPrincipalPercentagePerInstallment"] = l.Terms.FixedPrincipalPercentagePerInstallment,
            ["installmentAmountInMultiplesOf"] = l.Terms.InstallmentAmountInMultiplesOf,
            ["linkedAccount"] = l.LinkAccountId is { } link ? new JsonObject { ["id"] = link } : null,
            ["inArrears"] = InArrears(l),
            ["totalOverpaid"] = l.Overpaid,
            ["timeline"] = new JsonObject
            {
                ["submittedOnDate"] = DateJson(l.SubmittedOn),
                ["approvedOnDate"] = DateJson(l.ApprovedOn),
                ["expectedDisbursementDate"] = DateJson(l.ExpectedDisbursementDate),
                ["actualDisbursementDate"] = DateJson(l.DisbursedOn),
                ["expectedMaturityDate"] = DateJson(l.MaturityDate),
            },
        };

        if (l.DisbursedOn is not null)
        {
            var today = _sim.Today;
            var overdue = l.Schedule.Where(p => p.Due < today && p.Outstanding > 0).ToList();
            var principalPaid = l.Schedule.Sum(p => p.PrincipalPaid);
            var interestPaid = l.Schedule.Sum(p => p.InterestPaid);
            var interestCharged = l.Schedule.Sum(p => p.InterestDue);
            var feesCharged = l.Schedule.Sum(p => p.FeeDue);
            var feesPaid = l.Schedule.Sum(p => p.FeePaid);
            json["summary"] = new JsonObject
            {
                ["principalDisbursed"] = l.Principal,
                ["principalPaid"] = principalPaid,
                ["principalOutstanding"] = l.PrincipalOutstanding,
                ["interestCharged"] = interestCharged,
                ["interestPaid"] = interestPaid,
                ["interestOutstanding"] = l.InterestOutstanding,
                ["feeChargesCharged"] = feesCharged, ["feeChargesPaid"] = feesPaid, ["feeChargesOutstanding"] = l.FeeOutstanding,
                ["penaltyChargesCharged"] = 0, ["penaltyChargesPaid"] = 0, ["penaltyChargesOutstanding"] = 0,
                ["totalExpectedRepayment"] = l.Principal + interestCharged + feesCharged,
                ["totalRepayment"] = principalPaid + interestPaid + feesPaid,
                ["totalOutstanding"] = l.TotalOutstanding,
                ["totalOverdue"] = overdue.Sum(p => p.Outstanding),
                ["overdueSinceDate"] = overdue.Count == 0 ? null : DateJson(overdue.Min(p => p.Due)),
                ["totalOverpaid"] = l.Overpaid,
            };
        }

        if (withSchedule)
            json["repaymentSchedule"] = ScheduleJson(l.Principal, l.Schedule, includeTotals: false);
        if (withTransactions)
            json["transactions"] = new JsonArray(_sim.TransactionsOf(l.Id).Select(t => (JsonNode)TransactionJson(t)).ToArray());
        return json;
    }

    private JsonObject ScheduleJson(decimal principal, IReadOnlyList<SimSchedulePeriod> periods, bool includeTotals)
    {
        var rows = new JsonArray
        {
            new JsonObject
            {
                ["dueDate"] = DateJson(periods.Count > 0 ? periods[0].From : null),
                ["principalDisbursed"] = principal,
                ["principalLoanBalanceOutstanding"] = principal,
            },
        };
        foreach (var p in periods)
            rows.Add(new JsonObject
            {
                ["period"] = p.Number,
                ["fromDate"] = DateJson(p.From),
                ["dueDate"] = DateJson(p.Due),
                ["daysInPeriod"] = p.Due.DayNumber - p.From.DayNumber,
                ["principalOriginalDue"] = p.PrincipalDue,
                ["principalDue"] = p.PrincipalDue,
                ["principalPaid"] = p.PrincipalPaid,
                ["principalLoanBalanceOutstanding"] = p.BalanceAfter,
                ["interestOriginalDue"] = p.InterestDue,
                ["interestDue"] = p.InterestDue,
                ["interestPaid"] = p.InterestPaid,
                ["interestOutstanding"] = p.InterestDue - p.InterestPaid,
                ["feeChargesDue"] = p.FeeDue,
                ["feeChargesPaid"] = p.FeePaid,
                ["feeChargesOutstanding"] = p.FeeDue - p.FeePaid,
                ["penaltyChargesDue"] = 0,
                ["totalOriginalDueForPeriod"] = p.PrincipalDue + p.InterestDue + p.FeeDue,
                ["totalDueForPeriod"] = p.PrincipalDue + p.InterestDue + p.FeeDue,
                ["totalPaidForPeriod"] = p.PrincipalPaid + p.InterestPaid + p.FeePaid,
                ["totalOutstandingForPeriod"] = p.Outstanding,
                ["complete"] = p.Complete,
            });

        var json = new JsonObject
        {
            ["currency"] = new JsonObject { ["code"] = "NGN", ["name"] = "Nigerian Naira", ["decimalPlaces"] = 2, ["displaySymbol"] = "₦" },
            ["periods"] = rows,
        };
        if (includeTotals)
        {
            var interest = periods.Sum(p => p.InterestDue);
            json["totalPrincipalDisbursed"] = principal;
            json["totalPrincipalExpected"] = principal;
            json["totalInterestCharged"] = interest;
            json["totalFeeChargesCharged"] = 0;
            json["totalPenaltyChargesCharged"] = 0;
            json["totalRepaymentExpected"] = principal + interest;
            json["totalOutstanding"] = principal + interest;
        }
        return json;
    }

    private static JsonObject TransactionJson(SimTransaction t)
    {
        var json = TransactionCore(t);
        // As core banking: a transfer block on money that came by account transfer, which is how a
        // standing-instruction debit arrives, and payment details when the posting named a type.
        if (t.TransferId is { } transferId)
            json["transfer"] = new JsonObject
            {
                ["id"] = transferId,
                ["reversed"] = t.Reversed,
                ["transferAmount"] = t.Amount,
                ["transferDate"] = DateJson(t.Date),
                ["transferDescription"] = $"LN{t.LoanId:D9} repayment Standing instruction transfer ",
            };
        if (t.PaymentType is { } pt)
            json["paymentDetailData"] = new JsonObject
            {
                ["id"] = t.Id,
                ["paymentType"] = new JsonObject { ["id"] = pt.Id, ["name"] = pt.Name, ["isCashPayment"] = pt.IsCashPayment },
                ["receiptNumber"] = $"RCPT{t.Id}",
            };
        return json;
    }

    private static JsonObject TransactionCore(SimTransaction t) => new()
    {
        ["currency"] = new JsonObject { ["code"] = "NGN", ["decimalPlaces"] = 2 },
        ["id"] = t.Id,
        ["loanId"] = t.LoanId,
        ["officeId"] = 1,
        ["type"] = t.Type switch
        {
            SimTransactionType.Disbursement => new JsonObject { ["id"] = 1, ["code"] = "loanTransactionType.disbursement", ["value"] = "Disbursement", ["disbursement"] = true, ["repayment"] = false },
            SimTransactionType.Accrual => new JsonObject { ["id"] = 10, ["code"] = "loanTransactionType.accrual", ["value"] = "Accrual", ["disbursement"] = false, ["repayment"] = false, ["accrual"] = true },
            SimTransactionType.CreditBalanceRefund => new JsonObject { ["id"] = 20, ["code"] = "loanTransactionType.creditBalanceRefund", ["value"] = "Credit Balance Refund", ["disbursement"] = false, ["repayment"] = false },
            SimTransactionType.GoodwillCredit => new JsonObject { ["id"] = 23, ["code"] = "loanTransactionType.goodwillCredit", ["value"] = "Goodwill Credit", ["disbursement"] = false, ["repayment"] = false },
            _ => new JsonObject { ["id"] = 2, ["code"] = "loanTransactionType.repayment", ["value"] = "Repayment", ["disbursement"] = false, ["repayment"] = true },
        },
        ["date"] = DateJson(t.Date),
        ["submittedOnDate"] = DateJson(DateOnly.FromDateTime(t.SubmittedAtUtc)),
        ["amount"] = t.Amount,
        ["principalPortion"] = t.PrincipalPortion,
        ["interestPortion"] = t.InterestPortion,
        ["feeChargesPortion"] = t.FeePortion,
        ["penaltyChargesPortion"] = 0,
        ["overpaymentPortion"] = t.OverpaymentPortion,
        ["outstandingLoanBalance"] = t.OutstandingAfter,
        ["externalId"] = t.ExternalId,
        ["manuallyReversed"] = t.Reversed,
    };

    private static JsonObject JournalJson(SimJournalEntry j) => new()
    {
        ["id"] = j.Id,
        ["officeId"] = 1,
        ["glAccountId"] = j.GlAccount.Id,
        ["glAccountName"] = j.GlAccount.Name,
        ["glAccountCode"] = j.GlAccount.GlCode,
        ["glAccountType"] = new JsonObject { ["value"] = j.GlAccount.Type },
        ["transactionDate"] = DateJson(j.TransactionDate),
        ["entryType"] = new JsonObject { ["id"] = j.Debit ? 2 : 1, ["value"] = j.Debit ? "DEBIT" : "CREDIT" },
        ["amount"] = j.Amount,
        ["transactionId"] = j.TransactionRef,
        ["entityType"] = new JsonObject { ["value"] = "LOAN" },
        ["entityId"] = j.LoanId,
        ["reversed"] = j.IsReversal,
        ["createdDate"] = j.CreatedAtUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
    };

    private JsonObject RunJson(SimStandingInstructionRun r)
    {
        var client = _sim.FindClient(r.ClientId);
        var loan = _sim.FindLoan(r.LoanId);
        var savings = _sim.FindSavings(r.SavingsId);
        var clientJson = new JsonObject { ["id"] = r.ClientId, ["displayName"] = client?.DisplayName };
        var officeJson = new JsonObject { ["id"] = client?.OfficeId ?? 1, ["name"] = client?.OfficeName };
        return new JsonObject
        {
            ["standingInstructionId"] = r.StandingInstructionId,
            ["name"] = $"{loan?.AccountNo} repayment",
            ["fromOffice"] = officeJson,
            ["fromClient"] = clientJson,
            ["fromAccountType"] = new JsonObject { ["id"] = 2, ["value"] = "Savings Account" },
            ["fromAccount"] = new JsonObject { ["id"] = r.SavingsId, ["accountNo"] = savings?.AccountNo },
            ["toAccountType"] = new JsonObject { ["id"] = 1, ["value"] = "Loan Account" },
            ["toAccount"] = new JsonObject { ["id"] = r.LoanId, ["accountNo"] = loan?.AccountNo },
            ["toOffice"] = officeJson.DeepClone(),
            ["toClient"] = clientJson.DeepClone(),
            ["amount"] = r.Amount,
            ["status"] = r.Success ? "success" : "failed",
            ["executionTime"] = DateJson(r.ExecutionDate),
            ["errorLog"] = r.ErrorLog,
        };
    }

    private static JsonObject Page(IEnumerable<JsonObject> items)
    {
        var array = new JsonArray(items.Select(i => (JsonNode)i).ToArray());
        return new JsonObject { ["totalFilteredRecords"] = array.Count, ["pageItems"] = array };
    }

    private static JsonObject StatusJson(SimLoanStatus status) => new()
    {
        ["id"] = (int)status,
        ["code"] = SimLoan.StatusCode(status),
        ["value"] = SimLoan.StatusText(status),
        ["active"] = status == SimLoanStatus.Active,
        ["closed"] = status is SimLoanStatus.Closed,
        ["overpaid"] = status is SimLoanStatus.Overpaid,
    };

    private static JsonObject CommandJson(long clientId, long loanId, long resourceId) =>
        new() { ["officeId"] = 1, ["clientId"] = clientId, ["loanId"] = loanId, ["resourceId"] = resourceId };

    private bool InArrears(SimLoan l) => l.Status == SimLoanStatus.Active && l.Schedule.Any(p => p.Due < _sim.Today && p.Outstanding > 0);

    private static JsonArray? DateJson(DateOnly? d) => d is { } v ? new JsonArray(v.Year, v.Month, v.Day) : null;

    // ── Request parsing and responses ────────────────────────────────────────────────────────────

    /// <summary>The path below core banking's API root, whichever base address the client was given.</summary>
    private static string RelativePath(Uri uri)
    {
        var path = uri.AbsolutePath;
        foreach (var marker in new[] { "/api/v1/", "/api/" })
        {
            var at = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at >= 0) return path[(at + marker.Length)..];
        }
        return path.TrimStart('/');
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            result[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
        }
        return result;
    }

    private static DateOnly? ParseDate(string? text, string? format)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var formats = new List<string> { "dd MMMM yyyy", "yyyy-MM-dd", "d MMMM yyyy" };
        if (!string.IsNullOrWhiteSpace(format)) formats.Insert(0, format);
        return DateOnly.TryParseExact(text.Trim(), formats.ToArray(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private static string? Str(JsonObject? o, string name) =>
        o is not null && o.TryGetPropertyValue(name, out var v) && v is not null
            ? v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString()
            : null;

    private static decimal Num(JsonObject? o, string name)
    {
        if (o is null || !o.TryGetPropertyValue(name, out var v) || v is null) return 0m;
        return v.GetValueKind() switch
        {
            JsonValueKind.Number => v.GetValue<decimal>(),
            JsonValueKind.String => decimal.TryParse(v.GetValue<string>(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0m,
            _ => 0m,
        };
    }

    private static HttpResponseMessage Ok(JsonNode json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage NotFound(string message, string code = "error.msg.resource.not.found") =>
        Error(HttpStatusCode.NotFound, code, message);

    private static HttpResponseMessage Fail<T>(SimResult<T> r) => Error(r.Status, r.Code!, r.Message!, r.Parameter);

    /// <summary>Core banking's error envelope.</summary>
    private static HttpResponseMessage Error(HttpStatusCode status, string code, string message, string? parameter = null)
    {
        var developerMessage = code == "error.msg.unknown.data.integrity.issue"
            ? "The request caused a data integrity issue to be fired by the database."
            : message;
        var json = new JsonObject
        {
            ["developerMessage"] = developerMessage,
            ["httpStatusCode"] = ((int)status).ToString(CultureInfo.InvariantCulture),
            ["defaultUserMessage"] = message,
            ["userMessageGlobalisationCode"] = code,
            ["errors"] = new JsonArray(new JsonObject
            {
                ["developerMessage"] = developerMessage,
                ["defaultUserMessage"] = message,
                ["userMessageGlobalisationCode"] = code,
                ["parameterName"] = parameter ?? "id",
            }),
        };
        return new HttpResponseMessage(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
