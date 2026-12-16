using System.Net;

namespace CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;

/// <summary>
/// An in-memory core banking (Fineract fork) for tests and for running the CRMS without the sandbox.
/// It keeps the behaviours the CRMS has to defend against, not an idealised ledger:
/// <list type="bullet">
/// <item>A loan transaction's externalId is unique, and a duplicate is refused with core banking's
/// generic data-integrity error, which does not say which field clashed. There is no lookup by
/// externalId: the only way back to a transaction is reading the loan with its transactions.</item>
/// <item>An Idempotency-Key header is accepted and ignored. The same request sent twice without an
/// externalId posts twice.</item>
/// <item>A write can be committed and then answered with a timeout (<see cref="TimeoutAfterCommit"/>),
/// so the caller cannot tell from the response whether it took effect.</item>
/// <item>A repayment larger than what is owed is accepted and the loan becomes OVERPAID (700).</item>
/// <item>Undo has no guard against reversing a transaction twice, and does not check that the
/// transaction belongs to the loan named in the request.</item>
/// <item>GL journal entries come from accounting rules and can be made to appear late
/// (<see cref="JournalEntryDelay"/>) or not at all (<see cref="DropJournalEntries"/>).</item>
/// <item>Standing instructions debit the linked savings account all-or-nothing when
/// <see cref="RunStandingInstructions"/> runs, and failures show only in the run history.</item>
/// </list>
/// The HTTP surface is <see cref="SimulatedFineractHandler"/>, so the real
/// <see cref="FineractDirectService"/> runs against it unchanged. Thread-safe: every operation takes
/// one lock, as a single database would serialise conflicting writes.
/// </summary>
public sealed class CoreBankingSimulator
{
    private readonly object _gate = new();
    private long _nextClientId = 1000;
    private long _nextSavingsId = 5000;
    private long _nextLoanId = 9000;
    private long _nextTransactionId = 70000;
    private long _nextJournalId = 1;
    private long _nextStandingInstructionId = 300;
    private long _nextRunId = 1;
    private long _nextTransferId = 800;

    private readonly Dictionary<long, SimClient> _clients = [];
    private readonly Dictionary<long, SimSavingsAccount> _savings = [];
    private readonly Dictionary<int, SimLoanProduct> _products = [];
    private readonly Dictionary<long, SimLoan> _loans = [];
    private readonly Dictionary<long, SimTransaction> _transactions = [];
    private readonly List<SimJournalEntry> _journal = [];
    private readonly List<SimStandingInstructionRun> _runs = [];
    private readonly Dictionary<long, SimRescheduleRequest> _reschedules = [];
    private long _nextRescheduleId = 40;
    private readonly List<SimulatedCall> _calls = [];
    private readonly Dictionary<string, int> _timeoutsAfterCommit = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<(HttpStatusCode Status, string Message)>> _rejections = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The base address the simulated client uses. Any host works; the handler routes on the path.</summary>
    public const string BaseAddress = "https://core-banking.simulator/fineract-provider/api/v1/";

    /// <summary>An HttpClient whose requests this simulator answers.</summary>
    public HttpClient CreateHttpClient() => new(new SimulatedFineractHandler(this)) { BaseAddress = new Uri(BaseAddress) };

    /// <summary>The CRMS's real core banking client, talking to this simulator.</summary>
    public FineractDirectService CreateFineractDirectService(Microsoft.Extensions.Logging.ILogger<FineractDirectService>? logger = null) =>
        new(CreateHttpClient(), logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<FineractDirectService>.Instance);

    /// <summary>
    /// A small book to run the CRMS against when CoreBanking:UseSimulator is on: one product (id 1),
    /// and one customer with a funded savings account whose BOA account number is 0000000001.
    /// </summary>
    public CoreBankingSimulator WithDemoData()
    {
        AddLoanProduct(1, "Simulated Agric Loan", 9m, defaultNumberOfRepayments: 6);
        var client = AddClient("Simulated Customer", externalId: "22200000001", mobileNo: "08000000001");
        AddSavingsAccount(client.Id, "0000000001", balance: 5_000_000m);
        return this;
    }

    /// <summary>The simulator's clock. Tests set it to move time on (journal delays, due dates).</summary>
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    public DateOnly Today => DateOnly.FromDateTime(UtcNow());

    /// <summary>The organisation's working days and holidays. Every day is a working day unless a test says
    /// otherwise, so no due date moves.</summary>
    public SimCalendar Calendar { get; set; } = SimCalendar.AllDays;

    /// <summary>The code value ids core banking accepts as a reschedule reason (LoanRescheduleReason codes).</summary>
    public HashSet<long> RescheduleReasonIds { get; } = [1];

    /// <summary>How long after a transaction its GL journal entries become visible. Zero by default.</summary>
    public TimeSpan JournalEntryDelay { get; set; } = TimeSpan.Zero;

    /// <summary>When true, transactions post with no GL journal entries at all (a broken accounting rule).</summary>
    public bool DropJournalEntries { get; set; }

    // ── Fault injection ──────────────────────────────────────────────────────────────────────────

    /// <summary>The next <paramref name="times"/> calls of <paramref name="operation"/> (create, approve,
    /// disburse, repayment, undo) are committed and then answered with a timeout.</summary>
    public void TimeoutAfterCommit(string operation, int times = 1)
    {
        lock (_gate) _timeoutsAfterCommit[operation] = _timeoutsAfterCommit.GetValueOrDefault(operation) + times;
    }

    /// <summary>The next call of <paramref name="operation"/> is refused, with nothing committed. Besides the writes,
    /// "read" (GET loans/{id}) and "lookup" (GET loans?externalId=) can be refused, as when core banking is down.</summary>
    public void RejectNext(string operation, HttpStatusCode status, string message)
    {
        lock (_gate)
        {
            if (!_rejections.TryGetValue(operation, out var queue))
                _rejections[operation] = queue = new Queue<(HttpStatusCode, string)>();
            queue.Enqueue((status, message));
        }
    }

    /// <summary>Forgets every timeout and refusal still queued: core banking is reachable again.</summary>
    public void ClearFaults()
    {
        lock (_gate)
        {
            _timeoutsAfterCommit.Clear();
            _rejections.Clear();
        }
    }

    internal bool TakeTimeoutAfterCommit(string operation)
    {
        lock (_gate)
        {
            if (_timeoutsAfterCommit.GetValueOrDefault(operation) <= 0) return false;
            _timeoutsAfterCommit[operation]--;
            return true;
        }
    }

