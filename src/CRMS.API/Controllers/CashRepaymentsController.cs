using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Cash;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Cash;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Cash repayments on the collection-account route, for staff (CRMS-LR-010). Core banking stays the ledger: a bank
/// statement line is never a repayment until it is matched, reserved on the loan, approved by two people (four for money
/// moved out of suspense) and posted by the posting orchestrator. Everything that moves money is refused while
/// "Cash: collection-account route" is off. Every role is read from the database at the moment of the call; an administrator
/// role gives nothing here.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/cash")]
public class CashRepaymentsController : ControllerBase
{
    private readonly CollectionRouteService _route;
    private readonly CashReconciliationService _recon;
    private readonly CashAccountService _accounts;
    private readonly CashQueryService _queries;

    public CashRepaymentsController(CollectionRouteService route, CashReconciliationService recon, CashAccountService accounts, CashQueryService queries)
    {
        _route = route;
        _recon = recon;
        _accounts = accounts;
        _queries = queries;
    }

    /// <summary>The cash route at a glance.</summary>
    /// <remarks>Whether the route is on (the switch and the bank's setting), the approved collection and virtual accounts, the latest
    /// statement imports and reconciliation runs.</remarks>
    [HttpGet]
    [ProducesResponseType(typeof(CashOverviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Overview(CancellationToken ct) =>
        Who() is not { } u ? Unauthorized(Err("Sign in again.")) : Answer(await _queries.OverviewAsync(u.Id, ct), forbidden: true);

    /// <summary>Propose a collection or virtual account.</summary>
    /// <remarks>A Financial Control maker or GM Finance proposes; a different person approves. A virtual account names the loan it is for and
    /// the active collection account it sits under. Nothing about an account is edited afterwards: retire it and propose again.</remarks>
    [HttpPost("accounts")]
    [ProducesResponseType(typeof(CashCollectionAccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ProposeAccount([FromBody] CashAccountProposal body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _accounts.ProposeAsync(body.Kind, body.BankCode, body.AccountNumber, body.AccountName, body.Currency ?? "NGN", body.Programme,
            body.ParentAccountNumber, body.FacilityReference, body.Description, u.Id, u.Name, ct));
    }

    /// <summary>Approve or reject a proposed account.</summary>
    /// <remarks>A Financial Control checker or GM Finance, never the person who proposed it. A rejection needs its reason.</remarks>
    [HttpPost("accounts/{accountId:guid}/decision")]
    [ProducesResponseType(typeof(CashCollectionAccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecideAccount(Guid accountId, [FromBody] CashDecision body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _accounts.DecideAsync(accountId, body.Approve, body.Note, u.Id, u.Name, ct));
    }

    /// <summary>Retire an active account.</summary>
    /// <remarks>Its statements are no longer imported and, for a virtual account, nothing more matches by it. Receipts already read stay as they are.</remarks>
    [HttpPost("accounts/{accountId:guid}/retire")]
    [ProducesResponseType(typeof(CashCollectionAccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RetireAccount(Guid accountId, [FromBody] CashNote body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _accounts.RetireAsync(accountId, body.Note ?? "", u.Id, u.Name, ct));
    }

    /// <summary>Import a bank statement for a collection account.</summary>
    /// <remarks>
    /// A CSV (header row; ValueDate, Reference and Credit/Debit or Amount at least) or SWIFT MT940 file, base64-encoded. The file is
    /// fingerprinted: the same file again answers with the first import (`alreadyImported`). Each bank line is recorded once, whichever
    /// file it came in. A file with any line that cannot be read in full is refused whole. Importing confirms nothing: lines are only
    /// matched (virtual account, then payment reference, then the payer's own BOA account) or held in suspense.
    /// </remarks>
    [HttpPost("imports")]
    [ProducesResponseType(typeof(CashStatementImportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Import([FromBody] CashStatementUpload body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        byte[] content;
        try { content = Convert.FromBase64String(body.ContentBase64 ?? ""); }
        catch (FormatException) { return BadRequest(Err("contentBase64 is not base64.")); }
        return Answer(await _route.ImportAsync(body.CollectionAccountId, body.FileName ?? "statement", content, u.Id, u.Name, ct));
    }

    /// <summary>One statement import with its lines.</summary>
    /// <remarks>Each line's status and payment stage; payers' accounts masked to the last four digits.</remarks>
    [HttpGet("imports/{importId:guid}")]
    [ProducesResponseType(typeof(CashImportDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ImportDetail(Guid importId, CancellationToken ct) =>
        Who() is not { } u ? Unauthorized(Err("Sign in again.")) : Answer(await _queries.ImportAsync(importId, u.Id, ct));

    /// <summary>The match queue.</summary>
    /// <remarks>Receipts matched and waiting to be put forward, on their two-person approval or their posting, and suspense money that still
    /// needs a person to identify the borrower (a manual match by an IC maker and an IC checker).</remarks>
    [HttpGet("match-queue")]
    [ProducesResponseType(typeof(CashMatchQueueDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> MatchQueue(CancellationToken ct) =>
        Who() is not { } u ? Unauthorized(Err("Sign in again.")) : Answer(await _queries.MatchQueueAsync(u.Id, ct));

    /// <summary>One receipt with its suspense items and audit trail.</summary>
    /// <remarks>The receipt's stage keeps bank-confirmed, matched, posted and reconciled apart.</remarks>
    [HttpGet("lines/{lineId:guid}")]
    [ProducesResponseType(typeof(CashLineDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Line(Guid lineId, CancellationToken ct) =>
        Who() is not { } u ? Unauthorized(Err("Sign in again.")) : Answer(await _queries.LineAsync(lineId, u.Id, ct));

    /// <summary>Put a matched receipt forward for two-person approval.</summary>
    /// <remarks>
    /// Reserves the receipt on its loan (what core banking says it owes now, less what other repayments reserved first) and raises the
    /// manual-match approval for an IC maker and an IC checker, neither of whom may be the person putting it forward. What does not fit
    /// is held in suspense pending BOA's treatment. Once approved, the posting orchestrator posts it to core banking under its own
    /// reference.
    /// </remarks>
    [HttpPost("lines/{lineId:guid}/put-forward")]
    [ProducesResponseType(typeof(CashLineDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PutForward(Guid lineId, CancellationToken ct) =>
        Who() is not { } u ? Unauthorized(Err("Sign in again.")) : Answer(await _route.PutForwardAsync(lineId, u.Id, u.Name, ct));

    /// <summary>Ask for the reversal of a posted receipt the bank took back.</summary>
    /// <remarks>A chargeback or returned payment is never reversed by itself: this raises a Reversal approval through all four stages, and
    /// the approved reversal is posted against the original, which is kept.</remarks>
    [HttpPost("lines/{lineId:guid}/reversal")]
    [ProducesResponseType(typeof(CashLineDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Reversal(Guid lineId, [FromBody] CashNote body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _route.RequestReversalAsync(lineId, body.Note ?? "", u.Id, u.Name, ct));
    }

    /// <summary>The suspense queue.</summary>
    /// <remarks>Money the CRMS will not apply by itself: unidentified, ambiguous, in another currency, for a loan that cannot take it,
    /// disputed, the excess above what a loan owed, or a match two people turned down. Each item keeps its history.</remarks>
    [HttpGet("suspense")]
    [ProducesResponseType(typeof(List<CashSuspenseItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Suspense([FromQuery] bool openOnly = true, CancellationToken ct = default) =>
        Who() is not { } u ? Unauthorized(Err("Sign in again.")) : Answer(await _queries.SuspenseAsync(openOnly, u.Id, ct));

    /// <summary>Ask for suspense money to go to a loan.</summary>
    /// <remarks>`manualMatch` true identifies unidentified or ambiguous money (IC maker and IC checker); otherwise it is a suspense allocation
    /// through all four stages. The amount is reserved on the loan first and must fit whole.</remarks>
    [HttpPost("suspense/{itemId:guid}/allocation")]
    [ProducesResponseType(typeof(CashSuspenseItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Allocate(Guid itemId, [FromBody] CashAllocationRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _route.RequestAllocationAsync(itemId, body.FacilityReference, body.Amount, body.ManualMatch, body.Note ?? "", u.Id, u.Name, ct));
    }

    /// <summary>Ask for suspense money to be released to BOA operations.</summary>
    /// <remarks>For a refund to the payer or a return to sender, paid by the bank outside the loan. A different person confirms it.</remarks>
    [HttpPost("suspense/{itemId:guid}/release")]
    [ProducesResponseType(typeof(CashSuspenseItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Release(Guid itemId, [FromBody] CashReleaseRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _route.RequestReleaseAsync(itemId, body.Amount, body.Note ?? "", u.Id, u.Name, ct));
    }

    /// <summary>Confirm or reject a release.</summary>
    /// <remarks>A Financial Control checker or GM Finance, never the person who asked. Confirming needs the bank's reference for the refund
    /// or return.</remarks>
    [HttpPost("suspense/{itemId:guid}/release/decision")]
    [ProducesResponseType(typeof(CashSuspenseItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecideRelease(Guid itemId, [FromBody] CashReleaseDecision body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _route.DecideReleaseAsync(itemId, body.Confirm, body.BankReference, body.Note, u.Id, u.Name, ct));
    }

    /// <summary>Assign a suspense item to an owner.</summary>
    /// <remarks>Internal Control, Financial Control or GM Finance.</remarks>
    [HttpPost("suspense/{itemId:guid}/owner")]
    [ProducesResponseType(typeof(CashSuspenseItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Owner(Guid itemId, [FromBody] CashNote body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _route.AssignOwnerAsync(itemId, body.Note ?? "", u.Id, u.Name, ct));
    }

    /// <summary>Run the three-way reconciliation.</summary>
    /// <remarks>Every bank credit of one collection account (or all of them) in a period (or all time) compared with the core banking loan
    /// posting and the CRMS record of the loan. Differences go to the exception register and hold further postings on the loan; nothing is
    /// adjusted to make them agree.</remarks>
    [HttpPost("reconciliation")]
    [ProducesResponseType(typeof(CashReconciliationRunDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Reconcile([FromBody] CashReconciliationRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _recon.RunAsync(body.CollectionAccountId, body.From, body.To, u.Id, u.Name, ct));
    }

    /// <summary>The collection-account receipts of one loan.</summary>
    /// <remarks>Cash only; grain offsets and core banking's own collections are the loan's repayment history.</remarks>
    [HttpGet("~/api/crms/facilities/{facilityId:guid}/cash-receipts")]
    [ProducesResponseType(typeof(List<CashLineDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> FacilityReceipts(Guid facilityId, CancellationToken ct) =>
        Who() is not { } u ? Unauthorized(Err("Sign in again.")) : Answer(await _queries.FacilityReceiptsAsync(facilityId, u.Id, ct));

    private IActionResult Answer<T>(ApplicationResult<T> r, bool forbidden = false) =>
        r.IsSuccess ? Ok(r.Data) : forbidden ? StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!)) : BadRequest(Err(r.Error!));

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>A collection account (one BOA account many loans repay into) or a virtual account (one loan's) to propose.</summary>
public record CashAccountProposal(CashCollectionAccountKind Kind, string BankCode, string AccountNumber, string AccountName, string? Currency,
    string? Programme, string? ParentAccountNumber, string? FacilityReference, string Description);

/// <summary>Approve, or reject with a note.</summary>
public record CashDecision(bool Approve, string? Note);

/// <summary>A note kept with the action (a reason, an owner's name).</summary>
public record CashNote(string? Note);

/// <summary>A statement file, base64-encoded, for one approved collection account.</summary>
public record CashStatementUpload(Guid CollectionAccountId, string? FileName, string? ContentBase64);

/// <summary>Suspense money to a loan, by its reference.</summary>
public record CashAllocationRequest(string FacilityReference, decimal Amount, bool ManualMatch, string? Note);

/// <summary>Suspense money to BOA operations to refund or return.</summary>
public record CashReleaseRequest(decimal Amount, string? Note);

/// <summary>The second person's decision on a release.</summary>
public record CashReleaseDecision(bool Confirm, string? BankReference, string? Note);

/// <summary>Which account and period to reconcile; all when empty.</summary>
public record CashReconciliationRequest(Guid? CollectionAccountId, DateOnly? From, DateOnly? To);
