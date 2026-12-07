using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Cash;

/// <summary>What one pass of the collection-route worker did.</summary>
public sealed record CashWorkCounts(int Raised, int ToSuspense, int AllocationsRaised, int AllocationsWithdrawn, int ReversalsRaised);

/// <summary>
/// The collection-account route (CRMS-LR-010 channels A, B, C into a BOA account, and F): statement import, matching,
/// the two-person approval of every receipt before it reaches a loan, suspense, returned payments, and the hand-over of
/// approved amounts to the posting orchestrator (CRMS-LR-013) as FT-002 cash repayments. The CRMS never posts to core
/// banking from here: every naira goes through <see cref="FinancialPostingOrchestrator"/>, once, under its approval.
/// <para>
/// Matching runs strongest first and stops at the first rule that finds anything (CS-MATCH): a facility's approved
/// virtual account, then the structured payment reference (facility reference, core banking loan account number or
/// case reference), then the payer's account where it is the borrower's own BOA account linked at booking. Never by
/// name, amount or narration. Two facilities at the same level is ambiguous; nothing found is unidentified; both go to
/// suspense, where only two people (a manual match, IC maker and IC checker) or four (a suspense allocation) can move it.
/// </para>
/// </summary>
public class CollectionRouteService
{
    public const string SystemActor = "Collection-account route";
    public const string RouteOff =
        "The collection-account route is off. Statements can be imported, and receipts matched or released, only once two people turn on " +
        "\"Cash: collection-account route\" in Admin > Financial Controls and the bank's Collection-account route setting is On.";
    public const string EvidenceType = "Bank statement line";

    private readonly ICashRepaymentRepository _cash;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRepository _approvals;
    private readonly CreateApprovalRequestHandler _create;
    private readonly AddApprovalEvidenceHandler _evidence;
    private readonly SubmitApprovalRequestHandler _submit;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly IFineractDirectService _cbs;
    private readonly FinancialPostingOrchestrator _orchestrator;
    private readonly IFinancialPostingRepository _postings;
    private readonly IRoleRepository _roles;
    private readonly IFileStorageService _storage;
    private readonly CashRepaymentSettings _settings;
    private readonly ILogger<CollectionRouteService> _logger;
    private readonly TimeProvider _clock;