    internal (HttpStatusCode Status, string Message)? TakeRejection(string operation)
    {
        lock (_gate)
            return _rejections.TryGetValue(operation, out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
    }

    /// <summary>Every request the HTTP surface received, in order: for asserting what was sent.</summary>
    public IReadOnlyList<SimulatedCall> Calls
    {
        get { lock (_gate) return _calls.ToList(); }
    }

    internal void RecordCall(SimulatedCall call)
    {
        lock (_gate) _calls.Add(call);
    }

    // ── Core banking's own maker-checker ─────────────────────────────────────────────────────────

    private readonly HashSet<string> _heldForChecker = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, SimCommand> _commands = [];
    private long _nextCommandId = 600;

    /// <summary>
    /// While on, every <paramref name="operation"/> (approve, disburse) is parked for a second user, as core banking's
    /// maker-checker does: answered 200 with only a commandId, nothing applied, and listed in the command log as
    /// awaiting approval until <see cref="CheckerApprove"/>, <see cref="CheckerReject"/> or <see cref="CheckerDelete"/>.
    /// </summary>
    public void HoldForChecker(string operation, bool on = true)
    {
        lock (_gate)
        {
            if (on) _heldForChecker.Add(operation);
            else _heldForChecker.Remove(operation);
        }
    }

    internal bool IsHeldForChecker(string operation)
    {
        lock (_gate) return _heldForChecker.Contains(operation);
    }

    /// <summary>Records a command parked for core banking's checker; <paramref name="apply"/> runs it on approval.</summary>
    internal SimCommand Park(string actionName, string entityName, long? resourceId, string? commandJson, Func<string?> apply)
    {
        lock (_gate)
        {
            var c = new SimCommand(_nextCommandId++, actionName, entityName, resourceId, commandJson, UtcNow(), apply);
            _commands[c.Id] = c;
            return c;
        }
    }

    /// <summary>Records a command that ran straight away, as core banking logs every write it processes.</summary>
    internal void LogProcessed(string actionName, string entityName, long? resourceId, string? commandJson)
    {
        lock (_gate)
        {
            var c = new SimCommand(_nextCommandId++, actionName, entityName, resourceId, commandJson, UtcNow(), () => null)
            {
                Status = SimCommandStatus.Processed,
            };
            _commands[c.Id] = c;
        }
    }

    /// <summary>Core banking's checker approves a parked command: it runs now, and the log shows it processed. Null when it
    /// ran, else why not (it then stays waiting, as core banking leaves a command whose approval failed).</summary>
    public string? CheckerApprove(long commandId)
    {
        lock (_gate)
        {
            if (!_commands.TryGetValue(commandId, out var c) || c.Status != SimCommandStatus.AwaitingApproval)
                return $"Command {commandId} is not awaiting approval.";
            var error = c.Apply();
            if (error is not null) return error;
            c.Status = SimCommandStatus.Processed;
            c.CheckedOn = UtcNow();
            return null;
        }
    }

    /// <summary>Core banking's checker rejects a parked command: it never runs, and the log shows it rejected.</summary>
    public bool CheckerReject(long commandId)
    {
        lock (_gate)
        {
            if (!_commands.TryGetValue(commandId, out var c) || c.Status != SimCommandStatus.AwaitingApproval) return false;
            c.Status = SimCommandStatus.Rejected;
            c.CheckedOn = UtcNow();
            return true;
        }
    }

    /// <summary>Core banking's checker deletes a parked command: it is removed from the log altogether.</summary>
    public bool CheckerDelete(long commandId)
    {
        lock (_gate)
            return _commands.TryGetValue(commandId, out var c) && c.Status == SimCommandStatus.AwaitingApproval && _commands.Remove(commandId);
    }

    /// <summary>The command log (GET /audits), newest first, filtered as core banking filters it.</summary>
    public IReadOnlyList<SimCommand> CommandLog(string? entityName = null, long? resourceId = null, SimCommandStatus? status = null,
        string? actionName = null)
    {
        lock (_gate)
            return _commands.Values
                .Where(c => entityName is null || c.EntityName.StartsWith(entityName, StringComparison.OrdinalIgnoreCase))
                .Where(c => resourceId is null || c.ResourceId == resourceId)
                .Where(c => status is null || c.Status == status)
                .Where(c => actionName is null || c.ActionName.Equals(actionName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Id).ToList();
    }

    // ── Reference data ───────────────────────────────────────────────────────────────────────────

    public SimClient AddClient(string displayName, string? externalId = null, int officeId = 1, string officeName = "Head Office", string? mobileNo = null)
    {
        lock (_gate)
        {
            var client = new SimClient(_nextClientId++, displayName, officeId, officeName, externalId, mobileNo);
            _clients[client.Id] = client;
            return client;
        }
    }

    /// <summary>A savings account. <paramref name="externalId"/> is the BOA account number booking resolves.</summary>
    public SimSavingsAccount AddSavingsAccount(long clientId, string externalId, decimal balance = 0m)
    {
        lock (_gate)
        {
            if (!_clients.ContainsKey(clientId)) throw new InvalidOperationException($"No client {clientId}.");
            var id = _nextSavingsId++;
            var account = new SimSavingsAccount(id, $"SAV{id:D9}", externalId, clientId) { Balance = balance };
            _savings[id] = account;
            return account;
        }
    }

    public SimLoanProduct AddLoanProduct(int id, string name, decimal annualInterestRate, int defaultNumberOfRepayments = 6,
        int repaymentEvery = 1, bool equalInstallments = false, bool flat = false, string currencyCode = "NGN")
    {
        lock (_gate)
        {
            var product = new SimLoanProduct(id, name, name.Length > 4 ? name[..4].ToUpperInvariant() : name.ToUpperInvariant(),
                annualInterestRate, defaultNumberOfRepayments, repaymentEvery, equalInstallments, flat, currencyCode);
            _products[id] = product;
            return product;
        }
    }

    /// <summary>A product with every schedule setting core banking keeps on it (day count, rounding, grace).</summary>
    public SimLoanProduct AddLoanProduct(SimLoanProduct product)
    {
        lock (_gate)
        {
            _products[product.Id] = product;
            return product;
        }
    }

    public void CreditSavings(long savingsId, decimal amount)
    {
        lock (_gate) Savings(savingsId).Balance += amount;
    }

    // ── Reads ────────────────────────────────────────────────────────────────────────────────────

    public SimClient? FindClient(long id) { lock (_gate) return _clients.GetValueOrDefault(id); }
    public SimSavingsAccount? FindSavings(long id) { lock (_gate) return _savings.GetValueOrDefault(id); }
    public SimSavingsAccount? FindSavingsByExternalId(string externalId)
    {
        lock (_gate) return _savings.Values.FirstOrDefault(s => string.Equals(s.ExternalId, externalId, StringComparison.Ordinal));
    }
    public SimLoanProduct? FindProduct(int id) { lock (_gate) return _products.GetValueOrDefault(id); }
    public IReadOnlyList<SimLoanProduct> Products { get { lock (_gate) return _products.Values.OrderBy(p => p.Id).ToList(); } }
    public SimLoan? FindLoan(long id) { lock (_gate) return _loans.GetValueOrDefault(id); }
    public SimLoan? FindLoanByExternalId(string externalId)
    {
        lock (_gate) return _loans.Values.FirstOrDefault(l => string.Equals(l.ExternalId, externalId, StringComparison.Ordinal));
    }
    public IReadOnlyList<SimLoan> LoansOfClient(long clientId) { lock (_gate) return _loans.Values.Where(l => l.ClientId == clientId).ToList(); }
    public IReadOnlyList<SimSavingsAccount> SavingsOfClient(long clientId) { lock (_gate) return _savings.Values.Where(s => s.ClientId == clientId).ToList(); }
    public IReadOnlyList<SimClient> Clients { get { lock (_gate) return _clients.Values.ToList(); } }

    public SimTransaction? FindTransaction(long id) { lock (_gate) return _transactions.GetValueOrDefault(id); }

    public IReadOnlyList<SimTransaction> TransactionsOf(long loanId)
    {
        lock (_gate) return _transactions.Values.Where(t => t.LoanId == loanId).OrderBy(t => t.Id).ToList();
    }

    /// <summary>Journal entries visible now, filtered as GET /journalentries filters.</summary>
    public IReadOnlyList<SimJournalEntry> JournalEntries(long? loanId = null, string? transactionId = null, int? glAccountId = null)
    {
        lock (_gate)
        {
            var now = UtcNow();
            return _journal
                .Where(j => j.VisibleFromUtc <= now)
                .Where(j => loanId is null || j.LoanId == loanId)
                .Where(j => transactionId is null || string.Equals(j.TransactionRef, transactionId, StringComparison.OrdinalIgnoreCase))
                .Where(j => glAccountId is null || j.GlAccount.Id == glAccountId)
                .OrderBy(j => j.Id)
                .ToList();
        }
    }

    public IReadOnlyList<SimStandingInstructionRun> StandingInstructionRuns(long? clientId = null, long? fromAccountId = null,
        DateOnly? from = null, DateOnly? to = null)
    {
        lock (_gate)
            return _runs
                .Where(r => clientId is null || r.ClientId == clientId)
                .Where(r => fromAccountId is null || r.SavingsId == fromAccountId)
                .Where(r => from is null || r.ExecutionDate >= from)
                .Where(r => to is null || r.ExecutionDate <= to)
                .OrderBy(r => r.Id)
                .ToList();
    }

    // ── Loan lifecycle ───────────────────────────────────────────────────────────────────────────

    public SimResult<SimLoan> CreateLoan(long clientId, int productId, decimal principal, int numberOfRepayments, int repaymentEvery,
        decimal annualInterestRate, DateOnly expectedDisbursementDate, DateOnly submittedOn, string? externalId,
        long? linkAccountId, bool createStandingInstruction, Func<SimScheduleTerms, SimScheduleTerms>? overrideTerms = null)
    {
        lock (_gate)
        {
            if (!_clients.ContainsKey(clientId))
                return SimResult<SimLoan>.NotFound("error.msg.client.id.invalid", $"Client with identifier {clientId} does not exist");
            if (!_products.TryGetValue(productId, out var product))
                return SimResult<SimLoan>.NotFound("error.msg.loanproduct.id.invalid", $"Loan product with identifier {productId} does not exist");
            if (principal <= 0)
                return SimResult<SimLoan>.Validation("principal", "The parameter `principal` must be greater than 0.");
            if (annualInterestRate < 0)
                return SimResult<SimLoan>.Validation("interestRatePerPeriod", "The parameter `interestRatePerPeriod` must be zero or greater.");
            if (!string.IsNullOrWhiteSpace(externalId) && _loans.Values.Any(l => l.ExternalId == externalId))
                return SimResult<SimLoan>.DataIntegrity();
            if (linkAccountId is { } link && !_savings.ContainsKey(link))
                return SimResult<SimLoan>.NotFound("error.msg.savingsaccount.id.invalid", $"Savings account with identifier {link} does not exist");

            var id = _nextLoanId++;
            var loan = new SimLoan(id, $"LN{id:D9}", clientId, productId, product.Name)
            {
                ExternalId = string.IsNullOrWhiteSpace(externalId) ? null : externalId,
                Principal = principal,
                ApprovedPrincipal = principal,
                AnnualInterestRate = annualInterestRate,
                NumberOfRepayments = Math.Max(1, numberOfRepayments),
                RepaymentEvery = Math.Max(1, repaymentEvery),
                EqualInstallments = product.EqualInstallments,
                Flat = product.Flat,
                Status = SimLoanStatus.SubmittedAndPendingApproval,
                SubmittedOn = submittedOn,
                ExpectedDisbursementDate = expectedDisbursementDate,
                LinkAccountId = linkAccountId,
                CreateStandingInstruction = createStandingInstruction && linkAccountId is not null,
            };
            var terms = product.TermsFor(principal, loan.NumberOfRepayments, loan.RepaymentEvery, annualInterestRate, expectedDisbursementDate);
            loan.Terms = overrideTerms is null ? terms : overrideTerms(terms);
            loan.Schedule.AddRange(SimScheduleEngine.Build(loan.Terms, Calendar));
            _loans[id] = loan;
            return SimResult<SimLoan>.Ok(loan);
        }
    }

    public SimResult<SimLoan> Approve(long loanId, DateOnly approvedOn, decimal? approvedAmount)
    {
        lock (_gate)
        {
            if (!_loans.TryGetValue(loanId, out var loan))
                return SimResult<SimLoan>.NotFound("error.msg.loan.id.invalid", $"Loan with identifier {loanId} does not exist");
            if (loan.Status != SimLoanStatus.SubmittedAndPendingApproval)
                return SimResult<SimLoan>.Rule("error.msg.loan.approve.account.is.not.submitted.and.pending.state",
                    "Loan Account Approval is not allowed. Loan Account is not in submitted and pending approval state.");
            loan.Status = SimLoanStatus.Approved;
            loan.ApprovedOn = approvedOn;
            if (approvedAmount is > 0) loan.ApprovedPrincipal = approvedAmount.Value;
            return SimResult<SimLoan>.Ok(loan);
        }
    }

    /// <summary>
    /// POST /loans/{id}?command=disburse. A loan on a multi-disbursement product (<see cref="SimLoanProduct.MultiDisburse"/>)
    /// takes further tranches while active, up to its approved principal, as core banking's
    /// Loan.canDisburse allows; any other loan is disbursed once. A transaction externalId already used is refused.
    /// </summary>
    public SimResult<SimTransaction> Disburse(long loanId, DateOnly disbursedOn, decimal? amount, bool toSavings, string? externalId = null)
    {
        lock (_gate)
        {
            if (!_loans.TryGetValue(loanId, out var loan))
                return SimResult<SimTransaction>.NotFound("error.msg.loan.id.invalid", $"Loan with identifier {loanId} does not exist");
            if (!string.IsNullOrWhiteSpace(externalId) && _transactions.Values.Any(t => t.ExternalId == externalId))
                return SimResult<SimTransaction>.DuplicateExternalId(externalId);
            var multi = _products.TryGetValue(loan.ProductId, out var product) && product.MultiDisburse;
            if (multi && loan.Status == SimLoanStatus.Active)
            {
                var drawn = _transactions.Values.Where(t => t.LoanId == loan.Id && t.Type == SimTransactionType.Disbursement && !t.Reversed).Sum(t => t.Amount);
                var tranche = amount ?? 0m;
                if (tranche <= 0 || drawn + tranche > loan.ApprovedPrincipal)
                    return SimResult<SimTransaction>.Rule("error.msg.loan.disbursal.amount.exceeds.approved",
                        "Loan Disbursal is not allowed. The amount is more than is left of the approved principal.");
                if (disbursedOn > Today)
                    return SimResult<SimTransaction>.Rule("error.msg.loan.disbursal.cannot.be.a.future.date",
                        "The date on which a loan is disbursed cannot be in the future.");
                loan.Principal += tranche;
                loan.Schedule.Clear();
                loan.Terms = loan.Terms with { Principal = loan.Principal };
                loan.Schedule.AddRange(SimScheduleEngine.Build(loan.Terms, Calendar));
                var next = NewTransaction(loan, SimTransactionType.Disbursement, disbursedOn, tranche, externalId, idempotencyKey: null);
                next.PrincipalPortion = tranche;
                if (toSavings && loan.LinkAccountId is { } link) _savings[link].Balance += tranche;
                PostJournal(next, reversal: false);
                Recalculate(loan);
                return SimResult<SimTransaction>.Ok(next);
            }
            if (loan.Status != SimLoanStatus.Approved)
                return SimResult<SimTransaction>.Rule("error.msg.loan.disbursal.account.is.not.approve.not.disbursed.state",
                    "Loan Disbursal is not allowed. Loan Account is not in approved and not disbursed state.");
            if (disbursedOn > Today)
                return SimResult<SimTransaction>.Rule("error.msg.loan.disbursal.cannot.be.a.future.date",
                    "The date on which a loan is disbursed cannot be in the future.");
            if (toSavings && loan.LinkAccountId is null)
                return SimResult<SimTransaction>.Rule("error.msg.loan.linked.savings.account.not.found",
                    "Linked savings account is not available for this loan.");

            var principal = amount is > 0 ? amount.Value : loan.ApprovedPrincipal;
            loan.Principal = principal;
            loan.DisbursedOn = disbursedOn;
            loan.Schedule.Clear();
            loan.Terms = loan.Terms with { Principal = principal, ExpectedDisbursementDate = disbursedOn };
            loan.Schedule.AddRange(SimScheduleEngine.Build(loan.Terms, Calendar));
            loan.Status = SimLoanStatus.Active;
            if (loan.CreateStandingInstruction)
                loan.StandingInstructionId = _nextStandingInstructionId++;

            var tx = NewTransaction(loan, SimTransactionType.Disbursement, disbursedOn, principal, externalId, idempotencyKey: null);
            tx.PrincipalPortion = principal;
            if (toSavings) _savings[loan.LinkAccountId!.Value].Balance += principal;
            PostJournal(tx, reversal: false);
            Recalculate(loan);
            return SimResult<SimTransaction>.Ok(tx);
        }
    }

    /// <summary>
    /// POST /loans/{id}/transactions?command=repayment. <paramref name="idempotencyKey"/> is recorded and
    /// otherwise ignored, as core banking ignores it.
    /// </summary>
    public SimResult<SimTransaction> Repay(long loanId, DateOnly transactionDate, decimal amount, string? externalId, string? idempotencyKey = null,
        SimPaymentType? paymentType = null)
    {
        lock (_gate)
        {
            if (!_loans.TryGetValue(loanId, out var loan))
                return SimResult<SimTransaction>.NotFound("error.msg.loan.id.invalid", $"Loan with identifier {loanId} does not exist");
            if (amount <= 0)
                return SimResult<SimTransaction>.Validation("transactionAmount", "The parameter `transactionAmount` must be greater than 0.");
            if (loan.Status is not (SimLoanStatus.Active or SimLoanStatus.Overpaid))
                return SimResult<SimTransaction>.Rule("error.msg.loan.repayment.account.is.not.active",
                    "Loan Repayment (or its types) or Waiver is not allowed. Loan Account is not active.");
            if (transactionDate > Today)
                return SimResult<SimTransaction>.Rule("error.msg.loan.transaction.cannot.be.a.future.date",
                    "The transaction date cannot be in the future.");
            if (loan.DisbursedOn is { } disbursed && transactionDate < disbursed)
                return SimResult<SimTransaction>.Rule("error.msg.loan.transaction.cannot.be.before.disbursement.date",
                    "The transaction date cannot be before the loan disbursement date.");
            // The unique index on the transaction table, reported the way core banking reports any
            // integrity failure: without saying which column.
            if (!string.IsNullOrWhiteSpace(externalId) && _transactions.Values.Any(t => t.ExternalId == externalId))
                return SimResult<SimTransaction>.DataIntegrity();

            var tx = NewTransaction(loan, SimTransactionType.Repayment, transactionDate, amount,
                string.IsNullOrWhiteSpace(externalId) ? null : externalId, idempotencyKey);
            tx.PaymentType = paymentType;
            Recalculate(loan);
            PostJournal(tx, reversal: false);
            return SimResult<SimTransaction>.Ok(tx);
        }
    }

    /// <summary>
    /// POST /loans/{id}/charges: a fee due on the instalment that falls due on or after
    /// <paramref name="dueOn"/> (the last one when none does). Repayments then pay it before that
    /// instalment's interest and principal, as RH-SHF's product order (penalties, fees, interest,
    /// principal) has it.
    /// </summary>
    public SimResult<SimLoan> AddCharge(long loanId, DateOnly dueOn, decimal amount)
    {
        lock (_gate)
        {
            if (!_loans.TryGetValue(loanId, out var loan))
                return SimResult<SimLoan>.NotFound("error.msg.loan.id.invalid", $"Loan with identifier {loanId} does not exist");
            if (amount <= 0)
                return SimResult<SimLoan>.Validation("amount", "The parameter `amount` must be greater than 0.");
            if (loan.Schedule.Count == 0)
                return SimResult<SimLoan>.Rule("error.msg.loan.charge.not.allowed", "The loan has no schedule to charge against.");
            var period = loan.Schedule.FirstOrDefault(p => p.Due >= dueOn) ?? loan.Schedule[^1];
            period.FeeDue += amount;
            Recalculate(loan);
            return SimResult<SimLoan>.Ok(loan);
        }
    }

    /// <summary>
    /// Core banking's periodic accrual job for one loan: an accrual transaction (type 10) recognising
    /// <paramref name="interest"/> of interest earned up to <paramref name="accruedOn"/>. It moves no
    /// balance the borrower owes; only the GL (interest receivable against income).
    /// </summary>
    public SimResult<SimTransaction> Accrue(long loanId, DateOnly accruedOn, decimal interest)
    {
        lock (_gate)
        {
            if (!_loans.TryGetValue(loanId, out var loan))
                return SimResult<SimTransaction>.NotFound("error.msg.loan.id.invalid", $"Loan with identifier {loanId} does not exist");
            if (loan.Status is not (SimLoanStatus.Active or SimLoanStatus.Overpaid))
                return SimResult<SimTransaction>.Rule("error.msg.loan.not.active", "Accruals run only on an active loan.");
            var tx = NewTransaction(loan, SimTransactionType.Accrual, accruedOn, interest, externalId: null, idempotencyKey: null);
            tx.InterestPortion = interest;
            PostJournal(tx, reversal: false);
            return SimResult<SimTransaction>.Ok(tx);
        }
    }

    /// <summary>
    /// POST /loans/{loanId}/transactions/{transactionId}?command=undo. As core banking: the transaction is
    /// found by id alone, whichever loan the path names, and undoing one already undone is accepted and
    /// posts its GL reversal again.
    /// </summary>
    public SimResult<SimTransaction> Undo(long pathLoanId, long transactionId)
    {
        lock (_gate)
        {
            if (!_transactions.TryGetValue(transactionId, out var tx))
                return SimResult<SimTransaction>.NotFound("error.msg.loan.transaction.id.invalid",
                    $"Transaction with identifier {transactionId} does not exist for loan with identifier {pathLoanId}.");
            if (tx.Type == SimTransactionType.Disbursement)
                return SimResult<SimTransaction>.Rule("error.msg.loan.transaction.update.not.allowed",
                    "A disbursement is undone with the undoDisbursal command, not by undoing the transaction.");
            var loan = _loans[tx.LoanId];
            tx.Reversed = true;
            tx.UndoCount++;
            Recalculate(loan);
            PostJournal(tx, reversal: true);
            return SimResult<SimTransaction>.Ok(tx);
        }
    }

    /// <summary>
    /// POST /loans/{loanId}/transactions/{transactionId} with no command: core banking's "adjust". As core banking: the
    /// transaction is found by id alone, whichever loan the path names, and one already reversed is reversed again; it is
    /// reversed and a new repayment of <paramref name="remaining"/> (with <paramref name="externalId"/>) posted in its place
    /// in one step. Only a repayment-type transaction can be adjusted.
    /// </summary>
    public SimResult<SimTransaction> Adjust(long pathLoanId, long transactionId, DateOnly transactionDate, decimal remaining, string? externalId,
        SimPaymentType? paymentType)
    {
        lock (_gate)
        {
            if (!_transactions.TryGetValue(transactionId, out var tx))
                return SimResult<SimTransaction>.NotFound("error.msg.loan.transaction.id.invalid",
                    $"Transaction with identifier {transactionId} does not exist for loan with identifier {pathLoanId}.");
            if (tx.Type is not (SimTransactionType.Repayment or SimTransactionType.GoodwillCredit))
                return SimResult<SimTransaction>.Rule("error.msg.loan.transaction.adjustment.is.only.allowed.to.repayment.or.waiver.or.creditbalancerefund.transactions",
                    "Only transactions of type repayment, waiver or credit balance refund can be adjusted.");
            if (remaining < 0)
                return SimResult<SimTransaction>.Validation("transactionAmount", "The parameter `transactionAmount` must be zero or greater.");
            if (!string.IsNullOrWhiteSpace(externalId) && _transactions.Values.Any(t => t.ExternalId == externalId))
                return SimResult<SimTransaction>.DataIntegrity();
            var loan = _loans[tx.LoanId];
            tx.Reversed = true;
            tx.UndoCount++;
            PostJournal(tx, reversal: true);
            SimTransaction result = tx;
            if (remaining > 0)
            {
                var replacement = NewTransaction(loan, SimTransactionType.Repayment, transactionDate, remaining,
                    string.IsNullOrWhiteSpace(externalId) ? null : externalId, idempotencyKey: null);
                replacement.PaymentType = paymentType ?? tx.PaymentType;
                result = replacement;
            }
            Recalculate(loan);
            if (result != tx) PostJournal(result, reversal: false);
            return SimResult<SimTransaction>.Ok(result);
        }
    }

    /// <summary>
    /// Core banking's nightly standing-instruction job for <paramref name="runDate"/>: for each active
    /// loan with an instruction, everything due by that date is debited from the linked savings account
    /// in one go, or nothing is and the run history says why.
    /// </summary>
    public IReadOnlyList<SimStandingInstructionRun> RunStandingInstructions(DateOnly runDate)
    {
        lock (_gate)
        {
            var runs = new List<SimStandingInstructionRun>();
            foreach (var loan in _loans.Values.Where(l => l.Status == SimLoanStatus.Active && l.StandingInstructionId is not null).ToList())
            {
                var due = loan.Schedule.Where(p => p.Due <= runDate).Sum(p => p.Outstanding);
                if (due <= 0) continue;
                var savings = _savings[loan.LinkAccountId!.Value];
                SimStandingInstructionRun run;
                if (savings.Balance >= due)
                {
                    savings.Balance -= due;
                    var tx = NewTransaction(loan, SimTransactionType.Repayment, runDate, due, externalId: null, idempotencyKey: null);
                    tx.ViaStandingInstruction = true;
                    tx.TransferId = _nextTransferId++;
                    Recalculate(loan);
                    PostJournal(tx, reversal: false);
                    run = new SimStandingInstructionRun(_nextRunId++, loan.StandingInstructionId!.Value, loan.Id, savings.Id, loan.ClientId,
                        due, true, runDate, null, tx.Id);
                }
                else
                {
                    run = new SimStandingInstructionRun(_nextRunId++, loan.StandingInstructionId!.Value, loan.Id, savings.Id, loan.ClientId,
                        due, false, runDate,
                        $"Insufficient account balance. Available {savings.Balance:0.00}, required {due:0.00}.", null);
                }
                _runs.Add(run);
                runs.Add(run);
            }
            return runs;
        }
    }

    // ── The other loan postings the CRMS sends (CRMS-LR-013) ─────────────────────────────────────

    private readonly List<SimLoanCharge> _charges = [];
    private long _nextLoanChargeId = 600;

    /// <summary>POST /loans/{id}/transactions?command=goodwillCredit: a credit to the loan, allocated like a repayment.</summary>
    public SimResult<SimTransaction> GoodwillCredit(long loanId, DateOnly transactionDate, decimal amount, string? externalId,
        string? idempotencyKey = null, SimPaymentType? paymentType = null) =>
        Post(loanId, SimTransactionType.GoodwillCredit, transactionDate, amount, externalId, idempotencyKey, paymentType);

    /// <summary>POST /loans/{id}/transactions?command=creditBalanceRefund: pays an overpaid loan's credit back out. Only on an
    /// overpaid loan, and for no more than the overpayment.</summary>
    public SimResult<SimTransaction> CreditBalanceRefund(long loanId, DateOnly transactionDate, decimal amount, string? externalId,
        string? idempotencyKey = null, SimPaymentType? paymentType = null)
    {
        lock (_gate)
        {
            if (_loans.TryGetValue(loanId, out var loan))
            {
                if (loan.Status != SimLoanStatus.Overpaid)
                    return SimResult<SimTransaction>.Rule("error.msg.loan.credit.balance.refund.account.is.not.overpaid",
                        "Loan: credit balance refund is allowed only on an overpaid loan.");
                if (amount > loan.Overpaid)
                    return SimResult<SimTransaction>.Rule("error.msg.transactionAmount.invalid.must.be.>zero.and<=overpaidamount",
                        "Transaction amount cannot be more than the overpaid amount.");
            }
            return Post(loanId, SimTransactionType.CreditBalanceRefund, transactionDate, amount, externalId, idempotencyKey, paymentType,
                allowedOn: [SimLoanStatus.Overpaid]);
        }
    }

    private SimResult<SimTransaction> Post(long loanId, SimTransactionType type, DateOnly transactionDate, decimal amount, string? externalId,
        string? idempotencyKey, SimPaymentType? paymentType, SimLoanStatus[]? allowedOn = null)
    {
        lock (_gate)
        {
            if (!_loans.TryGetValue(loanId, out var loan))
                return SimResult<SimTransaction>.NotFound("error.msg.loan.id.invalid", $"Loan with identifier {loanId} does not exist");
            if (amount <= 0)
                return SimResult<SimTransaction>.Validation("transactionAmount", "The parameter `transactionAmount` must be greater than 0.");
            if (!(allowedOn ?? [SimLoanStatus.Active, SimLoanStatus.Overpaid]).Contains(loan.Status))
                return SimResult<SimTransaction>.Rule("error.msg.loan.transaction.not.allowed", "The loan is not in a state that allows this transaction.");
            if (transactionDate > Today)
                return SimResult<SimTransaction>.Rule("error.msg.loan.transaction.cannot.be.a.future.date", "The transaction date cannot be in the future.");
            if (!string.IsNullOrWhiteSpace(externalId) && _transactions.Values.Any(t => t.ExternalId == externalId))
                return SimResult<SimTransaction>.DataIntegrity();
            var tx = NewTransaction(loan, type, transactionDate, amount, string.IsNullOrWhiteSpace(externalId) ? null : externalId, idempotencyKey);
            tx.PaymentType = paymentType;
            Recalculate(loan);
            PostJournal(tx, reversal: false);
            return SimResult<SimTransaction>.Ok(tx);
        }
    }

    /// <summary>
    /// POST /loans/{id}/charges with core banking's charge id and the CRMS's externalId, which core banking keeps unique
    /// on the loan-charge table: a second charge with it is refused with the generic integrity error.
    /// </summary>
    public SimResult<SimLoanCharge> AddCharge(long loanId, long chargeId, DateOnly dueOn, decimal amount, string? externalId)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(externalId) && _charges.Any(c => c.ExternalId == externalId))
                return SimResult<SimLoanCharge>.DataIntegrity();
            var added = AddCharge(loanId, dueOn, amount);
            if (!added.IsSuccess)
                return added.Status == System.Net.HttpStatusCode.NotFound
                    ? SimResult<SimLoanCharge>.NotFound(added.Code!, added.Message!)
                    : SimResult<SimLoanCharge>.Rule(added.Code!, added.Message!);
            var charge = new SimLoanCharge(_nextLoanChargeId++, loanId, chargeId, amount, dueOn,
                string.IsNullOrWhiteSpace(externalId) ? null : externalId);
            _charges.Add(charge);
            return SimResult<SimLoanCharge>.Ok(charge);
        }
    }

    public IReadOnlyList<SimLoanCharge> ChargesOf(long loanId)
    {
        lock (_gate) return _charges.Where(c => c.LoanId == loanId).OrderBy(c => c.Id).ToList();
    }

    // ── Internals ────────────────────────────────────────────────────────────────────────────────

    private SimSavingsAccount Savings(long id) =>
        _savings.TryGetValue(id, out var s) ? s : throw new InvalidOperationException($"No savings account {id}.");

    private SimTransaction NewTransaction(SimLoan loan, SimTransactionType type, DateOnly date, decimal amount, string? externalId, string? idempotencyKey)
    {
        var tx = new SimTransaction(_nextTransactionId++, loan.Id, type, date, amount)
        {
            ExternalId = externalId,
            IdempotencyKeySent = idempotencyKey,
            SubmittedAtUtc = UtcNow(),
        };
        _transactions[tx.Id] = tx;
        return tx;
    }

    /// <summary>
    /// Replays the loan's live transactions over a clean schedule, as core banking reprocesses after an
    /// undo: each repayment pays the oldest instalment's fees, then its interest, then its principal; what
    /// is left over is overpayment.
    /// </summary>
    private void Recalculate(SimLoan loan)
    {
        foreach (var p in loan.Schedule) { p.PrincipalPaid = 0; p.InterestPaid = 0; p.FeePaid = 0; }
        loan.Overpaid = 0;
        foreach (var tx in _transactions.Values.Where(t => t.LoanId == loan.Id && t.Type is SimTransactionType.Repayment or SimTransactionType.GoodwillCredit)
                     .OrderBy(t => t.Date).ThenBy(t => t.Id))
        {
            tx.PrincipalPortion = tx.InterestPortion = tx.OverpaymentPortion = tx.FeePortion = 0;
            if (tx.Reversed) continue;
            var left = tx.Amount;
            foreach (var p in loan.Schedule.OrderBy(p => p.Number))
            {
                if (left <= 0) break;
                var fee = Math.Min(left, p.FeeDue - p.FeePaid);
                p.FeePaid += fee; tx.FeePortion += fee; left -= fee;
                var interest = Math.Min(left, p.InterestDue - p.InterestPaid);
                p.InterestPaid += interest; tx.InterestPortion += interest; left -= interest;
                var principal = Math.Min(left, p.PrincipalDue - p.PrincipalPaid);
                p.PrincipalPaid += principal; tx.PrincipalPortion += principal; left -= principal;
            }
            tx.OverpaymentPortion = left;
            loan.Overpaid += left;
            tx.OutstandingAfter = loan.Schedule.Sum(p => p.PrincipalDue - p.PrincipalPaid);
        }
        // A credit balance refund pays the overpayment back out.
        loan.Overpaid -= _transactions.Values
            .Where(t => t.LoanId == loan.Id && t.Type == SimTransactionType.CreditBalanceRefund && !t.Reversed).Sum(t => t.Amount);

        if (loan.Status is SimLoanStatus.Active or SimLoanStatus.Closed or SimLoanStatus.Overpaid)
        {
            var outstanding = loan.Schedule.Sum(p => p.Outstanding);
            loan.Status = outstanding > 0 ? SimLoanStatus.Active
                : loan.Overpaid > 0 ? SimLoanStatus.Overpaid
                : SimLoanStatus.Closed;
        }
    }

    private void PostJournal(SimTransaction tx, bool reversal)
    {
        if (DropJournalEntries) return;
        var now = UtcNow();
        var visible = now + JournalEntryDelay;
        var lines = new List<(SimGlAccount Account, bool Debit, decimal Amount)>();
        if (tx.Type == SimTransactionType.Disbursement)
        {
            lines.Add((SimGlAccount.LoanPortfolio, true, tx.Amount));
            lines.Add((SimGlAccount.FundSource, false, tx.Amount));
        }
        else if (tx.Type == SimTransactionType.Accrual)
        {
            lines.Add((SimGlAccount.InterestReceivable, !reversal, tx.Amount));
            lines.Add((SimGlAccount.InterestIncome, reversal, tx.Amount));
        }
        else if (tx.Type == SimTransactionType.CreditBalanceRefund)
        {
            lines.Add((SimGlAccount.OverpaymentLiability, !reversal, tx.Amount));
            lines.Add((SimGlAccount.FundSource, reversal, tx.Amount));
        }
        else
        {
            // A reversal undoes what the repayment posted when it was made, so read its original split
            // from the entries already written rather than from the portions as they now stand.
            if (reversal)
            {
                var original = _journal.Where(j => j.LoanTransactionId == tx.Id && !j.IsReversal).ToList();
                foreach (var j in original) lines.Add((j.GlAccount, !j.Debit, j.Amount));
            }
            else
            {
                lines.Add((tx.Type == SimTransactionType.GoodwillCredit ? SimGlAccount.GoodwillExpense : SimGlAccount.FundSource, true, tx.Amount));
                if (tx.FeePortion > 0) lines.Add((SimGlAccount.FeeIncome, false, tx.FeePortion));
                if (tx.PrincipalPortion > 0) lines.Add((SimGlAccount.LoanPortfolio, false, tx.PrincipalPortion));
                if (tx.InterestPortion > 0) lines.Add((SimGlAccount.InterestIncome, false, tx.InterestPortion));
                if (tx.OverpaymentPortion > 0) lines.Add((SimGlAccount.OverpaymentLiability, false, tx.OverpaymentPortion));
            }
        }
        // A broken accounting rule: one credit line left out.
        if (!reversal && UnbalancedJournalNext > 0 && lines.Count > 1)
        {
            UnbalancedJournalNext--;
            lines.RemoveAt(lines.Count - 1);
        }
        // A journal written twice for the one transaction.
        var copies = 1;
        if (!reversal && DuplicateJournalNext > 0)
        {
            DuplicateJournalNext--;
            copies = 2;
        }
        for (var c = 0; c < copies; c++)
            foreach (var (account, debit, amount) in lines)
                _journal.Add(new SimJournalEntry(_nextJournalId++, tx.LoanId, tx.Id, $"L{tx.Id}", account, debit, amount, tx.Date, now, visible, reversal));
    }

    /// <summary>The next <c>n</c> postings are journalled twice (CRMS-LR-013 CBS-013).</summary>
    public int DuplicateJournalNext { get; set; }

    /// <summary>The next <c>n</c> postings are journalled with a credit line missing (CRMS-LR-013 CBS-014).</summary>
    public int UnbalancedJournalNext { get; set; }

    /// <summary>
    /// Monthly instalments with the simple product settings (equal principal unless the product is equal
    /// instalment, declining balance unless flat), through core banking's own generator
    /// (<see cref="SimScheduleEngine"/>).
    /// </summary>
    internal static List<SimSchedulePeriod> BuildSchedule(decimal principal, int numberOfRepayments, int repaymentEvery,
        decimal annualInterestRate, DateOnly start, bool equalInstallments, bool flat) =>
        SimScheduleEngine.Build(new SimScheduleTerms
        {
            Principal = principal,
            NumberOfRepayments = numberOfRepayments,
            RepaymentEvery = repaymentEvery,
            AnnualInterestRate = annualInterestRate,
            ExpectedDisbursementDate = start,
            Amortisation = equalInstallments ? SimAmortisation.EqualInstallments : SimAmortisation.EqualPrincipal,
            InterestMethod = flat ? SimInterestMethod.Flat : SimInterestMethod.DecliningBalance,
        });

    // ── Reschedule (POST /rescheduleloans, ?command=approve|reject) ─────────────────────────────────

    /// <summary>
    /// POST /rescheduleloans. As core banking: the loan must be active, the reschedule-from date must be the due
    /// date of an instalment not yet met, the reason must be a reschedule-reason code, and at least one change
    /// must be asked for. Nothing on the loan changes until the request is approved.
    /// </summary>
    public SimResult<SimRescheduleRequest> CreateReschedule(SimRescheduleInput input)
    {
        lock (_gate)
        {
            if (!_loans.TryGetValue(input.LoanId, out var loan))
                return SimResult<SimRescheduleRequest>.NotFound("error.msg.loan.id.invalid", $"Loan with identifier {input.LoanId} does not exist");
            if (loan.Status != SimLoanStatus.Active)
                return SimResult<SimRescheduleRequest>.Validation("loanId", "Loan is not active");
            if (input.RescheduleFromDate is not { } from)
                return SimResult<SimRescheduleRequest>.Validation("rescheduleFromDate", "The parameter `rescheduleFromDate` is mandatory.");
            if (input.SubmittedOnDate is { } submitted && loan.DisbursedOn is { } disbursed && submitted < disbursed)
                return SimResult<SimRescheduleRequest>.Validation("submittedOnDate", "Submission date cannot be before the loan disbursement date");
            if (input.RescheduleReasonId is not { } reason || !RescheduleReasonIds.Contains(reason))
                return SimResult<SimRescheduleRequest>.Validation("rescheduleReasonId", "The parameter `rescheduleReasonId` is mandatory.");
            if (input.GraceOnPrincipal is null && input.GraceOnInterest is null && input.ExtraTerms is null
                && input.NewInterestRate is null && input.AdjustedDueDate is null)
                return SimResult<SimRescheduleRequest>.Validation("graceOnPrincipal", "The parameter `graceOnPrincipal` is mandatory.");
            if (input.NewInterestRate is < 0)
                return SimResult<SimRescheduleRequest>.Validation("newInterestRate", "The parameter `newInterestRate` must be zero or greater.");
            if (input.AdjustedDueDate is { } adjusted && adjusted < from)
                return SimResult<SimRescheduleRequest>.Validation("rescheduleFromDate", "Adjusted due date cannot be before the reschedule from date");
            var instalment = loan.Schedule.FirstOrDefault(p => p.Due == from);
            if (instalment is null)
                return SimResult<SimRescheduleRequest>.Validation("rescheduleFromDate", "Repayment schedule installment does not exist");
            if (instalment.Complete)
                return SimResult<SimRescheduleRequest>.Validation("rescheduleFromDate", "Repayment schedule installment obligation met");

            var request = new SimRescheduleRequest(_nextRescheduleId++, loan.Id, input) { Status = SimRescheduleStatus.Submitted };
            _reschedules[request.Id] = request;
            return SimResult<SimRescheduleRequest>.Ok(request);
        }
    }

    /// <summary>POST /rescheduleloans/{id}?command=approve: the schedule is regenerated from the
    /// reschedule-from instalment on the new terms; instalments before it are kept as they were.</summary>
    public SimResult<SimRescheduleRequest> ApproveReschedule(long requestId, DateOnly approvedOn)
    {
        lock (_gate)
        {
            if (!_reschedules.TryGetValue(requestId, out var request))
                return SimResult<SimRescheduleRequest>.NotFound("error.msg.loan.reschedule.request.id.invalid",
                    $"Loan reschedule request with identifier {requestId} does not exist");
            if (request.Status != SimRescheduleStatus.Submitted)
                return SimResult<SimRescheduleRequest>.Validation("approvedOnDate", "Loan reschedule request is not in submitted and pending approval state");
            var loan = _loans[request.LoanId];
            if (loan.Status != SimLoanStatus.Active)
                return SimResult<SimRescheduleRequest>.Validation("loanId", "Loan is not active");
            var from = request.Input.RescheduleFromDate!.Value;
            var at = loan.Schedule.FindIndex(p => p.Due == from);
            if (at < 0)
                return SimResult<SimRescheduleRequest>.Validation("rescheduleFromDate", "Repayment schedule installment does not exist");

            var kept = loan.Schedule.Take(at).ToList();
            var start = at == 0 ? loan.Terms.ExpectedDisbursementDate : kept[^1].Due;
            var balance = at == 0 ? loan.Terms.Principal : kept[^1].BalanceAfter;
            var remaining = loan.Schedule.Count - at + (request.Input.ExtraTerms ?? 0);
            var rate = request.Input.NewInterestRate ?? loan.Terms.AnnualInterestRate;
            var rest = loan.Terms with
            {
                Principal = balance,
                NumberOfRepayments = remaining,
                AnnualInterestRate = rate,
                ExpectedDisbursementDate = start,
                RepaymentsStartingFromDate = request.Input.AdjustedDueDate ?? (at == 0 ? loan.Terms.RepaymentsStartingFromDate : null),
                GraceOnPrincipal = request.Input.GraceOnPrincipal ?? 0,
                GraceOnInterestPayment = request.Input.GraceOnInterest ?? 0,
                GraceOnInterestCharged = 0,
                DueDateVariations = [],
            };
            var regenerated = SimScheduleEngine.Build(rest, Calendar)
                .Select(p => new SimSchedulePeriod(p.Number + at, p.From, p.Due, p.PrincipalDue, p.InterestDue, p.BalanceAfter))
                .ToList();

            loan.Schedule.RemoveRange(at, loan.Schedule.Count - at);
            loan.Schedule.AddRange(regenerated);
            loan.AnnualInterestRate = rate;
            loan.NumberOfRepayments = loan.Schedule.Count;
            loan.Terms = loan.Terms with { AnnualInterestRate = rate, NumberOfRepayments = loan.Schedule.Count };
            Recalculate(loan);

            request.Status = SimRescheduleStatus.Approved;
            request.ApprovedOn = approvedOn;
            return SimResult<SimRescheduleRequest>.Ok(request);
        }
    }

    /// <summary>POST /rescheduleloans/{id}?command=reject.</summary>
    public SimResult<SimRescheduleRequest> RejectReschedule(long requestId, DateOnly rejectedOn)
    {
        lock (_gate)
        {
            if (!_reschedules.TryGetValue(requestId, out var request))
                return SimResult<SimRescheduleRequest>.NotFound("error.msg.loan.reschedule.request.id.invalid",
                    $"Loan reschedule request with identifier {requestId} does not exist");
            if (request.Status != SimRescheduleStatus.Submitted)
                return SimResult<SimRescheduleRequest>.Validation("rejectedOnDate", "Loan reschedule request is not in submitted and pending approval state");
            request.Status = SimRescheduleStatus.Rejected;
            request.RejectedOn = rejectedOn;
            return SimResult<SimRescheduleRequest>.Ok(request);
        }
    }

    public SimRescheduleRequest? FindReschedule(long id) { lock (_gate) return _reschedules.GetValueOrDefault(id); }

    public IReadOnlyList<SimRescheduleRequest> Reschedules { get { lock (_gate) return _reschedules.Values.OrderBy(r => r.Id).ToList(); } }
}

