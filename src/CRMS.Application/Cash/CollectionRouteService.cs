using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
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
    private readonly RepaymentReservationService _reservations;
    private readonly MixedRepaymentCoordinator _coordination;
    private readonly IRepaymentReservationRepository _reservationRepo;
    private readonly FinancialPostingOrchestrator _orchestrator;
    private readonly IFinancialPostingRepository _postings;
    private readonly IRoleRepository _roles;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFileStorageService _storage;
    private readonly CashRepaymentSettings _settings;
    private readonly ILogger<CollectionRouteService> _logger;
    private readonly TimeProvider _clock;

    public CollectionRouteService(ICashRepaymentRepository cash, ICreditFacilityRepository facilities, IApprovalRepository approvals,
        CreateApprovalRequestHandler create, AddApprovalEvidenceHandler evidence, SubmitApprovalRequestHandler submit, IFinancialSwitches switches,
        IServicingPolicy policy, RepaymentReservationService reservations, MixedRepaymentCoordinator coordination,
        IRepaymentReservationRepository reservationRepo, FinancialPostingOrchestrator orchestrator, IFinancialPostingRepository postings,
        IRoleRepository roles, ILoanServicingRepository servicing, IFileStorageService storage, CashRepaymentSettings settings,
        ILogger<CollectionRouteService> logger, TimeProvider? clock = null)
    {
        _servicing = servicing;
        _reservations = reservations;
        _coordination = coordination;
        _reservationRepo = reservationRepo;
        _cash = cash;
        _facilities = facilities;
        _approvals = approvals;
        _create = create;
        _evidence = evidence;
        _submit = submit;
        _switches = switches;
        _policy = policy;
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
        // Only matching runs here. Putting a matched receipt forward (the collection route) or naming it as a mixed repayment's cash
        // component is a person's choice in the match queue.
        foreach (var line in added.OrderBy(l => l.Sequence))
        {
            try
            {
                await ProcessLineAsync(line.Id, account, null, userName, ct);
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
        if (account.Programme is { } prog && !CollectsFor(prog, f))
            return Task.FromResult(new MatchDecision(null, null, CashSuspenseReason.LoanIneligible,
                $"Matched by {how} to {f.FacilityReference}, a {f.Programme} loan, but the account collects for {prog}.", f));
        if (f.Status is not (CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid) || f.CbsLoanId is null)
            return Task.FromResult(new MatchDecision(null, null, CashSuspenseReason.LoanIneligible,
                $"Matched by {how} to {f.FacilityReference}, which is {f.Status} and cannot take a repayment.", f));
        return Task.FromResult(new MatchDecision(f, method, null, how, null));
    }

    /// <summary>CS-XPROG: whether an account collecting for <paramref name="accountProgramme"/> may pay this loan. A generic
    /// programme (RH-SHF) covers each of its specific programmes; a specific one (RH-SHF-DRY-2026) only itself, never another of
    /// the same family (RH-SHF-DRY-2025).</summary>
    public static bool CollectsFor(string accountProgramme, CreditFacility f) =>
        SwitchProgrammes.Covers(accountProgramme, f.Programme ?? SwitchProgrammes.Of(f.Track));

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
        if (!await _cash.TrySaveAsync(ct)) return;
        await StopUsesOfReturnedAsync(credit.Id, ct);
    }

    /// <summary>
    /// A credit the bank took back stops every use of it that has not been handed to core banking yet: the room its own
    /// reservation holds (a receipt waiting for its approval, a mixed repayment's cash component not yet posted) and a
    /// suspense allocation waiting for its approval are let go, so an approval that completes afterwards finds nothing to
    /// post. A use already handed to core banking is not undone here: the cash reconciliation reports it
    /// (CashReversalMismatch) for a person. Runs on the return and again on every approvals pass, so a release that lost a
    /// race is tried again. Returns how many uses it stopped.
    /// </summary>
    private async Task<int> StopUsesOfReturnedAsync(Guid lineId, CancellationToken ct)
    {
        var line = await _cash.GetLineAsync(lineId, ct);
        if (line is not { Status: CashLineStatus.Returned }) return 0;
        var stopped = 0;
        var why = $"The bank took back receipt {line.LineReference}.";

        // The line's own reservation, while no posting carries it (a posting already raised is followed by its own outcome).
        if (line.ReservationId is { } rid && await _reservationRepo.GetReservationAsync(rid, ct) is { IsActive: true, PostingInstructionId: null } r)
        {
            var released = await _reservations.ReleaseAsync(rid, why, SystemActor, null, ct, save: false);
            if (released.Ok)
            {
                await Audit("StatementLine", line.Id, "ReservationReleased", line.StatusBeforeReturn?.ToString(),
                    $"Reservation #{r.Sequence} ({line.Currency} {r.Amount:N2}) let go: {why}", null, SystemActor, line.CorrelationId, ct);
                if (await _cash.TrySaveAsync(ct)) stopped++;
            }
            else _logger.LogWarning("Returned cash line {Line}: reservation {Reservation} not released yet: {Error}", line.Id, rid, released.Message);
        }

        // A suspense allocation still waiting for its approval.
        if (line.SuspenseItemId is { } sid && await _cash.GetSuspenseAsync(sid, ct) is { Status: CashSuspenseStatus.AllocationPending } item)
        {
            if (item.PendingReservationId is { } prid)
            {
                var released = await _reservations.ReleaseAsync(prid, why, SystemActor, null, ct, save: false);
                if (!released.Ok)
                {
                    _logger.LogWarning("Returned cash line {Line}: suspense reservation {Reservation} not released yet: {Error}", line.Id, prid, released.Message);
                    return stopped;
                }
            }
            // Released and withdrawn in one save: the item never shows a pending allocation whose room is gone.
            if (item.WithdrawAllocation($"{why} Nothing of it can be allocated now; release it with the bank's reference.", SystemActor, Now).IsSuccess
                && await _cash.TrySaveAsync(ct))
                stopped++;
        }
        return stopped;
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

        // The reversal is what settles the receipt's reversal difference, so that one difference does not hold its own fix (MC-024).
        var mismatch = (await _servicing.GetExceptionsAsync(facility.Id, ct)).FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open
            && x.SubjectKey == CashReconciliationService.KeyOf(line.Id) + ServicingExceptionType.CashReversalMismatch);
        // What stands on the loan is what is reversed: all of it, or what a partial reversal (CRMS-LR-014 RC-004) left in its place.
        var raised = await RaiseApprovalAsync(ApprovalActionType.Reversal, facility, posting.AmountOnLoan, CashSources.ReversalOf(line.Id),
            posting.CbsTransactionOnLoan?.ToString() ?? posting.ExternalTransactionReference, mismatch?.Id.ToString() ?? line.LineReference,
            $"Reverse posting {posting.Reference} of {line.Currency} {posting.AmountOnLoan:N2}: the bank returned receipt {line.LineReference} of {line.ValueDate:dd MMM yyyy}. {note.Trim()}",
            $"CASH-REV-{line.Id:N}", line, userId, userName, ct);
        if (raised.IsFailure) return ApplicationResult<CashLineDto>.Failure(raised.Error);
        var marked = line.RequestReversal(raised.Value.Id);
        if (marked.IsFailure) return ApplicationResult<CashLineDto>.Failure(marked.Error);
        await Audit("StatementLine", line.Id, "ReversalRequested", null, $"Approval {raised.Value.Reference}: {note.Trim()}", userId, userName, line.CorrelationId, ct);
        if (!await _cash.TrySaveAsync(ct)) return ApplicationResult<CashLineDto>.Failure("Someone else changed this receipt a moment ago. Reload it and try again.");
        return ApplicationResult<CashLineDto>.Success(CashLineDto.From(line, posting.Status));
    }

    /// <summary>
    /// The CRMS-LR-014 reversal of what a returned credit still stands for on a loan (the Wave C gap in CS-REV): a suspense
    /// allocation or a mixed repayment's cash component that core banking confirmed before the bank took the money back, reported
    /// as CashReversalMismatch. Each standing posting is reversed through the general correction workflow (a Reversal approval
    /// through all four stages by default, then FT-007 through the orchestrator), naming the receipt's reversal difference as what
    /// it settles, so that difference never holds its own cure. Never automatic; nothing is reversed by the return itself.
    /// </summary>
    public async Task<ApplicationResult<IReadOnlyList<Corrections.CorrectionDto>>> RequestReturnedCreditReversalAsync(Guid lineId, Guid? instructionId,
        string note, IReadOnlyList<Corrections.CorrectionEvidenceFile> evidence, Guid userId, string userName,
        Corrections.FinancialCorrectionService corrections, CancellationToken ct = default)
    {
        static ApplicationResult<IReadOnlyList<Corrections.CorrectionDto>> No(string why) => ApplicationResult<IReadOnlyList<Corrections.CorrectionDto>>.Failure(why);
        if (!await MayAsync(userId, CashPermissions.Request, ct))
            return No("Only Financial Control, GM Finance or a disbursement officer can ask for a reversal.");
        if (!await RouteOnAsync(ct)) return No(RouteOff);
        if (string.IsNullOrWhiteSpace(note)) return No("Say why; the note goes with the request.");
        var line = await _cash.GetLineAsync(lineId, ct);
        if (line is null) return No("There is no receipt with that id.");
        if (line.Status != CashLineStatus.Returned)
            return No($"Receipt {line.LineReference} is {line.Status}; this is for a credit the bank took back after it reached a loan.");
        if (line.ReversalApprovalRequestId is not null)
            return No($"Receipt {line.LineReference}'s own posting already has a reversal under way; it is followed there.");

        // What the credit still stands for in core banking: its own posting, the posting carrying its reservation, its suspense allocations.
        var ids = new List<Guid>();
        if (line.PostingInstructionId is { } own) ids.Add(own);
        if (line.ReservationId is { } rid && (await _reservationRepo.GetReservationAsync(rid, ct))?.PostingInstructionId is { } carried) ids.Add(carried);
        foreach (var item in await _cash.GetSuspenseOfLineAsync(line.Id, ct))
            for (var n = 1; n <= item.AllocationCount; n++)
                if (await _postings.FindBySourceAsync(PostingSourceSystem.Crms, CashSuspenseItem.SourceIdOf(item.Id, n), FinancialTransactionType.CashRepayment, ct) is { } i)
                    ids.Add(i.Id);
        var standing = new List<FinancialPostingInstruction>();
        foreach (var id in ids.Distinct())
            if (await _postings.GetAsync(id, ct) is { Status: PostingStatus.Confirmed } i && (instructionId is null || i.Id == instructionId))
                standing.Add(i);
        if (standing.Count == 0)
            return No($"Nothing raised from receipt {line.LineReference} stands confirmed in core banking; there is nothing to reverse.");

        var raised = new List<Corrections.CorrectionDto>();
        foreach (var i in standing)
        {
            var mismatch = (await _servicing.GetExceptionsAsync(i.FacilityId, ct)).FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open
                && x.SubjectKey == CashReconciliationService.KeyOf(line.Id) + ServicingExceptionType.CashReversalMismatch);
            var r = await corrections.RequestReversalAsync(new Corrections.RequestReversalCommand(i.FacilityId, i.Id, null, i.AmountOnLoan,
                Domain.Aggregates.Corrections.CorrectionReasonCode.BankReturn,
                $"The bank took back receipt {line.LineReference} of {line.ValueDate:dd MMM yyyy} after posting {i.Reference} was confirmed. {note.Trim()}",
                evidence, userId, userName, $"CASH-RET:{line.Id:N}:{i.Id:N}", SubjectExceptionId: mismatch?.Id, SourceKind: "CashReturn",
                SourceReference: line.LineReference, CorrelationId: line.CorrelationId), ct);
            if (!r.IsSuccess) return No($"Posting {i.Reference}: {r.Error}");
            raised.Add(r.Data!);
            await Audit("StatementLine", line.Id, "CorrectionRequested", null, $"Reversal {r.Data!.Reference} of posting {i.Reference}: {note.Trim()}", userId,
                userName, line.CorrelationId, ct);
        }
        await _cash.TrySaveAsync(ct);
        return ApplicationResult<IReadOnlyList<Corrections.CorrectionDto>>.Success(raised);
    }

    // ── Two people before a loan (CT-09) ─────────────────────────────────────────────────────

    /// <summary>
    /// Puts a matched receipt forward for the two-person approval (ManualCollectionMatch: IC maker and IC checker; the
    /// person who puts it forward can decide neither stage). The receipt first reserves room on the loan through the one
    /// per-loan reservation ledger every channel shares (<see cref="RepaymentReservationService"/>): what core banking says
    /// the loan owes now, less what other repayments (grain, cash, a mixed repayment) already reserved or have on their way.
    /// What does not fit is held in suspense (CT-06, BOA Dec 4); nothing of it is ever a negative balance or a fee.
    /// </summary>
    public async Task<ApplicationResult<CashLineDto>> PutForwardAsync(Guid lineId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.Request, ct))
            return ApplicationResult<CashLineDto>.Failure("Only Financial Control, GM Finance or a disbursement officer can put a receipt forward.");
        if (!await RouteOnAsync(ct)) return ApplicationResult<CashLineDto>.Failure(RouteOff);
        var line = await _cash.GetLineAsync(lineId, ct);
        if (line is null) return ApplicationResult<CashLineDto>.Failure("There is no receipt with that id.");
        if (!line.IsMatchedAndUnreserved)
            return ApplicationResult<CashLineDto>.Failure($"This receipt is {line.Status}; only a matched, unreserved receipt is put forward.");
        var facility = await _facilities.GetByIdAsync(line.FacilityId!.Value, ct);
        if (facility is null) return ApplicationResult<CashLineDto>.Failure("The receipt's facility was not found.");

        var o = await ReserveLineAsync(line, facility, null, ct);
        var now = Now;
        line = await _cash.GetLineAsync(lineId, ct) ?? line;
        if (o.Reservation is not { } reservation || !reservation.IsActive || reservation.StatementLineId != line.Id)
        {
            // Nothing of it fits (the loan owes nothing more, or other repayments reserved it all), or the loan takes no
            // repayments: the money waits in suspense for a person. Anything else (core banking unreadable, an open
            // difference on the loan, a race) leaves the receipt matched for the next try: nothing is assumed (CT-13).
            if (o.Reservation is null && (o.ExcessAmount > 0 || o.Decision == ReservationDecision.Refused))
            {
                await HoldAsync(line, line.Amount, CashSuspenseReason.LoanIneligible,
                    $"{facility.FacilityReference} cannot take it now: {o.Message}", facility, now, ct);
                await _cash.TrySaveAsync(ct);
                return ApplicationResult<CashLineDto>.Success(CashLineDto.From(line, null));
            }
            return ApplicationResult<CashLineDto>.Failure($"Nothing was reserved on {facility.FacilityReference}, so the receipt stays matched. {o.Message}");
        }
        var applied = reservation.Amount;
        var excess = line.Amount - applied;

        var raised = await RaiseApprovalAsync(ApprovalActionType.ManualCollectionMatch, facility, applied, CashSources.OfLine(line.Id), null, line.LineReference,
            $"Collection-account receipt {line.LineReference} of {line.Currency} {line.Amount:N2} on {line.ValueDate:dd MMM yyyy}" +
            $"{(line.PayerAccountMasked is null ? "" : $" from account {line.PayerAccountMasked}")}, matched by {line.MatchMethod} ({line.MatchDetail}) " +
            $"to {facility.FacilityReference}: {line.Currency} {applied:N2} to the loan (reservation #{reservation.Sequence})" +
            (excess > 0 ? $", {line.Currency} {excess:N2} held in suspense as excess." : "."),
            CashSources.OfLine(line.Id), line, userId, userName, ct);
        // The reservation is kept: it is keyed on the line, so the next try finds and uses it rather than reserving twice.
        if (raised.IsFailure) return ApplicationResult<CashLineDto>.Failure(raised.Error);

        line = await _cash.GetLineAsync(lineId, ct) ?? line;
        var put = line.PutForward(raised.Value.Id, raised.Value.Reference, reservation.Id, applied, now);
        if (put.IsFailure) return ApplicationResult<CashLineDto>.Failure(put.Error);
        if (excess > 0)
            await HoldAsync(line, excess, CashSuspenseReason.Excess,
                $"{line.Currency} {line.Amount:N2} received against {line.Currency} {applied:N2} {facility.FacilityReference} can take; the rest is held pending BOA's treatment.",
                facility, now, ct);
        await Audit("StatementLine", line.Id, "PutForward", null,
            $"Reservation #{reservation.Sequence}, approval {raised.Value.Reference}: {line.Currency} {applied:N2} applied, {excess:N2} not applied.",
            userId, userName, line.CorrelationId, ct);
        if (!await _cash.TrySaveAsync(ct))
            return ApplicationResult<CashLineDto>.Failure("Someone else changed this receipt a moment ago. Reload it and check it again.");
        return ApplicationResult<CashLineDto>.Success(CashLineDto.From(line, null));
    }

    /// <summary>Reserves a matched bank credit on its loan through the shared ledger, keyed on the line: the same line again
    /// is the same reservation, and the line's id is unique on the reservation, so one bank credit backs one reservation.</summary>
    private Task<ReservationOutcome> ReserveLineAsync(CashStatementLine line, CreditFacility facility, string? group, CancellationToken ct) =>
        _reservations.ReserveAsync(new ReservationRequest(ReservationChannel.Cash, CashSources.OfLine(line.Id), facility.Id, facility.FacilityReference,
            null, line.Amount, line.Currency, line.LineReference,
            $"Bank line {line.LineReference} of {line.ValueDate:yyyy-MM-dd} on {line.BankCode} {CashStatementLine.Mask(line.AccountNumber)}, matched by {line.MatchMethod}",
            AllowPartial: true, GroupReference: group, ArrivedAt: line.ReceivedAt, CorrelationId: line.CorrelationId, StatementLineId: line.Id,
            RecordExcess: false), ct);

    /// <summary>
    /// The cash component of a mixed repayment (CRMS-LR-011) must be a real bank credit: a matched collection-account
    /// statement line, named by its id (or its CASH-LINE- key), on the same loan, with the bank's reference and the full
    /// amount it carries, and not yet reserved by anything. It is reserved through the same ledger, keyed on the line, so
    /// one bank credit backs one reservation whichever path asks. What does not fit is held in the cash suspense queue.
    /// </summary>
    public async Task<ApplicationResult<ReservationOutcomeDto>> ReserveForMixedAsync(Guid facilityId, string sourceKey, decimal amount, string currency,
        string bankReference, string? borrowerId, Guid userId, string userName, CancellationToken ct = default)
    {
        var key = sourceKey?.Trim() ?? "";
        if (LineIdOf(key) is not { } lineId)
            return ApplicationResult<ReservationOutcomeDto>.Failure(
                "A cash source is a matched bank statement line: send the line's id (from the match queue) as sourceKey.");
        var line = await _cash.GetLineAsync(lineId, ct);
        if (line is null || !line.IsCredit)
            return ApplicationResult<ReservationOutcomeDto>.Failure("No bank credit on a collection-account statement has that id.");
        var facility = await _facilities.GetByIdAsync(facilityId, ct);
        if (facility is null) return ApplicationResult<ReservationOutcomeDto>.Failure("No loan matches that facility.");
        if (line.FacilityId != facility.Id)
            return ApplicationResult<ReservationOutcomeDto>.Failure($"Bank line {line.LineReference} is not matched to {facility.FacilityReference}.");
        // The same request again answers with the first reservation (MIX-011).
        if (line.Status == CashLineStatus.ReservedForMixed && line.ReservationId is { } held
            && await _reservationRepo.GetReservationAsync(held, ct) is { } first)
            return ApplicationResult<ReservationOutcomeDto>.Success(ReservationOutcomeDto.From(
                new ReservationOutcome(ReservationDecision.Duplicate, first, null, first.Amount, first.CutAmount,
                    $"Bank line {line.LineReference} already backs reservation #{first.Sequence}. Nothing new was reserved."), CashSources.OfLine(line.Id), amount));
        if (!line.IsMatchedAndUnreserved)
            return ApplicationResult<ReservationOutcomeDto>.Failure(
                $"Bank line {line.LineReference} is {line.Status}{(line.ReservationId is null ? "" : " and already reserved")}; only a matched, unreserved bank credit can be a cash source.");
        var bank = bankReference?.Trim() ?? "";
        if (!string.Equals(bank, line.LineReference, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(bank, line.PaymentReference, StringComparison.OrdinalIgnoreCase))
            return ApplicationResult<ReservationOutcomeDto>.Failure($"The bank reference does not match bank line {line.LineReference}.");
        if (amount != line.Amount || !string.Equals(currency?.Trim(), line.Currency, StringComparison.OrdinalIgnoreCase))
            return ApplicationResult<ReservationOutcomeDto>.Failure(
                $"Bank line {line.LineReference} is for {line.Currency} {line.Amount:N2}; a bank credit is reserved whole, for what it carries.");
        if (!await _reservations.EnabledAsync(facility, ct))
            return ApplicationResult<ReservationOutcomeDto>.Failure("Mixed cash and grain repayment is not switched on for this loan's programme.");

        var o = await _reservations.ReserveAsync(new ReservationRequest(ReservationChannel.Cash, CashSources.OfLine(line.Id), facility.Id,
            facility.FacilityReference, borrowerId, line.Amount, line.Currency, line.LineReference,
            $"Bank line {line.LineReference} of {line.ValueDate:yyyy-MM-dd}, matched by {line.MatchMethod}, put to a mixed repayment by {userName}",
            AllowPartial: true, ArrivedAt: line.ReceivedAt, CorrelationId: line.CorrelationId, StatementLineId: line.Id, RecordExcess: false), ct);
        if (o.Reservation is { IsActive: true } r && r.StatementLineId == line.Id)
        {
            line = await _cash.GetLineAsync(lineId, ct) ?? line;
            var now = Now;
            if (line.ReserveForMixed(r.Id, r.Amount, now).IsSuccess)
            {
                var excess = line.Amount - r.Amount;
                if (excess > 0)
                    await HoldAsync(line, excess, CashSuspenseReason.Excess,
                        $"{line.Currency} {line.Amount:N2} received against {line.Currency} {r.Amount:N2} {facility.FacilityReference} can take; the rest is held pending BOA's treatment.",
                        facility, now, ct);
                await Audit("StatementLine", line.Id, "ReservedForMixed", CashLineStatus.Matched.ToString(),
                    $"Reservation #{r.Sequence}: {line.Currency} {r.Amount:N2} as the cash component of a mixed repayment, {excess:N2} held.", userId, userName,
                    line.CorrelationId, ct);
                // On a lost race the reservation is kept: it is keyed on the line, so the next try finds and uses it.
                if (!await _cash.TrySaveAsync(ct))
                    return ApplicationResult<ReservationOutcomeDto>.Failure("Someone else changed this bank line a moment ago. Reload it and try again.");
            }
        }
        return ApplicationResult<ReservationOutcomeDto>.Success(ReservationOutcomeDto.From(o, CashSources.OfLine(line.Id), amount));
    }

    /// <summary>A statement line's id, as a bare id or its CASH-LINE- key.</summary>
    public static Guid? LineIdOf(string key)
    {
        var k = key.StartsWith(CashSources.LinePrefix, StringComparison.OrdinalIgnoreCase) ? key[CashSources.LinePrefix.Length..] : key;
        return Guid.TryParse(k, out var id) && id != Guid.Empty ? id : null;
    }

    // ── Suspense ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Asks for suspense money to go to a loan. Identifying the borrower of unidentified or ambiguous money is a manual
    /// match (IC maker and IC checker); every other move is a suspense allocation (all four stages). The amount is reserved
    /// on the loan first through the shared ledger, and must fit whole; the rest stays held.
    /// </summary>
    public async Task<ApplicationResult<CashSuspenseItemDto>> RequestAllocationAsync(Guid itemId, string facilityReference, decimal amount, bool manualMatch,
        string note, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.Request, ct))
            return ApplicationResult<CashSuspenseItemDto>.Failure("Only Financial Control, GM Finance or a disbursement officer can ask for suspense money to be applied.");
        if (!await RouteOnAsync(ct)) return ApplicationResult<CashSuspenseItemDto>.Failure(RouteOff);
        if (string.IsNullOrWhiteSpace(note)) return ApplicationResult<CashSuspenseItemDto>.Failure("Say why; the note is kept with the item.");
        var item = await _cash.GetSuspenseAsync(itemId, ct);
        if (item is null) return ApplicationResult<CashSuspenseItemDto>.Failure("There is no suspense item with that id.");
        if (item.Status != CashSuspenseStatus.Open)
            return ApplicationResult<CashSuspenseItemDto>.Failure($"This item is {item.Status}; finish the open request first.");
        if (manualMatch && !item.NeedsIdentification)
            return ApplicationResult<CashSuspenseItemDto>.Failure("A manual match identifies unidentified or ambiguous money. This item is held for another reason; ask for a suspense allocation.");
        var line = await _cash.GetLineAsync(item.LineId, ct);
        if (line?.Status == CashLineStatus.Returned)
            return ApplicationResult<CashSuspenseItemDto>.Failure("The bank took this money back; it can only be released.");
        if (item.Reason == CashSuspenseReason.CurrencyMismatch)
            return ApplicationResult<CashSuspenseItemDto>.Failure("Money in another currency cannot be applied to a loan; release it to BOA operations.");
        if (item.Reason == CashSuspenseReason.Disputed)
            return ApplicationResult<CashSuspenseItemDto>.Failure("Disputed money is not applied to a loan until the dispute is settled; release it, or settle the dispute first.");
        var facility = await _facilities.GetByReferenceAsync(facilityReference?.Trim() ?? "", ct);
        if (facility is null) return ApplicationResult<CashSuspenseItemDto>.Failure("No loan was found with that reference.");
        if (!string.Equals(facility.Currency, item.Currency, StringComparison.OrdinalIgnoreCase))
            return ApplicationResult<CashSuspenseItemDto>.Failure($"{facility.FacilityReference} is in {facility.Currency}; the money is in {item.Currency}.");
        if (facility.Status is not (CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid))
            return ApplicationResult<CashSuspenseItemDto>.Failure($"{facility.FacilityReference} is {facility.Status} and cannot take a repayment.");
        if (await _cash.GetAccountAsync(line?.CollectionAccountId ?? Guid.Empty, ct) is { Programme: { } prog }
            && !CollectsFor(prog, facility))
            return ApplicationResult<CashSuspenseItemDto>.Failure($"The account collects for {prog}; {facility.FacilityReference} is a {facility.Programme} loan.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount || amount > item.Remaining)
            return ApplicationResult<CashSuspenseItemDto>.Failure($"Give an amount above zero, in at most two decimal places, and no more than the {item.Currency} {item.Remaining:N2} held.");

        // Each attempt carries its own source id (counted and saved first), so a refused or withdrawn attempt never blocks the next.
        var source = item.BeginAllocation();
        if (!await _cash.TrySaveAsync(ct))
            return ApplicationResult<CashSuspenseItemDto>.Failure("Someone else changed this item a moment ago. Reload it and check it again.");

        // Room on the loan first, through the one ledger: whole or nothing.
        var o = await _reservations.ReserveAsync(new ReservationRequest(ReservationChannel.Cash, source, facility.Id, facility.FacilityReference, null,
            amount, item.Currency, item.BankReference, $"Suspense {item.Reference} (bank line {item.BankReference}), {item.Reason}",
            AllowPartial: false, CorrelationId: line?.CorrelationId, RecordExcess: false), ct);
        if (o.Reservation is not { IsActive: true } reservation)
            return ApplicationResult<CashSuspenseItemDto>.Failure($"Nothing was reserved on {facility.FacilityReference}: {o.Message} The money stays held.");

        var action = manualMatch ? ApprovalActionType.ManualCollectionMatch : ApprovalActionType.SuspenseAllocation;
        var raised = await RaiseApprovalAsync(action, facility, amount, source, null, item.BankReference,
            $"{(manualMatch ? "Manual match" : "Suspense allocation")} of {item.Currency} {amount:N2} from {item.Reference} (bank line {item.BankReference}, {item.Reason}) " +
            $"to {facility.FacilityReference} (reservation #{reservation.Sequence}). {note.Trim()}", source, line, userId, userName, ct);
        if (raised.IsFailure)
        {
            await _reservations.ReleaseAsync(reservation.Id, $"The approval could not be raised: {raised.Error}", SystemActor, userId, ct);
            return ApplicationResult<CashSuspenseItemDto>.Failure(raised.Error);
        }
        item = await _cash.GetSuspenseAsync(itemId, ct) ?? item;
        var requested = item.RequestAllocation(facility.Id, facility.FacilityReference, amount, raised.Value.Id, raised.Value.Reference, userId, userName, note, Now);
        if (requested.IsFailure)
        {
            await _reservations.ReleaseAsync(reservation.Id, requested.Error, SystemActor, userId, ct);
            return ApplicationResult<CashSuspenseItemDto>.Failure(requested.Error);
        }
        item.SetPendingSource(source, reservation.Id);
        await Audit("SuspenseItem", item.Id, manualMatch ? "ManualMatchRequested" : "AllocationRequested", null,
            $"{item.Currency} {amount:N2} to {facility.FacilityReference}, reservation #{reservation.Sequence}, approval {raised.Value.Reference}", userId, userName,
            line?.CorrelationId, ct);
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
                // The room it held on the loan is let go first; a reservation is never left behind a turned-down match.
                if (line.ReservationId is { } rid)
                {
                    var released = await _reservations.ReleaseAsync(rid, $"Approval {approval.Reference} was {approval.Status.ToString().ToLowerInvariant()}.",
                        SystemActor, null, ct);
                    if (!released.Ok) continue;
                    line = await _cash.GetLineAsync(lineId, ct);
                    if (line is null) continue;
                }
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
            // The bank took the money back: nothing of it is allocated, whatever the approval says.
            if ((await _cash.GetLineAsync(tracked.LineId, ct))?.Status == CashLineStatus.Returned)
            {
                allocWithdrawn += await StopUsesOfReturnedAsync(tracked.LineId, ct);
                continue;
            }
            var approval = await _approvals.GetRequestAsync(aid, ct);
            if (approval is null) continue;
            if (approval.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Cancelled)
            {
                if (tracked.PendingReservationId is { } rid)
                {
                    var released = await _reservations.ReleaseAsync(rid, $"Approval {approval.Reference} was {approval.Status.ToString().ToLowerInvariant()}.",
                        SystemActor, null, ct);
                    if (!released.Ok) continue;
                    tracked = await _cash.GetSuspenseAsync(item.Id, ct);
                    if (tracked is null) continue;
                }
                tracked.WithdrawAllocation($"Approval {approval.Reference} was {approval.Status.ToString().ToLowerInvariant()}.", SystemActor, Now);
                if (await _cash.TrySaveAsync(ct)) allocWithdrawn++;
                continue;
            }
            if (approval.Status != ApprovalRequestStatus.Approved) continue;
            if (await RaiseAllocationPostingAsync(tracked, approval, ct)) allocRaised++;
        }

        foreach (var line in await _cash.GetLinesByStatusAsync([CashLineStatus.Returned], 200, ct))
        {
            // A use of the returned credit still under way (a reservation the return could not let go at the time) is stopped now.
            if (line.StatusBeforeReturn is CashLineStatus.AwaitingApproval or CashLineStatus.ReservedForMixed)
                await StopUsesOfReturnedAsync(line.Id, ct);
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

        var (_, backFromMixed) = await FollowMixedAsync(ct);
        toSuspense += backFromMixed;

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
        return await AttachAndSaveAsync(line.ReservationId, instruction, ct);
    }

    /// <summary>Ties the reservation to the posting that carries it, in the same save as the receipt's own change, so the
    /// shared ledger lets the room go only when core banking applied it (or the posting failed for good).</summary>
    private async Task<bool> AttachAndSaveAsync(Guid? reservationId, FinancialPostingInstruction instruction, CancellationToken ct)
    {
        if (reservationId is { } rid)
        {
            var attached = await _coordination.AttachPostingAsync(rid, instruction.Id, SystemActor, ct);
            if (attached.IsSuccess) return true;
            _logger.LogWarning("Cash posting {Posting}: reservation {Reservation} not tied to it: {Error}", instruction.Reference, rid, attached.Error);
        }
        return await _cash.TrySaveAsync(ct);
    }

    private async Task<bool> RaiseAllocationPostingAsync(CashSuspenseItem item, ApprovalRequest approval, CancellationToken ct)
    {
        if (item.PendingFacilityId is not { } fid || item.PendingSourceId is not { } source) return false;
        if ((await _cash.GetLineAsync(item.LineId, ct))?.Status == CashLineStatus.Returned) return false;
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
        var reservationId = item.PendingReservationId;
        if (item.AllocationRaised(instruction.Id, instruction.IdempotencyKey, SystemActor, Now).IsFailure) return false;
        await Audit("SuspenseItem", item.Id, "AllocationRaised", null, $"Posting {instruction.Reference} for {item.Currency} {instruction.Amount:N2}", null,
            SystemActor, null, ct);
        return await AttachAndSaveAsync(reservationId, instruction, ct);
    }

    /// <summary>
    /// A bank credit reserved as a mixed repayment's cash component: it follows that reservation. Once the mixed posting
    /// carries it the receipt names that posting (for the three-way reconciliation); if the reservation was let go without
    /// core banking applying anything, the money is back with a person in suspense.
    /// </summary>
    private async Task<(int Linked, int ToSuspense)> FollowMixedAsync(CancellationToken ct)
    {
        int linked = 0, back = 0;
        foreach (var listed in await _cash.GetLinesByStatusAsync([CashLineStatus.ReservedForMixed], 200, ct))
        {
            if (listed.ReservationId is not { } rid || await _reservationRepo.GetReservationAsync(rid, ct) is not { } r) continue;
            var line = await _cash.GetLineAsync(listed.Id, ct);
            if (line is null) continue;
            if (r.PostingInstructionId is { } pid && line.PostingInstructionId != pid && await _postings.GetAsync(pid, ct) is { } i)
            {
                line.LinkPosting(i.Id, i.IdempotencyKey);
                await Audit("StatementLine", line.Id, "MixedPostingLinked", null, $"Carried by mixed posting {i.Reference} ({i.IdempotencyKey}).", null,
                    SystemActor, line.CorrelationId, ct);
                if (await _cash.TrySaveAsync(ct)) linked++;
            }
            else if (r.Status == RepaymentReservationStatus.Released)
            {
                var facility = line.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
                await HoldAsync(line, line.AppliedAmount ?? line.Amount, CashSuspenseReason.PostingNotMade,
                    $"Its mixed-repayment reservation #{r.Sequence} was let go ({r.CloseReason}); nothing reached the loan.", facility, Now, ct);
                if (await _cash.TrySaveAsync(ct)) back++;
            }
        }
        return (linked, back);
    }

    private async Task<bool> RaiseReversalPostingAsync(CashStatementLine line, ApprovalRequest approval, CancellationToken ct)
    {
        if (line.PostingInstructionId is not { } pid || await _postings.GetAsync(pid, ct) is not { } original) return false;
        if (original.CbsTransactionOnLoan is not { } cbsTxn) return false;
        var facility = await _facilities.GetByIdAsync(original.FacilityId, ct);
        if (facility is null) return false;
        var source = CashSources.ReversalOf(line.Id);
        var existing = await _postings.FindBySourceAsync(PostingSourceSystem.Crms, source, FinancialTransactionType.RepaymentReversal, ct);
        FinancialPostingInstruction instruction;
        if (existing is not null) instruction = existing;
        else
        {
            var draft = new PostingInstructionDraft(FinancialTransactionType.RepaymentReversal, PostingSourceSystem.Crms, source, facility.Id,
                facility.FacilityReference, ApprovalProgrammes.Of(facility), null, original.AmountOnLoan, original.Currency, CreditFacility.BankDate(Now),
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