    public CollectionRouteService(ICashRepaymentRepository cash, ICreditFacilityRepository facilities, IApprovalRepository approvals,
        CreateApprovalRequestHandler create, AddApprovalEvidenceHandler evidence, SubmitApprovalRequestHandler submit, IFinancialSwitches switches,
        IServicingPolicy policy, IFineractDirectService cbs, FinancialPostingOrchestrator orchestrator, IFinancialPostingRepository postings,
        IRoleRepository roles, IFileStorageService storage, CashRepaymentSettings settings, ILogger<CollectionRouteService> logger,
        TimeProvider? clock = null)
    {
        _cash = cash;
        _facilities = facilities;
        _approvals = approvals;
        _create = create;
        _evidence = evidence;
        _submit = submit;
        _switches = switches;
        _policy = policy;
        _cbs = cbs;
        _orchestrator = orchestrator;
        _postings = postings;
        _roles = roles;
        _storage = storage;
        _settings = settings;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>On only when the switch is on and the bank's setting says the route is used (Dec 3).</summary>
    public async Task<bool> RouteOnAsync(CancellationToken ct = default) =>
        await _switches.IsOnAsync(FinancialSwitchNames.CashCollectionAccountRoute, null, null, ct)
        && string.Equals(await _policy.GetAsync<string>(ServicingPolicyKeys.CollectionAccountRoute, ct), "On", StringComparison.OrdinalIgnoreCase);

    private async Task<bool> MayAsync(Guid userId, string[] allowed, CancellationToken ct) =>
        userId != Guid.Empty && CashPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), allowed);

    // ── Import (channel F) ───────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<CashStatementImportDto>> ImportAsync(Guid collectionAccountId, string fileName, byte[] content, Guid userId,
        string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.Import, ct))
            return ApplicationResult<CashStatementImportDto>.Failure("Only Financial Control, GM Finance or a disbursement officer can import a bank statement.");
        if (!await RouteOnAsync(ct))
            return ApplicationResult<CashStatementImportDto>.Failure(RouteOff);
        if (content is null || content.Length == 0)
            return ApplicationResult<CashStatementImportDto>.Failure("The file is empty.");
        if (content.LongLength > _settings.MaxStatementBytes)
            return ApplicationResult<CashStatementImportDto>.Failure($"The file is larger than {_settings.MaxStatementBytes / (1024 * 1024)} MB.");

        var account = await _cash.GetAccountAsync(collectionAccountId, ct);
        // CS-VERIFY: only an approved collection account's statement is read; a virtual account has no statement of its own.
        if (account is null || !account.IsActive || account.Kind != CashCollectionAccountKind.CollectionAccount)
            return ApplicationResult<CashStatementImportDto>.Failure("Statements are imported only for an approved, active collection account.");

        // The same file again is the same import (CS-IDEM).
        var sha = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        if (await _cash.FindImportByFingerprintAsync(sha, ct) is { } earlier)
            return ApplicationResult<CashStatementImportDto>.Success(CashStatementImportDto.From(earlier, already: true));

        var parsed = CashStatementParsers.Parse(fileName, content);
        if (parsed.IsFailure)
            return ApplicationResult<CashStatementImportDto>.Failure($"The statement could not be read, so nothing was imported. {parsed.Error}");
        var p = parsed.Value;
        if (p.AccountNumber is { } named && CashCollectionAccount.Norm(named) != account.AccountNumber
            && !CashCollectionAccount.Norm(named).EndsWith(account.AccountNumber, StringComparison.Ordinal))
            return ApplicationResult<CashStatementImportDto>.Failure(
                $"The statement is for account {CashStatementLine.Mask(named)}, not the collection account {CashStatementLine.Mask(account.AccountNumber)}. Nothing was imported.");
        var currency = p.Currency ?? account.Currency;

        var now = Now;
        var correlation = $"cash_import_{Guid.NewGuid():N}";
        string? path = null;
        try
        {
            path = await _storage.UploadAsync("cash-statements", $"{account.Id:N}/{sha}-{Path.GetFileName(fileName ?? "statement")}", content,
                p.Format == CashStatementFormat.Csv ? "text/csv" : "text/plain", ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cash statement {Sha} could not be stored; imported without the stored copy", sha);
        }

        var import = CashStatementImport.Start(account, p.Format, fileName ?? "statement", sha, content.LongLength, path, currency, p.StatementNumber,
            p.PeriodFrom, p.PeriodTo, p.OpeningBalance, p.ClosingBalance, userId, userName, now, correlation);

        // One row per bank line: a line already held from any earlier file, or twice in this one, is not added again.
        var added = new List<CashStatementLine>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var already = 0;
        var seq = 0;
        foreach (var d in p.Lines)
        {
            seq++;
            var line = CashStatementLine.Read(import, seq, d, now);
            if (!seen.Add(line.IdentityKey)
                || await _cash.FindLineAsync(line.BankCode, line.AccountNumber, line.LineReference, line.ValueDate, line.Amount, ct) is not null)
            {
                already++;
                continue;
            }
            added.Add(line);
        }
        import.Count(p.Lines.Count, added.Count, already, p.Lines.Where(l => l.Direction == CashLineDirection.Credit).Sum(l => l.Amount),
            p.Lines.Where(l => l.Direction == CashLineDirection.Debit).Sum(l => l.Amount));

        await _cash.AddImportAsync(import, ct);
        foreach (var line in added)
            await _cash.AddLineAsync(line, ct);
        await Audit("StatementImport", import.Id, "Imported", null,
            $"{import.FileName} ({p.Format}, sha256 {sha[..12]}): {p.Lines.Count} lines read, {added.Count} new, {already} already held.", userId, userName,
            correlation, ct);
        if (!await _cash.TrySaveAsync(ct))
        {
            // The same file, or one of its lines, landed from a second import at the same moment: that one stands.
            if (await _cash.FindImportByFingerprintAsync(sha, ct) is { } winner)
                return ApplicationResult<CashStatementImportDto>.Success(CashStatementImportDto.From(winner, already: true));
            return ApplicationResult<CashStatementImportDto>.Failure(
                "Another import added some of these bank lines at the same moment. Import the file again: lines already held are skipped.");
        }
        _logger.LogInformation("Cash statement {Reference} imported for collection account {Account}: {Added} new lines, {Already} already held",
            import.Reference, CashStatementLine.Mask(account.AccountNumber), added.Count, already);

        // Matching runs after the import is safe: a failure here leaves the lines Received for the next pass.
        var canRequest = await MayAsync(userId, CashPermissions.Request, ct);
        foreach (var line in added.OrderBy(l => l.Sequence))
        {
            try
            {
                await ProcessLineAsync(line.Id, account, canRequest ? userId : null, userName, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Cash line {Line} of import {Import} could not be matched; it stays Received", line.Id, import.Reference);
            }
        }
        return ApplicationResult<CashStatementImportDto>.Success(CashStatementImportDto.From(import));
    }

    // ── Matching ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Works one received line: a return links to the credit it undoes; a credit is matched or held in suspense,
    /// and a matched credit is put forward for approval when <paramref name="requesterId"/> may raise requests.</summary>
    public async Task ProcessLineAsync(Guid lineId, CashCollectionAccount account, Guid? requesterId, string requesterName, CancellationToken ct = default)
    {
        var line = await _cash.GetLineAsync(lineId, ct);
        if (line is null) return;
        var now = Now;

        if (!line.IsCredit)
        {
            await ProcessDebitAsync(line, now, ct);
            await _cash.TrySaveAsync(ct);
            return;
        }
        if (line.Status != CashLineStatus.Received) return;

        // A payment notice naming this line's bank reference is kept as a hint (C1); it never decides anything.
        foreach (var n in (await _cash.GetOpenNoticesAsync(ct)).Where(n => NoticeFits(n, line)))
        {
            n.LineUp(line.Id);
            line.NoteNotice(n.Id);
            await Audit("PaymentNotice", n.Id, "LinedUp", null, $"Bank line {line.LineReference}", null, SystemActor, line.CorrelationId, ct);
            break;
        }

        var decision = await DecideMatchAsync(line, account, ct);
        if (decision.Facility is null)
        {
            await HoldAsync(line, line.Amount, decision.Reason!.Value, decision.Detail, decision.KnownFacility, now, ct);
            await _cash.TrySaveAsync(ct);
            return;
        }

        var f = decision.Facility;
        var matched = line.Match(f.Id, f.FacilityReference, decision.Method!.Value, decision.Detail, null, now);
        if (matched.IsFailure) return;
        await Audit("StatementLine", line.Id, "Matched", null, $"{decision.Method} to {f.FacilityReference}: {decision.Detail}", null, SystemActor,
            line.CorrelationId, ct);
        if (!await _cash.TrySaveAsync(ct)) return;

        if (requesterId is { } who)
        {
            var put = await PutForwardAsync(line.Id, who, requesterName, ct);
            if (!put.IsSuccess)
                _logger.LogInformation("Cash line {Line} matched to {Facility} but not put forward yet: {Error}", line.Id, f.FacilityReference, put.Error);
        }
    }

    private sealed record MatchDecision(CreditFacility? Facility, CashMatchMethod? Method, CashSuspenseReason? Reason, string Detail, CreditFacility? KnownFacility);

    private async Task<MatchDecision> DecideMatchAsync(CashStatementLine line, CashCollectionAccount account, CancellationToken ct)
    {
        if (!string.Equals(line.Currency, account.Currency, StringComparison.OrdinalIgnoreCase))
            return new(null, null, CashSuspenseReason.CurrencyMismatch, $"The receipt is in {line.Currency}; the collection account is in {account.Currency}.", null);

        // 1. A facility's own approved virtual account under this collection account.
        if (line.VirtualAccountNumber is { } va)
        {
            var mapped = (await _cash.GetActiveVirtualAccountsAsync(va, ct))
                .Where(v => v.ParentAccountNumber == account.AccountNumber && v.FacilityId is not null).ToList();
            var ids = mapped.Select(v => v.FacilityId!.Value).Distinct().ToList();
            if (ids.Count > 1)
                return new(null, null, CashSuspenseReason.Ambiguous, $"Virtual account {va} is mapped to {ids.Count} facilities.", null);
            if (ids.Count == 1 && await _facilities.GetByIdAsync(ids[0], ct) is { } byVa)
                return await EligibleAsync(byVa, line, account, CashMatchMethod.VirtualAccount, $"virtual account {va}");
        }

        // 2. The structured payment reference the bank carried: facility reference, loan account number or case reference.
        if (line.PaymentReference is { } reference)
        {
            var named = (await _cash.FindFacilitiesByReferenceAsync(reference, ct)).ToList();
            // A case reference names every cycle; only the live cycle can take money.
            if (named.Count > 1)
            {
                var live = named.Where(f => f.Status is CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid).ToList();
                if (live.Count == 1) named = live;
            }
            if (named.Count > 1)
                return new(null, null, CashSuspenseReason.Ambiguous, $"Payment reference {reference} names {named.Count} facilities.", null);
            if (named.Count == 1)
                return await EligibleAsync(named[0], line, account, CashMatchMethod.PaymentReference, $"payment reference {reference}");
        }

        // 3. The payer's account, where it is a borrower's own BOA account linked to the loan at booking.
        if (line.PayerAccountNumber is { } payer)
        {
            var repaidFrom = (await _cash.FindFacilitiesByRepaymentAccountAsync(payer, ct))
                .Where(f => f.Status is CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid).ToList();
            if (repaidFrom.Count > 1)
                return new(null, null, CashSuspenseReason.Ambiguous,
                    $"The payer's account {CashStatementLine.Mask(payer)} repays {repaidFrom.Count} live facilities.", null);
            if (repaidFrom.Count == 1)
                return await EligibleAsync(repaidFrom[0], line, account, CashMatchMethod.PayerAccount, $"payer account {CashStatementLine.Mask(payer)}");
        }

        // Never by name, amount or narration.
        return new(null, null, CashSuspenseReason.Unidentified,
            "No virtual account, payment reference or known payer account on the bank line names a facility.", null);
    }

    private Task<MatchDecision> EligibleAsync(CreditFacility f, CashStatementLine line, CashCollectionAccount account, CashMatchMethod method, string how)
    {
        if (!string.Equals(f.Currency, line.Currency, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(new MatchDecision(null, null, CashSuspenseReason.CurrencyMismatch,
                $"Matched by {how} to {f.FacilityReference}, which is in {f.Currency}; the receipt is in {line.Currency}.", f));
        // CS-XPROG: an account that collects for one programme never pays another programme's loan.
        if (account.Programme is { } prog && SwitchProgrammes.Canonical(prog) != SwitchProgrammes.Of(f))
            return Task.FromResult(new MatchDecision(null, null, CashSuspenseReason.LoanIneligible,
                $"Matched by {how} to {f.FacilityReference}, a {f.Programme} loan, but the account collects for {prog}.", f));
        if (f.Status is not (CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid) || f.CbsLoanId is null)
            return Task.FromResult(new MatchDecision(null, null, CashSuspenseReason.LoanIneligible,
                $"Matched by {how} to {f.FacilityReference}, which is {f.Status} and cannot take a repayment.", f));
        return Task.FromResult(new MatchDecision(f, method, null, how, null));
    }

    private static bool NoticeFits(CashPaymentNotice n, CashStatementLine line) =>
        n.BankReference is { Length: > 0 } r && n.Amount == line.Amount && string.Equals(n.Currency, line.Currency, StringComparison.OrdinalIgnoreCase)
        && (string.Equals(r, line.LineReference, StringComparison.OrdinalIgnoreCase) || string.Equals(r, line.PaymentReference, StringComparison.OrdinalIgnoreCase));

    private async Task<CashSuspenseItem> HoldAsync(CashStatementLine line, decimal amount, CashSuspenseReason reason, string detail, CreditFacility? facility,
        DateTime now, CancellationToken ct)
    {
        var item = CashSuspenseItem.Open(line, amount, reason, detail, facility?.Id, facility?.FacilityReference, now);
        await _cash.AddSuspenseAsync(item, ct);
        if (reason == CashSuspenseReason.Excess)
            line.HoldExcess(item.Id);
        else
            line.ToSuspense(item.Id, now);
        await Audit("SuspenseItem", item.Id, "Opened", null, $"{reason} {line.Currency} {amount:N2} from bank line {line.LineReference}: {detail}", null,
            SystemActor, line.CorrelationId, ct);
        return item;
    }

    // ── Returns and chargebacks ──────────────────────────────────────────────────────────────

    private async Task ProcessDebitAsync(CashStatementLine debit, DateTime now, CancellationToken ct)
    {
        if (debit.Status != CashLineStatus.NotARepayment || debit.ReturnOfReference is null) return;
        var credits = (await _cash.FindCreditsByReferenceAsync(debit.BankCode, debit.AccountNumber, debit.ReturnOfReference, ct))
            .Where(c => c.Status != CashLineStatus.Returned).ToList();
        if (credits.Count != 1)
        {
            await Audit("StatementLine", debit.Id, "ReturnNotLinked", null,
                $"Returns {debit.ReturnOfReference}, but {(credits.Count == 0 ? "no" : credits.Count.ToString())} receipt carries that reference.", null,
                SystemActor, debit.CorrelationId, ct);
            return;
        }
        var credit = credits[0];
        if (credit.MarkReturned(debit.Id, now).IsFailure) return;
        debit.MarkReturnOf(credit.Id);
        await Audit("StatementLine", credit.Id, "Returned", credit.StatusBeforeReturn?.ToString(),
            $"The bank took {credit.Currency} {debit.Amount:N2} back on line {debit.LineReference}. Nothing was reversed by the CRMS; a posted receipt is reversed only through its own approval.",
            null, SystemActor, debit.CorrelationId, ct);
        if (credit.SuspenseItemId is { } sid && await _cash.GetSuspenseAsync(sid, ct) is { } item)
            item.AddNote(Guid.Empty, SystemActor,
                $"The bank returned this money on line {debit.LineReference}. Release it with the bank's reference; it cannot be allocated.", now);
    }

    /// <summary>Asks for the reversal of a posted receipt the bank took back: a Reversal approval through all four stages, then
    /// FT-007 through the orchestrator. Never automatic.</summary>
    public async Task<ApplicationResult<CashLineDto>> RequestReversalAsync(Guid lineId, string note, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.Request, ct))
            return ApplicationResult<CashLineDto>.Failure("Only Financial Control, GM Finance or a disbursement officer can ask for a reversal.");
        if (!await RouteOnAsync(ct)) return ApplicationResult<CashLineDto>.Failure(RouteOff);
        if (string.IsNullOrWhiteSpace(note)) return ApplicationResult<CashLineDto>.Failure("Say why; the note goes with the request.");
        var line = await _cash.GetLineAsync(lineId, ct);
        if (line is null) return ApplicationResult<CashLineDto>.Failure("There is no receipt with that id.");
        if (line.PostingInstructionId is not { } pid || await _postings.GetAsync(pid, ct) is not { } posting || posting.Status != PostingStatus.Confirmed)
            return ApplicationResult<CashLineDto>.Failure("Only a receipt core banking confirmed on a loan can be reversed.");
        var facility = await _facilities.GetByIdAsync(line.FacilityId!.Value, ct);
        if (facility is null) return ApplicationResult<CashLineDto>.Failure("The receipt's facility was not found.");

        var raised = await RaiseApprovalAsync(ApprovalActionType.Reversal, facility, posting.Amount, CashSources.ReversalOf(line.Id),
            posting.ExternalTransactionReference, line.LineReference,
            $"Reverse posting {posting.Reference} of {line.Currency} {posting.Amount:N2}: the bank returned receipt {line.LineReference} of {line.ValueDate:dd MMM yyyy}. {note.Trim()}",
            $"CASH-REV-{line.Id:N}", line, userId, userName, ct);
        if (raised.IsFailure) return ApplicationResult<CashLineDto>.Failure(raised.Error);
        var marked = line.RequestReversal(raised.Value.Id);
        if (marked.IsFailure) return ApplicationResult<CashLineDto>.Failure(marked.Error);
        await Audit("StatementLine", line.Id, "ReversalRequested", null, $"Approval {raised.Value.Reference}: {note.Trim()}", userId, userName, line.CorrelationId, ct);
        if (!await _cash.TrySaveAsync(ct)) return ApplicationResult<CashLineDto>.Failure("Someone else changed this receipt a moment ago. Reload it and try again.");
        return ApplicationResult<CashLineDto>.Success(CashLineDto.From(line, posting.Status));
    }

    // ── Two people before a loan (CT-09) ─────────────────────────────────────────────────────

    /// <summary>
    /// Puts a matched receipt forward for the two-person approval (ManualCollectionMatch: IC maker and IC checker; the
    /// person who puts it forward can decide neither stage). What the loan can take is read from core banking now and capped
    /// by the bank's cap basis (the full live outstanding by default); anything above it is held in suspense (CT-06).
    /// </summary>
    public async Task<ApplicationResult<CashLineDto>> PutForwardAsync(Guid lineId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.Request, ct))
            return ApplicationResult<CashLineDto>.Failure("Only Financial Control, GM Finance or a disbursement officer can put a receipt forward.");
        if (!await RouteOnAsync(ct)) return ApplicationResult<CashLineDto>.Failure(RouteOff);
        var line = await _cash.GetLineAsync(lineId, ct);
        if (line is null) return ApplicationResult<CashLineDto>.Failure("There is no receipt with that id.");
        if (line.Status != CashLineStatus.Matched)
            return ApplicationResult<CashLineDto>.Failure($"This receipt is {line.Status}; only a matched receipt is put forward.");
        var facility = await _facilities.GetByIdAsync(line.FacilityId!.Value, ct);
        if (facility is null) return ApplicationResult<CashLineDto>.Failure("The receipt's facility was not found.");

        var takes = await WhatTheLoanTakesAsync(facility, ct);
        if (takes.IsFailure)
            return ApplicationResult<CashLineDto>.Failure(takes.Error);
        var now = Now;
        if (takes.Value <= 0)
        {
            await HoldAsync(line, line.Amount, CashSuspenseReason.LoanIneligible,
                $"Core banking shows {facility.FacilityReference} owes nothing that this receipt can pay.", facility, now, ct);
            await _cash.TrySaveAsync(ct);
            return ApplicationResult<CashLineDto>.Success(CashLineDto.From(line, null));
        }
        var applied = Math.Min(line.Amount, takes.Value);
        var excess = line.Amount - applied;

        var raised = await RaiseApprovalAsync(ApprovalActionType.ManualCollectionMatch, facility, applied, CashSources.OfLine(line.Id), null, line.LineReference,
            $"Collection-account receipt {line.LineReference} of {line.Currency} {line.Amount:N2} on {line.ValueDate:dd MMM yyyy}" +
            $"{(line.PayerAccountMasked is null ? "" : $" from account {line.PayerAccountMasked}")}, matched by {line.MatchMethod} ({line.MatchDetail}) " +
            $"to {facility.FacilityReference}: {line.Currency} {applied:N2} to the loan" +
            (excess > 0 ? $", {line.Currency} {excess:N2} held in suspense as excess." : "."),
            CashSources.OfLine(line.Id), line, userId, userName, ct);
        if (raised.IsFailure)
            return ApplicationResult<CashLineDto>.Failure(raised.Error);

        line = await _cash.GetLineAsync(lineId, ct) ?? line;
        var put = line.PutForward(raised.Value.Id, raised.Value.Reference, applied, now);
        if (put.IsFailure) return ApplicationResult<CashLineDto>.Failure(put.Error);
        if (excess > 0)
            await HoldAsync(line, excess, CashSuspenseReason.Excess,
                $"{line.Currency} {line.Amount:N2} received against {line.Currency} {applied:N2} {facility.FacilityReference} can take; the rest is held pending BOA's treatment.",
                facility, now, ct);
        await Audit("StatementLine", line.Id, "PutForward", null,
            $"Approval {raised.Value.Reference}: {line.Currency} {applied:N2} applied, {excess:N2} not applied.", userId, userName, line.CorrelationId, ct);
        if (!await _cash.TrySaveAsync(ct))
            return ApplicationResult<CashLineDto>.Failure("Someone else changed this receipt a moment ago. Reload it and check it again.");
        return ApplicationResult<CashLineDto>.Success(CashLineDto.From(line, null));
    }

    /// <summary>What the loan can take now: core banking's live figure on the bank's cap basis, less what CRMS postings already on their
    /// way claim. Core banking unreadable means nothing is assumed (CT-13).</summary>
    public async Task<Result<decimal>> WhatTheLoanTakesAsync(CreditFacility facility, CancellationToken ct)
    {
        if (facility.CbsLoanId is not { } loanId)
            return Result.Failure<decimal>($"{facility.FacilityReference} has no core banking loan.");
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
            return Result.Failure<decimal>("Core banking could not be read, so what the loan owes is not known. Nothing was assumed; try again when it answers.");
        var loan = read.Value.Loan;
        if (!loan.SummaryReported)
            return Result.Failure<decimal>("Core banking gave no summary for the loan, so what it owes is not known.");
        var basis = await _policy.GetAsync<string>(ServicingPolicyKeys.CapBasis, ct);
        var today = CreditFacility.BankDate(Now);
        var cap = string.Equals(basis, "DueAndOverdue", StringComparison.Ordinal)
            ? loan.RepaymentSchedule.Where(p => DateOnly.FromDateTime(p.DueDate) <= today).Sum(p => p.TotalOutstanding)
            : loan.Summary.TotalOutstanding;
        var claims = (await _postings.GetForFacilityAsync(facility.Id, ct))
            .Where(i => i.Rule.ReducesObligation && i.Status is PostingStatus.Approved or PostingStatus.Queued or PostingStatus.Sending
                or PostingStatus.Sent or PostingStatus.Unknown)
            .Sum(i => i.Amount);
        return Result.Success(Math.Max(0m, cap - claims));
    }

    // ── Suspense ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Asks for suspense money to go to a loan. Identifying the borrower of unidentified or ambiguous money is a manual
    /// match (IC maker and IC checker); every other move is a suspense allocation (all four stages). Capped at what the
    /// loan takes now; the rest stays held.
    /// </summary>
    public async Task<ApplicationResult<CashSuspenseItemDto>> RequestAllocationAsync(Guid itemId, string facilityReference, decimal amount, bool manualMatch,
        string note, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.Request, ct))
            return ApplicationResult<CashSuspenseItemDto>.Failure("Only Financial Control, GM Finance or a disbursement officer can ask for suspense money to be applied.");
        if (!await RouteOnAsync(ct)) return ApplicationResult<CashSuspenseItemDto>.Failure(RouteOff);
        var item = await _cash.GetSuspenseAsync(itemId, ct);
        if (item is null) return ApplicationResult<CashSuspenseItemDto>.Failure("There is no suspense item with that id.");
        if (manualMatch && !item.NeedsIdentification)
            return ApplicationResult<CashSuspenseItemDto>.Failure("A manual match identifies unidentified or ambiguous money. This item is held for another reason; ask for a suspense allocation.");
        var line = await _cash.GetLineAsync(item.LineId, ct);
        if (line?.Status == CashLineStatus.Returned)
            return ApplicationResult<CashSuspenseItemDto>.Failure("The bank took this money back; it can only be released.");
        if (item.Reason == CashSuspenseReason.CurrencyMismatch)
            return ApplicationResult<CashSuspenseItemDto>.Failure("Money in another currency cannot be applied to a loan; release it to BOA operations.");
        var facility = await _facilities.GetByReferenceAsync(facilityReference?.Trim() ?? "", ct);
        if (facility is null) return ApplicationResult<CashSuspenseItemDto>.Failure("No loan was found with that reference.");
        if (!string.Equals(facility.Currency, item.Currency, StringComparison.OrdinalIgnoreCase))
            return ApplicationResult<CashSuspenseItemDto>.Failure($"{facility.FacilityReference} is in {facility.Currency}; the money is in {item.Currency}.");
        if (facility.Status is not (CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid))
            return ApplicationResult<CashSuspenseItemDto>.Failure($"{facility.FacilityReference} is {facility.Status} and cannot take a repayment.");
        if (await _cash.GetAccountAsync(line?.CollectionAccountId ?? Guid.Empty, ct) is { Programme: { } prog }
            && SwitchProgrammes.Canonical(prog) != SwitchProgrammes.Of(facility))
            return ApplicationResult<CashSuspenseItemDto>.Failure($"The account collects for {prog}; {facility.FacilityReference} is a {facility.Programme} loan.");
        if (amount <= 0 || amount > item.Remaining)
            return ApplicationResult<CashSuspenseItemDto>.Failure($"Give an amount above zero and no more than the {item.Currency} {item.Remaining:N2} held.");
        var takes = await WhatTheLoanTakesAsync(facility, ct);
        if (takes.IsFailure) return ApplicationResult<CashSuspenseItemDto>.Failure(takes.Error);
        if (amount > takes.Value)
            return ApplicationResult<CashSuspenseItemDto>.Failure(
                $"{facility.FacilityReference} can take {item.Currency} {takes.Value:N2} now; ask for no more than that. The rest stays held.");

        var action = manualMatch ? ApprovalActionType.ManualCollectionMatch : ApprovalActionType.SuspenseAllocation;
        var source = item.NextSourceId();
        var raised = await RaiseApprovalAsync(action, facility, decimal.Round(amount, 2), source, null, item.BankReference,
            $"{(manualMatch ? "Manual match" : "Suspense allocation")} of {item.Currency} {amount:N2} from {item.Reference} (bank line {item.BankReference}, {item.Reason}) " +
            $"to {facility.FacilityReference}. {note.Trim()}", source, line, userId, userName, ct);
        if (raised.IsFailure) return ApplicationResult<CashSuspenseItemDto>.Failure(raised.Error);
        item = await _cash.GetSuspenseAsync(itemId, ct) ?? item;
        var requested = item.RequestAllocation(facility.Id, facility.FacilityReference, amount, raised.Value.Id, raised.Value.Reference, userId, userName, note, Now);
        if (requested.IsFailure) return ApplicationResult<CashSuspenseItemDto>.Failure(requested.Error);
        item.SetPendingSource(source);
        await Audit("SuspenseItem", item.Id, manualMatch ? "ManualMatchRequested" : "AllocationRequested", null,
            $"{item.Currency} {amount:N2} to {facility.FacilityReference}, approval {raised.Value.Reference}", userId, userName, line?.CorrelationId, ct);
        if (!await _cash.TrySaveAsync(ct))
            return ApplicationResult<CashSuspenseItemDto>.Failure("Someone else changed this item a moment ago. Reload it and check it again.");
        return ApplicationResult<CashSuspenseItemDto>.Success(CashSuspenseItemDto.From(item));
    }

    public async Task<ApplicationResult<CashSuspenseItemDto>> RequestReleaseAsync(Guid itemId, decimal amount, string note, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.Request, ct))
            return ApplicationResult<CashSuspenseItemDto>.Failure("Only Financial Control, GM Finance or a disbursement officer can ask for a release.");
        if (!await RouteOnAsync(ct)) return ApplicationResult<CashSuspenseItemDto>.Failure(RouteOff);
        var item = await _cash.GetSuspenseAsync(itemId, ct);
        if (item is null) return ApplicationResult<CashSuspenseItemDto>.Failure("There is no suspense item with that id.");
        var r = item.RequestRelease(amount, userId, userName, note, Now);
        if (r.IsFailure) return ApplicationResult<CashSuspenseItemDto>.Failure(r.Error);
        await Audit("SuspenseItem", item.Id, "ReleaseRequested", null, $"{item.Currency} {amount:N2}: {note}", userId, userName, null, ct);
        return await SaveItemAsync(item, ct);
    }

    public async Task<ApplicationResult<CashSuspenseItemDto>> DecideReleaseAsync(Guid itemId, bool confirm, string? bankReference, string? note, Guid userId,
        string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.ConfirmRelease, ct))
            return ApplicationResult<CashSuspenseItemDto>.Failure("Only a Financial Control checker or GM Finance can confirm a release.");
        if (!await RouteOnAsync(ct)) return ApplicationResult<CashSuspenseItemDto>.Failure(RouteOff);
        var item = await _cash.GetSuspenseAsync(itemId, ct);
        if (item is null) return ApplicationResult<CashSuspenseItemDto>.Failure("There is no suspense item with that id.");
        var r = item.DecideRelease(confirm, userId, userName, bankReference, note, Now);
        if (r.IsFailure) return ApplicationResult<CashSuspenseItemDto>.Failure(r.Error);
        await Audit("SuspenseItem", item.Id, confirm ? "ReleaseConfirmed" : "ReleaseRejected", null, $"{bankReference} {note}".Trim(), userId, userName, null, ct);
        return await SaveItemAsync(item, ct);
    }

    public async Task<ApplicationResult<CashSuspenseItemDto>> AssignOwnerAsync(Guid itemId, string owner, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.Reconcile, ct))
            return ApplicationResult<CashSuspenseItemDto>.Failure("Only Internal Control, Financial Control or GM Finance can assign suspense items.");
        var item = await _cash.GetSuspenseAsync(itemId, ct);
        if (item is null) return ApplicationResult<CashSuspenseItemDto>.Failure("There is no suspense item with that id.");
        var r = item.AssignOwner(owner, userId, userName, Now);
        if (r.IsFailure) return ApplicationResult<CashSuspenseItemDto>.Failure(r.Error);
        await Audit("SuspenseItem", item.Id, "OwnerAssigned", null, owner, userId, userName, null, ct);
        return await SaveItemAsync(item, ct);
    }

    private async Task<ApplicationResult<CashSuspenseItemDto>> SaveItemAsync(CashSuspenseItem item, CancellationToken ct) =>
        await _cash.TrySaveAsync(ct)
            ? ApplicationResult<CashSuspenseItemDto>.Success(CashSuspenseItemDto.From(item))
            : ApplicationResult<CashSuspenseItemDto>.Failure("Someone else changed this item a moment ago. Reload it and check it again.");

    // ── Approved → posting instruction (worker) ──────────────────────────────────────────────

    /// <summary>
    /// Hands every approved receipt, suspense allocation and reversal to the posting orchestrator (FT-002 / FT-007), and sends
    /// back to suspense what two people turned down. Runs whatever the switches say for the bookkeeping; the orchestrator
    /// refuses to raise a posting while its own switches are off, and the receipt then simply waits (nothing is lost).
    /// </summary>
    public async Task<CashWorkCounts> ProcessApprovalsAsync(CancellationToken ct = default)
    {
        int raised = 0, toSuspense = 0, allocRaised = 0, allocWithdrawn = 0, reversals = 0;

        foreach (var lineId in (await _cash.GetLinesByStatusAsync([CashLineStatus.AwaitingApproval], 200, ct)).Select(l => l.Id).ToList())
        {
            var line = await _cash.GetLineAsync(lineId, ct);
            if (line?.ApprovalRequestId is not { } aid) continue;
            var approval = await _approvals.GetRequestAsync(aid, ct);
            if (approval is null) continue;
            if (approval.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Cancelled)
            {
                var facility = line.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
                await HoldAsync(line, line.AppliedAmount ?? line.Amount, CashSuspenseReason.MatchRejected,
                    $"Approval {approval.Reference} was {approval.Status.ToString().ToLowerInvariant()}; the money waits for a person.", facility, Now, ct);
                if (await _cash.TrySaveAsync(ct)) toSuspense++;
                continue;
            }
            if (approval.Status != ApprovalRequestStatus.Approved) continue;
            var posted = await RaiseLinePostingAsync(line, approval, ct);
            if (posted) raised++;
        }

        foreach (var item in await _cash.GetSuspenseItemsAsync(openOnly: true, 500, ct))
        {
            if (item.Status != CashSuspenseStatus.AllocationPending || item.PendingApprovalRequestId is not { } aid) continue;
            var tracked = await _cash.GetSuspenseAsync(item.Id, ct);
            if (tracked is null) continue;
            var approval = await _approvals.GetRequestAsync(aid, ct);
            if (approval is null) continue;
            if (approval.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Cancelled)
            {
                tracked.WithdrawAllocation($"Approval {approval.Reference} was {approval.Status.ToString().ToLowerInvariant()}.", SystemActor, Now);
                if (await _cash.TrySaveAsync(ct)) allocWithdrawn++;
                continue;
            }
            if (approval.Status != ApprovalRequestStatus.Approved) continue;
            if (await RaiseAllocationPostingAsync(tracked, approval, ct)) allocRaised++;
        }

        foreach (var line in await _cash.GetLinesByStatusAsync([CashLineStatus.Returned], 200, ct))
        {
            if (line.ReversalApprovalRequestId is not { } rid || line.ReversalInstructionId is not null) continue;
            var tracked = await _cash.GetLineAsync(line.Id, ct);
            var approval = await _approvals.GetRequestAsync(rid, ct);
            if (tracked is null || approval is null) continue;
            if (approval.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Cancelled)
            {
                tracked.ReversalWithdrawn();
                await _cash.TrySaveAsync(ct);
                continue;
            }
            if (approval.Status != ApprovalRequestStatus.Approved) continue;
            if (await RaiseReversalPostingAsync(tracked, approval, ct)) reversals++;
        }

        return new CashWorkCounts(raised, toSuspense, allocRaised, allocWithdrawn, reversals);
    }

    private async Task<DateOnly> ValueDateAsync(DateOnly received, CancellationToken ct) =>
        await _policy.GetAsync<bool>(ServicingPolicyKeys.BackdatingAllowed, ct) ? received : CreditFacility.BankDate(Now);

    private async Task<bool> RaiseLinePostingAsync(CashStatementLine line, ApprovalRequest approval, CancellationToken ct)
    {
        var facility = await _facilities.GetByIdAsync(line.FacilityId!.Value, ct);
        if (facility is null) return false;
        var source = CashSources.OfLine(line.Id);
        // A crash after the instruction was saved but before the receipt was: the instruction is found again, never raised twice.
        var existing = await _postings.FindBySourceAsync(PostingSourceSystem.Crms, source, FinancialTransactionType.CashRepayment, ct);
        FinancialPostingInstruction instruction;
        if (existing is not null) instruction = existing;
        else
        {
            var draft = new PostingInstructionDraft(FinancialTransactionType.CashRepayment, PostingSourceSystem.Crms, source, facility.Id,
                facility.FacilityReference, ApprovalProgrammes.Of(facility), null, line.AppliedAmount!.Value, line.Currency,
                await ValueDateAsync(line.ValueDate, ct), approval.Id, approval.Version,
                Narrative: $"Collection-account receipt {line.LineReference} of {line.ValueDate:yyyy-MM-dd}");
            var submitted = await _orchestrator.SubmitAsync(draft, Guid.Empty, SystemActor, line.CorrelationId, ct);
            if (submitted.IsFailure)
            {
                _logger.LogInformation("Cash line {Line}: approved, posting not raised yet: {Error}", line.Id, submitted.Error);
                return false;
            }
            instruction = submitted.Value;
        }
        line = await _cash.GetLineAsync(line.Id, ct) ?? line;
        if (line.RaisePosting(instruction.Id, instruction.IdempotencyKey, Now).IsFailure) return false;
        await Audit("StatementLine", line.Id, "PostingRaised", null, $"Posting {instruction.Reference} ({instruction.IdempotencyKey}) for {line.Currency} {instruction.Amount:N2}",
            null, SystemActor, line.CorrelationId, ct);
        return await _cash.TrySaveAsync(ct);
    }

    private async Task<bool> RaiseAllocationPostingAsync(CashSuspenseItem item, ApprovalRequest approval, CancellationToken ct)
    {
        if (item.PendingFacilityId is not { } fid || item.PendingSourceId is not { } source) return false;
        var facility = await _facilities.GetByIdAsync(fid, ct);
        if (facility is null) return false;
        var existing = await _postings.FindBySourceAsync(PostingSourceSystem.Crms, source, FinancialTransactionType.CashRepayment, ct);
        FinancialPostingInstruction instruction;
        if (existing is not null) instruction = existing;
        else
        {
            var draft = new PostingInstructionDraft(FinancialTransactionType.CashRepayment, PostingSourceSystem.Crms, source, facility.Id,
                facility.FacilityReference, ApprovalProgrammes.Of(facility), null, item.PendingAmount, item.Currency,
                await ValueDateAsync(item.ValueDate, ct), approval.Id, approval.Version,
                Narrative: $"From suspense {item.Reference} (bank line {item.BankReference})");
            var submitted = await _orchestrator.SubmitAsync(draft, Guid.Empty, SystemActor, null, ct);
            if (submitted.IsFailure)
            {
                _logger.LogInformation("Suspense {Item}: approved, posting not raised yet: {Error}", item.Reference, submitted.Error);
                return false;
            }
            instruction = submitted.Value;
        }
        item = await _cash.GetSuspenseAsync(item.Id, ct) ?? item;
        if (item.AllocationRaised(instruction.Id, instruction.IdempotencyKey, SystemActor, Now).IsFailure) return false;
        await Audit("SuspenseItem", item.Id, "AllocationRaised", null, $"Posting {instruction.Reference} for {item.Currency} {instruction.Amount:N2}", null,
            SystemActor, null, ct);
        return await _cash.TrySaveAsync(ct);
    }

    private async Task<bool> RaiseReversalPostingAsync(CashStatementLine line, ApprovalRequest approval, CancellationToken ct)
    {
        if (line.PostingInstructionId is not { } pid || await _postings.GetAsync(pid, ct) is not { } original) return false;
        if (!long.TryParse(original.ExternalTransactionReference, out var cbsTxn)) return false;
        var facility = await _facilities.GetByIdAsync(original.FacilityId, ct);
        if (facility is null) return false;
        var source = CashSources.ReversalOf(line.Id);
        var existing = await _postings.FindBySourceAsync(PostingSourceSystem.Crms, source, FinancialTransactionType.RepaymentReversal, ct);
        FinancialPostingInstruction instruction;
        if (existing is not null) instruction = existing;
        else
        {
            var draft = new PostingInstructionDraft(FinancialTransactionType.RepaymentReversal, PostingSourceSystem.Crms, source, facility.Id,
                facility.FacilityReference, ApprovalProgrammes.Of(facility), null, original.Amount, original.Currency, CreditFacility.BankDate(Now),
                approval.Id, approval.Version, ReversesInstructionId: original.Id, ReversesCbsTransactionId: cbsTxn,
                Narrative: $"Bank returned receipt {line.LineReference}");
            var submitted = await _orchestrator.SubmitAsync(draft, Guid.Empty, SystemActor, line.CorrelationId, ct);
            if (submitted.IsFailure)
            {
                _logger.LogInformation("Cash line {Line}: reversal approved, not raised yet: {Error}", line.Id, submitted.Error);
                return false;
            }
            instruction = submitted.Value;
        }
        line = await _cash.GetLineAsync(line.Id, ct) ?? line;
        line.ReversalRaised(instruction.Id);
        await Audit("StatementLine", line.Id, "ReversalRaised", null, $"Reversal posting {instruction.Reference}", null, SystemActor, line.CorrelationId, ct);
        return await _cash.TrySaveAsync(ct);
    }

    // ── Approval raising ─────────────────────────────────────────────────────────────────────

    /// <summary>Raises the request through the approval engine's own handlers, attaches the bank line as evidence (as the
    /// requester) and submits it. The same key again gives the same request back.</summary>
    private async Task<Result<ApprovalRequest>> RaiseApprovalAsync(ApprovalActionType action, CreditFacility facility, decimal amount, string source,
        string? original, string subject, string description, string key, CashStatementLine? line, Guid userId, string userName, CancellationToken ct)
    {
        var created = await _create.Handle(new CreateApprovalRequestCommand(action, facility.Id, null, amount, description, userId, userName, null,
            source, original, subject, line?.CorrelationId, key), ct);
        if (!created.IsSuccess) return Result.Failure<ApprovalRequest>(created.Error ?? "The approval could not be raised.");
        var request = await _approvals.GetRequestAsync(created.Data!.Id, ct);
        if (request is null) return Result.Failure<ApprovalRequest>("The approval could not be read back.");
        if (request.Status == ApprovalRequestStatus.Draft)
        {
            if (request.ActiveEvidence().Count == 0)
            {
                var evidence = await _evidence.Handle(new AddApprovalEvidenceCommand(request.Id, EvidenceType,
                    $"bank-line-{(line?.LineReference ?? source).Replace('/', '-')}.json", "application/json", EvidenceOf(line, source), null, userId, userName), ct);
                if (!evidence.IsSuccess) return Result.Failure<ApprovalRequest>(evidence.Error ?? "The bank line could not be attached.");
            }
            var submitted = await _submit.Handle(new SubmitApprovalRequestCommand(request.Id, userId, userName), ct);
            if (!submitted.IsSuccess) return Result.Failure<ApprovalRequest>(submitted.Error ?? "The approval could not be submitted.");
            request = await _approvals.GetRequestAsync(request.Id, ct) ?? request;
        }
        return Result.Success(request);
    }

    /// <summary>The bank line as evidence: everything the statement said, the payer's account masked.</summary>
    private static byte[] EvidenceOf(CashStatementLine? l, string source) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(l is null
        ? new { source }
        : (object)new
        {
            source, bank = l.BankCode, collectionAccount = CashStatementLine.Mask(l.AccountNumber), reference = l.LineReference,
            valueDate = l.ValueDate.ToString("yyyy-MM-dd"), postingDate = l.PostingDate?.ToString("yyyy-MM-dd"), amount = l.Amount, currency = l.Currency,
            direction = l.Direction.ToString(), payerAccount = l.PayerAccountMasked, payerName = l.PayerName, virtualAccount = l.VirtualAccountNumber,
            paymentReference = l.PaymentReference, narration = l.Narration, channel = l.Channel.ToString(), matchedBy = l.MatchMethod?.ToString(),
            matchDetail = l.MatchDetail, importId = l.ImportId, receivedAt = l.ReceivedAt,
        }));

    private Task Audit(string type, Guid id, string action, string? oldValue, string? newValue, Guid? userId, string actor, string? correlation,
        CancellationToken ct) =>
        _cash.AddAuditAsync(CashAuditEntry.Of(type, id, action, oldValue, newValue, userId == Guid.Empty ? null : userId, actor, Now, correlation), ct);
}