/// <summary>What a reschedule request asks for (POST /rescheduleloans).</summary>
public sealed record SimRescheduleInput(
    long LoanId,
    DateOnly? RescheduleFromDate,
    DateOnly? SubmittedOnDate,
    long? RescheduleReasonId,
    string? RescheduleReasonComment,
    int? GraceOnPrincipal = null,
    int? GraceOnInterest = null,
    int? ExtraTerms = null,
    decimal? NewInterestRate = null,
    DateOnly? AdjustedDueDate = null);

/// <summary>A command's processing result in core banking's log (processing_result_enum).</summary>
public enum SimCommandStatus
{
    Processed = 1,
    AwaitingApproval = 2,
    Rejected = 3,
}

/// <summary>One row of core banking's command log (m_portfolio_command_source) the simulator keeps for parked commands.</summary>
public sealed class SimCommand(long id, string actionName, string entityName, long? resourceId, string? commandJson, DateTime madeOn,
    Func<string?> apply)
{
    public long Id { get; } = id;
    public string ActionName { get; } = actionName;
    public string EntityName { get; } = entityName;
    public long? ResourceId { get; } = resourceId;
    public string? CommandJson { get; } = commandJson;
    public DateTime MadeOn { get; } = madeOn;
    public SimCommandStatus Status { get; set; } = SimCommandStatus.AwaitingApproval;
    public DateTime? CheckedOn { get; set; }
    /// <summary>Runs the command; null when it ran, else core banking's refusal.</summary>
    internal Func<string?> Apply { get; } = apply;
}

public enum SimRescheduleStatus
{
    Submitted = 100,
    Approved = 200,
    Rejected = 300,
}

public sealed class SimRescheduleRequest(long id, long loanId, SimRescheduleInput input)
{
    public long Id { get; } = id;
    public long LoanId { get; } = loanId;
    public SimRescheduleInput Input { get; } = input;
    public SimRescheduleStatus Status { get; set; }
    public DateOnly? ApprovedOn { get; set; }
    public DateOnly? RejectedOn { get; set; }
}

public enum SimLoanStatus
{
    SubmittedAndPendingApproval = 100,
    Approved = 200,
    Active = 300,
    Closed = 600,
    Overpaid = 700,
}

public enum SimTransactionType
{
    Disbursement = 1,
    Repayment = 2,
    Accrual = 10,
    CreditBalanceRefund = 20,
    GoodwillCredit = 23,
}

public sealed record SimClient(long Id, string DisplayName, int OfficeId, string OfficeName, string? ExternalId, string? MobileNo);

public sealed record SimLoanProduct(int Id, string Name, string ShortName, decimal AnnualInterestRate, int DefaultNumberOfRepayments,
    int RepaymentEvery, bool EqualInstallments, bool Flat, string CurrencyCode)
{
    public SimFrequency Frequency { get; init; } = SimFrequency.Months;
    public SimInterestPeriod InterestPeriod { get; init; } = SimInterestPeriod.SameAsRepaymentPeriod;
    /// <summary>1 = actual, or 360, 364, 365.</summary>
    public int DaysInYear { get; init; } = 1;
    /// <summary>1 = actual, or 30.</summary>
    public int DaysInMonth { get; init; } = 1;
    public int? InstallmentAmountInMultiplesOf { get; init; }
    public int GraceOnPrincipal { get; init; }
    public int GraceOnInterestPayment { get; init; }
    public int GraceOnInterestCharged { get; init; }
    public decimal? FixedPrincipalPercentagePerInstallment { get; init; }
    /// <summary>Core banking's multiDisburseLoan: an active loan takes further tranches up to its approved principal.</summary>
    public bool MultiDisburse { get; init; }
    /// <summary>Core banking's allowAttributeOverrides for repaymentEvery and graceOnPrincipalAndInterestPayment.
    /// When false, a loan's own interval and grace are replaced with the product's, silently, as core banking does.</summary>
    public bool AllowsAttributeOverrides { get; init; } = true;

    /// <summary>The loan's own copy of the product's settings, as core banking makes it when the loan is created.</summary>
    public SimScheduleTerms TermsFor(decimal principal, int numberOfRepayments, int repaymentEvery, decimal annualInterestRate,
        DateOnly expectedDisbursementDate) => new()
    {
        Principal = principal,
        NumberOfRepayments = numberOfRepayments,
        RepaymentEvery = repaymentEvery,
        Frequency = Frequency,
        AnnualInterestRate = annualInterestRate,
        InterestMethod = Flat ? SimInterestMethod.Flat : SimInterestMethod.DecliningBalance,
        Amortisation = EqualInstallments ? SimAmortisation.EqualInstallments : SimAmortisation.EqualPrincipal,
        InterestPeriod = InterestPeriod,
        DaysInYear = DaysInYear,
        DaysInMonth = DaysInMonth,
        InstallmentAmountInMultiplesOf = InstallmentAmountInMultiplesOf,
        GraceOnPrincipal = GraceOnPrincipal,
        GraceOnInterestPayment = GraceOnInterestPayment,
        GraceOnInterestCharged = GraceOnInterestCharged,
        FixedPrincipalPercentagePerInstallment = FixedPrincipalPercentagePerInstallment,
        ExpectedDisbursementDate = expectedDisbursementDate,
    };
}

public sealed class SimSavingsAccount(long id, string accountNo, string externalId, long clientId)
{
    public long Id { get; } = id;
    public string AccountNo { get; } = accountNo;
    public string ExternalId { get; } = externalId;
    public long ClientId { get; } = clientId;
    public decimal Balance { get; set; }
}

public sealed class SimLoan(long id, string accountNo, long clientId, int productId, string productName)
{
    public long Id { get; } = id;
    public string AccountNo { get; } = accountNo;
    public long ClientId { get; } = clientId;
    public int ProductId { get; } = productId;
    public string ProductName { get; } = productName;
    public string? ExternalId { get; init; }
    public decimal Principal { get; set; }
    public decimal ApprovedPrincipal { get; set; }
    public decimal AnnualInterestRate { get; set; }
    public int NumberOfRepayments { get; set; }
    public int RepaymentEvery { get; init; }
    /// <summary>The terms the schedule is generated from; a reschedule changes them.</summary>
    public SimScheduleTerms Terms { get; set; } = new();
    public bool EqualInstallments { get; init; }
    public bool Flat { get; init; }
    public SimLoanStatus Status { get; set; }
    public DateOnly SubmittedOn { get; init; }
    public DateOnly ExpectedDisbursementDate { get; init; }
    public DateOnly? ApprovedOn { get; set; }
    public DateOnly? DisbursedOn { get; set; }
    public long? LinkAccountId { get; init; }
    public bool CreateStandingInstruction { get; init; }
    public long? StandingInstructionId { get; set; }
    public decimal Overpaid { get; set; }
    public List<SimSchedulePeriod> Schedule { get; } = [];

    public decimal PrincipalOutstanding => Schedule.Sum(p => p.PrincipalDue - p.PrincipalPaid);
    public decimal InterestOutstanding => Schedule.Sum(p => p.InterestDue - p.InterestPaid);
    public decimal FeeOutstanding => Schedule.Sum(p => p.FeeDue - p.FeePaid);
    public decimal TotalOutstanding => PrincipalOutstanding + InterestOutstanding + FeeOutstanding;
    public DateOnly? MaturityDate => Schedule.Count == 0 ? null : Schedule[^1].Due;

    public static string StatusText(SimLoanStatus status) => status switch
    {
        SimLoanStatus.SubmittedAndPendingApproval => "Submitted and pending approval",
        SimLoanStatus.Approved => "Approved",
        SimLoanStatus.Active => "Active",
        SimLoanStatus.Closed => "Closed (obligations met)",
        SimLoanStatus.Overpaid => "Overpaid",
        _ => status.ToString(),
    };

    public static string StatusCode(SimLoanStatus status) => status switch
    {
        SimLoanStatus.SubmittedAndPendingApproval => "loanStatusType.submitted.and.pending.approval",
        SimLoanStatus.Approved => "loanStatusType.approved",
        SimLoanStatus.Active => "loanStatusType.active",
        SimLoanStatus.Closed => "loanStatusType.closed.obligations.met",
        SimLoanStatus.Overpaid => "loanStatusType.overpaid",
        _ => status.ToString(),
    };
}

public sealed class SimSchedulePeriod(int number, DateOnly from, DateOnly due, decimal principalDue, decimal interestDue, decimal balanceAfter)
{
    public int Number { get; } = number;
    public DateOnly From { get; } = from;
    public DateOnly Due { get; } = due;
    public decimal PrincipalDue { get; } = principalDue;
    public decimal InterestDue { get; } = interestDue;
    public decimal BalanceAfter { get; } = balanceAfter;
    public decimal PrincipalPaid { get; set; }
    public decimal InterestPaid { get; set; }
    /// <summary>Charges falling due with this instalment (<see cref="CoreBankingSimulator.AddCharge"/>).</summary>
    public decimal FeeDue { get; set; }
    public decimal FeePaid { get; set; }
    public decimal Outstanding => PrincipalDue - PrincipalPaid + InterestDue - InterestPaid + FeeDue - FeePaid;
    public bool Complete => Outstanding <= 0;
}

public sealed class SimTransaction(long id, long loanId, SimTransactionType type, DateOnly date, decimal amount)
{
    public long Id { get; } = id;
    public long LoanId { get; } = loanId;
    public SimTransactionType Type { get; } = type;
    public DateOnly Date { get; } = date;
    public decimal Amount { get; } = amount;
    public string? ExternalId { get; init; }
    public string? IdempotencyKeySent { get; init; }
    public DateTime SubmittedAtUtc { get; init; }
    public decimal PrincipalPortion { get; set; }
    public decimal InterestPortion { get; set; }
    public decimal FeePortion { get; set; }
    public decimal OverpaymentPortion { get; set; }
    public decimal OutstandingAfter { get; set; }
    public bool Reversed { get; set; }
    /// <summary>How many times undo was accepted for it; more than one is the double reversal core banking allows.</summary>
    public int UndoCount { get; set; }
    public bool ViaStandingInstruction { get; set; }
    /// <summary>The account transfer a standing-instruction debit was made by.</summary>
    public long? TransferId { get; set; }
    /// <summary>The payment type a teller or API posting named, if any.</summary>
    public SimPaymentType? PaymentType { get; set; }
}

/// <summary>A charge added to a loan (POST /loans/{id}/charges).</summary>
public sealed record SimLoanCharge(long Id, long LoanId, long ChargeId, decimal Amount, DateOnly DueDate, string? ExternalId);

/// <summary>A core banking payment type as a repayment names it (paymentTypeId on the request).</summary>
public sealed record SimPaymentType(long Id, string Name, bool IsCashPayment)
{
    public static readonly SimPaymentType Cash = new(1, "Cash", true);
    public static readonly SimPaymentType GmpOffset = new(9, "GMP Offset", false);
}

public sealed record SimGlAccount(int Id, string Name, string GlCode, string Type)
{
    public static readonly SimGlAccount LoanPortfolio = new(11, "Loans to customers", "130100", "ASSET");
    public static readonly SimGlAccount FundSource = new(12, "Customer savings control", "210100", "LIABILITY");
    public static readonly SimGlAccount InterestIncome = new(41, "Interest income on loans", "410100", "INCOME");
    public static readonly SimGlAccount OverpaymentLiability = new(22, "Loan overpayments", "220500", "LIABILITY");
    public static readonly SimGlAccount InterestReceivable = new(13, "Interest receivable on loans", "130500", "ASSET");
    public static readonly SimGlAccount FeeIncome = new(42, "Fee income on loans", "410200", "INCOME");
    public static readonly SimGlAccount GoodwillExpense = new(51, "Goodwill credits granted", "510900", "EXPENSE");
}

public sealed record SimJournalEntry(long Id, long LoanId, long LoanTransactionId, string TransactionRef, SimGlAccount GlAccount,
    bool Debit, decimal Amount, DateOnly TransactionDate, DateTime CreatedAtUtc, DateTime VisibleFromUtc, bool IsReversal);

public sealed record SimStandingInstructionRun(long Id, long StandingInstructionId, long LoanId, long SavingsId, long ClientId,
    decimal Amount, bool Success, DateOnly ExecutionDate, string? ErrorLog, long? LoanTransactionId);

/// <summary>A request as the HTTP surface received it.</summary>
public sealed record SimulatedCall(string Method, string Path, string? Body, string? IdempotencyKey, DateTime AtUtc);

/// <summary>The outcome of a simulator operation, carrying the HTTP status and error core banking would send.</summary>
public sealed class SimResult<T>
{
    public T? Value { get; private init; }
    public HttpStatusCode Status { get; private init; } = HttpStatusCode.OK;
    public string? Code { get; private init; }
    public string? Message { get; private init; }
    public string? Parameter { get; private init; }
    public bool IsSuccess => Status == HttpStatusCode.OK;

    public static SimResult<T> Ok(T value) => new() { Value = value };
    public static SimResult<T> NotFound(string code, string message) => new() { Status = HttpStatusCode.NotFound, Code = code, Message = message };
    public static SimResult<T> Validation(string parameter, string message) =>
        new() { Status = HttpStatusCode.BadRequest, Code = "validation.msg.validation.errors.exist", Message = message, Parameter = parameter };
    public static SimResult<T> Rule(string code, string message) => new() { Status = HttpStatusCode.Forbidden, Code = code, Message = message };
    /// <summary>Core banking's answer to any unique-constraint failure: it does not name the field.</summary>
    public static SimResult<T> DataIntegrity() => new()
    {
        Status = HttpStatusCode.Forbidden,
        Code = "error.msg.unknown.data.integrity.issue",
        Message = "Unknown data integrity issue with resource.",
    };

    /// <summary>
    /// Core banking's answer to a disbursement whose externalId a loan transaction already carries
    /// (LoanWritePlatformServiceJpaRepositoryImpl.saveAndFlushLoanWithDataIntegrityViolationChecks): a 400 validation
    /// error on the externalId parameter, which reads like a plain refusal but means the reference is already used.
    /// </summary>
    public static SimResult<T> DuplicateExternalId(string externalId) => new()
    {
        Status = HttpStatusCode.BadRequest,
        Code = "validation.msg.loan.transaction.externalId.value.must.be.unique",
        Message = "Failed data validation due to: value.must.be.unique.",
        Parameter = "externalId",
    };
}
